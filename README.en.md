<img src="src/Lock/Assets/applock.png" alt="" width="80" height="80">

# AppLock

[简体中文](README.md) · **English**　|　[User guide](docs/user-guide.en.md) · [Development guide](docs/development.en.md) · [Changelog](CHANGELOG.md)

AppLock is an open-source desktop privacy tool for Windows and macOS. Require a password for selected apps, grant temporary access to folders, and review activity on your device. The interface supports English and Simplified Chinese, with light, dark and system themes.

## Downloads

**[Download on GitHub Releases](https://github.com/JasonZcl/Lock/releases)** · [2.0.2 release notes](docs/releases/2.0.2.md) · [Installation and verification](docs/user-guide.en.md#installation-and-file-verification)

**AppLock 2.0.2 is rolling out first on Windows x64.** It requires Windows 10 version 1809 or later. Expand **Assets** on the release page and save both files in the same folder.

| File | Purpose |
| --- | --- |
| `AppLock-Setup-2.0.2.exe` | Windows installer with the .NET runtime included. |
| `AppLock-Setup-2.0.2.exe.sha256` | SHA-256 checksum for the installer. |

The installer has no publisher signature. Check the download source and verify the checksum before installing with administrator privileges.

**On Mac**, AppLock supports Apple silicon and Intel processors running macOS 14 or later. If no Mac package is listed for this release, you can [build from source](docs/development.en.md#mac-app-bundles).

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

- **Windows upgrades.** Save your work, quit the tray app and install the new version in the existing directory. Keep the previous installation and configuration in place.
- **Removing AppLock on macOS.** Remove all managed folders in AppLock and verify access before deleting the app. Deleting the app alone leaves folder permissions in place.
- **If permission recovery fails**, keep the app, settings and recovery records. Reconnect the original drive or restore the original path, then retry. See the [user guide](docs/user-guide.en.md) for details.

## Development and license

AppLock uses C#, .NET 10 and Avalonia. Application and service code lives in [src](src). Test projects live in [tests](tests). See the [development guide](docs/development.en.md) for builds and tests and the [release guide in Chinese](docs/release-automation.md) for publishing.

AppLock is distributed under the [MIT License](LICENSE).
