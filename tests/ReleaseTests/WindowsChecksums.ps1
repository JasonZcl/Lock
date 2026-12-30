# Use an inert file and never open the upgrade wizard.
$ErrorActionPreference = 'Stop'
$update = Join-Path $PSScriptRoot '..\..\tools\update.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ("AppLock.Checksums." + [Guid]::NewGuid().ToString('N'))
$name = 'AppLock-Setup-1.2.3.exe'
$installer = Join-Path $dir $name
$sidecar = "$installer.sha256"
$manifest = Join-Path $dir 'AppLock-1.2.3-SHA256SUMS.txt'

function Test-AppLockPreview([string]$Scenario, [string]$ExpectedError) {
    try {
        & $update -Version 1.2.3 -PackageDirectory $dir -WhatIf
    }
    catch {
        if (!$ExpectedError -or !$_.Exception.Message.StartsWith($ExpectedError)) { throw }
        Write-Output "PASS rejected $Scenario"
        return
    }
    if ($ExpectedError) { throw "Expected rejection for $Scenario" }
    Write-Output "PASS accepted $Scenario"
}

New-Item -ItemType Directory -Path $dir | Out-Null
try {
    [IO.File]::WriteAllText($installer, 'checksum test data')
    $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    $entry = "$hash  $name"
    $mismatch = 'AppLock installer checksum mismatch'
    Test-AppLockPreview 'missing checksums' 'Missing checksum'
    [IO.File]::WriteAllText($manifest, "$hash  sample.zip`n$entry`n")
    Test-AppLockPreview 'legacy manifest'
    [IO.File]::WriteAllText($sidecar, "$entry`n")
    Test-AppLockPreview 'matching files'
    [IO.File]::WriteAllText($sidecar, "$hash  another.exe`n")
    Test-AppLockPreview 'wrong filename despite valid manifest' $mismatch
    [IO.File]::WriteAllText($sidecar, "$entry`n")
    [IO.File]::WriteAllText($manifest, "$entry`n$entry`n")
    Test-AppLockPreview 'duplicate manifest entry' $mismatch
    [IO.File]::WriteAllText($manifest, "$('0' * 64)  $name`n")
    Test-AppLockPreview 'conflicting checksums' $mismatch
    Remove-Item -LiteralPath $manifest
    Test-AppLockPreview 'standalone .exe.sha256'
    [IO.File]::WriteAllText($sidecar, "$entry`n$entry`n")
    Test-AppLockPreview 'multiple lines in sidecar' $mismatch
    [IO.File]::WriteAllText($sidecar, "$entry`n")
    [IO.File]::AppendAllText($installer, 'changed')
    Test-AppLockPreview 'changed installer' $mismatch
}
finally {
    foreach ($path in $manifest,$sidecar,$installer) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
    }
    if (!(Get-ChildItem -LiteralPath $dir -Force)) { Remove-Item -LiteralPath $dir }
}
