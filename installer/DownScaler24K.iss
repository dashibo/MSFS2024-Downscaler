; Inno Setup script for DownScaler24K (per-user install, no administrator rights needed).
; Built by tools\Build-Release.ps1 and by the GitHub release workflow:
;   ISCC /DAppVersion=1.3.0 /DSourceDir=<folder with DownScaler24K.exe> /DOutputDir=<folder> installer\DownScaler24K.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "DownScaler24K"
#define AppExe "DownScaler24K.exe"
#define AppUrl "https://github.com/dashibo/MSFS2024-Downscaler"

[Setup]
; AppId must never change: Windows finds the installed copy by it, and the app looks its uninstall entry up
; under this id (Updater.UninstallKey) to keep the shown version right after a self-update.
AppId={{6B1E0C52-7C0F-4D0A-9E7B-24D0A5C1E2F4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
UninstallDisplayName={#AppName}
AppPublisher=kobiwaldi
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}

; Per user: the folder is writable without administrator rights, so the app can update itself there.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
UsePreviousAppDir=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-Setup-{#AppVersion}
SetupIconFile=..\src\DownScaler24K.App\Assets\DownScaler24K.ico
UninstallDisplayIcon={app}\{#AppExe}
WizardStyle=modern
; The EXE is already compressed (single file with compression); a light setting keeps the build fast.
Compression=lzma2/normal
SolidCompression=yes

; An open DownScaler24K is closed before its file is replaced.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\readme.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Left-overs of a self-update. Settings (%AppData%\DownScaler24K) and backups are deliberately kept.
Type: files; Name: "{app}\{#AppExe}.old"
Type: files; Name: "{app}\*.download"
