#define AppName "LinkDeck"
#define AppVersion "1.10"
#define AppPublisher "LinkDeck"
#define AppURL "https://github.com/joshannn/linkdeck"
#define AppExeName "LinkDeck.App.exe"
#define RepoRoot AddBackslash(SourcePath) + "..\..\"
#ifndef BuildId
  #error Use build-installer.ps1 to select a fresh publish directory
#endif
#define PublishDir RepoRoot + "packaging\windows\build-output-" + BuildId

[Setup]
AppId={{B5E65DF5-7C4C-4A45-927E-7BE4C2D638AB}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#RepoRoot}distribution\releases
OutputBaseFilename=LinkDeck-Setup-{#AppVersion}
SetupIconFile={#RepoRoot}apps\windows\LinkDeck.PC\LinkDeck.App\Resources\linkdeck.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
VersionInfoVersion=1.10.0.0
VersionInfoProductVersion=1.10.0.0
VersionInfoDescription=LinkDeck Windows Installer
VersionInfoProductName=LinkDeck

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "windowsnotifications"; Description: "Enable Windows alerts on Android (UAC trust for LinkDeck's self-signed publisher)"; GroupDescription: "Optional features:"; Flags: checkedonce

[Files]
Source: "{#RepoRoot}apps\windows\LinkDeck.PC\LinkDeck.App\Resources\linkdeck.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\linkdeck.ico"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\linkdeck.ico"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\unregister-sparse.ps1"" -PackageName ""LinkDeck.DesktopHost"" -CertificatePath ""{app}\LinkDeck.Publisher.cer"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveLinkDeckIdentity"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  PowerShellPath: String;
  Arguments: String;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('windowsnotifications') then
  begin
    PowerShellPath := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
    Arguments := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\register-sparse.ps1') +
      '" -MsixPath "' + ExpandConstant('{app}\LinkDeck.Identity.msix') +
      '" -ExternalLocation "' + ExpandConstant('{app}') +
      '" -CertificatePath "' + ExpandConstant('{app}\LinkDeck.Publisher.cer') + '"';
    Log('Running notification identity registration with PowerShell: ' + PowerShellPath);
    if not Exec(PowerShellPath, Arguments, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      RaiseException('LinkDeck could not start the Windows notification identity registration script.');
    Log('Notification identity registration PowerShell exit code: ' + IntToStr(ResultCode));
    if ResultCode <> 0 then
      RaiseException('LinkDeck notification setup did not complete. Re-run the installer and approve the publisher trust prompt, or leave the optional task unchecked.');
  end;
end;
