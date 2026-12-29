using Avalonia.Threading;
using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Services;
using Lock.Services;

namespace Lock.Platforms.Mac;

/// <summary>User-scoped macOS agent. No privileged helper or network listener.</summary>
internal sealed class MacClient(Action<Action> post, IMacWorkspace workspace, Func<string, IDirectoryHandle> open) : LockClient(post)
{
    private const int ClientId = 1;
    private ConfigManager _config = null!;
    private MacFolders _folders = null!;
    private MacAppGuard _guard = null!;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly CancellationTokenSource _shutdown = new();
    private bool _started;
    private string? _workspaceProblem;

    public override async void Start()
    {
        if (_started) return;
        _started = true;
        try
        {
            await Task.Run(() =>
            {
                ConfigStore.EnsureDataDirectory();
                _config = new ConfigManager();
                _folders = new MacFolders(_config, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), open);
                _folders.Relock(all: true);
            });
            if (_shutdown.IsCancellationRequested) return;
            _folders.Changed += OnFoldersChanged;
            FoldersChanged += UpdateHealth;
            _guard = new MacAppGuard(workspace, LogStore.Append, TimeProvider.System);
            _guard.Requested += RequestUnlock;
            _guard.Closed += CloseUnlock;
            _guard.RevealError += UpdateHealth;
            _poll.Tick += (_, _) => PollApplications();
            OnConnected(new HelloData { HasPassword = _config.HasPassword });
            ConfigureMonitor(_config.GetSettings());
            _ = RelockLoopAsync(_shutdown.Token);
        }
        catch (Exception ex)
        {
            _started = false;
            OnDisconnected();
            SetConnectionError(ex.Message);
        }
    }

    private void UpdateHealth() => SetConnectionError(_workspaceProblem ?? (_folders.HasProblems ? "MacFolderError"
        : _guard.RevealFailed ? "MacRevealError" : null));

    private void ConfigureMonitor(LockSettings settings)
    {
        _poll.Stop();
        try
        {
            _guard.Configure(settings);
            _workspaceProblem = _guard.HideFailed ? "MacHideError" : null;
        }
        catch (Exception) { _workspaceProblem = "MacWorkspaceError"; }
        UpdateHealth();
        if (_guard.Monitoring && !_shutdown.IsCancellationRequested) _poll.Start();
    }

    private void PollApplications()
    {
        try
        {
            _guard.Tick();
            _workspaceProblem = _guard.HideFailed ? "MacHideError" : null;
        }
        catch (Exception) { _workspaceProblem = "MacWorkspaceError"; }
        UpdateHealth();
    }

    private async Task RelockLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                _folders.Relock(all: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<ApiResult<T>> Run<T>(Func<ApiResult<T>> action, bool authenticated = false)
    {
        var token = Token;
        if (!IsConnected) return ApiResult<T>.Fail("服务未连接", "disconnected");
        try
        {
            var result = await Task.Run(() =>
            {
                if (authenticated && !_config.ValidateToken(token, ClientId))
                    return ApiResult<T>.Fail("未登录或登录已过期", "unauthorized");
                return action();
            });
            if (result.Code == "unauthorized" && Token == token) Token = null;
            return result;
        }
        catch (Exception e) { return ApiResult<T>.Fail(e.Message); }
    }

    public override Task<ApiResult<StatusData>> GetStatusAsync()
    {
        if (!IsConnected) return Task.FromResult(ApiResult<StatusData>.Fail("服务未连接"));
        var settings = _config.GetSettings();
        return Task.FromResult(ApiResult<StatusData>.Success(new StatusData
        {
            HasPassword = _config.HasPassword, Paused = settings.Paused,
            PendingCount = _guard.PendingCount, EnabledLockCount = settings.LockedApps.Count(a => a.Enabled),
        }));
    }

    private static ApiResult<T> Locked<T>(int seconds) => ApiResult<T>.Fail($"错误次数过多，请 {seconds} 秒后再试", "lockout");

    public override async Task<ApiResult<LoginData>> LoginAsync(string password)
    {
        var result = await Run(() =>
        {
            if (_config.LockoutRemainingSeconds is { } wait) return Locked<LoginData>(wait);
            var token = _config.Login(password, ClientId);
            if (token != null) return ApiResult<LoginData>.Success(new LoginData { Token = token });
            Log(LogEvents.LoginFailed);
            return _config.LockoutRemainingSeconds is { } seconds ? Locked<LoginData>(seconds) : ApiResult<LoginData>.Fail("密码错误");
        });
        if (result.Ok && IsConnected) Token = result.Data!.Token;
        return result;
    }

    public override Task LogoutAsync()
    {
        var token = Token;
        Token = null;
        if (token != null) _config.Logout(token, ClientId);
        return Task.CompletedTask;
    }

    public override Task<ApiResult<RecoveryKeyData>> SetupAsync(string password)
        => PasswordAsync(() => _config.Setup(password), "密码已设置，不能重复初始化", null);

    public override Task<ApiResult<RecoveryKeyData>> ChangePasswordAsync(string newPassword)
    {
        var token = Token;
        return PasswordAsync(() => _config.ChangePassword(newPassword, token, ClientId), "未登录或登录已过期", LogEvents.PasswordChanged, true);
    }

    public override Task<ApiResult<RecoveryKeyData>> ResetPasswordAsync(string recoveryKey, string newPassword)
        => PasswordAsync(() => _config.ResetPassword(recoveryKey, newPassword), "恢复密钥不正确", LogEvents.PasswordReset);

    private async Task<ApiResult<RecoveryKeyData>> PasswordAsync(Func<string?> change, string error, string? evt, bool auth = false)
    {
        var result = await Run(() =>
        {
            if (_config.LockoutRemainingSeconds is { } wait) return Locked<RecoveryKeyData>(wait);
            var key = change();
            if (key == null) return ApiResult<RecoveryKeyData>.Fail(error, auth ? "unauthorized" : null);
            if (evt != null) Log(evt);
            return ApiResult<RecoveryKeyData>.Success(new RecoveryKeyData { RecoveryKey = key });
        }, auth);
        if (result.Ok)
        {
            Token = null;
            if (Hello != null) Hello.HasPassword = true;
        }
        return result;
    }

    public override Task<ApiResult<LockSettings>> GetSettingsAsync()
        => Run(() => ApiResult<LockSettings>.Success(_config.GetSettings()), true);

    public override async Task<ApiResult<Empty>> SetSettingsAsync(LockSettings settings)
    {
        var result = await Run(() =>
        {
            _config.SetSettings(settings);
            Log(LogEvents.SettingsChanged);
            return ApiResult<Empty>.Success(new());
        }, true);
        if (result.Ok && IsConnected) ConfigureMonitor(_config.GetSettings());
        return result;
    }

    public override Task<ApiResult<LogListData>> GetLogAsync(int offset, int count) => Run(() =>
    {
        var (entries, total) = LogStore.ReadPage(Math.Max(offset, 0), Math.Clamp(count, 1, 500));
        return ApiResult<LogListData>.Success(new LogListData { Entries = entries, Total = total });
    }, true);

    public override async Task<ApiResult<UnlockResultData>> UnlockAttemptAsync(string requestId, string password)
    {
        if (_config.LockoutRemainingSeconds is { } wait) return Locked<UnlockResultData>(wait);
        try
        {
            return ApiResult<UnlockResultData>.Success(
                await _guard.AttemptAsync(requestId, () => Task.Run(() => _config.VerifyPassword(password))));
        }
        catch (Exception ex) { return ApiResult<UnlockResultData>.Fail(ex.Message); }
    }

    public override Task UnlockCancelAsync(string requestId)
    {
        _guard.Cancel(requestId);
        return Task.CompletedTask;
    }

    public override Task<ApiResult<FolderListData>> FolderListAsync() => Run(() => ApiResult<FolderListData>.Success(_folders.List()), true);
    public override Task<ApiResult<Empty>> FolderAddAsync(string path) => Folder(() => _folders.Lock(path, add: true));
    public override Task<ApiResult<Empty>> FolderLockAsync(string path) => Folder(() => _folders.Lock(path));
    public override Task<ApiResult<Empty>> FolderRemoveAsync(string path) => Folder(() => _folders.Unlock(path, remove: true));
    public override Task<ApiResult<Empty>> FolderUnlockAsync(string path, string? password = null) => Folder(() => _folders.Unlock(path));

    private Task<ApiResult<Empty>> Folder(Action operation) => Run(() =>
    {
        operation();
        return ApiResult<Empty>.Success(new());
    }, true);

    private static void Log(string evt) => LogStore.Append(new LogEntry { Event = evt, User = Environment.UserName });

    public override void Dispose()
    {
        _shutdown.Cancel();
        _poll.Stop();
        if (IsConnected)
        {
            _guard.RevealError -= UpdateHealth;
            _folders.Changed -= OnFoldersChanged;
            FoldersChanged -= UpdateHealth;
            _config.RevokeClientTokens(ClientId);
            _folders.Relock(all: true);
        }
        OnDisconnected();
        _shutdown.Dispose();
    }
}
