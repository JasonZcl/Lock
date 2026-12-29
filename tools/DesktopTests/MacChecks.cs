using System.Runtime.Versioning;
using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Services;
using Lock.Platforms.Mac;

internal static class MacChecks
{
    internal static async Task Applications(Action<bool, string> check)
    {
        var workspace = new Workspace();
        var clock = new Clock();
        var log = new List<LogEntry>();
        var guard = new MacAppGuard(workspace, log.Add, clock);
        var requests = new List<UnlockRequestEvent>();
        var closed = new List<UnlockClosedEvent>();
        guard.Requested += requests.Add;
        guard.Closed += closed.Add;
        var selected = new AppInstance(4321, 1, "/Applications/Cafe\u0301.app");
        var other = new AppInstance(1024, 7, "/Users/test/Applications/Café.app");
        var rule = new LockedApp { FullPath = "/Applications/Café.app", ExeName = "café.app" };
        var settings = new LockSettings { MaxAttempts = 2, UnlockGraceSeconds = 5, LockedApps = [rule] };
        workspace.Apps = [new RunningApp(other, "Café", false, false), new RunningApp(selected, "Café", true, false)];
        guard.Configure(settings);
        check(workspace.Hidden.SequenceEqual([selected]), "NFC and decomposed bundle names match; other paths stay untouched");
        guard.Tick();
        check(requests.Count == 1 && guard.PendingCount == 1, "repeated visibility never creates a second password prompt");
        var denied = await guard.AttemptAsync(requests[0].RequestId, () => Task.FromResult(false));
        check(!denied.Success && denied.Remaining == 1 && workspace.Revealed.Count == 0, "incorrect password leaves the app hidden");
        denied = await guard.AttemptAsync(requests[0].RequestId, () => Task.FromResult(false));
        check(denied.Remaining == 0 && closed.Single().Reason == LogEvents.AttemptsExceeded, "attempt limit closes the prompt");
        guard.Tick();
        guard.Cancel(requests[^1].RequestId);
        check(guard.PendingCount == 0 && workspace.Revealed.Count == 0, "cancelling leaves windows hidden");
        guard.Tick();
        var approved = await guard.AttemptAsync(requests[^1].RequestId, () => Task.FromResult(true));
        check(approved.Success && workspace.Revealed.SequenceEqual([selected]), "correct password restores only the intended instance");
        var instance = selected with { LaunchTime = 2 };
        workspace.Apps = [new RunningApp(instance, "Café", true, false)];
        guard.Tick();
        check(guard.PendingCount == 0 && log.Last().Event == LogEvents.GracePass, "relaunch during the grace period");
        clock.Now = clock.Now.AddSeconds(7);
        instance = instance with { LaunchTime = 3 };
        workspace.Apps = [new RunningApp(instance, "Café", true, false)];
        guard.Tick();
        check(guard.PendingCount == 1, "reused PID after grace expiry must be approved again");
        var waiting = new TaskCompletionSource<bool>();
        var verify = guard.AttemptAsync(requests[^1].RequestId, () => waiting.Task);
        workspace.Apps = [];
        guard.Tick();
        waiting.SetResult(true);
        check(!(await verify).Success && workspace.Revealed.Count == 1, "a late password result cannot unhide a replacement instance");
        rule.MatchMode = MatchMode.ExeName;
        workspace.Apps = [new RunningApp(other, "Café", true, false)];
        guard.Configure(settings);
        check(guard.PendingCount == 1, "file-name rule works across directories");
        var requestId = requests[^1].RequestId;
        rule.MatchMode = MatchMode.FullPath;
        rule.FullPath = other.Path;
        workspace.Apps = [new RunningApp(other, "Café", false, true)];
        guard.Configure(settings);
        check(guard.PendingCount == 1 && requests[^1].RequestId == requestId && workspace.Revealed.Count == 1,
            "narrowing the rule preserves a pending hidden app and its original prompt");
        settings.Paused = true;
        guard.Configure(settings);
        check(!guard.Monitoring && guard.PendingCount == 0 && workspace.Revealed.SequenceEqual([selected, other])
            && closed[^1].Reason == LogEvents.SettingsChanged, "pause releases only pending windows, closes prompts and stops polling");
        settings.Paused = false;
        workspace.Apps = [new RunningApp(other, "Café", true, false)];
        guard.Configure(settings);
        workspace.CanReveal = false;
        rule.Enabled = false;
        guard.Configure(settings);
        check(guard.RevealFailed && guard.PendingCount == 0, "a failed reveal during a settings change is reported without leaving a stale prompt");
        rule.Enabled = workspace.CanReveal = true;
        workspace.CanHide = false;
        workspace.Apps = [new RunningApp(other, "Café", true, false, FinishedLaunching: false)];
        guard.Configure(settings);
        check(!guard.HideFailed && guard.PendingCount == 0, "a newly launching app is retried without a spurious error or prompt");
        workspace.Apps = [new RunningApp(other, "Café", false, true)];
        guard.Tick();
        check(!guard.HideFailed && guard.PendingCount == 1, "late hide confirmation opens the pending prompt");
        guard.Cancel(requests[^1].RequestId);
        guard.Tick();
        check(guard.PendingCount == 0, "an already hidden window cannot open another prompt");
        workspace.Apps = [new RunningApp(other, "Café", true, false, FinishedLaunching: false)];
        guard.Configure(settings);
        clock.Now = clock.Now.AddSeconds(3);
        guard.Tick();
        guard.Tick();
        check(guard.HideFailed && guard.PendingCount == 0 && log.Count(x => x.Event == LogEvents.HideFailed) == 1,
            "failed hide is reported once without a false success prompt");
        settings.LockedApps.Clear();
        guard.Configure(settings);
        check(!guard.HideFailed && !guard.Monitoring, "removing last rule releases monitoring state");
    }

    private static bool Refuses(Action operation)
    {
        try { operation(); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return true; }
    }

    internal static void Folders(Action<bool, string> check, string root)
    {
        string home = Path.Combine(root, "test-home");
        string folder = Path.Combine(home, "Documents", "My files");
        var dir = new MockDirectory();
        var manager = new ConfigManager();
        var folders = new MacFolders(manager, home, _ => dir);

        foreach (var rejected in new[] { home, Path.GetPathRoot(home)!, Path.Combine(home, "Library", "Settings"),
                 Path.Combine(home, "Documents"), Path.Combine(home, ".ssh", "data"), Path.Combine(home, "Example.app", "Contents") })
            check(!MacFolders.Allowed(rejected, home), $"reject protected location ({Path.GetFileName(rejected)})");
        check(MacFolders.Allowed(folder, home), "ordinary subfolder is eligible");
        var initial = dir.Current;
        dir.BeforeLock = () =>
        {
            var record = ConfigStore.Load().Folders.Single();
            check(record.LockPending && record.MacPermission == dir.Current, "original mode and identity are durable before permission changes");
        };
        folders.Lock(folder, add: true);
        check(dir.Current.Mode == 0 && folders.List().Folders.Single().Locked, "folder locks immediately");
        check(Refuses(() => folders.Lock(Path.Combine(folder, "nested"), add: true)), "nested protection refused");
        var reopened = new MacFolders(new ConfigManager(), home, _ => dir);
        reopened.Unlock(folder);
        check(dir.Current == initial && reopened.List().Folders.Single().RelockInSeconds != null, "restarting retains exact permission restoration data");
        check(Refuses(() => reopened.Lock(folder, add: true)) && !reopened.HasProblems, "duplicate add does not create a spurious permission warning");
        reopened.Relock(all: false);
        check(dir.Current == initial, "duplicate add cannot shorten the unlock timer");
        manager = new ConfigManager();
        folders = new MacFolders(manager, home, _ => dir);
        manager.UpdateFolders(list => { list[0].UnlockedAtUtc = DateTime.UtcNow.AddHours(-1); return (true, 0); });
        folders.Relock(all: false);
        check(dir.Current.Mode == 0, "expired folder automatically relocks");
        dir.Current = new MacPermission("replacement", 448);
        check(Refuses(() => folders.Unlock(folder, remove: true)) && dir.Current.Mode == 448
            && ConfigStore.Load().Folders.Count == 1, "identity mismatch never changes a different directory or forgets recovery data");
        var count = LogStore.ReadPage(0, 0).Total;
        folders.Relock(false);
        folders.Relock(false);
        check(folders.HasProblems && LogStore.ReadPage(0, 0).Total == count, "persistent permission error shown without flooding activity");
        dir.Current = initial with { Mode = 0 };
        folders.Unlock(folder, remove: true);
        check(dir.Current == initial && !folders.HasProblems && ConfigStore.Load().Folders.Count == 0, "remove restores original mode and retires the journal");
        dir.FailApply = dir.FailRestore = true;
        check(Refuses(() => folders.Lock(folder, add: true)) && dir.Current == initial && ConfigStore.Load().Folders.Count == 0,
            "failed write before a mode change does not leave a false recovery record");
        dir.FailApply = dir.FailRestore = false;
        dir.FailVerify = true;
        check(Refuses(() => folders.Lock(folder, add: true)) && dir.Current == initial && !ConfigStore.Load().Folders.Any(),
            "incompatible file system rolls back instead of reporting protection");
        dir.FailRestore = true;
        check(Refuses(() => folders.Lock(folder, add: true)) && ConfigStore.Load().Folders.Single().LockPending,
            "rollback failure preserves the pending recovery record");
        dir.FailRestore = dir.FailVerify = false;
        folders.Unlock(folder, remove: true);
        check(dir.Current == initial, "pending operation remains recoverable");
        if (OperatingSystem.IsMacOS()) NativeMac(check);
    }

    [SupportedOSPlatform("macos")]
    private static void NativeMac(Action<bool, string> check)
    {
        check(new MacWorkspace().Snapshot().All(a => a.Instance.Pid != Environment.ProcessId), "AppKit enumerates regular apps without targeting the agent");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string container = Path.Combine(home, "AppLock-Disposable-" + Guid.NewGuid().ToString("N"));
        string test = Path.Combine(container, "Protected");
        var testDir = Directory.CreateDirectory(test);
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        testDir.UnixFileMode = mode;
        var proof = Path.Combine(test, "文档.txt");
        var link = test + "-link";
        try
        {
            File.WriteAllText(proof, "AppLock temporary fixture");
            var folders = new MacFolders(new ConfigManager(), home, path => new DarwinDirectory(path));
            Directory.CreateSymbolicLink(link, test);
            check(Refuses(() => folders.Lock(link, add: true)) && File.GetUnixFileMode(test) == mode,
                "Darwin refuses a symbolic link without changing its target");
            folders.Lock(test, add: true);
            check(File.GetUnixFileMode(test) == 0 && !File.Exists(proof), "Darwin prevents access to the contents");
            var recovered = new MacFolders(new ConfigManager(), home, path => new DarwinDirectory(path));
            recovered.Relock(all: true);
            check(!recovered.HasProblems && recovered.List().Folders.Single().Locked, "Darwin reopens mode 000 with a fresh manager");
            // Some volumes prohibit renaming mode 000 directories. Replace the
            // accessible parent to simulate a different volume at the same path.
            var moved = container + "-moved";
            Directory.Move(container, moved);
            try
            {
                Directory.CreateDirectory(test);
                File.SetUnixFileMode(test, 0);
                check(Refuses(() => recovered.Unlock(test, remove: true)) && File.GetUnixFileMode(test) == 0
                    && ConfigStore.Load().Folders.Count == 1, "Darwin refuses a substituted directory and retains the original journal");
            }
            finally
            {
                if (Directory.Exists(test))
                {
                    File.SetUnixFileMode(test, mode);
                    Directory.Delete(test);
                }
                if (Directory.Exists(container)) Directory.Delete(container);
                Directory.Move(moved, container);
            }
            recovered.Unlock(test);
            check(File.GetUnixFileMode(test) == mode, "Darwin recovery reopens the locked folder and restores the mode");
            recovered.Relock(all: true);
            check(File.GetUnixFileMode(test) == 0, "Darwin locks an unlocked folder again at session end");
            new MacFolders(new ConfigManager(), home, path => new DarwinDirectory(path)).Unlock(test, remove: true);
            check(File.GetUnixFileMode(test) == mode && File.ReadAllText(proof) == "AppLock temporary fixture"
                && ConfigStore.Load().Folders.Count == 0, "Darwin removal preserves data and the original permissions across restarts");
            Console.WriteLine("PASS native AppKit and Darwin directory recovery");
        }
        finally
        {
            File.SetUnixFileMode(test, mode);
            if (new DirectoryInfo(link).LinkTarget != null) Directory.Delete(link);
            File.Delete(proof);
            Directory.Delete(test);
            Directory.Delete(container);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

internal sealed class Workspace : IMacWorkspace
{
    public List<RunningApp> Apps = [];
    public readonly List<AppInstance> Hidden = [], Revealed = [];
    public bool CanHide = true, CanReveal = true;
    public IReadOnlyList<RunningApp> Snapshot() => Apps;
    public bool Hide(AppInstance id) { Hidden.Add(id); return CanHide; }
    public Task<bool> RevealAsync(AppInstance id) { Revealed.Add(id); return Task.FromResult(CanReveal); }
}

internal sealed class MockDirectory : IDirectoryHandle
{
    public MacPermission Current = new(Guid.NewGuid().ToString(), 488);
    public Action? BeforeLock;
    public bool FailApply, FailVerify, FailRestore;
    public MacPermission Read() => Current;
    public bool CanTraverse => FailVerify || Current.Mode != 0;
    public void Apply(int mode)
    {
        if (mode == 0) BeforeLock?.Invoke();
        if (mode == 0 && FailApply) throw new IOException("simulated lock denial");
        if (mode != 0 && FailRestore) throw new IOException("simulated restore failure");
        Current = Current with { Mode = mode };
    }
    public void Dispose() { }
}
