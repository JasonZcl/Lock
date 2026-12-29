using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Lock.Views;

public partial class SettingsPage : UserControl
{
    internal MainWindow Host { get; set; } = null!;
    internal bool Dirty => Host != null && (Grace.Text != Host.Current.UnlockGraceSeconds.ToString()
        || Attempts.Text != Host.Current.MaxAttempts.ToString() || Minutes.Text != Host.Current.FolderRelockMinutes.ToString());

    public SettingsPage() => InitializeComponent();

    internal void LoadRules()
    {
        Grace.Text = Host.Current.UnlockGraceSeconds.ToString();
        Attempts.Text = Host.Current.MaxAttempts.ToString();
        Minutes.Text = Host.Current.FolderRelockMinutes.ToString();
        UpdateState();
        Translate();
    }

    internal void Translate()
    {
        if (OperatingSystem.IsMacOS()) AttemptsHint.Text = T("AttemptsMacHint");
        Version.Text = "AppLock  ·  " + T("Version", typeof(App).Assembly.GetName().Version!.ToString(3));
        if (IsVisible) RefreshPlatform();
    }

    internal void RefreshPlatform() => Service.Refresh(Host.Client);

    private void Edited(object? sender, TextChangedEventArgs args) => UpdateState();

    private void UpdateState()
    {
        if (Host == null) return;
        Save.IsVisible = Unsaved.IsVisible = Dirty;
        Validation.IsVisible = false;
    }

    private async void Apply(object? sender, RoutedEventArgs args) => await SaveAsync();

    internal async Task<bool> SaveAsync()
    {
        if (!Dirty) return true;
        if (!int.TryParse(Grace.Text, out var grace) || grace is < 0 or > 604800
            || !int.TryParse(Attempts.Text, out var attempts) || attempts is < 1 or > 100
            || !int.TryParse(Minutes.Text, out var minutes) || minutes is < 0 or > 10080)
        {
            Host.ShowPage(Page.Settings);
            Validation.IsVisible = true;
            Validation.BringIntoView();
            return false;
        }
        var next = Host.Current.Copy();
        next.UnlockGraceSeconds = grace;
        next.MaxAttempts = attempts;
        next.FolderRelockMinutes = minutes;
        if (!await Host.SaveAsync(next)) return false;
        LoadRules();
        return true;
    }

    private async void Change(object? sender, RoutedEventArgs args)
    {
        var window = new AccessWindow(Host.Client, AccessMode.Change);
        await window.ShowDialog(Host);
        if (Host.Client.Token == null) Host.RequireLogin();
        else if (window.Successful) Host.Notify(T("Saved"));
    }

    private async void Reset(object? sender, RoutedEventArgs args)
    {
        var window = new AccessWindow(Host.Client, AccessMode.Reset);
        await window.ShowDialog(Host);
        if (Host.Client.Token == null || window.Successful) Host.RequireLogin();
    }
}
