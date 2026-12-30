# AppLock user guide

[Home](../README.en.md) · [简体中文](user-guide.md) · [Development guide](development.en.md)

This guide covers AppLock 2.0.1 and 2.0.2. You can use app protection and folder protection independently.

## Installation and file verification

Choose a version on [GitHub Releases](https://github.com/JasonZcl/Lock/releases). Under **Assets**, download the [file for your platform](../README.en.md) and `AppLock-VERSION-SHA256SUMS.txt` from the same release. If the version you need is unavailable, wait for the release or [build from source](development.en.md).

The following examples use 2.0.2. Run the command from your download directory, using the filename you downloaded. Compare the full SHA-256 value with the entry for that file in the checksum list. If the values differ, stop and download a fresh copy.

**Windows x64**

```powershell
Get-FileHash .\AppLock-Setup-2.0.2.exe -Algorithm SHA256
```

Run the installer with administrator privileges. It registers `AppLockService`, a tray task at sign-in and a File Explorer menu. On Windows 11, select **Show more options** to find the menu.

**macOS**

Check the chip or processor in About This Mac. Apple silicon uses `arm64`. For an Intel processor, replace `arm64` with `x64` in the following command.

```sh
shasum -a 256 AppLock-2.0.2-osx-arm64.zip
```

Unzip the package on the Mac and move `AppLock.app` to Applications. To start AppLock automatically, add it to Login Items in System Settings.

**Signing status.** The Windows installer has no publisher signature. Both Mac packages use ad hoc signatures and lack Developer ID signing and Apple notarization. Checksums verify file contents. They cannot establish the publisher’s identity. If your operating system blocks launch, you can [build locally](development.en.md).

## First use

1. Set a password of 8 to 256 characters. The same password protects access to managed apps and the management window.
2. Store the recovery key somewhere you can access independently. AppLock shows it only once. Keep a copy outside the folders you plan to lock.
3. Under **App lock**, add an application you can safely close. Quit it completely, then relaunch it and confirm that a password prompt appears.
4. Create an empty folder. Test adding, unlocking, relocking and removing it. Verify that access returns after removal before protecting important folders. Keep independent backups.

Closing the management window signs you out while background protection continues. The manager also locks after 30 minutes of inactivity. Reopen it from the Windows tray, Mac menu bar or application icon.

## App lock

Choose **App lock → Add apps**. Select installed apps, running apps or local files. The picker supports search and multiple selections. You can save up to 512 rules.

| Match by | Scope |
| --- | --- |
| Full path | Only the specified installation. Update the rule if the application moves. |
| File name | Apps with that name in any location. AppLock selects this mode automatically for certain Windows launchers. |

**Windows.** The service detects new processes and attempts to suspend them. There can be a short delay. Cancelling or reaching the attempt limit closes the pending process. Existing instances and their normal child processes may continue running. If the tray app has exited, the service may still close protected apps when they start.

**macOS.** AppLock asks AppKit to hide regular application windows. Processes keep running, and a window may briefly appear. Cancelling leaves the window hidden. Reopen the application to try again. An approved instance stays visible until the application fully quits. Quitting AppLock stops window protection.

Pausing app protection or removing the last matching rule releases an application waiting for a password. Managed folders remain locked.

## Folder lock

Choosing **Folder lock → Add folders** changes permissions immediately. Use **Unlock** for temporary access. Choose **Remove** to restore the original permissions and stop managing the folder. Files remain in place. AppLock supports up to 128 folders. Protected folders cannot contain one another.

| Platform | Eligible folders | Automatic relocking |
| --- | --- | --- |
| Windows | Local NTFS or ReFS directories with up to 10,000 items including the root. Whole drives, system directories, profile roots, reparse points and hard-linked files are excluded. | On timeout, after the last tray agent exits or when the service starts. |
| macOS | Ordinary subfolders you own inside your home directory. You can choose a folder inside Documents, but cannot lock Documents itself. Hidden folders, app bundles and the top-level Library and Applications directories are excluded. | On timeout, normal AppLock exit or the next time AppLock starts. |

> [!WARNING]
> Folder protection changes operating system permissions. It does not encrypt files. Administrators, owners and programs with open file handles may retain access. Close files before locking. Avoid moving, renaming or replacing a locked folder.

## Settings and shortcuts

Rule switches, match modes, language and appearance save automatically. Select **Save changes** to apply the following settings.

| Setting | Default | Range |
| --- | --- | --- |
| App grace period | 0 seconds | 0 to 604,800 seconds. Zero disables temporary approval for later launches. |
| Attempt limit | 3 attempts | 1 to 100 attempts. Repeated failures can also trigger a temporary wait. |
| Folder auto-lock | 10 minutes | 0 to 10,080 minutes. Zero disables the countdown. You can still relock manually. |

| Action | Windows | macOS |
| --- | --- | --- |
| Search apps or folders | Ctrl+F | ⌘F |
| Save settings | Ctrl+S | ⌘S |
| Lock the management window | Ctrl+L | ⌘L |

## Troubleshooting

| Problem | Recommended action |
| --- | --- |
| Forgotten password | Select **Forgot password?** and use the latest recovery key. Changing or resetting your password issues a new key and invalidates the previous one. |
| Windows service disconnected | Check the Windows service status in Settings and follow the repair instructions. Confirm that the tray app and service belong to the same installation. |
| Cannot unlock or restore a folder | Reconnect the original drive. Check the folder’s original path and owner, then retry unlock or removal. Keep recovery records and avoid resetting permissions recursively. |
| Folder access denied on macOS | Confirm that you own the folder and that AppLock has permission to access it. Check **Get Info → Sharing & Permissions** in Finder. |
| Missing or damaged configuration | AppLock attempts recovery from its synchronized backup. If both copies are unavailable, preserve the existing files and recover from a valid backup for this device. |

## Upgrades and removal

**Upgrading on Windows.** Before upgrading from 1.x or 2.0.0, save your work, back up important files and locate your recovery key. Quit the tray app and install over the previous version in the same directory. AppLock keeps existing credentials and rules. If prompted about an older folder rule, unlock and relock that folder.

**Uninstalling on Windows.** Quit the tray app and uninstall AppLock from Installed apps. The uninstaller attempts to restore folder permissions. If it fails, keep the installation and configuration intact, correct the drive or path issue and retry. Keeping data retains password verification records, rules and logs.

**Removing AppLock on macOS.** Remove all managed folders in AppLock and verify their original permissions. Quit AppLock, remove its login item and delete the application. Deleting the app alone leaves the modified directory permissions in place.

## Local data and privacy

| Data | Default location |
| --- | --- |
| Windows service configuration and logs | `%ProgramData%\AppLock\` |
| Windows interface preferences for the current account | `%LOCALAPPDATA%\AppLock\ui.json` |
| macOS data for the current account | `~/Library/Application Support/AppLock/` |

`config.json` contains password and recovery key verification records, rules and permission recovery data. `config.json.bak` is a synchronized copy. `initialized` records completion of setup. Keep permissions and recovery records on their original device and platform.

The activity log `unlock.log` rotates at around 5 MiB and keeps one previous file. The Windows service writes diagnostics to `service.log`. Logs may contain usernames, application names, timestamps and paths. Redact personal information before reporting a problem. Keep configuration files, passwords and recovery keys private.
