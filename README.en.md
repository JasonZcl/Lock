# AppLock

[简体中文](README.md) · [Light theme preview](docs/images/apps-zh.png)

AppLock manages application rules, access to selected folders and local activity history on Windows and macOS. The 2.0.1 desktop app uses C#, .NET 10 and Avalonia. Choose light, dark or system appearance, and Simplified Chinese, English or the system language. Both controls are available before sign-in.

![AppLock in dark mode with sample app rules](docs/images/apps-en-dark.png)

## Changes in 2.0.1

- Windows detects new launches more quickly and stops scanning processes when paused or when no rules are enabled. Each signed-in user can run the tray app in their own session.
- The Windows installer waits for the old service process to exit. Uninstall checks file and folder permissions after restoring them. If recovery fails, it keeps the records and tries to restart a previously running service.
- On Mac, AppLock can recover folder permissions after a restart. Switching rule types keeps an existing prompt open if the window still needs approval.
- On both platforms, pausing protection or removing the last matching rule releases an app waiting for a password. Unlock managed folders separately.

## Get AppLock 2.0.1

| Computer | Package | Installation |
|---|---|---|
| Windows x64 | [Windows installer](dist/AppLock-Setup-2.0.1.exe) | Run the installer as an administrator. The .NET runtime is included. |
| Mac with Apple silicon | [macOS arm64](dist/AppLock-2.0.1-osx-arm64.zip) | Unzip on the Mac and move AppLock.app to Applications. |
| Mac with an Intel processor | [macOS x64](dist/AppLock-2.0.1-osx-x64.zip) | Follow the same steps as for Apple silicon. |

[SHA-256 checksums](dist/AppLock-2.0.1-SHA256SUMS.txt). The installer specifies Windows 10 version 1809 or later. The Mac bundles specify macOS 14 or later. Check the chip or processor in About This Mac to choose the right download.

The [2.0.1 source archive](dist/AppLock-2.0.1-source.zip) can be extracted and built on another computer. The Windows installer has no publisher signature. Verify its origin and checksum before running it.

**Both Mac packages are signed ad hoc.** They were cross-built on Windows and have no Developer ID signature or Apple notarization. macOS may block them. You can also build the app from source on a Mac.

**Upgrading from Windows 1.x or 2.0.0** Save your work, make sure you have the latest recovery key and back up important files. Quit the old tray app, then install over the existing version in the same location. AppLock keeps the service identity, data location and password format. Leave the configuration and recovery records in place. If prompted about an older folder rule, unlock it and lock it again.

## First steps

1. Set a password of 8 to 256 characters. Store the recovery key somewhere safe. It appears only once. Changing or resetting your password replaces the key.
2. Select **App lock → Add apps**. Choose installed apps, running apps or files. Selections persist across searches and lists. Full path targets one installation. File name can match other apps with the same name. On Windows, quit the target app completely before testing a new rule.
3. Under **Folder lock**, start with a new empty folder that you own. Adding it immediately changes its permissions. Check unlock, relock and removal before using real data. **Folder protection does not encrypt files.** Keep independent backups.
4. In **Settings**, edit the grace period, attempt limit and folder auto-lock interval. Choose **Save changes**. App rules, appearance and language save automatically.
5. Closing the management window signs you out and keeps the agent running. Reopen it from the tray, menu bar or app icon. The manager locks after 30 minutes of inactivity. Pausing app protection leaves folder locks in place.

| Action | Windows | macOS |
|---|---|---|
| Search the current app or folder list | Ctrl+F | ⌘F |
| Save protection settings | Ctrl+S | ⌘S |
| Lock the management window immediately | Ctrl+L | ⌘L |

## What each platform protects

| Feature | Windows | macOS |
|---|---|---|
| Apps | A Windows service detects newly started processes, tries to suspend them and requests a password. Cancelling or exhausting the attempts closes pending processes. Detection has a short delay. | The current user’s menu bar agent asks [AppKit](https://developer.apple.com/documentation/appkit/nsrunningapplication/hide%28%29) to hide regular app windows and restores them after approval. Cancelling leaves windows hidden. Reopen the app to try again. Processes keep running and a window may briefly appear. |
| Approval | Apps already running and their regular child processes can continue. Grace periods are scoped to the Windows sign-in session. | An unlocked instance stays approved until the app actually quits. Closing the last window may leave it running. |
| Background operation | Setup registers AppLockService and a tray task at sign-in. Without the tray, the service may close protected apps on launch. | Quitting AppLock stops window protection. Add AppLock to Login Items in System Settings to start it at sign-in. |
| Folders | AppLock saves original access control lists on local NTFS or ReFS drives. A File Explorer menu lets you lock or unlock a folder. | AppLock changes permissions only on the selected directory and records its identity and original mode. Allow access to the selected folders when prompted. |
| Relocking | On expiry, after the last tray agent disconnects or when the service starts. | On expiry, normal exit or next launch of AppLock. |

A grace period of 0 disables temporary approval for a new launch. Setting folder auto-lock to 0 disables the countdown. You can still lock folders manually. AppLock is intended for everyday privacy. Administrators, folder owners and programs with open file handles may still have access. Use separate system accounts and disk encryption for sensitive data.

- Windows rejects whole drives, system folders, user profile roots, reparse points and hard-linked files. A protected tree can have at most 10,000 items. On Windows 11, choose **Show more options** in File Explorer to locate the menu.
- Mac folders must be ordinary subfolders you own inside your home directory. Library, Applications, hidden folders, app bundles and special roots such as Desktop or Documents are excluded. A regular folder inside Documents is eligible.
- The app supports up to 512 app rules and 128 folders. Nested protected folders are excluded. Close files before locking and avoid moving, replacing or renaming locked folders.

## Recovery and removal

- Select **Forgot password?** and use your most recent key to reset a forgotten password. Older short passwords remain valid for sign-in.
- If AppLock reports a folder problem, return the original directory to its recorded path and check drive availability and permissions. Retry unlock or removal. Preserve the configuration and backup. Avoid resetting permissions recursively. Check `service.log` on Windows or **Get Info → Sharing & Permissions** in Finder.
- On Windows, quit the tray app and uninstall from Installed apps. If recovery fails, keep the installation and configuration intact, reconnect any missing drives or restore the original path, check the service status and retry. Keeping data retains credentials, rules and logs. To stop protecting one item, just remove its rule.
- On Mac, **remove all managed folders in AppLock first**. Verify their permissions, then quit, remove the login item and move AppLock.app to the Trash. Quitting or deleting the app alone does not restore folder permissions.

## Storage and architecture

- Windows service data lives in `%ProgramData%\AppLock`. User interface preferences live in `%LOCALAPPDATA%\AppLock\ui.json`. App language changes immediately. Explorer menu and service labels use the system language at registration.
- macOS stores data for the current account in `~/Library/Application Support/AppLock/`. Settings are local to each device. Keep configurations with folder permissions on their original platform.
- `config.json` holds PBKDF2 verification records for the password and recovery key, rules, permissions and recovery state. `config.json.bak` is a synchronized copy. `initialized` records that setup finished. AppLock attempts to restore its backup if the main file is damaged and stops initialization if both are unavailable.
- `unlock.log` stores local activity including app names, paths, dates and usernames. It rotates around 5 MiB and keeps one previous file. The Windows service writes diagnostics to `service.log`. Remove personal data before sharing logs.
- `Lock/` contains the Avalonia desktop app. `Lock.Core/` holds shared configuration, authentication, protocol and platform utilities. `Lock.Service/` is the Windows service. It retains the executable name `SysGuardSvc.exe` and protocol `AppLock.v1` for upgrade compatibility. `Lock/Platforms/Mac/` runs within the user session.

## Build from source

Use the .NET 10 SDK and run the following from the repository root.

### Windows

```powershell
dotnet build Lock.sln -c Release -warnaserror
.\build-installer.ps1 -SelfContained
```

Use a version of Inno Setup 6 that supports `ExecAndCaptureOutput`. Omit `-SelfContained` to require a separately installed .NET 10 x64 runtime. Set `-OutputDirectory` to keep builds separate. For development binaries alone, run `.\publish.ps1 -SelfContained -OutDir .\build\local-win`.

To upgrade from the packaged build in the repository, run `.\tools\update.ps1 -WhatIf` to verify the installer checksum and preview its path. Omit `-WhatIf` to open the installer. If using the source archive, download the installer and the checksum list separately and point `-PackageDirectory` to their folder.

For publisher signing, install [SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool) from the Windows SDK and an appropriate code signing certificate in the current user’s certificate store. Add `-SigningThumbprint $thumbprint -TimestampUrl $timestampUrl` to the installer command with the certificate thumbprint and an HTTPS timestamp server. The script signs the application files, installer and uninstaller. Keep private keys out of the repository.

### macOS

Install Python 3.10 or newer and use the system `codesign` tool. See [Avalonia macOS deployment](https://docs.avaloniaui.net/docs/deployment/macos) and [Microsoft’s .NET installation guide for Mac](https://learn.microsoft.com/en-us/dotnet/core/install/macos).

```sh
dotnet build Lock/Lock.csproj -c Release -warnaserror
python3 tools/package-macos.py --rid osx-arm64
python3 tools/package-macos.py --verify-only --rid osx-arm64
```

Use `osx-x64` for Intel. Omit `--rid` to build both architectures. By default the script signs ad hoc. On macOS it verifies the extracted app with `codesign --verify --strict --deep`. For distribution, add `--identity "Developer ID Application: …" --notary-profile "existing-keychain-profile"` on a Mac. The script submits the signed archive for [Apple notarization](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow), staples an accepted ticket and checks the extracted app. Verify an existing ticket with `--verify-only --require-notarization`. For cross-builds on Windows, use `python tools/package-macos.py --rcodesign <path-to-rcodesign.exe>` with [rcodesign](https://github.com/indygreg/apple-platform-rs/releases). These builds used 0.29.0.

## Verification

```sh
dotnet run --project tools/DesktopTests -c Release -- build/screens
```

The desktop harness uses temporary data to check themes, translations, sign-in, search, selection, settings, permission recovery and log pagination. It renders screenshots to `build/screens`. On macOS it also enumerates applications through AppKit and checks permissions and file contents in a disposable folder under the home directory. With Xcode Command Line Tools installed, run `dotnet run --project tools/DesktopTests -c Release -- --native-window` to test hiding, unlocking and pausing with a dedicated test window.

```powershell
dotnet run --project tools/SecurityTests -c Release
.\publish.ps1 -SelfContained -OutDir .\build\smoke-publish
.\tools\WindowsSmoke.ps1 -PublishDir .\build\smoke-publish
```

The Windows tests use an isolated pipe and temporary data. An ordinary account skips the full SYSTEM-only ACL round trip. The startup check runs the published pair without installing or replacing a Windows service. For manual testing, use matching, unique `APPLOCK_PIPE` and `APPLOCK_DATA` values and `APPLOCK_ALLOW_DEBUG_CLIENTS=1` for both `SysGuardSvc.exe run` and `AppLock.exe` in separate shells. Keep these variables local to your test processes.

`tools/status.py` only reads Windows service status. Both `tools/pipe_test.py` and `tools/folder_test.py` run the isolated Windows suite above. Successful checks remove their temporary data. Failed runs leave their own fixtures for diagnosis.

Maintainers can start the [cross-platform checks](https://github.com/JasonZcl/Lock/actions/workflows/verify-release.yml) manually. A clean Windows runner installs 2.0.0, upgrades it, simulates an unavailable folder and retries uninstall. Apple silicon and Intel Macs check permissions, window handling and startup. If packages for the current version are in `dist/`, the jobs verify their checksums before testing those files.
