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
; Files that 1.0-dev.5.6 to 1.0-dev.5.12 installed and later versions do not: libmpv and its
; license texts (Copyright, GPL and LGPL, each as packaged by 5.6 and by 5.12).
#define LegacyEngineSha256 "9197a10dd712a15d652ccb2e915f47e377605599bc9faa9a137bb8a1ef2bb6c4"
#define LegacyLicenseSha256 "bfe9ee4cceabcb8ecbfadf208d04156f73d801e6a57369a5606bb8341e204a23|a09691405e4c9c294f02122d28de355b8c360be4b84accefb8a443e99d1d648c|edaef632cbb643e4e7a221717a6c441a4c1a7c918e6e4d56debc3d8739b233f6|498d32907f132c2cd7d3ae269f304aed87156293f63e724b83d9f62ed787d55a|72b672113d642cbb8ef5dcc76938db801983c56e50b1400ab930f1a64d6dc8d9|13f4287cd5be7913cf1d39434b6e9fe779be1e56744f6d8f9a5a0121d62f7f17"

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

; libmpv is supplied by the user since 1.0-dev.5.13. An upgrade removes the copies of earlier
; versions, but only a file that the previous Setup recorded as its own AND that still has the
; bytes it installed. A file the user added or replaced fails one of the two and stays.
[InstallDelete]
Type: files; Name: "{app}\libmpv-2.dll"; Check: PxIsOwnedLegacyFile('libmpv-2.dll')
Type: files; Name: "{app}\dvd-host\libmpv-2.dll"; Check: PxIsOwnedLegacyFile('dvd-host\libmpv-2.dll')
Type: files; Name: "{app}\dvd-probe\libmpv-2.dll"; Check: PxIsOwnedLegacyFile('dvd-probe\libmpv-2.dll')
Type: files; Name: "{app}\licenses\mpv\Copyright.txt"; Check: PxIsOwnedLegacyFile('licenses\mpv\Copyright.txt')
Type: files; Name: "{app}\licenses\mpv\LICENSE.GPL.txt"; Check: PxIsOwnedLegacyFile('licenses\mpv\LICENSE.GPL.txt')
Type: files; Name: "{app}\licenses\mpv\LICENSE.LGPL.txt"; Check: PxIsOwnedLegacyFile('licenses\mpv\LICENSE.LGPL.txt')
Type: dirifempty; Name: "{app}\licenses\mpv"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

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

var
  { Files under the destination that the previous Setup recorded, as '|name|name|'. }
  PxRecordedLegacyFiles: String;

{ The undo data of an uninstall log, or '' when anything differs from the known format. After a
  448-byte file header, Setup writes the data in blocks of at most 4096 bytes. Each block follows
  12 bytes: size, inverted size and checksum. Blocks end anywhere, also within a recorded path,
  so a path can only be found after the blocks are joined (PX-515 F-515-01). }
function PxUndoData(const Raw: AnsiString): AnsiString;
var
  P, Size, Count, I: Integer;
  Valid: Boolean;
begin
  Result := '';
  if Length(Raw) <= 448 then Exit;
  if Copy(Raw, 1, 28) <> 'Inno Setup Uninstall Log (b)' then Exit;
  SetLength(Result, Length(Raw) - 448);
  Count := 0;
  P := 449;
  while P <= Length(Raw) do
  begin
    Valid := P + 12 <= Length(Raw);
    if Valid then
    begin
      for I := 0 to 3 do
        if Ord(Raw[P + I]) + Ord(Raw[P + 4 + I]) <> 255 then Valid := False;
      if Ord(Raw[P + 2]) + Ord(Raw[P + 3]) <> 0 then Valid := False;
      Size := Ord(Raw[P]) + Ord(Raw[P + 1]) * 256;
      if (Size = 0) or (Size > 4096) or (P + 11 + Size > Length(Raw)) then Valid := False;
    end;
    if not Valid then
    begin
      Result := '';
      Exit;
    end;
    for I := 0 to Size - 1 do
      Result[Count + 1 + I] := Raw[P + 12 + I];
    Count := Count + Size;
    P := P + 12 + Size;
  end;
  SetLength(Result, Count);
end;

{ The undo data of the Parallax Studio installed in the destination, or '' when Windows has no
  registration of this application for exactly that folder or its log cannot be read. }
function PxPreviousUndoData(): AnsiString;
var
  Key, AppPath, Uninstaller: String;
  Raw: AnsiString;
begin
  Result := '';
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#SetupSetting("AppId")}') + '_is1';
  if not RegQueryStringValue(HKA, Key, 'Inno Setup: App Path', AppPath) then Exit;
  if not RegQueryStringValue(HKA, Key, 'UninstallString', Uninstaller) then Exit;
  Uninstaller := RemoveQuotes(Uninstaller);
  if PxNormalizedDir(AppPath) <> PxNormalizedDir(ExpandConstant('{app}')) then Exit;
  if PxNormalizedDir(ExtractFileDir(Uninstaller)) <> PxNormalizedDir(AppPath) then Exit;
  if LoadStringFromFile(ChangeFileExt(Uninstaller, '.dat'), Raw) then Result := PxUndoData(Raw);
  if Length(Result) = 0 then Log('Previous uninstall log not recognized; files of earlier versions are kept.');
end;

{ True when the undo data holds exactly this path. Setup stores it as $FE, the negative byte count
  as a 32-bit number, then UTF-16. An unknown format matches nothing, so the file is kept. }
function PxIsRecorded(const Data: AnsiString; const FileName: String): Boolean;
var
  I, J, Size: Integer;
  Recorded: String;
begin
  Result := False;
  Size := Length(FileName) * 2;
  for I := 1 to Length(Data) - Size - 4 do
    if Ord(Data[I]) = $FE then
      if Ord(Data[I + 1]) + Ord(Data[I + 2]) * 256 = 65536 - Size then
        if (Ord(Data[I + 3]) = $FF) and (Ord(Data[I + 4]) = $FF) then
        begin
          Recorded := '';
          for J := 0 to Length(FileName) - 1 do
            Recorded := Recorded + Chr(Ord(Data[I + 5 + J * 2]) + Ord(Data[I + 6 + J * 2]) * 256);
          if CompareText(Recorded, FileName) = 0 then
          begin
            Result := True;
            Exit;
          end;
        end;
end;

{ Reads the previous log now: this installation replaces it. }
procedure PxFindRecordedLegacyFiles();
var
  Data: AnsiString;
  Names: TStringList;
  I: Integer;
begin
  PxRecordedLegacyFiles := '|';
  Data := PxPreviousUndoData();
  if Length(Data) = 0 then Exit;
  Names := TStringList.Create;
  try
    Names.CommaText := 'libmpv-2.dll,dvd-host\libmpv-2.dll,dvd-probe\libmpv-2.dll,licenses\mpv\Copyright.txt,licenses\mpv\LICENSE.GPL.txt,licenses\mpv\LICENSE.LGPL.txt';
    for I := 0 to Names.Count - 1 do
      if FileExists(ExpandConstant('{app}\') + Names[I]) and PxIsRecorded(Data, ExpandConstant('{app}\') + Names[I]) then
        PxRecordedLegacyFiles := PxRecordedLegacyFiles + Names[I] + '|';
  finally
    Names.Free;
  end;
end;

{ Ownership and unchanged bytes. Any doubt, including an unreadable file, keeps the file. }
function PxIsOwnedLegacyFile(Name: String): Boolean;
var
  Path: String;
begin
  Result := False;
  Path := ExpandConstant('{app}\') + Name;
  if (Pos('|' + Name + '|', PxRecordedLegacyFiles) = 0) or not FileExists(Path) then Exit;
  try
    Result := Pos(Lowercase(GetSHA256OfFile(Path)), '{#LegacyEngineSha256}|{#LegacyLicenseSha256}') > 0;
  except
    Log('Kept (could not be read): ' + Path);
  end;
  if Result then Log('Removing the unchanged copy installed by the previous version: ' + Path)
  else Log('Kept (not the installed bytes): ' + Path);
end;

{ Also covers silent installs and /DIR=, which skip the directory page. Nothing has been
  installed or registered yet when this runs. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if PxDestinationOverlapsProfile(ExpandConstant('{app}')) then
    Result := PxOverlapMessage(ExpandConstant('{app}'))
  else
    PxFindRecordedLegacyFiles();
end;
