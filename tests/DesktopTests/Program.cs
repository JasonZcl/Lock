using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lock;
using Lock.Core.Models;
using Lock.Core.Services;
using Lock.Platforms.Mac;
using Lock.Services;
using Lock.Views;
using Page = Lock.Views.Page;

using var temp = new TestDirectory();
var root = temp.Root;
Environment.SetEnvironmentVariable("APPLOCK_DATA", root);
if (args is ["--native-window"])
{
    if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("This check requires macOS");
    Lock.Program.BuildAvaloniaApp().SetupWithoutStarting();
    MacWindowCheck.Run(root);
    return;
}
var output = Path.GetFullPath(args.Length == 0 ? Path.Combine("build", "screens") : args[0]);
Directory.CreateDirectory(output);

AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont().SetupWithoutStarting();

void Capture(Window window, string file)
{
    Dispatcher.UIThread.RunJobs();
    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Window failed to render");
    frame.Save(Path.Combine(output, file + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    Console.WriteLine($"Rendered {file} · {frame.PixelSize}");
}

int passed = 0;
void Check(bool result, string description)
{
    if (!result) throw new InvalidOperationException(description);
    passed++;
}

var directories = new Dictionary<string, MockDirectory>();
using var client = new MacClient(action => Dispatcher.UIThread.Post(action), new Workspace(), path => directories[path]);
foreach (var (mode, theme, lang) in new[] { (AccessMode.Setup, Appearance.Light, Language.Chinese),
         (AccessMode.Login, Appearance.Dark, Language.English), (AccessMode.Reset, Appearance.Dark, Language.Chinese) })
{
    new Preferences(theme, lang).Apply();
    var access = new AccessWindow(client, mode);
    access.Show();
    Capture(access, mode.ToString());
    access.Close();
}
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(55));
Exception? failure = null;
bool complete = false;
Dispatcher.UIThread.Post(async () =>
{
    try
    {
        var ui = new UiChecks(Check, Capture);
        ui.Resources(root);
        await MacChecks.Applications(Check);
        var ready = new TaskCompletionSource();
        client.Connected += () => ready.TrySetResult();
        client.Start();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await ui.Credentials(client);
        new Preferences(Appearance.Light, Language.Chinese).Apply();
        var main = new MainWindow(client, new LockSettings());
        main.Show();
        Capture(main, "Empty");
        var settings = (await client.GetSettingsAsync()).Data!;
        var mac = OperatingSystem.IsMacOS();
        var examples = mac
            ? new[] { ("Notes", "Notes"), ("Calculator", "Calculator"), ("Calendar", "Calendar"),
                      ("Preview", "Preview"), ("Reminders", "Reminders"), ("TextEdit", "TextEdit") }
            : new[] { ("Notepad", "notepad"), ("Calculator", "calc"), ("Paint", "mspaint"),
                      ("Character Map", "charmap"), ("Remote Desktop Connection", "mstsc"), ("Snipping Tool", "SnippingTool") };
        var entries = new List<Candidate>();
        foreach (var (name, file) in examples)
        {
            var exe = file + (mac ? ".app" : ".exe");
            var path = mac ? "/System/Applications/" + exe : Path.Combine(Environment.SystemDirectory, exe);
            entries.Add(new Candidate(name, path, mac ? null : "开始菜单快捷方式"));
            settings.LockedApps.Add(new LockedApp { DisplayName = name, ExeName = exe, FullPath = path, Enabled = entries.Count != 4,
                MatchMode = name == "Calculator" ? MatchMode.ExeName : MatchMode.FullPath });
        }
        await ui.Picker(entries);
        if (!await main.SaveAsync(settings)) throw new Exception("Failed to save settings");
        await Task.Delay(2500); // let the transient save confirmation finish
        Capture(main, "Apps");
        new Preferences(Appearance.Dark, Language.Chinese).Apply();
        await Task.Delay(160);
        Check(main.ActualThemeVariant == ThemeVariant.Dark && Preferences.Current.Chinese && main.Title == Strings.T("Title"),
            "switching to dark appearance preserves the Chinese interface");
        Capture(main, "AppsDarkZh");
        new Preferences(Appearance.Light, Language.Chinese).Apply();
        await ui.Apps(main);
        await ui.Settings(main);
        main.ShowPage(Page.Apps);
        await Task.Delay(160);
        Capture(main, "AppsDark");
        new Preferences(Appearance.Light, Language.English).Apply();
        await Task.Delay(160);
        Check(main.ActualThemeVariant == ThemeVariant.Light && !Preferences.Current.Chinese && main.Title == Strings.T("Title"),
            "switching to light appearance preserves the English interface");
        Capture(main, "AppsLightEn");
        new Preferences(Appearance.Dark, Language.English).Apply();
        main.Width = 848;
        main.Height = 550;
        await Task.Delay(200);
        Capture(main, "Narrow");
        main.ShowPage(Page.Settings);
        await Task.Delay(100);
        main.Width = 1060;
        main.Height = 702;
        new Preferences(Appearance.Light, Language.Chinese).Apply();
        await Task.Delay(100);
        Capture(main, "Settings");
        foreach (var name in new[] { "Design archive", "Invoices", "Projects" })
        {
            // MockDirectory has no filesystem access. No real user folders are opened or modified.
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", name);
            directories[path] = new MockDirectory();
            Check((await client.FolderAddAsync(path)).Ok, "add simulated folder");
        }
        Check((await client.FolderUnlockAsync(directories.Keys.ElementAt(1))).Ok, "simulated folder unlock");
        main.ShowPage(Page.Activity);
        await Task.Delay(180);
        Capture(main, "Activity");
        main.ShowPage(Page.Folders);
        await Task.Delay(100);
        Capture(main, "Folders");
        var list = main.GetVisualDescendants().OfType<FoldersPage>().Single().FindControl<ListBox>("Rows")!;
        Check(list.ItemCount == 3 && list.Items.OfType<FolderRow>().Count(f => f.Open) == 1, "folder states visible");
        main.ShowPage(Page.Apps);
        foreach (var path in directories.Keys) Check((await client.FolderRemoveAsync(path)).Ok, "remove simulated folder");
        ui.Shortcut(main, Avalonia.Input.Key.L);
        Check(!main.IsVisible && client.Token == null && !(await client.GetSettingsAsync()).Ok, "locking manager revokes access");
        MacChecks.Folders(Check, root);
        LogChecks.Run(Check);
        complete = true;
    }
    catch (Exception e) { failure = e; }
    finally { stop.Cancel(); }
});
Dispatcher.UIThread.MainLoop(stop.Token);
if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
if (!complete) throw new TimeoutException();
Console.WriteLine($"PASS · {passed} checks · {output}");
if (!OperatingSystem.IsMacOS()) Console.WriteLine("SKIP · AppKit and Darwin directory checks require macOS");

internal sealed class TestDirectory : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("applock-ui-");
    internal string Root => _directory.FullName;
    public void Dispose() => _directory.Delete(recursive: true);
}
