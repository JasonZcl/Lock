# Upgrade through the versioned installer. Keep the existing directory unless
# the operator explicitly chooses another path. No direct service or ACL edits.
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$PackageDirectory,
    [string]$InstallDir,
    [string]$Version
)
$ErrorActionPreference = 'Stop'
if (!$Version) {
    $Version = ([xml](Get-Content -Raw -Encoding UTF8 "$PSScriptRoot\..\Directory.Build.props")).Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw 'Invalid package version' }
$filename = "AppLock-Setup-$Version.exe"
if (!$PackageDirectory) {
    $PackageDirectory = Join-Path $PSScriptRoot '..\dist'
    if (!(Test-Path -LiteralPath (Join-Path $PackageDirectory $filename))) {
        $PackageDirectory = Join-Path $PSScriptRoot "..\artifacts\$Version"
    }
}
if (!(Test-Path -LiteralPath (Join-Path $PackageDirectory $filename) -PathType Leaf)) {
    throw "Download $filename and its SHA-256 list from GitHub Releases, then specify -PackageDirectory."
}
$installer = Get-Item -LiteralPath (Join-Path $PackageDirectory $filename)
$manifest = Join-Path $PackageDirectory "AppLock-$Version-SHA256SUMS.txt"
if ($installer.LinkType -or $installer.PSIsContainer) { throw 'Expected a regular installer file.' }
$options = @{ FilePath = $installer.FullName; PassThru = $true }
if ($InstallDir) {
    if ($InstallDir -notmatch '^[a-zA-Z]:\\' -or $InstallDir.Contains('"')) { throw 'Choose an absolute local installation directory.' }
    $options.ArgumentList = '/DIR="' + [IO.Path]::GetFullPath($InstallDir) + '"'
}
# Windows PowerShell 5.1 skips path expansion inside Get-FileHash under -WhatIf.
# Read the same file through a read-only stream and keep it open until launch.
$stream = [IO.File]::OpenRead($installer.FullName)
try {
    $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
    if (!$hash -or (Get-Content -LiteralPath $manifest -Encoding ASCII) -notcontains "$hash  $filename") {
        throw 'AppLock installer checksum mismatch. Download the installer and checksum list from the same release.'
    }
    if (!$PSCmdlet.ShouldProcess($installer.FullName, 'Open the verified AppLock upgrade wizard')) { return }
    $setup = Start-Process @options
}
finally { $stream.Dispose() }
# Wait for the wizard only, not the tray process the user can start at the end.
try {
    $setup.WaitForExit()
    if ($setup.ExitCode -ne 0) {
        throw "AppLock upgrade did not finish (exit code $($setup.ExitCode)). Check %ProgramData%\AppLock\service.log."
    }
}
finally { $setup.Dispose() }
