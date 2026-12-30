# AppLock 发布指南

[项目首页](../README.md) · [开发指南](development.md) · [2.0.2 发布正文](releases/2.0.2.md) · [GitHub Releases](https://github.com/JasonZcl/Lock/releases)

安装包和校验清单只通过 GitHub Releases 分发。请将本地生成的附件保存在 `artifacts/<版本>/`，仅提交源码、构建脚本、图标和版本说明。Git 已忽略构建目录、安装文件、压缩包和校验清单。

## 发布 2.0.2

### 1. 核对版本和附件

确认要发布的提交包含 `2.0.2` 的版本号和图标，核对该提交对应的构建结果。已准备好附件时，从项目根目录在 Windows PowerShell 或 PowerShell 7 运行以下命令。

```powershell
git rev-parse HEAD
.\tools\prepare-release.ps1 -VerifyOnly
```

校验成功后，`artifacts/2.0.2/` 应当只有以下四个文件。

| 文件 | 用途 |
| --- | --- |
| `AppLock-Setup-2.0.2.exe` | Windows x64，自带 .NET 运行时 |
| `AppLock-2.0.2-osx-arm64.zip` | Apple 芯片 Mac |
| `AppLock-2.0.2-osx-x64.zip` | Intel Mac |
| `AppLock-2.0.2-SHA256SUMS.txt` | 上述三个文件的 SHA-256 校验清单 |

### 2. 创建草稿

1. 打开[新建 Release](https://github.com/JasonZcl/Lock/releases/new)。
2. 在 **Choose a tag** 中输入 `v2.0.2`，选 **Create new tag**。若标签已存在，先确认它指向本次构建的提交。
3. **Target** 选择已核对的提交。若 `main` 仍停留在该提交上，可直接选择 `main`。若分支已向前推进，请改选对应提交。
4. **Release title** 填写 `AppLock 2.0.2`。将[版本说明](releases/2.0.2.md)的 Markdown 原文粘贴到 **Describe this release**。在 GitHub 文件页可用 **Copy raw file** 复制原文。
5. 将上述四个文件同时拖入附件区，等待上传完成。保留各自文件名，Mac ZIP 无需解压。GitHub 会为标签自动生成 ZIP 和 tar.gz 源码下载。
6. 点击 **Save draft**。预览下载表、签名提示和附件列表。

### 3. 公开发布

正式版不勾选 **Set as a pre-release**。若希望将此版本设为默认推荐下载，选中 **Set as latest release**，再点击 **Publish release**。

打开[最新正式版](https://github.com/JasonZcl/Lock/releases/latest)复查标题、附件和校验清单。下载后可按[使用手册](user-guide.md)复核文件。后续对外分享可固定使用 `https://github.com/JasonZcl/Lock/releases/latest`。

## 重新构建附件

仅在需要重新构建时使用本节。Windows 需要 [.NET 10、Inno Setup 和 Python](development.md)，交叉构建 Mac 包还需要 [rcodesign](https://github.com/indygreg/apple-platform-rs/releases)。请把命令中的示例路径替换为本机工具路径。

```powershell
.\tools\prepare-release.ps1 -Rcodesign 'C:\Tools\rcodesign.exe'
```

脚本从 `Directory.Build.props` 获取版本，将三个包和清单写入 `artifacts/<版本>/`。如果目标目录已有文件，脚本会停止以防覆盖。核对已有文件可用 `-VerifyOnly`。脚本不会安装软件、创建标签或上传文件。

此流程生成未做发行商签名的 Windows 安装程序及临时签名的 Mac 包。正式签名与公证步骤见[开发指南](development.md)。重新构建、签名或公证都会改变文件内容，发布前应更新校验清单。请在对应平台验证实际启动和升级行为。

[跨平台验证工作流](https://github.com/JasonZcl/Lock/actions/workflows/verify-release.yml)需要手动启动，仅执行测试。创建标签不会自动发布附件。

发布后的版本应保留原标签和附件。若安装程序需要修订，请递增版本号，更新 [Directory.Build.props](../Directory.Build.props) 与 [AppLock.iss](../installer/AppLock.iss) 的版本，准备新说明并重新构建。

更多操作见 [GitHub 发布管理文档](https://docs.github.com/zh/repositories/releasing-projects-on-github/managing-releases-in-a-repository)。
