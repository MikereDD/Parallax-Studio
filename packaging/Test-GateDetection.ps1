#Requires -Version 7.2
<#
.SYNOPSIS
    Checks how the packaging gate recognizes playback-engine and provider files by content. Builds nothing.

.DESCRIPTION
    Test-PublicStageGate.ps1 proves refusal on a complete stage. This script covers the two content rules
    behind it without a stage: known hashes and markers. It uses small synthetic files, and also the real
    engine when PARALLAX_STUDIO_LIBMPV or native\libmpv-2.dll provides one.

    The Microsoft files that a package does contain must not match, or every package would be refused.
    They are read from the restored NuGet packages; without them that check is reported as SKIP.
#>
[CmdletBinding()]
param([string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) "px-gate-$([guid]::NewGuid().ToString('N').Substring(0, 8))"))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force
$policy = Get-PxPolicy -RepoRoot $root
$markers = @($policy.nativeContentMarkers)
$failed = 0
$count = 0
function Check([bool]$Passed, [string]$Name) {
    $script:count++
    if (-not $Passed) { $script:failed++ }
    Write-Host "$(if ($Passed) { 'PASS' } else { 'FAIL' })  $Name" -ForegroundColor $(if ($Passed) { 'Green' } else { 'Red' })
}

if (Test-Path -LiteralPath $WorkDir) { throw "The work folder already exists: $WorkDir" }
$null = New-Item -ItemType Directory -Path $WorkDir
$before = $env:PARALLAX_STUDIO_LIBMPV
try {
    # Every marker is found alone, in both encodings, wherever it is.
    $probe = Join-Path $WorkDir 'probe.bin'
    foreach ($marker in $markers) {
        foreach ($encoding in [Text.Encoding]::ASCII, [Text.Encoding]::Unicode) {
            $bytes = [byte[]]::new(5000)
            $text = $encoding.GetBytes($marker)
            $text.CopyTo($bytes, 5000 - $text.Length)
            [IO.File]::WriteAllBytes($probe, $bytes)
            Check (@(Find-PxContentMarkers -Path $probe -Markers $markers) -ccontains $marker) "marker '$marker' ($($encoding.WebName))"
        }
    }
    foreach ($name in 'mpv_create', 'mpv_initialize', 'mpv_client_api_version') { Check ($markers -ccontains $name) "the policy lists $name" }
    [IO.File]::WriteAllText($probe, 'MPV_CREATE, mpv create, libplacebo, an unrelated library')
    Check (@(Find-PxContentMarkers -Path $probe -Markers $markers).Count -eq 0) 'unrelated text has no marker'

    # Known hashes do not depend on this machine.
    $env:PARALLAX_STUDIO_LIBMPV = $null
    $known = Get-PxKnownProviderHashes -RepoRoot $root -Policy $policy
    $accepted = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'src\ParallaxStudio.Infrastructure\Playback\MpvEngineFile.cs')), 'QualifiedSha256 = "([0-9a-f]{64})"').Groups[1].Value
    $legacy = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'installer\ParallaxStudio.iss')), 'LegacyEngineSha256 "([0-9a-f]{64})"').Groups[1].Value
    Check ($accepted -and $known.ContainsKey($accepted)) 'the libmpv that Parallax Studio accepts is a known file'
    Check ($legacy -and $known.ContainsKey($legacy)) 'the libmpv of packages up to 1.0-dev.5.12 is a known file'

    # Another build that the developer uses.
    $other = Join-Path $WorkDir 'other-engine.dll'
    [IO.File]::WriteAllText($other, "another build $([guid]::NewGuid())")
    Check (-not $known.ContainsKey((Get-PxSha256 $other))) 'control: the other build is not known yet'
    $env:PARALLAX_STUDIO_LIBMPV = $other
    Check ((Get-PxKnownProviderHashes -RepoRoot $root -Policy $policy).ContainsKey((Get-PxSha256 $other))) 'the file named by PARALLAX_STUDIO_LIBMPV is known'
    $env:PARALLAX_STUDIO_LIBMPV = $null
    $fakeRoot = Join-Path $WorkDir 'repo'
    $null = New-Item -ItemType Directory -Path (Join-Path $fakeRoot 'native') -Force
    Copy-Item -LiteralPath $other -Destination (Join-Path $fakeRoot 'native\libmpv-2.dll')
    Check ((Get-PxKnownProviderHashes -RepoRoot $fakeRoot -Policy $policy).ContainsKey((Get-PxSha256 $other))) 'native\libmpv-2.dll is known'

    $damaged = $policy | ConvertTo-Json -Depth 8 | ConvertFrom-Json
    $damaged.prohibitedContentHashes[0].sha256 = 'not a hash'
    $message = try { $null = Get-PxKnownProviderHashes -RepoRoot $fakeRoot -Policy $damaged; '' } catch { $_.Exception.Message }
    Check ($message -like '*invalid prohibited hash*') 'a damaged hash in the policy stops the gate'

    $engine = @($before, (Join-Path $root 'native\libmpv-2.dll')) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if ($engine) {
        $hits = @(Find-PxContentMarkers -Path $engine -Markers $markers)
        Check (@('mpv_create', 'mpv_initialize', 'mpv_client_api_version' | Where-Object { $hits -cnotcontains $_ }).Count -eq 0) "a real libmpv has every mpv marker ($engine)"
        Check ((Get-PxPeKind -Path $engine) -eq 'Native') 'and is scanned, because it is a native binary'
    }
    else { Write-Host 'SKIP  no real libmpv is available' -ForegroundColor Yellow }

    # What packages contain. Only native files are scanned for markers.
    $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
    $shipped = @('microsoft.netcore.app.runtime.win-x64', 'microsoft.windowsdesktop.app.runtime.win-x64', 'microsoft.web.webview2', 'microsoft.netcore.app.host.win-x64' |
        ForEach-Object { Join-Path $nuget $_ } | Where-Object { Test-Path -LiteralPath $_ } |
        ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File -Include '*.dll', '*.exe' } | Where-Object { (Get-PxPeKind -Path $_.FullName) -eq 'Native' })
    if ($shipped.Count) {
        $wrong = @($shipped | Where-Object { @(Find-PxContentMarkers -Path $_.FullName -Markers $markers).Count -gt 0 -or $known.ContainsKey((Get-PxSha256 $_.FullName)) })
        Check ($wrong.Count -eq 0) "none of $($shipped.Count) native Microsoft files matches: $(@($wrong | ForEach-Object Name) -join ', ')"
    }
    else { Write-Host 'SKIP  the Microsoft runtime packages are not restored' -ForegroundColor Yellow }
}
finally {
    $env:PARALLAX_STUDIO_LIBMPV = $before
    Remove-Item -LiteralPath $WorkDir -Recurse -Force
}

Write-Host "Gate detection: $($count - $failed) of $count checks passed." -ForegroundColor $(if ($failed) { 'Red' } else { 'Green' })
exit $(if ($failed) { 1 } else { 0 })
