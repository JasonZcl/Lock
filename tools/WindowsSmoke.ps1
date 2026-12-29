# Runs only the specified, already-built pair. Never installs or edits an SCM service.
param([Parameter(Mandatory = $true)][string]$PublishDir)
$ErrorActionPreference = "Stop"
$dir = (Resolve-Path -LiteralPath $PublishDir).Path
$servicePath = Join-Path $dir "SysGuardSvc.exe"
$desktopPath = Join-Path $dir "AppLock.exe"
foreach ($file in $servicePath, $desktopPath) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
}

$id = [Guid]::NewGuid().ToString("N")
$testDir = Join-Path ([IO.Path]::GetTempPath()) "AppLock.Smoke.$id"
$passed = $false
$previous = @($env:APPLOCK_PIPE, $env:APPLOCK_DATA, $env:APPLOCK_ALLOW_DEBUG_CLIENTS)
$agent = $service = $pipe = $reader = $writer = $null
try {
    New-Item -ItemType Directory -Path $testDir | Out-Null
    $env:APPLOCK_PIPE = "AppLock.Smoke.$id"
    $env:APPLOCK_DATA = $testDir
    $env:APPLOCK_ALLOW_DEBUG_CLIENTS = "1"
    $service = Start-Process -FilePath $servicePath -WorkingDirectory $dir -ArgumentList "run" -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $testDir "service.stderr")
    $pipe = [IO.Pipes.NamedPipeClientStream]::new(".", $env:APPLOCK_PIPE, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    $pipe.Connect(10000)
    $utf8 = [Text.UTF8Encoding]::new($false)
    $reader = [IO.StreamReader]::new($pipe, $utf8, $false, 4096, $true)
    $writer = [IO.StreamWriter]::new($pipe, $utf8, 4096, $true)
    $writer.AutoFlush = $true
    function Invoke-SmokeRequest([int]$number, [string]$name, [hashtable]$data) {
        $writer.WriteLine((@{id=$number; type=$name; data=$data} | ConvertTo-Json -Depth 4 -Compress))
        $response = $reader.ReadLineAsync()
        if (!$response.Wait(6000)) { throw "Timed out waiting for $name" }
        $message = $response.Result | ConvertFrom-Json
        if (!$message.ok -or $message.id -ne $number) { throw "Unexpected response to $name" }
        return $message.data
    }
    $hello = Invoke-SmokeRequest 1 "hello" @{folderCommand=$true}
    if ($hello.hasPassword -or $hello.version -ne 1) { throw "Expected a fresh isolated service" }
    Invoke-SmokeRequest 2 "setup" @{password=[Guid]::NewGuid().ToString()} | Out-Null
    $status = Invoke-SmokeRequest 3 "getStatus" @{}
    if (!$status.hasPassword -or $status.enabledLockCount -ne 0) { throw "Unexpected initial settings" }
    $agent = Start-Process -FilePath $desktopPath -WorkingDirectory $dir -ArgumentList "--background" -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $testDir "desktop.stderr")
    $log = Join-Path $testDir "service.log"
    $expected = "pid=$($agent.Id) "
    $until = [DateTime]::UtcNow.AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 175
        if ($agent.HasExited) { throw "AppLock exited with $($agent.ExitCode)" }
        $found = Select-String -Path $log -Pattern $expected -SimpleMatch -Quiet
    } until ($found -or [DateTime]::UtcNow -ge $until)
    if (!$found) { throw "Tray app never connected" }
    Start-Sleep -Milliseconds 2400
    if ($agent.HasExited -or $service.HasExited) { throw "The packaged pair stopped unexpectedly" }
    $lines = @(Select-String -Path $log -Pattern $expected -SimpleMatch)
    if ($lines.Count -ne 1) { throw "Unexpected reconnection" }
    $passed = $true
    Write-Output "PASS published Windows service and tray started, connected and remained online."
}
finally {
    foreach ($resource in $writer, $reader, $pipe) { if ($null -ne $resource) { $resource.Dispose() } }
    foreach ($process in $agent, $service) {
        if ($null -ne $process) {
            if (!$process.HasExited) {
                $process.Kill()
                if (!$process.WaitForExit(5000)) { $passed = $false }
            }
            $process.Dispose()
        }
    }
    $env:APPLOCK_PIPE, $env:APPLOCK_DATA, $env:APPLOCK_ALLOW_DEBUG_CLIENTS = $previous
    $scratch = Get-Item -LiteralPath $testDir -ErrorAction SilentlyContinue
    $tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd('\')
    if ($passed -and $scratch -and !$scratch.LinkType -and $scratch.Parent.FullName -eq $tempRoot -and
        $scratch.Name -eq "AppLock.Smoke.$id" -and $scratch.FullName -eq [IO.Path]::GetFullPath($testDir)) {
        foreach ($name in 'config.json','config.json.bak','initialized','service.log','service.stderr','desktop.stderr') {
            $file = Get-Item -LiteralPath (Join-Path $scratch.FullName $name) -ErrorAction SilentlyContinue
            if ($file -and !$file.PSIsContainer -and !$file.LinkType) { Remove-Item -LiteralPath $file.FullName }
        }
        if (!(Get-ChildItem -LiteralPath $scratch.FullName -Force)) { Remove-Item -LiteralPath $scratch.FullName }
    } elseif ($scratch) {
        Write-Warning "Preserved smoke-test data at $testDir"
    }
}
