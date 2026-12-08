#define AppName "LinkDeck"
#define AppVersion "1.1.1"
#define AppPublisher "LinkDeck"
#define AppURL "https://github.com/joshannn/linkdeck"
#define AppExeName "LinkDeck.App.exe"
#define RepoRoot AddBackslash(SourcePath) + "..\..\"
#define PublishDir RepoRoot + "packaging\windows\publish"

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
SetupIconFile={#RepoRoot}apps\windows\LinkDeck.PC\LinkDeck.App\Resources\tray_connected.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
VersionInfoVersion=1.1.1.0
VersionInfoProductVersion=1.1.1.0
VersionInfoDescription=LinkDeck Windows Installer
VersionInfoProductName=LinkDeck

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: postinstall nowait skipifsilent
