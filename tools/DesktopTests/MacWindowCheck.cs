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
        using var app = Process.Start(new ProcessStartInfo(binary) { UseShellExecute = false })!;
        try
        {
            var workspace = new MacWorkspace();
            RunningApp WaitFor(bool hidden)
            {
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed < TimeSpan.FromSeconds(10))
                {
                    if (app.HasExited) throw new InvalidOperationException($"Test window exited ({app.ExitCode})");
                    CFRunLoopRunInMode(Mode, 0.05, 0);
                    var instance = workspace.Snapshot().FirstOrDefault(x => x.Instance.Pid == app.Id);
                    if (instance?.Hidden == hidden) return instance;
                }
                throw new TimeoutException($"AppKit did not report the expected window state (hidden={hidden})");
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
            if (challenge == null || guard.HideFailed) throw new InvalidOperationException("AppKit could not hide the test window");
            WaitFor(hidden: true);
            if (guard.AttemptAsync(challenge, () => Task.FromResult(false)).GetAwaiter().GetResult().Success)
                throw new InvalidOperationException("Incorrect password accepted");
            WaitFor(hidden: true);
            if (!guard.AttemptAsync(challenge, () => Task.FromResult(true)).GetAwaiter().GetResult().Success)
                throw new InvalidOperationException("Correct password could not restore the test window");
            WaitFor(hidden: false);
            if (workspace.Hide(target.Instance with { LaunchTime = target.Instance.LaunchTime + 1 }))
                throw new InvalidOperationException("Mismatched launch identity accepted");
            guard.Configure(new LockSettings());
            guard.Configure(settings);
            WaitFor(hidden: true);
            settings.Paused = true;
            guard.Configure(settings);
            WaitFor(hidden: false);
            if (guard.RevealFailed || guard.PendingCount != 0) throw new InvalidOperationException("Pause failed to close the request");
            Console.WriteLine("PASS native AppKit window visibility, identity, password and pause");
        }
        finally
        {
            if (!app.HasExited) app.Kill();
            app.WaitForExit(5000);
        }
    }
}
