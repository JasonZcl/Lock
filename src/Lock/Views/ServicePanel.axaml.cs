using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Lock.Core.Services;

namespace Lock.Views;

public partial class ServicePanel : UserControl
{
    private static readonly string ServicePath = Path.Combine(AppContext.BaseDirectory, "SysGuardSvc.exe");
    private LockClient? _client;
    private bool _running;
    internal event Action? Completed;

    public ServicePanel() => InitializeComponent();

    internal async void Refresh(LockClient client)
    {
        _client = client;
        if (OperatingSystem.IsMacOS())
        {
            Label.Text = T("MacAgent");
            Description.Text = T("MacAgentHint");
            PathLabel.Text = ConfigStore.DataDirectory;
            Status.Text = T(client.IsConnected ? "Connected" : "Offline");
            Buttons.IsVisible = !client.IsConnected;
            Install.IsVisible = Uninstall.IsVisible = false;
        }
        else if (OperatingSystem.IsWindows())
        {
            Status.Text = T(client.IsConnected ? "Connected" : "Connecting");
            PathLabel.Text = ServicePath;
            Install.IsVisible = Uninstall.IsVisible = false;
            ServiceInstaller.ServiceState state;
            try { state = await Task.Run(ServiceInstaller.QueryState); }
            catch (Exception) { state = ServiceInstaller.ServiceState.Other; }
            var installed = state != ServiceInstaller.ServiceState.NotInstalled;
            Install.IsVisible = !client.IsConnected;
            Install.Content = T(installed ? "Repair" : "Install");
            Install.IsEnabled = File.Exists(ServicePath);
            Uninstall.IsVisible = installed && client.Token != null;
            Description.IsVisible = !client.IsConnected;
            Description.Text = T(Install.IsEnabled ? "ServiceHint" : "MissingService");
            Status.Text = T(client.IsConnected ? "Connected" : !installed ? "NotInstalled"
                : state == ServiceInstaller.ServiceState.Stopped ? "Stopped" : "Offline");
        }
        UpdateError();
    }

    internal void UpdateError()
    {
        Error.IsVisible = _client?.ConnectionError != null;
        if (Error.IsVisible) Error.Text = Message(_client?.ConnectionError);
    }

    private void RefreshClick(object? sender, RoutedEventArgs args)
    {
        if (_client == null) return;
        if (OperatingSystem.IsMacOS() && !_client.IsConnected) _client.Start();
        Refresh(_client);
    }

    private async void RunService(object? sender, RoutedEventArgs args)
    {
        if (!OperatingSystem.IsWindows() || _running || _client == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        bool uninstall = sender == Uninstall;
        var command = "install \"" + Path.Combine(AppContext.BaseDirectory, "AppLock.exe") + "\"";
        if (uninstall)
        {
            var result = await Dialog.Ask(owner, T("Uninstall"), T("RemoveService"), "KeepData", "DeleteData");
            if (result == "Cancel" || _client.Token == null) return;
            if (result == "DeleteData" && !await Dialog.Confirm(owner, T("DeleteData"), T("ConfirmDelete"), "DeleteData")) return;
            command = result == "KeepData" ? "uninstall" : "uninstall --purge";
        }

        _running = true;
        Buttons.IsEnabled = false;
        Status.Text = T("Working");
        string? error = null;
        try
        {
            await Task.Run(() =>
            {
                if (OperatingSystem.IsWindows()) ServiceInstaller.RunElevated(ServicePath, command);
            });
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Exception e)
        {
            error = $"{T(uninstall ? "UninstallFailed" : "RepairFailed")}\n\n{Message(e.Message)}\n{ConfigStore.ServiceLogPath}";
        }
        finally
        {
            _running = false;
            Buttons.IsEnabled = true;
            Refresh(_client);
            Completed?.Invoke();
        }
        if (error != null) await Dialog.Info(owner.IsVisible ? owner : null, error, T("Error"));
    }
}
