# AppLock 开发指南

[项目首页](../README.md) · [English](development.en.md) · [使用手册](user-guide.md) · [更新日志](../CHANGELOG.md)

本文档面向 `main` 分支。下列命令均从仓库根目录执行。

## 项目结构

| 路径 | 职责 |
| --- | --- |
| [src/Lock](../src/Lock) | Avalonia 桌面端、托盘、菜单栏、主题和本地化资源。 |
| [src/Lock/Views](../src/Lock/Views) | 主窗口负责导航。[Pages](../src/Lock/Views/Pages) 放置功能页面，[Dialogs](../src/Lock/Views/Dialogs) 放置独立对话框，[Controls](../src/Lock/Views/Controls) 放置复用控件。 |
| [src/Lock/Platforms](../src/Lock/Platforms) | Windows 服务通信、资源管理器集成，以及 macOS 窗口和文件夹权限管理。 |
| [src/Lock.Core](../src/Lock.Core) | 共享数据模型、配置持久化、身份验证、日志和进程间通信协议。 |
| [src/Lock.Service](../src/Lock.Service) | Windows 服务入口和生命周期管理。[Ipc](../src/Lock.Service/Ipc) 负责管道与客户端会话，[Protection](../src/Lock.Service/Protection) 负责进程监控、解锁请求和目录权限恢复。 |
| [tests/DesktopTests](../tests/DesktopTests) | 桌面交互、主题、翻译、日志分页和 macOS 原生行为验证。 |
| [tests/SecurityTests](../tests/SecurityTests) | Windows 管道、身份校验、进程状态和访问权限测试。 |
| [tests/ReleaseTests](../tests/ReleaseTests) | 安装包与校验文件的匹配、兼容和异常处理测试。 |
| [installer](../installer) | Inno Setup 脚本、安装程序语言文件及 macOS 应用包元数据。 |
| [tools](../tools) | 构建辅助、签名、升级、仓库检查及平台验证工具。 |
| [docs](.) | 用户文档、开发文档和界面预览。 |

[Lock.sln](../Lock.sln) 包含三个产品项目和两个测试项目。版本与 Avalonia 依赖版本集中在 [Directory.Build.props](../Directory.Build.props)。Windows 服务名为 `AppLockService`，可执行文件名为 `SysGuardSvc.exe`，管道协议为 `AppLock.v1`。升级时需保持这些标识与历史安装兼容。

## 开发环境

使用 .NET 10 SDK。Python 脚本需要 Python 3.10 或更高版本。Windows 安装包需要支持 `ExecAndCaptureOutput` 的 Inno Setup 6。Mac 本机打包使用 `codesign`，原生窗口测试还需要 Xcode 命令行工具。

### Windows

```powershell
dotnet build Lock.sln -c Release -warnaserror
dotnet run --project tests/DesktopTests -c Release --no-build -- build/screens
dotnet run --project tests/SecurityTests -c Release --no-build
.\tests\ReleaseTests\WindowsChecksums.ps1
```

需要运行独立的桌面端和服务时，先生成自包含目录，再执行隔离的启动测试。

```powershell
.\publish.ps1 -SelfContained
.\tools\WindowsSmoke.ps1 -PublishDir .\build\publish\win-x64-self-contained
```

启动测试使用独立的命名管道和临时配置，不安装或替换系统服务。管道与文件夹权限测试统一由 `tests/SecurityTests` 执行。普通账户会跳过需要 SYSTEM 权限的完整锁定与恢复测试。`tools/status.py` 仅查询已安装服务的状态。

手动调试前台服务时，在两个独立终端中为 `SysGuardSvc.exe run` 和 `AppLock.exe` 设置相同且唯一的 `APPLOCK_PIPE`、`APPLOCK_DATA` 和 `APPLOCK_ALLOW_DEBUG_CLIENTS=1`。数据目录应为空并与正式配置隔离。调试变量仅在当前终端会话中设置。

### macOS

```sh
dotnet build src/Lock/Lock.csproj -c Release -warnaserror
dotnet run --project tests/DesktopTests -c Release -- build/screens
dotnet run --project tests/DesktopTests -c Release --no-build -- --native-window
```

桌面测试使用临时设置并将截图输出到 `build/screens`。Mac 还会在当前账户主目录内创建一次性目录，验证目录身份和权限恢复。

原生窗口测试需要已登录的图形会话。它会启动独立的 AppKit 测试程序，使用临时配置和随机密码，在实际验证窗口内测试错误密码和正确密码。测试分别覆盖运行中添加规则、带规则重新启动和暂停保护，并对照 AppLock 检测结果与测试窗口自身报告的可见状态。

## 图标与发布附件

Windows 和 macOS 共用一份[透明底原图](../tools/MakeIcon/applock-master.png)。修改后在仓库根目录运行 `dotnet run --project tools/MakeIcon -c Release`，生成桌面端、托盘、Windows 安装程序和 Mac Dock 使用的资源。可在命令末尾添加 `-- build/preview/applock.ico`，先输出预览。常规构建直接使用已提交的图标。

Windows 发行版使用 `.\tools\prepare-release.ps1 -WindowsOnly` 构建，输出到 `artifacts/win-x64/<版本>/`。追加 `-VerifyOnly` 可复核现有安装包和同名 `.exe.sha256` 文件。手动发布流程和独立的跨平台构建方式见[发布指南](release-automation.md)。

## 构建分发包

本地打包默认写入 `build/packages/`。安装包和校验清单只通过 [GitHub Releases](https://github.com/JasonZcl/Lock/releases) 分发。更新版本时请同步检查 [Inno Setup](../installer/AppLock.iss) 的独立编译默认值和下载说明。

### Windows 安装程序

```powershell
.\build-installer.ps1 -SelfContained
```

`-SelfContained` 包含 .NET 运行时。省略时目标系统需预装 .NET 10 x64 运行时。`-OutputDirectory` 指定安装包输出目录。`publish.ps1` 的 `-OutDir` 指定程序文件输出目录。默认情况下，依赖已安装运行时的程序写入 `build/publish/win-x64/`，自包含版本写入 `build/publish/win-x64-self-contained/`。

[Release 构建规则](../Directory.Build.targets)保留第三方原生运行库，省略随 NuGet 包提供的原生调试符号。Debug 构建保留这些符号。若需调试 Release 构建，可运行 `dotnet build Lock.sln -c Release -p:KeepNativeSymbols=true`。复用旧发布目录时，可能仍有上次生成的文件。建议使用空目录进行分发前验证。

如需发行商签名，请安装 Windows SDK 的 [SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)，并将代码签名证书配置在当前用户证书库中。构建命令可增加 `-SigningThumbprint $thumbprint -TimestampUrl $timestampUrl`，指定证书指纹和 HTTPS 时间戳服务器。脚本会签署程序、安装包及卸载器。

### macOS 应用包

```sh
python3 tools/package-macos.py --rid osx-arm64
python3 tools/package-macos.py --verify-only --rid osx-arm64
```

Intel Mac 使用 `osx-x64`。省略 `--rid` 时同时构建两个架构。`--out` 指定构建或验证目录。验证本地发布附件可用 `python3 tools/package-macos.py --verify-only --out artifacts/2.0.2`。验证其他版本时，请指定对应目录并加上 `--version 版本号`。

默认使用临时签名。Mac 会在解压后运行 `codesign --verify --strict --deep`。正式签名可在 Mac 上使用 `--identity "Developer ID Application: …" --notary-profile "钥匙串配置名称"`，提交 [Apple 公证](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow)。公证通过后脚本会附加票据，并验证解压后的应用。已公证的包可加 `--verify-only --require-notarization` 检查。

在 Windows 上使用 [rcodesign](https://github.com/indygreg/apple-platform-rs/releases) 交叉构建时，运行 `python tools/package-macos.py --rcodesign <rcodesign.exe路径>`。完成完整性检查后，仍要在对应架构的 Mac 上验证启动行为。

## 验证与维护

- 运行 `python tools/check-repository.py`，检查工程引用、文档链接、图标、受版本控制的文件和发布附件忽略规则。
- 维护者可手动启动[跨平台验证](https://github.com/JasonZcl/Lock/actions/workflows/verify-release.yml)。Windows 测试机从[固定的 2.0.0 源码](https://github.com/JasonZcl/Lock/tree/c9f1b0cb216a7a7be4ab3c11d73e4ddb0179ae20)和当前源码分别构建安装包，在干净环境中验证覆盖升级、服务身份、卸载中断和权限恢复。两种架构的 Mac 分别构建应用，检查签名完整性和原生启动。工作流不上传附件。
- `tools/WindowsLifecycle.ps1` 仅供全新的 GitHub 托管 Windows 测试机使用。它会实际安装和卸载服务。
- 运行 `.\tools\update.ps1 -WhatIf` 校验 Windows 安装程序并预览路径。脚本优先读取 `artifacts/win-x64/<版本>/`，目录不存在时查找 `artifacts/<版本>/`。下载的文件可用 `-PackageDirectory` 指定目录，其他版本可用 `-Version 版本号` 指定。脚本支持同名 `.exe.sha256` 和旧版 `AppLock-版本号-SHA256SUMS.txt`。两者都存在时必须同时通过校验。去掉 `-WhatIf` 将启动升级向导。

## 提交约定

使用 `类型(范围): 简要说明` 作为提交标题，例如 `fix(macos): 恢复已锁定目录的原始权限`。涉及平台行为的变更应附相应测试。调整界面文案时同步维护简体中文、英文和相关截图。

测试输出按项目、构建配置和本机架构存放在 `build/tests/`。运行 `dotnet clean tests/DesktopTests -c Release -p:BuildProjectReferences=false` 可单独清理桌面测试输出，保留产品工程的构建结果。

请勿提交个人配置、日志、恢复密钥、证书私钥或临时构建产物。清理本地目录时请保留已有备份。
