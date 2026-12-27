; Version comes from the published exe (set <Version> in SmartAwake.csproj), so
; the installer can't drift from the app. "2.4.0.0" -> "2.4.0".
#define PublishDir "SmartAwake\bin\Release\net10.0-windows\win-x64\publish"
#define AppExe PublishDir + "\SmartAwake.exe"
#define AppVersion RemoveFileExt(GetVersionNumbersString(AppExe))

[Setup]
; AppId must never change: it's how Setup finds an existing install to upgrade
; in place. "Smart Awake" is the implicit default every earlier release used.
AppId=Smart Awake
AppName=Smart Awake
AppVersion={#AppVersion}
AppPublisher=HoloStack
AppPublisherURL=https://holostack.in
AppUpdatesURL=https://holostack.in/smartawake
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\SmartAwake
DefaultGroupName=Smart Awake
UninstallDisplayIcon={app}\smart-awake-v4.ico
OutputDir=installer_output
OutputBaseFilename=SmartAwake_Setup_{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
WizardStyle=modern
DisableProgramGroupPage=yes
LicenseFile=
SetupIconFile=SmartAwake\Assets\Brand\smart-awake-v4.ico
; Upgrading over a running copy: offer to close it (Restart Manager) instead of
; failing on the locked exe. [Run] below relaunches it, so RM doesn't restart it.
CloseApplications=yes
RestartApplications=no

[Files]
Source: "{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
; WPF's native DLLs sit beside the exe instead of being extracted to %TEMP% (see SmartAwake.csproj).
Source: "{#PublishDir}\*_cor3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "NOTICE"; DestDir: "{app}"; Flags: ignoreversion
; A versioned icon path gives shortcuts a fresh shell-cache identity on upgrade.
Source: "SmartAwake\Assets\Brand\smart-awake-v4.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Smart Awake"; Filename: "{app}\SmartAwake.exe"; IconFilename: "{app}\smart-awake-v4.ico"
Name: "{autodesktop}\Smart Awake"; Filename: "{app}\SmartAwake.exe"; IconFilename: "{app}\smart-awake-v4.ico"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"
; "Start with Windows" is the same HKCU Run value the app's Settings toggle uses (see
; StartupManager.cs), so the two always agree. The task keeps its old name so earlier
; installs keep their remembered choice; [Code] sets the checkbox from the real state.
Name: "startupicon"; Description: "Start with Windows (opens Smart Awake when you sign in)"; GroupDescription: "Startup:"; Flags: unchecked

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SmartAwake"; ValueData: """{app}\SmartAwake.exe"""; Check: StartupWanted
; Checking the box overrides a "Disabled" set in Task Manager's Startup apps.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueType: none; ValueName: "SmartAwake"; Flags: deletevalue; Check: StartupWanted
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "SmartAwake"; Flags: deletevalue; Check: StartupUnwanted

[InstallDelete]
; Installers before 3.0.2 used a Startup-folder shortcut; [Code] carries its state over first.
Type: files; Name: "{userstartup}\Smart Awake.lnk"
; Releases before 3.0.4 extracted native DLLs here for every version; they're installed now.
Type: filesandordirs; Name: "{%TEMP}\.net\SmartAwake"

[Run]
; Not skipifsilent: the in-app updater runs Setup with /SILENT and relies on this
; to reopen Smart Awake once the upgrade finishes.
Filename: "{app}\SmartAwake.exe"; Description: "Launch Smart Awake"; Flags: nowait postinstall

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\SmartAwake"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ApprovedRunKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
  ApprovedFolderKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder';
  StartupValue = 'SmartAwake';
  LegacyShortcut = 'Smart Awake.lnk';

var
  StartupWasOn: Boolean;
  StartupTaskPrepared: Boolean;

{ Task Manager marks a disabled startup entry with an odd first byte. }
function DisabledInTaskManager(const Key, Name: String): Boolean;
var
  Data: AnsiString;
begin
  Result := RegQueryBinaryValue(HKCU, Key, Name, Data) and (Length(Data) > 0) and ((Ord(Data[1]) and 1) = 1);
end;

{ Read before [InstallDelete] removes an old shortcut, so its state can be carried over. }
function InitializeSetup: Boolean;
begin
  StartupWasOn :=
    (RegValueExists(HKCU, RunKey, StartupValue) and not DisabledInTaskManager(ApprovedRunKey, StartupValue)) or
    (FileExists(ExpandConstant('{userstartup}\') + LegacyShortcut) and not DisabledInTaskManager(ApprovedFolderKey, LegacyShortcut));
  Result := True;
end;

{ The checkbox shows what Windows will actually do, so it matches the app's Settings. }
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpSelectTasks) and not StartupTaskPrepared then
  begin
    StartupTaskPrepared := True;
    if StartupWasOn then
      WizardSelectTasks('startupicon')
    else
      WizardSelectTasks('!startupicon');
  end;
end;

{ Silent installs are the in-app updater: keep whatever the user chose (including an
  old shortcut, now written as the Run value). Interactive installs apply the checkbox. }
function StartupWanted: Boolean;
begin
  if WizardSilent then
    Result := StartupWasOn
  else
    Result := WizardIsTaskSelected('startupicon');
end;

function StartupUnwanted: Boolean;
begin
  if WizardSilent then
    Result := not StartupWasOn
  else
    Result := not WizardIsTaskSelected('startupicon');
end;

{ Remove auto-start only when it points at this installation, not at a portable copy. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    if RegQueryStringValue(HKCU, RunKey, StartupValue, Command) and
       (CompareText(Command, '"' + ExpandConstant('{app}\SmartAwake.exe') + '"') = 0) then
    begin
      RegDeleteValue(HKCU, RunKey, StartupValue);
      RegDeleteValue(HKCU, ApprovedRunKey, StartupValue);
    end;
    DeleteFile(ExpandConstant('{userstartup}\') + LegacyShortcut);
  end;
end;
