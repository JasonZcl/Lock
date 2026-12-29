# Windows 调试与安装程序的发布目录。生成安装包请使用 build-installer.ps1。
param(
    [switch]$SelfContained,
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version,
    [string]$OutDir
)

$ErrorActionPreference = "Stop"
if (!$OutDir) {
    $folder = if ($SelfContained) { 'win-x64-self-contained' } else { 'win-x64' }
    $OutDir = Join-Path $PSScriptRoot "build\publish\$folder"
}
# PowerShell 的当前位置可与进程工作目录不同，尤其是切换目录后。
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
$contained = if ($SelfContained) { 'true' } else { 'false' }
$versionOptions = @()
if ($Version) { $versionOptions += "-p:Version=$Version" }
if (!(Test-Path -LiteralPath $target)) { New-Item -ItemType Directory -Path $target | Out-Null }
if (!$SelfContained -and (Test-Path -LiteralPath (Join-Path $target 'coreclr.dll'))) {
    throw "请选择一个不含自带运行时的输出目录 (-OutDir)。"
}

foreach ($project in @("src\Lock.Service\Lock.Service.csproj", "src\Lock\Lock.csproj")) {
    Write-Host "==> $project (win-x64)" -ForegroundColor Cyan
    & dotnet publish (Join-Path $PSScriptRoot $project) -c Release -r win-x64 --self-contained $contained `
        -o $target -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false @versionOptions
    if ($LASTEXITCODE -ne 0) { throw "发布失败：$project" }
}
foreach ($name in @("AppLock.exe", "SysGuardSvc.exe", "AppLock.Core.dll", "libSkiaSharp.dll", "Avalonia.Controls.dll")) {
    if (!(Test-Path -LiteralPath (Join-Path $target $name) -PathType Leaf)) { throw "缺少发布文件：$name" }
}
Write-Host "发布完成：$target" -ForegroundColor Green
