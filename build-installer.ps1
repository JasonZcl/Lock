# 构建 Windows 安装程序，默认写入本地 build\packages 目录。
# 用法：
#   .\build-installer.ps1                       # 版本号取自 Directory.Build.props 的 <Version>
#   .\build-installer.ps1 -Version 2.0.2
#   .\build-installer.ps1 -SelfContained        # 自带 .NET 运行时
param(
    [string]$Version,
    [switch]$SelfContained,
    [switch]$VerifyStartup,
    [string]$SigningThumbprint,
    [string]$TimestampUrl,
    [string]$OutputDirectory
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'build\packages' }

if (-not $Version) {
    $props = [xml](Get-Content "$root\Directory.Build.props" -Raw -Encoding UTF8)
    $Version = $props.Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw "无效版本号" }

$signing = $PSBoundParameters.ContainsKey('SigningThumbprint') -or $PSBoundParameters.ContainsKey('TimestampUrl')
if ($signing) {
    . "$root\tools\WindowsSigning.ps1"
    $signTool = Get-AppLockSigningTool $SigningThumbprint $TimestampUrl
}

# 找 ISCC.exe（winget 用户级安装 / 系统级安装 / PATH）
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
if (-not $iscc) {
    throw "未找到 Inno Setup 6。安装：winget install --id JRSoftware.InnoSetup -e --scope user"
}

Write-Host "==> 发布程序（版本 $Version）" -ForegroundColor Cyan
$staging = [IO.Path]::GetFullPath((Join-Path $root "build\installer"))
$scratch = Join-Path $staging ([Guid]::NewGuid().ToString("N"))
$source = Join-Path $scratch 'payload'
$dist = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
New-Item -ItemType Directory -Path $source | Out-Null
try {
    & "$root\publish.ps1" -SelfContained:$SelfContained -OutDir $source -Version $Version
    if ($LASTEXITCODE -ne 0) { throw "发布失败" }
    if ($VerifyStartup) {
        & "$root\tools\WindowsSmoke.ps1" -PublishDir $source
    }

    Write-Host "==> 编译安装包" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    $defines = @("/DAppVersion=$Version", "/DSourceDir=$source", "/DOutputDir=$scratch")
    if ($SelfContained) { $defines += "/DSelfContained" }
    if ($signing) {
        Invoke-AppLockSigning $signTool $SigningThumbprint $TimestampUrl $source
        $defines += '/DPublisherSigning'
        $defines += ('/SAppLockPublisher=$q{0}$q sign /sha1 {1} /fd SHA256 /tr {2} /td SHA256 $f' -f $signTool,$SigningThumbprint,$TimestampUrl)
    }
    & $iscc @defines "/Q" "$root\installer\AppLock.iss"
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup 编译失败" }
    $candidate = Join-Path $scratch "AppLock-Setup-$Version.exe"
    if ($signing) { Assert-AppLockSignature $candidate $SigningThumbprint }
    Move-Item -LiteralPath $candidate -Destination (Join-Path $dist "AppLock-Setup-$Version.exe") -Force
}
finally {
    $temp = Get-Item -LiteralPath $scratch -ErrorAction SilentlyContinue
    if ($temp -and $temp.Parent.FullName -eq $staging -and $temp.Name -match '^[0-9a-f]{32}$' -and !$temp.LinkType) {
        Remove-Item -LiteralPath $temp.FullName -Recurse -Force
    }
}

$setup = Get-Item "$dist\AppLock-Setup-$Version.exe"
Write-Host ""
Write-Host ("安装包已生成：{0}  ({1:N1} MB)" -f $setup.FullName, ($setup.Length / 1MB)) -ForegroundColor Green
