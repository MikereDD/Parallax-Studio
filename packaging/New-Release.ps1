#Requires -Version 7.2
[CmdletBinding()]
param(
    [string]$InnoCompilerPath,
    # Local iteration only: package uncommitted source. The artifacts are marked dirty and the
    # verification accepts them only because this switch is passed through.
    [switch]$AllowDirtySource,
    # Replace existing artifacts of the same version in artifacts\release\<version>.
    [switch]$Force,
    [switch]$SkipInstaller,
    # Also run a silent per-user install/uninstall round trip of the installer.
    [switch]$InstallerRoundTrip,
    [switch]$NoRestore
)

# Full public packaging flow:
#   source snapshot -> verified public stage -> portable ZIP + installer
#   -> SHA256SUMS.txt -> contamination fixtures -> artifact verification.
# Nothing is published, tagged or uploaded.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force
$policy = Get-PxPolicy -RepoRoot $root
$version = (Get-PxVersionInfo -RepoRoot $root).Version
$names = Get-PxReleaseNames -Policy $policy -Version $version
$releaseDir = Join-Path $root "artifacts\release\$version"

if ($InstallerRoundTrip) {
    $existing = @(Get-PxExistingInstallation -RepoRoot $root)
    if ($existing.Count -gt 0) {
        throw "Installer round trip REFUSED before any build or install: an installation with this installer's AppId is already registered ($(($existing | ForEach-Object { "$($_.Key) -> $($_.InstallLocation)" }) -join '; ')). The round trip shares that AppId and would take over and then remove the registration. Nothing was changed. Uninstall it yourself first, or run without -InstallerRoundTrip."
    }
}

if ((Test-Path -LiteralPath $releaseDir) -and @(Get-ChildItem -LiteralPath $releaseDir -File).Count -gt 0) {
    if (-not $Force) { throw "Release folder already contains artifacts: $releaseDir (pass -Force to rebuild them)." }
    Get-ChildItem -LiteralPath $releaseDir -File | Remove-Item -Force
}

$stage = & (Join-Path $PSScriptRoot 'Publish-ParallaxStudio.ps1') -AllowDirtySource:$AllowDirtySource -NoRestore:$NoRestore
$stage = [string]@($stage)[-1]

& (Join-Path $PSScriptRoot 'New-PortableRelease.ps1') -StageDir $stage -OutputDir $releaseDir | Out-Null
if (-not $SkipInstaller) {
    & (Join-Path $PSScriptRoot 'New-Installer.ps1') -StageDir $stage -OutputDir $releaseDir -InnoCompilerPath $InnoCompilerPath | Out-Null
}

# GitHub-release style checksum list (sha256sum format, sorted by file name).
$artifacts = @($names.Installer, $names.Portable | Where-Object { Test-Path -LiteralPath (Join-Path $releaseDir $_) } | Sort-Object)
$lines = foreach ($name in $artifacts) { "$(Get-PxSha256 (Join-Path $releaseDir $name))  $name" }
[IO.File]::WriteAllText((Join-Path $releaseDir $names.Sums), (($lines -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))

& (Join-Path $PSScriptRoot 'Test-PublicStageGate.ps1') -StageDir $stage
if ($LASTEXITCODE -ne 0) { throw 'Contamination fixture suite failed.' }

if ($SkipInstaller) {
    Write-Warning 'Installer skipped; artifact verification requires the installer and was not run.'
    return
}
& (Join-Path $PSScriptRoot 'Test-ReleaseArtifacts.ps1') -StageDir $stage -ReleaseDir $releaseDir -AllowDirtySource:$AllowDirtySource -InstallerRoundTrip:$InstallerRoundTrip
if ($LASTEXITCODE -ne 0) { throw 'Release artifact verification failed.' }

Write-Host ''
Write-Host "Parallax Studio $version release artifacts: $releaseDir" -ForegroundColor Green
Get-Content -LiteralPath (Join-Path $releaseDir $names.Sums) | ForEach-Object { Write-Host "  $_" -ForegroundColor DarkGray }
