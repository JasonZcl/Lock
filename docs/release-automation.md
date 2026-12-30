# AppLock 发布指南

[项目首页](../README.md) · [开发指南](development.md) · [2.0.2 发布正文](releases/2.0.2.md) · [GitHub Releases](https://github.com/JasonZcl/Lock/releases)

2.0.2 首批发布 Windows x64 安装包及其 SHA-256 校验文件。两份附件保存在本地，直接上传到 GitHub Releases。源码仓库只维护程序、构建工具、资源和文档。

## 准备 Windows 附件

在 Windows 上使用 PowerShell 7 或 Windows PowerShell 5.1，从仓库根目录运行命令。构建需要 .NET 10 SDK 和 Inno Setup 6，详见[开发环境](development.md#开发环境)。

### 已有安装包

确认使用构建时记录的提交，并检查文件完整性。验证命令只读，不会打开安装向导。文件校验无法判断源码提交，选择标签时请以构建记录为准。

```powershell
.\tools\prepare-release.ps1 -WindowsOnly -VerifyOnly
```

每个版本的发布附件直接放在 `artifacts/<版本>/`，无需按平台建立子目录。2.0.2 首批发布 Windows 版，`artifacts/2.0.2/` 中应当只有以下两个文件。

| 发布附件 | 用途 |
| --- | --- |
| `AppLock-Setup-2.0.2.exe` | 内置 .NET 运行时的 Windows x64 安装程序 |
| `AppLock-Setup-2.0.2.exe.sha256` | 安装程序的 SHA-256 校验值及文件名 |

### 从源码重新构建

确认工作区干净，记录要发布的提交。已有附件时请先妥善归档，构建脚本会拒绝覆盖非空版本目录。

```powershell
git status --short
git rev-parse HEAD
.\tools\prepare-release.ps1 -WindowsOnly
```

脚本使用独立管道和临时配置验证待打包的服务与托盘程序，随后构建安装程序、生成校验文件并检查升级预览。它不会安装系统服务、创建标签或上传文件。该命令生成的 Windows 安装程序未做发行商签名。

## 在 GitHub 发布

1. 打开[新建 Release](https://github.com/JasonZcl/Lock/releases/new)，在 **Choose a tag** 中输入 `v2.0.2`，选择 **Create new tag**。若标签已存在，先核对其指向的提交。
2. 在 **Target** 选择构建时记录的提交。仅在 `main` 仍指向该提交时直接选 `main`。
3. **Release title** 填写 `AppLock 2.0.2`。将[发布正文](releases/2.0.2.md)的 Markdown 原文粘贴到 **Describe this release**。
4. 拖入上表的两个文件，等待上传完成。GitHub 会自动提供源码归档，无需另传源码、旧版校验清单或 Mac 包。
5. 先点击 **Save draft**，核对标签、文件名和签名提示。正式发布时取消勾选 **Set as a pre-release**，按需选中 **Set as latest release**，再点击 **Publish release**。
6. 打开[发布页](https://github.com/JasonZcl/Lock/releases)，重新下载两份附件，按[使用手册](user-guide.md#安装与校验)校验。

仓库若启用了不可变发行版，发布后无法增补或替换附件。已发布的安装程序需要修订时，请递增版本号，更新 [Directory.Build.props](../Directory.Build.props)、[AppLock.iss](../installer/AppLock.iss) 和版本说明，重新构建并发布。详见 [GitHub 发行版管理](https://docs.github.com/zh/repositories/releasing-projects-on-github/managing-releases-in-a-repository)。

## 跨平台验证

[GitHub Actions 验证工作流](https://github.com/JasonZcl/Lock/actions/workflows/verify-release.yml)由维护者手动启动，运行 Windows 安装、升级、卸载恢复和两种 Mac 架构的原生测试，不发布附件。

如需同时构建 Windows 和两种 Mac 架构的安装包，请先归档该版本已有的附件，再运行 `.\tools\prepare-release.ps1 -Rcodesign 'C:\Tools\rcodesign.exe'`，将示例路径替换为本机工具路径。脚本将三份安装文件和合并校验清单写入同一个 `artifacts/<版本>/` 目录。运行 `.\tools\prepare-release.ps1 -VerifyOnly` 可复核这四份文件。Mac 包还需在对应架构上验证启动和权限恢复。签名和公证步骤见[开发指南](development.md#macos-应用包)。
