#Requires -Version 7.2
[CmdletBinding()]
param(
    [string]$StageDir,
    [string]$ReleaseDir,
    # Accept a stage built from a dirty working tree (local iteration only).
    [switch]$AllowDirtySource,
    # Silently install the installer into a disposable folder, compare the installed files
    # with the verified stage, then uninstall and confirm removal. Refused (check 11 fails,
    # nothing is changed) when an installation with the installer's AppId is registered.
    [switch]$InstallerRoundTrip,
    [string]$ReportPath
)

# Verifies the public release artifacts against the verified stage. Every check is recorded
# with an explicit PASS/FAIL and diagnostic; the script exits non-zero if any check fails.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$policy = Get-PxPolicy -RepoRoot $root
$versionInfo = Get-PxVersionInfo -RepoRoot $root
$version = $versionInfo.Version
if (-not $StageDir) { $StageDir = Join-Path $root "artifacts\package\$version\stage" }
if (-not $ReleaseDir) { $ReleaseDir = Join-Path $root "artifacts\release\$version" }
$names = Get-PxReleaseNames -Policy $policy -Version $version
$installer = Join-Path $ReleaseDir $names.Installer
$zip = Join-Path $ReleaseDir $names.Portable
$sums = Join-Path $ReleaseDir $names.Sums
$packageDir = Split-Path -Parent $StageDir

$results = [Collections.Generic.List[object]]::new()
function Invoke-Check([string]$Id, [string]$Name, [scriptblock]$Body) {
    $detail = $null
    try {
        $detail = & $Body
        $results.Add([pscustomobject]@{ id = $Id; name = $Name; passed = $true; detail = "$detail" })
        Write-Host ("PASS  {0,-4} {1}{2}" -f $Id, $Name, $(if ($detail) { " - $detail" } else { '' })) -ForegroundColor Green
    }
    catch {
        $results.Add([pscustomobject]@{ id = $Id; name = $Name; passed = $false; detail = $_.Exception.Message })
        Write-Host ("FAIL  {0,-4} {1} - {2}" -f $Id, $Name, $_.Exception.Message) -ForegroundColor Red
    }
}

$known = Get-PxKnownProviderHashes -RepoRoot $root -Policy $policy
$stageManifest = @()
$violations = @()
$providerRules = 'ProhibitedFileName', 'ProhibitedNamePattern', 'KnownProviderContent', 'ProviderContentMarker'

Invoke-Check '1' 'Public stage contains only approved files' {
    $script:violations = @(Test-PxPublicStage -StageDir $StageDir -RepoRoot $root -Policy $policy -KnownProviderHashes $known)
    $script:stageManifest = @(Get-PxStageManifest -StageDir $StageDir)
    if ($script:violations.Count -gt 0) {
        throw "$($script:violations.Count) violation(s): " + (($script:violations | Select-Object -First 10 | ForEach-Object { "[$($_.Rule)] $($_.Path)" }) -join '; ')
    }
    "$($script:stageManifest.Count) files, 0 violations, $($known.Count) known provider hashes checked"
}

Invoke-Check '2' 'No playback engine and no mpv license texts in the package' {
    $hits = @($script:stageManifest | Where-Object { $_.path -like '*libmpv*' -or $_.path -like 'licenses/mpv/*' })
    if ($hits.Count -gt 0) { throw "found: $(($hits.path) -join ', ')" }
    'libmpv is supplied by the user'
}

Invoke-Check '3' 'DVD playback host present' {
    foreach ($rel in 'dvd-host/ParallaxStudio.DvdPlaybackHost.exe', 'dvd-host/ParallaxStudio.DvdPlaybackHost.dll', 'dvd-host/ParallaxStudio.DvdPlaybackHost.runtimeconfig.json') {
        if (-not (Test-Path -LiteralPath (Join-Path $StageDir $rel) -PathType Leaf)) { throw "missing $rel" }
    }
    'dvd-host/ParallaxStudio.DvdPlaybackHost.exe'
}

Invoke-Check '4' 'DVD safety probe present' {
    foreach ($rel in 'dvd-probe/ParallaxStudio.DvdProbe.exe', 'dvd-probe/ParallaxStudio.DvdProbe.dll', 'dvd-probe/ParallaxStudio.DvdProbe.runtimeconfig.json') {
        if (-not (Test-Path -LiteralPath (Join-Path $StageDir $rel) -PathType Leaf)) { throw "missing $rel" }
    }
    'dvd-probe/ParallaxStudio.DvdProbe.exe'
}

Invoke-Check '5' 'Prohibited optical/provider libraries absent (stage and ZIP)' {
    $prohibited = @($policy.prohibitedFileNames | ForEach-Object { $_.ToLowerInvariant() })
    $hits = @($script:stageManifest | Where-Object {
        $leaf = ($_.path -split '/')[-1].ToLowerInvariant()
        ($prohibited -contains $leaf) -or @($policy.prohibitedNamePatterns | Where-Object { $leaf -like $_ }).Count -gt 0
    })
    if (Test-Path -LiteralPath $zip) {
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            $hits += @($archive.Entries | Where-Object {
                $leaf = $_.Name.ToLowerInvariant()
                ($prohibited -contains $leaf) -or @($policy.prohibitedNamePatterns | Where-Object { $leaf -like $_ }).Count -gt 0
            } | ForEach-Object { [pscustomobject]@{ path = "zip:$($_.FullName)" } })
        }
        finally { $archive.Dispose() }
    }
    if ($hits.Count -gt 0) { throw "found: $(($hits.path) -join ', ')" }
    "0 of $($prohibited.Count) prohibited names / $(@($policy.prohibitedNamePatterns).Count) patterns"
}

Invoke-Check '5a' 'No .NET runtime file (stage and ZIP) and only framework-dependent components' {
    $reference = Get-PxRuntimeReference -RepoRoot $root -Policy $policy
    $hits = @($script:stageManifest | Where-Object { Get-PxRuntimeFileReason -Path (Join-Path $StageDir $_.path) -Reference $reference -Hash $_.sha256 } | ForEach-Object path)
    if (Test-Path -LiteralPath $zip) {
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try { $hits += @($archive.Entries | Where-Object { $_.Name -and $reference.Names.Contains($_.Name) } | ForEach-Object { "zip:$($_.FullName)" }) }
        finally { $archive.Dispose() }
    }
    foreach ($component in $policy.components) {
        $hits += @(Get-PxDeploymentProblems -Component $component -Policy $policy -ComponentDir (Join-Path $StageDir $component.stagePath) | ForEach-Object { "$($component.id): $($_.Detail)" })
    }
    if ($hits.Count -gt 0) { throw "found: $($hits -join ', ')" }
    $release = Get-Content -LiteralPath (Join-Path $StageDir 'release-manifest.json') -Raw | ConvertFrom-Json
    if ($release.deployment -ne 'FrameworkDependent') { throw "release-manifest deployment '$($release.deployment)'" }
    if (-not (Test-Path -LiteralPath (Join-Path $StageDir 'WebView2Loader.dll') -PathType Leaf)) { throw 'WebView2Loader.dll is not beside the application' }
    "$($reference.Names.Count) names and $($reference.Hashes.Count) checksums; needs $($release.requiredRuntime)"
}

Invoke-Check '6' 'MakeMKV/LibMMBD material and markers absent' {
    $bad = @($script:violations | Where-Object Rule -in $providerRules)
    if ($bad.Count -gt 0) { throw (($bad | ForEach-Object { "[$($_.Rule)] $($_.Path)" }) -join '; ') }
    $hashHits = @($script:stageManifest | Where-Object { $known.ContainsKey($_.sha256) })
    if ($hashHits.Count -gt 0) { throw "known provider content: $($hashHits.path -join ', ')" }
    $sources = @($known.Values | ForEach-Object { ($_ -split ' \(')[0] } | Group-Object | ForEach-Object { "$($_.Name)=$($_.Count)" })
    "0 hash matches; reference set: $($sources -join ', ')"
}

Invoke-Check '7' 'Deliberately contaminated stage is rejected' {
    $ledger = Join-Path $packageDir 'gate-fixtures.json'
    if (-not (Test-Path -LiteralPath $ledger -PathType Leaf)) { throw "gate fixture ledger not found ($ledger); run packaging\Test-PublicStageGate.ps1" }
    $gate = Get-Content -LiteralPath $ledger -Raw | ConvertFrom-Json
    $stageDigestNow = (@($script:stageManifest | ForEach-Object { "$($_.sha256)  $($_.path)" }) -join "`n")
    $digestNow = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($stageDigestNow))).ToLowerInvariant()
    if ($gate.stageDigest -ne $digestNow) { throw 'gate fixture ledger was produced for a different stage; rerun Test-PublicStageGate.ps1' }
    if (-not $gate.passed) { throw "gate fixture suite failed: $($gate.failed) case(s)" }
    "$($gate.cases) fixture cases passed (ledger $ledger)"
}

Invoke-Check '8' 'License and notice files present' {
    $required = @($policy.requiredFiles | Where-Object { $_ -like 'licenses/*' -or $_ -in 'LICENSE.txt', 'THIRD-PARTY-NOTICES.md' })
    foreach ($rel in $required + 'RELEASE-NOTES.md', 'README.md') {
        $path = Join-Path $StageDir $rel
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) { throw "missing or empty: $rel" }
    }
    if (-not ((Get-Content -LiteralPath (Join-Path $StageDir 'LICENSE.txt') -TotalCount 5) -join "`n" -match 'Apache License')) { throw 'LICENSE.txt is not the Apache License' }
    "$($required.Count + 2) files"
}

Invoke-Check '9' 'Version metadata is correct' {
    if ($versionInfo.Problems.Count -gt 0) { throw ($versionInfo.Problems -join '; ') }
    $release = Get-Content -LiteralPath (Join-Path $StageDir 'release-manifest.json') -Raw | ConvertFrom-Json
    if ($release.version -ne $version) { throw "release-manifest version '$($release.version)'" }
    if ($release.fileVersion -ne $versionInfo.FileVersion) { throw "release-manifest fileVersion '$($release.fileVersion)'" }
    if ($release.sourceDirty -and -not $AllowDirtySource) { throw 'stage was built from a dirty working tree' }
    if ((Get-Content -LiteralPath (Join-Path $StageDir 'VERSION') -Raw).Trim() -ne $version) { throw 'staged VERSION differs' }
    foreach ($exe in 'ParallaxStudio.App.exe', 'dvd-host/ParallaxStudio.DvdPlaybackHost.exe', 'dvd-probe/ParallaxStudio.DvdProbe.exe') {
        foreach ($binary in $exe, ($exe -replace '\.exe$', '.dll')) {
            $info = (Get-Item -LiteralPath (Join-Path $StageDir $binary)).VersionInfo
            if ($info.ProductVersion -ne $version) { throw "$binary ProductVersion '$($info.ProductVersion)'" }
            if ($info.FileVersion -ne $versionInfo.FileVersion) { throw "$binary FileVersion '$($info.FileVersion)'" }
        }
    }
    $setupInfo = (Get-Item -LiteralPath $installer).VersionInfo
    if ($setupInfo.FileVersion.Trim() -ne $versionInfo.FileVersion) { throw "installer FileVersion '$($setupInfo.FileVersion)'" }
    if ($setupInfo.ProductVersion.Trim() -ne $version) { throw "installer ProductVersion '$($setupInfo.ProductVersion)'" }
    if ($setupInfo.CompanyName.Trim() -ne 'Typezer∅') { throw "installer CompanyName '$($setupInfo.CompanyName)'" }
    if ($setupInfo.ProductName.Trim() -ne $policy.product) { throw "installer ProductName '$($setupInfo.ProductName)'" }
    foreach ($artifact in $names.Installer, $names.Portable) { if (-not $artifact.Contains("-$version-")) { throw "artifact name lacks version: $artifact" } }
    "$version / $($versionInfo.FileVersion); source $($release.sourceCommit)$(if ($release.sourceDirty) { ' (dirty)' })"
}

Invoke-Check '10' 'Portable ZIP contents match the verified stage' {
    if (-not (Test-Path -LiteralPath $zip -PathType Leaf)) { throw "missing $zip" }
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    $differences = [Collections.Generic.List[string]]::new()
    try {
        $byName = @{}
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName.EndsWith('/')) { continue }
            $stream = $entry.Open()
            try { $byName[$entry.FullName.ToLowerInvariant()] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
            finally { $stream.Dispose() }
        }
        foreach ($file in $script:stageManifest) {
            $key = $file.path.ToLowerInvariant()
            if (-not $byName.ContainsKey($key)) { $differences.Add("missing $($file.path)") }
            elseif ($byName[$key] -ne $file.sha256) { $differences.Add("differs $($file.path)") }
            $byName.Remove($key)
        }
        foreach ($extra in $byName.Keys) { $differences.Add("unexpected $extra") }
    }
    finally { $archive.Dispose() }
    if ($differences.Count -gt 0) { throw (($differences | Select-Object -First 10) -join '; ') }
    "$($script:stageManifest.Count) entries byte-identical to stage"
}

Invoke-Check '11' 'Installer payload derives from the verified stage' {
    if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw "missing $installer" }
    $build = Get-Content -LiteralPath (Join-Path $packageDir 'installer-build.json') -Raw | ConvertFrom-Json
    $digestNow = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(
        (@($script:stageManifest | ForEach-Object { "$($_.sha256)  $($_.path)" }) -join "`n")))).ToLowerInvariant()
    if ($build.stageDigest -ne $digestNow) { throw 'installer was compiled from a different stage' }
    if ($build.sha256 -ne (Get-PxSha256 $installer)) { throw 'installer bytes differ from the recorded build' }
    if (-not $InstallerRoundTrip) { return "compiled from stage digest $($digestNow.Substring(0, 16))...; install round trip not requested" }

    # Guard: the round trip uses the real AppId. Refuse before changing anything when an
    # installation with that AppId is already registered for this user or machine.
    $existing = @(Get-PxExistingInstallation -RepoRoot $root)
    if ($existing.Count -gt 0) {
        throw "install round trip REFUSED before any change: existing installation registered under this AppId ($(($existing | ForEach-Object { "$($_.Key) -> $($_.InstallLocation)" }) -join '; ')). Nothing was installed or modified."
    }
    $target = Join-Path $packageDir 'roundtrip\install'
    $log = Join-Path $packageDir 'roundtrip\setup.log'
    if (Test-Path -LiteralPath (Split-Path -Parent $target)) { Remove-Item -LiteralPath (Split-Path -Parent $target) -Recurse -Force }
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    $p = Start-Process -FilePath $installer -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$target`"", "/LOG=`"$log`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "silent per-user install exited $($p.ExitCode); log $log" }
    $differences = @(Compare-PxTreeToManifest -Directory $target -Manifest $script:stageManifest -IgnoreRelativePaths 'unins000.exe', 'unins000.dat')
    $uninstaller = Join-Path $target 'unins000.exe'
    $u = Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(120)
    while ((Test-Path -LiteralPath $target) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
    if ($differences.Count -gt 0) { throw "installed tree differs from stage: $(($differences | Select-Object -First 10) -join '; ')" }
    if ($u.ExitCode -ne 0) { throw "silent uninstall exited $($u.ExitCode)" }
    if (Test-Path -LiteralPath $target) { throw "install folder still present after uninstall: $target" }
    if (@(Get-PxExistingInstallation -RepoRoot $root).Count -gt 0) { throw 'round-trip uninstall left an AppId registration behind' }
    "per-user install byte-identical to stage ($($script:stageManifest.Count) files); uninstall removed $target"
}

Invoke-Check '12' 'SHA-256 checksum files match the artifacts' {
    $lines = @()
    foreach ($artifact in $installer, $zip) {
        $actual = Get-PxSha256 $artifact
        $sidecar = "$artifact.sha256"
        if (-not (Test-Path -LiteralPath $sidecar -PathType Leaf)) { throw "missing $sidecar" }
        $expectedLine = "$actual  $([IO.Path]::GetFileName($artifact))"
        if ((Get-Content -LiteralPath $sidecar -Raw).Trim() -cne $expectedLine) { throw "sidecar mismatch: $sidecar" }
        $lines += $expectedLine
    }
    if (-not (Test-Path -LiteralPath $sums -PathType Leaf)) { throw "missing $sums" }
    $sumLines = @(Get-Content -LiteralPath $sums | Where-Object { $_.Trim() })
    $expectedSums = @($lines | Sort-Object { ($_ -split '  ', 2)[1] })
    if (($sumLines -join "`n") -cne ($expectedSums -join "`n")) { throw "$($names.Sums) does not match the artifacts" }
    $extra = @(Get-ChildItem -LiteralPath $ReleaseDir -File | Where-Object { $_.Name -notin @($names.Installer, $names.Portable, "$($names.Installer).sha256", "$($names.Portable).sha256", $names.Sums) })
    if ($extra.Count -gt 0) { throw "unexpected files in release folder: $($extra.Name -join ', ')" }
    ($lines | ForEach-Object { $_.Substring(0, 16) + '...  ' + ($_ -split '  ', 2)[1] }) -join '; '
}

$failed = @($results | Where-Object { -not $_.passed })
if (-not $ReportPath) { $ReportPath = Join-Path $packageDir 'release-verification.json' }
[ordered]@{
    version   = $version
    stageDir  = $StageDir
    releaseDir = $ReleaseDir
    passed    = ($failed.Count -eq 0)
    checks    = $results.Count
    failed    = $failed.Count
    results   = $results
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $ReportPath -Encoding utf8

Write-Host ''
if ($failed.Count -gt 0) {
    Write-Host "Release verification FAILED: $($failed.Count) of $($results.Count) checks." -ForegroundColor Red
    exit 1
}
Write-Host "Release verification passed: $($results.Count) of $($results.Count) checks. Report: $ReportPath" -ForegroundColor Green
