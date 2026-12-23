; Inno Setup script for Forza Leaderboard. Build with installer\build.ps1 (publishes first).
; Per-user install, no admin rights: %LOCALAPPDATA%\Programs\Forza Leaderboard.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppName "Forza Leaderboard"
#define AppExe  "ForzaLeaderBoard.exe"
#define HowTo   "How to use Forza Leaderboard.txt"

[Setup]
; Never change AppId: it is how upgrades and the uninstaller find this app.
AppId={{F0B093D5-D022-4B8B-BF7D-5F082C0406B2}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\ForzaLeaderBoard.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir=Output
OutputBaseFilename=ForzaLeaderBoard-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Must be accepted before installing.
LicenseFile=..\docs\DISCLAIMER.txt
; Shown as a page after the files are installed.
InfoAfterFile=..\docs\HowTo.txt
; Close a running leaderboard (Restart Manager) so the exe can be replaced or removed.
CloseApplications=force
RestartApplications=no

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\HowTo.txt"; DestDir: "{app}"; DestName: "{#HowTo}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\docs\DISCLAIMER.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; With a single Start menu entry there's no folder; with the how-to there are two, so group them.
Name: "{autoprograms}\{#AppName}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\{#AppName}\How to use {#AppName}"; Filename: "{app}\{#HowTo}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[InstallDelete]
; Version 1.0.0 put the shortcut directly in Programs; it now lives in the folder above.
Type: files; Name: "{autoprograms}\{#AppName}.lnk"

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#HowTo}"; Description: "Open the how-to guide"; Flags: nowait postinstall skipifsilent shellexec unchecked

[Messages]
FinishedLabel=Setup has installed [name] on your computer.%n%nUsing auto start with Forza in Steam? Open Settings in the leaderboard and click Copy under "Auto start with Forza" again, then paste it into Steam's Launch Options: the program's location may have changed.

[Code]
const
  DataDirName = 'ForzaLeaderBoard';

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
begin
  if (CurUninstallStep <> usPostUninstall) or UninstallSilent then
    Exit;

  MsgBox('If you added the leaderboard to Forza Motorsport''s Steam Launch Options, clear that field now ' +
         '(Steam > Forza Motorsport > Properties > General > Launch Options). ' +
         'Otherwise Steam can''t start the game.', mbInformation, MB_OK);

  DataDir := ExpandConstant('{localappdata}\') + DataDirName;
  if DirExists(DataDir) and
     (MsgBox('Also delete your lap times and settings?' + #13#10 + DataDir + #13#10#13#10 +
             'Choose No to keep them for a later reinstall.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
    DelTree(DataDir, True, True, True);
end;
