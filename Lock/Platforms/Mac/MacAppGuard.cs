using Lock.Core.Ipc;
using Lock.Core.Models;

namespace Lock.Platforms.Mac;

/// <summary>
/// A privacy screen for regular macOS apps, not a process execution filter. Only windows
/// of opted-in apps are hidden. Cancellation never kills a process or discards work.
/// All state transitions run on the AppKit thread, including after async verification.
/// </summary>
internal sealed class MacAppGuard(IMacWorkspace workspace, Action<LogEntry> log, TimeProvider clock)
{
    private sealed class Challenge(AppInstance instance, string name, string rule, int max)
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public readonly AppInstance Instance = instance;
        public readonly string Name = name;
        public string Rule = rule;
        public int Remaining = max;
        public bool Revealing;
    }

    private readonly Dictionary<AppInstance, Challenge> _pending = [];
    private readonly HashSet<AppInstance> _approved = [];
    private readonly HashSet<AppInstance> _hideErrors = [];
    private readonly Dictionary<AppInstance, DateTimeOffset> _hideRequests = [];
    private readonly Dictionary<string, DateTimeOffset> _lastUnlock = new(StringComparer.OrdinalIgnoreCase);
    private LockSettings _settings = new();
    private readonly Dictionary<string, LockedApp> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LockedApp> _names = new(StringComparer.OrdinalIgnoreCase);
    public event Action<UnlockRequestEvent>? Requested;
    public event Action<UnlockClosedEvent>? Closed;
    public int PendingCount => _pending.Count;
    public bool HideFailed => _hideErrors.Count > 0;
    public bool RevealFailed { get; private set; }
    public event Action? RevealError;
    public bool Monitoring => _paths.Count + _names.Count > 0;

    public void Configure(LockSettings settings)
    {
        _settings = settings;
        _paths.Clear();
        _names.Clear();
        if (!settings.Paused)
            foreach (var rule in settings.LockedApps.Where(a => a.Enabled))
            {
                if (rule.MatchMode == MatchMode.FullPath && rule.FullPath != null)
                    _paths.TryAdd(rule.FullPath.Normalize(), rule);
                else _names.TryAdd(rule.ExeName.Normalize(), rule);
            }
        var enabled = _paths.Values.Concat(_names.Values).Select(a => a.Key).ToHashSet();
        foreach (var key in _lastUnlock.Keys.Where(key => !enabled.Contains(key)).ToArray()) _lastUnlock.Remove(key);
        _approved.RemoveWhere(instance => Match(instance) == null);
        RevealFailed = false;
        foreach (var pending in _pending.Values.ToArray())
        {
            if (Match(pending.Instance) is { } replacement)
            {
                // Changing from a name to a path should not orphan the prompt
                // while its window is hidden and the app is still protected.
                pending.Rule = replacement.Key;
                continue;
            }
            // An authenticated settings change releases only windows that we
            // hid for a pending prompt. Explicitly cancelled windows stay hidden.
            if (!pending.Revealing) _ = ReleaseAsync(pending.Instance);
            Finish(pending, LogEvents.SettingsChanged);
        }
        _hideErrors.RemoveWhere(instance => Match(instance) == null);
        foreach (var id in _hideRequests.Keys.Where(id => Match(id) == null).ToArray())
        {
            _hideRequests.Remove(id);
            if (!_pending.ContainsKey(id) && workspace.Snapshot().Any(app => app.Instance == id && app.Hidden))
                _ = ReleaseAsync(id);
        }
        if (Monitoring) Tick();
    }

    private async Task ReleaseAsync(AppInstance id)
    {
        try { if (await workspace.RevealAsync(id)) return; }
        catch (Exception) { /* Notify the user below. */ }
        if (Match(id) != null) return;
        RevealFailed = true;
        RevealError?.Invoke();
    }

    private LockedApp? Match(AppInstance app)
    {
        var path = app.Path.Normalize();
        return _paths.GetValueOrDefault(path) ?? _names.GetValueOrDefault(Path.GetFileName(path));
    }

    public void Tick()
    {
        if (!Monitoring) return;
        var apps = workspace.Snapshot();
        var running = apps.Select(a => a.Instance).ToHashSet();
        _approved.IntersectWith(running);
        _hideErrors.IntersectWith(running);
        foreach (var id in _hideRequests.Keys.Where(id => !running.Contains(id)).ToArray()) _hideRequests.Remove(id);
        foreach (var challenge in _pending.Values.ToArray())
            if (!running.Contains(challenge.Instance)) Finish(challenge, LogEvents.Cancelled);

        foreach (var app in apps)
        {
            var id = app.Instance;
            if (_approved.Contains(id) || Match(id) is not { } rule) continue;
            if (_pending.GetValueOrDefault(id)?.Revealing == true) continue;
            // AppKit may report false from hide() while the operation is still
            // in flight. Only claim a hidden window after our own request.
            if (app.Hidden)
            {
                _hideErrors.Remove(id);
                if (!_hideRequests.Remove(id)) continue;
            }
            else
            {
                if (!_pending.ContainsKey(id) && _settings.UnlockGraceSeconds > 0
                    && _lastUnlock.TryGetValue(rule.Key, out var last)
                    && (clock.GetUtcNow() - last).TotalSeconds < _settings.UnlockGraceSeconds)
                {
                    _hideRequests.Remove(id);
                    _approved.Add(id);
                    Log(LogEvents.GracePass, id, app.Name);
                    continue;
                }
                if (!workspace.Hide(id))
                {
                    var now = clock.GetUtcNow();
                    _hideRequests.TryAdd(id, now);
                    if (now - _hideRequests[id] >= TimeSpan.FromSeconds(app.FinishedLaunching ? 0.5 : 2)
                        && _hideErrors.Add(id)) Log(LogEvents.HideFailed, id, app.Name);
                    continue;
                }
                _hideRequests.Remove(id);
                _hideErrors.Remove(id);
            }
            if (_pending.ContainsKey(id)) continue;
            var pending = new Challenge(id, app.Name, rule.Key, _settings.MaxAttempts);
            _pending.Add(id, pending);
            Requested?.Invoke(new UnlockRequestEvent
            {
                RequestId = pending.Id, DisplayName = app.Name, FullPath = id.Path,
                ExeName = Path.GetFileName(id.Path), MaxAttempts = pending.Remaining,
            });
        }
    }

    public async Task<UnlockResultData> AttemptAsync(string requestId, Func<Task<bool>> verify)
    {
        var challenge = _pending.Values.FirstOrDefault(p => p.Id == requestId);
        if (challenge == null) return new UnlockResultData();
        bool valid = await verify();
        var id = challenge.Instance;
        // The app can quit, be removed or be replaced during the password check.
        if (_pending.GetValueOrDefault(id) != challenge) return new UnlockResultData();
        if (!valid)
        {
            Log(LogEvents.WrongPassword, id, challenge.Name);
            if (--challenge.Remaining <= 0)
            {
                Finish(challenge, LogEvents.AttemptsExceeded);
                Log(LogEvents.AttemptsExceeded, id, challenge.Name);
            }
            return new UnlockResultData { Remaining = challenge.Remaining };
        }
        challenge.Revealing = true;
        try
        {
            if (!await workspace.RevealAsync(id)) throw new IOException("MacRevealError");
        }
        finally { challenge.Revealing = false; }
        if (_pending.GetValueOrDefault(id) != challenge) return new UnlockResultData();
        _hideRequests.Remove(id);
        _approved.Add(id);
        _lastUnlock[challenge.Rule] = clock.GetUtcNow();
        _pending.Remove(id);
        Log(LogEvents.Unlocked, id, challenge.Name);
        return new UnlockResultData { Success = true };
    }

    public void Cancel(string requestId)
    {
        if (_pending.Values.FirstOrDefault(p => p.Id == requestId) is not { } challenge) return;
        _hideRequests.Remove(challenge.Instance);
        _pending.Remove(challenge.Instance);
        Log(LogEvents.Cancelled, challenge.Instance, challenge.Name);
    }

    private void Finish(Challenge challenge, string reason)
    {
        _hideRequests.Remove(challenge.Instance);
        _pending.Remove(challenge.Instance);
        Closed?.Invoke(new UnlockClosedEvent { RequestId = challenge.Id, Reason = reason });
    }

    private void Log(string evt, AppInstance id, string name) => log(new LogEntry
    {
        Event = evt, DisplayName = name, FullPath = id.Path, Pid = (uint)id.Pid,
        User = Environment.UserName, ExeName = Path.GetFileName(id.Path),
    });
}
