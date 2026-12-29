using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Lock.Core.Ipc;
using Lock.Platforms.Mac;
using Lock.Views;

namespace Lock;

public sealed partial class App
{
    private IClassicDesktopStyleApplicationLifetime _desktop = null!;
    private LockClient? _client;
    private Mutex? _instance;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showListener;
    private TrayMenu? _tray;
    private MainWindow? _main;
    private AccessWindow? _access;
    private ConnectionWindow? _connection;
    private readonly Dictionary<string, AccessWindow> _prompts = [];
    private bool _opening, _exiting, _wantOpen, _quitting;

    partial void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _desktop = desktop;
        desktop.Exit += (_, _) => DisposeDesktop();
        Dispatcher.UIThread.Post(() => StartAgent(desktop.Args ?? []));
    }

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);

    private async void StartAgent(string[] args)
    {
        try
        {
            var index = Array.IndexOf(args, "--folder");
            if (OperatingSystem.IsWindows() && index >= 0 && index + 1 < args.Length)
            {
                using var command = new ServiceClient(Post, folderCommand: true);
                await FolderCommand.RunAsync(command, args[index + 1]);
                _desktop.Shutdown();
                return;
            }

            if (!TakeInstance())
            {
                if (_showEvent == null) await Dialog.Info(null, T("AlreadyRunning"));
                else _showEvent.Set();
                _desktop.Shutdown();
                return;
            }

            _wantOpen = !args.Contains("--background");
            if (OperatingSystem.IsWindows()) _client = new ServiceClient(Post);
            else if (OperatingSystem.IsMacOS())
                _client = new MacClient(Post, new MacWorkspace(), OpenMacDirectory);
            else throw new PlatformNotSupportedException("AppLock requires Windows or macOS.");

            _tray = new TrayMenu(this, Open, () => _main?.LockNow(), RequestQuit);
            _client.Connected += Connected;
            _client.Disconnected += Disconnected;
            _client.ConnectionErrorChanged += ConnectionError;
            _client.UnlockRequested += Prompt;
            _client.UnlockClosed += closed =>
            {
                if (_prompts.Remove(closed.RequestId, out var window)) window.EndRequest();
            };
            _client.SettingsChanged += RefreshTray;
            _client.CredentialsChanged += () =>
            {
                if (_exiting || _access is not { SettingUp: true }) return;
                _wantOpen = true;
                _access.EndRequest();
            };
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activation)
                activation.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) Open(); };
            _client.Start();
            await Task.Delay(1500);
            if (!_exiting && !_client.IsConnected && _wantOpen) Open();
        }
        catch (Exception ex)
        {
            await Dialog.Info(null, Message(ex.Message), T("Error"));
            _desktop.Shutdown(1);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static IDirectoryHandle OpenMacDirectory(string path) => new DarwinDirectory(path);

    private bool TakeInstance()
    {
        // Development pipes must not wake, stop or share an instance with the installed agent.
        var name = "AppLock.Agent.SingleInstance";
        if (OperatingSystem.IsWindows())
        {
            name = @"Local\" + name;
            if (!Protocol.PipeName.Equals(Protocol.DefaultPipe, StringComparison.OrdinalIgnoreCase))
                name += "." + Protocol.PipeName.Replace('\\', '_');
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Open");
        }
        else name += "." + Environment.UserName;
        _instance = new Mutex(false, name, out bool first);
        if (first && _showEvent != null)
            _showListener = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Post(Open), null, Timeout.Infinite, false);
        return first;
    }

    private void Connected()
    {
        if (_exiting || _client == null || !_client.IsConnected) return;
        bool show = _connection != null || _wantOpen || _client.Hello?.HasPassword == false;
        _connection?.Close();
        RefreshTray();
        if (show) Open();
    }

    private void Disconnected()
    {
        if (_exiting) return;
        var visible = _main != null || _access != null;
        _main?.LockNow();
        _access?.EndRequest();
        foreach (var window in _prompts.Values.ToArray()) window.EndRequest();
        _prompts.Clear();
        RefreshTray();
        if (visible) { _wantOpen = true; Post(Open); }
    }

    private void ConnectionError()
    {
        if (_exiting) return;
        RefreshTray();
        if (OperatingSystem.IsMacOS() && _client is { IsConnected: false, ConnectionError: not null }) Open();
    }

    private async void RefreshTray()
    {
        if (_exiting || _client == null) return;
        var status = _client.IsConnected ? (await _client.GetStatusAsync()).Data : null;
        if (!_exiting) _tray?.Update(status, _main != null, _client.ConnectionError != null);
    }

    private static void BringForward(Window window)
    {
        window = AccessWindow.RecoveryWindow(window) ?? window;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private async void Open()
    {
        if (_exiting || _client == null) return;
        if (_main is { IsVisible: true }) { BringForward(_main); return; }
        if (_access is { IsVisible: true }) { BringForward(_access); return; }
        if (_connection is { IsVisible: true }) { BringForward(_connection); return; }
        if (_opening) return;
        _opening = true;
        _wantOpen = false;
        try
        {
            if (!_client.IsConnected)
            {
                _connection = new ConnectionWindow(_client);
                _connection.Closed += (_, _) => _connection = null;
                _connection.Show();
                return;
            }
            var status = await _client.GetStatusAsync();
            if (_exiting || !_client.IsConnected) return;
            if (!status.Ok || status.Data == null) { await Dialog.Info(null, Message(status.Error)); return; }

            // Every new management window starts with an explicit sign-in. A late
            // reply to a previous window must never silently reopen management.
            if (_client.Token != null) await _client.LogoutAsync();
            if (_exiting || !_client.IsConnected) return;
            _access = new AccessWindow(_client, status.Data.HasPassword ? AccessMode.Login : AccessMode.Setup);
            await Dialog.ShowAsync(_access, null);
            bool approved = _access.Successful;
            _access = null;
            if (!approved || _exiting || !_client.IsConnected) return;
            if (_client.Token == null) { Post(Open); return; }

            var settings = await _client.GetSettingsAsync();
            if (_exiting || !_client.IsConnected) return;
            if (_client.Token == null) { Post(Open); return; }
            if (!settings.Ok || settings.Data == null)
            {
                await _client.LogoutAsync();
                await Dialog.Info(null, Message(settings.Error));
                return;
            }
            _main = new MainWindow(_client, settings.Data);
            _main.Updated += RefreshTray;
            _main.LoginRequired += () => Post(Open);
            _main.Closed += (_, _) => { _main = null; RefreshTray(); };
            _main.Show();
            BringForward(_main);
            RefreshTray();
        }
        catch (Exception e)
        {
            await _client.LogoutAsync();
            if (!_exiting) await Dialog.Info(null, Message(e.Message), T("Error"));
        }
        finally
        {
            _opening = false;
            if (_wantOpen && !_exiting) Post(Open);
        }
    }

    private void Prompt(UnlockRequestEvent request)
    {
        if (_exiting || _client == null || _prompts.ContainsKey(request.RequestId)) return;
        var prompt = new AccessWindow(_client, AccessMode.Unlock, request);
        _prompts.Add(request.RequestId, prompt);
        prompt.CredentialsReset += () => _main?.LockNow();
        prompt.Closed += (_, _) => _prompts.Remove(request.RequestId);
        prompt.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        prompt.Show();
        prompt.Activate();
    }

    private async void RequestQuit()
    {
        if (_quitting || _exiting) return;
        foreach (var window in _desktop.Windows)
            if (AccessWindow.RecoveryWindow(window) is { } recovery) { BringForward(recovery); return; }
        _quitting = true;
        try
        {
            var owner = (Window?)_main ?? (Window?)_access ?? _connection;
            if (!await Dialog.Confirm(owner, T("Exit"), T(OperatingSystem.IsMacOS() ? "ExitMac" : "ExitWin"), "Exit")) return;
            _main?.Close();
            if (_main != null) return;
            _desktop.Shutdown();
        }
        finally { _quitting = false; }
    }

    private void DisposeDesktop()
    {
        _exiting = true;
        _showListener?.Unregister(null);
        _showEvent?.Dispose();
        _tray?.Dispose();
        _client?.Dispose();
        _instance?.Dispose();
    }
}
