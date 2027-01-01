#Requires -Version 7.2
[CmdletBinding()]
param(
    [string]$StageDir,
    # Fixture root; keep it short to stay well inside MAX_PATH.
    [string]$FixtureRoot,
    # Keep the fixture copy for inspection instead of deleting it.
    [switch]$KeepFixture
)

# Proves that the public-stage gate fails closed. A copy of the verified stage is contaminated
# one case at a time; each case must be refused with the expected rule, and the clean copy
# must pass before and after. Finally the real packaging entry points are run against a
# contaminated stage and must refuse to produce any artifact.
#
# Cases that need MakeMKV bytes use the locally installed libmmbd64.dll when present (the
# copy stays inside the disposable fixture). Without MakeMKV they use a
# local libdvdcss file, or a synthetic marker binary, and the ledger records which source
# each case used.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'ParallaxPackaging.psm1') -Force
$policy = Get-PxPolicy -RepoRoot $root
$version = (Get-PxVersionInfo -RepoRoot $root).Version
if (-not $StageDir) { $StageDir = Join-Path $root "artifacts\package\$version\stage" }
$StageDir = (Resolve-Path -LiteralPath $StageDir).Path
$packageDir = Split-Path -Parent $StageDir
if (-not $FixtureRoot) { $FixtureRoot = Join-Path $root 'artifacts\gatefx' }
$fixture = Join-Path $FixtureRoot 'stage'
$scratch = Join-Path $FixtureRoot 'out'

$known = Get-PxKnownProviderHashes -RepoRoot $root -Policy $policy
$identityPath = Get-PxIdentityManifestPath -StageDir $StageDir
if (-not (Test-Path -LiteralPath $identityPath -PathType Leaf)) { throw "Build identity record not found for the stage: $identityPath" }
$baseline = @(Test-PxPublicStage -StageDir $StageDir -RepoRoot $root -Policy $policy -KnownProviderHashes $known -IdentityManifestPath $identityPath)
if ($baseline.Count -gt 0) { throw "The source stage is not clean ($($baseline.Count) violations); build a verified stage first." }
$stageManifest = @(Get-PxStageManifest -StageDir $StageDir)
$stageDigest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(
    (@($stageManifest | ForEach-Object { "$($_.sha256)  $($_.path)" }) -join "`n")))).ToLowerInvariant()

if (Test-Path -LiteralPath $FixtureRoot) { Remove-Item -LiteralPath $FixtureRoot -Recurse -Force }
New-Item -ItemType Directory -Path $fixture, $scratch -Force | Out-Null
Copy-Item -Path (Join-Path $StageDir '*') -Destination $fixture -Recurse

# Contamination sources.
$makeMkv = @($policy.makeMkvInstallFolders | ForEach-Object { Join-Path ([Environment]::ExpandEnvironmentVariables($_)) 'libmmbd64.dll' } |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1)
$libMmbd = if ($makeMkv.Count -gt 0) { $makeMkv[0] } else { $null }
$dvdCss = Join-Path $root 'native\libdvdcss-2.dll'
if (-not (Test-Path -LiteralPath $dvdCss -PathType Leaf)) { $dvdCss = $null }
$synthetic = Join-Path $FixtureRoot 'synthetic-provider.bin'
# A minimal PE header followed by provider markers: identity unknown, markers present.
$bytes = [byte[]]::new(4096)
$bytes[0] = 0x4D; $bytes[1] = 0x5A; [BitConverter]::GetBytes([int]128).CopyTo($bytes, 0x3C)
[BitConverter]::GetBytes([uint32]0x00004550).CopyTo($bytes, 128)
[BitConverter]::GetBytes([uint16]0x20b).CopyTo($bytes, 152)
[BitConverter]::GetBytes([uint32]16).CopyTo($bytes, 152 + 108)
[Text.Encoding]::ASCII.GetBytes('libmmbd MakeMKV aacs_open bdplus_init').CopyTo($bytes, 1024)
[IO.File]::WriteAllBytes($synthetic, $bytes)
$providerBytes = if ($libMmbd) { $libMmbd } else { $synthetic }
$providerSource = if ($libMmbd) { "local MakeMKV ($libMmbd)" } else { 'synthetic marker PE' }
# A packaged document with provider bytes appended (text stays first, so it is not a PE file).
$readmeWithProvider = Join-Path $FixtureRoot 'readme-with-provider.bin'
[IO.File]::WriteAllBytes($readmeWithProvider, [byte[]]([IO.File]::ReadAllBytes((Join-Path $StageDir 'README.md')) + [IO.File]::ReadAllBytes($providerBytes)))

# A libmpv without any optical-disc code: it has none of the provider markers above.
$engineOnly = Join-Path $FixtureRoot 'synthetic-engine.bin'
[Array]::Clear($bytes, 1024, 64)
[Text.Encoding]::ASCII.GetBytes('mpv_create mpv_initialize mpv_client_api_version').CopyTo($bytes, 1024)
[IO.File]::WriteAllBytes($engineOnly, $bytes)
# The real engine when PARALLAX_STUDIO_LIBMPV names one, otherwise the synthetic one.
$realEngine = $env:PARALLAX_STUDIO_LIBMPV -and (Test-Path -LiteralPath $env:PARALLAX_STUDIO_LIBMPV -PathType Leaf)
$engine = if ($realEngine) { $env:PARALLAX_STUDIO_LIBMPV } else { $engineOnly }

# Each case: Name, Action (scriptblock receiving fixture path), ExpectRules (any of).
$replaceTarget = 'WebView2Loader.dll'
# Real runtime files come from the runtime that the developer's SDK needs anyway.
$shared = Join-Path $env:ProgramFiles 'dotnet\shared'
function Get-RuntimeSample([string]$Framework, [string]$Name) {
    $sample = Get-ChildItem -LiteralPath (Join-Path $shared $Framework) -Directory | Where-Object Name -Match '^10\.0\.\d+$' |
        Sort-Object { [version]$_.Name } | ForEach-Object { Join-Path $_.FullName $Name } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Last 1
    if (-not $sample) { throw "No $Name in an installed .NET 10 runtime." }
    $sample
}
$coreclr = Get-RuntimeSample 'Microsoft.NETCore.App' 'coreclr.dll'
# The same native file with one byte appended: its checksum is unknown, its version information is not.
$coreclrChanged = Join-Path $FixtureRoot 'coreclr-changed.bin'
[IO.File]::WriteAllBytes($coreclrChanged, [byte[]]([IO.File]::ReadAllBytes($coreclr) + [byte]0))
$text = [Text.UTF8Encoding]::new($false)
$appConfig = [IO.File]::ReadAllText((Join-Path $StageDir 'ParallaxStudio.App.runtimeconfig.json'))
$selfContainedConfig = Join-Path $FixtureRoot 'self-contained.runtimeconfig.json'
[IO.File]::WriteAllText($selfContainedConfig, ($appConfig -replace '"frameworks"', '"includedFrameworks"'), $text)
$otherConfig = Join-Path $FixtureRoot 'roll-forward.runtimeconfig.json'
[IO.File]::WriteAllText($otherConfig, ($appConfig -replace '"tfm"', '"rollForward": "LatestMajor", "tfm"'), $text)
$packDeps = Join-Path $FixtureRoot 'runtimepack.deps.json'
[IO.File]::WriteAllText($packDeps, ([IO.File]::ReadAllText((Join-Path $StageDir 'ParallaxStudio.App.deps.json')) -replace '"libraries": \{', '"libraries": { "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.11": { "type": "runtimepack", "serviceable": false, "sha512": "" },'), $text)
$cases = @(
    @{ Name = 'libmmbd.staged marker beside the app'; Add = 'libmmbd.staged'; From = $null; Text = "provider=C:\x\libmmbd64.dll`nsha256=00"; Expect = 'ProhibitedFileName' },
    @{ Name = 'libmmbd64.dll (MakeMKV LibMMBD)'; Add = 'libmmbd64.dll'; From = $providerBytes; Expect = 'ProhibitedFileName' },
    @{ Name = 'MakeMKV-derived libaacs.dll alias'; Add = 'libaacs.dll'; From = $providerBytes; Expect = 'ProhibitedFileName' },
    @{ Name = 'MakeMKV-derived libbdplus.dll alias in dvd-host'; Add = 'dvd-host/libbdplus.dll'; From = $providerBytes; Expect = 'ProhibitedFileName' },
    @{ Name = 'libdvdcss-2.dll in dvd-host'; Add = 'dvd-host/libdvdcss-2.dll'; From = $(if ($dvdCss) { $dvdCss } else { $synthetic }); Expect = 'ProhibitedFileName' },
    @{ Name = 'upper-case LIBDVDCSS-2.DLL in dvd-probe'; Add = 'dvd-probe/LIBDVDCSS-2.DLL'; From = $(if ($dvdCss) { $dvdCss } else { $synthetic }); Expect = 'ProhibitedFileName' },
    @{ Name = 'makemkvcon64.exe'; Add = 'makemkvcon64.exe'; From = $synthetic; Expect = 'ProhibitedFileName' },
    @{ Name = 'LibMMBD renamed to an innocuous file name'; Add = 'ParallaxStudio.Codec.dll'; From = $providerBytes; Expect = $(if ($libMmbd) { 'KnownProviderContent' } else { 'ProviderContentMarker' }) },
    @{ Name = 'LibMMBD bytes substituted for an allowlisted native file'; Replace = $replaceTarget; From = $providerBytes; Expect = $(if ($libMmbd) { 'KnownProviderContent' } else { 'IdentityMismatch' }) },
    @{ Name = 'libmpv-2.dll beside the app'; Add = 'libmpv-2.dll'; From = $engine; Expect = 'ProhibitedFileName' },
    @{ Name = 'libmpv-2.dll in dvd-probe'; Add = 'dvd-probe/libmpv-2.dll'; From = $engine; Expect = 'ProhibitedFileName' },
    @{ Name = 'libmpv renamed to an innocuous file name'; Add = 'ParallaxStudio.Engine.dll'; From = $engine; Expect = $(if ($realEngine) { 'KnownProviderContent' } else { 'ProviderContentMarker' }) },
    @{ Name = 'libmpv without disc code, renamed'; Add = 'ParallaxStudio.Engine.dll'; From = $engineOnly; Expect = 'ProviderContentMarker' },
    @{ Name = 'mpv license texts of earlier packages'; Add = 'licenses/mpv/Copyright.txt'; From = $null; Text = 'mpv'; Expect = 'Unexplained' },
    @{ Name = 'Unknown native binary of uncertain identity'; Add = 'helper-native.dll'; From = $synthetic; Expect = 'Unexplained' },
    @{ Name = 'Unexplained non-binary file'; Add = 'licenses/notes.txt'; From = $null; Text = 'extra'; Expect = 'Unexplained' },
    @{ Name = 'Debug symbols'; Add = 'ParallaxStudio.App.pdb'; From = $null; Text = 'pdb'; Expect = 'ProhibitedNamePattern' },
    @{ Name = 'Parallax-owned managed DLL replaced by another managed DLL'; Replace = 'ParallaxStudio.Core.dll'; From = (Join-Path $StageDir 'ParallaxStudio.Infrastructure.dll'); Expect = 'IdentityMismatch' },
    @{ Name = 'DVD host launcher replaced by the DVD probe launcher'; Replace = 'dvd-host/ParallaxStudio.DvdPlaybackHost.exe'; From = (Join-Path $StageDir 'dvd-probe/ParallaxStudio.DvdProbe.exe'); Expect = 'IdentityMismatch' },
    @{ Name = 'Provider bytes appended to a packaged document'; Replace = 'README.md'; From = $readmeWithProvider; Expect = 'EmbeddedExecutable' },
    @{ Name = 'Packaged license text substituted'; Replace = 'licenses/webview2/LICENSE.txt'; From = (Join-Path $StageDir 'licenses/webview2/NOTICE.txt'); Expect = 'IdentityMismatch' },
    @{ Name = 'Microsoft runtime file coreclr.dll'; Add = 'coreclr.dll'; From = (Get-RuntimeSample 'Microsoft.NETCore.App' 'coreclr.dll'); Expect = 'ProhibitedFileName' },
    @{ Name = 'Microsoft runtime file dvd-host/Microsoft.DiaSymReader.Native.amd64.dll'; Add = 'dvd-host/Microsoft.DiaSymReader.Native.amd64.dll'; From = (Get-RuntimeSample 'Microsoft.NETCore.App' 'Microsoft.DiaSymReader.Native.amd64.dll'); Expect = 'ProhibitedFileName' },
    @{ Name = 'Microsoft runtime file PresentationNative_cor3.dll'; Add = 'PresentationNative_cor3.dll'; From = (Get-RuntimeSample 'Microsoft.WindowsDesktop.App' 'PresentationNative_cor3.dll'); Expect = 'ProhibitedFileName' },
    @{ Name = 'Microsoft runtime file vcruntime140_cor3.dll'; Add = 'vcruntime140_cor3.dll'; From = (Get-RuntimeSample 'Microsoft.WindowsDesktop.App' 'vcruntime140_cor3.dll'); Expect = 'ProhibitedFileName' },
    @{ Name = 'Microsoft runtime file wpfgfx_cor3.dll'; Add = 'wpfgfx_cor3.dll'; From = (Get-RuntimeSample 'Microsoft.WindowsDesktop.App' 'wpfgfx_cor3.dll'); Expect = 'ProhibitedFileName' },
    @{ Name = 'Microsoft runtime file D3DCompiler_47_cor3.dll'; Add = 'D3DCompiler_47_cor3.dll'; From = (Get-RuntimeSample 'Microsoft.WindowsDesktop.App' 'D3DCompiler_47_cor3.dll'); Expect = 'ProhibitedFileName' },
    @{ Name = 'Runtime host library in dvd-probe'; Add = 'dvd-probe/hostfxr.dll'; From = $synthetic; Expect = 'RuntimeFile' },
    @{ Name = 'Managed runtime assembly'; Add = 'System.Text.Json.dll'; From = (Get-RuntimeSample 'Microsoft.NETCore.App' 'System.Text.Json.dll'); Expect = 'RuntimeFile' },
    @{ Name = 'Runtime file renamed (checksum)'; Add = 'ParallaxStudio.Runtime.dll'; From = $coreclr; Expect = 'RuntimeFile' },
    @{ Name = 'Runtime file renamed and changed (version information)'; Add = 'ParallaxStudio.Runtime.dll'; From = $coreclrChanged; Expect = 'RuntimeFile' },
    @{ Name = 'Self-contained runtimeconfig.json'; Replace = 'ParallaxStudio.App.runtimeconfig.json'; From = $selfContainedConfig; Expect = 'RuntimeBundled' },
    @{ Name = 'deps.json with a runtime pack'; Replace = 'ParallaxStudio.App.deps.json'; From = $packDeps; Expect = 'RuntimeBundled' },
    @{ Name = 'runtimeconfig.json that selects another runtime'; Replace = 'ParallaxStudio.App.runtimeconfig.json'; From = $otherConfig; Expect = 'UnexpectedFramework' },
    @{ Name = 'WebView2 loader missing beside the application'; Remove = 'WebView2Loader.dll'; From = $null; Expect = 'RequiredFileMissing' },
    @{ Name = 'WebView2 SDK license removed'; Remove = 'licenses/webview2/LICENSE.txt'; From = $null; Expect = 'RequiredFileMissing' },
    @{ Name = 'Required DVD probe removed'; Remove = 'dvd-probe/ParallaxStudio.DvdProbe.exe'; From = $null; Expect = 'RequiredFileMissing' }
)

$ledger = [Collections.Generic.List[object]]::new()
function Get-Rules([string]$Dir, [string]$Identity = $identityPath) {
    return @(Test-PxPublicStage -StageDir $Dir -RepoRoot $root -Policy $policy -KnownProviderHashes $known -IdentityManifestPath $Identity)
}

$clean = @(Get-Rules $fixture)
$ledger.Add([pscustomobject]@{ case = 'clean fixture (control, before)'; expected = 'no violations'; passed = ($clean.Count -eq 0); rules = @($clean | ForEach-Object Rule | Sort-Object -Unique) })

foreach ($case in $cases) {
    $path = $null; $backup = $null
    $target = if ($case.ContainsKey('Add')) { $case.Add } elseif ($case.ContainsKey('Replace')) { $case.Replace } else { $case.Remove }
    $path = Join-Path $fixture $target
    try {
        if ($case.ContainsKey('Add')) {
            New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
            if ($case.From) { Copy-Item -LiteralPath $case.From -Destination $path } else { Set-Content -LiteralPath $path -Value $case.Text -NoNewline }
        }
        elseif ($case.ContainsKey('Replace')) {
            $backup = "$path.gatefx-original"
            Move-Item -LiteralPath $path -Destination $backup
            Copy-Item -LiteralPath $case.From -Destination $path
        }
        else {
            $backup = "$path.gatefx-original"
            Move-Item -LiteralPath $path -Destination $backup
        }
        # The backup sits inside the fixture; hide it from the gate by moving it out.
        if ($backup) { $hidden = Join-Path $scratch ([IO.Path]::GetFileName($backup)); Move-Item -LiteralPath $backup -Destination $hidden; $backup = $hidden }

        $found = @(Get-Rules $fixture)
        $rules = @($found | ForEach-Object Rule | Sort-Object -Unique)
        $passed = $found.Count -gt 0 -and $rules -contains $case.Expect
        $ledger.Add([pscustomobject]@{ case = $case.Name; target = $target; expected = $case.Expect; passed = $passed; rules = $rules
            source = $(if ($case.From -eq $providerBytes) { $providerSource } elseif ($case.From) { $case.From } else { 'text' }) })
        Write-Host ("{0}  {1} -> refused with {2}" -f $(if ($passed) { 'PASS' } else { 'FAIL' }), $case.Name, ($rules -join ', ')) -ForegroundColor $(if ($passed) { 'Green' } else { 'Red' })
    }
    finally {
        if (Test-Path -LiteralPath $path) { if ($case.ContainsKey('Add') -or $case.ContainsKey('Replace')) { Remove-Item -LiteralPath $path -Force } }
        if ($backup) { Move-Item -LiteralPath $backup -Destination $path }
    }
}

$missingIdentity = @(Get-Rules $fixture (Join-Path $FixtureRoot 'no-such-build-identity.json'))
$missingRules = @($missingIdentity | ForEach-Object Rule | Sort-Object -Unique)
$passedMissing = $missingRules -contains 'IdentityManifestMissing'
$ledger.Add([pscustomobject]@{ case = 'Build identity record missing'; target = 'build-identity.json'; expected = 'IdentityManifestMissing'; passed = $passedMissing; rules = $missingRules; source = 'none' })
Write-Host ("{0}  Build identity record missing -> refused with {1}" -f $(if ($passedMissing) { 'PASS' } else { 'FAIL' }), ($missingRules -join ', ')) -ForegroundColor $(if ($passedMissing) { 'Green' } else { 'Red' })

$after = @(Get-Rules $fixture)
$ledger.Add([pscustomobject]@{ case = 'clean fixture (control, after restore)'; expected = 'no violations'; passed = ($after.Count -eq 0); rules = @($after | ForEach-Object Rule | Sort-Object -Unique) })

# End-to-end refusal: the real artifact builders must refuse a contaminated stage and leave
# no artifact behind.
$e2eTarget = Join-Path $fixture 'libmmbd64.dll'
Copy-Item -LiteralPath $providerBytes -Destination $e2eTarget
Copy-Item -LiteralPath $synthetic -Destination (Join-Path $fixture 'libaacs.dll')
try {
    foreach ($builder in 'New-PortableRelease.ps1', 'New-Installer.ps1') {
        $out = Join-Path $scratch $builder.Replace('.ps1', '')
        New-Item -ItemType Directory -Path $out -Force | Out-Null
        $message = $null
        try { & (Join-Path $PSScriptRoot $builder) -StageDir $fixture -IdentityManifest $identityPath -OutputDir $out | Out-Null }
        catch { $message = $_.Exception.Message }
        $produced = @(Get-ChildItem -LiteralPath $out -File)
        $passed = $message -and $message -like 'Public stage REFUSED*' -and $produced.Count -eq 0
        $ledger.Add([pscustomobject]@{ case = "end-to-end: $builder refuses contaminated stage"; expected = 'Public stage REFUSED, no artifact'
            passed = $passed; rules = @(); detail = "$(if ($message) { ($message -split "`n")[0] } else { 'no error raised' }); artifacts produced: $($produced.Count)" })
        Write-Host ("{0}  {1} refuses contaminated stage ({2})" -f $(if ($passed) { 'PASS' } else { 'FAIL' }), $builder, $(if ($message) { ($message -split "`n")[0] } else { 'no error' })) -ForegroundColor $(if ($passed) { 'Green' } else { 'Red' })
    }
}
finally {
    Remove-Item -LiteralPath $e2eTarget, (Join-Path $fixture 'libaacs.dll') -Force -ErrorAction SilentlyContinue
}

$failed = @($ledger | Where-Object { -not $_.passed })
$report = [ordered]@{
    stageDir      = $StageDir
    stageDigest   = $stageDigest
    providerSource = $providerSource
    cases         = $ledger.Count
    failed        = $failed.Count
    passed        = ($failed.Count -eq 0)
    results       = $ledger
}
$report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $packageDir 'gate-fixtures.json') -Encoding utf8
if (-not $KeepFixture) { Remove-Item -LiteralPath $FixtureRoot -Recurse -Force }

Write-Host ''
if ($failed.Count -gt 0) {
    Write-Host "Gate fixture suite FAILED: $($failed.Count) of $($ledger.Count) cases." -ForegroundColor Red
    exit 1
}
Write-Host "Gate fixture suite passed: $($ledger.Count) of $($ledger.Count) cases (provider bytes: $providerSource)." -ForegroundColor Green
