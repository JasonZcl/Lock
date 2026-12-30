# 更新日志 · Changelog

[简体中文](README.md) · [English](README.en.md) · [发行文件 / Downloads](https://github.com/JasonZcl/Lock/releases)

## 2.0.2 · Windows x64

[版本说明 / Release notes](docs/releases/2.0.2.md)

### 更新内容

- 更新桌面端、系统托盘和 Windows 安装向导的图标，精简随程序分发的调试文件。
- 首批发布 Windows x64 安装程序及同名 `.exe.sha256` 校验文件。升级工具兼容旧版校验清单。
- 按界面组件和服务职责整理源码，新增打包前的隔离启动检查与校验文件测试。

### Changes

- Updated the desktop, tray and Windows setup icons and removed unnecessary debug files from the Windows build.
- Paired the Windows x64 installer with its own `.exe.sha256` file. The upgrade tool also accepts older checksum lists.
- Grouped views and service code by responsibility. The Windows release process now tests startup before packaging and checks the installer against its checksum file.

## 2.0.1 · 2026-12-29

[版本源码 / Source](https://github.com/JasonZcl/Lock/tree/8e8896f106d5b00253e91469e2240830749c047f) · [验证记录 / Test results](https://github.com/JasonZcl/Lock/actions/runs/52475468116)

### 修复与改进

- Windows 在保护暂停或没有启用规则时停止扫描进程。多个登录会话可分别启动托盘程序。
- Windows 升级时等待旧服务进程退出。卸载时核对文件与子目录的权限，恢复失败后保留记录并尝试重启原本运行的服务。
- 修复 Mac 在重启后无法恢复已锁定目录权限的问题。窗口隐藏和恢复按实际状态判断，减少启动期间的误报。
- 两个平台在暂停保护或移除最后一条匹配规则时，都会释放等待验证的应用。

### Fixes and improvements

- Windows stops scanning processes when protection is paused or no rules are enabled. Each signed-in session can start its own tray app.
- Windows upgrades wait for the old service process to exit. Uninstall checks restored file and folder permissions, keeps recovery records on failure and attempts to restart a previously running service.
- Mac folder permissions can be restored after a restart. Window protection checks the actual visibility state to avoid reporting failures during launch.
- On both platforms, pausing protection or removing the last matching rule releases applications waiting for approval.

## 2.0.0 · 2026-12-29

[版本源码 / Source](https://github.com/JasonZcl/Lock/tree/c9f1b0cb216a7a7be4ab3c11d73e4ddb0179ae20)

### 新增功能

- 使用 Avalonia 构建统一桌面界面，提供 Windows x64、Apple 芯片 Mac 和 Intel Mac 版本。
- 增加简体中文、英文及浅色、深色和跟随系统外观选项。
- 增加应用搜索、多选、管理界面自动锁定和分页活动日志。

### New features

- Introduced an Avalonia desktop interface for Windows x64, Apple silicon Macs and Intel Macs.
- Added Simplified Chinese and English interfaces with light, dark and system themes.
- Added application search, multiple selection, automatic locking of the management window and paginated activity logs.
