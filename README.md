<img src="src/Lock/Assets/applock.png" alt="" width="80" height="80">

# AppLock 应用与文件夹锁

**简体中文** · [English](README.en.md)　|　[使用手册](docs/user-guide.md) · [开发指南](docs/development.md) · [更新日志](CHANGELOG.md)

AppLock 是一款适用于 Windows 和 macOS 的开源桌面隐私工具。你可以为指定应用设置密码验证，临时解锁文件夹并设置自动重锁时间，在本机查看访问记录。界面支持简体中文和英文，外观可选浅色、深色或跟随系统。

## 下载与安装

**[在 GitHub Releases 下载](https://github.com/JasonZcl/Lock/releases)** · [2.0.2 版本说明](docs/releases/2.0.2.md) · [安装与校验](docs/user-guide.md#安装与校验)

**2.0.2 首批提供 Windows x64 安装包**，支持 Windows 10 1809 及以上版本。展开该版本的 **Assets**，将以下两个文件下载到同一目录。

| 文件 | 用途 |
| --- | --- |
| `AppLock-Setup-2.0.2.exe` | Windows 安装程序，内含 .NET 运行时。 |
| `AppLock-Setup-2.0.2.exe.sha256` | 安装程序的 SHA-256 校验值。 |

安装程序尚无发行商签名。请核对下载来源和校验值，再以管理员权限安装。

**Mac 用户**可在搭载 Apple 芯片或 Intel 处理器的 Mac 上使用 AppLock，需要 macOS 14 或更高版本。若发布页尚无 Mac 安装包，可按[开发指南](docs/development.md#macos-应用包)从源码构建。

## 保护方式

| 功能 | Windows | macOS |
| --- | --- | --- |
| 应用锁 | 系统服务检测新进程，尝试挂起并请求密码。 | 菜单栏程序隐藏受保护应用的窗口，验证后恢复显示。应用进程仍在运行。 |
| 文件夹锁 | 保存并调整本地 NTFS 或 ReFS 目录及其内容的访问权限。 | 保存并调整当前用户所选目录的访问权限。 |
| 后台运行 | 登录后启动托盘程序，支持多个用户会话。 | 保护当前用户的应用窗口，可在系统设置中添加登录项。 |

**文件夹锁不会加密文件。** 首次使用请先用空目录测试锁定、解锁和移除。启用保护前请备份重要数据，并妥善保存仅显示一次的恢复密钥。

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/apps-zh-dark.png">
  <img src="docs/images/apps-zh.png" alt="AppLock 中文应用锁界面，展示按完整路径或文件名匹配的示例规则" width="1060">
</picture>

## 升级与卸载

- **Windows 覆盖升级**　先保存工作并退出旧托盘程序，再将新版安装到原目录。无需先卸载，也无需删除配置。
- **macOS 卸载**　请先在 AppLock 中移除所有受保护文件夹，确认可以正常访问后再删除应用。直接删除应用不会恢复文件夹权限。
- **权限恢复失败**　保留程序、配置及恢复记录，确认原磁盘和路径可用后重试。详细步骤见[使用手册](docs/user-guide.md)。

## 开发与许可

项目使用 C#、.NET 10 和 Avalonia。应用与服务位于 [src](src)，自动化检查位于 [tests](tests)。[开发指南](docs/development.md)介绍项目结构、构建和验证流程。[发布指南](docs/release-automation.md)说明如何准备和核对 GitHub Releases 附件。

本项目采用 [MIT 许可证](LICENSE)。
