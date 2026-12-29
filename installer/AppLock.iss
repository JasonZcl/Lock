; AppLock 应用锁 安装包脚本（Inno Setup 6）
; 由 build-installer.ps1 调用；也可直接在 Inno Setup 里打开编译。
; 通过 /D 传入：AppVersion、SourceDir（publish 目录）、OutputDir

#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "应用锁"
#define AppNameEn "AppLock"
#define AppPublisher "ZhaoCongLin"
#define AgentExe "AppLock.exe"
#define ServiceExe "SysGuardSvc.exe"
#define OldServiceExe "AppLock.Service.exe"
#define ServiceName "AppLockService"

[Setup]
AppId={{7E1C6E2B-3F7A-4C4E-9B7B-2A6D5F1C0E93}
AppName={#AppNameEn}
AppMutex=Local\AppLock.Agent.SingleInstance
AppVersion={#AppVersion}
AppVerName={cm:ProductName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppNameEn}
DefaultGroupName={cm:ProductName}
UninstallDisplayName={cm:ProductName}
UninstallDisplayIcon={app}\{#AgentExe}
OutputDir={#OutputDir}
OutputBaseFilename={#AppNameEn}-Setup-{#AppVersion}
SetupIconFile=..\Lock\Assets\applock.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=110
; 服务 + 右键菜单 + Program Files 都需要管理员
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DisableProgramGroupPage=yes
DisableWelcomePage=no
CloseApplications=no
; 升级安装时不弹目录选择页
UsePreviousAppDir=yes
VersionInfoVersion={#AppVersion}
VersionInfoDescription=AppLock Setup
VersionInfoProductName={#AppNameEn}

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
chinesesimplified.ProductName=应用锁
chinesesimplified.RemoveProduct=卸载应用锁
english.ProductName=AppLock
english.RemoveProduct=Uninstall AppLock
chinesesimplified.Tagline=为程序和文件夹加上密码
chinesesimplified.CreateDesktopIcon=创建桌面快捷方式
chinesesimplified.AutoStart=登录时自动启动托盘程序（推荐）
chinesesimplified.LaunchNow=立即启动 {#AppName}
chinesesimplified.NeedDotNet=未检测到 .NET 10 x64 运行时。%n%n请安装运行时后重新运行本安装程序。是否打开下载页面？
chinesesimplified.Installing=正在注册后台服务…
chinesesimplified.UninstallRestoring=正在停止服务并恢复被锁文件夹的权限…
chinesesimplified.KeepData=是否保留应用锁的密码、被锁程序列表和日志？%n%n选“是”保留（重新安装后可直接使用），选“否”彻底删除。
chinesesimplified.InstallFailed=后台服务未能正确安装，保护可能尚未启用。请打开应用锁修复服务，并检查 %1。
chinesesimplified.FoldersRestoreFailed=后台服务卸载或文件夹权限恢复失败。已中止卸载并保留恢复记录。请检查 %1。
english.Tagline=Password-protect apps and folders
english.CreateDesktopIcon=Create a desktop shortcut
english.AutoStart=Start tray app at logon (recommended)
english.LaunchNow=Launch {#AppNameEn} now
english.NeedDotNet=.NET 10 x64 Runtime was not found.%n%nInstall the runtime and run setup again. Open the download page?
english.Installing=Registering background service…
english.UninstallRestoring=Stopping service and restoring folder permissions…
english.KeepData=Keep AppLock's password, locked-app list and logs?%n%nYes = keep (usable after reinstall), No = delete everything.
english.InstallFailed=Service installation failed. Protection may be unavailable. Open AppLock to repair the service and check %1.
english.FoldersRestoreFailed=The service or folder permissions could not be restored. Uninstall was stopped and recovery data was retained. Check %1.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{cm:ProductName}"; Filename: "{app}\{#AgentExe}"
Name: "{group}\{cm:RemoveProduct}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{cm:ProductName}"; Filename: "{app}\{#AgentExe}"; Tasks: desktopicon

[Run]
; 安装完成页勾选后启动托盘（以普通用户身份，而不是安装程序的管理员身份）
Filename: "{app}\{#AgentExe}"; Description: "{cm:LaunchNow}"; Flags: postinstall nowait skipifsilent runasoriginaluser

[Code]
#ifndef SelfContained
const
  DotNetDownloadUrl = 'https://dotnet.microsoft.com/download/dotnet/10.0';

// ---- .NET 桌面运行时检测 ----
function FindFirstDir(const Pattern: string): Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(Pattern, FindRec);
  if Result then FindClose(FindRec);
end;

function DotNetRuntimeInstalled: Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  // 共享运行时安装后会在这里登记每个版本
  if RegGetSubkeyNames(HKLM, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.NETCore.App', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if Copy(Names[I], 1, 3) = '10.' then
      begin
        Result := True;
        Exit;
      end;
  // 兜底：直接看目录
  if DirExists(ExpandConstant('{commonpf}\dotnet\shared\Microsoft.NETCore.App')) then
    if FindFirstDir(ExpandConstant('{commonpf}\dotnet\shared\Microsoft.NETCore.App\10.*')) then
      Result := True;
end;

function InitializeSetup: Boolean;
var
  ErrCode: Integer;
begin
  Result := True;
  if not DotNetRuntimeInstalled then
  begin
    if MsgBox(CustomMessage('NeedDotNet'), mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', DotNetDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    Result := False;
  end;
end;

#endif

var
  ServiceInstallFailed: Boolean;

// AppMutex prompts for a normal tray exit, including upgrades from 1.x.
procedure StopExisting;
var
  ResultCode: Integer;
begin
  if not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\{#ServiceName}') then
    Exit;
  // 旧版本可能已加固权限（非 SYSTEM 停不了），先把权限设回可停止。安装程序是管理员、有 WRITE_DAC。
  Exec(ExpandConstant('{sys}\sc.exe'),
    'sdset {#ServiceName} D:(A;;CCDCLCSWRPWPDTLOCRRCWDWO;;;SY)(A;;CCDCLCSWRPWPDTLOCRRCWDWOSD;;;BA)(A;;CCLCSWLOCRRC;;;AU)',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  // 等服务真正停下
  Sleep(1500);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldExe: string;
  ResultCode: Integer;
begin
  if CurStep = ssInstall then
    StopExisting;
  // 新文件已就位、服务已重新注册指向新目录后：只处理当前安装目录中的旧服务文件，保留用户的便携目录
  if CurStep = ssPostInstall then
  begin
    WizardForm.StatusLabel.Caption := CustomMessage('Installing');
    if not Exec(ExpandConstant('{app}\{#ServiceExe}'), ExpandConstant('install "{app}\{#AgentExe}"'),
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    begin
      ServiceInstallFailed := True;
      SuppressibleMsgBox(FmtMessage(CustomMessage('InstallFailed'), [ExpandConstant('{commonappdata}\AppLock\service.log')]),
        mbError, MB_OK, IDOK);
      Exit;
    end;
    // 旧版服务 exe 叫 AppLock.Service.exe，新版已改名 SysGuardSvc.exe，服务已重新指向新名，删掉旧的
    OldExe := ExpandConstant('{app}\{#OldServiceExe}');
    if FileExists(OldExe) then
      DeleteFile(OldExe);
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  if ServiceInstallFailed then Result := 10 else Result := 0;
end;

// ---- 卸载 ----
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
  ResultCode: Integer;
begin
  // Only after confirmation, before removing the files. On failure keep the
  // executable and recovery records so the user can fix permissions and retry.
  if CurUninstallStep = usUninstall then
  begin
    UninstallProgressForm.StatusLabel.Caption := CustomMessage('UninstallRestoring');
    if not Exec(ExpandConstant('{app}\{#ServiceExe}'), 'uninstall',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    begin
      SuppressibleMsgBox(FmtMessage(CustomMessage('FoldersRestoreFailed'), [ExpandConstant('{commonappdata}\AppLock\service.log')]),
        mbError, MB_OK, IDOK);
      Abort;
    end;
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{commonappdata}\AppLock');
    if DirExists(DataDir) then
      if SuppressibleMsgBox(CustomMessage('KeepData'), mbConfirmation, MB_YESNO, IDYES) = IDNO then
        DelTree(DataDir, True, True, True);
  end;
end;
