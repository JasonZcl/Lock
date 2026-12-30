# Prepare local attachments on Windows. No tag creation, Git push or upload.
[CmdletBinding(DefaultParameterSetName='Build')]
param(
    [Parameter(Mandatory, ParameterSetName='Build')][string]$Rcodesign,
    [Parameter(Mandatory, ParameterSetName='Windows')][switch]$WindowsOnly,
    [Parameter(Mandatory, ParameterSetName='Verify')]
    [Parameter(ParameterSetName='Windows')][switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath "$PSScriptRoot\..").FullName
$version = ([xml](Get-Content "$root\Directory.Build.props" -Raw -Encoding UTF8)).Project.PropertyGroup.Version
if ($version -notmatch '^[0-9]+(\.[0-9]+){2,3}$') { throw 'Invalid release version' }
$artifacts = Join-Path $root 'artifacts'
$folders = @($artifacts)
$names = @("AppLock-Setup-$version.exe")
if ($WindowsOnly) {
    $folders += Join-Path $artifacts 'win-x64'
    $manifest = "$($names[0]).sha256"
} else {
    $names += "AppLock-$version-osx-arm64.zip", "AppLock-$version-osx-x64.zip"
    $manifest = "AppLock-$version-SHA256SUMS.txt"
}
$dir = Join-Path $folders[-1] $version
$manifestPath = Join-Path $dir $manifest
foreach ($path in ($folders + $dir)) {
    if (Test-Path -LiteralPath $path) {
        $folder = Get-Item -LiteralPath $path -Force
        if (!$folder.PSIsContainer -or $folder.LinkType) { throw "Expected a regular directory: $path" }
    }
}

if (!$VerifyOnly) {
    if ((Test-Path -LiteralPath $dir) -and (Get-ChildItem -LiteralPath $dir -Force)) {
        throw "The release directory is not empty. Preserve existing files or use -VerifyOnly: $dir"
    }
    if (!$WindowsOnly) {
        $signer = Get-Item -LiteralPath $Rcodesign
        if ($signer.PSIsContainer -or $signer.Extension -ne '.exe') { throw 'Expected the rcodesign executable' }
    }
    & "$root\build-installer.ps1" -SelfContained -VerifyStartup:$WindowsOnly -OutputDirectory $dir
    if ($LASTEXITCODE) { throw 'Windows build failed' }
    if (!$WindowsOnly) {
        & python -B "$PSScriptRoot\package-macos.py" --rcodesign $signer.FullName --out $dir
        if ($LASTEXITCODE) { throw 'Mac cross-build failed' }
    }
}

$expected = $names
if ($VerifyOnly) { $expected += $manifest }
$actual = @(Get-ChildItem -LiteralPath $dir -Force)
if ($actual.Count -ne $expected.Count -or
    ($actual | Where-Object { $_.PSIsContainer -or $_.LinkType -or $_.Name -cnotin $expected })) {
    throw "Check the release directory for missing or unexpected files: $dir"
}
$setup = Get-Item -LiteralPath (Join-Path $dir $names[0])
if ($setup.VersionInfo.ProductName.Trim() -ne 'AppLock' -or $setup.VersionInfo.ProductVersion.Trim() -ne $version) {
    throw 'Windows installer version mismatch'
}
if (!$WindowsOnly) {
    & python -B "$PSScriptRoot\package-macos.py" --verify-only --out $dir
    if ($LASTEXITCODE) { throw 'Mac verification failed' }
}
$lines = @(foreach ($name in $names) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dir $name)).Hash.ToLowerInvariant()
    "$hash  $name"
})
if (!$VerifyOnly) {
    [IO.File]::WriteAllText($manifestPath, (($lines -join [char]10) + [char]10), [Text.Encoding]::ASCII)
}
$checksums = @(Get-Content -LiteralPath $manifestPath -Encoding ASCII)
if ($checksums.Count -ne $names.Count -or (Compare-Object $checksums $lines -CaseSensitive)) {
    throw "Release checksums differ. Do not publish these files."
}
& "$PSScriptRoot\update.ps1" -PackageDirectory $dir -WhatIf
Write-Output "Verified release files in $dir"
