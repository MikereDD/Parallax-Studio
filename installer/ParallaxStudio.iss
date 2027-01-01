; Parallax Studio installer (Inno Setup 6.4+).
; Compiled only by packaging\New-Installer.ps1 from a verified public stage. Do not point
; PublishDir at development bin\ output: it can contain libraries that the user keeps there.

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
#ifndef LegacyList
  #error LegacyList must be supplied by New-Installer.ps1
#endif

#define MyAppName "Parallax Studio"
#define MyAppPublisher "Typezer∅"
#define MyAppExeName "ParallaxStudio.App.exe"
#define MyAppURL "https://github.com/MikereDD/Parallax-Studio"
; User data folder under %LOCALAPPDATA%. Never installed into, never removed by uninstall.
#define MyProfileDirName "ParallaxStudio"
; Microsoft's page for the runtime this version needs. Setup only names it.
#define RuntimePage "https://dotnet.microsoft.com/download/dotnet/10.0"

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
; Setup first removes the files of a self-contained version, then copies its own. Stopping in
; between would leave an application that does not start.
AllowCancelDuringInstall=no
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
; What versions up to 1.0-dev.5.15 installed and this one does not; read by the code below.
Source: "{#LegacyList}"; DestName: "legacy-files.txt"; Flags: dontcopy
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

{ ---- Files of self-contained versions -------------------------------------------------------------
  Versions up to 1.0-dev.5.15 brought the .NET runtime, versions up to 1.0-dev.5.12 also libmpv. The
  launcher of this version does not start while a hostfxr.dll of such a version lies beside it.
  Setup therefore removes those files, but only a file that the previous Setup recorded as its own
  AND that still has the bytes it installed. The complete plan is checked before anything is changed.
  A file the user added or changed stays. If such a file is native code of the runtime, Windows
  could load it instead of the installed one, so Setup refuses. Managed files of the runtime are not
  looked up in the application folder and do no harm (PX-517). }

const
  PxGenericWriteDelete = $40010000;
  PxOpenExisting = 3;

function PxCreateFile(FileName: String; Access, Share: Cardinal; Security: THandle; Disposition, Flags: Cardinal; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall setuponly';
function PxCloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall setuponly';

var
  PxLegacy: TArrayOfString;      { lines of legacy-files.txt: checksum, class, path }
  PxCleanup: TStringList;        { verified files to remove, relative to the destination }
  PxNativeLeft: Boolean;

function PxLegacyPath(const Line: String): String;
begin
  Result := Copy(Line, 68, Length(Line));
  StringChangeEx(Result, '/', '\', True);
end;

{ Every path under the destination in the undo data. Setup stores a string as $FE, the negative byte
  count as a 32-bit number, then UTF-16. An unknown format yields nothing, so files are kept. }
procedure PxCollectRecorded(const Data: AnsiString; Paths: TStringList);
var
  I, J, Size: Integer;
  Prefix, Recorded: String;
begin
  Prefix := PxNormalizedDir(ExpandConstant('{app}'));
  for I := 1 to Length(Data) - 4 do
    if Ord(Data[I]) = $FE then
      if (Ord(Data[I + 3]) = $FF) and (Ord(Data[I + 4]) = $FF) then
      begin
        Size := 65536 - (Ord(Data[I + 1]) + Ord(Data[I + 2]) * 256);
        if (Size mod 2 = 0) and (Size > Length(Prefix) * 2) and (Size <= 2048) and (I + 4 + Size <= Length(Data)) then
        begin
          Recorded := '';
          for J := 0 to Size div 2 - 1 do
            Recorded := Recorded + Chr(Ord(Data[I + 5 + J * 2]) + Ord(Data[I + 6 + J * 2]) * 256);
          Recorded := Lowercase(Recorded);
          if Pos(Prefix, Recorded) = 1 then Paths.Add(Recorded);
        end;
      end;
end;

{ True when nobody has the file open and it may be changed. Changes nothing. }
function PxIsFree(const Path: String): Boolean;
var
  Handle: THandle;
begin
  Handle := PxCreateFile(Path, PxGenericWriteDelete, 0, 0, PxOpenExisting, 0, 0);
  Result := (Handle <> 0) and (Handle <> THandle(-1));
  if Result then PxCloseHandle(Handle);
end;

function PxFirstNames(Names: TStringList): String;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to Names.Count - 1 do
    if I < 5 then Result := Result + '    ' + Names[I] + #13#10
    else if I = 5 then Result := Result + '    and ' + IntToStr(Names.Count - 5) + ' more' + #13#10;
end;

{ Builds and checks the complete removal plan without changing anything. Returns why Setup must
  refuse, or '' when PxCleanup holds the plan. }
function PxPlanCleanup(): String;
var
  I, J: Integer;
  Path, Relative, Hashes: String;
  Owned, Same: Boolean;
  Recorded, Blocking, Busy: TStringList;
begin
  Result := '';
  if PxCleanup = nil then PxCleanup := TStringList.Create;
  PxCleanup.Clear;
  if GetArrayLength(PxLegacy) = 0 then
  begin
    ExtractTemporaryFile('legacy-files.txt');
    if not LoadStringsFromFile(ExpandConstant('{tmp}\legacy-files.txt'), PxLegacy) then
    begin
      Result := 'Setup could not read its own list of earlier files. Nothing was changed.';
      Exit;
    end;
  end;
  Recorded := nil;
  Blocking := TStringList.Create;
  Busy := TStringList.Create;
  try
    Hashes := '';
    for I := 0 to GetArrayLength(PxLegacy) - 1 do
    begin
      if Length(PxLegacy[I]) < 69 then Continue;
      { A path has one line per released checksum; the lines follow each other. }
      Relative := PxLegacyPath(PxLegacy[I]);
      Hashes := Hashes + '|' + Copy(PxLegacy[I], 1, 64);
      if I < GetArrayLength(PxLegacy) - 1 then
        if PxLegacyPath(PxLegacy[I + 1]) = Relative then Continue;
      Path := ExpandConstant('{app}\') + Relative;
      if FileExists(Path) then
      begin
        if Recorded = nil then
        begin
          Recorded := TStringList.Create;
          Recorded.Sorted := True;
          Recorded.Duplicates := dupIgnore;
          PxCollectRecorded(PxPreviousUndoData(), Recorded);
        end;
        Owned := Recorded.IndexOf(PxNormalizedDir(ExpandConstant('{app}')) + Lowercase(Relative)) >= 0;
        Same := False;
        if Owned then
        try
          Same := Pos(Lowercase(GetSHA256OfFile(Path)), Hashes) > 0;
        except
          Log('Could not be read: ' + Path);
        end;
        if Owned and Same then
        begin
          PxCleanup.Add(Relative);
          if not PxIsFree(Path) then Busy.Add(Relative);
        end
        else
        begin
          if Owned then Log('Kept (changed since it was installed): ' + Path)
          else Log('Kept (not recorded by the previous Setup): ' + Path);
          if PxLegacy[I][66] = 'n' then Blocking.Add(Relative);
        end;
      end;
      Hashes := '';
    end;
    if PxCleanup.Count > 0 then
      if FileExists(ExpandConstant('{app}\{#MyAppExeName}')) and not PxIsFree(ExpandConstant('{app}\{#MyAppExeName}')) then
        Busy.Insert(0, '{#MyAppExeName}');
    { A virus scanner can hold a file for a moment. Only what stays in use counts: 3 seconds in all. }
    for I := 1 to 12 do
    begin
      if Busy.Count = 0 then Break;
      if I = 1 then Log('In use, waiting: ' + Busy[0] + ' (' + IntToStr(Busy.Count) + ')');
      Sleep(250);
      for J := Busy.Count - 1 downto 0 do
        if PxIsFree(ExpandConstant('{app}\') + Busy[J]) then Busy.Delete(J);
    end;
    Log('Files of a self-contained version: ' + IntToStr(PxCleanup.Count) + ' to remove, ' +
      IntToStr(Blocking.Count) + ' prevent the installation, ' + IntToStr(Busy.Count) + ' in use.');
    if Blocking.Count > 0 then
      Result := 'This folder contains .NET runtime files of an earlier version that Setup may not remove, because the earlier Setup did not record them or because they were changed:' + #13#10#13#10 +
        PxFirstNames(Blocking) + #13#10 +
        'Parallax Studio would not start reliably beside them. Uninstall the earlier version first (settings, sign-ins and playback positions stay), or choose another folder. Nothing was changed.'
    else if Busy.Count > 0 then
      Result := 'Parallax Studio is running, or another program uses its files:' + #13#10#13#10 + PxFirstNames(Busy) + #13#10 +
        'Close Parallax Studio and start Setup again. Nothing was changed.';
  finally
    if Recorded <> nil then Recorded.Free;
    Blocking.Free;
    Busy.Free;
  end;
end;

{ Deletes one planned file. Another program can hold it for a moment, so Setup tries for 5 seconds. }
function PxRemoveFile(const Relative: String): Boolean;
var
  I: Integer;
begin
  Result := DeleteFile(ExpandConstant('{app}\') + Relative);
  if Result then Exit;
  Log('In use, waiting: ' + Relative);
  for I := 1 to 20 do
  begin
    Sleep(250);
    Result := DeleteFile(ExpandConstant('{app}\') + Relative);
    if Result then Exit;
  end;
end;

{ Removes what the plan names, directly before Setup copies its files. The previous uninstall log is
  still in place, so an interrupted Setup can be started again and continues. }
procedure PxRunCleanup();
var
  I: Integer;
  Refusal: String;
begin
  if PxCleanup.Count = 0 then Exit;
  Refusal := PxPlanCleanup();   { again: time has passed since the plan was shown to be safe }
  if Refusal <> '' then RaiseException(Refusal);
  for I := 0 to PxCleanup.Count - 1 do
  begin
    if PxRemoveFile(PxCleanup[I]) then
      Log('Removed the unchanged file of the previous version: ' + PxCleanup[I])
    else
      RaiseException('Setup could not remove ' + PxCleanup[I] + ' of the earlier version. Close all programs and start Setup again to finish the upgrade.');
    { PX-TEST-POINT removal }
  end;
  { Folders that are empty now. RemoveDir leaves any folder with content. }
  for I := PxCleanup.Count - 1 downto 0 do
    if Pos('\', PxCleanup[I]) > 0 then
    begin
      RemoveDir(ExtractFileDir(ExpandConstant('{app}\') + PxCleanup[I]));
    end;
end;

{ ---- .NET 10 Desktop Runtime -------------------------------------------------------------------- }

{ Three plain numbers. A preview version has a suffix and is not accepted. }
function PxVersion(const Name: String; var Major, Minor, Patch: Integer): Boolean;
var
  Rest: String;
  P: Integer;
begin
  Result := False;
  Rest := Name;
  P := Pos('.', Rest);
  if P = 0 then Exit;
  Major := StrToIntDef(Copy(Rest, 1, P - 1), -1);
  Delete(Rest, 1, P);
  P := Pos('.', Rest);
  if P = 0 then Exit;
  Minor := StrToIntDef(Copy(Rest, 1, P - 1), -1);
  Patch := StrToIntDef(Copy(Rest, P + 1, Length(Rest)), -1);
  Result := (Major >= 0) and (Minor >= 0) and (Patch >= 0);
end;

{ The newest stable version folder, or ''. OnlyTen: versions 10.0.x, which the launcher accepts. }
function PxNewest(const Folder: String; OnlyTen: Boolean): String;
var
  Find: TFindRec;
  A, B, C: Integer;
  Value, Best: Int64;
begin
  Result := '';
  Best := -1;
  if FindFirst(AddBackslash(Folder) + '*', Find) then
  try
    repeat
      if (Find.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0) and PxVersion(Find.Name, A, B, C) then
        if not OnlyTen or ((A = 10) and (B = 0)) then
        begin
          Value := Int64(A) * 1000000000 + Int64(B) * 1000000 + C;
          if Value > Best then
          begin
            Best := Value;
            Result := Find.Name;
          end;
        end;
    until not FindNext(Find);
  finally
    FindClose(Find);
  end;
end;

function PxIsX64Library(const Path: String): Boolean;
var
  Raw: AnsiString;
  P: Integer;
begin
  Result := False;
  if not FileExists(Path) then Exit;
  if not LoadStringFromFile(Path, Raw) then Exit;
  if Length(Raw) < 512 then Exit;
  if Copy(Raw, 1, 2) <> 'MZ' then Exit;
  P := Ord(Raw[61]) + Ord(Raw[62]) * 256;
  if P + 6 > Length(Raw) then Exit;
  Result := (Copy(Raw, P + 1, 2) = 'PE') and (Ord(Raw[P + 5]) + Ord(Raw[P + 6]) * 256 = $8664);
end;

{ The folder in which the .NET launcher looks: the environment, the registered folder, the default. }
function PxDotNetRoot(): String;
begin
  Result := GetEnv('DOTNET_ROOT_X64');
  if Result = '' then Result := GetEnv('DOTNET_ROOT');
  if Result <> '' then Exit;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Result) and (Result <> '') then Exit;
  Result := ExpandConstant('{commonpf64}\dotnet');
  if IsArm64 then Result := Result + '\x64';
end;

{ '' when the launcher will find a complete runtime. Registry entries of single versions prove
  nothing: they can outlive the files. The launcher takes the newest patch, so that one is checked. }
function PxRuntimeProblem(): String;
var
  Root, Host, Core, Desktop: String;
  A, B, CorePatch, DesktopPatch: Integer;
begin
  Root := AddBackslash(PxDotNetRoot());
  Host := PxNewest(Root + 'host\fxr', False);
  Core := PxNewest(Root + 'shared\Microsoft.NETCore.App', True);
  Desktop := PxNewest(Root + 'shared\Microsoft.WindowsDesktop.App', True);
  Log('.NET folder: ' + Root + '; host "' + Host + '", runtime "' + Core + '", Desktop Runtime "' + Desktop + '"');
  Result := '';
  if Desktop = '' then Result := 'No Desktop Runtime 10.0 was found.'
  else if Core = '' then Result := 'The base runtime 10.0 was not found.'
  else if Host = '' then Result := 'The .NET host was not found.'
  else
  begin
    PxVersion(Host, A, B, CorePatch);
    if A < 10 then Result := 'The .NET host is older than version 10.';
    PxVersion(Core, A, B, CorePatch);
    PxVersion(Desktop, A, B, DesktopPatch);
    if CorePatch < DesktopPatch then Result := 'The base runtime ' + Core + ' is older than the Desktop Runtime ' + Desktop + '.';
    if not PxIsX64Library(Root + 'host\fxr\' + Host + '\hostfxr.dll') then
      Result := 'The .NET host ' + Host + ' is incomplete or not for x64.'
    else if not PxIsX64Library(Root + 'shared\Microsoft.NETCore.App\' + Core + '\hostpolicy.dll') or
      not FileExists(Root + 'shared\Microsoft.NETCore.App\' + Core + '\coreclr.dll') or
      not FileExists(Root + 'shared\Microsoft.NETCore.App\' + Core + '\Microsoft.NETCore.App.deps.json') then
      Result := 'The base runtime ' + Core + ' is incomplete or not for x64.'
    else if not PxIsX64Library(Root + 'shared\Microsoft.WindowsDesktop.App\' + Desktop + '\wpfgfx_cor3.dll') or
      not FileExists(Root + 'shared\Microsoft.WindowsDesktop.App\' + Desktop + '\PresentationFramework.dll') or
      not FileExists(Root + 'shared\Microsoft.WindowsDesktop.App\' + Desktop + '\Microsoft.WindowsDesktop.App.deps.json') then
      Result := 'The Desktop Runtime ' + Desktop + ' is incomplete or not for x64.';
  end;
end;

{ An installation of this application is registered, or its program lies in the destination. }
function PxIsUpgrade(): Boolean;
var
  Key: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#SetupSetting("AppId")}') + '_is1';
  Result := RegKeyExists(HKCU, Key) or RegKeyExists(HKLM64, Key) or RegKeyExists(HKLM32, Key) or
    FileExists(ExpandConstant('{app}\{#MyAppExeName}'));
end;

function PxAllowsMissingRuntime(): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/ALLOWMISSINGRUNTIME') = 0 then Result := True;
end;

function PxCheckRuntime(): String;
var
  Problem: String;
begin
  Result := '';
  Problem := PxRuntimeProblem();
  if Problem = '' then Exit;
  Log('Runtime check: ' + Problem);
  if PxAllowsMissingRuntime() then
  begin
    if not PxIsUpgrade() then
    begin
      Log('Continuing without the runtime: /ALLOWMISSINGRUNTIME on a fresh installation.');
      Exit;
    end;
    Log('/ALLOWMISSINGRUNTIME is ignored: Parallax Studio is already installed.');
  end;
  Result := 'Parallax Studio needs the Microsoft .NET 10 Desktop Runtime (x64). ' + Problem + #13#10#13#10 +
    'Install the ".NET Desktop Runtime" for x64 from' + #13#10 + '{#RuntimePage}' + #13#10 +
    'and start Setup again. Setup does not download or install it. Nothing was changed.';
end;

{ Also covers silent installs and /DIR=, which skip the directory page. Every check runs before
  anything is installed, removed or registered. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if PxDestinationOverlapsProfile(ExpandConstant('{app}')) then
    Result := PxOverlapMessage(ExpandConstant('{app}'))
  else
    Result := PxCheckRuntime();
  if Result = '' then Result := PxPlanCleanup();
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  I: Integer;
begin
  if CurStep = ssInstall then PxRunCleanup();
  if CurStep = ssPostInstall then
    for I := 0 to GetArrayLength(PxLegacy) - 1 do
      if Length(PxLegacy[I]) > 68 then
        if (PxLegacy[I][66] = 'n') and FileExists(ExpandConstant('{app}\') + PxLegacyPath(PxLegacy[I])) then
        begin
          PxNativeLeft := True;
          Log('Still present after the installation: ' + PxLegacyPath(PxLegacy[I]));
        end;
  if (CurStep = ssPostInstall) and PxNativeLeft then
    SuppressibleMsgBox('A .NET runtime file of an earlier version is still in the folder. Parallax Studio may not start. Close all programs and start Setup again.', mbError, MB_OK, IDOK);
end;

function GetCustomSetupExitCode(): Integer;
begin
  if PxNativeLeft then Result := 9 else Result := 0;
end;
