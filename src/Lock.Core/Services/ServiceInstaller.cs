using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Lock.Core.Native;

namespace Lock.Core.Services;

/// <summary>
/// 安装 / 卸载 Windows 服务与托盘程序的登录自启计划任务。全部操作需要管理员权限。
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class ServiceInstaller
{
    public const string ServiceName = "AppLockService";
    private static bool Chinese => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
    public static string ServiceDisplayName => Chinese ? "AppLock 应用锁服务" : "AppLock Service";
    public static string ServiceDescription => Chinese ? "管理应用锁的应用和文件夹保护。" : "Manages application and folder protection for AppLock.";
    public const string TaskName = "AppLock Agent";

    // 加固后的服务权限（SDDL）：
    //   SYSTEM 完全控制；Administrators 拥有除“停止/暂停”外的一切（含改权限/删除，供本工具卸载用）；
    //   普通已认证用户仅可查询状态。
    // 效果：services.msc / 任务管理器里的“停止”对管理员也是灰的/被拒；只有 SYSTEM 能停。
    // 注意：管理员仍可用命令行 sc sdset 把权限改回去——这是用户态方案的上限，只挡不懂命令行的人。
    private const string HardenedSddl =
        "D:(A;;CCDCLCSWRPWPDTLOCRRCWDWO;;;SY)(A;;CCDCLCSWRPLOCRRCWDWOSD;;;BA)(A;;CCLCSWLOCRRC;;;AU)";
    // 卸载前先设回可停止（授予 Administrators 停止权），否则本工具自己也停不掉服务。
    private const string PermissiveSddl =
        "D:(A;;CCDCLCSWRPWPDTLOCRRCWDWO;;;SY)(A;;CCDCLCSWRPWPDTLOCRRCWDWOSD;;;BA)(A;;CCLCSWLOCRRC;;;AU)";

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public enum ServiceState { NotInstalled, Stopped, Running, Other }

    public static ServiceState QueryState() => ServiceIdentity.ReadStatus(ServiceName).State switch
    {
        0 => ServiceState.NotInstalled,
        1 => ServiceState.Stopped,
        4 => ServiceState.Running,
        _ => ServiceState.Other,
    };

    /// <summary>
    /// 安装服务并启动，同时注册托盘程序的登录自启任务。
    /// </summary>
    public static void Install(string servicePath, string agentPath)
    {
        if (!IsAdministrator()) throw new InvalidOperationException("需要管理员权限。");
        if (!File.Exists(servicePath)) throw new FileNotFoundException("找不到服务程序", servicePath);

        ConfigStore.EnsureSecuredDirectory();

        var quotedPath = $"\"\\\"{servicePath}\\\"\"";

        var initial = StableState();
        if (initial != ServiceState.NotInstalled)
        {
            // Reconfigure in place. A delete/create pair can leave a service marked
            // for deletion while another program has its registration open.
            WithStoppedService(initial, StopExisting,
                () => Check(Run("sc.exe", $"config {ServiceName} binPath= {quotedPath} start= auto DisplayName= \"{ServiceDisplayName}\"")),
                StartAndWait);
        }
        else
        {
            Check(Run("sc.exe", $"create {ServiceName} binPath= {quotedPath} start= auto DisplayName= \"{ServiceDisplayName}\""));
        }
        Run("sc.exe", $"description {ServiceName} \"{ServiceDescription}\"");
        // 崩溃 / 被强杀后 5 秒自动重启（重要：deliberate 的 sc stop 不算失败不会触发，
        // 但用任务管理器“结束”SYSTEM 进程算崩溃，会被这条拉起来）
        Run("sc.exe", $"failure {ServiceName} reset= 0 actions= restart/5000/restart/5000/restart/5000");
        StartAndWait();

        // 启动成功后再加固权限：非 SYSTEM 无法停止 / 暂停
        Check(Run("sc.exe", $"sdset {ServiceName} {HardenedSddl}"));

        if (File.Exists(agentPath))
        {
            InstallAgentTask(agentPath);
            InstallContextMenu(agentPath);
        }
    }

    public static void Uninstall(bool keepData = true)
    {
        if (!IsAdministrator()) throw new InvalidOperationException("需要管理员权限。");

        var initial = StableState();
        WithStoppedService(initial, StopExisting, () =>
        {
            RestoreAllFolders();
            if (initial != ServiceState.NotInstalled) Check(Run("sc.exe", $"delete {ServiceName}"));
        }, StartAndWait);
        // Nothing below runs unless both folder recovery and service removal succeeded.
        Run("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F");
        RemoveContextMenu();

        if (!keepData && Directory.Exists(ConfigStore.DataDirectory))
            Directory.Delete(ConfigStore.DataDirectory, recursive: true);
    }

    /// <summary>恢复配置中所有仍处于锁定状态的文件夹的权限。失败的记录下来抛给调用方。</summary>
    public static void RestoreAllFolders()
    {
        var config = ConfigStore.Load();
        if (config.Folders.Count == 0) return;
        FolderLocker.EnsurePrivileges();
        // Fail before writing the first ACL if any protected directory is missing.
        // Identity and child entries are verified on pinned handles during restore.
        ValidateRecoveryPaths(config.Folders, Directory.Exists);
        var failures = new List<string>();
        var changed = false;

        foreach (var f in config.Folders)
        {
            if (!Directory.Exists(f.Path))
            {
                if (f.Locked || f.LockPending) failures.Add($"{f.Path}：目录不存在或不可访问，恢复记录已保留");
                continue;
            }
            try
            {
                if (f.Locked || f.LockPending || FolderLocker.IsLockedOnDisk(f.Path)) FolderLocker.Restore(f);
                f.Locked = false;
                f.LockPending = false;
                f.UnlockedAtUtc = null;
                changed = true;
            }
            catch (Exception ex)
            {
                failures.Add($"{f.Path}：{ex.Message}");
            }
        }

        if (changed)
        {
            ConfigStore.Save(config);
        }
        if (failures.Count > 0)
            throw new InvalidOperationException("部分文件夹恢复失败，已保留记录。请检查目录和权限后重试：\n" + string.Join("\n", failures));
    }

    internal static void ValidateRecoveryPaths(IEnumerable<Models.LockedFolder> folders, Func<string, bool> exists)
    {
        var missing = folders.Where(f => (f.Locked || f.LockPending) && !exists(f.Path)).Select(f => f.Path).ToArray();
        if (missing.Length > 0)
            throw new IOException("文件夹不存在或不可访问，已保留恢复记录。请先恢复原路径：\n" + string.Join("\n", missing));
    }

    internal static void WithStoppedService(ServiceState initial, Action stop, Action change, Action restart)
    {
        if (initial == ServiceState.Other) throw new InvalidOperationException("服务状态不稳定，已取消操作。");
        if (initial != ServiceState.Running)
        {
            change();
            return;
        }
        try
        {
            stop();
            change();
        }
        catch (Exception original)
        {
            try { restart(); }
            catch (Exception recovery)
            {
                throw new AggregateException("操作失败，且未能恢复原服务。请打开 AppLock 修复服务。", original, recovery);
            }
            throw;
        }
    }

    private static ServiceState StableState()
    {
        var watch = Stopwatch.StartNew();
        do
        {
            var state = QueryState();
            if (state != ServiceState.Other) return state;
            Thread.Sleep(150);
        } while (watch.Elapsed < TimeSpan.FromSeconds(30));
        throw new TimeoutException("等待后台服务状态稳定超时，已取消操作。");
    }

    private static void StartAndWait()
    {
        var state = StableState();
        if (state == ServiceState.Running) return;
        if (state == ServiceState.NotInstalled) throw new InvalidOperationException("后台服务尚未安装。");
        var result = Run("sc.exe", $"start {ServiceName}");
        if (result.Code != 1056) Check(result); // ERROR_SERVICE_ALREADY_RUNNING
        if (StableState() != ServiceState.Running)
            throw new InvalidOperationException("后台服务启动后已停止，请检查 service.log。");
    }

    private static void StopExisting()
    {
        var (state, pid) = ServiceIdentity.ReadStatus(ServiceName);
        if (state == 1) return;
        if (state != 4 || pid == 0) throw new InvalidOperationException("后台服务状态已变更，请重试。");
        const uint synchronize = 0x00100000;
        using var process = NativeMethods.OpenProcess(synchronize, false, pid);
        if (process.IsInvalid) throw new Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
        if (ServiceIdentity.ReadStatus(ServiceName) != (state, pid))
            throw new InvalidOperationException("后台服务已重启，请重试。");
        var result = Run("sc.exe", $"stop {ServiceName}");
        if (result.Code == 5)
        {
            // Some previous versions did not grant administrators STOP. Restore
            // the actual previous policy even if the stop request fails.
            var previous = Run("sc.exe", $"sdshow {ServiceName}");
            Check(previous);
            var dacl = previous.Output.Split('\n', StringSplitOptions.TrimEntries)
                .FirstOrDefault(line => line.StartsWith("D:", StringComparison.Ordinal))
                ?? throw new InvalidDataException("无法读取原服务权限，已取消操作。");
            if (dacl.Contains('"')) throw new InvalidDataException("不支持此服务权限格式。");
            Check(Run("sc.exe", $"sdset {ServiceName} {PermissiveSddl}"));
            try { result = Run("sc.exe", $"stop {ServiceName}"); }
            finally { Check(Run("sc.exe", $"sdset {ServiceName} \"{dacl}\"")); }
        }
        if (result.Code != 1062) Check(result); // ERROR_SERVICE_NOT_ACTIVE
        var watch = Stopwatch.StartNew();
        do
        {
            if (QueryState() == ServiceState.Stopped && NativeMethods.HasExited(process)) return;
            Thread.Sleep(150);
        } while (watch.Elapsed < TimeSpan.FromSeconds(30));
        throw new TimeoutException("服务未能停止，已取消安装/卸载并保留数据。");
    }

    // ---- 资源管理器右键菜单 ----

    private const string ContextMenuKey = @"SOFTWARE\Classes\Directory\shell\AppLock";

    private static void InstallContextMenu(string agentPath)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(ContextMenuKey, writable: true);
        key.SetValue("MUIVerb", Chinese ? "应用锁 · 锁定或解锁此文件夹" : "AppLock · Lock or unlock this folder");
        key.SetValue("Icon", $"\"{agentPath}\",0");
        using var cmd = key.CreateSubKey("command", writable: true);
        cmd.SetValue("", $"\"{agentPath}\" --folder \"%1\"");
    }

    private static void RemoveContextMenu()
    {
        try { Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(ContextMenuKey, throwOnMissingSubKey: false); }
        catch { /* ignore */ }
    }

    /// <summary>
    /// 从非管理员进程发起安装/卸载：以管理员身份运行服务程序的 install/uninstall 子命令并等待结束。
    /// 用户在 UAC 上点“否”会抛 Win32Exception(1223)。
    /// </summary>
    public static void RunElevated(string servicePath, string arguments)
    {
        var psi = new ProcessStartInfo(servicePath, arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(servicePath),
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动服务程序");
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"操作失败（退出码 {p.ExitCode}），详情见 service.log");
    }

    /// <summary>
    /// 注册“任意用户登录时启动托盘程序”的计划任务（普通权限；托盘不需要管理员，安装/卸载时才单独提权）。
    /// 用计划任务而不是 HKLM Run 键，是为了对所有用户生效且不依赖各自的注册表配置单元。
    /// </summary>
    private static void InstallAgentTask(string agentPath)
    {
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>{(Chinese ? "登录时启动 AppLock 托盘程序" : "Start AppLock in the tray at sign-in")}</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <GroupId>S-1-5-32-545</GroupId>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{System.Security.SecurityElement.Escape(agentPath)}</Command>
                  <Arguments>--background</Arguments>
                  <WorkingDirectory>{System.Security.SecurityElement.Escape(Path.GetDirectoryName(agentPath) ?? "")}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        var xmlPath = Path.Combine(ConfigStore.DataDirectory, "AgentTask-" + Guid.NewGuid().ToString("N") + ".xml");
        using (var stream = new FileStream(xmlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream, Encoding.Unicode)) writer.Write(xml);
        try
        {
            Check(Run("schtasks.exe", $"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F"));
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { /* ignore */ }
        }
    }

    private static (int Code, string Output) Run(string file, string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, file), args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(30000))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException("命令执行超时：" + file);
        }
        return (p.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
    }

    private static void Check((int Code, string Output) result)
    {
        if (result.Code != 0)
            throw new InvalidOperationException($"命令执行失败（{result.Code}）：{result.Output.Trim()}");
    }
}
