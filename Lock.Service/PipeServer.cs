using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Services;

namespace Lock.Service;

/// <summary>
/// 命名管道服务端：接受托盘程序连接并分发请求。
/// </summary>
public sealed class PipeServer
{
    private readonly ConfigManager _config;
    private readonly AgentHub _agents;
    private readonly LockEngine _engine;
    private readonly FolderManager _folders;

    public PipeServer(ConfigManager config, AgentHub agents, LockEngine engine, FolderManager folders)
    {
        _config = config;
        _agents = agents;
        _engine = engine;
        _folders = folders;
        _folders.Changed += () =>
        {
            foreach (var c in _agents.All()) _ = c.SendEventAsync(Protocol.EvFoldersChanged, new { });
        };
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var pipes = new List<NamedPipeServerStream>();
        try
        {
            for (var index = 0; index < 16; index++) pipes.Add(CreatePipe(index == 0));
            await Task.WhenAll(pipes.Select(pipe => AcceptAsync(pipe, ct))).ConfigureAwait(false);
        }
        finally
        {
            foreach (var pipe in pipes) pipe.Dispose();
        }
    }

    private async Task AcceptAsync(NamedPipeServerStream initial, CancellationToken ct)
    {
        var pipe = initial;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    await ServeAsync(pipe, ct).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // A short-lived client can close between the native accept and the first read.
                }
                ct.ThrowIfCancellationRequested();
                // A broken stream reports IsConnected=false but cannot accept again.
                // Rotate the handle so late writes cannot reach a different client. Create
                // the next listener first to keep ownership of the pipe name at all times.
                var next = CreatePipe(firstInstance: false);
                pipe.Dispose();
                pipe = next;
            }
        }
        finally { pipe.Dispose(); }
    }

    private static NamedPipeServerStream CreatePipe(bool firstInstance)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = CreateSecurity(identity.User ?? throw new UnauthorizedAccessException("无法获取服务进程身份"));
        return NamedPipeServerStreamAcl.Create(
            Protocol.PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            inBufferSize: 0,
            outBufferSize: 0,
            security);
    }

    private static PipeSecurity CreateSecurity(SecurityIdentifier owner)
    {
        var security = new PipeSecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        // 任何已登录用户都可以连接；安全性由密码校验保证，而不是管道 ACL
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        // 创建后续实例需要 CreateNewInstance 权限；前台调试（非 SYSTEM）运行时也要能建第二个实例
        security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var client = new ClientSession(pipe) { CanPrompt = false };
        if (!AgentHub.IsGenuine(client) && !Protocol.AllowDebugClients) return;
        ServiceLog.Info($"客户端连接：#{client.Id} pid={client.ProcessId} session={client.SessionId} user={client.UserName}");
        _agents.Add(client);
        try
        {
            await client.RunAsync(HandleAsync, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ServiceLog.Error($"客户端 #{client.Id} 异常", ex);
        }
        finally
        {
            _config.RevokeClientTokens(client.Id);
            _agents.Remove(client);
            ServiceLog.Info($"客户端断开：#{client.Id}");
        }
    }

    // ---- 请求分发 ----

    private Task<JsonObject> HandleAsync(ClientSession client, JsonObject request)
    {
        var type = request["type"]?.GetValue<string>() ?? "";
        var token = request["token"]?.GetValue<string>();
        var data = request["data"];

        JsonObject result = type switch
        {
            Protocol.Hello => HandleHello(client, Get<HelloRequest>(data)),
            Protocol.GetStatus => Ok(Status()),
            Protocol.Setup => HandleSetup(client, Get<PasswordData>(data)),
            Protocol.Login => HandleLogin(client, Get<PasswordData>(data)),
            Protocol.Logout => Do(() => _config.Logout(token, client.Id)),
            Protocol.ResetPassword => HandleReset(client, Get<ResetPasswordData>(data)),
            Protocol.UnlockAttempt => HandleAttempt(client, Get<UnlockAttemptData>(data)),
            Protocol.UnlockCancel => Do(() => _engine.Cancel(client, Get<UnlockCancelData>(data).RequestId)),

            // 文件夹锁
            Protocol.FolderStatus => Ok(_folders.Status(Get<FolderPathData>(data).Path)),
            Protocol.FolderLock => Result(_folders.Lock(Get<FolderPathData>(data).Path, client.UserName)),
            Protocol.FolderUnlock => HandleFolderUnlock(client, token, Get<FolderUnlockData>(data)),
            Protocol.FolderList => Auth(client, token, () => Ok(_folders.List())),
            Protocol.FolderAdd => Auth(client, token, () => Result(_folders.Add(Get<FolderPathData>(data).Path, client.UserName))),
            Protocol.FolderRemove => Auth(client, token, () => Result(_folders.Remove(Get<FolderPathData>(data).Path, client.UserName))),

            // 以下需要登录
            Protocol.GetSettings => Auth(client, token, () => Ok(_config.GetSettings())),
            Protocol.SetSettings => Auth(client, token, () => HandleSetSettings(client, Get<LockSettings>(data))),
            Protocol.ChangePassword => HandleChangePassword(client, token, Get<PasswordData>(data)),
            Protocol.GetLog => Auth(client, token, () => HandleGetLog(Get<GetLogData>(data))),

            _ => Fail("未知请求类型：" + type),
        };

        return Task.FromResult(result);
    }

    private StatusData Status()
    {
        var s = _config.GetSettings();
        return new StatusData
        {
            HasPassword = _config.HasPassword,
            Paused = s.Paused,
            EnabledLockCount = s.LockedApps.Count(a => a.Enabled),
            PendingCount = _engine.PendingCount,
        };
    }

    private JsonObject HandleHello(ClientSession client, HelloRequest request)
    {
        client.CanPrompt = !request.FolderCommand;
        return Ok(new HelloData { HasPassword = _config.HasPassword, SessionId = client.SessionId });
    }

    private JsonObject HandleSetup(ClientSession client, PasswordData d)
    {
        if (PasswordHasher.NewPasswordError(d.Password) is { } error) return Fail(error);
        var key = _config.Setup(d.Password);
        return key == null ? Fail("密码已设置，不能重复初始化") : CredentialsChanged(client, key);
    }

    private JsonObject HandleLogin(ClientSession client, PasswordData d)
    {
        if (_config.LockoutRemainingSeconds is { } locked)
            return Fail($"错误次数过多，请 {locked} 秒后再试", "lockout");

        var token = _config.Login(d.Password, client.Id);
        if (token != null) return Ok(new LoginData { Token = token });

        LogStore.Append(new LogEntry { Event = LogEvents.LoginFailed, SessionId = client.SessionId, User = client.UserName });
        return Fail(_config.LockoutRemainingSeconds is { } l2 ? $"密码错误，错误次数过多，已锁定 {l2} 秒" : "密码错误");
    }

    private JsonObject HandleReset(ClientSession client, ResetPasswordData d)
    {
        if (PasswordHasher.NewPasswordError(d.NewPassword) is { } error) return Fail(error);
        if (_config.LockoutRemainingSeconds is { } locked)
            return Fail($"错误次数过多，请 {locked} 秒后再试", "lockout");
        var key = _config.ResetPassword(d.RecoveryKey, d.NewPassword);
        if (key == null) return Fail("恢复密钥不正确");

        LogStore.Append(new LogEntry { Event = LogEvents.PasswordReset, SessionId = client.SessionId, User = client.UserName });
        return CredentialsChanged(client, key);
    }

    private JsonObject HandleChangePassword(ClientSession client, string? token, PasswordData d)
    {
        if (PasswordHasher.NewPasswordError(d.Password) is { } error) return Fail(error);
        var key = _config.ChangePassword(d.Password, token, client.Id);
        if (key == null) return Fail("未登录或登录已过期", "unauthorized");
        LogStore.Append(new LogEntry { Event = LogEvents.PasswordChanged, SessionId = client.SessionId, User = client.UserName });
        return CredentialsChanged(client, key);
    }

    private JsonObject CredentialsChanged(ClientSession client, string key)
    {
        foreach (var other in _agents.All().Where(c => c != client))
            _ = other.SendEventAsync(Protocol.EvCredentialsChanged, new { });
        return Ok(new RecoveryKeyData { RecoveryKey = key });
    }

    private JsonObject HandleSetSettings(ClientSession client, LockSettings settings)
    {
        _config.SetSettings(settings);
        // 新加的锁对应的程序如果正在运行，它的子进程不应被拦截
        _engine.AdoptRunningProcesses();
        LogStore.Append(new LogEntry
        {
            Event = LogEvents.SettingsChanged,
            SessionId = client.SessionId,
            User = client.UserName,
            Detail = $"{settings.LockedApps.Count(a => a.Enabled)} 个程序启用，暂停={settings.Paused}",
        });

        // 通知其他托盘程序刷新
        foreach (var other in _agents.All().Where(c => c != client))
            _ = other.SendEventAsync(Protocol.EvSettingsChanged, new { });

        return Ok(new { });
    }

    private static JsonObject HandleGetLog(GetLogData d)
    {
        var (entries, total) = LogStore.ReadPage(Math.Max(0, d.Offset), Math.Clamp(d.Count, 1, 500));
        return Ok(new LogListData { Entries = entries, Total = total });
    }

    private JsonObject HandleFolderUnlock(ClientSession client, string? token, FolderUnlockData d)
    {
        // 管理界面已登录 → 免密；右键菜单 → 必须给密码（同样受暴力破解锁定约束）
        if (!_config.ValidateToken(token, client.Id))
        {
            if (d.Password == null) return Fail("未登录或登录已过期", "unauthorized");
            if (_config.LockoutRemainingSeconds is { } locked)
                return Fail($"错误次数过多，请 {locked} 秒后再试", "lockout");
            if (string.IsNullOrEmpty(d.Password) || !_config.VerifyPassword(d.Password))
            {
                LogStore.Append(new LogEntry { Event = LogEvents.FolderUnlockFailed, FullPath = d.Path, DisplayName = Path.GetFileName(d.Path), SessionId = client.SessionId, User = client.UserName });
                return Fail(_config.LockoutRemainingSeconds is { } l2 ? $"密码错误，错误次数过多，已锁定 {l2} 秒" : "密码错误");
            }
        }
        return Result(_folders.Unlock(d.Path, client.UserName));
    }

    private static JsonObject Result(string? error) => error == null ? Ok(new { }) : Fail(error);

    private JsonObject HandleAttempt(ClientSession client, UnlockAttemptData d)
        => _config.LockoutRemainingSeconds is { } seconds
            ? Fail($"错误次数过多，请 {seconds} 秒后再试", "lockout")
            : Ok(_engine.Attempt(client, d.RequestId, d.Password));

    // ---- 小工具 ----

    private JsonObject Auth(ClientSession client, string? token, Func<JsonObject> action)
        => _config.ValidateToken(token, client.Id) ? action() : Fail("未登录或登录已过期", "unauthorized");

    private static T Get<T>(JsonNode? node) where T : new()
        => JsonLineChannel.FromNode<T>(node) ?? new T();

    private static JsonObject Ok<T>(T data) => new() { ["ok"] = true, ["data"] = JsonLineChannel.ToNode(data) };

    private static JsonObject Do(Action action)
    {
        action();
        return Ok(new { });
    }

    private static JsonObject Fail(string message, string? code = null)
    {
        var o = new JsonObject { ["ok"] = false, ["error"] = message };
        if (code != null) o["code"] = code;
        return o;
    }
}
