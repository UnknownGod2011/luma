; Luma per-user installer (Inno Setup 6). Built by scripts\build-release.ps1.
; Adapted from keyboard.wtf's installer\keyboard-wtf.iss (see installer\reference).
; The installer is not code-signed; Windows SmartScreen may warn on first download.

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#define MyAppName "Luma"
#define MyAppPublisher "Tanush Shah"
#define MyAppExeName "Luma.exe"
#define MyAppUrl "https://github.com/UnknownGod2011/luma"

[Setup]
AppId={{2D6826C2-111F-4D63-872D-82E79DD3F4F3}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}/issues
DefaultDirName={localappdata}\Programs\Luma
DefaultGroupName=Luma
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist\installer
OutputBaseFilename=Luma-Setup-{#MyAppVersion}-x64
SetupIconFile=..\src\Luma\Assets\luma.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
VersionInfoVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoDescription=Luma desktop companion installer
VersionInfoCompany={#MyAppPublisher}
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "..\dist\publish\Luma-win-x64\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Luma"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Comment: "Your desktop companion, with a little soul."
Name: "{userdesktop}\Luma"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Open Luma and start setup"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Ask a running Luma to quit (it ends its own Kiro jobs and voice session) before files are removed.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--quit"; Flags: runhidden waituntilterminated; RunOnceId: "QuitLuma"

[Code]
procedure StopRunningLuma();
var
  ResultCode: Integer;
  Exe: String;
begin
  Exe := ExpandConstant('{app}\{#MyAppExeName}');
  if FileExists(Exe) then
  begin
    Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1500);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  // Upgrades: let the old Luma save its state and stop before files are replaced.
  StopRunningLuma();
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Luma writes these itself (start at login, browser helper registration).
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Luma');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Google\Chrome\NativeMessagingHosts\dev.luma.browser');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Edge\NativeMessagingHosts\dev.luma.browser');
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\Luma');
    if DirExists(DataDir) and not UninstallSilent() then
    begin
      if MsgBox('Also remove your Luma settings, focus history and saved API keys from this PC?' + #13#10 + #13#10 +
                'Choose No to keep them for a future install.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
