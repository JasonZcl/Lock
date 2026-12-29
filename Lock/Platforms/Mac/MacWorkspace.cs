using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Lock.Platforms.Mac;

internal readonly record struct AppInstance(int Pid, long LaunchTime, string Path);
internal sealed record RunningApp(AppInstance Instance, string Name, bool Active, bool Hidden, bool FinishedLaunching = true);

internal interface IMacWorkspace
{
    IReadOnlyList<RunningApp> Snapshot();
    bool Hide(AppInstance id);
    Task<bool> RevealAsync(AppInstance id);
}

/// <summary>AppKit operates on the main run loop. Never cache borrowed Objective-C references across ticks.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacWorkspace : IMacWorkspace
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly nint WorkspaceClass;
    private static readonly nint AppClass;
    private static readonly Dictionary<string, nint> Selectors = new(StringComparer.Ordinal);

    static MacWorkspace()
    {
        // Headless validation and early icon requests can precede AppKit initialization.
        NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        WorkspaceClass = objc_getClass("NSWorkspace");
        AppClass = objc_getClass("NSRunningApplication");
        if (WorkspaceClass == 0 || AppClass == 0) throw new InvalidOperationException("MacWorkspaceError");
    }

    private static nint Sel(string name)
    {
        if (!Selectors.TryGetValue(name, out var ptr)) Selectors[name] = ptr = sel_registerName(name);
        return ptr;
    }

    private static nint Get(nint obj, string name) => Send(obj, Sel(name));
    private static string? Text(nint obj) => Marshal.PtrToStringUTF8(Get(obj, "UTF8String"));

    public IReadOnlyList<RunningApp> Snapshot()
    {
        using var pool = new Pool();
        var apps = Get(Get(WorkspaceClass, "sharedWorkspace"), "runningApplications");
        if (apps == 0) throw new InvalidOperationException("MacWorkspaceError");
        var result = new List<RunningApp>();
        var count = (int)Get(apps, "count");
        for (var i = 0; i < count; i++)
        {
            var app = SendArg(apps, Sel("objectAtIndex:"), i);
            if (Identify(app) is not { } instance) continue;
            var name = Text(Get(app, "localizedName")) ?? Path.GetFileNameWithoutExtension(instance.Path);
            result.Add(new RunningApp(instance, name, Flag(app, Sel("isActive")), Flag(app, Sel("isHidden")),
                Flag(app, Sel("isFinishedLaunching"))));
        }
        return result;
    }

    private static AppInstance? Identify(nint app)
    {
        // NSApplicationActivationPolicyRegular = 0. Skip agents, the shell and this app.
        if (app == 0 || Get(app, "activationPolicy") != 0 || Flag(app, Sel("isTerminated"))) return null;
        int pid = (int)Get(app, "processIdentifier");
        if (pid <= 0 || pid == Environment.ProcessId) return null;
        var path = Text(Get(Get(app, "bundleURL"), "path"));
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/System/Library/", StringComparison.OrdinalIgnoreCase)
            || Text(Get(app, "bundleIdentifier")) is "com.apple.finder" or "com.zhaoconglin.applock") return null;
        var date = Get(app, "launchDate");
        if (date == 0) return null;
        return new AppInstance(pid, BitConverter.DoubleToInt64Bits(DoubleValue(date, Sel("timeIntervalSinceReferenceDate"))), path);
    }

    public bool Hide(AppInstance id) => SetVisible(id, false);
    public async Task<bool> RevealAsync(AppInstance id)
    {
        if (SetVisible(id, true)) return true;
        // Like hide(), unhide() may complete on the following run-loop turn.
        // Recheck the same instance without issuing more activation requests.
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(50);
            var current = Snapshot().FirstOrDefault(app => app.Instance == id);
            if (current == null) return false;
            if (!current.Hidden) return true;
        }
        return false;
    }

    private static bool SetVisible(AppInstance id, bool visible)
    {
        using var pool = new Pool();
        var app = SendArg(AppClass, Sel("runningApplicationWithProcessIdentifier:"), id.Pid);
        if (Identify(app) != id) return false;
        if (!visible) return Flag(app, Sel("isHidden")) || Flag(app, Sel("hide"));
        var shown = !Flag(app, Sel("isHidden")) || Flag(app, Sel("unhide"));
        return FlagArg(app, Sel("activateWithOptions:"), 0) || shown;
    }

    public static byte[]? Icon(string path)
    {
        using var pool = new Pool();
        var name = StringArg(objc_getClass("NSString"), Sel("stringWithUTF8String:"), path);
        var image = SendArg(Get(WorkspaceClass, "sharedWorkspace"), Sel("iconForFile:"), name);
        var tiff = Get(image, "TIFFRepresentation");
        if (tiff == 0) return null;
        var rep = SendArg(objc_getClass("NSBitmapImageRep"), Sel("imageRepWithData:"), tiff);
        var png = SendPair(rep, Sel("representationUsingType:properties:"), 4, Get(objc_getClass("NSDictionary"), "dictionary"));
        var length = (long)Get(png, "length");
        if (length is <= 0 or > 4_194_304) return null;
        var bytes = new byte[length];
        Marshal.Copy(Get(png, "bytes"), bytes, 0, bytes.Length);
        return bytes;
    }

    private sealed class Pool : IDisposable
    {
        private readonly nint _pool = objc_autoreleasePoolPush();
        public void Dispose() => objc_autoreleasePoolPop(_pool);
    }

    [DllImport(ObjC)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendArg(nint obj, nint sel, nint value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendPair(nint obj, nint sel, nint a, nint b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint StringArg(nint obj, nint sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern double DoubleValue(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Flag(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool FlagArg(nint obj, nint sel, nint value);
}
