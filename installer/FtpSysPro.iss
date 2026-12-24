; Script generated for FTPSys Pro Backup Solution
; Requires Inno Setup 6 (free from jrsoftware.org)

#define MyAppName "FTPSys Pro"
#ifndef MyAppVersion
  #define MyAppVersion "1.4.10"
#endif
#ifndef PublishDir
  #define PublishDir "..\dist\publish\win-x64"
#endif
#define MyAppPublisher "0xAndyNew"
#define MyAppURL "https://github.com/0xAndyNew/FTPSys-Pro"
#define MyAppExeName "FtpSysPro.Manager.exe"
#define MyServiceExeName "FtpSysPro.Service.exe"

[Setup]
AppId={{D37E74B0-4A92-4C15-998C-8FE8F4F19E92}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=FTPSys_Pro_Setup_v{#MyAppVersion}
SetupIconFile=..\assets\ftpsyspro.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=6.3
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Dirs]
; Shared machine data directory accessible to SYSTEM, Administrators, and local Users (for all-user Manager access)
Name: "{commonappdata}\FtpSysPro"; Permissions: admins-full users-modify
Name: "{commonappdata}\FtpSysPro\logs"; Permissions: admins-full users-modify

[InstallDelete]
; Clean legacy .NET Framework 4.8 configuration files when upgrading from older versions
Type: files; Name: "{app}\FtpSysPro.Manager.exe.config"
Type: files; Name: "{app}\FtpSysPro.Service.exe.config"

[Files]
; Self-contained .NET 8 (win-x64) output containing Core, Service, Manager, and shared .NET 8 runtime
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\Gỡ cài đặt {#MyAppName}"; Filename: "{uninstallexe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; Install Windows Service using Service --install
Filename: "{app}\{#MyServiceExeName}"; Parameters: "--install"; Flags: runhidden; StatusMsg: "Đang cài đặt Windows Service..."
; Start Windows Service
Filename: "sc.exe"; Parameters: "start FtpSysProService"; Flags: runhidden; StatusMsg: "Đang khởi động Windows Service..."
; Launch Manager at end of setup under the logged-in user's desktop session
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; Remove Manager auto-start scheduled tasks if present
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""FTPSys Pro Manager Startup"" /F"; Flags: runhidden; RunOnceId: "DelStartupTask"
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""FtpSysPro Manager Startup"" /F"; Flags: runhidden; RunOnceId: "DelStartupTaskOld"
; Terminate running Manager
Filename: "taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden; RunOnceId: "KillManager"
; Stop and uninstall Windows Service
Filename: "sc.exe"; Parameters: "stop FtpSysProService"; Flags: runhidden; RunOnceId: "StopService"
Filename: "{app}\{#MyServiceExeName}"; Parameters: "--uninstall"; Flags: runhidden; RunOnceId: "UninstallService"
; Fallback delete in case --uninstall failed or binary was damaged
Filename: "sc.exe"; Parameters: "delete FtpSysProService"; Flags: runhidden; RunOnceId: "DeleteServiceFallback"

[UninstallDelete]
Type: files; Name: "{app}\*.InstallLog"
Type: files; Name: "{app}\*.InstallState"

[Code]
// Check if a process is still running using tasklist
function IsProcessRunning(const ExeName: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  if Exec(ExpandConstant('{cmd}'), '/C tasklist /FI "IMAGENAME eq ' + ExeName + '" /NH | find /I "' + ExeName + '" >nul', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := (ResultCode = 0);
end;

// Stop FtpSysProService and wait up to 35 seconds so graceful OnStop (20s job cancel + IPC/log flush) completes cleanly
procedure StopServiceAndWait();
var
  ResultCode: Integer;
  Attempts: Integer;
begin
  Exec('sc.exe', 'stop FtpSysProService', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  Attempts := 0;
  while (Attempts < 70) and IsProcessRunning('{#MyServiceExeName}') do
  begin
    Sleep(500);
    Attempts := Attempts + 1;
  end;

  if IsProcessRunning('{#MyServiceExeName}') then
  begin
    Exec('taskkill.exe', '/F /IM {#MyServiceExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(500);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // Terminate running Manager instance first so binaries and mutex are freed
  Exec('taskkill.exe', '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  // Stop existing Windows Service and wait until the process has fully exited
  StopServiceAndWait();
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Ensure processes are fully stopped before Inno Setup removes files
    Exec('taskkill.exe', '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    StopServiceAndWait();
    // Clean legacy HKCU Run registry entry if present
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'FTPSys Pro Manager');
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    if SuppressibleMsgBox(
         'Bạn có muốn xoá toàn bộ dữ liệu cấu hình và lịch sử sao lưu trong ' + ExpandConstant('{commonappdata}\FtpSysPro') + ' không?' + #13#10 +
         'Do you want to delete all configuration and backup history data in ' + ExpandConstant('{commonappdata}\FtpSysPro') + '?',
         mbConfirmation, MB_YESNO, IDNO) = IDYES then
    begin
      DelTree(ExpandConstant('{commonappdata}\FtpSysPro'), True, True, True);
    end;
  end;
end;
