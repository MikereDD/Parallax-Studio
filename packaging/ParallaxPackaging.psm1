# Parallax Studio public packaging policy and contamination gate.
#
# Every public artifact (portable ZIP, installer) is produced from a verified public stage.
# The stage is assembled from an explicit allowlist derived from each component's published
# deps.json plus a small set of policy-declared files. Test-PxPublicStage re-derives that
# allowlist from the stage itself and fails closed on anything unexplained, prohibited, or of
# uncertain identity. Development output (bin\) is never trusted: a user can keep optical-disc
# libraries there. Packages are framework-dependent and must not contain any .NET runtime file.

Set-StrictMode -Version Latest

function Get-PxRepoRoot {
    return (Split-Path -Parent $PSScriptRoot)
}

function Get-PxPolicy {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $path = Join-Path $RepoRoot 'packaging\public-release-policy.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Packaging policy not found: $path" }
    return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json)
}

function Get-PxSha256 {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function ConvertTo-PxRelativePath {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Path)
    $rel = [IO.Path]::GetRelativePath($Root, $Path)
    return $rel.Replace('\', '/')
}

# Maps a canonical development version to its numeric Windows file version. This is the only
# place the mapping is defined; docs\PACKAGING.md documents it and Test-VersionMapping.ps1 checks it.
#
# Syntax: 1.0-dev.A[.B[.C[.D]]], each component 0-99 without a leading zero. Omitted components
# count as 0, so a trailing .0 is refused: it would name the same number as the shorter form.
#   below 5.10 (issued scheme)  1.0.0.ABCD             5.9 -> 1.0.0.5900   (B, C, D single-digit)
#   5.10 and later              1.0.(A*100+B).(C*100+D) 5.10 -> 1.0.510.0
# The third field is 0 before the boundary and at least 510 after it, so numeric order follows
# version order across it, and no field exceeds 9999 (Windows allows 65535).
function ConvertTo-PxFileVersion {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Version)

    if ($Version -cnotmatch '\A1\.0-dev\.((?:0|[1-9][0-9]?)(?:\.(?:0|[1-9][0-9]?)){0,3})\z') {
        throw "VERSION '$Version' is not a supported development version. Expected 1.0-dev.A[.B[.C[.D]]] with components 0-99 and no leading zeros."
    }
    [int[]]$given = $Matches[1] -split '\.'
    if ($given[-1] -eq 0) {
        throw "VERSION '$Version' is not canonical: remove the trailing .0 component (omitted components already count as 0; 1.0-dev.0 is not a version)."
    }
    $a, $b, $c, $d = $given + (@(0) * (4 - $given.Count))

    if ($a -gt 5 -or ($a -eq 5 -and $b -ge 10)) {
        return "1.0.$($a * 100 + $b).$($c * 100 + $d)"
    }
    if ($b -gt 9 -or $c -gt 9 -or $d -gt 9) {
        throw "VERSION '$Version' is not supported: versions below 1.0-dev.5.10 keep the issued numeric scheme, which has no room for multi-digit components."
    }
    return "1.0.0.$($a * 1000 + $b * 100 + $c * 10 + $d)"
}

# Reads VERSION and verifies that every version-bearing source location agrees with it.
function Get-PxVersionInfo {
    param([Parameter(Mandatory)][string]$RepoRoot)

    $versionFile = Join-Path $RepoRoot 'VERSION'
    if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) { throw "VERSION file not found: $versionFile" }
    $version = (Get-Content -LiteralPath $versionFile -Raw).Trim()
    $fileVersion = ConvertTo-PxFileVersion -Version $version

    $problems = [Collections.Generic.List[string]]::new()
    $identity = Join-Path $RepoRoot 'src\ParallaxStudio.Core\AppIdentity.cs'
    $identityText = Get-Content -LiteralPath $identity -Raw
    if ($identityText -notmatch 'public const string Version = "([^"]+)";') {
        $problems.Add("AppIdentity.Version was not found in $identity")
    }
    elseif ($Matches[1] -ne $version) {
        $problems.Add("AppIdentity.Version is '$($Matches[1])' but VERSION is '$version'")
    }

    foreach ($project in 'src\ParallaxStudio.App\ParallaxStudio.App.csproj',
                         'src\ParallaxStudio.DvdPlaybackHost\ParallaxStudio.DvdPlaybackHost.csproj',
                         'src\ParallaxStudio.DvdProbe\ParallaxStudio.DvdProbe.csproj') {
        [xml]$xml = Get-Content -LiteralPath (Join-Path $RepoRoot $project) -Raw
        $info = @($xml.SelectNodes('/Project/PropertyGroup/InformationalVersion') | ForEach-Object { $_.InnerText.Trim() })
        $file = @($xml.SelectNodes('/Project/PropertyGroup/FileVersion') | ForEach-Object { $_.InnerText.Trim() })
        if ($info.Count -ne 1 -or $info[0] -ne $version) { $problems.Add("$project InformationalVersion is '$($info -join ',')' but VERSION is '$version'") }
        if ($file.Count -ne 1 -or $file[0] -ne $fileVersion) { $problems.Add("$project FileVersion is '$($file -join ',')' but expected '$fileVersion'") }
    }

    return [pscustomobject]@{
        Version        = $version
        DisplayVersion = "v$version"
        FileVersion    = $fileVersion
        Problems       = @($problems)
    }
}

# Classifies a file as NotPE, Native, or Managed (has a CLI header).
function Get-PxPeKind {
    param([Parameter(Mandatory)][string]$Path)
    $stream = [IO.File]::OpenRead($Path)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        if ($stream.Length -lt 64) { return 'NotPE' }
        if ($reader.ReadUInt16() -ne 0x5A4D) { return 'NotPE' }
        $stream.Position = 0x3C
        $peOffset = $reader.ReadInt32()
        if ($peOffset -le 0 -or ($peOffset + 26) -gt $stream.Length) { return 'NotPE' }
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x00004550) { return 'NotPE' }
        $optional = $peOffset + 24
        $stream.Position = $optional
        $magic = $reader.ReadUInt16()
        $directories = switch ($magic) { 0x20b { $optional + 112 } 0x10b { $optional + 96 } default { -1 } }
        if ($directories -lt 0) { return 'NotPE' }
        $stream.Position = $directories - 4
        if ($reader.ReadUInt32() -lt 15) { return 'Native' }
        $stream.Position = $directories + (14 * 8)
        $rva = $reader.ReadUInt32()
        $size = $reader.ReadUInt32()
        if ($rva -ne 0 -and $size -ne 0) { return 'Managed' }
        return 'Native'
    }
    finally { $stream.Dispose() }
}

# Returns the markers (ASCII or UTF-16LE) present in a file.
function Find-PxContentMarkers {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string[]]$Markers)
    $text = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($Path))
    $found = foreach ($marker in $Markers) {
        $wide = -join ($marker.ToCharArray() | ForEach-Object { "$_`0" })
        if ($text.Contains($marker, [StringComparison]::Ordinal) -or $text.Contains($wide, [StringComparison]::Ordinal)) { $marker }
    }
    return @($found)
}

# Hashes of known playback-engine and optical-provider material: the libmpv builds named in the
# policy, and what is available on this machine. Any stage file with one of these hashes is
# rejected regardless of its name.
function Get-PxKnownProviderHashes {
    param([Parameter(Mandatory)][string]$RepoRoot, [Parameter(Mandatory)]$Policy)

    $known = @{}
    function Add-Known([string]$Hash, [string]$Source) {
        if ([string]::IsNullOrWhiteSpace($Hash)) { return }
        $key = $Hash.Trim().ToLowerInvariant()
        if (-not $known.ContainsKey($key)) { $known[$key] = $Source }
    }

    foreach ($entry in $Policy.prohibitedContentHashes) {
        if ($entry.sha256 -notmatch '^[0-9a-f]{64}$') { throw "Packaging policy has an invalid prohibited hash: $($entry.sha256)" }
        Add-Known $entry.sha256 $entry.source
    }

    foreach ($name in 'libmpv-2.dll', 'libaacs.dll', 'libbdplus.dll', 'libdvdcss-2.dll') {
        $file = Join-Path $RepoRoot "native\$name"
        if (Test-Path -LiteralPath $file -PathType Leaf) { Add-Known (Get-PxSha256 $file) "local native\$name" }
    }

    $lock = Join-Path $RepoRoot 'native-dependencies.lock.json'
    if (Test-Path -LiteralPath $lock -PathType Leaf) {
        foreach ($dep in (Get-Content -LiteralPath $lock -Raw | ConvertFrom-Json).dependencies) {
            if ($dep.PSObject.Properties['outputSha256']) {
                Add-Known $dep.outputSha256 "native-dependencies.lock.json:$($dep.id)"
            }
        }
    }

    foreach ($variable in 'PARALLAX_STUDIO_LIBMMBD', 'PARALLAX_STUDIO_LIBMPV') {
        $configured = [Environment]::GetEnvironmentVariable($variable)
        if (-not [string]::IsNullOrWhiteSpace($configured) -and (Test-Path -LiteralPath $configured -PathType Leaf)) {
            Add-Known (Get-PxSha256 $configured) "$variable ($configured)"
        }
    }

    foreach ($folder in $Policy.makeMkvInstallFolders) {
        $expanded = [Environment]::ExpandEnvironmentVariables($folder)
        if ($expanded -match '%' -or -not (Test-Path -LiteralPath $expanded -PathType Container)) { continue }
        Get-ChildItem -LiteralPath $expanded -Recurse -File -Include '*.dll', '*.exe' -ErrorAction SilentlyContinue |
            ForEach-Object { Add-Known (Get-PxSha256 $_.FullName) "MakeMKV installation ($($_.FullName))" }
    }

    # Development outputs: staging markers record the LibMMBD hash, and prohibited files left
    # there by build.ps1 are hashed directly.
    $prohibited = @($Policy.prohibitedFileNames)
    foreach ($tree in 'src', 'tests') {
        $treePath = Join-Path $RepoRoot $tree
        if (-not (Test-Path -LiteralPath $treePath)) { continue }
        Get-ChildItem -LiteralPath $treePath -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\bin\\' -and $prohibited -contains $_.Name.ToLowerInvariant() } |
            ForEach-Object {
                if ($_.Name -eq 'libmmbd.staged') {
                    foreach ($line in Get-Content -LiteralPath $_.FullName) {
                        if ($line -match '^sha256=([0-9a-fA-F]{64})$') { Add-Known $Matches[1] "libmmbd.staged marker ($($_.FullName))" }
                    }
                }
                else { Add-Known (Get-PxSha256 $_.FullName) "development output ($($_.FullName))" }
            }
    }

    return $known
}

$script:PxHashCache = @{}
function Get-PxCachedSha256 {
    param([Parameter(Mandatory)][string]$Path)
    $key = $Path.ToLowerInvariant()
    if (-not $script:PxHashCache.ContainsKey($key)) { $script:PxHashCache[$key] = Get-PxSha256 $Path }
    return $script:PxHashCache[$key]
}

function Get-PxNuGetRoot {
    if ($env:NUGET_PACKAGES) { return $env:NUGET_PACKAGES }
    return (Join-Path $HOME '.nuget\packages')
}

# Files declared by a published deps.json: relative path -> @{ Kind; Library }.
function Get-PxDepsFiles {
    param([Parameter(Mandatory)][string]$DepsPath)
    $deps = Get-Content -LiteralPath $DepsPath -Raw | ConvertFrom-Json -AsHashtable
    $target = $deps['targets'][$deps['runtimeTarget']['name']]
    if ($null -eq $target) { throw "deps.json runtime target was not found: $DepsPath" }
    $files = @{}
    foreach ($libraryName in $target.Keys) {
        $library = $target[$libraryName]
        foreach ($kind in 'runtime', 'native') {
            if ($library.ContainsKey($kind)) {
                foreach ($asset in $library[$kind].Keys) {
                    $files[[IO.Path]::GetFileName($asset)] = [pscustomobject]@{ Kind = $kind; Library = $libraryName }
                }
            }
        }
        if ($library.ContainsKey('resources')) {
            foreach ($asset in $library['resources'].Keys) {
                $locale = $library['resources'][$asset]['locale']
                $files["$locale/$([IO.Path]::GetFileName($asset))"] = [pscustomobject]@{ Kind = 'resources'; Library = $libraryName }
            }
        }
    }
    return $files
}

# What identifies a .NET runtime file: the names and checksums of the files that self-contained
# versions of Parallax Studio shipped, the checksums of the runtimes installed here and of restored
# runtime packs, and the original names in the version information of the native files.
$script:PxRuntimeReference = $null
function Get-PxRuntimeReference {
    param([Parameter(Mandatory)][string]$RepoRoot, [Parameter(Mandatory)]$Policy)
    if ($script:PxRuntimeReference) { return $script:PxRuntimeReference }
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $hashes = @{}
    $list = Join-Path $RepoRoot $Policy.legacyFileList
    foreach ($line in [IO.File]::ReadAllLines($list)) {
        if ($line -cnotmatch '^([0-9a-f]{64}) ([nmx]) (.+)$') { throw "Unreadable line in ${list}: $line" }
        if ($Matches[2] -eq 'x') { continue }
        $null = $names.Add([IO.Path]::GetFileName($Matches[3]))
        $hashes[$Matches[1]] = "runtime file of earlier packages ($($Matches[3]))"
    }
    if ($names.Count -lt 100) { throw "The list of runtime files is incomplete: $list" }
    $folders = @(
        foreach ($framework in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
            Join-Path $env:ProgramFiles "dotnet\shared\$framework"
            Join-Path (Get-PxNuGetRoot) "$($framework.ToLowerInvariant()).runtime.$($Policy.runtime)"
        })
    foreach ($folder in $folders | Where-Object { Test-Path -LiteralPath $_ -PathType Container }) {
        foreach ($version in Get-ChildItem -LiteralPath $folder -Directory | Where-Object Name -Like '10.*') {
            foreach ($file in Get-ChildItem -LiteralPath $version.FullName -Recurse -File | Where-Object Extension -In '.dll', '.exe') {
                $hashes[(Get-PxSha256 $file.FullName)] = ".NET runtime ($($file.FullName))"
            }
        }
    }
    $script:PxRuntimeReference = [pscustomobject]@{ Names = $names; Hashes = $hashes; OriginalNames = @($Policy.runtimeOriginalNames) }
    return $script:PxRuntimeReference
}

# Why a file is a .NET runtime file, or $null.
function Get-PxRuntimeFileReason {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)]$Reference, [string]$Hash = (Get-PxSha256 $Path))
    if ($Reference.Names.Contains([IO.Path]::GetFileName($Path))) { return 'It has the name of a .NET runtime file.' }
    if ($Reference.Hashes.ContainsKey($Hash)) { return "SHA-256 $Hash matches a $($Reference.Hashes[$Hash])." }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    foreach ($name in $info.OriginalFilename, $info.InternalName) {
        if ($name -and $Reference.OriginalNames -contains $name.Trim()) { return "Its version information names $($name.Trim())." }
    }
    return $null
}

# Checks that a published component uses the installed runtime and exactly the expected frameworks.
# Returns @{ Rule; Path; Detail } entries.
function Get-PxDeploymentProblems {
    param([Parameter(Mandatory)]$Component, [Parameter(Mandatory)]$Policy, [Parameter(Mandatory)][string]$ComponentDir)
    $depsName = "$($Component.assembly).deps.json"
    $configName = "$($Component.assembly).runtimeconfig.json"
    $deps = Get-Content -LiteralPath (Join-Path $ComponentDir $depsName) -Raw | ConvertFrom-Json -AsHashtable
    foreach ($library in $deps['libraries'].Keys | Where-Object { $_ -like 'runtimepack.*' }) {
        [pscustomobject]@{ Rule = 'RuntimeBundled'; Path = $depsName; Detail = "It names the runtime pack $library." }
    }
    $options = (Get-Content -LiteralPath (Join-Path $ComponentDir $configName) -Raw | ConvertFrom-Json -AsHashtable)['runtimeOptions']
    if ($options.ContainsKey('includedFrameworks')) {
        [pscustomobject]@{ Rule = 'RuntimeBundled'; Path = $configName; Detail = 'It describes a self-contained application.' }
    }
    $frameworks = @(if ($options.ContainsKey('frameworks')) { $options['frameworks'] } elseif ($options.ContainsKey('framework')) { $options['framework'] })
    $found = @($frameworks | ForEach-Object { "$($_['name']) $($_['version'])" } | Sort-Object) -join ', '
    $wanted = @($Component.frameworks | ForEach-Object { "$_ $($Policy.frameworkVersion)" } | Sort-Object) -join ', '
    if ($found -cne $wanted) { [pscustomobject]@{ Rule = 'UnexpectedFramework'; Path = $configName; Detail = "Expected $wanted, found '$found'." } }
    if ($options.ContainsKey('rollForward') -or @($frameworks | Where-Object { $_.ContainsKey('rollForward') }).Count -gt 0) {
        [pscustomobject]@{ Rule = 'UnexpectedFramework'; Path = $configName; Detail = 'It changes how the launcher selects a runtime version.' }
    }
}

# Expected component files: relative path -> @{ Reason; ExpectedSha256; Optional }.
function Get-PxComponentAllowlist {
    param([Parameter(Mandatory)]$Component, [Parameter(Mandatory)]$Policy, [Parameter(Mandatory)][string]$ComponentDir)
    $depsPath = Join-Path $ComponentDir "$($Component.assembly).deps.json"
    if (-not (Test-Path -LiteralPath $depsPath -PathType Leaf)) { throw "Component '$($Component.id)' has no deps.json: $depsPath" }

    $allow = @{}
    function Add-Allowed([string]$Path, [string]$Reason, [string]$Hash, [bool]$Optional) {
        $allow[$Path] = [pscustomobject]@{ Reason = $Reason; ExpectedSha256 = $Hash; Optional = $Optional }
    }

    # Files of a runtime pack are not allowed; Get-PxDeploymentProblems reports the pack itself.
    foreach ($entry in (Get-PxDepsFiles -DepsPath $depsPath).GetEnumerator()) {
        if ($entry.Value.Library -notlike 'runtimepack.*') { Add-Allowed $entry.Key $entry.Value.Kind $null $false }
    }

    Add-Allowed $Component.executable 'apphost' $null $false
    Add-Allowed "$($Component.assembly).deps.json" 'host-config' $null $false
    Add-Allowed "$($Component.assembly).runtimeconfig.json" 'host-config' $null $false
    return $allow
}

function Get-PxRootDocumentTargets {
    param([Parameter(Mandatory)]$Policy, [Parameter(Mandatory)][string]$RepoRoot)
    $targets = [Collections.Generic.List[string]]::new()
    foreach ($doc in $Policy.rootDocuments) { $targets.Add($doc.target) }
    foreach ($dir in $Policy.licenseDirectories) {
        $source = Join-Path $RepoRoot $dir.source
        Get-ChildItem -LiteralPath $source -File | ForEach-Object { $targets.Add("$($dir.target)/$($_.Name)") }
    }
    foreach ($file in $Policy.generatedRootFiles) { $targets.Add($file) }
    return @($targets)
}

function Get-PxIdentityManifestPath {
    param([Parameter(Mandatory)][string]$StageDir)
    return (Join-Path (Split-Path -Parent ([IO.Path]::GetFullPath($StageDir))) 'build-identity.json')
}

# Reads build-identity.json: stage-relative path (lower-case) -> SHA-256.
function Read-PxBuildIdentity {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Build identity record not found: $Path" }
    $record = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ($record.schemaVersion -ne 1 -or $null -eq $record.files) { throw "Build identity record is not schema 1: $Path" }
    $map = @{}
    foreach ($file in $record.files) {
        if ($file.sha256 -notmatch '^[0-9a-f]{64}$') { throw "Build identity record has an invalid hash for $($file.path)." }
        $map[$file.path.ToLowerInvariant()] = $file.sha256
    }
    if ($map.Count -eq 0) { throw "Build identity record is empty: $Path" }
    return $map
}

# True when a non-PE file embeds a Windows executable image (DOS stub text).
function Test-PxEmbeddedExecutable {
    param([Parameter(Mandatory)][string]$Path)
    $text = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($Path))
    return $text.Contains('This program cannot be run in DOS mode', [StringComparison]::Ordinal)
}

# Installer AppId as used for the Windows uninstall registration key ({GUID}).
function Get-PxInstallerAppId {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $iss = Get-Content -LiteralPath (Join-Path $RepoRoot 'installer\ParallaxStudio.iss') -Raw
    if ($iss -notmatch 'AppId=\{\{([0-9A-Fa-f-]{36})\}') { throw 'AppId was not found in installer\ParallaxStudio.iss.' }
    return "{$($Matches[1])}"
}

# Existing installations registered under this installer's AppId (per-user or machine-wide).
function Get-PxExistingInstallation {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $key = "$(Get-PxInstallerAppId -RepoRoot $RepoRoot)_is1"
    foreach ($root in 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
                      'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
                      'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall') {
        $path = Join-Path $root $key
        if (Test-Path -LiteralPath $path) {
            $props = Get-ItemProperty -LiteralPath $path
            [pscustomobject]@{
                Key             = $path
                DisplayVersion  = $(if ($props.PSObject.Properties['DisplayVersion']) { $props.DisplayVersion } else { $null })
                InstallLocation = $(if ($props.PSObject.Properties['InstallLocation']) { $props.InstallLocation } else { $null })
            }
        }
    }
}

# Full gate. Returns a list of violations; an empty list means the stage is approved.
function Test-PxPublicStage {
    param(
        [Parameter(Mandatory)][string]$StageDir,
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)]$Policy,
        [hashtable]$KnownProviderHashes,
        # Build-identity record written by Publish-ParallaxStudio.ps1. Defaults to
        # build-identity.json beside the stage directory.
        [string]$IdentityManifestPath
    )

    $violations = [Collections.Generic.List[object]]::new()
    function Add-Violation([string]$Rule, [string]$Path, [string]$Detail) {
        $violations.Add([pscustomobject]@{ Rule = $Rule; Path = $Path; Detail = $Detail })
    }

    if (-not (Test-Path -LiteralPath $StageDir -PathType Container)) {
        Add-Violation 'StageMissing' $StageDir 'Stage directory does not exist.'
        return @($violations)
    }
    $StageDir = (Resolve-Path -LiteralPath $StageDir).Path
    if ($null -eq $KnownProviderHashes) { $KnownProviderHashes = Get-PxKnownProviderHashes -RepoRoot $RepoRoot -Policy $Policy }
    if (-not $IdentityManifestPath) { $IdentityManifestPath = Get-PxIdentityManifestPath -StageDir $StageDir }
    $identity = @{}
    try { $identity = Read-PxBuildIdentity -Path $IdentityManifestPath }
    catch { Add-Violation 'IdentityManifestMissing' $IdentityManifestPath $_.Exception.Message }

    # Build the expected file map (relative path -> reason) from the stage's own deps files.
    $expected = @{}
    foreach ($component in $Policy.components) {
        $componentDir = if ($component.stagePath) { Join-Path $StageDir $component.stagePath } else { $StageDir }
        try { $allow = Get-PxComponentAllowlist -Component $component -Policy $Policy -ComponentDir $componentDir }
        catch { Add-Violation 'ComponentUnreadable' $component.id $_.Exception.Message; continue }
        try { foreach ($problem in @(Get-PxDeploymentProblems -Component $component -Policy $Policy -ComponentDir $componentDir)) {
            Add-Violation $problem.Rule $(if ($component.stagePath) { "$($component.stagePath)/$($problem.Path)" } else { $problem.Path }) $problem.Detail } }
        catch { Add-Violation 'ComponentUnreadable' $component.id $_.Exception.Message }
        foreach ($entry in $allow.GetEnumerator()) {
            $rel = if ($component.stagePath) { "$($component.stagePath)/$($entry.Key)" } else { $entry.Key }
            $expected[$rel.ToLowerInvariant()] = [pscustomobject]@{
                Path = $rel; Reason = $entry.Value.Reason; ExpectedSha256 = $entry.Value.ExpectedSha256
                Optional = $entry.Value.Optional; Component = $component.id
            }
        }
    }
    foreach ($doc in Get-PxRootDocumentTargets -Policy $Policy -RepoRoot $RepoRoot) {
        $expected[$doc.ToLowerInvariant()] = [pscustomobject]@{ Path = $doc; Reason = 'document'; ExpectedSha256 = $null; Optional = $false; Component = 'root' }
    }
    # Every Parallax-built file, document and notice must match the identity recorded from the
    # controlled publish output and approved sources; kind checks alone are not identity.
    foreach ($entry in $expected.Values) {
        if (-not $entry.ExpectedSha256 -and $identity.ContainsKey($entry.Path.ToLowerInvariant())) {
            $entry.ExpectedSha256 = $identity[$entry.Path.ToLowerInvariant()]
        }
    }

    $prohibitedNames = @($Policy.prohibitedFileNames | ForEach-Object { $_.ToLowerInvariant() })
    $markers = @($Policy.nativeContentMarkers)
    $runtime = Get-PxRuntimeReference -RepoRoot $RepoRoot -Policy $Policy

    $seen = @{}
    foreach ($item in Get-ChildItem -LiteralPath $StageDir -Recurse -Force) {
        $rel = ConvertTo-PxRelativePath -Root $StageDir -Path $item.FullName
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            Add-Violation 'ReparsePoint' $rel 'Links and junctions are not permitted in the public stage.'
            continue
        }
        if ($item.PSIsContainer) { continue }

        $name = $item.Name.ToLowerInvariant()
        $key = $rel.ToLowerInvariant()
        $seen[$key] = $true

        if ($prohibitedNames -contains $name) {
            Add-Violation 'ProhibitedFileName' $rel 'Excluded playback-engine/optical-provider/MakeMKV/.NET runtime file name.'
        }
        foreach ($pattern in $Policy.prohibitedNamePatterns) {
            if ($name -like $pattern) { Add-Violation 'ProhibitedNamePattern' $rel "Matches prohibited pattern '$pattern'." }
        }

        $hash = Get-PxSha256 $item.FullName
        if ($KnownProviderHashes.ContainsKey($hash)) {
            Add-Violation 'KnownProviderContent' $rel "SHA-256 $hash matches $($KnownProviderHashes[$hash])."
        }

        $reason = Get-PxRuntimeFileReason -Path $item.FullName -Reference $runtime -Hash $hash
        if ($reason) { Add-Violation 'RuntimeFile' $rel $reason }

        $entry = $expected[$key]
        if ($null -eq $entry) {
            Add-Violation 'Unexplained' $rel 'File is not declared by a component deps.json or the packaging policy; identity cannot be established.'
        }

        $kind = Get-PxPeKind -Path $item.FullName
        if ($null -ne $entry) {
            if (-not $entry.ExpectedSha256) {
                Add-Violation 'UnpinnedFile' $rel "No recorded identity for this $($entry.Reason) file; it cannot be proven to be the expected file."
            }
            elseif ($hash -ne $entry.ExpectedSha256) {
                Add-Violation 'IdentityMismatch' $rel "Expected the recorded build identity SHA-256 $($entry.ExpectedSha256), found $hash."
            }
        }
        if ($null -ne $entry -and $entry.Reason -in 'runtime', 'resources' -and $kind -ne 'Managed') {
            Add-Violation 'RuntimeAssemblyNotManaged' $rel "deps.json declares a managed runtime assembly but the file is $kind."
        }
        if ($kind -eq 'Native') {
            $hits = @(Find-PxContentMarkers -Path $item.FullName -Markers $markers)
            if ($hits.Count -gt 0) { Add-Violation 'ProviderContentMarker' $rel "Native binary contains playback-engine or provider marker(s): $($hits -join ', ')." }
        }
        else {
            if ($kind -eq 'NotPE' -and (Test-PxEmbeddedExecutable -Path $item.FullName)) {
                Add-Violation 'EmbeddedExecutable' $rel 'A non-executable file contains an embedded Windows executable image.'
            }
            if ($kind -eq 'NotPE' -and $null -ne $entry -and $entry.Reason -notin 'document', 'host-config') {
                Add-Violation 'NotPortableExecutable' $rel "Declared as $($entry.Reason) but the file is not a PE image."
            }
        }
    }

    foreach ($entry in $expected.Values) {
        if (-not $entry.Optional -and -not $seen.ContainsKey($entry.Path.ToLowerInvariant())) {
            Add-Violation 'MissingDeclaredFile' $entry.Path "Declared by $($entry.Component) ($($entry.Reason)) but absent."
        }
    }
    foreach ($required in $Policy.requiredFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $StageDir $required) -PathType Leaf)) {
            Add-Violation 'RequiredFileMissing' $required 'Required public-release file is absent.'
        }
    }

    return @($violations)
}

function Assert-PxPublicStage {
    param(
        [Parameter(Mandatory)][string]$StageDir,
        [Parameter(Mandatory)][string]$RepoRoot,
        [Parameter(Mandatory)]$Policy,
        [hashtable]$KnownProviderHashes,
        [string]$IdentityManifestPath,
        [string]$ReportPath
    )
    $violations = @(Test-PxPublicStage -StageDir $StageDir -RepoRoot $RepoRoot -Policy $Policy -KnownProviderHashes $KnownProviderHashes -IdentityManifestPath $IdentityManifestPath)
    if ($ReportPath) {
        [ordered]@{ stage = $StageDir; approved = ($violations.Count -eq 0); violations = $violations } |
            ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $ReportPath -Encoding utf8
    }
    if ($violations.Count -gt 0) {
        $lines = $violations | Select-Object -First 40 | ForEach-Object { "  [$($_.Rule)] $($_.Path): $($_.Detail)" }
        $more = if ($violations.Count -gt 40) { "`n  ... and $($violations.Count - 40) more" } else { '' }
        throw "Public stage REFUSED: $($violations.Count) violation(s) in $StageDir`n$($lines -join "`n")$more"
    }
}

# Sorted (ordinal, case-insensitive) list of every stage file with size and SHA-256.
function Get-PxStageManifest {
    param([Parameter(Mandatory)][string]$StageDir)
    $StageDir = (Resolve-Path -LiteralPath $StageDir).Path
    $entries = Get-ChildItem -LiteralPath $StageDir -Recurse -File -Force | ForEach-Object {
        [pscustomobject]@{
            path   = (ConvertTo-PxRelativePath -Root $StageDir -Path $_.FullName)
            size   = $_.Length
            sha256 = (Get-PxSha256 $_.FullName)
        }
    }
    $sorted = [Collections.Generic.List[object]]::new()
    foreach ($entry in $entries) { $sorted.Add($entry) }
    $sorted.Sort([Comparison[object]] { param($a, $b) [StringComparer]::OrdinalIgnoreCase.Compare($a.path, $b.path) })
    return @($sorted)
}

# Compares a directory tree against a stage manifest. Returns difference descriptions.
function Compare-PxTreeToManifest {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][object[]]$Manifest,
        [string[]]$IgnoreRelativePaths = @()
    )
    $differences = [Collections.Generic.List[string]]::new()
    $ignore = @($IgnoreRelativePaths | ForEach-Object { $_.ToLowerInvariant() })
    $actual = @{}
    foreach ($entry in Get-PxStageManifest -StageDir $Directory) {
        if ($ignore -contains $entry.path.ToLowerInvariant()) { continue }
        $actual[$entry.path.ToLowerInvariant()] = $entry
    }
    foreach ($expected in $Manifest) {
        $found = $actual[$expected.path.ToLowerInvariant()]
        if ($null -eq $found) { $differences.Add("missing: $($expected.path)"); continue }
        if ($found.sha256 -ne $expected.sha256) { $differences.Add("content differs: $($expected.path)") }
        $actual.Remove($expected.path.ToLowerInvariant())
    }
    foreach ($extra in $actual.Values) { $differences.Add("unexpected: $($extra.path)") }
    return @($differences)
}

function Get-PxReleaseNames {
    param([Parameter(Mandatory)]$Policy, [Parameter(Mandatory)][string]$Version)
    $prefix = "$($Policy.artifactPrefix)-$Version-$($Policy.runtime)"
    return [pscustomobject]@{
        Installer = "$prefix-Setup.exe"
        Portable  = "$prefix-framework-dependent-portable.zip"
        Sums      = 'SHA256SUMS.txt'
    }
}

function Write-PxChecksumFile {
    param([Parameter(Mandatory)][string]$ArtifactPath)
    $hash = Get-PxSha256 $ArtifactPath
    $line = "$hash  $([IO.Path]::GetFileName($ArtifactPath))"
    [IO.File]::WriteAllText("$ArtifactPath.sha256", "$line`n", [Text.UTF8Encoding]::new($false))
    return $hash
}

# Writes the installer's [Dirs] section for every folder in a stage: "{app}" and each payload
# folder, parents first, flagged uninsalwaysuninstall. Inno removes such a folder at uninstall only
# when it is empty, even if it already existed before this installation (for example created by an
# earlier version whose uninstall log was replaced; PX-A01-U1). It never deletes files.
function Write-PxInstallerDirsInclude {
    param([Parameter(Mandatory)][string]$StageDir, [Parameter(Mandatory)][string]$Path)
    $stage = (Resolve-Path -LiteralPath $StageDir).Path.TrimEnd('\')
    $relative = @(Get-ChildItem -LiteralPath $stage -Recurse -Directory -Force |
        ForEach-Object { $_.FullName.Substring($stage.Length + 1) } |
        Sort-Object -Property @{ Expression = { ($_ -split '\\').Count } }, @{ Expression = { $_ } } -CaseSensitive)
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('; Generated by Write-PxInstallerDirsInclude from the verified stage. Do not edit.')
    $lines.Add('[Dirs]')
    $lines.Add('Name: "{app}"; Flags: uninsalwaysuninstall')
    foreach ($dir in $relative) { $lines.Add(('Name: "{{app}}\{0}"; Flags: uninsalwaysuninstall' -f $dir.Replace('{', '{{'))) }
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [IO.File]::WriteAllLines($Path, $lines, [Text.UTF8Encoding]::new($true))
    $relative.Count
}

Export-ModuleMember -Function Get-PxIdentityManifestPath, Read-PxBuildIdentity, Test-PxEmbeddedExecutable,
    Get-PxInstallerAppId, Get-PxExistingInstallation, Get-PxRepoRoot, Get-PxPolicy, Get-PxSha256, ConvertTo-PxRelativePath, ConvertTo-PxFileVersion, Get-PxVersionInfo,
    Get-PxPeKind, Find-PxContentMarkers, Get-PxKnownProviderHashes, Get-PxDepsFiles, Get-PxComponentAllowlist,
    Get-PxRuntimeReference, Get-PxRuntimeFileReason, Get-PxDeploymentProblems,
    Get-PxRootDocumentTargets, Test-PxPublicStage, Assert-PxPublicStage, Get-PxStageManifest, Compare-PxTreeToManifest,
    Get-PxReleaseNames, Write-PxChecksumFile, Write-PxInstallerDirsInclude
