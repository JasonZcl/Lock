# AppLock development guide

[Home](../README.en.md) · [简体中文](development.md) · [User guide](user-guide.en.md) · [Changelog](../CHANGELOG.md)

This guide follows the `main` branch. Run commands from the repository root.

## Project structure

| Path | Responsibility |
| --- | --- |
| [src/Lock](../src/Lock) | Avalonia desktop app, tray, menu bar, themes and localization. |
| [src/Lock/Views](../src/Lock/Views) | Main window and navigation, with separate directories for [pages](../src/Lock/Views/Pages), [dialogs](../src/Lock/Views/Dialogs) and [shared controls](../src/Lock/Views/Controls). |
| [src/Lock/Platforms](../src/Lock/Platforms) | Windows service communication and Explorer integration, plus macOS window and directory permissions. |
| [src/Lock.Core](../src/Lock.Core) | Shared models, configuration storage, authentication, activity logs and IPC protocol. |
| [src/Lock.Service](../src/Lock.Service) | Windows service startup and lifecycle. [Ipc](../src/Lock.Service/Ipc) handles named pipes and client sessions. [Protection](../src/Lock.Service/Protection) handles process monitoring, unlock requests and permission recovery. |
| [tests/DesktopTests](../tests/DesktopTests) | Desktop interactions, themes, translations, log pagination and native macOS behavior. |
| [tests/SecurityTests](../tests/SecurityTests) | Windows pipe, identity, process state and access control tests. |
| [tests/ReleaseTests](../tests/ReleaseTests) | Installer checksum validation, compatibility and error handling. |
| [installer](../installer) | Inno Setup scripts, installer translations and Mac bundle metadata. |
| [tools](../tools) | Build support, signing, upgrades, repository checks and platform verification. |
| [docs](.) | User guides, development documentation and interface previews. |

[Lock.sln](../Lock.sln) contains three product projects and two test projects. [Directory.Build.props](../Directory.Build.props) defines the product and Avalonia versions. Keep the Windows service name `AppLockService`, executable `SysGuardSvc.exe` and pipe protocol `AppLock.v1` compatible with existing installations.

## Prerequisites

Use the .NET 10 SDK. The Python scripts require Python 3.10 or later. Building a Windows installer requires Inno Setup 6 with `ExecAndCaptureOutput` support. Native Mac packaging uses `codesign`. The window integration test also requires Xcode Command Line Tools.

### Windows

```powershell
dotnet build Lock.sln -c Release -warnaserror
dotnet run --project tests/DesktopTests -c Release --no-build -- build/screens
dotnet run --project tests/SecurityTests -c Release --no-build
.\tests\ReleaseTests\WindowsChecksums.ps1
```

To exercise the desktop and service binaries together, publish a self-contained directory and run the isolated startup check.

```powershell
.\publish.ps1 -SelfContained
.\tools\WindowsSmoke.ps1 -PublishDir .\build\publish\win-x64-self-contained
```

The startup check uses its own named pipe and temporary data. It leaves the installed service untouched. Run `tests/SecurityTests` for pipe and folder permission tests. A regular account skips the full lock and restore cycle that requires SYSTEM. `tools/status.py` reads the installed service state.

For manual foreground debugging, use separate shells for `SysGuardSvc.exe run` and `AppLock.exe`. Set the same unique `APPLOCK_PIPE`, empty `APPLOCK_DATA` directory and `APPLOCK_ALLOW_DEBUG_CLIENTS=1` in both shells. Keep these settings local to the test sessions and separate from the installed service.

### macOS

```sh
dotnet build src/Lock/Lock.csproj -c Release -warnaserror
dotnet run --project tests/DesktopTests -c Release -- build/screens
dotnet run --project tests/DesktopTests -c Release --no-build -- --native-window
```

Desktop tests use temporary settings and save screenshots to `build/screens`. The Mac suite checks directory identity and permission recovery in a disposable folder under the current home directory.

The native window test requires a logged-in graphical session. It launches a disposable AppKit app, creates a temporary configuration and tries incorrect and correct passwords in the actual AppLock prompt. It checks a rule added to a running app, a relaunch with that rule in place and a pause. At each step it compares what AppLock detects with the visibility reported by the test window itself.

## Icons and release assets

Windows and macOS share a [transparent master image](../tools/MakeIcon/applock-master.png). After changing it, run `dotnet run --project tools/MakeIcon -c Release` to generate the desktop, tray, Windows setup and Mac Dock resources. Append `-- build/preview/applock.ico` to generate previews in a separate directory. Regular builds use the checked-in icons.

Run `.\tools\prepare-release.ps1 -WindowsOnly` to build the Windows release in `artifacts/win-x64/<version>/`. Add `-VerifyOnly` to check an existing installer and its matching `.exe.sha256` file. The [release guide](release-automation.md) covers manual publishing and separate cross-platform builds.

## Packaging

Local package builds default to `build/packages/`. Distribute installers and checksums only through [GitHub Releases](https://github.com/JasonZcl/Lock/releases). When changing versions, check the standalone compiler default in the [Inno Setup script](../installer/AppLock.iss) and update the download instructions.

### Windows installer

```powershell
.\build-installer.ps1 -SelfContained
```

`-SelfContained` includes the .NET runtime. Omitting it requires a separately installed .NET 10 x64 runtime on the target machine. Use `-OutputDirectory` for the installer destination. The `-OutDir` option on `publish.ps1` controls the application directory. Framework-dependent builds default to `build/publish/win-x64/` and self-contained builds to `build/publish/win-x64-self-contained/`.

The [Release build rules](../Directory.Build.targets) keep native libraries and omit native debug symbols from NuGet packages. Debug builds retain those symbols. To include them in Release, run `dotnet build Lock.sln -c Release -p:KeepNativeSymbols=true`. Existing output directories can contain files from earlier builds. Use an empty directory to verify a new distribution.

For publisher signing, install [SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool) from the Windows SDK and a code signing certificate in the current user’s certificate store. Add `-SigningThumbprint $thumbprint -TimestampUrl $timestampUrl` to the installer command with the certificate thumbprint and an HTTPS timestamp server. This signs the application files, installer and uninstaller.

### Mac app bundles

```sh
python3 tools/package-macos.py --rid osx-arm64
python3 tools/package-macos.py --verify-only --rid osx-arm64
```

Use `osx-x64` for Intel. Omit `--rid` to build both architectures. Set `--out` to choose the build or verification directory. To check staged ZIPs, run `python3 tools/package-macos.py --verify-only --out artifacts/2.0.2`. For another version, use its directory and add `--version VERSION`.

The default is ad hoc signing. On macOS, the script runs `codesign --verify --strict --deep` after extraction. For distribution on a Mac, add `--identity "Developer ID Application: …" --notary-profile "keychain-profile"` to submit the signed archive for [Apple notarization](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow). On acceptance, the script staples a ticket and checks the extracted app. Verify an existing ticket with `--verify-only --require-notarization`.

For cross-builds with [rcodesign](https://github.com/indygreg/apple-platform-rs/releases) on Windows, use `python tools/package-macos.py --rcodesign <path-to-rcodesign.exe>`. Test startup on each target Mac architecture before distribution.

## Verification and maintenance

- Run `python tools/check-repository.py` from a Git checkout to check project references, documentation links, icons, tracked files and release ignore rules.
- Maintainers can launch [cross-platform verification](https://github.com/JasonZcl/Lock/actions/workflows/verify-release.yml) manually. A clean Windows runner builds installers from the [pinned 2.0.0 sources](https://github.com/JasonZcl/Lock/tree/c9f1b0cb216a7a7be4ab3c11d73e4ddb0179ae20) and the current checkout. It tests in-place upgrades, service identity, interrupted uninstall and permission restoration. Macs on both architectures build the current app, verify signatures and test native launch. The workflow does not upload any packages.
- `tools/WindowsLifecycle.ps1` is restricted to fresh GitHub-hosted Windows runners. It performs a real service installation and uninstall.
- Run `.\tools\update.ps1 -WhatIf` to verify the Windows installer and preview its path. The script checks `artifacts/win-x64/<version>/` first and falls back to `artifacts/<version>/` if that directory is absent. Use `-PackageDirectory` for downloads and `-Version VERSION` for another version. It accepts a matching `.exe.sha256` file or a legacy `AppLock-VERSION-SHA256SUMS.txt` list. If both exist, both must pass. Omit `-WhatIf` to launch the upgrade wizard.

## Contributing

Use a Conventional Commit subject such as `fix(macos): restore the original directory permissions`. Include tests for changes to platform behavior. Keep the Simplified Chinese and English interfaces and relevant screenshots in sync.

Test output is grouped by project, configuration and host architecture under `build/tests/`. Run `dotnet clean tests/DesktopTests -c Release -p:BuildProjectReferences=false` to remove only the desktop test output and keep the product builds.

Keep personal settings, logs, recovery keys, private signing keys and temporary build output out of commits. Preserve any existing local backups during cleanup.
