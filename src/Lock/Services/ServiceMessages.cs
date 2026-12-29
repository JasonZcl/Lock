using System.Text.RegularExpressions;
using Lock.Core.Models;

namespace Lock.Services;

internal static partial class Strings
{
    // The Windows service and existing JSONL files use the original Chinese vocabulary.
    // Keep it on the wire and on disk so upgrades never rewrite a user's audit history.
    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        [LogEvents.Unlocked] = "App unlocked",
        [LogEvents.WrongPassword] = "Incorrect password",
        [LogEvents.Cancelled] = "Cancelled",
        [LogEvents.AttemptsExceeded] = "Attempt limit reached",
        [LogEvents.NoAgent] = "Closed · no tray app",
        [LogEvents.AgentLost] = "Closed · tray app disconnected",
        [LogEvents.GracePass] = "Grace period",
        [LogEvents.ChildPass] = "Child process allowed",
        [LogEvents.SuspendFailed] = "Could not suspend app",
        [LogEvents.HideFailed] = "Could not hide app",
        [LogEvents.PasswordChanged] = "Password changed",
        [LogEvents.PasswordReset] = "Password reset with recovery key",
        [LogEvents.SettingsChanged] = "Settings changed",
        [LogEvents.LoginFailed] = "Sign-in failed",
        [LogEvents.FolderAdded] = "Folder added",
        [LogEvents.FolderRemoved] = "Folder removed",
        [LogEvents.FolderLocked] = "Folder locked",
        [LogEvents.FolderUnlocked] = "Folder unlocked",
        [LogEvents.FolderRelocked] = "Folder locked automatically",
        [LogEvents.FolderUnlockFailed] = "Incorrect folder password",
        [LogEvents.FolderError] = "Folder operation failed",
        ["服务启动"] = "Service startup",
        ["托盘程序断开"] = "Tray app disconnected",
        ["到期"] = "Timer expired",
        ["开始菜单快捷方式"] = "Start menu",
        ["开始菜单快捷方式（名称近似）"] = "Start menu · similar name",
        ["注册表 DisplayIcon"] = "Registry icon",
        ["安装目录扫描"] = "Install folder",
        ["服务未连接"] = "The service is not connected.",
        ["连接已断开"] = "Disconnected from the service.",
        ["请求超时"] = "The request timed out. Refresh to check the result.",
        ["内部错误"] = "The operation failed. Check service.log for details.",
        ["无法启动服务程序"] = "Could not start the service executable.",
        ["未知错误"] = "An unexpected error occurred.",
        ["完整路径匹配必须提供路径"] = "Choose a path for full-path matching.",
        ["配置文件超过 64 MB，已取消修改"] = "Configuration exceeds 64 MB. Changes were cancelled.",
        ["配置备份过大，已取消修改"] = "The configuration backup is too large. Changes were cancelled.",
        ["主配置保存和备份回滚均失败，请核查配置文件后再启动服务。"] = "Could not save or roll back. Check the configuration before restarting the service.",
        ["密码已设置，不能重复初始化"] = "A password is already set. Sign in instead.",
        ["密码长度必须为 8–256 位"] = "Use 8 to 256 characters for your password.",
        ["未登录或登录已过期"] = "Sign in again to continue.",
        ["恢复密钥不正确"] = "Incorrect recovery key.",
        ["设置数值越界"] = "A setting is outside the allowed range.",
        ["应用规则无效"] = "Invalid app rule.",
        ["文件夹不存在"] = "Folder not found.",
        ["路径无效"] = "Invalid path.",
        ["文件夹不存在（已被移动或删除？）"] = "Folder not found. It may have been moved or deleted.",
        ["仅支持本地磁盘的绝对路径"] = "Choose an absolute path on a local drive.",
        ["不允许设备路径、数据流或含尾随空格/点的路径"] = "Device paths, streams and trailing dots or spaces are not supported.",
        ["不能锁定整个磁盘"] = "A whole drive cannot be locked.",
        ["仅支持 NTFS/ReFS 本地磁盘"] = "Choose a local NTFS or ReFS drive.",
        ["不能锁定系统目录、程序目录或应用锁自身所在目录（及其上级目录）"] = "System, program and AppLock folders and their parents cannot be locked.",
        ["不能锁定整个用户目录，请选择其中的子文件夹"] = "Choose a subfolder of your home folder.",
        ["不能锁定整个用户配置目录"] = "A whole user profile cannot be locked.",
        ["该文件夹（或其上级/下级）已在列表中"] = "This folder, a parent or a subfolder is already protected.",
        ["该文件夹不在列表中"] = "This folder is not protected.",
        ["文件夹不存在或不可访问，已保留原始权限记录"] = "Folder missing or inaccessible. The original permissions have been retained.",
        ["旧版本文件夹需要先用密码解锁一次，再重新锁定以升级子文件保护"] = "Unlock this older rule once, then lock it again to protect its contents.",
        ["当前进程没有修改文件夹所有者的特权"] = "The service lacks permission to change folder ownership.",
        ["锁定期间文件夹内容发生变化，请先恢复权限"] = "Folder contents changed while locked. Restore permissions first.",
        ["文件夹嵌套层级超过 128"] = "The folder is more than 128 levels deep.",
        ["单个文件夹最多保护 10000 个文件和目录"] = "One folder can contain up to 10,000 files and folders.",
        ["锁定时新增了文件，请重试"] = "A file was added during locking. Please try again.",
        ["缺少原始权限；保留记录，禁止猜测恢复 ACL"] = "Original permission data missing. The recovery record was retained.",
        ["管道协议版本不兼容"] = "Incompatible service version. Update AppLock.",
        ["无法查询管道服务端进程"] = "Could not identify the service process.",
        ["管道进程与正在运行的独立后台服务不一致"] = "The connected process does not match the running service.",
        ["后台服务没有注册为 LocalSystem 独立服务"] = "The service must run independently as LocalSystem.",
        ["后台服务的注册路径与托盘程序所在目录不一致"] = "Service and AppLock are installed in different locations.",
        ["后台服务在连接校验期间已停止或重启"] = "The service stopped or restarted during verification.",
        ["配置文件丢失，已停止保护初始化，请恢复配置备份。"] = "Configuration missing. Restore a backup before continuing.",
        ["配置和备份均不可用，请恢复配置；禁止重新初始化密码。"] = "Configuration and backup unavailable. Restore them before continuing.",
        ["数据目录不能是符号链接"] = "The data folder must not be a symbolic link.",
        ["操作超时。"] = "The operation timed out.",
        ["The operation has timed out."] = "The operation timed out.",
    };

    private static readonly (string Prefix, string Text)[] ErrorPrefixes =
    [
        ("管道服务端身份验证失败：", "Service identity verification failed"),
        ("管道所有者不是 SYSTEM 或管理员组：", "Unexpected pipe owner"),
        ("握手失败：", "Connection failed"),
        ("发送失败：", "Sending failed"),
        ("锁定失败：", "Lock failed"),
        ("解锁失败：", "Unlock failed"),
        ("路径不安全或不可访问：", "Unsafe or inaccessible path"),
        ("不允许重解析点：", "Links or reparse points are not supported"),
        ("不允许锁定含硬链接的文件：", "Hard links are not supported"),
        ("文件身份与恢复记录不一致：", "File differs from the recovery record"),
        ("路径目标发生变化：", "Path target changed"),
        ("权限锁定验证失败：", "Could not verify permissions"),
        ("恢复后的文件权限与备份不一致：", "Restored permissions do not match the backup"),
        ("部分文件权限未能恢复：", "Some permissions could not be restored"),
    ];

    public static string Message(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return T("Unknown");
        if (Catalog.ContainsKey(text)) return T(text);
        if (Preferences.Current.Chinese) return text;
        if (English.TryGetValue(text, out var translated)) return translated;
        if (WaitPattern().Match(text) is { Success: true } wait) return T("Lockout", wait.Groups[1].Value);
        if (SettingsPattern().Match(text) is { Success: true } status)
            return $"Enabled apps · {status.Groups[1].Value}   Paused · {status.Groups[2].Value}";
        if (ExitPattern().Match(text) is { Success: true } exit)
            return $"The operation failed (exit code {exit.Groups[1].Value}). See service.log for details.";
        if (DetailPattern().Match(text) is { Success: true } detail)
            return (detail.Groups[1].Value switch
            {
                "父进程" => "Parent PID",
                "剩余" => "Attempts left",
                _ => "Processes",
            }) + " · " + detail.Groups[2].Value;
        foreach (var (prefix, description) in ErrorPrefixes)
            if (text.StartsWith(prefix, StringComparison.Ordinal)) return description + " · " + Message(text[prefix.Length..]);
        return text;
    }

    [GeneratedRegex(@"^(?:错误次数过多，请 |密码错误，错误次数过多，已锁定 )(\d+) 秒")]
    private static partial Regex WaitPattern();
    [GeneratedRegex(@"^(\d+) 个程序启用，暂停=(True|False)$")]
    private static partial Regex SettingsPattern();
    [GeneratedRegex(@"^操作失败（退出码 (-?\d+)），详情见 service\.log$")]
    private static partial Regex ExitPattern();
    [GeneratedRegex(@"^(父进程|剩余|共) (\d+)(?: 次| 个进程)?$")]
    private static partial Regex DetailPattern();
}
