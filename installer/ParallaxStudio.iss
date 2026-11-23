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
#ifndef StageDirsInclude
  #error StageDirsInclude must be supplied by New-Installer.ps1
#endif

#define MyAppName "Parallax Studio"
#define MyAppPublisher "Typezer∅"
#define MyAppExeName "ParallaxStudio.App.exe"
#define MyAppURL "https://github.com/MikereDD/Parallax-Studio"
; User data folder under %LOCALAPPDATA%. Never installed into, never removed by uninstall.
#define MyProfileDirName "ParallaxStudio"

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
; Replace, rather than append to, an existing uninstall log of this application in the same
; folder (independent review PX-A01-U1). Installers built before 5f74133 recorded a recursive
; "{app}" deletion in that log; with the default append mode an in-place upgrade kept it, and a
; later uninstall still deleted unrelated files. Every Parallax installer installs the complete
; payload, so the new log records everything this version owns.
UninstallLogMode=overwrite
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

; Installer-owned folders ("{app}" and every payload folder), generated from the verified stage.
; Each is removed at uninstall only when empty, even if an earlier version created it (PX-A01-U1).
#include StageDirsInclude

[Icons]
Name: "{group}\Parallax Studio"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Release Notes"; Filename: "{app}\RELEASE-NOTES.md"
Name: "{autodesktop}\Parallax Studio"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch Parallax Studio"; Flags: nowait postinstall skipifsilent

; Uninstall removes only what Setup recorded in its uninstall log: the installed files, the
; folders Setup created, and those folders once they are empty. There is intentionally no
; [UninstallDelete] section. A recursive "{app}" delete would also remove unrelated files
; in a custom or shared destination (independent review finding PX-A01). Parallax Studio
; never writes into its installation folder at run time, so the log covers everything it owns.
; %LOCALAPPDATA%\ParallaxStudio (settings, resume positions, artwork/metadata cache, logs)
; survives upgrades and uninstall.

[Code]
function PxNormalizedDir(const Path: String): String;
begin
  Result := Lowercase(AddBackslash(ExpandFileName(Path)));
end;

function PxProfileDir(): String;
begin
  Result := ExpandConstant('{localappdata}\{#MyProfileDirName}');
end;

{ True when the destination is the user-data folder, inside it, or one of its parents. }
function PxDestinationOverlapsProfile(const Destination: String): Boolean;
var
  Dest, Profile: String;
begin
  Dest := PxNormalizedDir(Destination);
  Profile := PxNormalizedDir(PxProfileDir());
  Result := (Pos(Profile, Dest) = 1) or (Pos(Dest, Profile) = 1);
end;

function PxOverlapMessage(const Destination: String): String;
begin
  Result := 'Parallax Studio cannot be installed into' + #13#10 + Destination + #13#10#13#10 +
    'That folder overlaps the Parallax Studio user-data folder' + #13#10 + PxProfileDir() + #13#10#13#10 +
    'Choose a separate folder, such as ' + ExpandConstant('{localappdata}\Programs\{#MyAppName}') + '.';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and PxDestinationOverlapsProfile(WizardDirValue()) then
  begin
    { Suppressible: a silent install with /SUPPRESSMSGBOXES must refuse, not wait for a click. }
    SuppressibleMsgBox(PxOverlapMessage(WizardDirValue()), mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

{ Also covers silent installs and /DIR=, which skip the directory page. Nothing has been
  installed or registered yet when this runs. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if PxDestinationOverlapsProfile(ExpandConstant('{app}')) then
    Result := PxOverlapMessage(ExpandConstant('{app}'));
end;
