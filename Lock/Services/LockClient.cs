using Lock.Core.Ipc;
using Lock.Core.Models;

namespace Lock.Services;

public sealed record ApiResult<T>(bool Ok, T? Data, string? Error, string? Code)
{
    public static ApiResult<T> Fail(string error, string? code = null) => new(false, default, error, code);
    public static ApiResult<T> Success(T data) => new(true, data, null, null);
}

public sealed class Empty { }

/// <summary>Only the authenticated management operations and display data cross this boundary.</summary>
public abstract class LockClient(Action<Action> post) : IDisposable
{
    public bool IsConnected { get; protected set; }
    public HelloData? Hello { get; protected set; }
    public string? ConnectionError { get; protected set; }
    public string? Token { get; protected set; }
    public event Action? Connected;
    public event Action? Disconnected;
    public event Action? ConnectionErrorChanged;
    public event Action<UnlockRequestEvent>? UnlockRequested;
    public event Action<UnlockClosedEvent>? UnlockClosed;
    public event Action? SettingsChanged;
    public event Action? CredentialsChanged;
    public event Action? FoldersChanged;

    protected void SetConnectionError(string? error)
    {
        if (ConnectionError == error) return;
        ConnectionError = error;
        post(() => ConnectionErrorChanged?.Invoke());
    }

    protected void OnConnected(HelloData hello)
    {
        Hello = hello;
        IsConnected = true;
        SetConnectionError(null);
        post(() => Connected?.Invoke());
    }

    protected void OnDisconnected()
    {
        bool connected = IsConnected;
        IsConnected = false;
        Token = null;
        Hello = null;
        if (connected) post(() => Disconnected?.Invoke());
    }

    protected void RequestUnlock(UnlockRequestEvent request) => post(() => UnlockRequested?.Invoke(request));
    protected void CloseUnlock(UnlockClosedEvent closed) => post(() => UnlockClosed?.Invoke(closed));
    protected void OnSettingsChanged() => post(() => SettingsChanged?.Invoke());
    protected void OnCredentialsChanged()
    {
        Token = null;
        if (Hello != null) Hello.HasPassword = true;
        post(() => CredentialsChanged?.Invoke());
    }
    private int _folderUpdateQueued;
    protected void OnFoldersChanged()
    {
        if (Interlocked.Exchange(ref _folderUpdateQueued, 1) != 0) return;
        post(() =>
        {
            Volatile.Write(ref _folderUpdateQueued, 0);
            FoldersChanged?.Invoke();
        });
    }

    public abstract void Start();
    public abstract Task<ApiResult<StatusData>> GetStatusAsync();
    public abstract Task<ApiResult<RecoveryKeyData>> SetupAsync(string password);
    public abstract Task<ApiResult<LoginData>> LoginAsync(string password);
    public abstract Task LogoutAsync();
    public abstract Task<ApiResult<LockSettings>> GetSettingsAsync();
    public abstract Task<ApiResult<Empty>> SetSettingsAsync(LockSettings settings);
    public abstract Task<ApiResult<RecoveryKeyData>> ChangePasswordAsync(string newPassword);
    public abstract Task<ApiResult<RecoveryKeyData>> ResetPasswordAsync(string recoveryKey, string newPassword);
    public abstract Task<ApiResult<LogListData>> GetLogAsync(int offset, int count);
    public abstract Task<ApiResult<UnlockResultData>> UnlockAttemptAsync(string requestId, string password);
    public abstract Task UnlockCancelAsync(string requestId);
    public abstract Task<ApiResult<FolderListData>> FolderListAsync();
    public abstract Task<ApiResult<Empty>> FolderAddAsync(string path);
    public abstract Task<ApiResult<Empty>> FolderRemoveAsync(string path);
    public abstract Task<ApiResult<Empty>> FolderLockAsync(string path);
    public abstract Task<ApiResult<Empty>> FolderUnlockAsync(string path, string? password = null);
    public abstract void Dispose();
}
