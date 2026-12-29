# AppLock 应用锁

[English guide](README.en.md) · [深色界面预览](docs/images/apps-en-dark.png)

在 Windows 和 macOS 上管理受保护的应用、文件夹和访问日志。2.0.1 使用 C#、.NET 10 和 Avalonia，支持浅色、深色、跟随系统，以及简体中文、英文、跟随系统语言。登录前也能切换。

![应用锁浅色中文界面，使用演示规则](docs/images/apps-zh.png)

## 2.0.1 更新

- Windows 在没有启用规则或暂停保护时停止扫描进程，启用后更快响应新启动的应用。登录不同账户时，各会话可独立启动托盘。
- Windows 覆盖安装会等待旧服务进程退出。卸载会核对文件和子目录的权限，恢复失败时保留恢复记录，并尝试重启原本运行的服务。
- Mac 修复了已锁定目录在重新启动后无法打开以恢复权限的问题。调整匹配方式时，仍需解锁的窗口保留原密码提示。
- 两端在暂停保护或移除最后一条匹配规则时，会释放仍在等待密码的应用。文件夹锁需要单独解锁。

## 下载安装

| 电脑 | 2.0.1 文件 | 安装方法 |
|---|---|---|
| Windows x64 | [Windows 安装包](dist/AppLock-Setup-2.0.1.exe) | 以管理员权限运行安装向导。此包已包含 .NET 运行时。 |
| Mac，Apple 芯片 | [macOS arm64](dist/AppLock-2.0.1-osx-arm64.zip) | 在 Mac 上解压，将 AppLock.app 放入“应用程序”。 |
| Mac，Intel 处理器 | [macOS x64](dist/AppLock-2.0.1-osx-x64.zip) | 安装方式同上。 |

[核对 SHA-256](dist/AppLock-2.0.1-SHA256SUMS.txt)。Windows 安装包的最低系统版本设为 Windows 10 1809，Mac 包设为 macOS 14。在“关于本机”里查看芯片或处理器一栏即可选择 Mac 版本。

另提供 [2.0.1 源码包](dist/AppLock-2.0.1-source.zip)，可复制到另一台电脑后解压构建。下载的 Windows 安装包尚未做发行商签名，运行前请核对来源和校验值。

**Mac 下载包使用临时签名。** 两个版本都从 Windows 交叉构建，没有 Developer ID 签名和 Apple 公证。macOS 可能会阻止打开。可在 Mac 上按下方步骤从源码构建。

**从 Windows 1.x 或 2.0.0 升级**  先保存工作，确认已保管恢复密钥，并备份重要文件。退出旧托盘程序，运行新版安装包，沿用原安装目录。新版沿用原服务标识、配置目录和密码格式，无需先卸载。遇到旧版文件夹规则提示时，请先解锁一次，再重新锁定。升级前后不要手动删除配置或恢复记录。

## 第一次使用

1. 启动 AppLock，在首次设置页创建 8 到 256 个字符的密码。妥善保存只显示一次的恢复密钥。修改或重置密码会生成新密钥，并让原密钥失效。
2. 在“应用锁”里选择“添加应用”，从已安装、运行中或文件选择器添加。可多选，搜索或切换列表时会保留选择。优先按完整路径匹配。按文件名匹配会覆盖其他目录中的同名应用。Windows 请完全退出应用后再重开测试。
3. 在“文件夹锁”里选择一个自己新建的空目录进行首次测试。添加会立即改变权限。验证解锁、重新锁定和移除都正常后再使用真实资料。**文件夹锁不加密文件**，请保留独立备份。
4. 在“设置”中修改应用宽限期、密码尝试次数、文件夹重锁时间。点击“保存更改”后生效。应用列表的开关和匹配方式、外观和语言会自动保存。
5. 关闭管理窗口会退出管理登录，后台保护继续运行。可从系统托盘、Mac 菜单栏或程序图标重开。管理界面闲置 30 分钟后会自动锁定。暂停应用保护不会解锁文件夹。

| 操作 | Windows | macOS |
|---|---|---|
| 搜索当前应用或文件夹列表 | Ctrl+F | ⌘F |
| 保存保护规则 | Ctrl+S | ⌘S |
| 立即锁定管理界面 | Ctrl+L | ⌘L |

## 两个平台怎样保护数据

| 功能 | Windows | macOS |
|---|---|---|
| 应用 | 系统服务检测新进程，尝试挂起并请求密码。取消或达到尝试上限会关闭等待中的进程。启动检测存在短暂时间差。 | 当前用户的菜单栏程序通过 [AppKit](https://developer.apple.com/documentation/appkit/nsrunningapplication/hide%28%29) 隐藏常规应用窗口，密码正确后恢复。取消时保持隐藏，重新打开可重试。进程仍会运行，窗口可能短暂可见。 |
| 放行范围 | 已运行的应用及其正常子进程可继续工作。宽限期按登录会话区分。 | 解锁后该实例保持可见，直到应用真正退出。关闭最后一个窗口不一定会退出该应用。 |
| 后台 | 安装程序注册 AppLockService 和登录时的托盘任务。托盘退出时，服务仍可能关闭新启动的受保护应用。 | 退出 AppLock 后停止窗口保护。需要自动启动时，请在系统设置的“登录项”中添加 AppLock。 |
| 文件夹 | 使用本地 NTFS 或 ReFS 的访问控制列表，保存各项原权限。支持资源管理器右键菜单。 | 仅改变所选自有目录的访问权限，保留目录身份和原权限。允许系统弹出的必要文件夹访问请求。 |
| 重锁 | 到期、最后一个托盘退出或服务启动时尝试重新锁定。 | 到期、正常退出或下次启动 AppLock 时尝试重新锁定。 |

宽限期设为 0 时不为下一次启动保留免密时间。文件夹重锁设为 0 时取消倒计时，仍可手动重锁。AppLock 适合日常隐私管理。管理员、目录所有者或已经持有文件句柄的进程可能仍能访问资料。涉及敏感内容时还应使用独立系统账户和磁盘加密。

- Windows 不允许保护整个磁盘、系统目录、用户配置根目录、重解析点或含硬链接的文件。单个目录最多包含 10,000 项。Windows 11 可能需要先选“显示更多选项”才能看到右键入口。
- Mac 只允许个人目录内自己拥有的普通子文件夹。避开 Library、Applications、隐藏目录、应用程序包和桌面、文稿等特殊目录本身。可选择“文稿”内的普通子目录。
- 两端均拒绝嵌套的保护目录。最多管理 512 条应用规则和 128 个文件夹。锁定前先关闭正在编辑的文件，锁定后避免改名、移动或替换目录。

## 恢复和卸载

- **忘记密码**时，从登录或解锁窗口选择“忘记密码”，使用最新一次保存的恢复密钥重置。旧版已有的短密码仍可登录。
- **文件夹提示异常**时，先将原目录移回原路径并核对磁盘和权限，再从列表解锁或移除。保留配置和备份，避免对整棵目录递归重置权限。Windows 可检查 `service.log`。Mac 可在访达的“显示简介 → 共享与权限”中核对目录所有者。
- **Windows** 先退出托盘，在“已安装的应用”里卸载。如果卸载提示权限恢复失败，请保留安装目录与配置，接回离线磁盘或还原原路径，确认服务状态后重试。选择保留数据会保留登录信息、规则和日志。若只想取消一个保护项，在对应列表移除即可。
- **Mac** 在 AppLock 里逐个或批量移除受保护文件夹，确认原权限已恢复。再退出 AppLock，移除登录项并删除 AppLock.app。只退出或把应用拖进废纸篓不会恢复目录权限。

## 数据和架构

- Windows 的服务配置位于 `%ProgramData%\AppLock`，当前用户的界面偏好位于 `%LOCALAPPDATA%\AppLock\ui.json`。界面语言可即时切换，资源管理器菜单和服务显示名按注册时的系统语言生成。
- Mac 数据位于 `~/Library/Application Support/AppLock/`，由当前账户管理。两端的配置分别保存在本机，不应跨平台复制含目录权限的配置。
- `config.json` 保存密码及恢复密钥的 PBKDF2 校验记录、规则、权限和恢复状态。`config.json.bak` 是同步备份，`initialized` 标记已初始化状态。主配置损坏时会尝试恢复备份。两份均不可用时会停止初始化。
- `unlock.log` 为本地活动日志，含应用名、路径、时间和用户名，约 5 MiB 轮转一次并保留上一份。`service.log` 供 Windows 服务诊断使用。分享日志前请处理个人信息。
- `Lock/` 是 Avalonia 桌面端，`Lock.Core/` 包含共享配置、认证、协议及平台工具。`Lock.Service/` 是 Windows 服务，沿用 `SysGuardSvc.exe` 和 `AppLock.v1` 以兼容已有安装。`Lock/Platforms/Mac/` 在当前用户会话内工作。

## 从源码构建

需要 .NET 10 SDK，打包依赖按平台安装。从仓库根目录运行命令。

### Windows

```powershell
dotnet build Lock.sln -c Release -warnaserror
.\build-installer.ps1 -SelfContained
```

安装包编译需要支持 `ExecAndCaptureOutput` 的 Inno Setup 6。省略 `-SelfContained` 会生成依赖 .NET 10 x64 运行时的版本。使用 `-OutputDirectory` 可以指定不同的输出目录。只需要调试发布目录时，运行 `.\publish.ps1 -SelfContained -OutDir .\build\local-win`。

使用仓库中的成品更新时，先运行 `.\tools\update.ps1 -WhatIf`，检查安装包与校验清单是否匹配并预览路径。去掉 `-WhatIf` 会打开安装向导。使用源码压缩包时，另行下载安装包和校验清单，并用 `-PackageDirectory` 指定两者所在的目录。

正式签名时，在本机安装 Windows SDK 的 [SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)，并在当前用户证书库准备代码签名证书。为打包命令增加 `-SigningThumbprint $thumbprint -TimestampUrl $timestampUrl`，分别指定证书指纹和 HTTPS 时间戳服务。脚本会签署程序、安装包与卸载器。无需将私钥放入仓库。

### macOS

需要 Python 3.10 或更新版本及系统的 `codesign`。请参阅 [Avalonia macOS 部署说明](https://docs.avaloniaui.net/docs/deployment/macos) 和 [微软的 Mac 版 .NET 安装说明](https://learn.microsoft.com/en-us/dotnet/core/install/macos)。

```sh
dotnet build Lock/Lock.csproj -c Release -warnaserror
python3 tools/package-macos.py --rid osx-arm64
python3 tools/package-macos.py --verify-only --rid osx-arm64
```

Intel Mac 将 `osx-arm64` 换成 `osx-x64`。省略 `--rid` 会生成两份包。脚本默认使用临时签名，在 Mac 上会对解压后的应用再次运行 `codesign --verify --strict --deep`。正式分发可在 Mac 上加 `--identity "Developer ID Application: …" --notary-profile "已有的钥匙串配置名"`，启用 [Apple 公证](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow)。脚本会把签名后的包提交给 Apple，接受后附加公证票据并检查解压结果。已有包可加 `--verify-only --require-notarization` 检查。在 Windows 交叉构建时，用 `python tools/package-macos.py --rcodesign <rcodesign.exe路径>` 指定 [rcodesign](https://github.com/indygreg/apple-platform-rs/releases)，本次使用 0.29.0。

## 验证

```sh
dotnet run --project tools/DesktopTests -c Release -- build/screens
```

桌面测试用临时配置验证主题、语言、密码流程、搜索、多选、保存、文件夹恢复和日志分页，截图保存在 `build/screens`。在 Mac 上还会通过 AppKit 枚举应用，并在个人目录下创建一次性目录，测试文件内容和权限恢复。安装 Xcode 命令行工具后，可用 `dotnet run --project tools/DesktopTests -c Release -- --native-window` 验证窗口隐藏、解锁和暂停。只会操作测试创建的窗口。

```powershell
dotnet run --project tools/SecurityTests -c Release
.\publish.ps1 -SelfContained -OutDir .\build\smoke-publish
.\tools\WindowsSmoke.ps1 -PublishDir .\build\smoke-publish
```

Windows 测试使用隔离管道和临时配置。普通账户会跳过需要 SYSTEM 的完整 ACL 锁定与恢复测试。启动验证只运行指定发布目录中的程序，不安装或替换系统服务。需要手动调试时，在独立终端里为两个进程设置相同且唯一的 `APPLOCK_PIPE`、`APPLOCK_DATA`，并设置 `APPLOCK_ALLOW_DEBUG_CLIENTS=1`，分别启动 `SysGuardSvc.exe run` 和 `AppLock.exe`。不要把调试变量写进系统环境。

`tools/status.py` 只读取 Windows 服务状态。`tools/pipe_test.py` 和 `tools/folder_test.py` 都运行上述隔离的 Windows 测试。测试成功后会清理本次创建的临时数据，失败时保留现场。

[跨平台验证](https://github.com/JasonZcl/Lock/actions/workflows/verify-release.yml) 由维护者手动启动。Windows 部分在空白托管测试机安装 2.0.0 并覆盖升级，模拟文件夹离线和卸载重试。两种 Mac 分别检查原生权限、窗口与启动。若 `dist/` 已有当前版本，测试会先核对校验值，再使用该版本的分发包。
