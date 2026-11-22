#Requires -Version 7.2
<#
.SYNOPSIS
    Regression test for installer uninstall ownership (independent review finding PX-A01).

.DESCRIPTION
    Compiles a TEST-ONLY copy of installer\ParallaxStudio.iss with a synthetic payload, then
    performs real silent per-user installs and uninstalls into disposable folders.

    The test copy differs from the production script in exactly these lines, each of which must
    match once, so the [Setup]/[Files]/[Code] logic under test is the production logic:
      - AppId                 -> a fixed test-only AppId (never shipped)
      - MyAppName             -> "Parallax Studio Uninstall Safety Test"
      - DefaultGroupName      -> the test name (installs also pass /NOICONS)
      - DefaultDirName        -> a disposable folder
      - MyProfileDirName      -> a disposable profile under %LOCALAPPDATA%\PxUninstallSafetyTest

    The owner's real installation (production AppId registration, installed tree and Start Menu
    shortcuts) is fingerprinted before and after and must be unchanged.

    Cases (fixed script):
      1. Unowned files in a populated custom destination survive uninstall, including files
         added after installation inside installer-created folders; every installed file, the
         uninstaller and the registration are removed.
      2. A fresh destination is removed completely; nothing stale remains.
      3. Destinations equal to, inside, or a parent of the user-data folder are refused before
         anything is installed or registered.
      4. The user-data folder is byte-identical after install and uninstall.

    -ExpectUnsafe runs case 1 against an older script (for example the a46004a revision) and
    passes only when the PX-A01 data loss is reproduced. Use it to evidence the defect.
#>
[CmdletBinding()]
param(
    [string]$IssPath,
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
if (-not $WorkDir) { $WorkDir = Join-Path $root 'artifacts\uninstall-safety' }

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

if (Test-Path -LiteralPath $WorkDir) { Remove-Item -LiteralPath $WorkDir -Recurse -Force }
$null = New-Item -ItemType Directory -Path $WorkDir -Force
$WorkDir = (Resolve-Path -LiteralPath $WorkDir).Path
$productionBefore = Get-ProductionFingerprint

try {
    # ---- Test-only script --------------------------------------------------------------------
    $text = [IO.File]::ReadAllText($IssPath)
    $productionAppId = Get-PxInstallerAppId -RepoRoot $root
    $hasProfileGuard = $text -match '(?m)^#define MyProfileDirName "ParallaxStudio"\r?$'
    if (-not $hasProfileGuard -and -not $ExpectUnsafe) { throw "$IssPath has no MyProfileDirName definition (profile-overlap guard missing)." }

    $substitutions = [ordered]@{
        '(?m)^AppId=\{\{[0-9A-Fa-f-]+\}\r?$'                  = "AppId={$testAppId"
        '(?m)^#define MyAppName "Parallax Studio"\r?$'        = "#define MyAppName `"$testAppName`""
        '(?m)^DefaultGroupName=Parallax Studio\r?$'           = "DefaultGroupName=$testAppName"
        '(?m)^DefaultDirName=.*\r?$'                          = "DefaultDirName=$WorkDir\default-dir"
    }
    if ($hasProfileGuard) { $substitutions['(?m)^#define MyProfileDirName "ParallaxStudio"\r?$'] = "#define MyProfileDirName `"$testProfileRel`"" }
    foreach ($pattern in $substitutions.Keys) {
        $count = [regex]::Matches($text, $pattern).Count
        if ($count -ne 1) { throw "Test-script substitution matched $count times (expected 1): $pattern" }
        $text = [regex]::Replace($text, $pattern, ($substitutions[$pattern] -replace '\$', '$$$$'))
    }
    if ($text.Contains($productionAppId.Trim('{}'))) { throw 'Test script still contains the production AppId.' }
    $testIss = Join-Path (Split-Path -Parent $IssPath) '.uninstall-safety-test.iss'   # same folder: relative includes keep working
    [IO.File]::WriteAllText($testIss, $text, [Text.UTF8Encoding]::new($true))

    # ---- Synthetic payload ---------------------------------------------------------------------
    $stage = Join-Path $WorkDir 'stage'
    $payload = [ordered]@{
        'ParallaxStudio.App.exe'                           = 'synthetic app'
        'libmpv-2.dll'                                     = 'synthetic libmpv'
        'RELEASE-NOTES.md'                                 = '# synthetic'
        'dvd-host\ParallaxStudio.DvdPlaybackHost.exe'      = 'synthetic host'
        'dvd-probe\ParallaxStudio.DvdProbe.exe'            = 'synthetic probe'
        'licenses\mpv\Copyright'                           = 'synthetic license'
    }
    foreach ($rel in $payload.Keys) {
        $file = Join-Path $stage $rel
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force
        [IO.File]::WriteAllText($file, $payload[$rel])
    }
    $installedRel = @($payload.Keys | Where-Object { $_ -ne 'libmpv-2.dll' }) + 'libmpv-2.dll', 'dvd-host\libmpv-2.dll', 'dvd-probe\libmpv-2.dll', 'unins000.exe', 'unins000.dat'

    $outDir = Join-Path $WorkDir 'out'
    $icon = Join-Path $root 'src\ParallaxStudio.App\Assets\parallax-studio.ico'
    $isccLog = Join-Path $WorkDir 'iscc.log'
    & $iscc '/Q' "/O$outDir" '/FUninstallSafetyTest-Setup' '/DMyAppVersion=0.0-uninstall-safety' '/DMyFileVersion=0.0.0.0' "/DPublishDir=$stage" "/DIconFile=$icon" "/DOutputDir=$outDir" $testIss *> $isccLog
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE); see $isccLog" }
    $setup = Join-Path $outDir 'UninstallSafetyTest-Setup.exe'

    function Invoke-Setup([string]$Destination, [string]$Name) {
        $log = Join-Path $WorkDir "$Name-setup.log"
        $p = Start-Process -FilePath $setup -Wait -PassThru -ArgumentList @(
            '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', "/LOG=`"$log`"", "/DIR=`"$Destination`"")
        $p.ExitCode
    }
    function Invoke-Uninstall([string]$Destination, [string]$Name) {
        $u = Join-Path $Destination 'unins000.exe'
        $p = Start-Process -FilePath $u -Wait -PassThru -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$(Join-Path $WorkDir "$Name-uninstall.log")`""
        # The uninstaller hands off to a temporary copy; wait for it to finish.
        for ($i = 0; $i -lt 120 -and ((Test-Path -LiteralPath $u) -or (Test-Path -LiteralPath $uninstallKey)); $i++) { Start-Sleep -Milliseconds 250 }
        $p.ExitCode
    }
    function New-Sentinels([string]$Base, [string[]]$Relative) {
        foreach ($rel in $Relative) {
            $f = Join-Path $Base $rel
            $null = New-Item -ItemType Directory -Path (Split-Path -Parent $f) -Force
            [IO.File]::WriteAllText($f, "unowned sentinel: $rel $([guid]::NewGuid())")
        }
    }

    # Test user-data folder with typical content.
    New-Sentinels $testProfileDir @('settings.json', 'resume.json', 'cache\artwork\poster.jpg', 'logs\parallax.log')
    $profileBefore = Get-TreeFingerprint $testProfileDir

    # ---- Case 1: populated custom destination ------------------------------------------------------
    $dest1 = Join-Path $WorkDir 'shared-folder'
    $preExisting = @('unowned-before-install.txt', 'unowned-folder\keep.bin')
    New-Sentinels $dest1 $preExisting
    $exit = Invoke-Setup $dest1 'case1'
    $missing = @($installedRel | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dest1 $_)) })
    if ($exit -ne 0 -or $missing.Count -gt 0 -or -not (Test-Path -LiteralPath $uninstallKey)) {
        throw "Case 1 install did not complete (exit $exit, missing: $($missing -join ', '))"
    }
    $postInstall = @('user-added-after-install.txt', 'dvd-host\user-added-inside-owned-folder.txt')
    New-Sentinels $dest1 $postInstall
    $sentinels = $preExisting + $postInstall
    $sentinelPrints = @($sentinels | ForEach-Object { Get-PxSha256 (Join-Path $dest1 $_) })
    $exit = Invoke-Uninstall $dest1 'case1'
    $survivors = @(for ($i = 0; $i -lt $sentinels.Count; $i++) {
        $f = Join-Path $dest1 $sentinels[$i]
        if ((Test-Path -LiteralPath $f) -and (Get-PxSha256 $f) -eq $sentinelPrints[$i]) { $sentinels[$i] }
    })
    $leftovers = @($installedRel | Where-Object { Test-Path -LiteralPath (Join-Path $dest1 $_) })
    $registered = Test-Path -LiteralPath $uninstallKey

    if ($ExpectUnsafe) {
        $reproduced = $survivors.Count -lt $sentinels.Count
        Add-Result 'PX-A01 reproduction (unsafe script)' $reproduced ("uninstall exit $exit; unowned files deleted: {0} of {1} ({2})" -f ($sentinels.Count - $survivors.Count), $sentinels.Count, (@($sentinels | Where-Object { $_ -notin $survivors }) -join ', '))
    }
    else {
        Add-Result 'Case 1: unowned files survive uninstall' ($exit -eq 0 -and $survivors.Count -eq $sentinels.Count) ("uninstall exit $exit; {0} of {1} unowned files intact" -f $survivors.Count, $sentinels.Count)
        Add-Result 'Case 1: installer-owned files removed' ($leftovers.Count -eq 0 -and -not $registered) ("leftover owned files: {0}; registration present: {1}" -f $leftovers.Count, $registered)

        # ---- Case 2: fresh destination removed completely -------------------------------------
        $dest2 = Join-Path $WorkDir 'fresh-folder'
        $exit = Invoke-Setup $dest2 'case2'
        $installed = $exit -eq 0 -and (Test-Path -LiteralPath (Join-Path $dest2 'ParallaxStudio.App.exe'))
        $exit = Invoke-Uninstall $dest2 'case2'
        Add-Result 'Case 2: fresh install removed completely' ($installed -and $exit -eq 0 -and -not (Test-Path -LiteralPath $dest2) -and -not (Test-Path -LiteralPath $uninstallKey)) ("folder present after uninstall: {0}" -f (Test-Path -LiteralPath $dest2))

        # ---- Case 3: destinations overlapping the user-data folder are refused ------------------
        foreach ($target in @(
                @{ Name = 'equal';  Path = $testProfileDir },
                @{ Name = 'inside'; Path = (Join-Path $testProfileDir 'App') },
                @{ Name = 'parent'; Path = $testProfileParent })) {
            $before = Get-TreeFingerprint $testProfileParent
            $exit = Invoke-Setup $target.Path "case3-$($target.Name)"
            $after = Get-TreeFingerprint $testProfileParent
            $unchanged = ($before -join "`n") -eq ($after -join "`n")
            $noPayload = -not (Test-Path -LiteralPath (Join-Path $target.Path 'ParallaxStudio.App.exe'))
            $refusedInLog = (Get-Content -Raw -LiteralPath (Join-Path $WorkDir "case3-$($target.Name)-setup.log")) -match 'overlaps the Parallax Studio user-data folder'
            Add-Result "Case 3: refuse destination $($target.Name) to user data" ($exit -ne 0 -and $unchanged -and $noPayload -and $refusedInLog -and -not (Test-Path -LiteralPath $uninstallKey)) ("setup exit $exit; tree unchanged: $unchanged; diagnostic logged: $refusedInLog")
        }

        # ---- Case 4: user data preserved -----------------------------------------------------------
        $profileAfter = Get-TreeFingerprint $testProfileDir
        Add-Result 'Case 4: user-data folder unchanged' (($profileBefore -join "`n") -eq ($profileAfter -join "`n")) ("{0} files compared by SHA-256" -f $profileBefore.Count)
    }
}
finally {
    if ($testIss -and (Test-Path -LiteralPath $testIss)) { Remove-Item -LiteralPath $testIss -Force }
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
    script = $IssPath; mode = $(if ($ExpectUnsafe) { 'expect-unsafe' } else { 'regression' })
    testAppId = $testAppId; productionAppId = (Get-PxInstallerAppId -RepoRoot $root)
    passed = $results.Count - $failed.Count; failed = $failed.Count; results = $results
}
if ($ReportPath) { $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $ReportPath -Encoding utf8 }
if ($failed.Count) { Write-Host "Uninstall safety test FAILED: $($failed.Count) of $($results.Count) checks." -ForegroundColor Red; exit 1 }
Write-Host "Uninstall safety test passed: $($results.Count) of $($results.Count) checks." -ForegroundColor Green
