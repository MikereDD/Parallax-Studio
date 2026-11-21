; Parallax Studio installer (Inno Setup 6.4+).
; Compiled only by packaging\New-Installer.ps1 from a verified public stage. Do not point
; PublishDir at development bin\ output: it may contain locally staged MakeMKV/LibMMBD files.

#ifndef MyAppVersion
  #error MyAppVersion must be supplied by New-Installer.ps1
#endif
#ifndef MyFileVersion
  #error MyFileVersion must be supplied by New-Installer.ps1
#endif
#ifndef PublishDir
  #error PublishDir must be supplied by New-Installer.ps1
#endif
#ifndef IconFile
  #error IconFile must be supplied by New-Installer.ps1
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif
#ifndef Architecture
  #define Architecture "win-x64"
#endif

#define MyAppName "Parallax Studio"
#define MyAppPublisher "Typezer∅"
#define MyAppExeName "ParallaxStudio.App.exe"
#define MyAppURL "https://github.com/MikereDD/Parallax-Studio"

[Setup]
AppId={{4236F3B4-7D6C-45E1-9192-B0176B4B8667}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
; Per-user installation without administrator rights, matching the Cadence Studio convention.
DefaultDirName={localappdata}\Programs\Parallax Studio
DefaultGroupName=Parallax Studio
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=ParallaxStudio-{#MyAppVersion}-{#Architecture}-Setup
SetupIconFile={#IconFile}
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
WizardStyle=modern dark
CloseApplications=yes
RestartApplications=no
ChangesAssociations=no
VersionInfoVersion={#MyFileVersion}
VersionInfoProductVersion={#MyFileVersion}
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} installer

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
; The verified stage carries three byte-identical copies of the pinned libmpv (app, DVD host,
; DVD probe). The gate proves they match the pinned SHA-256, so Setup stores one copy and
; installs it to all three locations.
Source: "{#PublishDir}\*"; Excludes: "libmpv-2.dll"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PublishDir}\libmpv-2.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\libmpv-2.dll"; DestDir: "{app}\dvd-host"; Flags: ignoreversion
Source: "{#PublishDir}\libmpv-2.dll"; DestDir: "{app}\dvd-probe"; Flags: ignoreversion

[Icons]
Name: "{group}\Parallax Studio"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Release Notes"; Filename: "{app}\RELEASE-NOTES.md"
Name: "{autodesktop}\Parallax Studio"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch Parallax Studio"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Intentionally do not remove %LOCALAPPDATA%\ParallaxStudio.
; Settings, resume positions, artwork/metadata cache and logs survive upgrades and uninstall.
Type: filesandordirs; Name: "{app}"
