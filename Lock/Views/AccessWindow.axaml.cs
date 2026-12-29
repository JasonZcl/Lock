using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Lock.Core.Ipc;
using Lock.Core.Services;

namespace Lock.Views;

internal enum AccessMode { Setup, Login, Change, Reset, Unlock, AddFolder, UnlockFolder }

public partial class AccessWindow : Window
{
    private readonly LockClient _client = null!;
    private readonly AccessMode _mode;
    private readonly UnlockRequestEvent? _request;
    private readonly string? _folder;
    private bool _busy, _resolved, _showKey, _closed;
    private string? _error;
    private int? _remaining;
    internal bool SettingUp => _mode == AccessMode.Setup;
    internal bool Successful { get; private set; }
    internal event Action? CredentialsReset;

    public AccessWindow() => InitializeComponent();

    internal AccessWindow(LockClient client, AccessMode mode, UnlockRequestEvent? request = null, string? folder = null) : this()
    {
        _client = client;
        _mode = mode;
        _request = request;
        _folder = folder;
        Topmost = mode == AccessMode.Unlock;
        KeyGroup.IsVisible = mode == AccessMode.Reset;
        CurrentGroup.IsVisible = mode is not (AccessMode.Setup or AccessMode.Reset);
        NewGroup.IsVisible = mode is AccessMode.Setup or AccessMode.Change or AccessMode.Reset;
        ForgotButton.IsVisible = mode is not (AccessMode.Setup or AccessMode.Reset);
        var path = request?.FullPath ?? folder;
        Target.IsVisible = path != null;
        Target.Text = path;
        ToolTip.SetTip(Target, path);
        Opened += (_, _) =>
        {
            Preferences.Changed += Translate;
            Translate();
            Dispatcher.UIThread.Post(() => (KeyGroup.IsVisible ? KeyBox : CurrentGroup.IsVisible ? PasswordBox : NewBox).Focus());
        };
        Closing += (_, e) =>
        {
            if ((_busy || _showKey) && !_resolved && e.CloseReason == WindowCloseReason.WindowClosing)
                e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            Preferences.Changed -= Translate;
            ClearFields();
            RecoveryText.Text = null;
            if (_request != null && !_resolved) _ = _client.UnlockCancelAsync(_request.RequestId);
        };
    }

    internal static AccessWindow? RecoveryWindow(Window window)
    {
        if (window is AccessWindow { _showKey: true, _closed: false, _resolved: false } access) return access;
        foreach (var child in window.OwnedWindows)
            if (RecoveryWindow(child) is { } recovery) return recovery;
        return null;
    }

    internal void EndRequest()
    {
        if (_closed) return;
        // A service disconnect must not discard a recovery key that is only shown once.
        if (RecoveryWindow(this) is { } recovery)
        {
            if (recovery != this) recovery.Closed += (_, _) => Dispatcher.UIThread.Post(EndRequest);
            return;
        }
        _resolved = true;
        Close();
    }

    private void Translate()
    {
        var (title, hint, action) = _mode switch
        {
            AccessMode.Setup => (T("Welcome"), "WelcomeHint", "Create"),
            AccessMode.Login => (T("SignIn"), "SignInHint", "Unlock"),
            AccessMode.Change => (T("Change"), "ChangeHint", "Change"),
            AccessMode.Reset => (T("Reset"), "ResetHint", "Reset"),
            AccessMode.Unlock => (T("UnlockApp", _request!.DisplayName), OperatingSystem.IsMacOS() ? "UnlockMacHint" : "UnlockHint", "Unlock"),
            AccessMode.AddFolder => (T("AddFolder"), "ShellAdd", "Lock"),
            _ => (T("Unlock"), "ShellUnlock", "Unlock"),
        };
        Heading.Text = _showKey ? T("KeepKey") : title;
        Description.Text = T(_showKey ? "KeyHint" : hint);
        PasswordLabel.Text = T(_mode == AccessMode.Change ? "CurrentPassword" : "Password");
        Submit.Content = T(_busy ? "Working" : _showKey ? "KeySaved" : action);
        ErrorText.IsVisible = _error != null || _remaining != null;
        ErrorText.Text = _remaining is { } n ? T("Remaining", n) : _error == null ? "" : Message(_error);
    }

    private void ClearFields()
    {
        PasswordBox.Text = ConfirmBox.Text = NewBox.Text = KeyBox.Text = "";
    }

    private void Fail(string? message, TextBox? field = null)
    {
        _error = message ?? "Unknown";
        Translate();
        if (field != null) Dispatcher.UIThread.Post(() => { field.Focus(); field.SelectAll(); });
    }

    private void Complete()
    {
        Successful = _resolved = true;
        Close();
    }

    private async void SubmitClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy || _closed) return;
        if (_showKey) { Complete(); return; }
        string current = PasswordBox.Text ?? "";
        string password = NewBox.Text ?? "";
        string key = KeyBox.Text?.Trim() ?? "";
        _error = null;
        _remaining = null;
        if (KeyGroup.IsVisible && key.Length == 0) { Fail("KeyRequired", KeyBox); return; }
        if (CurrentGroup.IsVisible && current.Length == 0) { Fail("PasswordRequired", PasswordBox); return; }
        if (NewGroup.IsVisible)
        {
            if (PasswordHasher.NewPasswordError(password) != null) { Fail("PasswordLength", NewBox); return; }
            if (password != ConfirmBox.Text) { Fail("PasswordMismatch", ConfirmBox); return; }
        }

        _busy = true;
        Fields.IsEnabled = Submit.IsEnabled = Secondary.IsEnabled = false;
        Translate();
        try
        {
            if (_mode is AccessMode.Login or AccessMode.Change or AccessMode.AddFolder)
            {
                var login = await _client.LoginAsync(current);
                if (!login.Ok) { Fail(login.Error, PasswordBox); return; }
                if (_mode == AccessMode.Login) { Complete(); return; }
            }
            if (_mode is AccessMode.AddFolder or AccessMode.UnlockFolder)
            {
                var result = _mode == AccessMode.AddFolder
                    ? await _client.FolderAddAsync(_folder!) : await _client.FolderUnlockAsync(_folder!, current);
                if (result.Ok) Complete();
                else Fail(result.Error, PasswordBox);
                return;
            }
            if (_mode == AccessMode.Unlock)
            {
                var result = await _client.UnlockAttemptAsync(_request!.RequestId, current);
                if (!result.Ok || result.Data == null) { Fail(result.Error, PasswordBox); return; }
                if (result.Data.Success) Complete();
                else if (result.Data.Remaining <= 0) EndRequest();
                else
                {
                    _remaining = result.Data.Remaining;
                    PasswordBox.Text = "";
                    Dispatcher.UIThread.Post(() => PasswordBox.Focus());
                }
                return;
            }

            var update = _mode switch
            {
                AccessMode.Setup => await _client.SetupAsync(password),
                AccessMode.Change => await _client.ChangePasswordAsync(password),
                _ => await _client.ResetPasswordAsync(key, password),
            };
            if (!update.Ok || update.Data == null) { Fail(update.Error); return; }
            ClearFields();
            _showKey = true;
            Submit.IsDefault = false;
            Fields.IsVisible = Secondary.IsVisible = false;
            Recovery.IsVisible = true;
            RecoveryText.Text = update.Data.RecoveryKey;
            Translate();
            if (_mode == AccessMode.Reset) CredentialsReset?.Invoke();
            else if (_client.IsConnected && !_closed) await _client.LoginAsync(password);
        }
        catch (Exception error) { Fail(error.Message); }
        finally
        {
            _busy = false;
            Fields.IsEnabled = Submit.IsEnabled = Secondary.IsEnabled = true;
            Translate();
        }
    }

    private async void CopyKey(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (Clipboard == null) throw new InvalidOperationException();
            await Clipboard.SetTextAsync(RecoveryText.Text);
            CopyLabel.Text = T("Copied");
            await Task.Delay(1800);
            if (!_closed) CopyLabel.Text = T("Copy");
        }
        catch (Exception) { Fail("CopyFailed"); }
    }

    private async void ForgotClicked(object? sender, RoutedEventArgs args)
    {
        ClearFields();
        var reset = new AccessWindow(_client, AccessMode.Reset) { Topmost = Topmost };
        reset.CredentialsReset += () => CredentialsReset?.Invoke();
        await reset.ShowDialog(this);
        _error = null;
        _remaining = null;
        Translate();
        PasswordBox.Focus();
    }

    private void CancelClicked(object? sender, RoutedEventArgs args) => Close();
}
