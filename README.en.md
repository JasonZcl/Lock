<img src="src/Lock/Assets/applock.png" alt="" width="80" height="80">

# AppLock

[简体中文](README.md) · **English**　|　[User guide](docs/user-guide.en.md) · [Development guide](docs/development.en.md) · [Changelog](CHANGELOG.md)

AppLock is an open-source desktop privacy tool for Windows and macOS. Require a password for selected apps, grant temporary access to folders, and review activity on your device. The interface supports English and Simplified Chinese, with light, dark and system themes.

## Downloads

**[GitHub Releases](https://github.com/JasonZcl/Lock/releases)** · [2.0.2 release notes](docs/releases/2.0.2.md)

The current source version is **2.0.2**. Check the release page for published builds. If the new files are not available yet, use the **2.0.1 archive** below.

| Platform | Minimum system version | Download |
| --- | --- | --- |
| Windows x64 | Windows 10 version 1809 | [Installer · 49.9 MiB](https://github.com/JasonZcl/Lock/raw/refs/heads/main/dist/AppLock-Setup-2.0.1.exe) |
| Mac with Apple silicon | macOS 14 | [ARM64 ZIP · 41.4 MiB](https://github.com/JasonZcl/Lock/raw/refs/heads/main/dist/AppLock-2.0.1-osx-arm64.zip) |
| Mac with an Intel processor | macOS 14 | [x64 ZIP · 43.2 MiB](https://github.com/JasonZcl/Lock/raw/refs/heads/main/dist/AppLock-2.0.1-osx-x64.zip) |

[SHA-256 checksums](dist/AppLock-2.0.1-SHA256SUMS.txt) · [2.0.1 source snapshot](https://github.com/JasonZcl/Lock/raw/refs/heads/main/dist/AppLock-2.0.1-source.zip) · [Windows and macOS test results](https://github.com/JasonZcl/Lock/actions/runs/52475468116)

The Windows installer includes the .NET runtime and requires administrator privileges. On a Mac, check the chip or processor in About This Mac. Unzip the matching package and move `AppLock.app` to Applications.

> [!IMPORTANT]
> The Windows installer has no publisher signature. The Mac builds use ad hoc signatures and have not been notarized by Apple. Your operating system may block launch. Verify the source and checksum before installing, or [build from source](docs/development.en.md).

## How protection works

| Feature | Windows | macOS |
| --- | --- | --- |
| App lock | A system service detects newly launched processes and attempts to suspend them until you enter your password. | The menu bar app hides protected windows and restores them after approval. The underlying process keeps running. |
| Folder lock | AppLock saves and adjusts access permissions for local NTFS or ReFS folders and their contents. | AppLock saves and adjusts permissions on a selected directory owned by the current user. |
| Background operation | A tray app starts at sign-in for each user session. | Protection runs in the current user session. Add AppLock to Login Items for automatic startup. |

**Folder protection does not encrypt files.** Use an empty folder to test locking, unlocking and removal. Back up important data and store the recovery key securely. AppLock displays the key only once.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/apps-en-dark.png">
  <img src="docs/images/apps-en.png" alt="AppLock app list in English with sample rules matching file names and full paths" width="1060">
</picture>

## Upgrades and removal

- **Windows upgrades.** To upgrade from 1.x or 2.0.0, save your work, quit the tray app and install the new version in the existing directory. Keep the previous installation and configuration in place.
- **Removing AppLock on macOS.** Remove all managed folders in AppLock and verify access before deleting the app. Deleting the app alone leaves folder permissions in place.
- **If permission recovery fails**, keep the app, settings and recovery records. Reconnect the original drive or restore the original path, then retry. See the [user guide](docs/user-guide.en.md) for details.

## Development and license

AppLock uses C#, .NET 10 and Avalonia. Application and service code lives in [src](src). Test projects live in [tests](tests). The [development guide](docs/development.en.md) covers project structure, builds, packaging and verification.

AppLock is distributed under the [MIT License](LICENSE).
