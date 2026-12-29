; LauncherX installer (Inno Setup 6.3+).
; Built per architecture by .github/workflows/release.yml:
;   ISCC.exe /DAppArch=x64 /DAppVersion=4.0.0 /DPublishDir=<abs publish dir>
;            /DArchAllowed=x64compatible /DArchMode=x64compatible Setup\LauncherX.iss
; Output: ..\dist\LauncherX_<version>_<arch>_Setup.exe
; Same asset naming as the upstream releases (LauncherX_<ver>_x86|x64|arm64_Setup.exe).

#ifndef AppArch
  #define AppArch "x64"
#endif
#ifndef AppVersion
  #define AppVersion "4.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\" + AppArch
#endif
#ifndef ArchAllowed
  #define ArchAllowed "x64compatible"
#endif
#ifndef ArchMode
  #define ArchMode "x64compatible"
#endif

#define AppName "LauncherX"
#define AppPublisher "ClickPhase"
#define AppExeName "LauncherX.exe"
; One AppId for every architecture so installing another arch upgrades the same entry.
#define AppId "{{7C3B6F0E-9A5B-4D2E-B8A1-3F5D2C9E4A10}"

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppSupportURL=https://github.com/Apollo199999999/LauncherX
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=LauncherX_{#AppVersion}_{#AppArch}_Setup
SetupIconFile=..\LauncherXWinUI\Resources\icon.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed={#ArchAllowed}
#if Len(ArchMode) > 0
ArchitecturesInstallIn64BitMode={#ArchMode}
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
