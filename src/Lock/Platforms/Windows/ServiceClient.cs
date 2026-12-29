using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json.Nodes;

using Lock.Core.Ipc;
using Lock.Core.Models;

namespace Lock.Services;

/// <summary>
/// 与服务通信的管道客户端：自动重连、请求/响应配对、事件分发（事件在 UI 线程触发）。
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class ServiceClient(Action<Action> post, bool folderCommand = false) : LockClient(post)
{
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _cts = new();
    private readonly object _sync = new();
    private readonly Dictionary<int, TaskCompletionSource<JsonObject>> _inflight = new();

    private JsonLineChannel? _channel;
    private int _nextId;
    private int _session;
    private bool _disposed;

    /// <summary>后台持续维持连接。</summary>
    public override void Start()
    {
        var ct = _cts.Token;
        _ = Task.Run(() => MaintainAsync(ct), ct);
    }

    private async Task MaintainAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeClientStream? pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(1000, ct).ConfigureAwait(false);
                if (!PipeTrust.IsTrustedServer(pipe, Path.Combine(AppContext.BaseDirectory, "SysGuardSvc.exe"), out var trustError))
                    throw new IOException("管道服务端身份验证失败：" + trustError);

                var channel = new JsonLineChannel(pipe);
                lock (_sync) _channel = channel;

                // 先起读循环，握手响应才有人收
                var readTask = ReadLoopAsync(channel, ct);

                var hello = await RequestAsync<HelloData>(Protocol.Hello, new HelloRequest { FolderCommand = folderCommand }, ct).ConfigureAwait(false);
                if (!hello.Ok || hello.Data == null) throw new IOException("握手失败：" + hello.Error);
                if (hello.Data.Version != Protocol.Version) throw new IOException("管道协议版本不兼容");

                OnConnected(hello.Data);

                await readTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (TimeoutException) { SetConnectionError("服务未连接"); }
            catch (Exception exception)
            {
                SetConnectionError(exception.Message);
                // 服务未运行或连接中断，稍后重试
            }
            finally
            {
                JsonLineChannel? old;
                lock (_sync) { old = _channel; _channel = null; _session++; }
                OnDisconnected();
                old?.Dispose();
                pipe?.Dispose();
                FailAllInflight("连接已断开");

            }

            try { await Task.Delay(ReconnectInterval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ReadLoopAsync(JsonLineChannel channel, CancellationToken ct)
    {
        while (true)
        {
            var msg = await channel.ReadAsync(ct).ConfigureAwait(false);
            if (msg == null) return;

            if (msg["id"] is { } idNode)
            {
                TaskCompletionSource<JsonObject>? tcs;
                lock (_sync) _inflight.Remove(idNode.GetValue<int>(), out tcs);
                tcs?.TrySetResult(msg);
                continue;
            }

            var evt = msg["event"]?.GetValue<string>();
            var data = msg["data"];
            switch (evt)
            {
                case Protocol.EvUnlockRequest:
                    var req = JsonLineChannel.FromNode<UnlockRequestEvent>(data);
                    if (req != null) RequestUnlock(req);
                    break;
                case Protocol.EvUnlockClosed:
                    var closed = JsonLineChannel.FromNode<UnlockClosedEvent>(data);
                    if (closed != null) CloseUnlock(closed);
                    break;
                case Protocol.EvSettingsChanged:
                    OnSettingsChanged();
                    break;
                case Protocol.EvCredentialsChanged:
                    lock (_sync) _session++;
                    OnCredentialsChanged();
                    break;
                case Protocol.EvFoldersChanged:
                    OnFoldersChanged();
                    break;
            }
        }
    }

    private void FailAllInflight(string reason)
    {
        List<TaskCompletionSource<JsonObject>> pending;
        lock (_sync)
        {
            pending = [.. _inflight.Values];
            _inflight.Clear();
        }
        foreach (var tcs in pending)
            tcs.TrySetResult(new JsonObject { ["ok"] = false, ["error"] = reason });
    }

    // ---- 请求 ----

    private async Task<ApiResult<T>> RequestAsync<T>(string type, object? data, CancellationToken ct = default, bool withToken = false)
    {
        JsonLineChannel channel;
        CancellationToken shutdown;
        var token = withToken ? Token : null;
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            if (_disposed || _channel == null) return ApiResult<T>.Fail("服务未连接", "disconnected");
            channel = _channel;
            shutdown = _cts.Token;
            _inflight[id] = tcs;
        }

        var request = new JsonObject { ["id"] = id, ["type"] = type };
        if (withToken) request["token"] = token;
        if (data != null) request["data"] = JsonLineChannel.ToNode(data);
        var duration = type is Protocol.FolderAdd or Protocol.FolderLock or Protocol.FolderUnlock or Protocol.FolderRemove
            ? TimeSpan.FromMinutes(5) : RequestTimeout;
        using var timeout = new CancellationTokenSource(duration);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token, shutdown);

        try
        {
            await channel.SendAsync(request, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_sync) _inflight.Remove(id);
            return ApiResult<T>.Fail("发送失败：" + ex.Message, "disconnected");
        }

        JsonObject response;
        try
        {
            response = await tcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_sync) _inflight.Remove(id);
            return ApiResult<T>.Fail("请求超时", "timeout");
        }

        var ok = response["ok"]?.GetValue<bool>() == true;
        if (!ok)
        {
            var code = response["code"]?.GetValue<string>();
            // 服务端 token 30 分钟过期；被拒后清掉本地 token，UI 才会重新要求登录
            if (code == "unauthorized" && withToken && token == Token) Token = null;
            return ApiResult<T>.Fail(response["error"]?.GetValue<string>() ?? "未知错误", code);
        }

        return new ApiResult<T>(true, JsonLineChannel.FromNode<T>(response["data"]), null, null);
    }


    public override Task<ApiResult<StatusData>> GetStatusAsync() => RequestAsync<StatusData>(Protocol.GetStatus, null);

    public override async Task<ApiResult<RecoveryKeyData>> SetupAsync(string password)
    {
        var result = await RequestAsync<RecoveryKeyData>(Protocol.Setup, new PasswordData { Password = password });
        if (result.Ok && Hello != null) Hello.HasPassword = true;
        return result;
    }

    public override async Task<ApiResult<LoginData>> LoginAsync(string password)
    {
        int session;
        lock (_sync) session = _session;
        var r = await RequestAsync<LoginData>(Protocol.Login, new PasswordData { Password = password });
        if (r.Ok)
        {
            lock (_sync)
            {
                if (session != _session || !IsConnected || _disposed)
                    return ApiResult<LoginData>.Fail("未登录或登录已过期", "unauthorized");
                Token = r.Data?.Token;
            }
        }
        return r;
    }

    public override async Task LogoutAsync()
    {
        lock (_sync) _session++;
        if (Token == null) return;
        var request = RequestAsync<Empty>(Protocol.Logout, null, withToken: true);
        Token = null;
        await request;
    }

    public override Task<ApiResult<LockSettings>> GetSettingsAsync()
        => RequestAsync<LockSettings>(Protocol.GetSettings, null, withToken: true);

    public override Task<ApiResult<Empty>> SetSettingsAsync(LockSettings settings)
        => RequestAsync<Empty>(Protocol.SetSettings, settings, withToken: true);

    public override async Task<ApiResult<RecoveryKeyData>> ChangePasswordAsync(string newPassword)
    {
        var result = await RequestAsync<RecoveryKeyData>(Protocol.ChangePassword, new PasswordData { Password = newPassword }, withToken: true);
        if (result.Ok) Token = null;
        return result;
    }

    public override async Task<ApiResult<RecoveryKeyData>> ResetPasswordAsync(string recoveryKey, string newPassword)
    {
        var result = await RequestAsync<RecoveryKeyData>(Protocol.ResetPassword, new ResetPasswordData { RecoveryKey = recoveryKey, NewPassword = newPassword });
        if (result.Ok) Token = null;
        return result;
    }

    public override Task<ApiResult<LogListData>> GetLogAsync(int offset, int count)
        => RequestAsync<LogListData>(Protocol.GetLog, new GetLogData { Offset = offset, Count = count }, withToken: true);

    public override Task<ApiResult<UnlockResultData>> UnlockAttemptAsync(string requestId, string password)
        => RequestAsync<UnlockResultData>(Protocol.UnlockAttempt, new UnlockAttemptData { RequestId = requestId, Password = password });

    public override Task UnlockCancelAsync(string requestId)
        => RequestAsync<Empty>(Protocol.UnlockCancel, new UnlockCancelData { RequestId = requestId });

    // ---- 文件夹锁 ----

    public Task<ApiResult<FolderStatusData>> FolderStatusAsync(string path)
        => RequestAsync<FolderStatusData>(Protocol.FolderStatus, new FolderPathData { Path = path });

    public override Task<ApiResult<FolderListData>> FolderListAsync()
        => RequestAsync<FolderListData>(Protocol.FolderList, null, withToken: true);

    public override Task<ApiResult<Empty>> FolderAddAsync(string path)
        => RequestAsync<Empty>(Protocol.FolderAdd, new FolderPathData { Path = path }, withToken: true);

    public override Task<ApiResult<Empty>> FolderRemoveAsync(string path)
        => RequestAsync<Empty>(Protocol.FolderRemove, new FolderPathData { Path = path }, withToken: true);

    public override Task<ApiResult<Empty>> FolderLockAsync(string path)
        => RequestAsync<Empty>(Protocol.FolderLock, new FolderPathData { Path = path });

    /// <summary>password 为 null 时以当前登录 token 鉴权（管理界面），否则用密码（右键菜单）。</summary>
    public override Task<ApiResult<Empty>> FolderUnlockAsync(string path, string? password = null)
        => RequestAsync<Empty>(Protocol.FolderUnlock, new FolderUnlockData { Path = path, Password = password }, withToken: password == null);

    /// <summary>等待连接建立（右键菜单等一次性流程用）。</summary>
    public async Task<bool> WaitConnectedAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!IsConnected && DateTime.UtcNow < deadline)
            await Task.Delay(100);
        return IsConnected;
    }

    public override void Dispose()
    {
        JsonLineChannel? ch;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ch = _channel;
            _channel = null;
        }
        _cts.Cancel();
        OnDisconnected();
        ch?.Dispose();
        _cts.Dispose();
    }
}
