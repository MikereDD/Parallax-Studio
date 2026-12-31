#Requires -Version 7.2
<#
.SYNOPSIS
    Regression test for installer uninstall ownership (independent review findings PX-A01 and
    PX-A01-U1).

.DESCRIPTION
    Compiles TEST-ONLY copies of installer scripts with a synthetic payload, then performs real
    silent per-user installs, upgrades and uninstalls into disposable folders.

    Each test copy differs from its source script in exactly these lines, each of which must match
    once, so the [Setup]/[Files]/[Code] logic under test is the source script's logic:
      - AppId                 -> a fixed test-only AppId (never shipped)
      - MyAppName             -> "Parallax Studio Uninstall Safety Test"
      - DefaultGroupName      -> the test name (installs also pass /NOICONS)
      - DefaultDirName        -> a disposable folder
      - MyProfileDirName      -> a disposable profile under %LOCALAPPDATA%\PxUninstallSafetyTest
                                 (absent from historical scripts, which had no overlap guard)

    The owner's real installation (production AppId registration, installed tree and Start Menu
    shortcuts) is fingerprinted before and after and must be unchanged.

    Cases (current script):
      1. Unowned files in a populated custom destination survive uninstall, including files
         added after installation inside installer-created folders; every installed file, the
         uninstaller and the registration are removed.
      2. A fresh destination is removed completely; nothing stale remains.
      3. Destinations equal to, inside, or a parent of the user-data folder are refused before
         anything is installed or registered.
      4. The user-data folder is byte-identical after install and uninstall.
      5. Legacy upgrade (PX-A01-U1): install the historical unsafe installer (default: a46004a,
         recursive [UninstallDelete] of {app}), add unowned files, upgrade in place with the
         current script, then uninstall. Unowned files must survive both the upgrade and the
         uninstall; installer-owned files, folders and the registration must be removed.
         The libmpv copies and license texts of the legacy payload must be gone after the
         upgrade, except a libmpv-2.dll that was replaced after the legacy installation.
      6. A libmpv-2.dll with the legacy bytes that no installer recorded survives installation
         and uninstallation.
      7. Upgrade from the 1.0-dev.5.12 script (default: 7359188), the last packaged version with
         libmpv, with every legacy path split between two blocks of the uninstall log
         (F-515-01). Setup writes blocks of 4096 bytes and splits whatever lies on the edge; the
         test moves the edges into the paths instead of depending on folder names. A control
         proves that the original uninstaller accepts such a log. Recorded unchanged files go;
         replaced files, added files and an added libdvdcss-2.dll stay.
      8. The same upgrade keeps the files when the log names another path of the same length,
         when a block header is damaged, and when the log is cut short after the paths.

    -ExpectUnsafe runs case 1 against an older script (for example the a46004a revision) and
    passes only when the PX-A01 data loss is reproduced. Use it to evidence the defect.
    Running the regression mode with -IssPath set to the 5f74133 script reproduces PX-A01-U1:
    case 5 fails there.
#>
[CmdletBinding()]
param(
    [string]$IssPath,
    [string]$LegacyIssPath,
    [string]$LegacyCommit = 'a46004a2b88314eaf0906ab8822b9d8ec0084e6c',
    [string]$PreviousCommit = '7359188439cb9d2f30f31ce9bb8385c30f12a55a',
    # A new folder. The default is unique per run; an existing folder is refused, never emptied.
    [string]$WorkDir,
    [string]$InnoCompilerPath,
    [switch]$ExpectUnsafe,
    [string]$ReportPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force

$root = Get-PxRepoRoot
if (-not $IssPath) { $IssPath = Join-Path $root 'installer\ParallaxStudio.iss' }
$IssPath = (Resolve-Path -LiteralPath $IssPath).Path
if (-not $WorkDir) { $WorkDir = Join-Path $root "artifacts\uninstall-safety-$([DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss'))-$PID" }

$testAppId      = '{8E5B2C71-3D4A-4F6E-9A1B-7C0D2E4F6A83}'
$testAppName    = 'Parallax Studio Uninstall Safety Test'
$testProfileRel = 'PxUninstallSafetyTest\ParallaxStudio'
$testProfileDir = Join-Path $env:LOCALAPPDATA $testProfileRel
$testProfileParent = Split-Path -Parent $testProfileDir
$uninstallKey   = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${testAppId}_is1"
$startMenu      = Join-Path ([Environment]::GetFolderPath('Programs')) 'Parallax Studio'

$results = [System.Collections.Generic.List[object]]::new()
function Add-Result([string]$Case, [bool]$Passed, [string]$Detail) {
    $results.Add([pscustomobject]@{ case = $Case; passed = $Passed; detail = $Detail })
    $mark = if ($Passed) { 'PASS' } else { 'FAIL' }
    Write-Host ("{0}  {1}: {2}" -f $mark, $Case, $Detail) -ForegroundColor ($(if ($Passed) { 'Green' } else { 'Red' }))
}

function Get-TreeFingerprint([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    @(Get-ChildItem -LiteralPath $Path -Recurse -File -Force | Sort-Object FullName | ForEach-Object {
        '{0}|{1}|{2}' -f $_.FullName.Substring($Path.Length), $_.Length, (Get-PxSha256 $_.FullName)
    })
}

function Get-ProductionFingerprint {
    $reg = @(Get-PxExistingInstallation -RepoRoot $root | ForEach-Object {
        $p = Get-ItemProperty -LiteralPath $_.Key
        '{0}|{1}|{2}|{3}' -f $_.Key, $p.DisplayVersion, $p.InstallLocation, $p.UninstallString
    })
    $loc = @(Get-PxExistingInstallation -RepoRoot $root | ForEach-Object { (Get-ItemProperty -LiteralPath $_.Key).InstallLocation } | Where-Object { $_ })
    $tree = @($loc | ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { '{0}|{1}|{2:o}' -f $_.FullName, $_.Length, $_.LastWriteTimeUtc } })
    $links = @(Get-ChildItem -LiteralPath $startMenu -Force -ErrorAction SilentlyContinue | ForEach-Object { '{0}|{1}' -f $_.Name, $_.Length })
    [pscustomobject]@{ Registration = $reg; Tree = $tree; StartMenu = $links }
}

# ---- Preconditions --------------------------------------------------------------------------
if (Test-Path -LiteralPath $uninstallKey) {
    throw "A previous test installation is still registered ($uninstallKey). Remove it before running this test."
}
if (Test-Path -LiteralPath $testProfileParent) {
    throw "Test profile parent already exists: $testProfileParent. Remove it before running this test."
}

if ($InnoCompilerPath) { $iscc = (Resolve-Path -LiteralPath $InnoCompilerPath).Path }
else {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    $iscc = @(
        $(if ($command) { $command.Source })
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found; pass -InnoCompilerPath.' }

if (Test-Path -LiteralPath $WorkDir) { throw "The work folder already exists and is kept: $WorkDir. Name a new one." }
$null = New-Item -ItemType Directory -Path $WorkDir -Force
$WorkDir = (Resolve-Path -LiteralPath $WorkDir).Path
$productionBefore = Get-ProductionFingerprint
$productionAppId = Get-PxInstallerAppId -RepoRoot $root

# ---- Synthetic payload ---------------------------------------------------------------------------
$stage = Join-Path $WorkDir 'stage'
$payload = [ordered]@{
    'ParallaxStudio.App.exe'                           = 'synthetic app'
    'RELEASE-NOTES.md'                                 = '# synthetic'
    'dvd-host\ParallaxStudio.DvdPlaybackHost.exe'      = 'synthetic host'
    'dvd-probe\ParallaxStudio.DvdProbe.exe'            = 'synthetic probe'
    'licenses\webview2\LICENSE.txt'                    = 'synthetic license'
}
# Versions up to 1.0-dev.5.12 also installed these.
$legacyOnly = [ordered]@{
    'libmpv-2.dll'               = 'synthetic libmpv'
    'dvd-host\libmpv-2.dll'      = 'synthetic libmpv'
    'dvd-probe\libmpv-2.dll'     = 'synthetic libmpv'
    'licenses\mpv\Copyright.txt' = 'synthetic mpv license'
}
$legacyStage = Join-Path $WorkDir 'legacy-stage'
function Write-Payload([string]$Base, [Collections.IDictionary]$Files) {
    foreach ($rel in $Files.Keys) {
        $file = Join-Path $Base $rel
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force
        [IO.File]::WriteAllText($file, $Files[$rel])
    }
}
Write-Payload $stage $payload
Write-Payload $legacyStage $payload
Write-Payload $legacyStage $legacyOnly
$installedRel = @($payload.Keys) + 'unins000.exe', 'unins000.dat'
$installedDirs = @('dvd-host', 'dvd-probe', 'licenses\webview2', 'licenses\mpv', 'licenses')

# cmd redirection keeps git's exact bytes (PowerShell would re-decode the UTF-8 BOM).
function Export-CommittedIss([string]$Commit, [string]$Path) {
    & cmd /c "git -C `"$root`" show ${Commit}:installer/ParallaxStudio.iss > `"$Path`""
    if ($LASTEXITCODE -ne 0) { throw "Could not read the installer script from $Commit." }
}

# Compiles a test-only copy of $SourceIss. Historical scripts have no MyProfileDirName.
function New-TestSetup([string]$SourceIss, [string]$Name, [string]$Version, [string]$StageDir, [switch]$RequireProfileGuard) {
    $text = [IO.File]::ReadAllText($SourceIss)
    $hasProfileGuard = $text -match '(?m)^#define MyProfileDirName "ParallaxStudio"\r?$'
    if ($RequireProfileGuard -and -not $hasProfileGuard) { throw "$SourceIss has no MyProfileDirName definition (profile-overlap guard missing)." }
    $substitutions = [ordered]@{
        '(?m)^AppId=\{\{[0-9A-Fa-f-]+\}\r?$'                  = "AppId={$testAppId"
        '(?m)^#define MyAppName "Parallax Studio"\r?$'        = "#define MyAppName `"$testAppName`""
        '(?m)^DefaultGroupName=Parallax Studio\r?$'           = "DefaultGroupName=$testAppName"
        '(?m)^DefaultDirName=.*\r?$'                          = "DefaultDirName=$WorkDir\default-dir"
    }
    if ($hasProfileGuard) { $substitutions['(?m)^#define MyProfileDirName "ParallaxStudio"\r?$'] = "#define MyProfileDirName `"$testProfileRel`"" }
    # The synthetic legacy files stand in for the released ones.
    if ($text -match '(?m)^#define LegacyEngineSha256 ') {
        $substitutions['(?m)^#define LegacyEngineSha256 "[0-9a-f]+"\r?$'] = "#define LegacyEngineSha256 `"$(Get-PxSha256 (Join-Path $legacyStage 'libmpv-2.dll'))`""
        $substitutions['(?m)^#define LegacyLicenseSha256 "[0-9a-f|]+"\r?$'] = "#define LegacyLicenseSha256 `"$(Get-PxSha256 (Join-Path $legacyStage 'licenses\mpv\Copyright.txt'))`""
    }
    foreach ($pattern in $substitutions.Keys) {
        $count = [regex]::Matches($text, $pattern).Count
        if ($count -ne 1) { throw "Test-script substitution matched $count times (expected 1) in ${Name}: $pattern" }
        $text = [regex]::Replace($text, $pattern, ($substitutions[$pattern] -replace '\$', '$$$$'))
    }
    if ($text.Contains($productionAppId.Trim('{}'))) { throw "Test script $Name still contains the production AppId." }
    $testIss = Join-Path $WorkDir "test-$Name.iss"   # every path in the scripts is passed in as an absolute one
    [IO.File]::WriteAllText($testIss, $text, [Text.UTF8Encoding]::new($true))
    $outDir = Join-Path $WorkDir 'out'
    $icon = Join-Path $root 'src\ParallaxStudio.App\Assets\parallax-studio.ico'
    $isccLog = Join-Path $WorkDir "iscc-$Name.log"
    $dirsInclude = Join-Path $WorkDir 'installer-dirs.iss'
    $null = Write-PxInstallerDirsInclude -StageDir $StageDir -Path $dirsInclude
    & $iscc '/Q' "/O$outDir" "/FUninstallSafety-$Name" "/DMyAppVersion=$Version" '/DMyFileVersion=0.0.0.0' "/DPublishDir=$StageDir" "/DIconFile=$icon" "/DOutputDir=$outDir" "/DStageDirsInclude=$dirsInclude" $testIss *> $isccLog
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed for $Name ($LASTEXITCODE); see $isccLog" }
    Join-Path $outDir "UninstallSafety-$Name.exe"
}

function Invoke-Setup([string]$Setup, [string]$Destination, [string]$Name) {
    $log = Join-Path $WorkDir "$Name-setup.log"
    $p = Start-Process -FilePath $Setup -PassThru -ArgumentList @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', "/LOG=`"$log`"", "/DIR=`"$Destination`"")
    # A silent install must never wait for a click. If it does (for example an unsuppressible
    # message box), stop only this test's setup processes and report it as a failure.
    if (-not $p.WaitForExit(120000)) {
        Get-CimInstance Win32_Process | Where-Object { $_.Name -like 'UninstallSafety-*' } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Write-Warning "Silent setup for $Name did not finish within 120 s and was stopped (blocked on user interaction)."
        return -999
    }
    $p.ExitCode
}
function Invoke-Uninstall([string]$Destination, [string]$Name) {
    $u = Join-Path $Destination 'unins000.exe'
    $p = Start-Process -FilePath $u -Wait -PassThru -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$(Join-Path $WorkDir "$Name-uninstall.log")`""
    # The uninstaller hands off to a temporary copy; wait for it to finish.
    for ($i = 0; $i -lt 120 -and ((Test-Path -LiteralPath $u) -or (Test-Path -LiteralPath $uninstallKey)); $i++) { Start-Sleep -Milliseconds 250 }
    Start-Sleep -Milliseconds 500
    $p.ExitCode
}
function New-Sentinels([string]$Base, [string[]]$Relative) {
    foreach ($rel in $Relative) {
        $f = Join-Path $Base $rel
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $f) -Force
        [IO.File]::WriteAllText($f, "unowned sentinel: $rel $([guid]::NewGuid())")
    }
}
function Get-SentinelPrints([string]$Base, [string[]]$Relative) { @($Relative | ForEach-Object { Get-PxSha256 (Join-Path $Base $_) }) }
function Get-IntactSentinels([string]$Base, [string[]]$Relative, [string[]]$Prints) {
    @(for ($i = 0; $i -lt $Relative.Count; $i++) {
        $f = Join-Path $Base $Relative[$i]
        if ((Test-Path -LiteralPath $f) -and (Get-PxSha256 $f) -eq $Prints[$i]) { $Relative[$i] }
    })
}
# Uninstall log: a 448-byte header (end offset at 328, CRC of the first 444 bytes at 444), then
# blocks of size, inverted size, CRC and up to 4096 bytes. Paths continue across blocks.
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.IO; using System.Text;
public static class PxUninstallLog {
    static uint Crc(byte[] b, int from, int count) {
        uint c = 0xFFFFFFFF;
        for (int i = from; i < from + count; i++) { c ^= b[i]; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1; }
        return ~c;
    }
    public static byte[] Data(byte[] raw) {
        if (BitConverter.ToUInt32(raw, 444) != Crc(raw, 0, 444) || BitConverter.ToUInt32(raw, 328) != raw.Length) throw new InvalidDataException("header");
        var data = new MemoryStream();
        for (int p = 448; p < raw.Length;) {
            uint size = BitConverter.ToUInt32(raw, p);
            if (size == 0 || size > 4096 || BitConverter.ToUInt32(raw, p + 4) != ~size || BitConverter.ToUInt32(raw, p + 8) != Crc(raw, p + 12, (int)size)) throw new InvalidDataException("block at " + p);
            data.Write(raw, p + 12, (int)size); p += 12 + (int)size;
        }
        return data.ToArray();
    }
    // The position of the recorded path, which must occur exactly once.
    public static int Find(byte[] data, string path) {
        var text = Encoding.Unicode.GetBytes(path); var want = new byte[text.Length + 5];
        want[0] = 0xFE; BitConverter.GetBytes(-text.Length).CopyTo(want, 1); text.CopyTo(want, 5);
        int at = data.AsSpan().IndexOf(want);
        if (at < 0 || data.AsSpan(at + 1).IndexOf(want) >= 0) throw new InvalidDataException("not recorded exactly once: " + path);
        return at;
    }
    // The same data with a block edge at every given position.
    public static byte[] Build(byte[] raw, byte[] data, int[] edges) {
        var all = new SortedSet<int>(edges) { data.Length }; var file = new MemoryStream(); file.Write(raw, 0, 448); int from = 0;
        foreach (int edge in all) while (from < edge) {
            int size = Math.Min(4096, edge - from);
            foreach (uint v in new uint[] { (uint)size, ~(uint)size, Crc(data, from, size) }) file.Write(BitConverter.GetBytes(v), 0, 4);
            file.Write(data, from, size); from += size;
        }
        var result = file.ToArray();
        BitConverter.GetBytes(result.Length).CopyTo(result, 328); BitConverter.GetBytes(Crc(result, 0, 444)).CopyTo(result, 444);
        return result;
    }
}
'@

# Installer-owned files or folders still present (folders only count when they hold no sentinel).
function Get-OwnedLeftovers([string]$Base, [string[]]$Sentinels) {
    $files = @($installedRel | Where-Object { Test-Path -LiteralPath (Join-Path $Base $_) })
    $dirs = @($installedDirs | Where-Object {
        $dir = $_
        (Test-Path -LiteralPath (Join-Path $Base $dir)) -and -not ($Sentinels | Where-Object { $_.StartsWith("$dir\", [StringComparison]::OrdinalIgnoreCase) })
    })
    @($files) + @($dirs | ForEach-Object { "$_\" })
}

try {
    $currentSetup = New-TestSetup $IssPath 'current' '0.2-current' $(if ($ExpectUnsafe) { $legacyStage } else { $stage }) -RequireProfileGuard:(-not $ExpectUnsafe)

    # Test user-data folder with typical content.
    New-Sentinels $testProfileDir @('settings.json', 'resume.json', 'cache\artwork\poster.jpg', 'logs\parallax.log')
    $profileBefore = Get-TreeFingerprint $testProfileDir

    # ---- Case 1: populated custom destination ------------------------------------------------------
    $dest1 = Join-Path $WorkDir 'shared-folder'
    $preExisting = @('unowned-before-install.txt', 'unowned-folder\keep.bin')
    New-Sentinels $dest1 $preExisting
    $exit = Invoke-Setup $currentSetup $dest1 'case1'
    $missing = @($installedRel | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dest1 $_)) })
    if ($exit -ne 0 -or $missing.Count -gt 0 -or -not (Test-Path -LiteralPath $uninstallKey)) {
        throw "Case 1 install did not complete (exit $exit, missing: $($missing -join ', '))"
    }
    $postInstall = @('user-added-after-install.txt', 'dvd-host\user-added-inside-owned-folder.txt')
    New-Sentinels $dest1 $postInstall
    $sentinels = $preExisting + $postInstall
    $prints = @(Get-SentinelPrints $dest1 $sentinels)
    $exit = Invoke-Uninstall $dest1 'case1'
    $survivors = @(Get-IntactSentinels $dest1 $sentinels $prints)
    $leftovers = @(Get-OwnedLeftovers $dest1 $sentinels)
    $registered = Test-Path -LiteralPath $uninstallKey

    if ($ExpectUnsafe) {
        $reproduced = $survivors.Count -lt $sentinels.Count
        Add-Result 'PX-A01 reproduction (unsafe script)' $reproduced ("uninstall exit $exit; unowned files deleted: {0} of {1} ({2})" -f ($sentinels.Count - $survivors.Count), $sentinels.Count, (@($sentinels | Where-Object { $_ -notin $survivors }) -join ', '))
    }
    else {
        Add-Result 'Case 1: unowned files survive uninstall' ($exit -eq 0 -and $survivors.Count -eq $sentinels.Count) ("uninstall exit $exit; {0} of {1} unowned files intact" -f $survivors.Count, $sentinels.Count)
        Add-Result 'Case 1: installer-owned files removed' ($leftovers.Count -eq 0 -and -not $registered) ("leftover owned files/folders: {0}; registration present: {1}" -f ($(if ($leftovers.Count) { $leftovers -join ', ' } else { 0 })), $registered)

        # ---- Case 2: fresh destination removed completely -------------------------------------
        $dest2 = Join-Path $WorkDir 'fresh-folder'
        $exit = Invoke-Setup $currentSetup $dest2 'case2'
        $installed = $exit -eq 0 -and (Test-Path -LiteralPath (Join-Path $dest2 'ParallaxStudio.App.exe'))
        $exit = Invoke-Uninstall $dest2 'case2'
        Add-Result 'Case 2: fresh install removed completely' ($installed -and $exit -eq 0 -and -not (Test-Path -LiteralPath $dest2) -and -not (Test-Path -LiteralPath $uninstallKey)) ("folder present after uninstall: {0}" -f (Test-Path -LiteralPath $dest2))

        # ---- Case 3: destinations overlapping the user-data folder are refused ------------------
        foreach ($target in @(
                @{ Name = 'equal';  Path = $testProfileDir },
                @{ Name = 'inside'; Path = (Join-Path $testProfileDir 'App') },
                @{ Name = 'parent'; Path = $testProfileParent })) {
            $before = Get-TreeFingerprint $testProfileParent
            $exit = Invoke-Setup $currentSetup $target.Path "case3-$($target.Name)"
            $after = Get-TreeFingerprint $testProfileParent
            $unchanged = ($before -join "`n") -eq ($after -join "`n")
            $noPayload = -not (Test-Path -LiteralPath (Join-Path $target.Path 'ParallaxStudio.App.exe'))
            $refusedInLog = (Get-Content -Raw -LiteralPath (Join-Path $WorkDir "case3-$($target.Name)-setup.log")) -match 'overlaps the Parallax Studio user-data folder'
            Add-Result "Case 3: refuse destination $($target.Name) to user data" ($exit -ne 0 -and $exit -ne -999 -and $unchanged -and $noPayload -and $refusedInLog -and -not (Test-Path -LiteralPath $uninstallKey)) ("setup exit $exit; tree unchanged: $unchanged; diagnostic logged: $refusedInLog")
        }

        # ---- Case 4: user data preserved -----------------------------------------------------------
        $profileAfter = Get-TreeFingerprint $testProfileDir
        Add-Result 'Case 4: user-data folder unchanged' (($profileBefore -join "`n") -eq ($profileAfter -join "`n")) ("{0} files compared by SHA-256" -f $profileBefore.Count)

        # ---- Case 5: legacy unsafe install upgraded in place, then uninstalled (PX-A01-U1) ------
        if (-not $LegacyIssPath) {
            $LegacyIssPath = Join-Path $WorkDir "legacy-$($LegacyCommit.Substring(0, 7)).iss"
            Export-CommittedIss $LegacyCommit $LegacyIssPath
        }
        $legacyText = [IO.File]::ReadAllText($LegacyIssPath)
        if ($legacyText -notmatch '(?m)^Type: filesandordirs; Name: "\{app\}"') { throw "The legacy script $LegacyIssPath does not contain the unsafe recursive {app} deletion." }
        $legacySetup = New-TestSetup $LegacyIssPath 'legacy' '0.1-legacy' $legacyStage

        $dest5 = Join-Path $WorkDir 'legacy-upgrade-folder'
        $legacyPre = @('unowned-before-legacy-install.txt')
        New-Sentinels $dest5 $legacyPre
        $exit = Invoke-Setup $legacySetup $dest5 'case5-legacy'
        if ($exit -ne 0 -or -not (Test-Path -LiteralPath $uninstallKey)) { throw "Case 5 legacy install did not complete (exit $exit)." }
        $missingLegacy = @($legacyOnly.Keys | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dest5 $_)) })
        if ($missingLegacy.Count) { throw "Case 5 legacy install did not install: $($missingLegacy -join ', ')" }
        # dvd-host\libmpv-2.dll is overwritten: the user replaced the installed copy.
        $legacyPost = @('user-added-after-legacy-install.txt', 'dvd-host\user-file-in-owned-folder.txt', 'user-folder\notes.txt', 'dvd-host\libmpv-2.dll')
        New-Sentinels $dest5 $legacyPost
        $sentinels5 = $legacyPre + $legacyPost
        $prints5 = @(Get-SentinelPrints $dest5 $sentinels5)
        $exit = Invoke-Setup $currentSetup $dest5 'case5-upgrade'
        $afterUpgrade = @(Get-IntactSentinels $dest5 $sentinels5 $prints5)
        $upgraded = $exit -eq 0 -and (Test-Path -LiteralPath $uninstallKey) -and (Get-ItemProperty -LiteralPath $uninstallKey).DisplayVersion -eq '0.2-current'
        Add-Result 'Case 5: legacy upgrade keeps unowned files' ($upgraded -and $afterUpgrade.Count -eq $sentinels5.Count) ("upgrade exit $exit; registered version current: $upgraded; {0} of {1} unowned files intact" -f $afterUpgrade.Count, $sentinels5.Count)
        $legacyLeft = @($legacyOnly.Keys | Where-Object { $_ -ne 'dvd-host\libmpv-2.dll' -and (Test-Path -LiteralPath (Join-Path $dest5 $_)) })
        Add-Result 'Case 5: upgrade removes unchanged libmpv files of the legacy version' ($legacyLeft.Count -eq 0 -and -not (Test-Path -LiteralPath (Join-Path $dest5 'licenses\mpv'))) ("left: {0}" -f $(if ($legacyLeft.Count) { $legacyLeft -join ', ' } else { 0 }))
        $exit = Invoke-Uninstall $dest5 'case5'
        $afterUninstall = @(Get-IntactSentinels $dest5 $sentinels5 $prints5)
        Add-Result 'Case 5: uninstall after legacy upgrade keeps unowned files' ($exit -eq 0 -and $afterUninstall.Count -eq $sentinels5.Count) ("uninstall exit $exit; {0} of {1} unowned files intact; deleted: {2}" -f $afterUninstall.Count, $sentinels5.Count, (@($sentinels5 | Where-Object { $_ -notin $afterUninstall }) -join ', '))
        $leftovers5 = @(Get-OwnedLeftovers $dest5 $sentinels5)
        $registered5 = Test-Path -LiteralPath $uninstallKey
        Add-Result 'Case 5: installer-owned files and registration removed after legacy upgrade' ($leftovers5.Count -eq 0 -and -not $registered5) ("leftover owned files/folders: {0}; registration present: {1}" -f ($(if ($leftovers5.Count) { $leftovers5 -join ', ' } else { 0 })), $registered5)

        # ---- Case 6: legacy bytes that no installer recorded belong to the user -------------------
        $dest6 = Join-Path $WorkDir 'user-engine-folder'
        Write-Payload $dest6 @{ 'libmpv-2.dll' = $legacyOnly['libmpv-2.dll'] }
        $prints6 = @(Get-SentinelPrints $dest6 @('libmpv-2.dll'))
        $exit = Invoke-Setup $currentSetup $dest6 'case6'
        $kept = @(Get-IntactSentinels $dest6 @('libmpv-2.dll') $prints6)
        Add-Result 'Case 6: installation keeps an unrecorded libmpv' ($exit -eq 0 -and $kept.Count -eq 1) "setup exit $exit; kept: $($kept.Count) of 1"
        # Installing again over a registered installation: the log still does not name the file.
        $exit = Invoke-Setup $currentSetup $dest6 'case6-again'
        $kept = @(Get-IntactSentinels $dest6 @('libmpv-2.dll') $prints6)
        Add-Result 'Case 6: reinstallation keeps an unrecorded libmpv' ($exit -eq 0 -and $kept.Count -eq 1) "setup exit $exit; kept: $($kept.Count) of 1"
        $exit = Invoke-Uninstall $dest6 'case6'
        $kept = @(Get-IntactSentinels $dest6 @('libmpv-2.dll') $prints6)
        Add-Result 'Case 6: uninstallation keeps an unrecorded libmpv' ($exit -eq 0 -and $kept.Count -eq 1) "uninstall exit $exit; kept: $($kept.Count) of 1"

        # ---- Cases 7 and 8: upgrades from the 1.0-dev.5.12 script with prepared uninstall logs ----
        $previousIss = Join-Path $WorkDir "previous-$($PreviousCommit.Substring(0, 7)).iss"
        Export-CommittedIss $PreviousCommit $previousIss
        $previousSetup = New-TestSetup $previousIss 'previous' '0.1-previous' $legacyStage -RequireProfileGuard
        # Installs the previous version, then lets $Change return new log bytes from (raw, data, folder).
        function Install-Previous([string]$Destination, [string]$Name, [scriptblock]$Change) {
            $exit = Invoke-Setup $previousSetup $Destination "$Name-previous"
            $absent = @($legacyOnly.Keys | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Destination $_)) })
            if ($exit -ne 0 -or $absent.Count) { throw "$Name previous install did not complete (exit $exit; missing: $($absent -join ', '))." }
            $dat = Join-Path $Destination 'unins000.dat'
            $raw = [IO.File]::ReadAllBytes($dat)
            [IO.File]::WriteAllBytes($dat, [byte[]](& $Change $raw ([PxUninstallLog]::Data($raw)) $Destination))
        }
        # One edge in the length before the path, one within a character, the others between characters.
        $splitAll = {
            param($raw, $data, $folder)
            $edges = @($legacyOnly.Keys | ForEach-Object {
                $at = [PxUninstallLog]::Find($data, (Join-Path $folder $_))
                switch ($_) { 'libmpv-2.dll' { $at + 3 } 'dvd-probe\libmpv-2.dll' { $at + 5 + 41 } default { $at + 5 + 2 * $folder.Length } }
            })
            , [PxUninstallLog]::Build($raw, $data, [int[]]$edges)
        }

        $dest7c = Join-Path $WorkDir 'split-control'
        Install-Previous $dest7c 'case7-control' $splitAll
        $exit = Invoke-Uninstall $dest7c 'case7-control'
        Add-Result 'Case 7 control: the previous uninstaller accepts the split log' ($exit -eq 0 -and -not (Test-Path -LiteralPath $dest7c)) "uninstall exit $exit; folder present: $(Test-Path -LiteralPath $dest7c)"

        $dest7 = Join-Path $WorkDir 'split-upgrade'
        Install-Previous $dest7 'case7' $splitAll
        $own7 = @('user-file.txt', 'dvd-host\libmpv-2.dll', 'dvd-host\libdvdcss-2.dll', 'licenses\mpv\user-notes.txt')
        New-Sentinels $dest7 $own7
        $prints7 = @(Get-SentinelPrints $dest7 $own7)
        $exit = Invoke-Setup $currentSetup $dest7 'case7-upgrade'
        $left = @($legacyOnly.Keys | Where-Object { $_ -ne 'dvd-host\libmpv-2.dll' -and (Test-Path -LiteralPath (Join-Path $dest7 $_)) })
        Add-Result 'Case 7: upgrade removes recorded files whose log entry is split' ($exit -eq 0 -and $left.Count -eq 0) "upgrade exit $exit; left: $(if ($left.Count) { $left -join ', ' } else { 0 })"
        $kept = @(Get-IntactSentinels $dest7 $own7 $prints7)
        Add-Result 'Case 7: upgrade keeps replaced and added files' ($kept.Count -eq $own7.Count) "$($kept.Count) of $($own7.Count) intact"
        $exit = Invoke-Uninstall $dest7 'case7'
        $kept = @(Get-IntactSentinels $dest7 $own7 $prints7)
        $leftovers = @(Get-OwnedLeftovers $dest7 $own7)
        Add-Result 'Case 7: uninstallation keeps them and removes the rest' ($exit -eq 0 -and $kept.Count -eq $own7.Count -and $leftovers.Count -eq 0) "uninstall exit $exit; $($kept.Count) of $($own7.Count) intact; left: $(if ($leftovers.Count) { $leftovers -join ', ' } else { 0 })"

        $all = @($legacyOnly.Keys)
        foreach ($variant in @(
                @{ Name = 'other-path'; Text = 'a log that names another path of the same length'; Keep = @('dvd-probe\libmpv-2.dll'); Change = {
                        param($raw, $data, $folder)
                        $path = Join-Path $folder 'dvd-probe\libmpv-2.dll'
                        $data[[PxUninstallLog]::Find($data, $path) + 5 + 2 * ($path.Length - 5)] = [byte][char]'3'   # libmpv-3.dll
                        , [PxUninstallLog]::Build($raw, $data, [int[]]@()) } }
                @{ Name = 'damaged'; Text = 'a log with a damaged block header'; Keep = $all; Change = {
                        param($raw, $data, $folder)
                        $new = [PxUninstallLog]::Build($raw, $data, [int[]]@()); $new[448 + 4] = $new[448 + 4] -bxor 1; , $new } }
                @{ Name = 'cut'; Text = 'a log that is cut short'; Keep = $all; Change = {
                        param($raw, $data, $folder)
                        # Every path lies in a complete block; only the block after them is cut.
                        $edge = ($legacyOnly.Keys | ForEach-Object { [PxUninstallLog]::Find($data, (Join-Path $folder $_)) + 5 + 2 * (Join-Path $folder $_).Length } | Measure-Object -Maximum).Maximum
                        $new = [PxUninstallLog]::Build($raw, $data, [int[]]@($edge)); , [byte[]]$new[0..($new.Length - 2)] } })) {
            $dest8 = Join-Path $WorkDir "log-$($variant.Name)"
            Install-Previous $dest8 "case8-$($variant.Name)" $variant.Change
            $prints8 = @(Get-SentinelPrints $dest8 $variant.Keep)
            $exit = Invoke-Setup $currentSetup $dest8 "case8-$($variant.Name)-upgrade"
            $kept = @(Get-IntactSentinels $dest8 $variant.Keep $prints8)
            $wrong = @($all | Where-Object { $_ -notin $variant.Keep -and (Test-Path -LiteralPath (Join-Path $dest8 $_)) })
            $null = Invoke-Uninstall $dest8 "case8-$($variant.Name)"
            $after = @(Get-IntactSentinels $dest8 $variant.Keep $prints8)
            Add-Result "Case 8: $($variant.Text) keeps the files" ($exit -eq 0 -and $kept.Count -eq $variant.Keep.Count -and $after.Count -eq $kept.Count -and $wrong.Count -eq 0 -and -not (Test-Path -LiteralPath $uninstallKey)) "upgrade exit $exit; kept $($kept.Count) of $($variant.Keep.Count), after uninstall $($after.Count); not removed although recorded: $($wrong.Count)"
        }
    }
}
finally {
    if (Test-Path -LiteralPath $uninstallKey) {
        $loc = (Get-ItemProperty -LiteralPath $uninstallKey).InstallLocation
        Write-Warning "Test registration still present; removing test-only installation at $loc"
        $u = if ($loc) { Join-Path $loc 'unins000.exe' }
        if ($u -and (Test-Path -LiteralPath $u)) { Start-Process -FilePath $u -Wait -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' }
    }
    if (Test-Path -LiteralPath $testProfileParent) { Remove-Item -LiteralPath $testProfileParent -Recurse -Force }
}

$productionAfter = Get-ProductionFingerprint
$prodUnchanged = (($productionBefore | ConvertTo-Json -Depth 4) -eq ($productionAfter | ConvertTo-Json -Depth 4))
Add-Result 'Owner installation untouched' $prodUnchanged ("production registrations: {0}; installed files: {1}; Start Menu entries: {2}" -f $productionAfter.Registration.Count, $productionAfter.Tree.Count, $productionAfter.StartMenu.Count)

$failed = @($results | Where-Object { -not $_.passed })
$report = [ordered]@{
    script = $IssPath; legacyScript = $LegacyIssPath; previousCommit = $PreviousCommit; workDir = $WorkDir; mode = $(if ($ExpectUnsafe) { 'expect-unsafe' } else { 'regression' })
    testAppId = $testAppId; productionAppId = $productionAppId
    passed = $results.Count - $failed.Count; failed = $failed.Count; results = $results
}
if ($ReportPath) { $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $ReportPath -Encoding utf8 }
if ($failed.Count) { Write-Host "Uninstall safety test FAILED: $($failed.Count) of $($results.Count) checks." -ForegroundColor Red; exit 1 }
Write-Host "Uninstall safety test passed: $($results.Count) of $($results.Count) checks." -ForegroundColor Green
