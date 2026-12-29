using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Lock.Core.Models;
using Lock.Core.Native;
using Lock.Platforms.Mac;

namespace Lock.Services;

internal sealed record Candidate(string Name, string Path, string? Source = null, bool Foreground = false)
{
    public LockedApp Rule()
    {
        var name = System.IO.Path.GetFileName(Path).ToLowerInvariant();
        bool alias = OperatingSystem.IsWindows() && AppCatalog.IsLauncher(Path);
        return new LockedApp { DisplayName = Name.Length > 256 ? Name[..256] : Name, ExeName = name,
            FullPath = Path, MatchMode = alias ? MatchMode.ExeName : MatchMode.FullPath };
    }
}

internal static class AppCatalog
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppLock.exe", "AppLock.Service.exe", "SysGuardSvc.exe", "AppLock.app", "Finder.app",
        "explorer.exe", "winlogon.exe", "csrss.exe", "lsass.exe", "wininit.exe", "services.exe",
        "svchost.exe", "dwm.exe", "conhost.exe", "smss.exe", "fontdrvhost.exe", "sihost.exe", "taskmgr.exe",
    };

    public static bool Allowed(string path) => Path.IsPathFullyQualified(path)
        && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && !ReservedNames.Contains(Path.GetFileName(path))
        && !string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
        && (OperatingSystem.IsMacOS() ? path.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
           && !path.StartsWith("/System/Library/", StringComparison.OrdinalIgnoreCase)
           && !AppContext.BaseDirectory.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)
            : path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

    public static bool IsLauncher(string path)
    {
        if (path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) && new FileInfo(path).Length == 0; }
        catch (Exception) { return false; }
    }

    public static async Task<IReadOnlyList<Candidate>> GetAsync(bool running)
    {
        if (OperatingSystem.IsMacOS() && running)
            return new MacWorkspace().Snapshot().Where(a => Allowed(a.Instance.Path))
                .Select(a => new Candidate(a.Name, a.Instance.Path)).DistinctBy(c => c.Path)
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return await Task.Run(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                if (running) return RunningWindows();
                return InstalledWindows();
            }
            return InstalledMac();
        });
    }

    public static async Task<List<Candidate>> BrowseAsync(Window owner)
    {
        var mac = OperatingSystem.IsMacOS();
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true, Title = T("ChooseApps"),
            FileTypeFilter = [new FilePickerFileType(T("Applications"))
            {
                Patterns = [mac ? "*.app" : "*.exe"], AppleUniformTypeIdentifiers = ["com.apple.application-bundle"],
            }],
        });
        var selected = new List<Candidate>();
        foreach (var file in files)
        {
            using (file)
            {
                var path = file.TryGetLocalPath()?.TrimEnd(Path.DirectorySeparatorChar);
                if (path == null || !Allowed(path))
                {
                    await DialogMessage(owner, path);
                    continue;
                }
                selected.Add(new Candidate(mac ? Path.GetFileNameWithoutExtension(path) : Description(path), path));
            }
        }
        return selected;
    }

    private static Task DialogMessage(Window owner, string? path) => Views.Dialog.Info(owner,
        path != null && ReservedNames.Contains(Path.GetFileName(path)) ? T("Self") : T("InvalidApp"));

    private static List<Candidate> InstalledMac()
    {
        var results = new List<Candidate>();
        string[] roots = ["/Applications", "/System/Applications", Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications")];
        foreach (var root in roots) Visit(root, 0);
        return results.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        void Visit(string dir, int depth)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                foreach (var child in new DirectoryInfo(dir).EnumerateDirectories("*", new EnumerationOptions
                         { AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                {
                    if (child.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Allowed(child.FullName)) results.Add(new Candidate(Path.GetFileNameWithoutExtension(child.Name), child.FullName));
                    }
                    else if (depth < 2) Visit(child.FullName, depth + 1);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<Candidate> InstalledWindows() => InstalledAppScanner.Scan()
        .Where(a => a.ExePath != null && Allowed(a.ExePath))
        .Select(a => new Candidate(a.Name, a.ExePath!, a.Source)).ToList();

    [SupportedOSPlatform("windows")]
    private static List<Candidate> RunningWindows()
    {
        var results = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        var os = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId || p.SessionId != session) continue;
                    var path = NativeMethods.GetProcessImagePath((uint)p.Id);
                    if (path == null || !Allowed(path) || path.StartsWith(os, StringComparison.OrdinalIgnoreCase)) continue;
                    var visible = p.MainWindowHandle != 0;
                    if (results.TryGetValue(path, out var old) && (old.Foreground || !visible)) continue;
                    results[path] = new Candidate(Description(path), path, Foreground: visible);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException or IOException)
                { /* The process exited or is not accessible to this user. */ }
            }
        }
        return results.Values.OrderByDescending(a => a.Foreground).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string Description(string path)
    {
        try
        {
            if (FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 } description)
                return description;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { }
        return Path.GetFileNameWithoutExtension(path);
    }
}
