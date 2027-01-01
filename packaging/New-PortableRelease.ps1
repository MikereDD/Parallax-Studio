#Requires -Version 7.2
[CmdletBinding()]
param(
    # Verified public stage produced by Publish-ParallaxStudio.ps1.
    [string]$StageDir,
    # Build identity record for the stage (defaults to build-identity.json beside the stage).
    [string]$IdentityManifest,
    [string]$OutputDir,
    # Replace an existing portable ZIP of the same version.
    [switch]$Force
)

# Builds the portable ZIP from the verified public stage. The gate runs again first, so a
# stage that was altered after publishing is refused. Entries are written in ordinal path
# order with the source commit time, so the same stage always produces the same ZIP bytes.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$policy = Get-PxPolicy -RepoRoot $root
$versionInfo = Get-PxVersionInfo -RepoRoot $root
if ($versionInfo.Problems.Count -gt 0) { throw "Version metadata is inconsistent:`n  $($versionInfo.Problems -join "`n  ")" }
$version = $versionInfo.Version
if (-not $StageDir) { $StageDir = Join-Path $root "artifacts\package\$version\stage" }
if (-not $OutputDir) { $OutputDir = Join-Path $root "artifacts\release\$version" }

Assert-PxPublicStage -StageDir $StageDir -RepoRoot $root -Policy $policy -IdentityManifestPath $IdentityManifest
$StageDir = (Resolve-Path -LiteralPath $StageDir).Path
$release = Get-Content -LiteralPath (Join-Path $StageDir 'release-manifest.json') -Raw | ConvertFrom-Json
if ($release.version -ne $version) { throw "Stage version '$($release.version)' does not match VERSION '$version'." }

$names = Get-PxReleaseNames -Policy $policy -Version $version
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$zipPath = Join-Path $OutputDir $names.Portable
if (Test-Path -LiteralPath $zipPath) {
    if (-not $Force) { throw "Portable ZIP already exists: $zipPath (pass -Force to replace it)." }
    Remove-Item -LiteralPath $zipPath, "$zipPath.sha256" -Force -ErrorAction SilentlyContinue
}

$manifest = Get-PxStageManifest -StageDir $StageDir
$timestamp = [DateTimeOffset]::Parse($release.sourceCommitTimeUtc, [Globalization.CultureInfo]::InvariantCulture).ToUniversalTime()
$partial = "$zipPath.partial"
if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }

$archive = [IO.Compression.ZipFile]::Open($partial, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $manifest) {
        $zipEntry = $archive.CreateEntry($entry.path, [IO.Compression.CompressionLevel]::Optimal)
        $zipEntry.LastWriteTime = $timestamp
        $target = $zipEntry.Open()
        $source = [IO.File]::OpenRead((Join-Path $StageDir $entry.path))
        try { $source.CopyTo($target) }
        finally { $source.Dispose(); $target.Dispose() }
    }
}
finally { $archive.Dispose() }

# Re-open and prove the archive is exactly the stage before publishing it under its final name.
$differences = [Collections.Generic.List[string]]::new()
$archive = [IO.Compression.ZipFile]::OpenRead($partial)
try {
    $byName = @{}
    foreach ($zipEntry in $archive.Entries) {
        $stream = $zipEntry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
        finally { $stream.Dispose() }
        $byName[$zipEntry.FullName.ToLowerInvariant()] = $hash
    }
    foreach ($entry in $manifest) {
        $key = $entry.path.ToLowerInvariant()
        if (-not $byName.ContainsKey($key)) { $differences.Add("missing: $($entry.path)") }
        elseif ($byName[$key] -ne $entry.sha256) { $differences.Add("content differs: $($entry.path)") }
        $byName.Remove($key)
    }
    foreach ($extra in $byName.Keys) { $differences.Add("unexpected: $extra") }
}
finally { $archive.Dispose() }
if ($differences.Count -gt 0) {
    Remove-Item -LiteralPath $partial -Force
    throw "Portable ZIP verification failed:`n  $($differences -join "`n  ")"
}

Move-Item -LiteralPath $partial -Destination $zipPath
$hash = Write-PxChecksumFile -ArtifactPath $zipPath
Write-Host "Portable release: $zipPath" -ForegroundColor Green
Write-Host "  entries: $($manifest.Count) | SHA-256: $hash" -ForegroundColor DarkGray
$zipPath
