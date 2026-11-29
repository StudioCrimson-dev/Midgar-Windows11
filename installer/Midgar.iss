; Midgar installer (Inno Setup 6.3+). Built by .github/workflows/build.yml:
;   ISCC.exe /DAppVersion=2.0.0 /DNumericVersion=2.0.0.0 installer\Midgar.iss
; Installs per-user (no administrator rights needed). Uninstalling never touches your library
; in %LOCALAPPDATA%\Midgar.

#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif
#ifndef NumericVersion
  #define NumericVersion "2.0.0.0"
#endif

[Setup]
AppId={{6C1C2E3A-8F4B-4D7E-9B9A-3F0E5D2C7A41}
AppName=Midgar
AppVersion={#AppVersion}
AppVerName=Midgar {#AppVersion}
AppPublisher=Studio Crimson
AppPublisherURL=https://github.com/StudioCrimson-dev/Midgar-Windows11
VersionInfoVersion={#NumericVersion}
DefaultDirName={localappdata}\Programs\Midgar
DefaultGroupName=Midgar
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\artifacts
OutputBaseFilename=Midgar-Setup-{#AppVersion}-x64
SetupIconFile=..\src\Midgar.App\Assets\Midgar.ico
UninstallDisplayIcon={app}\Midgar.exe
UninstallDisplayName=Midgar
WizardStyle=modern
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Midgar"; Filename: "{app}\Midgar.exe"; Comment: "Write and read your own books"
Name: "{autodesktop}\Midgar"; Filename: "{app}\Midgar.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Midgar.exe"; Description: "{cm:LaunchProgram,Midgar}"; Flags: nowait postinstall skipifsilent
