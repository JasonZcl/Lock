using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Threading;
using Lock.Core.Models;
using Lock.Core.Services;
using Lock.Platforms.Mac;
using Lock.Views;

[SupportedOSPlatform("macos")]
internal static class MacWindowCheck
{
    public static void Run(string root)
    {
        string bundle = Path.Combine(root, "WindowProbe.app");
        string contents = Path.Combine(bundle, "Contents");
        var binary = Path.Combine(Directory.CreateDirectory(Path.Combine(contents, "MacOS")).FullName, "WindowProbe");
        File.WriteAllText(Path.Combine(contents, "Info.plist"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
              <key>CFBundleIdentifier</key><string>com.zhaoconglin.windowprobe</string>
              <key>CFBundleExecutable</key><string>WindowProbe</string>
              <key>CFBundleName</key><string>WindowProbe</string>
              <key>CFBundlePackageType</key><string>APPL</string>
            </dict></plist>
            """);
        using var compiler = Process.Start(new ProcessStartInfo("/usr/bin/xcrun")
        {
            ArgumentList = { "clang", "-framework", "AppKit", Path.Combine(AppContext.BaseDirectory, "WindowProbe.m"), "-o", binary }
        })!;
        compiler.WaitForExit();
        if (compiler.ExitCode != 0) throw new InvalidOperationException("Could not compile the AppKit test window");
        // Drive the same native event queue, timer and password window as the
        // desktop app. Manually pumping CFRunLoop does not dispatch all UI events.
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var test = new TaskCompletionSource();
        Dispatcher.UIThread.Post(async () =>
        {
            try { await ExerciseAsync(root, bundle); test.TrySetResult(); }
            catch (Exception e) { test.TrySetException(e); }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (!test.Task.IsCompleted) throw new TimeoutException("AppKit test did not finish");
        test.Task.GetAwaiter().GetResult();
    }

    private static async Task ExerciseAsync(string root, string bundle)
    {
        if (ConfigStore.DataDirectory != root || File.Exists(ConfigStore.ConfigPath) || File.Exists(ConfigStore.BackupPath))
            throw new InvalidOperationException("Window test requires its own empty configuration");
        var workspace = new MacWorkspace();
        using var client = new MacClient(action => Dispatcher.UIThread.Post(action), workspace,
            _ => throw new InvalidOperationException("The window test must not access folders"));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Connected += () => ready.TrySetResult();
        client.Start();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var password = Guid.NewGuid().ToString("N");
        if (!(await client.SetupAsync(password)).Ok || !(await client.LoginAsync(password)).Ok)
            throw new InvalidOperationException("Could not initialize disposable test credentials");

        AccessWindow? prompt = null;
        int requests = 0;
        client.UnlockRequested += request =>
        {
            requests++;
            prompt = new AccessWindow(client, AccessMode.Unlock, request) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
            prompt.Show();
            prompt.Activate();
        };
        client.UnlockClosed += _ => prompt?.EndRequest();

        async Task Apply(LockSettings settings)
        {
            var change = await client.SetSettingsAsync(settings);
            if (!change.Ok) throw new InvalidOperationException($"Test rule failed ({change.Error})");
        }
        static LockSettings Rule(string path) => new()
        {
            LockedApps = [new LockedApp { ExeName = "WindowProbe.app", FullPath = path }]
        };

        async Task<string> TestLaunch(string? protectedPath)
        {
            var finished = Path.Combine(root, "finished");
            if (protectedPath != null)
            {
                File.Delete(finished);
                await Apply(Rule(protectedPath));
            }
            // Launch Services assigns the launch date used to verify process identity.
            using var app = Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-n", "-W", bundle } })!;
            var diagnostic = Path.Combine(root, "diagnostic");
            string ReadProbe() => File.Exists(diagnostic) ? File.ReadAllText(diagnostic) : "";
            async Task<RunningApp> WaitFor(bool hidden, [CallerLineNumber] int line = 0)
            {
                var sw = Stopwatch.StartNew();
                // Require a fresh heartbeat from the actual window as well as the
                // external NSRunningApplication snapshot. Neither alone is sufficient.
                var previous = ReadProbe();
                var expected = hidden ? "hidden=1 visible=0" : "hidden=0 visible=1";
                RunningApp? instance = null;
                while (sw.Elapsed < TimeSpan.FromSeconds(10))
                {
                    if (app.HasExited) throw new InvalidOperationException($"Test window exited ({app.ExitCode})");
                    await Task.Delay(50);
                    Dispatcher.UIThread.VerifyAccess();
                    instance = workspace.Snapshot().FirstOrDefault(x =>
                        x.Instance.Path == bundle || x.Instance.Path == "/private" + bundle);
                    var report = ReadProbe();
                    if (instance is { FinishedLaunching: true } && instance.Hidden == hidden &&
                        (prompt?.IsVisible == true) == hidden && client.ConnectionError == null &&
                        report != previous && report.StartsWith($"pid={instance.Instance.Pid} ", StringComparison.Ordinal) &&
                        report.EndsWith(expected, StringComparison.Ordinal)) return instance;
                }
                throw new TimeoutException($"Line {line} expected hidden={hidden}, ready={instance?.FinishedLaunching}, " +
                    $"snapshot={instance?.Hidden}, prompts={requests}, open={prompt?.IsVisible}, error={client.ConnectionError}. {ReadProbe()}");
            }
            try
            {
                if (protectedPath == null)
                {
                    var target = await WaitFor(hidden: false);
                    protectedPath = target.Instance.Path;
                    await Apply(Rule(protectedPath));
                    await WaitFor(hidden: true);
                    if (requests != 1 || prompt == null) throw new InvalidOperationException("Expected one password prompt");
                    await UiChecks.SubmitAppPassword(prompt, "intentionally-wrong");
                    await WaitFor(hidden: true);
                    await UiChecks.SubmitAppPassword(prompt, password);
                    if (!prompt.Successful) throw new InvalidOperationException("Correct password rejected");
                    await WaitFor(hidden: false);
                    if (workspace.Hide(target.Instance with { LaunchTime = target.Instance.LaunchTime + 1 }))
                        throw new InvalidOperationException("Mismatched launch identity accepted");
                    await Apply(new LockSettings());
                    Console.WriteLine("PASS protect a running app, reject wrong password and restore the approved instance");
                }
                else
                {
                    await WaitFor(hidden: true);
                    var settings = Rule(protectedPath);
                    settings.Paused = true;
                    await Apply(settings);
                    await WaitFor(hidden: false);
                    if (requests != 2 || (await client.GetStatusAsync()).Data?.PendingCount != 0)
                        throw new InvalidOperationException("Pause failed to close exactly one pending request");
                    Console.WriteLine("PASS native AppKit cold launch, hide and pause");
                }
                return protectedPath;
            }
            finally
            {
                prompt?.EndRequest();
                File.WriteAllText(finished, "");
                if (!app.WaitForExit(5000))
                {
                    app.Kill();
                    throw new TimeoutException("The disposable window did not exit");
                }
            }
        }

        var path = await TestLaunch(null);
        await TestLaunch(path);
    }
}
