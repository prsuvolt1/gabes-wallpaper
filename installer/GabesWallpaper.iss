; Built by build.ps1, which passes in Version, AppFiles and WebView2Setup.

#define AppName "Gabe's Wallpaper"
; for strings in [Code], where the apostrophe has to be doubled
#define AppNameCode StringChange(AppName, "'", "''")
#define AppExe "GabesWallpaper.exe"
#define AppGuid "{AB3D667C-19B8-4BF6-A7E5-D663A48A108B}"

[Setup]
AppId={{#AppGuid}
AppName={#AppName}
AppVersion={#Version}
AppVerName={#AppName} {#Version}
AppPublisher=Gabe
VersionInfoVersion={#Version}
DefaultDirName={autopf}\{#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DisableWelcomePage=no
DisableProgramGroupPage=yes
CloseApplications=no
WizardStyle=modern dynamic
WizardImageFile=..\assets\wizard-*.png
WizardSmallImageFile=..\assets\wizard-small-*.png
WizardImageFileDynamicDark=..\assets\wizard-*.png
WizardSmallImageFileDynamicDark=..\assets\wizard-small-*.png
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputBaseFilename=GabesWallpaper-Setup-{#Version}
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
; Only asked the first time, so an upgrade doesn't undo what was changed since.
Name: "desktopicon"; Description: "Add a desktop shortcut"; Flags: unchecked; Check: not IsUpgrade
Name: "startup"; Description: "Start with Windows"; Flags: unchecked; Check: not IsUpgrade

[Files]
Source: "{#AppFiles}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "{#WebView2Setup}"; DestDir: "{tmp}"; DestName: "WebView2Setup.exe"; Flags: deleteafterinstall; Check: not HasWebView2

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Same value as Autostart.cs
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"" --background"; Tasks: startup

[Run]
Filename: "{tmp}\WebView2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 (needed for web page wallpapers)..."; Check: not HasWebView2
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  StartupApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
  WebView2Client = '\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function IsUpgrade: Boolean;
begin
  Result := RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppGuid}_is1');
end;

function HasVersion(RootKey: Integer; Key: String): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(RootKey, Key + WebView2Client, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0');
end;

function HasWebView2: Boolean;
begin
  Result := HasVersion(HKLM32, 'SOFTWARE') or HasVersion(HKCU, 'Software');
end;

{ The app puts the normal wallpaper back before it exits. }
function QuitApp: Boolean;
var
  Code: Integer;
  Exe: String;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  Result := not FileExists(Exe) or (Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not QuitApp then
    Result := '{#AppNameCode} is still running and didn''t close. Quit it from its tray icon, then try again.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and not HasWebView2 then
    SuppressibleMsgBox('Microsoft Edge WebView2 couldn''t be installed, probably because there''s no internet connection.' + #13#10#13#10 +
      'Everything except web page wallpapers will work. Run this setup again later to add it.', mbInformation, MB_OK, IDOK);
end;

function KeepLibrary: Boolean;
begin
  Result := SuppressibleTaskDialogMsgBox('Keep your imported wallpapers?',
    'They stay on this PC and will be there if you install {#AppNameCode} again. The original files you imported aren''t touched either way.',
    mbConfirmation, MB_YESNO, ['Keep them', 'Delete them'], 0, IDYES) <> IDNO;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
  Code: Integer;
begin
  Data := ExpandConstant('{localappdata}\GabesWallpaper');
  if CurUninstallStep = usUninstall then
  begin
    if not QuitApp then
      Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
    RegDeleteValue(HKCU, RunKey, '{#AppNameCode}');
    RegDeleteValue(HKCU, StartupApprovedKey, '{#AppNameCode}');
  end
  else if (CurUninstallStep = usPostUninstall) and DirExists(Data) then
  begin
    if DirExists(Data + '\Library') and KeepLibrary then
    begin
      DelTree(Data + '\Cache', True, True, True);
      DelTree(Data + '\Logs', True, True, True);
    end
    else
      DelTree(Data, True, True, True);
  end;
end;
