; PC Heat Monitor installer (Inno Setup 7). Built by tools\build-installer.ps1, which passes the version, name and
; repository URL from Directory.Build.props (the single source of truth) and publishes the app + service first.
;   ISCC /DAppVersion=0.1.0 /DAppName="PC Heat Monitor" /DRepoUrl=https://... /DPublishDir=..\artifacts\publish\bin PcHeatMonitor.iss

#ifndef AppVersion
  #error AppVersion must be passed by tools\build-installer.ps1
#endif
#ifndef AppVersionNumeric
  #error AppVersionNumeric must be passed by tools\build-installer.ps1
#endif
#ifndef PawnIOVersion
  #error PawnIOVersion must be passed by tools\build-installer.ps1 (from Directory.Build.props)
#endif

[Setup]
AppId={{6C1F3B9E-4D52-4C8B-9E0A-3B7D2F1A8C44}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=PC Heat Monitor contributors
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}
; Windows file versions are numbers only: 0.2.0-beta.1 -> 0.2.0.
VersionInfoVersion={#AppVersionNumeric}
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
; Logo (task 08): the setup exe's own icon. Apps & features and the Start menu shortcut use the app exe's icon.
SetupIconFile=..\assets\brand\app.ico
UninstallDisplayIcon={app}\PcHeatMonitor.exe
UninstallDisplayName={#AppName}
CloseApplications=yes
SetupLogging=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
en.PawnIOTask=Install the PawnIO driver {#PawnIOVersion} by namazso, needed for CPU temperatures. Downloads about 3.4 MB from its official GitHub release and checks it.
es.PawnIOTask=Instalar el driver PawnIO {#PawnIOVersion} de namazso, necesario para las temperaturas de la CPU. Descarga unos 3,4 MB de su versión oficial en GitHub y la verifica.
en.PawnIOAlready=The PawnIO driver is already installed, so CPU temperatures can be read.
es.PawnIOAlready=El driver PawnIO ya está instalado, así que se pueden leer las temperaturas de la CPU.
en.PawnIOStatus=Downloading and installing the PawnIO driver...
es.PawnIOStatus=Descargando e instalando el driver PawnIO...
en.PawnIORestart=Restart your PC to see CPU temperatures.
es.PawnIORestart=Reiniciá la PC para ver las temperaturas de la CPU.
en.PawnIOFailed=The PawnIO driver wasn't installed (no internet, or the download didn't match). PC Heat Monitor works without it; install it later with "Install driver" on the dashboard.
es.PawnIOFailed=No se instaló el driver PawnIO (sin internet, o la descarga no coincidía). PC Heat Monitor funciona igual; podés instalarlo después con "Instalar driver" en el panel.
en.RemovePawnIO=Also remove the PawnIO driver?%n%nOther programs (for example fan or hardware monitors) may use it. Choose No to keep it.
es.RemovePawnIO=¿Quitar también el driver PawnIO?%n%nOtros programas (por ejemplo, de ventiladores o monitoreo) pueden usarlo. Elegí No para conservarlo.
en.LaunchApp=Open {#AppName}
es.LaunchApp=Abrir {#AppName}
en.DeleteData=Also delete the temperature history, alerts and settings?%n%nChoose No to keep them for a future install.
es.DeleteData=¿Borrar también el historial de temperaturas, las alertas y la configuración?%n%nElegí No para conservarlos para una futura instalación.

[Tasks]
; Ticked by default; hidden when PawnIO is already installed. The driver is downloaded, never bundled.
Name: "pawnio"; Description: "{cm:PawnIOTask}"; Check: not PawnIOInstalled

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
const
  PawnIOKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO';

var
  PawnIOWasInstalled: Boolean;
  PawnIOResult: Integer;   { -1: not attempted; else the exit code of PcHeatMonitor.exe --install-pawnio }

function PawnIOInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM64, PawnIOKey);
end;

function InitializeSetup: Boolean;
begin
  PawnIOResult := -1;
  PawnIOWasInstalled := PawnIOInstalled;
  if PawnIOWasInstalled then
    Log('PawnIO already installed (registry key HKLM64\' + PawnIOKey + ' exists): checkbox hidden, nothing downloaded.');
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { The app's own helper downloads the pinned setup, checks its SHA-256 and runs it silently. Any failure
    (no internet, hash mismatch, installer error) is reported and never fails our install. }
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('pawnio') then
  begin
    WizardForm.StatusLabel.Caption := CustomMessage('PawnIOStatus');
    if not Exec(ExpandConstant('{app}\PcHeatMonitor.exe'), '--install-pawnio', '', SW_HIDE, ewWaitUntilTerminated, PawnIOResult) then
      PawnIOResult := 22;
    Log(Format('PawnIO helper exit code: %d', [PawnIOResult]));
  end;
end;

function NeedRestart: Boolean;
begin
  Result := PawnIOResult = 3010;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
  begin
    if PawnIOWasInstalled then
      WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + CustomMessage('PawnIOAlready')
    else if PawnIOResult = 3010 then
      WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + CustomMessage('PawnIORestart')
    else if (PawnIOResult <> -1) and (PawnIOResult <> 0) then
      WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + CustomMessage('PawnIOFailed');
  end;
end;

{ Uninstall leaves PawnIO by default (other programs may use it). Interactive: ask, default No.
  Silent: only with /REMOVEPAWNIO. Runs PawnIO's own registered uninstaller, silently. }
procedure RemovePawnIO;
var
  Cmd, Exe, Params: String;
  P, Code: Integer;
begin
  if not RegQueryStringValue(HKLM64, PawnIOKey, 'UninstallString', Cmd) then Exit;
  Cmd := Trim(Cmd);
  if (Length(Cmd) > 0) and (Cmd[1] = '"') then
  begin
    Delete(Cmd, 1, 1);
    P := Pos('"', Cmd);
    Exe := Copy(Cmd, 1, P - 1);
    Params := Trim(Copy(Cmd, P + 1, Length(Cmd)));
  end
  else
  begin
    Exe := Cmd;
    Params := '';
  end;
  Exec(Exe, Trim(Params + ' -silent'), '', SW_HIDE, ewWaitUntilTerminated, Code);
  Log(Format('PawnIO uninstaller exit code: %d', [Code]));
end;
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
  if (CurUninstallStep = usPostUninstall) and PawnIOInstalled then
  begin
    if UninstallSilent then
    begin
      if HasParam('/REMOVEPAWNIO') then RemovePawnIO;
    end
    else if MsgBox(CustomMessage('RemovePawnIO'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      RemovePawnIO;
  end;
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
