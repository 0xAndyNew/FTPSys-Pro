; Script generated for FTPSys Pro Backup Solution
; Requires Inno Setup 6 (free from jrsoftware.org)

#define MyAppName "FTPSys Pro"
#ifndef MyAppVersion
  #define MyAppVersion "1.3.1"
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
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Dirs]
; Restricted strictly to SYSTEM + Administrators (ConfigStore enforces NTFS ACL protection on startup)
Name: "{commonappdata}\FtpSysPro"; Permissions: admins-full
Name: "{commonappdata}\FtpSysPro\logs"; Permissions: admins-full

[Files]
; Core, Service, and Manager output binaries from Release build (exclude debug symbols & XML docs)
Source: "..\src\FtpSysPro.Service\bin\Release\net48\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: replacesameversion recursesubdirs createallsubdirs
Source: "..\src\FtpSysPro.Manager\bin\Release\net48\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: replacesameversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\Gỡ cài đặt {#MyAppName}"; Filename: "{uninstallexe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; Install Windows Service using Service --install
Filename: "{app}\{#MyServiceExeName}"; Parameters: "--install"; Flags: runhidden; StatusMsg: "Đang cài đặt Windows Service..."
; Start Windows Service
Filename: "sc.exe"; Parameters: "start FtpSysProService"; Flags: runhidden; StatusMsg: "Đang khởi động Windows Service..."
; Launch Manager at end of setup (manifest requests requireAdministrator; shellexec avoids Win32 error 740)
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent shellexec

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
// Check .NET Framework 4.8 presence
function IsDotNet48Detected(): Boolean;
var
  Success: Boolean;
  Install: Cardinal;
  Release: Cardinal;
begin
  Success := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Install', Install);
  if Success and (Install = 1) then
  begin
    Success := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release);
    // Release >= 528040 means .NET 4.8 or later
    Result := Success and (Release >= 528040);
  end
  else
    Result := False;
end;

// Check if a process is still running using tasklist
function IsProcessRunning(const ExeName: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  if Exec(ExpandConstant('{cmd}'), '/C tasklist /FI "IMAGENAME eq ' + ExeName + '" /NH | find /I "' + ExeName + '" >nul', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := (ResultCode = 0);
end;

// Stop FtpSysProService and wait up to 20 seconds for the service executable to fully exit
procedure StopServiceAndWait();
var
  ResultCode: Integer;
  Attempts: Integer;
begin
  Exec('sc.exe', 'stop FtpSysProService', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  Attempts := 0;
  while (Attempts < 40) and IsProcessRunning('{#MyServiceExeName}') do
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

function InitializeSetup(): Boolean;
begin
  if not IsDotNet48Detected() then
  begin
    SuppressibleMsgBox(
      'Máy tính của bạn chưa có Microsoft .NET Framework 4.8 trở lên.' + #13#10 +
      'Vui lòng tải và cài đặt .NET Framework 4.8 từ trang chủ Microsoft trước khi cài đặt FTPSys Pro.' + #13#10 + #13#10 +
      'Microsoft .NET Framework 4.8 is required. Please install it before running setup.',
      mbCriticalError, MB_OK, IDOK);
    Result := False;
  end
  else
    Result := True;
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
