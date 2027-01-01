[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

# Optical playback libraries are managed by the user. Building and cleaning must not download, copy,
# replace or delete them. This check puts harmless text files with their names into the build
# outputs, runs every supported build and clean command, and compares checksums after each one.
# A library that is already there is only read, never written or removed.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$names = 'libmpv-2.dll', 'libaacs.dll', 'libbdplus.dll', 'libmmbd64.dll', 'libmmbd.dll', 'libdvdcss-2.dll', 'KEYDB.cfg'
$leaf = "bin\$Configuration\net10.0-windows\win-x64"
$app = Join-Path $root "src\ParallaxStudio.App\$leaf"
$folders = @($app, (Join-Path $app 'dvd-host'), (Join-Path $app 'dvd-probe'),
    (Join-Path $root "src\ParallaxStudio.DvdPlaybackHost\$leaf"), (Join-Path $root "src\ParallaxStudio.DvdProbe\$leaf"))
$failures = [Collections.Generic.List[string]]::new()

function Get-Libraries {
    $found = @{}
    foreach ($folder in $folders) {
        foreach ($name in $names + 'libaacs.standard.dll', 'libbdplus.standard.dll', 'libmmbd.staged') {
            $path = Join-Path $folder $name
            if (Test-Path -LiteralPath $path -PathType Leaf) { $found[$path] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
        }
    }
    return $found
}

function Compare-Libraries([string]$Step, [hashtable]$Expected) {
    $actual = Get-Libraries
    $wrong = @(
        $Expected.Keys | Where-Object { -not $actual.ContainsKey($_) } | ForEach-Object { "deleted: $_" }
        $Expected.Keys | Where-Object { $actual.ContainsKey($_) -and $actual[$_] -ne $Expected[$_] } | ForEach-Object { "replaced: $_" }
        $actual.Keys | Where-Object { -not $Expected.ContainsKey($_) } | ForEach-Object { "added: $_" }
    )
    if ($wrong.Count -eq 0) { Write-Host "PASS  $Step ($($Expected.Count) files unchanged)" -ForegroundColor Green; return }
    Write-Host "FAIL  $Step" -ForegroundColor Red
    foreach ($line in $wrong | Sort-Object) { Write-Host "      $line" }
    $failures.Add($Step)
}

function Invoke-Step([string]$Step, [hashtable]$Expected, [scriptblock]$Command) {
    # Text output is kept only for a failed command.
    $global:LASTEXITCODE = 0
    try { $output = & $Command 2>&1 3>&1 6>&1 } catch { throw "$Step did not run: $($_.Exception.Message)" }
    if ($LASTEXITCODE -ne 0) { $output | Out-Host; throw "$Step failed with exit code $LASTEXITCODE." }
    Compare-Libraries $Step $Expected
}

$build = Join-Path $root 'build.ps1'
$solution = Join-Path $root 'ParallaxStudio.sln'
$placed = [Collections.Generic.List[string]]::new()
$previousProvider = $env:PARALLAX_STUDIO_LIBMMBD
$work = Join-Path $root "artifacts\px-provider-$PID"   # the system's temporary folder can forbid deletion (F-REV-516-04)
$provider = Join-Path $work 'libmmbd64.dll'
try {
    # A provider the user installed elsewhere must be left where it is and not copied.
    $null = New-Item -ItemType Directory -Path $work -Force
    [IO.File]::WriteAllText($provider, 'test file, not a library')
    $env:PARALLAX_STUDIO_LIBMMBD = $provider
    Invoke-Step 'build.ps1 adds no library' (Get-Libraries) { & $build -Configuration $Configuration }

    foreach ($folder in $folders) {
        if (-not (Test-Path -LiteralPath $folder -PathType Container)) { throw "Build output not found: $folder" }
        foreach ($name in $names) {
            $path = Join-Path $folder $name
            if (Test-Path -LiteralPath $path) { continue }
            [IO.File]::WriteAllText($path, "test file placed by Test-UserManagedLibraries.ps1: $path")
            $placed.Add($path)
        }
    }

    $expected = Get-Libraries
    Invoke-Step 'build.ps1' $expected { & $build -Configuration $Configuration }
    Invoke-Step 'dotnet build' $expected { & dotnet build $solution -c $Configuration }
    Invoke-Step 'dotnet build --no-incremental' $expected { & dotnet build $solution -c $Configuration --no-incremental }
    Invoke-Step 'dotnet clean' $expected { & dotnet clean $solution -c $Configuration }
    Invoke-Step 'build.ps1 -Clean' $expected { & $build -Configuration $Configuration -Clean }

    foreach ($file in 'ParallaxStudio.App.exe', 'dvd-host\ParallaxStudio.DvdPlaybackHost.exe', 'dvd-probe\ParallaxStudio.DvdProbe.exe') {
        if (Test-Path -LiteralPath (Join-Path $app $file)) { Write-Host "PASS  $file is built" -ForegroundColor Green }
        else { Write-Host "FAIL  $file is missing" -ForegroundColor Red; $failures.Add($file) }
    }
}
finally {
    $env:PARALLAX_STUDIO_LIBMMBD = $previousProvider
    foreach ($path in @($placed) + $provider + $work) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }
    foreach ($path in @($placed) + $provider) { if (Test-Path -LiteralPath $path) { Write-Warning "The test file could not be removed: $path" } }
}

if ($failures.Count -gt 0) { throw "User-managed library check failed: $($failures -join '; ')" }
Write-Host "User-managed library check passed ($Configuration)." -ForegroundColor Green
