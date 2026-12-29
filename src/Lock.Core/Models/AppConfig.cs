using System.Text.Json.Serialization;

namespace Lock.Core.Models;

/// <summary>
/// Windows 服务或 macOS 本地代理保存的完整配置。管理界面只接收设置和目录状态。
/// </summary>
public sealed class AppConfig
{
    /// <summary>解锁密码。为 null 表示尚未初始化。</summary>
    public SecretRecord? Password { get; set; }

    /// <summary>忘记密码时使用的恢复密钥。</summary>
    public SecretRecord? Recovery { get; set; }

    public LockSettings Settings { get; set; } = new();

    /// <summary>被锁文件夹及其运行时状态（原始权限必须持久化，否则无法恢复）。</summary>
    public List<LockedFolder> Folders { get; set; } = [];

    [JsonIgnore]
    public bool HasPassword => Password != null;
}

public sealed class LockedFolder
{
    /// <summary>规范化后的绝对路径。</summary>
    public string Path { get; set; } = "";

    public string DisplayName { get; set; } = "";

    /// <summary>锁定前的安全描述符（SDDL：所有者 + 组 + DACL），解锁时据此恢复。</summary>
    public string? OriginalSddl { get; set; }
    public List<FolderAclEntry> AclEntries { get; set; } = [];
    public MacPermission? MacPermission { get; set; }
    public bool LockPending { get; set; }

    public bool Locked { get; set; }

    /// <summary>最近一次解锁时间（UTC），用于自动重新锁定。</summary>
    public DateTime? UnlockedAtUtc { get; set; }
}

/// <summary>macOS 文件夹的原始权限和身份，恢复时必须同时匹配。</summary>
public sealed record MacPermission(string Identity, int Mode);

public sealed class FolderAclEntry
{
    public string RelativePath { get; set; } = "";
    public string Identity { get; set; } = "";
    public string Sddl { get; set; } = "";
}

/// <summary>PBKDF2 哈希后的密钥记录。</summary>
public sealed class SecretRecord
{
    public string Hash { get; set; } = "";
    public string Salt { get; set; } = "";
    public int Iterations { get; set; }
}

/// <summary>可以通过管道下发给托盘程序、并允许其（登录后）修改的设置。</summary>
public sealed class LockSettings
{
    public List<LockedApp> LockedApps { get; set; } = [];

    /// <summary>解锁后在多少秒内，同一程序再次启动无需输密码（0 表示每次都要）。</summary>
    public int UnlockGraceSeconds { get; set; } = 0;

    /// <summary>连续输错多少次后自动结束目标进程。</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>是否暂停保护。</summary>
    public bool Paused { get; set; }

    /// <summary>文件夹解锁后多少分钟自动重新锁定（0 表示不自动锁，直到注销/手动锁定）。</summary>
    public int FolderRelockMinutes { get; set; } = 10;

    public LockSettings Copy()
    {
        var copy = (LockSettings)MemberwiseClone();
        copy.LockedApps = LockedApps.Select(app => app.Copy()).ToList();
        return copy;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<MatchMode>))]
public enum MatchMode
{
    /// <summary>只比较可执行文件名（不区分目录）。</summary>
    ExeName,

    /// <summary>比较完整路径（不区分大小写）。</summary>
    FullPath,
}

public sealed class LockedApp
{
    public LockedApp Copy() => (LockedApp)MemberwiseClone();

    /// <summary>可执行文件名或 macOS 应用包名（含 .exe 或 .app）。</summary>
    public string ExeName { get; set; } = "";

    /// <summary>可执行文件完整路径。MatchMode = FullPath 时必填。</summary>
    public string? FullPath { get; set; }

    public string DisplayName { get; set; } = "";

    public bool Enabled { get; set; } = true;

    public MatchMode MatchMode { get; set; } = MatchMode.FullPath;

    /// <summary>用于区分“同一个被锁程序”的键（多进程放行、宽限期都按此键计算）。</summary>
    [JsonIgnore]
    public string Key => MatchMode == MatchMode.FullPath && !string.IsNullOrEmpty(FullPath)
        ? "path:" + FullPath.ToLowerInvariant()
        : "exe:" + ExeName.ToLowerInvariant();

    public bool Matches(string exeName, string? fullPath)
    {
        if (!Enabled) return false;

        if (MatchMode == MatchMode.FullPath && !string.IsNullOrEmpty(FullPath))
        {
            return fullPath != null && string.Equals(fullPath, FullPath, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(exeName, ExeName, StringComparison.OrdinalIgnoreCase);
    }
}
