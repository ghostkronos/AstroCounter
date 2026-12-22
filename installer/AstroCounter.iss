; The setup program, made with Inno Setup 6. release.yml passes the version.
; It installs for one user, so that the app can renew itself later without administrator rights.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{7C1B7E0B-6A53-4C0B-9E0D-3B1D6E5B2A41}
AppName=AstroCounter
AppVersion={#AppVersion}
AppVerName=AstroCounter {#AppVersion}
UninstallDisplayName=AstroCounter
UninstallDisplayIcon={app}\AstroCounter.UI.exe
AppPublisher=AstroCounter Contributors
AppPublisherURL=https://github.com/ghostkronos/AstroCounter
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\AstroCounter
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
LicenseFile=..\LICENSE
SetupIconFile=..\assets\app_icon.ico
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
OutputDir=..\publish
OutputBaseFilename=AstroCounter-Setup-win-x64

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\AstroCounter-portable-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\AstroCounter"; Filename: "{app}\AstroCounter.UI.exe"
Name: "{autodesktop}\AstroCounter"; Filename: "{app}\AstroCounter.UI.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\AstroCounter.UI.exe"; Description: "{cm:LaunchProgram,AstroCounter}"; Flags: nowait postinstall skipifsilent

; Files that came with a later update. The user's photos and map are in %LOCALAPPDATA%\AstroCounter and stay.
[UninstallDelete]
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\.astrocounter-new"
Type: filesandordirs; Name: "{app}\.astrocounter-old"
