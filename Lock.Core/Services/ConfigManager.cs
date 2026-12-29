using System.Security.Cryptography;
using Lock.Core.Models;

namespace Lock.Core.Services;

/// <summary>
/// 内存中的配置 + 管理登录 token。所有修改都会立即落盘。
/// </summary>
public sealed class ConfigManager
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(30);

    private readonly object _sync = new();
    private AppConfig _config;
    private readonly Dictionary<string, (DateTime Expires, int ClientId)> _tokens = new();

    private readonly Action<string>? _diagnostic;

    public ConfigManager(Action<string>? diagnostic = null)
    {
        _diagnostic = diagnostic;
        _config = ConfigStore.Load();
    }

    public bool HasPassword { get { lock (_sync) return _config.HasPassword; } }
    public int FolderRelockMinutes { get { lock (_sync) return _config.Settings.FolderRelockMinutes; } }
    public int MaxAttempts { get { lock (_sync) return _config.Settings.MaxAttempts; } }

    // Untouched parts of the current snapshot are private and immutable. Reuse them so
    // a settings edit need not serialize and parse every directory ACL twice.
    private AppConfig Next() => new()
    {
        Password = _config.Password, Recovery = _config.Recovery,
        Folders = _config.Folders, Settings = _config.Settings,
    };

    /// <summary>在锁内读写文件夹列表并落盘。回调返回 true 表示有修改需要保存。</summary>
    public T UpdateFolders<T>(Func<List<LockedFolder>, (bool Changed, T Result)> action)
    {
        lock (_sync)
        {
            var next = Next();
            next.Folders = GetFoldersSnapshot();
            var (changed, result) = action(next.Folders);
            if (changed)
            {
                ConfigStore.Save(next);
                _config = next;
            }
            return result;
        }
    }

    public List<LockedFolder> GetFoldersSnapshot(bool includeAcl = true, string? path = null)
    {
        lock (_sync)
        {
            return _config.Folders.Where(f => path == null || string.Equals(path, f.Path, StringComparison.OrdinalIgnoreCase))
                .Select(f => new LockedFolder
            {
                Path = f.Path, DisplayName = f.DisplayName, OriginalSddl = f.OriginalSddl,
                Locked = f.Locked, UnlockedAtUtc = f.UnlockedAtUtc,
                LockPending = f.LockPending, MacPermission = f.MacPermission,
                AclEntries = !includeAcl ? [] : f.AclEntries.Select(entry => new FolderAclEntry
                {
                    RelativePath = entry.RelativePath, Identity = entry.Identity, Sddl = entry.Sddl,
                }).ToList(),
            }).ToList();
        }
    }

    /// <summary>返回当前设置的快照（副本），调用方可自由读取。</summary>
    public LockSettings GetSettings()
    {
        lock (_sync) return _config.Settings.Copy();
    }

    // Process notifications are frequent. Preserve rule order while copying only
    // the matched rule, never the complete list for an unrelated process.
    public (LockedApp? App, int UnlockGraceSeconds, int MaxAttempts, bool NameMatched)
        MatchApplication(string exeName, string? fullPath)
    {
        lock (_sync)
        {
            var rules = _config.Settings;
            if (rules.Paused || !_config.HasPassword) return default;
            bool nameMatched = false;
            foreach (var app in rules.LockedApps)
            {
                if (app.Matches(exeName, fullPath))
                    return (app.Copy(), rules.UnlockGraceSeconds, rules.MaxAttempts, true);
                if (app.Enabled && string.Equals(app.ExeName, exeName, StringComparison.OrdinalIgnoreCase))
                    nameMatched = true;
            }
            return (null, 0, 0, nameMatched);
        }
    }

    public void SetSettings(LockSettings settings)
    {
        lock (_sync)
        {
            if (settings.LockedApps == null || settings.LockedApps.Count > 512
                || settings.MaxAttempts is < 1 or > 100 || settings.UnlockGraceSeconds is < 0 or > 604800
                || settings.FolderRelockMinutes is < 0 or > 10080)
                throw new ArgumentException("设置数值越界");
            foreach (var app in settings.LockedApps)
            {
                if (app == null || string.IsNullOrWhiteSpace(app.ExeName) || app.ExeName.Length > 260
                    || app.ExeName != Path.GetFileName(app.ExeName) || !Enum.IsDefined(app.MatchMode)
                    || app.DisplayName == null || app.DisplayName.Length > 256)
                    throw new ArgumentException("应用规则无效");
                app.ExeName = app.ExeName.ToLowerInvariant();
                if (app.MatchMode == MatchMode.FullPath && string.IsNullOrWhiteSpace(app.FullPath))
                    throw new ArgumentException("完整路径匹配必须提供路径");
                if (app.MatchMode == MatchMode.FullPath) app.FullPath = ConfigStore.NormalizeApplicationPath(app.FullPath!);
            }
            var next = Next();
            next.Settings = settings.Copy();
            ConfigStore.Save(next);
            _config = next;
        }
    }

    // ---- 暴力破解防护：连续失败后指数退避锁定 ----
    // 管道对本机所有用户开放，没有这个任何程序都能以每秒几十次的速度试密码。

    private int _failures;
    private DateTime _lockedUntil = DateTime.MinValue;

    /// <summary>当前是否处于锁定期；是则返回剩余秒数。</summary>
    public int? LockoutRemainingSeconds
    {
        get
        {
            lock (_sync)
            {
                var remain = (_lockedUntil - DateTime.UtcNow).TotalSeconds;
                return remain > 0 ? (int)Math.Ceiling(remain) : null;
            }
        }
    }

    /// <summary>校验密码，同时维护失败计数。锁定期内一律返回 false。</summary>
    public bool VerifyPassword(string password)
    {
        if (password == null || password.Length > PasswordHasher.MaxSecretLength) return false;
        lock (_sync)
        {
            if (DateTime.UtcNow < _lockedUntil) return false;

            if (PasswordHasher.Verify(_config.Password, password))
            {
                _failures = 0;
                return true;
            }

            _failures++;
            // 前 5 次不惩罚；之后 10s、20s、40s … 封顶 10 分钟
            if (_failures > 5)
            {
                var seconds = Math.Min(600, 10 * (1 << Math.Min(6, _failures - 6)));
                _lockedUntil = DateTime.UtcNow.AddSeconds(seconds);
                _diagnostic?.Invoke($"密码连续错误 {_failures} 次，锁定 {seconds} 秒");
            }
            return false;
        }
    }

    /// <summary>首次设置密码。已有密码时返回 null。</summary>
    public string? Setup(string password)
    {
        lock (_sync)
        {
            if (_config.HasPassword) return null;
            return SetPasswordCore(password);
        }
    }

    /// <summary>修改密码，返回新的恢复密钥。</summary>
    public string? ChangePassword(string newPassword, string? token, int clientId)
    {
        lock (_sync)
        {
            // Keep token validation and replacement atomic across concurrent sessions.
            if (!ValidateToken(token, clientId)) return null;
            var key = SetPasswordCore(newPassword);
            _tokens.Clear();
            return key;
        }
    }

    /// <summary>用恢复密钥重置密码，成功返回新的恢复密钥，失败返回 null。</summary>
    public string? ResetPassword(string recoveryKey, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(recoveryKey) || recoveryKey.Length > PasswordHasher.MaxSecretLength
            || PasswordHasher.NewPasswordError(newPassword) != null) return null;
        lock (_sync)
        {
            // 恢复密钥与密码共用同一套锁定计数，避免绕过限速去猜密钥
            if (DateTime.UtcNow < _lockedUntil) return null;
            if (!PasswordHasher.Verify(_config.Recovery, RecoveryKey.Normalize(recoveryKey)))
            {
                _failures++;
                if (_failures > 5)
                    _lockedUntil = DateTime.UtcNow.AddSeconds(Math.Min(600, 10 * (1 << Math.Min(6, _failures - 6))));
                return null;
            }
            _failures = 0;
            var key = SetPasswordCore(newPassword);
            _tokens.Clear();
            return key;
        }
    }

    private string SetPasswordCore(string password)
    {
        if (PasswordHasher.NewPasswordError(password) is { } error) throw new ArgumentException(error);
        var key = RecoveryKey.Generate();
        var next = Next();
        next.Password = PasswordHasher.Create(password);
        next.Recovery = PasswordHasher.Create(RecoveryKey.Normalize(key));
        ConfigStore.Save(next);
        _config = next;
        return key;
    }

    // ---- 管理登录 token ----

    public string? Login(string password, int clientId)
    {
        lock (_sync)
        {
            if (!VerifyPassword(password)) return null;

            PruneTokens();
            RevokeClientTokens(clientId);
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            _tokens[token] = (DateTime.UtcNow + TokenLifetime, clientId);
            return token;
        }
    }

    public void Logout(string? token, int clientId)
    {
        if (token == null) return;
        lock (_sync)
            if (_tokens.TryGetValue(token, out var login) && login.ClientId == clientId) _tokens.Remove(token);
    }

    /// <summary>校验 token 并顺延有效期。</summary>
    public bool ValidateToken(string? token, int clientId)
    {
        if (string.IsNullOrEmpty(token)) return false;
        lock (_sync)
        {
            PruneTokens();
            if (!_tokens.TryGetValue(token, out var login) || login.ClientId != clientId) return false;
            _tokens[token] = (DateTime.UtcNow + TokenLifetime, clientId);
            return true;
        }
    }

    private void PruneTokens()
    {
        var now = DateTime.UtcNow;
        foreach (var expired in _tokens.Where(kv => kv.Value.Expires < now).Select(kv => kv.Key).ToList())
            _tokens.Remove(expired);
    }

    public void RevokeClientTokens(int clientId)
    {
        lock (_sync)
            foreach (var token in _tokens.Where(entry => entry.Value.ClientId == clientId).Select(entry => entry.Key).ToList())
                _tokens.Remove(token);
    }
}
