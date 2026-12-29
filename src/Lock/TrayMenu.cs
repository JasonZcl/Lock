using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Lock.Core.Ipc;

namespace Lock;

internal sealed class TrayMenu : IDisposable
{
    private readonly TrayIcon _tray;
    private readonly NativeMenuItem _open = new();
    private readonly NativeMenuItem _status = new() { IsEnabled = false };
    private readonly NativeMenuItem _lock = new();
    private readonly NativeMenuItem _quit = new();
    private StatusData? _state;
    private bool _warning;

    internal TrayMenu(Application app, Action open, Action lockPanel, Action quit)
    {
        _open.Click += (_, _) => open();
        _lock.Click += (_, _) => lockPanel();
        _quit.Click += (_, _) => quit();
        var menu = new NativeMenu { _status, new NativeMenuItemSeparator(), _open, _lock, new NativeMenuItemSeparator(), _quit };
        using var stream = AssetLoader.Open(new Uri("avares://AppLock/Assets/applock-tray.png"));
        _tray = new TrayIcon { Icon = new WindowIcon(stream), Menu = menu, IsVisible = true };
        _tray.Clicked += (_, _) => open();
        TrayIcon.SetIcons(app, new TrayIcons { _tray });
        Preferences.Changed += Translate;
        Update(null, false, false);
    }

    public void Update(StatusData? state, bool active, bool warning)
    {
        _state = state;
        _warning = warning;
        _lock.IsEnabled = active;
        Translate();
    }

    private void Translate()
    {
        _status.Header = _state == null ? T("Offline") : _warning ? T("Attention") : _state.Paused
            ? T("Paused") : T("ProtectionCount", _state.EnabledLockCount);
        _tray.ToolTipText = "AppLock · " + _status.Header;
        _open.Header = T("Open");
        _lock.Header = T("LockPanel");
        _quit.Header = T("Exit");
    }

    public void Dispose()
    {
        Preferences.Changed -= Translate;
        _tray.IsVisible = false;
        _tray.Dispose();
    }
}
