# Optional release signing. Resolve an existing key in the publisher's own
# Windows certificate store. No certificate files or passwords are copied.
function Get-AppLockSigningTool {
    param([string]$Thumbprint, [string]$TimestampUrl)
    if ($Thumbprint -notmatch '\A[0-9a-fA-F]{40}\z') { throw 'Expected a 40-digit certificate thumbprint.' }
    # This URL is also passed through Inno Setup's named SignTool command.
    if ($TimestampUrl -cnotmatch '\Ahttps://[A-Za-z0-9.-]+(:[0-9]{1,5})?(/[A-Za-z0-9._~/-]*)?\z') {
        throw 'Specify a valid HTTPS RFC 3161 timestamp server.'
    }
    $cert = Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert |
        Where-Object { $_.Thumbprint -eq $Thumbprint } | Select-Object -First 1
    $now = Get-Date
    if (!$cert -or !$cert.HasPrivateKey -or $now -lt $cert.NotBefore -or $now -ge $cert.NotAfter) {
        throw 'No matching, current code signing certificate with a private key in Cert:\CurrentUser\My.'
    }
    $tool = (Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (!$tool) {
        $bin = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin'
        $tool = Get-ChildItem -Path "$bin\*\x64\signtool.exe" -File -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (!$tool -or $tool -match '[$"]') { throw 'Install SignTool from the Windows SDK.' }
    return $tool
}

function Assert-AppLockSignature {
    param([string]$Path, [string]$Thumbprint)
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint -or
        !$signature.TimeStamperCertificate) { throw "Invalid publisher signature or missing timestamp on $Path" }
}

function Invoke-AppLockSigning {
    param([string]$Tool, [string]$Thumbprint, [string]$TimestampUrl, [string]$Directory)
    foreach ($name in 'AppLock.exe','SysGuardSvc.exe','AppLock.dll','SysGuardSvc.dll','AppLock.Core.dll') {
        $path = Join-Path $Directory $name
        & $Tool sign /sha1 $Thumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $path
        if ($LASTEXITCODE -ne 0) { throw "SignTool failed on $name" }
        Assert-AppLockSignature $path $Thumbprint
    }
}
