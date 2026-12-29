using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Lock.Core.Models;

namespace Lock.Views;

internal enum Page { Apps, Folders, Activity, Settings }

public partial class MainWindow : Window
{
    private readonly Stopwatch _idle = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _toastId;
    private bool _closed, _forceClose, _confirming;
    private Page _page;
    private bool _externalChange;
    internal LockClient Client { get; private set; } = null!;
    internal LockSettings Current { get; private set; } = new();
    internal bool Busy { get; private set; }
    internal bool Active => !_closed && !_forceClose && Client.IsConnected && Client.Token != null;
    internal event Action? Updated;
    internal event Action? LoginRequired;

    public MainWindow() => InitializeComponent();

    internal MainWindow(LockClient client, LockSettings settings) : this()
    {
        Client = client;
        Current = settings;
        AppsView.Host = FoldersView.Host = ActivityView.Host = SettingsView.Host = this;
        AppsView.Refresh();
        SettingsView.LoadRules();
        Opened += OnOpened;
        Closed += OnClosed;
        Closing += OnClosing;
        AddHandler(PointerPressedEvent, (_, _) => _idle.Restart(), RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, _) => _idle.Restart(), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeys, RoutingStrategies.Tunnel);
        _timer.Tick += (_, _) =>
        {
            if (_idle.Elapsed >= TimeSpan.FromMinutes(30)) { LockNow(); return; }
            if (_page == Page.Folders) FoldersView.CountDown();
        };
        RefreshStatus();
    }

    private void OnOpened(object? sender, EventArgs args)
    {
        _timer.Start();
        Preferences.Changed += Translate;
        Client.SettingsChanged += RemoteUpdate;
        Client.CredentialsChanged += LockNow;
        Client.FoldersChanged += FoldersChanged;
        Client.ConnectionErrorChanged += RefreshStatus;
        Client.Disconnected += LockNow;
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        _closed = true;
        _timer.Stop();
        Preferences.Changed -= Translate;
        Client.SettingsChanged -= RemoteUpdate;
        Client.CredentialsChanged -= LockNow;
        Client.FoldersChanged -= FoldersChanged;
        Client.ConnectionErrorChanged -= RefreshStatus;
        Client.Disconnected -= LockNow;
        _ = Client.LogoutAsync();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_forceClose || args.CloseReason != WindowCloseReason.WindowClosing) return;
        if (!SettingsView.Dirty && !Busy) return;
        args.Cancel = true;
        if (_confirming || Busy) return;
        _confirming = true;
        try
        {
            var result = await Dialog.Ask(this, T("Unsaved"), T("UnsavedConfirm"), "Save", "Discard");
            if (result == "Discard" || result == "Save" && await SettingsView.SaveAsync()) LockNow();
        }
        finally { _confirming = false; }
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        _idle.Restart();
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || Busy) return;
        switch (e.Key)
        {
            case Key.F when _page == Page.Apps: AppsView.FocusSearch(); break;
            case Key.F when _page == Page.Folders: FoldersView.FocusSearch(); break;
            case Key.S when _page == Page.Settings: _ = SettingsView.SaveAsync(); break;
            case Key.L: LockNow(); break;
            default: return;
        }
        e.Handled = true;
    }

    internal void LockNow()
    {
        if (_forceClose || _closed) return;
        _forceClose = true;
        Shell.IsVisible = false;
        if (AccessWindow.RecoveryWindow(this) is { } recovery)
        {
            _ = Client.LogoutAsync();
            recovery.Closed += (_, _) => Dispatcher.UIThread.Post(() => { if (!_closed) Close(); });
            return;
        }
        Close();
    }

    private void LockManagement(object? sender, RoutedEventArgs args) => LockNow();

    private void Translate()
    {
        RefreshStatus();
        AppsView.Refresh();
        FoldersView.Translate();
        ActivityView.Translate();
        SettingsView.Translate();
        Toast.IsVisible = false;
    }

    private void RefreshStatus()
    {
        var error = Client.ConnectionError;
        var warning = error != null || Current.Paused;
        StatusBox.Classes.Set("warning", warning);
        HealthIcon.Kind = warning ? Glyph.Warn : Glyph.Shield;
        Health.Text = T(error != null ? "Attention" : Current.Paused ? "Disabled" : "Protected");
        Count.Text = T("ProtectionCount", Current.LockedApps.Count(a => a.Enabled));
        PauseIcon.Kind = Current.Paused ? Glyph.Play : Glyph.Pause;
        var operation = T(Current.Paused ? "Resume" : "Pause");
        ToolTip.SetTip(PauseButton, operation);
        AutomationProperties.SetName(PauseButton, operation);
        WarningBanner.IsVisible = _externalChange || warning;
        WarningText.Text = _externalChange ? T("ExternalChange") : error != null ? Message(error) : T("Paused");
        WarningAction.IsVisible = _externalChange || error == null;
        WarningAction.Content = T(_externalChange ? "Reload" : "Resume");
    }

    private void Navigate(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string tag }) ShowPage(Enum.Parse<Page>(tag));
    }

    internal void ShowPage(Page page)
    {
        _page = page;
        foreach (var button in new[] { NavApps, NavFolders, NavActivity, NavSettings })
            button.Classes.Set("active", button.Tag as string == page.ToString());
        AppsView.IsVisible = page == Page.Apps;
        FoldersView.IsVisible = page == Page.Folders;
        ActivityView.IsVisible = page == Page.Activity;
        SettingsView.IsVisible = page == Page.Settings;
        if (page == Page.Folders) FoldersChanged();
        if (page == Page.Activity) _ = ActivityView.LoadAsync(0);
        if (page == Page.Settings) SettingsView.RefreshPlatform();
    }

    private void FoldersChanged()
    {
        if (_page == Page.Folders && Active && !Busy) _ = FoldersView.LoadAsync();
    }

    private async void RemoteUpdate()
    {
        if (!Active) return;
        if (Busy || SettingsView.Dirty)
        {
            _externalChange = true;
            RefreshStatus();
        }
        else await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        var response = await Client.GetSettingsAsync();
        if (!await CheckAsync(response) || response.Data == null) return;
        _externalChange = false;
        Current = response.Data;
        SettingsView.LoadRules();
        Translate();
        Updated?.Invoke();
    }

    private async void BannerClicked(object? sender, RoutedEventArgs args)
    {
        if (_externalChange)
        {
            if (!SettingsView.Dirty || await Dialog.Confirm(this, T("Unsaved"), T("ExternalChange"), "Discard")) await ReloadAsync();
        }
        else TogglePause(sender, args);
    }

    private async void TogglePause(object? sender, RoutedEventArgs args)
    {
        var next = Current.Copy();
        next.Paused = !next.Paused;
        await SaveAsync(next);
    }

    internal async Task<bool> SaveAsync(LockSettings settings, string? notification = null)
    {
        if (!Active || Busy || _externalChange)
        {
            AppsView.Refresh();
            return false;
        }
        SetBusy(true);
        try
        {
            var response = await Client.SetSettingsAsync(settings);
            if (!await CheckAsync(response)) return false;
            Current = settings;
            RefreshStatus();
            Updated?.Invoke();
            Notify(notification ?? T("Saved"));
            return true;
        }
        finally
        {
            SetBusy(false);
            if (!_closed) AppsView.Refresh();
        }
    }

    internal void SetBusy(bool busy)
    {
        Busy = busy;
        Shell.IsEnabled = !busy;
        Progress.IsVisible = busy;
    }

    internal async Task<bool> CheckAsync<TData>(ApiResult<TData> response)
    {
        if (_closed) return false;
        if (response.Code == "unauthorized" || Client.Token == null)
        {
            RequireLogin();
            return false;
        }
        if (!response.Ok) await Dialog.Info(this, Message(response.Error), T("Error"));
        return response.Ok && Active;
    }

    internal void RequireLogin()
    {
        if (_closed) return;
        LockNow();
        LoginRequired?.Invoke();
    }

    internal async void Notify(string text)
    {
        int id = ++_toastId;
        Notice.Text = text;
        Toast.IsVisible = true;
        await Task.Delay(2300);
        if (id == _toastId) Toast.IsVisible = false;
    }
}
