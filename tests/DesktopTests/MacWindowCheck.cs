using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Lock.Core.Models;
using Lock.Platforms.Mac;

[SupportedOSPlatform("macos")]
internal static class MacWindowCheck
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private static readonly nint Mode = Marshal.ReadIntPtr(NativeLibrary.GetExport(
        NativeLibrary.Load(CoreFoundation), "kCFRunLoopDefaultMode"));

    [DllImport(CoreFoundation)]
    private static extern int CFRunLoopRunInMode(nint mode, double seconds, byte returnAfterSourceHandled);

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
        // Finder starts regular apps via Launch Services. Directly executing
        // Contents/MacOS/... may leave NSRunningApplication.launchDate unset.
        using var app = Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-n", "-W", bundle } })!;
        try
        {
            var workspace = new MacWorkspace();
            RunningApp WaitFor(bool hidden, MacAppGuard? monitor = null)
            {
                var sw = Stopwatch.StartNew();
                RunningApp? instance = null;
                while (sw.Elapsed < TimeSpan.FromSeconds(10))
                {
                    if (app.HasExited) throw new InvalidOperationException($"Test window exited ({app.ExitCode})");
                    CFRunLoopRunInMode(Mode, monitor == null ? 0.05 : 0.25, 0);
                    monitor?.Tick();
                    instance = workspace.Snapshot().FirstOrDefault(x =>
                        x.Instance.Path == bundle || x.Instance.Path == "/private" + bundle);
                    if (instance?.Hidden == hidden) return instance;
                }
                var diagnostic = Path.Combine(root, "diagnostic");
                var reason = File.Exists(diagnostic) ? File.ReadAllText(diagnostic) : "No window created";
                throw new TimeoutException($"Expected hidden={hidden}, ready={instance?.FinishedLaunching}, hideFailed={monitor?.HideFailed}. {reason}");
            }

            var target = WaitFor(hidden: false);
            var guard = new MacAppGuard(workspace, _ => { }, TimeProvider.System);
            string? challenge = null;
            guard.Requested += request => challenge = request.RequestId;
            var settings = new LockSettings { LockedApps = [new LockedApp
            {
                ExeName = "WindowProbe.app", FullPath = target.Instance.Path
            }] };
            guard.Configure(settings);
            WaitFor(hidden: true, guard);
            if (challenge == null || guard.HideFailed) throw new InvalidOperationException("Window hidden without a valid prompt");
            if (guard.AttemptAsync(challenge, () => Task.FromResult(false)).GetAwaiter().GetResult().Success)
                throw new InvalidOperationException("Incorrect password accepted");
            WaitFor(hidden: true);
            var result = guard.AttemptAsync(challenge, () => Task.FromResult(true));
            var watch = Stopwatch.StartNew();
            while (!result.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                CFRunLoopRunInMode(Mode, 0.05, 0);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            if (!result.IsCompleted || !result.GetAwaiter().GetResult().Success)
                throw new InvalidOperationException("Correct password could not restore the test window");
            WaitFor(hidden: false);
            if (workspace.Hide(target.Instance with { LaunchTime = target.Instance.LaunchTime + 1 }))
                throw new InvalidOperationException("Mismatched launch identity accepted");
            guard.Configure(new LockSettings());
            guard.Configure(settings);
            WaitFor(hidden: true, guard);
            settings.Paused = true;
            guard.Configure(settings);
            WaitFor(hidden: false);
            if (guard.RevealFailed || guard.PendingCount != 0) throw new InvalidOperationException("Pause failed to close the request");
            Console.WriteLine("PASS native AppKit window visibility, identity, password and pause");
        }
        finally
        {
            File.WriteAllText(Path.Combine(root, "finished"), "");
            if (!app.WaitForExit(5000)) app.Kill();
        }
    }
}
