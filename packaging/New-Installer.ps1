#Requires -Version 7.2
[CmdletBinding()]
param(
    # Verified public stage produced by Publish-ParallaxStudio.ps1.
    [string]$StageDir,
    # Build identity record for the stage (defaults to build-identity.json beside the stage).
    [string]$IdentityManifest,
    [string]$OutputDir,
    [string]$InnoCompilerPath,
    # Replace an existing installer of the same version.
    [switch]$Force
)

# Compiles the Inno Setup installer from the verified public stage. The gate runs again
# before ISCC is invoked, and the stage manifest digest is recorded beside the build so the
# installer can be traced to the exact payload it was compiled from.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force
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

if ($InnoCompilerPath) {
    if (-not (Test-Path -LiteralPath $InnoCompilerPath -PathType Leaf)) { throw "The supplied Inno Setup compiler path does not exist: $InnoCompilerPath" }
    $iscc = (Resolve-Path -LiteralPath $InnoCompilerPath).Path
}
else {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    $iscc = @(
        if ($command) { $command.Source }
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
}
if (-not $iscc) { throw "Inno Setup 6 was not found. Install it with 'winget install --id JRSoftware.InnoSetup -e', or pass -InnoCompilerPath." }
Write-Host "Inno Setup compiler: $iscc" -ForegroundColor DarkGray

$names = Get-PxReleaseNames -Policy $policy -Version $version
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$installer = Join-Path $OutputDir $names.Installer
if (Test-Path -LiteralPath $installer) {
    if (-not $Force) { throw "Installer already exists: $installer (pass -Force to replace it)." }
    Remove-Item -LiteralPath $installer, "$installer.sha256" -Force -ErrorAction SilentlyContinue
}

$packageDir = Split-Path -Parent $StageDir
$log = Join-Path $packageDir 'logs\iscc.log'
New-Item -ItemType Directory -Path (Split-Path -Parent $log) -Force | Out-Null
$icon = Join-Path $root 'src\ParallaxStudio.App\Assets\parallax-studio.ico'
$iss = Join-Path $root 'installer\ParallaxStudio.iss'
$dirsInclude = Join-Path $packageDir 'installer-dirs.iss'
$null = Write-PxInstallerDirsInclude -StageDir $StageDir -Path $dirsInclude
$arguments = @(
    "/DMyAppVersion=$version",
    "/DMyFileVersion=$($versionInfo.FileVersion)",
    "/DPublishDir=$StageDir",
    "/DIconFile=$icon",
    "/DOutputDir=$OutputDir",
    "/DArchitecture=$($policy.runtime)",
    "/DStageDirsInclude=$dirsInclude",
    "/DLegacyList=$(Join-Path $root $policy.legacyFileList)",
    $iss
)
& $iscc @arguments *> $log
$exit = $LASTEXITCODE
if ($exit -ne 0) {
    Get-Content -LiteralPath $log -Tail 40 | Out-Host
    throw "Inno Setup compilation failed (exit $exit). Log: $log"
}
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Inno Setup completed, but the setup executable was not found: $installer" }

$hash = Write-PxChecksumFile -ArtifactPath $installer
$stageManifest = Get-PxStageManifest -StageDir $StageDir
$stageDigest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
    [Text.Encoding]::UTF8.GetBytes((($stageManifest | ForEach-Object { "$($_.sha256)  $($_.path)" }) -join "`n")))).ToLowerInvariant()
[ordered]@{
    installer         = $names.Installer
    sha256            = $hash
    version           = $version
    fileVersion       = $versionInfo.FileVersion
    stageDir          = $StageDir
    stageFiles        = $stageManifest.Count
    stageDigest       = $stageDigest
    sourceCommit      = $release.sourceCommit
    innoCompiler      = $iscc
    innoCompilerVersion = (Get-Item -LiteralPath $iscc).VersionInfo.FileVersion
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $packageDir 'installer-build.json') -Encoding utf8

Write-Host "Installer: $installer" -ForegroundColor Green
Write-Host "  SHA-256: $hash" -ForegroundColor DarkGray
$installer
