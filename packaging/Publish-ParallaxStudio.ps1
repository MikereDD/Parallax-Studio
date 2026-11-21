#Requires -Version 7.2
[CmdletBinding()]
param(
    # Packages uncommitted/untracked source for local iteration. The release manifest records
    # sourceDirty=true and Test-ReleaseArtifacts.ps1 refuses such a stage unless it is also
    # told to allow dirty source.
    [switch]$AllowDirtySource,
    [switch]$NoRestore
)

# Builds the verified public stage for Parallax Studio:
#   committed source snapshot -> isolated self-contained publish -> allowlisted stage -> gate.
# Development bin\ output is never read. The snapshot's native\ folder receives only the
# pinned libmpv-2.dll, so optional optical providers cannot enter through project Content
# globs, and the gate re-verifies the composed stage before it is returned.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force
$policy = Get-PxPolicy -RepoRoot $root
$versionInfo = Get-PxVersionInfo -RepoRoot $root
if ($versionInfo.Problems.Count -gt 0) {
    throw "Version metadata is inconsistent:`n  $($versionInfo.Problems -join "`n  ")"
}
$version = $versionInfo.Version

if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git is required to snapshot the source tree.' }
Push-Location $root
try {
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'git rev-parse HEAD failed.' }
    $statusLines = @(& git status --porcelain=v1 -uall)
    if ($LASTEXITCODE -ne 0) { throw 'git status failed.' }
    $dirty = $statusLines.Count -gt 0
    if ($dirty -and -not $AllowDirtySource) {
        throw "The working tree has uncommitted changes. Commit them or pass -AllowDirtySource for a local, non-release stage.`n$($statusLines -join "`n")"
    }
    $tracked = @(& git ls-files)
    if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed.' }
    if ($dirty) {
        $tracked += @(& git ls-files --others --exclude-standard)
        $tracked = @($tracked | Sort-Object -Unique)
    }
    $commitTimeUtc = (& git show -s --format=%cI HEAD).Trim()
}
finally { Pop-Location }

$packageRoot = Join-Path $root 'artifacts\package'
$work = Join-Path $packageRoot $version
$fullWork = [IO.Path]::GetFullPath($work)
if (-not $fullWork.StartsWith([IO.Path]::GetFullPath($packageRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to use a package work directory outside artifacts\package: $fullWork"
}
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
$source = Join-Path $work 'source'
$publish = Join-Path $work 'publish'
$stage = Join-Path $work 'stage'
$logs = Join-Path $work 'logs'
New-Item -ItemType Directory -Path $source, $publish, $stage, $logs -Force | Out-Null

Write-Host "Parallax Studio $($versionInfo.DisplayVersion) public stage" -ForegroundColor Cyan
Write-Host "Source: $commit$(if ($dirty) { ' (dirty working tree)' })" -ForegroundColor DarkGray

# 1. Source snapshot. Nothing under native\ is taken from the working tree except the pinned
#    libmpv; build outputs are ignored by git and therefore never copied.
foreach ($relative in $tracked) {
    if ($relative -like 'native/*' -or $relative -like 'artifacts/*') { continue }
    $from = Join-Path $root $relative
    if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { continue }
    $to = Join-Path $source $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $to) -Force | Out-Null
    Copy-Item -LiteralPath $from -Destination $to
}
$snapshotNative = Join-Path $source 'native'
New-Item -ItemType Directory -Path $snapshotNative -Force | Out-Null
foreach ($native in $policy.bundledNative) {
    $from = Join-Path $root "native\$($native.file)"
    if (-not (Test-Path -LiteralPath $from -PathType Leaf)) {
        throw "$($native.file) is missing. Run '.\build.ps1 -Bootstrap' to download the pinned $($native.id) build."
    }
    $hash = Get-PxSha256 $from
    if ($hash -ne $native.sha256) {
        throw "$($native.file) identity mismatch: expected SHA-256 $($native.sha256), found $hash. Refusing to package an unverified $($native.id) build."
    }
    Copy-Item -LiteralPath $from -Destination (Join-Path $snapshotNative $native.file)
}
$foreignNative = @(Get-ChildItem -LiteralPath $snapshotNative -File | Where-Object { @($policy.bundledNative.file) -notcontains $_.Name })
if ($foreignNative.Count -gt 0) { throw "Snapshot native folder contains unapproved files: $($foreignNative.Name -join ', ')" }

# 2. Isolated self-contained publish for every component.
foreach ($component in $policy.components) {
    $project = Join-Path $source $component.project
    $output = Join-Path $publish $component.id
    $log = Join-Path $logs "publish-$($component.id).log"
    $arguments = @(
        'publish', $project,
        '-c', 'Release',
        '-r', $policy.runtime,
        '--self-contained', 'true',
        '-o', $output,
        '-nologo',
        '-p:PublishSingleFile=false',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '-p:ContinuousIntegrationBuild=true',
        '-p:IncludeSourceRevisionInInformationalVersion=false'
    )
    if ($NoRestore) { $arguments += '--no-restore' }
    Write-Host "Publishing $($component.id)..." -ForegroundColor Gray
    & dotnet @arguments *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 40 | Out-Host
        throw "dotnet publish failed for $($component.id) (exit $LASTEXITCODE). Log: $log"
    }
}

# 3. Compose the stage from the allowlist only. Anything else in the raw publish output is
#    recorded and left behind.
$excluded = [Collections.Generic.List[object]]::new()
$runtimePacks = [ordered]@{}
foreach ($component in $policy.components) {
    $output = Join-Path $publish $component.id
    $allow = Get-PxComponentAllowlist -Component $component -Policy $policy -ComponentDir $output
    $target = if ($component.stagePath) { Join-Path $stage $component.stagePath } else { $stage }
    foreach ($relative in $allow.Keys) {
        $from = Join-Path $output $relative
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) {
            if ($allow[$relative].Optional) { continue }
            throw "Component '$($component.id)' declares '$relative' but publish did not produce it."
        }
        $to = Join-Path $target $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $to) -Force | Out-Null
        Copy-Item -LiteralPath $from -Destination $to
    }
    $allowLower = @($allow.Keys | ForEach-Object { $_.ToLowerInvariant() })
    Get-ChildItem -LiteralPath $output -Recurse -File | ForEach-Object {
        $relative = ConvertTo-PxRelativePath -Root $output -Path $_.FullName
        if ($allowLower -notcontains $relative.ToLowerInvariant()) {
            $excluded.Add([ordered]@{ component = $component.id; path = $relative; sha256 = (Get-PxSha256 $_.FullName) })
        }
    }

    $deps = Get-Content -LiteralPath (Join-Path $output "$($component.assembly).deps.json") -Raw | ConvertFrom-Json -AsHashtable
    foreach ($library in $deps['libraries'].Keys) {
        if ($library -like 'runtimepack.*') { $runtimePacks[$library] = $true }
    }
}

# 4. Public documents and notices.
foreach ($doc in $policy.rootDocuments) {
    $from = Join-Path $root $doc.source
    if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { throw "Release document is missing: $from" }
    Copy-Item -LiteralPath $from -Destination (Join-Path $stage $doc.target)
}
foreach ($dir in $policy.licenseDirectories) {
    $to = Join-Path $stage $dir.target
    New-Item -ItemType Directory -Path $to -Force | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $root $dir.source) -File | Copy-Item -Destination $to
}
$netcorePack = @($runtimePacks.Keys | Where-Object { $_ -like "runtimepack.$($policy.runtimePackNotices.package)/*" } | Select-Object -Unique)
$netcorePack = @($netcorePack | ForEach-Object { $_ } | Sort-Object -Unique)
if ($netcorePack.Count -eq 0) { throw 'Could not determine the .NET runtime pack used by the publish.' }
$packVersions = @($netcorePack | ForEach-Object { ($_ -split '/', 2)[1] } | Sort-Object -Unique)
if ($packVersions.Count -ne 1) { throw "Components were published against different .NET runtime packs: $($packVersions -join ', ')" }
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
$packDir = Join-Path $nugetRoot "$($policy.runtimePackNotices.package)\$($packVersions[0])"
$noticeTarget = Join-Path $stage $policy.runtimePackNotices.target
New-Item -ItemType Directory -Path $noticeTarget -Force | Out-Null
foreach ($file in $policy.runtimePackNotices.files) {
    $from = Join-Path $packDir $file
    if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { throw ".NET runtime notice not found: $from" }
    Copy-Item -LiteralPath $from -Destination (Join-Path $noticeTarget $file)
}

# 5. Deterministic release manifest (no build timestamp).
$manifest = [ordered]@{
    product                     = $policy.product
    version                     = $version
    fileVersion                 = $versionInfo.FileVersion
    runtime                     = $policy.runtime
    deployment                  = 'SelfContained'
    sourceCommit                = $commit
    sourceCommitTimeUtc         = $commitTimeUtc
    sourceDirty                 = $dirty
    executable                  = ($policy.components | Where-Object id -eq 'app').executable
    userData                    = $policy.userDataFolder
    runtimePacks                = @($runtimePacks.Keys | Sort-Object)
    bundledNative               = @($policy.bundledNative | ForEach-Object { [ordered]@{ file = $_.file; version = $_.version; sha256 = $_.sha256; upstream = $_.upstream } })
    excludedOptionalComponents  = @('MakeMKV', 'LibMMBD (libmmbd64.dll)', 'libaacs', 'libbdplus', 'libdvdcss')
}
[IO.File]::WriteAllText((Join-Path $stage 'release-manifest.json'), ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))

# 6. Build identity. Records the SHA-256 of every Parallax-built file (taken from the controlled
#    publish output), every document/license/notice (taken from its approved source) and the
#    generated release manifest. The gate requires the stage to match these identities exactly;
#    runtime-pack files and the pinned libmpv keep their own identity checks.
$identityFiles = [Collections.Generic.List[object]]::new()
function Add-Identity([string]$StageRelative, [string]$SourcePath, [string]$SourceLabel) {
    $sourceHash = Get-PxSha256 $SourcePath
    $stagedHash = Get-PxSha256 (Join-Path $stage $StageRelative)
    if ($sourceHash -ne $stagedHash) { throw "Staged '$StageRelative' differs from its approved source $SourceLabel." }
    $identityFiles.Add([ordered]@{ path = $StageRelative; sha256 = $sourceHash; source = $SourceLabel })
}
foreach ($component in $policy.components) {
    $output = Join-Path $publish $component.id
    $allow = Get-PxComponentAllowlist -Component $component -Policy $policy -ComponentDir $output
    foreach ($relative in $allow.Keys) {
        if ($allow[$relative].ExpectedSha256) { continue }   # runtime-pack or pinned native identity
        $from = Join-Path $output $relative
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { if ($allow[$relative].Optional) { continue }; throw "Missing publish output: $from" }
        $stageRelative = if ($component.stagePath) { "$($component.stagePath)/$relative" } else { $relative }
        Add-Identity $stageRelative $from "publish/$($component.id)/$relative"
    }
}
foreach ($doc in $policy.rootDocuments) { Add-Identity $doc.target (Join-Path $root $doc.source) $doc.source }
foreach ($dir in $policy.licenseDirectories) {
    Get-ChildItem -LiteralPath (Join-Path $root $dir.source) -File | ForEach-Object {
        Add-Identity "$($dir.target)/$($_.Name)" $_.FullName "$($dir.source)/$($_.Name)"
    }
}
foreach ($file in $policy.runtimePackNotices.files) {
    Add-Identity "$($policy.runtimePackNotices.target)/$file" (Join-Path $packDir $file) "$($policy.runtimePackNotices.package)/$($packVersions[0])/$file"
}
Add-Identity 'release-manifest.json' (Join-Path $stage 'release-manifest.json') 'generated by Publish-ParallaxStudio.ps1'
$identityPath = Join-Path $work 'build-identity.json'
[ordered]@{
    schemaVersion = 1
    version       = $version
    sourceCommit  = $commit
    sourceDirty   = $dirty
    files         = @($identityFiles | Sort-Object { $_.path })
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $identityPath -Encoding utf8

# 7. Gate. Refuses the stage on any violation.
$known = Get-PxKnownProviderHashes -RepoRoot $root -Policy $policy
Assert-PxPublicStage -StageDir $stage -RepoRoot $root -Policy $policy -KnownProviderHashes $known `
    -IdentityManifestPath $identityPath -ReportPath (Join-Path $work 'stage-verification.json')

$stageManifest = Get-PxStageManifest -StageDir $stage
[ordered]@{
    version           = $version
    sourceCommit      = $commit
    sourceDirty       = $dirty
    knownProviderHashes = $known.Count
    excludedFromPublish = @($excluded)
    files             = $stageManifest
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $work 'stage-manifest.json') -Encoding utf8

$totalMb = [math]::Round((($stageManifest | Measure-Object -Property size -Sum).Sum) / 1MB, 1)
Write-Host "Verified public stage: $stage" -ForegroundColor Green
Write-Host "  files: $($stageManifest.Count) | size: $totalMb MB | excluded from raw publish: $($excluded.Count) | known provider hashes checked: $($known.Count) | build identities: $($identityFiles.Count)" -ForegroundColor DarkGray
$stage
