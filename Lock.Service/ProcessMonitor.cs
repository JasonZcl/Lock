using System.Diagnostics;
using Lock.Core.Native;
using Lock.Core.Models;

namespace Lock.Service;

/// <summary>Observe only enabled rules. No timer or process scans when protection is idle.</summary>
public sealed class ProcessMonitor : IDisposable
{
    public sealed record ProcessInfo(uint Pid, string ExeName, string? FullPath, long? CreatedAt = null);

    private readonly object _gate = new();
    private readonly ProcessSnapshot _snapshot = new();
    private readonly TimeSpan _interval;
    private HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<uint, long> _known = [], _current = [];
    private Thread? _thread;
    private bool _stopping;

    public event Action<ProcessInfo>? ProcessStarted;

    public ProcessMonitor(TimeSpan? interval = null)
    {
        _interval = interval ?? TimeSpan.FromMilliseconds(50);
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_thread != null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "AppLock.ProcessMonitor" };
            _thread.Start();
        }
    }

    // Take the baseline before returning from a settings change. The next launch,
    // even immediately after saving, must not be mistaken for an existing app.
    internal List<ProcessInfo> Configure(LockSettings settings)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!settings.Paused)
            foreach (var rule in settings.LockedApps.Where(a => a.Enabled))
                names.Add(rule.MatchMode == MatchMode.FullPath ? Path.GetFileName(rule.FullPath!) : rule.ExeName);

        lock (_gate)
        {
            if (_stopping) return [];
            try { _snapshot.Read(names, null, _current); }
            catch (Exception e)
            {
                _current.Clear();
                ServiceLog.Error("读取初始进程列表失败，将重试", e);
            }
            var existing = new List<ProcessInfo>();
            foreach (var (pid, created) in _current)
            {
                if (Resolve(pid, created) is not { } info || !names.Contains(info.ExeName)) continue;
                // A launch under an existing rule can coincide with adding a
                // different one. Leave that launch for the next notification.
                if (_names.Contains(info.ExeName) && (!_known.TryGetValue(pid, out var old) || old != created))
                    _current.Remove(pid);
                else
                    existing.Add(info);
            }
            _names = names;
            (_known, _current) = (_current, _known);
            _current.Clear();
            Monitor.PulseAll(_gate);
            return existing;
        }
    }

    private void Loop()
    {
        var errors = 0;
        var pending = new List<ProcessInfo>();
        while (true)
        {
            lock (_gate)
            {
                while (!_stopping && _names.Count == 0) Monitor.Wait(_gate);
                if (_stopping) return;
                pending.Clear();
                try
                {
                    _snapshot.Read(_names, _known, _current);
                    foreach (var (pid, created) in _current)
                    {
                        if (_known.TryGetValue(pid, out var prior) && prior == created) continue;
                        if (Resolve(pid, created) is { } info && _names.Contains(info.ExeName)) pending.Add(info);
                    }
                    (_current, _known) = (_known, _current);
                    errors = 0;
                }
                catch (Exception ex)
                {
                    if (errors++ == 0) ServiceLog.Error("读取进程列表失败，将重试", ex);
                }
            }

            // The handler may query settings or contact the agent. Never hold the
            // monitor gate across either operation.
            foreach (var info in pending)
            {
                try { ProcessStarted?.Invoke(info); }
                catch (Exception ex) { ServiceLog.Error("ProcessStarted 处理异常", ex); }
            }
            lock (_gate)
            {
                if (_stopping) return;
                if (_names.Count > 0) Monitor.Wait(_gate, errors == 0 ? _interval : TimeSpan.FromSeconds(1));
            }
        }
    }

    private static ProcessInfo? Resolve(uint pid, long created)
    {
        var path = NativeMethods.GetProcessImagePath(pid);
        string? exe = null;

        if (!string.IsNullOrEmpty(path))
        {
            exe = Path.GetFileName(path);
        }
        else
        {
            try
            {
                using var p = Process.GetProcessById((int)pid);
                exe = p.ProcessName + ".exe";
            }
            catch
            {
                // 进程已退出或无权访问
            }
        }

        return string.IsNullOrEmpty(exe) ? null : new ProcessInfo(pid, exe.ToLowerInvariant(), path, created);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _stopping = true;
            Monitor.PulseAll(_gate);
        }
        if (_thread != Thread.CurrentThread) _thread?.Join(TimeSpan.FromSeconds(2));
    }
}
