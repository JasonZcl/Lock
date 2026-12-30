# Only a disposable GitHub-hosted VM. Never run against a developer's installation.
param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$Baseline
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:APPLOCK_CI_HOST -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This check requires a fresh GitHub-hosted Windows runner.'
}
$admin = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$admin.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Runner is not elevated' }
$homeDir = Join-Path $env:ProgramFiles 'AppLock'
$dataDir = Join-Path $env:ProgramData 'AppLock'
$journal = Join-Path $dataDir 'config.json'
$agent = Join-Path $homeDir 'AppLock.exe'
$service = Join-Path $homeDir 'SysGuardSvc.exe'
$uninstaller = Join-Path $homeDir 'unins000.exe'
$menu = 'HKLM:\SOFTWARE\Classes\Directory\shell\AppLock'
$securityTests = Join-Path $PSScriptRoot '..\tests\SecurityTests'
$Installer = (Resolve-Path -LiteralPath $Installer).Path
$Baseline = (Resolve-Path -LiteralPath $Baseline).Path
$version = ([xml](Get-Content -Raw "$PSScriptRoot\..\Directory.Build.props")).Project.PropertyGroup.Version
function Assert-AppLockSetupVersion([string]$Path, [string]$Expected) {
    $setup = Get-Item -LiteralPath $Path
    if ($setup.PSIsContainer -or $setup.LinkType -or $setup.VersionInfo.ProductName.Trim() -ne 'AppLock' -or
        $setup.VersionInfo.ProductVersion.Trim() -ne $Expected) {
        throw "Expected an AppLock $Expected installer at $Path"
    }
}
Assert-AppLockSetupVersion $Baseline '2.0.0'
Assert-AppLockSetupVersion $Installer $version
if ($env:APPLOCK_DATA -or $env:APPLOCK_PIPE -or (Test-Path $dataDir) -or (Test-Path $homeDir) -or
    (Test-Path $menu) -or (Get-Service -Name AppLockService -ErrorAction SilentlyContinue) -or
    (Get-ScheduledTask -TaskName 'AppLock Agent' -ErrorAction SilentlyContinue)) {
    throw 'Refusing to touch existing AppLock state.'
}
$root = Join-Path "$env:SystemDrive\" ("AppLock-Verify-" + [Guid]::NewGuid().ToString('N'))
$sample = Join-Path $root 'Sample'
$child = Join-Path $sample 'Child'
$file = Join-Path $child 'test.txt'
$archive = Join-Path $root 'Volume\Archive'
$log = Join-Path $env:RUNNER_TEMP 'applock-install.log'
$serviceLog = Join-Path $dataDir 'service.log'

function Invoke-AppLockSetup([string]$Path, [switch]$ExpectFailure) {
    $arguments = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG="' + $log + '"'
    $process = Start-Process -FilePath $Path -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (!$process.WaitForExit(120000)) { throw 'Installer timed out' }
    Write-Host ("{0} exit code {1}" -f (Split-Path $Path -Leaf), $process.ExitCode)
    if (($process.ExitCode -ne 0) -ne [bool]$ExpectFailure) { throw "Unexpected installer result $($process.ExitCode)" }
}
function Get-AppLockServiceRecord {
    Get-CimInstance Win32_Service -Filter "Name='AppLockService'"
}
function Wait-AppLockCondition([string]$Description, [scriptblock]$Probe) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (& $Probe) { Write-Host "PASS $Description"; return }
        Start-Sleep -Milliseconds 300
    } while ($watch.Elapsed.TotalSeconds -lt 35)
    throw "Timed out waiting for $Description"
}
function Read-AppLockRecords {
    (Get-Content -LiteralPath $journal -Raw -Encoding utf8 | ConvertFrom-Json).Folders
}
function Get-AppLockPermissions([string]$Path) {
    $acl = Get-Acl -LiteralPath $Path
    # Windows can add AI to a descriptor after automatic inheritance conversion.
    # Compare the original owner, group, protection bit and every access rule.
    $descriptor = [Security.AccessControl.RawSecurityDescriptor]::new($acl.Sddl)
    $descriptor.SetFlags($descriptor.ControlFlags -band (-bnot [int][Security.AccessControl.ControlFlags]::DiscretionaryAclAutoInherited))
    return $descriptor.GetSddlForm([Security.AccessControl.AccessControlSections]'Owner, Group, Access')
}
function Assert-AppLockProtected {
    Wait-AppLockCondition 'SYSTEM service and three protected entries in the first folder' {
        $svc = Get-AppLockServiceRecord
        $entry = Read-AppLockRecords | Where-Object Path -eq $sample
        $svc.State -eq 'Running' -and $svc.StartName -eq 'LocalSystem' -and
            $entry.Locked -and !$entry.LockPending -and $entry.AclEntries.Count -eq 3
    }
    $blocked = $false
    try { [IO.File]::ReadAllText($file) | Out-Null }
    catch [UnauthorizedAccessException] { $blocked = $true }
    if (!$blocked) { throw 'A protected child file was readable' }
    Write-Host 'PASS a nested file cannot be read by the runner while locked'
}
function Rename-AppLockFixture([string]$Before, [string]$After) {
    $path = Get-Item -LiteralPath (Join-Path $root $Before)
    if ($path.Parent.FullName -ne $root -or $path.LinkType -or $path.Name -notin 'Volume','Offline' -or
        $After -notin 'Volume','Offline') { throw 'Unexpected test parent' }
    Rename-Item -LiteralPath $path.FullName -NewName $After
}
try {
    New-Item -ItemType Directory -Path $root | Out-Null
    New-Item -ItemType Directory -Path $child, $archive -Force | Out-Null
    $custom = Get-Acl -LiteralPath $child
    $custom.SetAccessRuleProtection($true, $true)
    Set-Acl -LiteralPath $child -AclObject $custom
    [IO.File]::WriteAllText($file, 'AppLock isolated fixture')
    $original = @{}
    foreach ($path in $sample, $child, $file, $archive) { $original[$path] = Get-AppLockPermissions $path }
    & dotnet run --project $securityTests -c Release --no-build -- --seed-hosted-folders $root
    if ($LASTEXITCODE -ne 0) { throw 'Fixture setup failed' }
    Invoke-AppLockSetup $Baseline
    Assert-AppLockProtected
    $oldProcess = (Get-AppLockServiceRecord).ProcessId
    Invoke-AppLockSetup $Installer
    Assert-AppLockProtected
    $newProcess = (Get-AppLockServiceRecord).ProcessId
    if ($oldProcess -eq $newProcess) { throw 'Upgrade did not restart the service' }
    foreach ($exe in $service, $agent) {
        if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw "Wrong installed version of $exe" }
    }
    & dotnet run --project $securityTests -c Release --no-build -- --scm-probe AppLockService $newProcess $service
    if ($LASTEXITCODE -ne 0) { throw 'SCM identity check failed' }
    $task = Get-ScheduledTask -TaskName 'AppLock Agent'
    if (!(Test-Path $menu) -or $task.Settings.MultipleInstances -ne 'Parallel' -or $task.Actions[0].Execute -ne $agent) {
        throw 'Incorrect shell registration or sign-in task'
    }
    Write-Host 'PASS in-place upgrade, SCM identity, multi-session task and Explorer integration'
    $policy = (sc.exe sdshow AppLockService | Out-String).Trim()
    Rename-AppLockFixture 'Volume' 'Offline'
    Invoke-AppLockSetup $uninstaller -ExpectFailure
    Wait-AppLockCondition 'uninstall failure restarted the existing service' {
        $svc = Get-AppLockServiceRecord
        $svc.State -eq 'Running' -and $svc.ProcessId -ne $newProcess
    }
    Assert-AppLockProtected
    if (!(Test-Path $uninstaller) -or !(Test-Path $agent) -or !(Test-Path $menu) -or
        (sc.exe sdshow AppLockService | Out-String).Trim() -ne $policy -or
        !(Read-AppLockRecords | Where-Object { $_.Path -eq $archive -and $_.Locked -and $_.AclEntries.Count -eq 1 })) {
        throw 'Failed uninstall lost the installer, permissions, shell registration or recovery data'
    }
    Write-Host 'PASS interrupted uninstall retained files, service policy and recovery data'
    Rename-AppLockFixture 'Offline' 'Volume'
    Invoke-AppLockSetup $uninstaller
    Wait-AppLockCondition 'service and application removed' { !(Get-AppLockServiceRecord) -and !(Test-Path $agent) }
    if ((Test-Path $menu) -or (Get-ScheduledTask -TaskName 'AppLock Agent' -ErrorAction SilentlyContinue)) {
        throw 'Shell or sign-in integration left behind'
    }
    if (!(Test-Path $journal) -or (Read-AppLockRecords | Where-Object { $_.Locked -or $_.LockPending })) {
        throw 'Expected preserved settings with all folders restored'
    }
    foreach ($path in $original.Keys) {
        if ((Get-AppLockPermissions $path) -ne $original[$path]) { throw "Security descriptor not restored on $path" }
    }
    if ([IO.File]::ReadAllText($file) -ne 'AppLock isolated fixture') { throw 'File content changed' }
    Write-Host 'PASS original owners, groups, inherited and explicit permissions and file data restored'
}
catch {
    $why = "$($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"
    foreach ($trace in $serviceLog, $log) {
        if (Test-Path -LiteralPath $trace) {
            $tail = Get-Content -LiteralPath $trace -Tail 16
            $tail | Write-Host
            $why += ' | ' + ($tail -join ' ')
        }
    }
    Write-Host ('::error::' + $why.Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A'))
    throw
}
