using System.Diagnostics;
using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Native;
using Lock.Core.Services;

namespace Lock.Service;

/// <summary>
/// 应用锁核心：匹配新进程、挂起、向对应会话的托盘程序发起解锁请求、根据结果恢复或结束。
/// </summary>
public sealed class LockEngine : IDisposable
{
    private sealed class Pending
    {
        public required string RequestId { get; init; }
        public required string Key { get; init; }
        public required LockedApp App { get; init; }
        public required string ExeName { get; init; }
        public string? FullPath { get; init; }
        public required uint SessionId { get; init; }
        public required ClientSession Agent { get; init; }
        /// <summary>被挂起的进程：pid -> 创建时间。PID 可能被复用，恢复/结束前必须校验。</summary>
        public Dictionary<uint, long> Pids { get; } = new();
        public int Attempts { get; set; }

        public void Add(uint pid, long created)
        {
            Pids[pid] = created;
        }
    }

    private readonly object _sync = new();
    private readonly ConfigManager _config;
    private readonly AgentHub _agents;
    private readonly ProcessMonitor _monitor;

    // key -> 已解锁的进程：pid -> 创建时间（PID 会被复用，必须连同创建时间一起校验）
    private readonly Dictionary<string, Dictionary<uint, long>> _unlocked = new();
    // requestId -> 等待解锁
    private readonly Dictionary<string, Pending> _pending = new();
    // key -> 最近一次解锁时间（宽限期）
    private readonly Dictionary<string, DateTime> _lastUnlock = new();
    private DateTime _lastPruned = DateTime.MinValue;

    public LockEngine(ConfigManager config, AgentHub agents)
    {
        _config = config;
        _agents = agents;
        _monitor = new ProcessMonitor();
        _monitor.ProcessStarted += OnProcessStarted;
        _agents.Disconnected += OnAgentDisconnected;
    }

    private HashSet<string> _activeRules = [];

    public void Start()
    {
        lock (_sync) Configure(_config.GetSettings());
        _monitor.Start();
    }

    public int PendingCount { get { lock (_sync) return _pending.Count; } }

    // Serialize a settings change with incoming process notifications and replies.
    // A failed write must leave both the monitor and existing prompts untouched.
    internal void ApplySettings(LockSettings settings)
    {
        lock (_sync)
        {
            _config.SetSettings(settings);
            Configure(settings);
        }
    }

    private void Configure(LockSettings settings)
    {
        var active = settings.LockedApps.Where(a => !settings.Paused && a.Enabled).Select(a => a.Key).ToHashSet();
        if (_activeRules.SetEquals(active)) return;
        var existing = _monitor.Configure(settings);
        _activeRules = active;
        bool Inactive(string key) => !active.Contains(key[(key.IndexOf('|') + 1)..]);
        foreach (var key in _lastUnlock.Keys.Where(Inactive).ToArray()) _lastUnlock.Remove(key);
        foreach (var key in _unlocked.Keys.Where(Inactive).ToArray()) _unlocked.Remove(key);

        // A name-only prompt can cover several paths. Re-evaluate each instance
        // if the rule was removed or narrowed to a specific installation.
        foreach (var pending in _pending.Values.Where(p => Inactive(p.Key)).ToArray())
        {
            foreach (var (pid, created) in pending.Pids.ToArray())
            {
                if (active.Count != 0)
                {
                    var path = NativeMethods.GetProcessImagePath(pid);
                    if (settings.LockedApps.Any(a => a.Matches(pending.ExeName, path))) continue;
                }
                ResumeIfSame(pid, created);
                pending.Pids.Remove(pid);
            }
            if (pending.Pids.Count != 0) continue;
            _pending.Remove(pending.RequestId);
            _ = pending.Agent.SendEventAsync(Protocol.EvUnlockClosed, new UnlockClosedEvent
            {
                RequestId = pending.RequestId, Reason = LogEvents.SettingsChanged,
            });
        }

        // Pre-existing instances can spawn their own children without a prompt.
        // Never adopt a suspended instance while its prompt is still open.
        foreach (var info in existing)
        {
            if (info.Pid == (uint)Environment.ProcessId ||
                _pending.Values.Any(p => p.Pids.TryGetValue(info.Pid, out var time) && time == info.CreatedAt)) continue;
            var app = settings.LockedApps.FirstOrDefault(a => a.Matches(info.ExeName, info.FullPath));
            if (app == null || NativeMethods.GetProcessSessionId(info.Pid) is not { } sessionId) continue;
            MarkUnlocked(ScopeKey(app.Key, sessionId), info.Pid, info.CreatedAt);
        }
    }

    // ---- 新进程 ----

    private void OnProcessStarted(ProcessMonitor.ProcessInfo info)
    {
        if (info.CreatedAt == null || NativeMethods.GetProcessCreationTime(info.Pid) != info.CreatedAt) return;
        if (info.Pid == (uint)Environment.ProcessId) return;
        if (_agents.All().Any(c => c.ProcessId == info.Pid && AgentHub.IsGenuine(c))) return;
        if (NativeMethods.GetProcessSessionId(info.Pid) is not { } sessionId) return;

        lock (_sync)
        {
            var settings = _config.MatchApplication(info.ExeName, info.FullPath);
            var app = settings.App;
            if (app == null)
            {
                if (settings.NameMatched)
                    ServiceLog.Info($"路径不匹配，未拦截：pid={info.Pid} {info.FullPath}");
                return;
            }
            var key = ScopeKey(app.Key, sessionId);
            PruneUnlocked();
            // 1. 宽限期
            if (settings.UnlockGraceSeconds > 0
                && _lastUnlock.TryGetValue(key, out var last)
                && (DateTime.UtcNow - last).TotalSeconds < settings.UnlockGraceSeconds)
            {
                MarkUnlocked(key, info.Pid, info.CreatedAt);
                Log(LogEvents.GracePass, app, info, sessionId, null);
                return;
            }

            // 2. 父进程（或祖先）是已解锁的同一程序 → 这是它自己派生的子进程，放行。
            //    从桌面/启动器点开的新实例父进程是 explorer 之类，不会命中，必须输密码。
            var (ancestor, _) = FindUnlockedAncestor(key, info.Pid);
            if (ancestor != null)
            {
                MarkUnlocked(key, info.Pid, info.CreatedAt);
                Log(LogEvents.ChildPass, app, info, sessionId, null, $"父进程 {ancestor}");
                return;
            }

            // 3. 挂起
            if (!NativeMethods.SuspendProcess(info.Pid, info.CreatedAt))
            {
                Log(LogEvents.SuspendFailed, app, info, sessionId, null);
                return;
            }

            // 4. 已有同一程序在等待解锁 → 并入同一批
            var existing = _pending.Values.FirstOrDefault(p => p.Key == key && p.SessionId == sessionId);
            if (existing != null)
            {
                existing.Add(info.Pid, info.CreatedAt.Value);
                return;
            }

            // 5. 找该会话的托盘程序；没有则直接结束
            var agent = _agents.Find(sessionId);
            if (agent == null)
            {
                Kill(info.Pid, info.CreatedAt);
                Log(LogEvents.NoAgent, app, info, sessionId, null);
                return;
            }

            var created = new Pending
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Key = key,
                App = app,
                ExeName = info.ExeName,
                FullPath = info.FullPath,
                SessionId = sessionId,
                Agent = agent,
            };
            created.Add(info.Pid, info.CreatedAt.Value);
            _pending[created.RequestId] = created;

            // Queue the prompt before any subsequent settings change can close it.
            _ = created.Agent.SendEventAsync(Protocol.EvUnlockRequest, new UnlockRequestEvent
            {
                RequestId = created.RequestId,
                DisplayName = DisplayNameOf(created.App),
                ExeName = created.ExeName,
                FullPath = created.FullPath ?? created.App.FullPath,
                MaxAttempts = settings.MaxAttempts,
            });
        }
    }

    // ---- 托盘程序的回应 ----

    public UnlockResultData Attempt(ClientSession from, string requestId, string password)
    {
        Pending? pending;
        bool success;
        int remaining;
        Dictionary<uint, long> pids;

        lock (_sync)
        {
            if (!_pending.TryGetValue(requestId, out pending) || pending.Agent != from)
                return new UnlockResultData { Success = false, Remaining = 0 };

            success = _config.VerifyPassword(password);
            var max = Math.Max(1, _config.MaxAttempts);

            if (success)
            {
                _pending.Remove(requestId);
                _lastUnlock[pending.Key] = DateTime.UtcNow;
                foreach (var (pid, processCreated) in pending.Pids) MarkUnlocked(pending.Key, pid, processCreated);
                remaining = 0;
            }
            else
            {
                pending.Attempts++;
                remaining = Math.Max(0, max - pending.Attempts);
                if (remaining == 0) _pending.Remove(requestId);
            }

            pids = new Dictionary<uint, long>(pending.Pids);
        }

        if (success)
        {
            foreach (var (pid, created) in pids) ResumeIfSame(pid, created);
            Log(LogEvents.Unlocked, pending, from.UserName);
        }
        else
        {
            Log(LogEvents.WrongPassword, pending, from.UserName, $"剩余 {remaining} 次");
            if (remaining == 0)
            {
                KillAll(pids);
                Log(LogEvents.AttemptsExceeded, pending, from.UserName);
                _ = from.SendEventAsync(Protocol.EvUnlockClosed, new UnlockClosedEvent { RequestId = requestId, Reason = LogEvents.AttemptsExceeded });
            }
        }

        return new UnlockResultData { Success = success, Remaining = remaining };
    }

    public void Cancel(ClientSession from, string requestId)
    {
        Pending? pending;
        lock (_sync)
        {
            if (!_pending.TryGetValue(requestId, out pending) || pending.Agent != from) return;
            _pending.Remove(requestId);
        }

        KillAll(pending.Pids);
        Log(LogEvents.Cancelled, pending, from.UserName);
    }

    private void OnAgentDisconnected(ClientSession client)
    {
        List<Pending> lost;
        lock (_sync)
        {
            lost = _pending.Values.Where(p => p.Agent == client).ToList();
            foreach (var p in lost) _pending.Remove(p.RequestId);
            if (!_agents.All().Any(agent => agent.CanPrompt && agent.SessionId == client.SessionId && agent.IsConnected))
            {
                var prefix = $"session:{client.SessionId}|";
                foreach (var key in _lastUnlock.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _lastUnlock.Remove(key);
                foreach (var key in _unlocked.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _unlocked.Remove(key);
            }
        }

        foreach (var p in lost)
        {
            KillAll(p.Pids);
            Log(LogEvents.AgentLost, p, client.UserName);
        }
    }

    // ---- 辅助（要求已持有 _sync 的标注方法） ----

    private void MarkUnlocked(string key, uint pid, long? expectedCreation = null)
    {
        // 拿不到创建时间（进程已退出）就没必要记录
        var created = NativeMethods.GetProcessCreationTime(pid);
        if (created == null || (expectedCreation.HasValue && created != expectedCreation)) return;

        if (!_unlocked.TryGetValue(key, out var map))
            _unlocked[key] = map = new Dictionary<uint, long>();
        map[pid] = created.Value;
    }

    private static string ScopeKey(string appKey, uint sessionId) => $"session:{sessionId}|{appKey}";

    private void PruneUnlocked()
    {
        if ((DateTime.UtcNow - _lastPruned).TotalMinutes < 1) return;
        _lastPruned = DateTime.UtcNow;
        foreach (var key in _unlocked.Keys.ToList())
            foreach (var pid in _unlocked[key].Keys.ToList()) IsUnlockedProcess(key, pid);
        foreach (var key in _lastUnlock.Where(entry => (DateTime.UtcNow - entry.Value).TotalDays > 7).Select(entry => entry.Key).ToList())
            _lastUnlock.Remove(key);
    }

    /// <summary>该 pid 是否仍是当初登记的那个已解锁进程（活着且创建时间一致，排除 PID 复用）。</summary>
    private bool IsUnlockedProcess(string key, uint pid)
    {
        if (!_unlocked.TryGetValue(key, out var map) || !map.TryGetValue(pid, out var created)) return false;

        var now = NativeMethods.GetProcessCreationTime(pid);
        if (now == created) return true;

        // 已退出或 PID 被别的进程复用，清理掉
        map.Remove(pid);
        if (map.Count == 0) _unlocked.Remove(key);
        return false;
    }

    /// <summary>
    /// 沿父进程链向上找已解锁的同一程序实例。
    /// 返回 (祖先 pid, 父进程是否已退出)。父进程 PID 可能已被复用，用“父进程创建时间早于子进程”来校验。
    /// </summary>
    private (uint? Ancestor, bool ParentGone) FindUnlockedAncestor(string key, uint pid)
    {
        var childCreated = NativeMethods.GetProcessCreationTime(pid);
        var current = pid;

        for (var depth = 0; depth < 8 && childCreated != null; depth++)
        {
            var parent = NativeMethods.GetParentProcessId(current);
            if (parent is null or 0) return (null, depth == 0);

            var parentCreated = NativeMethods.GetProcessCreationTime(parent.Value);
            // 父进程已退出（或 PID 被更晚创建的进程复用）
            if (parentCreated == null || parentCreated > childCreated) return (null, depth == 0);

            if (_unlocked.ContainsKey(key) && IsUnlockedProcess(key, parent.Value)) return (parent, false);

            current = parent.Value;
            childCreated = parentCreated;
        }
        return (null, false);
    }

    private static void Kill(uint pid, long? created)
    {
        try
        {
            NativeMethods.TerminateIfSame(pid, created);
        }
        catch
        {
            // 已退出或无权限
        }
    }

    /// <summary>只结束仍是“当初那个进程”的 pid（创建时间一致），避免 PID 被复用后误杀无关进程。</summary>
    private static void KillAll(Dictionary<uint, long> pids)
    {
        foreach (var (pid, created) in pids)
        {
            Kill(pid, created);
        }
    }

    private static void ResumeIfSame(uint pid, long created)
    {
        NativeMethods.ResumeProcess(pid, created);
    }

    private static string DisplayNameOf(LockedApp app)
        => string.IsNullOrWhiteSpace(app.DisplayName) ? app.ExeName : app.DisplayName;

    private static void Log(string evt, LockedApp app, ProcessMonitor.ProcessInfo info, uint sessionId, string? user, string? detail = null)
    {
        LogStore.Append(new LogEntry
        {
            Event = evt,
            DisplayName = DisplayNameOf(app),
            ExeName = info.ExeName,
            FullPath = info.FullPath,
            Pid = info.Pid,
            SessionId = sessionId,
            User = user,
            Detail = detail,
        });
    }

    private static void Log(string evt, Pending p, string? user, string? detail = null)
    {
        LogStore.Append(new LogEntry
        {
            Event = evt,
            DisplayName = DisplayNameOf(p.App),
            ExeName = p.ExeName,
            FullPath = p.FullPath,
            Pid = p.Pids.Keys.FirstOrDefault(),
            SessionId = p.SessionId,
            User = user,
            Detail = detail ?? (p.Pids.Count > 1 ? $"共 {p.Pids.Count} 个进程" : null),
        });
    }

    /// <summary>服务停止时结束所有仍挂起的进程，避免留下无法恢复的“僵尸”。</summary>
    public void Dispose()
    {
        _monitor.Dispose();
        _agents.Disconnected -= OnAgentDisconnected;

        List<Pending> all;
        lock (_sync)
        {
            all = [.. _pending.Values];
            _pending.Clear();
        }
        foreach (var p in all) KillAll(p.Pids);
    }
}
