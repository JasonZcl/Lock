// Called after the installer has checked AppMutex and before it replaces any files.
type
  TAppLockServiceStatus = record
    ServiceType, State, Controls, Win32Exit, ServiceExit, CheckPoint,
      WaitHint, ProcessId, Flags: Cardinal;
  end;

var
  ResumeAfterSetupFailure: Boolean;

function UpgradeManager(Machine, Database: THandle; Access: Cardinal): THandle;
  external 'OpenSCManagerW@advapi32.dll stdcall setuponly';
function UpgradeService(Manager: THandle; Name: String; Access: Cardinal): THandle;
  external 'OpenServiceW@advapi32.dll stdcall setuponly';
function ReadServiceStatus(Service: THandle; Level: Cardinal; var Status: TAppLockServiceStatus;
    Size: Cardinal; var Needed: Cardinal): BOOL;
  external 'QueryServiceStatusEx@advapi32.dll stdcall setuponly';
function CloseUpgradeService(Service: THandle): BOOL;
  external 'CloseServiceHandle@advapi32.dll stdcall setuponly';
function OpenUpgradeProcess(Access: Cardinal; Inherit: BOOL; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall setuponly';
function WaitUpgradeProcess(Process: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall setuponly';
function CloseUpgradeProcess(Process: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall setuponly';
function UpgradeClock: Int64;
  external 'GetTickCount64@kernel32.dll stdcall setuponly';

function RunServiceCommand(Params: String): Integer;
var
  Code: Integer;
begin
  if Exec(ExpandConstant('{sys}\sc.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := Code
  else
    Result := -1;
end;

function RequestServiceStop: Boolean;
var
  Code, I: Integer;
  Output: TExecOutput;
  Original: String;
begin
  Code := RunServiceCommand('stop {#ServiceName}');
  Result := (Code = 0) or (Code = 1062);
  if Code <> 5 then Exit;

  // 1.x and 2.0 restrict STOP. Only relax this for the duration of the request.
  if not ExecAndCaptureOutput(ExpandConstant('{sys}\sc.exe'), 'sdshow {#ServiceName}',
      '', SW_HIDE, ewWaitUntilTerminated, Code, Output) or (Code <> 0) then Exit;
  Original := '';
  for I := 0 to GetArrayLength(Output.StdOut) - 1 do
    if Pos('D:', Trim(Output.StdOut[I])) = 1 then Original := Trim(Output.StdOut[I]);
  if Original = '' then Exit;
  if RunServiceCommand('sdset {#ServiceName} D:(A;;CCDCLCSWRPWPDTLOCRRCWDWO;;;SY)(A;;CCDCLCSWRPWPDTLOCRRCWDWOSD;;;BA)(A;;CCLCSWLOCRRC;;;AU)') <> 0 then
    Exit;
  try
    Code := RunServiceCommand('stop {#ServiceName}');
    Result := (Code = 0) or (Code = 1062);
  finally
    if RunServiceCommand('sdset {#ServiceName} ' + AddQuotes(Original)) <> 0 then
      Result := False;
  end;
end;

function StopExisting: Boolean;
var
  Manager, Service, Process: THandle;
  Status: TAppLockServiceStatus;
  Needed, Pid: Cardinal;
  Started: Int64;
begin
  Result := True;
  if not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\{#ServiceName}') then Exit;
  Result := False;
  Manager := UpgradeManager(0, 0, 1);
  if Manager = 0 then Exit;
  try
    Service := UpgradeService(Manager, '{#ServiceName}', 4);
    if Service = 0 then Exit;
    try
      Process := 0;
      try
        Started := UpgradeClock;
        repeat
          if not ReadServiceStatus(Service, 0, Status, SizeOf(Status), Needed) then Exit;
          if Status.State = 1 then
          begin
            if (Process = 0) or (WaitUpgradeProcess(Process, 0) = 0) then
            begin
              Result := True;
              Exit;
            end;
          end
          else if (Status.State = 4) and (Process = 0) then
          begin
            // Hold the original process, so a reused PID cannot satisfy the exit check.
            Pid := Status.ProcessId;
            if Pid = 0 then Exit;
            Process := OpenUpgradeProcess($00100000, False, Pid);
            if Process = 0 then Exit;
            if not ReadServiceStatus(Service, 0, Status, SizeOf(Status), Needed) then Exit;
            if (Status.State <> 4) or (Status.ProcessId <> Pid) then Exit;
            ResumeAfterSetupFailure := True;
            if not RequestServiceStop then Exit;
          end;
          Sleep(150);
        until UpgradeClock - Started >= 30000;
      finally
        if Process <> 0 then CloseUpgradeProcess(Process);
      end;
    finally
      CloseUpgradeService(Service);
    end;
  finally
    CloseUpgradeService(Manager);
  end;
end;

procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if ResumeAfterSetupFailure then
  begin
    Code := RunServiceCommand('start {#ServiceName}');
    if (Code <> 0) and (Code <> 1056) then Log('AppLock restart failed: ' + IntToStr(Code));
  end;
end;
