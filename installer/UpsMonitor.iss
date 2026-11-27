; Program de instalare UPS Monitor (Inno Setup 6).
; Se construiește cu scripts\build-installer.ps1, care publică întâi aplicația în dist\app.
;
; Ce face:
;  - copiază aplicația (autonomă: nu are nevoie de .NET instalat) în Program Files\UPS Monitor;
;  - instalează și pornește serviciul Windows „UPS Monitor” (pornire automată, repornire la eroare);
;  - pornește iconița de lângă ceas la deschiderea sesiunii, pentru toți utilizatorii;
;  - creează scurtături în meniul Start (și opțional pe desktop) și intrarea de dezinstalare din Setări → Aplicații;
;  - NU instalează drivere: UPS-urile se citesc prin driverul HID inclus în Windows.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppName "UPS Monitor"
#define ServiceName "UpsMonitor"
#define TrayExe "UpsMonitor.exe"
#define ServiceExe "UpsMonitor.Service.exe"
#define Root ".."

[Setup]
AppId={{6C1F4B7E-3A2D-4E8B-9F51-2B7D0C4A9E13}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL=https://www.tedelectric.eu
AppSupportURL=https://www.tedelectric.eu
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Instalare {#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#Root}\dist
OutputBaseFilename=UpsMonitor-Instalare-{#AppVersion}
SetupIconFile={#Root}\src\UpsMonitor.Tray\app.ico
UninstallDisplayIcon={app}\{#TrayExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardSizePercent=110
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
RestartApplications=no
SetupLogging=yes
ShowLanguageDialog=no

[Languages]
Name: "ro"; MessagesFile: "compiler:Default.isl,Romanian.isl"

[CustomMessages]
ro.TaskStartTray=Pornește iconița UPS Monitor la deschiderea sesiunii (recomandat)
ro.TaskGroupStart=Pornire automată:
ro.TaskDesktop=Creează o scurtătură pe desktop
ro.StartNow=Deschide UPS Monitor acum
ro.Docs=Documentație
ro.DataFolder=Date și jurnale UPS Monitor
ro.VendorFound=Pe acest calculator rulează și programul upsSmartView (serviciul „upsSmartServer”).%n%nDouă programe care citesc același UPS în același timp primesc date greșite. Recomandăm dezactivarea serviciului upsSmartServer (programul rămâne instalat și poate fi reactivat oricând din Servicii).%n%nDezactivez acum upsSmartServer?
ro.VendorKept=upsSmartServer rămâne activ. Dacă citește același UPS, datele din UPS Monitor pot fi greșite până când îl oprești.
ro.RemoveData=Ștergi și setările și jurnalele UPS Monitor (folderul %1)?%n%nAlege Nu dacă vei reinstala programul și vrei să le păstrezi.

[Tasks]
Name: "starttray"; Description: "{cm:TaskStartTray}"; GroupDescription: "{cm:TaskGroupStart}"
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#Root}\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Root}\dist\docs\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "{#Root}\README.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Dirs]
Name: "{commonappdata}\UpsMonitor"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#TrayExe}"; WorkingDir: "{app}"
Name: "{group}\{cm:Docs}"; Filename: "{app}\docs"
Name: "{group}\{cm:DataFolder}"; Filename: "{commonappdata}\UpsMonitor"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#TrayExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
; iconița de lângă ceas pornește minimizată la deschiderea sesiunii, pentru toți utilizatorii
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "UpsMonitor"; \
  ValueData: """{app}\{#TrayExe}"" --minimized"; Flags: uninsdeletevalue; Tasks: starttray

[Run]
Filename: "{app}\{#TrayExe}"; Description: "{cm:StartNow}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
const
  SvcKey = 'SYSTEM\CurrentControlSet\Services\';

function Sc(const Params: String): Integer;
var
  Code: Integer;
begin
  if not Exec(ExpandConstant('{sys}\sc.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Code := -1;
  Result := Code;
end;

procedure Run(const FileName, Params: String);
var
  Code: Integer;
begin
  Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function ServiceExists(const Name: String): Boolean;
begin
  Result := RegKeyExists(HKLM, SvcKey + Name);
end;

{ Stops the service and every UPS Monitor window/tray process, so files can be replaced or removed. }
procedure StopUpsMonitor();
begin
  if ServiceExists('{#ServiceName}') then
  begin
    Sc('stop {#ServiceName}');
    Sleep(2500);
  end;
  Run(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#TrayExe}');
  Run(ExpandConstant('{sys}\taskkill.exe'), '/F /IM upsmon.exe');
  Run(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#ServiceExe}');
end;

{ upsSmartView (vendor software) reads the same UPS: offer to disable its service (with the user's consent). }
procedure CheckVendorSoftware();
var
  StartType: Cardinal;
begin
  if not ServiceExists('upsSmartServer') then Exit;
  if RegQueryDWordValue(HKLM, SvcKey + 'upsSmartServer', 'Start', StartType) and (StartType = 4) then Exit;   { already disabled }
  if WizardSilent() then Exit;
  if MsgBox(CustomMessage('VendorFound'), mbConfirmation, MB_YESNO or MB_DEFBUTTON1) = IDYES then
  begin
    Sc('config upsSmartServer start= disabled');
    Sc('stop upsSmartServer');
    Run(ExpandConstant('{sys}\taskkill.exe'), '/F /IM upsSmartView.exe');
    Run(ExpandConstant('{sys}\taskkill.exe'), '/F /IM upsSmartServer.exe');
  end
  else
    MsgBox(CustomMessage('VendorKept'), mbInformation, MB_OK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopUpsMonitor();
  CheckVendorSoftware();
  Result := '';
end;

{ Keeps the settings of a PC where UPS Monitor already ran without the service (per-UPS names, shutdown policy),
  but always with the REAL shutdown: a test mode ("dryRun": true) left over from trials is switched off. }
procedure MigrateUserSettings();
var
  Source, Target: String;
  Text, Rest: AnsiString;
  P, Q: Integer;
begin
  Target := ExpandConstant('{commonappdata}\UpsMonitor\settings.json');
  Source := ExpandConstant('{localappdata}\UpsMonitor\settings.json');
  if (not FileExists(Target)) and FileExists(Source) then
    if LoadStringFromFile(Source, Text) then
    begin
      { byte-level edit (the file is UTF-8): the value after "dryRun" becomes false }
      P := Pos('"dryRun"', Text);
      if P > 0 then
      begin
        Rest := Copy(Text, P, 20);
        Q := Pos('true', Rest);
        if Q > 0 then
        begin
          Delete(Text, P + Q - 1, 4);
          Insert('false', Text, P + Q - 1);
        end;
      end;
      SaveStringToFile(Target, Text, False);
    end;
end;

procedure InstallService();
var
  Exe: String;
begin
  Exe := ExpandConstant('{app}\{#ServiceExe}');
  if ServiceExists('{#ServiceName}') then
    Sc('config {#ServiceName} binPath= "\"' + Exe + '\"" start= auto')
  else
    Sc('create {#ServiceName} binPath= "\"' + Exe + '\"" start= auto DisplayName= "UPS Monitor"');
  Sc('description {#ServiceName} "Monitorizează UPS-urile conectate prin USB și oprește calculatorul în siguranță la căderea curentului."');
  Sc('failure {#ServiceName} reset= 86400 actions= restart/5000/restart/5000/restart/30000');
  Sc('start {#ServiceName}');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    MigrateUserSettings();
    InstallService();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopUpsMonitor();
    if ServiceExists('{#ServiceName}') then
    begin
      Sc('delete {#ServiceName}');
      Sleep(1000);
    end;
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{commonappdata}\UpsMonitor');
    if DirExists(DataDir) and (not UninstallSilent()) then
      if MsgBox(FmtMessage(CustomMessage('RemoveData'), [DataDir]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
