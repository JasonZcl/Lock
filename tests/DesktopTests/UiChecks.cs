using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Services;
using Lock.Services;
using Lock.Views;
using Page = Lock.Views.Page;

internal sealed class UiChecks(Action<bool, string> check, Action<Window, string> capture)
{
    private static T Get<T>(Control owner, string name) where T : Control =>
        owner.FindControl<T>(name) ?? throw new InvalidOperationException("Missing control " + name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal static async Task SubmitAppPassword(AccessWindow prompt, string password)
    {
        var submit = Get<Button>(prompt, "Submit");
        Get<TextBox>(prompt, "PasswordBox").Text = password;
        Click(submit);
        await Until(() => !prompt.IsVisible || submit.IsEnabled, "window password verification");
        if (prompt.IsVisible && !Get<TextBlock>(prompt, "ErrorText").IsVisible)
            throw new InvalidOperationException("Password submission did not produce a result");
    }

    internal void Shortcut(Window window, Key key)
    {
        var ev = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = key,
            KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control,
        };
        window.RaiseEvent(ev);
        check(ev.Handled, "shortcut handled for " + key);
    }

    private static async Task Until(Func<bool> condition, string description)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(6)) throw new TimeoutException(description);
            await Task.Delay(20);
        }
    }

    internal void Resources(string root)
    {
        var path = Path.Combine(root, "ui.json");
        var original = new Preferences(Appearance.Dark, Language.English);
        original.Save();
        check(Preferences.Load() == original && File.Exists(path), "preferences round-trip in the private test directory");
        foreach (string bad in new[] { "null", "{", "{\"Theme\":987}", "{\"Language\":\"unknown\"}", new string(' ', 5000) })
        {
            File.WriteAllText(path, bad);
            check(Preferences.Load() == new Preferences(), "invalid UI preferences fall back to system defaults");
        }
        new Preferences().Apply();
        check(Application.Current!.RequestedThemeVariant == ThemeVariant.Default, "system appearance uses default variant");
        static IEnumerable<string> Placeholders(string value) =>
            Regex.Matches(value, @"\{\d+[^}]*\}").Select(m => m.Value).Order();
        foreach (var (key, (chinese, english)) in Strings.Catalog)
            check(!string.IsNullOrWhiteSpace(chinese) && !string.IsNullOrWhiteSpace(english)
                && Placeholders(chinese).SequenceEqual(Placeholders(english)), "missing translation or format mismatch for " + key);
        var assembly = typeof(UiChecks).Assembly;
        var markup = assembly.GetManifestResourceNames().Where(r => r.EndsWith(".axaml")).ToHashSet();
        // A missing subtree must fail the test instead of silently dropping its translation checks.
        foreach (var view in typeof(MainWindow).Assembly.GetExportedTypes().Where(t =>
            t.Namespace == typeof(MainWindow).Namespace && (t.IsSubclassOf(typeof(Window)) || t.IsSubclassOf(typeof(UserControl)))))
            check(markup.Contains($"Views.{view.Name}.axaml"), $"missing test markup for {view.Name}");
        foreach (var resource in markup)
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            foreach (Match m in Regex.Matches(reader.ReadToEnd(), @"DynamicResource L\.(\w+)"))
                check(Strings.Catalog.ContainsKey(m.Groups[1].Value), "missing key " + m.Value);
        }
        original.Apply();
        check(Strings.T("Total", 1) == "1 entry" && Strings.T("Total", 2) == "2 entries"
            && Strings.Message("错误次数过多，请 1 秒后再试").EndsWith("1 second."), "English singular and plural forms");
        foreach (var field in typeof(LogEvents).GetFields().Where(f => f.IsLiteral))
        {
            var value = (string)field.GetRawConstantValue()!;
            check(Strings.Message(value) != value, "legacy event translation " + field.Name);
        }
        check(Strings.Message("错误次数过多，请 30 秒后再试").Contains("30"), "legacy wait message preserves timeout");
        check(Strings.Message("剩余 2 次") == "Attempts left · 2" && Strings.Message("/Users/共 2 个进程") == "/Users/共 2 个进程",
            "only structured service details are translated");
        var named = new LogRow(new LogEntry { User = "System", DisplayName = "Title", Event = LogEvents.Unlocked });
        check(named.User == "System" && named.Name == "Title", "application and account names never become UI strings");
        check(new FolderRow(new FolderInfo { RelockInSeconds = 7325 }).Relock.Contains("2:02:"), "long countdown includes hours");
    }

    internal async Task Credentials(LockClient client)
    {
        const string first = "test-only-secret";
        const string second = "测试密码-2-test";
        const string third = "temporary-test-3";
        var access = new AccessWindow(client, AccessMode.Setup);
        access.Show();
        var submit = Get<Button>(access, "Submit");
        var current = Get<TextBox>(access, "NewBox");
        var confirm = Get<TextBox>(access, "ConfirmBox");
        var error = Get<TextBlock>(access, "ErrorText");
        current.Text = confirm.Text = "short";
        Click(submit);
        check(error.Text == Strings.T("PasswordLength") && !ConfigStore.Load().HasPassword, "short password blocked");
        current.Text = first;
        Click(submit);
        check(error.Text == Strings.T("PasswordMismatch") && !ConfigStore.Load().HasPassword, "mismatch blocked");
        confirm.Text = first;
        Click(submit);
        await Until(() => submit.IsEnabled, "setup");
        var key = Get<SelectableTextBlock>(access, "RecoveryText").Text!;
        check(!string.IsNullOrEmpty(key) && current.Text == "" && confirm.Text == "" && !access.Successful,
            "recovery is displayed only after clearing password fields");
        check(!File.ReadAllText(ConfigStore.ConfigPath).Contains(first) && !File.ReadAllText(ConfigStore.ConfigPath).Contains(key),
            "config stores neither plaintext password nor displayed key");
        access.Close();
        check(access.IsVisible && !access.Successful, "closing cannot accidentally lose recovery key");
        access.EndRequest();
        check(access.IsVisible && AccessWindow.RecoveryWindow(access) == access, "disconnect cannot dismiss unacknowledged recovery key");
        Click(submit);
        check(access.Successful && client.Token != null && !access.IsVisible, "acknowledgement completes setup and signs in");
        var change = new AccessWindow(client, AccessMode.Change);
        change.Show();
        Get<TextBox>(change, "PasswordBox").Text = first;
        Get<TextBox>(change, "NewBox").Text = Get<TextBox>(change, "ConfirmBox").Text = second;
        Click(submit = Get<Button>(change, "Submit"));
        await Until(() => submit.IsEnabled, "change password");
        var newKey = Get<SelectableTextBlock>(change, "RecoveryText").Text!;
        check(!string.IsNullOrEmpty(newKey) && newKey != key && client.Token != null, "password change rotates recovery key and refreshes session");
        Click(submit);
        var reset = new AccessWindow(client, AccessMode.Reset);
        reset.Show();
        Get<TextBox>(reset, "KeyBox").Text = newKey;
        Get<TextBox>(reset, "NewBox").Text = Get<TextBox>(reset, "ConfirmBox").Text = third;
        Click(submit = Get<Button>(reset, "Submit"));
        await Until(() => submit.IsEnabled, "reset password");
        check(client.Token == null && Get<SelectableTextBlock>(reset, "RecoveryText").Text is { Length: > 0 } rotated && rotated != newKey,
            "reset requires fresh sign-in and changes the key again");
        Click(submit);
        var login = new AccessWindow(client, AccessMode.Login);
        login.Show();
        var box = Get<TextBox>(login, "PasswordBox");
        box.Text = second;
        Click(submit = Get<Button>(login, "Submit"));
        await Until(() => submit.IsEnabled, "incorrect login");
        check(Get<TextBlock>(login, "ErrorText").IsVisible && !login.Successful && client.Token == null, "prior password no longer grants access");
        box.Text = third;
        Click(submit);
        await Until(() => submit.IsEnabled, "login");
        check(login.Successful && box.Text == "" && !login.IsVisible && client.Token != null, "sign in through login button");
    }

    internal async Task Picker(IReadOnlyList<Candidate> entries)
    {
        var picker = new AppPicker(running => Task.FromResult<IReadOnlyList<Candidate>>(running
            ? entries.TakeLast(2).ToArray() : entries));
        picker.Show();
        var options = Get<ListBox>(picker, "Options");
        var search = Get<TextBox>(picker, "Search");
        options.SelectedIndex = 0;
        search.Text = entries[1].Name;
        await Until(() => options.ItemCount == 1, "picker filter");
        options.SelectedIndex = 0;
        search.Text = "";
        await Until(() => options.ItemCount == entries.Count, "clear filter");
        check(options.SelectedItems!.Count == 2, "selection survives search without duplicates");
        await Task.Delay(80);
        capture(picker, "Picker");
        Click(Get<Button>(picker, "Running"));
        check(options.ItemCount == 2, "switch picker source");
        options.SelectedIndex = 1;
        Click(Get<Button>(picker, "Accept"));
        check(picker.Result.Count == 3 && picker.Result.DistinctBy(row => row.Path).Count() == 3,
            "selection survives changing source without duplicates");
    }

    internal async Task Apps(MainWindow main)
    {
        var apps = Get<AppsPage>(main, "AppsView");
        var rows = Get<ListBox>(apps, "Rows");
        var search = Get<TextBox>(apps, "Search");
        var filter = Get<ComboBox>(apps, "Filter");
        check(rows.ItemCount == 6 && main.ActualThemeVariant == ThemeVariant.Light, "six rules, light window");
        Shortcut(main, Key.F);
        check(search.IsFocused, "search shortcut focuses the active page");
        search.Text = "CALC";
        await Until(() => rows.ItemCount == 1, "search by name");
        check(((AppRow)rows.Items[0]!).DisplayName == "Calculator", "case-insensitive matching");
        search.Text = "";
        await Until(() => rows.ItemCount == 6, "clear search");
        filter.SelectedIndex = 2;
        check(rows.ItemCount == 1, "disabled rules filter");
        filter.SelectedIndex = 0;
        await Task.Delay(100);
        var toggle = rows.GetVisualDescendants().OfType<ToggleSwitch>().First(s => s.DataContext is AppRow { Index: 0 });
        Click(toggle);
        await Until(() => !main.Busy, "toggle rule");
        check(!main.Current.LockedApps[0].Enabled && !ConfigStore.Load().Settings.LockedApps[0].Enabled, "toggle saves immediately");
        await Task.Delay(80);
        var mode = rows.GetVisualDescendants().OfType<ComboBox>().First(s => s.DataContext is AppRow { Index: 0 });
        mode.SelectedIndex = 1;
        await Until(() => !main.Busy, "select mode");
        check(ConfigStore.Load().Settings.LockedApps[0].MatchMode == MatchMode.ExeName, "match mode saved immediately");
        Click(Get<Button>(main, "PauseButton"));
        await Until(() => !main.Busy, "pause");
        check(Get<Control>(main, "WarningBanner").IsVisible && ConfigStore.Load().Settings.Paused, "pause banner and persisted state");
        Click(Get<Button>(main, "PauseButton"));
        await Until(() => !main.Busy, "resume");
        check(!Get<Control>(main, "WarningBanner").IsVisible && !ConfigStore.Load().Settings.Paused, "resume and clear warning");
    }

    internal async Task Settings(MainWindow main)
    {
        main.ShowPage(Page.Settings);
        var page = Get<SettingsPage>(main, "SettingsView");
        var grace = Get<TextBox>(page, "Grace");
        grace.Text = "-1";
        check(page.Dirty && !await page.SaveAsync() && Get<Control>(page, "Validation").IsVisible, "negative grace rejected");
        grace.Text = "45";
        Shortcut(main, Key.S);
        await Until(() => !main.Busy, "save settings shortcut");
        check(!page.Dirty && ConfigStore.Load().Settings.UnlockGraceSeconds == 45, "save valid grace");
        var preferences = page.GetVisualDescendants().OfType<PreferenceControls>().Single();
        var theme = Get<ComboBox>(preferences, "ThemeBox");
        var language = Get<ComboBox>(preferences, "LanguageBox");
        theme.SelectedIndex = (int)Appearance.Dark;
        language.SelectedIndex = (int)Language.English;
        await Task.Delay(100);
        check(main.ActualThemeVariant == ThemeVariant.Dark && Preferences.Load() == new Preferences(Appearance.Dark, Language.English),
            "appearance and language controls update live and persist");
        check((string?)Get<ComboBox>(Get<AppsPage>(main, "AppsView"), "Filter").SelectedItem == Strings.T("All"),
            "app filter updates even when its page is hidden");
        capture(main, "SettingsDark");
    }
}
