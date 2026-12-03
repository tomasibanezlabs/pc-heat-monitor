; PC Heat Monitor installer (Inno Setup 7). Built by tools\build-installer.ps1, which passes the version, name and
; repository URL from Directory.Build.props (the single source of truth) and publishes the app + service first.
;   ISCC /DAppVersion=0.1.0 /DAppName="PC Heat Monitor" /DRepoUrl=https://... /DPublishDir=..\artifacts\publish\bin PcHeatMonitor.iss

#ifndef AppVersion
  #error AppVersion must be passed by tools\build-installer.ps1
#endif

[Setup]
AppId={{6C1F3B9E-4D52-4C8B-9E0A-3B7D2F1A8C44}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=PC Heat Monitor contributors
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\PcHeatMonitor
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts\installer
OutputBaseFilename=PC-Heat-Monitor-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\PcHeatMonitor.exe
UninstallDisplayName={#AppName}
CloseApplications=yes
SetupLogging=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
en.LaunchApp=Open {#AppName}
es.LaunchApp=Abrir {#AppName}
en.DeleteData=Also delete the temperature history, alerts and settings?%n%nChoose No to keep them for a future install.
es.DeleteData=¿Borrar también el historial de temperaturas, las alertas y la configuración?%n%nElegí No para conservarlos para una futura instalación.

[Dirs]
; Hand-over folder for the setup user's SID: writable by users only during installation, deleted right after.
Name: "{commonappdata}\PcHeatMonitor\setup"; Permissions: users-modify

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD_PARTY.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\PcHeatMonitor.exe"

[Run]
; 1. As the user who started setup (even if an administrator's password was typed at the UAC prompt):
;    record that user's SID, the only account (besides SYSTEM) allowed to read the sensors.
Filename: "{app}\PcHeatMonitor.Service.exe"; Parameters: "--write-user-sid ""{commonappdata}\PcHeatMonitor\setup\user.sid"""; Flags: runasoriginaluser runhidden waituntilterminated; StatusMsg: "Configuring..."
; 2. Elevated: data folder + ACL, service.json, register and start the service (LocalSystem, automatic).
Filename: "{app}\PcHeatMonitor.Service.exe"; Parameters: "--install-service ""{commonappdata}\PcHeatMonitor\setup\user.sid"""; Flags: runhidden waituntilterminated; StatusMsg: "Starting the sensor service..."
; 3. Open the app as that user (it registers start-with-Windows for itself, without UAC).
Filename: "{app}\PcHeatMonitor.exe"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM PcHeatMonitor.exe /F"; Flags: runhidden waituntilterminated; RunOnceId: "StopApp"
Filename: "{app}\PcHeatMonitor.exe"; Parameters: "--uninstall-cleanup"; Flags: runhidden waituntilterminated; RunOnceId: "CleanupApp"
Filename: "{app}\PcHeatMonitor.Service.exe"; Parameters: "--uninstall-service"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  { Upgrades: files in use by the running service/app can't be replaced. }
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop PcHeatMonitor', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM PcHeatMonitor.exe /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(1500);
  Result := '';
end;

function HasParam(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DeleteData: Boolean;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    { Silent uninstall keeps data unless /DELETEDATA is given; interactive uninstall asks. }
    if UninstallSilent then
      DeleteData := HasParam('/DELETEDATA')
    else
      DeleteData := MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO) = IDYES;
    if DeleteData then
    begin
      DelTree(ExpandConstant('{commonappdata}\PcHeatMonitor'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\PcHeatMonitor'), True, True, True);
    end;
  end;
end;
