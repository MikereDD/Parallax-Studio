#Requires -Version 7.2
[CmdletBinding()]
param(
    # Module under test. Point it at an older revision to see which checks that revision fails.
    [string]$ModulePath,
    [string]$ReportPath
)

# Regression test for the development-version to Windows file-version mapping. It builds nothing
# and installs nothing; the metadata checks use a small synthetic source tree under artifacts.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $ModulePath) { $ModulePath = Join-Path $PSScriptRoot 'ParallaxPackaging.psm1' }
Import-Module (Resolve-Path -LiteralPath $ModulePath).Path -Force
$hasConverter = [bool](Get-Command ConvertTo-PxFileVersion -ErrorAction SilentlyContinue)

$fixture = Join-Path (Split-Path -Parent $PSScriptRoot) "artifacts\px-version-$([guid]::NewGuid().ToString('N'))"
$projects = 'ParallaxStudio.App', 'ParallaxStudio.DvdPlaybackHost', 'ParallaxStudio.DvdProbe'
$utf8 = [Text.UTF8Encoding]::new($false)

function Set-FixtureVersion([string]$Version, [string]$FileVersion) {
    foreach ($dir in @('src\ParallaxStudio.Core') + @($projects | ForEach-Object { "src\$_" })) {
        $null = [IO.Directory]::CreateDirectory((Join-Path $fixture $dir))
    }
    [IO.File]::WriteAllText((Join-Path $fixture 'VERSION'), "$Version`r`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $fixture 'src\ParallaxStudio.Core\AppIdentity.cs'), "public const string Version = `"$Version`";", $utf8)
    foreach ($project in $projects) {
        [IO.File]::WriteAllText((Join-Path $fixture "src\$project\$project.csproj"),
            "<Project><PropertyGroup><FileVersion>$FileVersion</FileVersion><InformationalVersion>$Version</InformationalVersion></PropertyGroup></Project>", $utf8)
    }
}

# Older revisions have no converter; read their result through the metadata reader instead.
function Get-Mapped([string]$Version) {
    if ($hasConverter) { return ConvertTo-PxFileVersion -Version $Version }
    Set-FixtureVersion $Version '0.0.0.0'
    return (Get-PxVersionInfo -RepoRoot $fixture).FileVersion
}
function Get-Refusal([string]$Version) {
    try { $null = Get-Mapped $Version; return $null } catch { return $_.Exception.Message }
}

$results = [Collections.Generic.List[object]]::new()
function Invoke-Check([string]$Name, [scriptblock]$Body) {
    try { $detail = & $Body; $passed = $true } catch { $detail = $_.Exception.Message; $passed = $false }
    $results.Add([pscustomobject]@{ name = $Name; passed = $passed; detail = "$detail" })
    Write-Host ("{0}  {1} - {2}" -f $(if ($passed) { 'PASS' } else { 'FAIL' }), $Name, $detail) -ForegroundColor $(if ($passed) { 'Green' } else { 'Red' })
}

# The documented arithmetic, written independently of the module, enumerated over every supported
# version in ascending order. A strictly increasing sequence is both ordered and free of duplicates.
Add-Type -TypeDefinition @'
using System;
public static class PxVersionDomain {
    public static long Key(int a, int b, int c, int d) {
        bool next = a > 5 || (a == 5 && b >= 10);
        if (!next && (b > 9 || c > 9 || d > 9)) return -1;
        long build = next ? a * 100 + b : 0;
        long revision = next ? c * 100 + d : a * 1000 + b * 100 + c * 10 + d;
        return build * 65536 + revision;
    }
    public static string Verify() {
        long last = 0, issued = 0, extended = 0; int maxBuild = 0, maxRevision = 0;
        for (int a = 0; a <= 99; a++) for (int b = 0; b <= 99; b++)
        for (int c = 0; c <= 99; c++) for (int d = 0; d <= 99; d++) {
            if (a + b + c + d == 0) continue;
            long key = Key(a, b, c, d);
            if (key < 0) continue;
            if (key <= last) throw new Exception("not increasing at " + a + "." + b + "." + c + "." + d);
            last = key;
            int build = (int)(key / 65536), revision = (int)(key % 65536);
            if (build == 0) issued++; else extended++;
            maxBuild = Math.Max(maxBuild, build); maxRevision = Math.Max(maxRevision, revision);
        }
        if (maxBuild > 65535 || maxRevision > 65535) throw new Exception("field out of range");
        return issued + " issued-scheme + " + extended + " extended versions strictly increasing; largest fields " + maxBuild + " / " + maxRevision;
    }
}
'@

function Get-Canonical([int]$A, [int]$B, [int]$C, [int]$D) {
    $parts = [Collections.Generic.List[int]]::new([int[]]($A, $B, $C, $D))
    while ($parts.Count -gt 1 -and $parts[$parts.Count - 1] -eq 0) { $parts.RemoveAt($parts.Count - 1) }
    return "1.0-dev.$($parts -join '.')"
}
function Assert-MatchesModel([int]$A, [int]$B, [int]$C, [int]$D) {
    $version = Get-Canonical $A $B $C $D
    $key = [PxVersionDomain]::Key($A, $B, $C, $D)
    $expected = "1.0.$([Math]::Floor($key / 65536)).$($key % 65536)"
    $actual = Get-Mapped $version
    if ($actual -cne $expected) { throw "$version mapped to $actual, expected $expected" }
}

try {
    Invoke-Check 'Issued versions keep their numeric identity' {
        # Every version whose shipped or committed file version followed the issued scheme.
        $issued = [ordered]@{ '5.3.1.1' = 5311; '5.3.1.2' = 5312; '5.3.2' = 5320; '5.4' = 5400; '5.4.2.1' = 5421; '5.5.3.1' = 5531
            '5.5.5' = 5550; '5.5.6' = 5560; '5.6' = 5600; '5.7' = 5700; '5.8' = 5800; '5.9' = 5900 }
        foreach ($key in $issued.Keys) {
            $actual = Get-Mapped "1.0-dev.$key"
            if ($actual -cne "1.0.0.$($issued[$key])") { throw "1.0-dev.$key mapped to $actual, issued as 1.0.0.$($issued[$key])" }
        }
        "$($issued.Count) versions"
    }

    Invoke-Check 'Transition and multi-digit versions sort in version order' {
        $ordered = '5.6', '5.8', '5.9', '5.9.1', '5.9.9.9', '5.10', '5.10.0.1', '5.10.1', '5.10.2', '5.10.10', '5.11', '5.99.99.99', '6', '6.0.1', '6.1', '6.10', '7', '10', '10.1', '99.99.99.99'
        $previous = [version]'0.0.0.0'
        foreach ($entry in $ordered) {
            $current = [version](Get-Mapped "1.0-dev.$entry")
            if ($current -le $previous) { throw "1.0-dev.$entry ($current) does not sort above $previous" }
            $previous = $current
        }
        if ((Get-Mapped '1.0-dev.5.10') -cne '1.0.510.0') { throw "1.0-dev.5.10 mapped to $(Get-Mapped '1.0-dev.5.10')" }
        "$($ordered.Count) versions, 5.9 = $(Get-Mapped '1.0-dev.5.9'), 5.10 = $(Get-Mapped '1.0-dev.5.10')"
    }

    Invoke-Check 'Whole supported domain is ordered, unique and within Windows field limits' { [PxVersionDomain]::Verify() }

    Invoke-Check 'Module matches the verified arithmetic' {
        if (-not $hasConverter) { throw 'ConvertTo-PxFileVersion is missing' }
        $count = 0
        # Every issued-scheme version, one by one.
        foreach ($n in 1..5999) {
            Assert-MatchesModel ([Math]::Floor($n / 1000)) ([Math]::Floor($n / 100) % 10) ([Math]::Floor($n / 10) % 10) ($n % 10); $count++
        }
        # Above the boundary the third field depends only on A.B and the fourth only on C.D:
        # every A.B pair, then every C.D pair at both ends of the extended range.
        foreach ($a in 5..99) { foreach ($b in $(if ($a -eq 5) { 10 } else { 0 })..99) { Assert-MatchesModel $a $b 0 0; Assert-MatchesModel $a $b 99 99; $count += 2 } }
        foreach ($c in 0..99) { foreach ($d in 0..99) { Assert-MatchesModel 5 10 $c $d; Assert-MatchesModel 99 99 $c $d; $count += 2 } }
        "$count module results"
    }

    Invoke-Check 'Malformed and unsupported versions are refused' {
        $refused = [ordered]@{
            'is not a supported development version' = '', ' ', '5.10', '1.0', '1.0-dev', '1.0-dev.', '1.0-dev.5.', '1.0-dev..5', '1.0-dev.5..1', '1.0-dev.05', '1.0-dev.5.010', '1.0-dev.5.00',
                '1.0-dev.5.100', '1.0-dev.100', '1.0-dev.5.65536', '1.0-dev.5.99999999999', '1.0-dev.5.9.1.2.3', '1.0-dev.5.-1', '1.0-dev.5.+1', '1.0-dev.5.a', '1.0-dev.5.9-rc1', '1.1-dev.5.9', '2.0-dev.1',
                'v1.0-dev.5.9', '1.0-DEV.5.9', '1.0-dev.5.9 ', ' 1.0-dev.5.9', "1.0-dev.5.9`n", "1.0-dev.5.$([char]0x0669)", '1.0-dev.5,9'
            'is not canonical' = '1.0-dev.0', '1.0-dev.5.0', '1.0-dev.5.9.0', '1.0-dev.5.9.0.0', '1.0-dev.5.10.0', '1.0-dev.5.10.1.0', '1.0-dev.6.0'
            'keep the issued numeric scheme' = '1.0-dev.4.10', '1.0-dev.5.9.10', '1.0-dev.5.9.1.10', '1.0-dev.5.1.10', '1.0-dev.0.10'
        }
        $count = 0
        foreach ($reason in $refused.Keys) {
            foreach ($text in $refused[$reason]) {
                $message = Get-Refusal $text
                if (-not $message) { throw "'$text' was accepted as $(Get-Mapped $text)" }
                if (-not $message.Contains($reason)) { throw "'$text' was refused for another reason: $message" }
                $count++
            }
        }
        "$count inputs"
    }

    Invoke-Check 'Source metadata must agree with VERSION' {
        foreach ($case in @(@('1.0-dev.5.9', '1.0.0.5900'), @('1.0-dev.5.10', '1.0.510.0'), @('1.0-dev.5.10.2.3', '1.0.510.203'))) {
            Set-FixtureVersion $case[0] $case[1]
            $info = Get-PxVersionInfo -RepoRoot $fixture
            if ($info.Problems.Count -ne 0 -or $info.Version -cne $case[0] -or $info.FileVersion -cne $case[1]) { throw "$($case[0]): $($info.FileVersion) $($info.Problems -join '; ')" }
        }
        # The number that simply allowing more digits in the old scheme would have produced.
        Set-FixtureVersion '1.0-dev.5.10' '1.0.0.5100'
        $problems = @((Get-PxVersionInfo -RepoRoot $fixture).Problems)
        if ($problems.Count -ne 3) { throw "expected 3 FileVersion problems, found $($problems.Count)" }
        '3 consistent trees accepted; regressed 1.0.0.5100 reported for all 3 projects'
    }

    Invoke-Check 'Repository version is supported and consistent' {
        $info = Get-PxVersionInfo -RepoRoot (Split-Path -Parent $PSScriptRoot)
        if ($info.Problems.Count -gt 0) { throw ($info.Problems -join '; ') }
        "$($info.Version) = $($info.FileVersion)"
    }
}
finally {
    # A folder that cannot be removed must not hide the result.
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $fixture) { Write-Warning "The work folder could not be removed: $fixture" }
}

$failed = @($results | Where-Object { -not $_.passed })
if ($ReportPath) {
    [ordered]@{ module = $ModulePath; checks = $results.Count; failed = $failed.Count; results = $results } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $ReportPath -Encoding utf8
}
Write-Host ''
if ($failed.Count -gt 0) { Write-Host "Version mapping test FAILED: $($failed.Count) of $($results.Count) checks." -ForegroundColor Red; exit 1 }
Write-Host "Version mapping test passed: $($results.Count) of $($results.Count) checks." -ForegroundColor Green
