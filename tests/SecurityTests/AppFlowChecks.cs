using System.Diagnostics;
using System.Threading.Channels;
using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Native;
using Lock.Service;
using Lock.Services;

internal static class AppFlowChecks
{
    // Use a unique copy of our own apphost, never an installed application or a shared dotnet host.
    internal static async Task Run(LockEngine engine, ServiceClient client, Action<bool, string> check)
    {
        var host = Path.Combine(AppContext.BaseDirectory, "AppLock.SecurityTests.exe");
        var path = Path.Combine(AppContext.BaseDirectory, $"AppLock.Probe.{Guid.NewGuid():N}.exe");
        var file = Path.GetFileName(path);
        var prompts = Channel.CreateUnbounded<UnlockRequestEvent>();
        var closed = Channel.CreateUnbounded<UnlockClosedEvent>();
        var timeout = TimeSpan.FromSeconds(6);
        void OnRequest(UnlockRequestEvent e) => prompts.Writer.TryWrite(e);
        void OnClose(UnlockClosedEvent e) => closed.Writer.TryWrite(e);
        client.UnlockRequested += OnRequest;
        client.UnlockClosed += OnClose;
        File.Copy(host, path);
        try
        {
            var rule = new LockedApp { ExeName = file, FullPath = path };
            var settings = new LockSettings { LockedApps = [rule] };
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileName(Environment.ProcessPath!).ToUpperInvariant() };
            var found = new Dictionary<uint, long>();
            var snapshot = new ProcessSnapshot();
            snapshot.Read(names, null, found);
            var self = (uint)Environment.ProcessId;
            check(found.TryGetValue(self, out var created) && NativeMethods.GetProcessCreationTime(self) == created,
                "Windows snapshot filters names case-insensitively and keeps creation identity");
            snapshot.Read(new(StringComparer.OrdinalIgnoreCase), null, found);
            check(found.Count == 0, "empty snapshot resets all existing identities");
            snapshot.ReadLegacy(null, found);
            check(found.TryGetValue(self, out var initial) && initial == created, "legacy Windows can also read the live process identity");
            found[self] = created - 1;
            for (int i = 0; i < 4; i++)
            {
                var current = new Dictionary<uint, long>();
                snapshot.ReadLegacy(found, current);
                found = current;
            }
            check(found[self] == created, "legacy Windows refreshes reused process IDs within four samples");
            check((await client.SetSettingsAsync(new LockSettings())).Ok, "monitor starts idle with no active rules");
            engine.Start();

            foreach (var action in new[] { "wrong-path", "password", "pause", "disable", "remove", "cancel", "limit" })
            {
                var other = settings.Copy();
                if (action == "wrong-path") other.LockedApps[0].FullPath = Path.Combine(AppContext.BaseDirectory, "other", file);
                if (action == "remove") other.LockedApps[0].MatchMode = MatchMode.ExeName;
                check((await client.SetSettingsAsync(other)).Ok, $"save isolated launch rule ({action})");
                var signal = @"Local\AppLock.Probe." + Guid.NewGuid().ToString("N");
                using var gate = new EventWaitHandle(false, EventResetMode.ManualReset, signal);
                var timer = Stopwatch.StartNew();
                using var process = Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--await-release", signal },
                })!;
                try
                {
                    if (action == "wrong-path")
                    {
                        await Task.Delay(250);
                        gate.Set();
                        await process.WaitForExitAsync().WaitAsync(timeout);
                        check(process.ExitCode == 0 && engine.PendingCount == 0 && !prompts.Reader.TryPeek(out _),
                            "same name at a different full path is left alone");
                        continue;
                    }
                    var request = await prompts.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                    Console.WriteLine($"MEASURE launch to prompt ({action}) {timer.Elapsed.TotalMilliseconds:F1} ms");
                    check(string.Equals(request.FullPath, path, StringComparison.OrdinalIgnoreCase) && engine.PendingCount == 1,
                        $"new launch promptly opens exactly one prompt ({action})");
                    gate.Set();
                    await Task.Delay(200);
                    check(!process.HasExited && !prompts.Reader.TryPeek(out _), $"process remains suspended without duplicate prompts ({action})");
                    if (action == "password")
                    {
                        var failed = await client.UnlockAttemptAsync(request.RequestId, "incorrect");
                        check(failed.Data is { Success: false, Remaining: 2 } && !process.HasExited, "wrong password does not resume the process");
                        other.FolderRelockMinutes++;
                        check((await client.SetSettingsAsync(other)).Ok && engine.PendingCount == 1, "unrelated settings keep the existing prompt");
                        check((await client.UnlockAttemptAsync(request.RequestId, "test1234")).Data?.Success == true, "correct password resumes the process");
                    }
                    else if (action == "cancel")
                    {
                        await client.UnlockCancelAsync(request.RequestId);
                    }
                    else if (action == "limit")
                    {
                        for (var remaining = settings.MaxAttempts - 1; remaining >= 0; remaining--)
                        {
                            var reply = await client.UnlockAttemptAsync(request.RequestId, "invalid");
                            check(reply.Data is { Success: false } && reply.Data.Remaining == remaining, "remaining attempts decrease once per reply");
                        }
                        var end = await closed.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                        check(end.RequestId == request.RequestId && end.Reason == LogEvents.AttemptsExceeded,
                            "attempt limit closes the correct prompt");
                    }
                    else
                    {
                        if (action == "pause") other.Paused = true;
                        if (action == "disable") other.LockedApps[0].Enabled = false;
                        if (action == "remove") other.LockedApps.Clear();
                        check((await client.SetSettingsAsync(other)).Ok, $"apply {action} during an active prompt");
                        var end = await closed.Reader.ReadAsync().AsTask().WaitAsync(timeout);
                        check(end.RequestId == request.RequestId && end.Reason == LogEvents.SettingsChanged, $"obsolete prompt is closed ({action})");
                        await client.UnlockCancelAsync(request.RequestId);
                    }
                    await process.WaitForExitAsync().WaitAsync(timeout);
                    check(engine.PendingCount == 0 && (action is "cancel" or "limit" ? process.ExitCode != 0 : process.ExitCode == 0),
                        $"requested process reaches the expected exit state ({action})");
                }
                finally
                {
                    if (!process.HasExited) process.Kill();
                    await process.WaitForExitAsync().WaitAsync(timeout);
                }
            }
        }
        finally
        {
            client.UnlockRequested -= OnRequest;
            client.UnlockClosed -= OnClose;
            await client.SetSettingsAsync(new LockSettings());
            // A terminated process can signal exit just before Windows releases
            // its executable image. Only retry a transient lock on our copy.
            for (var attempt = 0; ; attempt++)
            {
                try { File.Delete(path); break; }
                catch (Exception e) when (attempt < 20 && (e is UnauthorizedAccessException
                    || e is IOException && (e.HResult & 0xffff) is 32 or 33))
                {
                    await Task.Delay(100);
                }
            }
        }
    }
}
