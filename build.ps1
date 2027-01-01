[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$Clean,
    [switch]$Run
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$solution = Join-Path $root 'ParallaxStudio.sln'
$appProject = Join-Path $root 'src\ParallaxStudio.App\ParallaxStudio.App.csproj'

Write-Host 'Parallax Studio build script started.' -ForegroundColor DarkCyan

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET SDK not found. Install the .NET 10 SDK and try again.'
}

$dotnetVersion = (& dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $dotnetVersion -notmatch '^(\d+)\.') {
    throw 'Unable to determine the installed .NET SDK version.'
}

if ([int]$Matches[1] -lt 10) {
    throw "Parallax Studio requires the .NET 10 SDK. Found: $dotnetVersion"
}

$version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
Write-Host "Building Parallax Studio v$version ($Configuration)..." -ForegroundColor Cyan

if ($Clean) {
    & dotnet clean $solution -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "dotnet clean failed with exit code $LASTEXITCODE." }
}

& dotnet restore $solution
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE." }

& dotnet build $solution -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }

# Optical playback libraries belong to the user. This script does not download or copy them, and
# leaves those it finds in the output folders as they are. Directory.Build.targets names them.
[xml]$targets = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.targets') -Raw
$userManaged = @($targets.Project.PropertyGroup.UserManagedLibraries -split ';' | ForEach-Object Trim | Where-Object { $_ })
if ($userManaged.Count -eq 0) { throw 'Directory.Build.targets does not name the user-managed libraries.' }

# Replaces the build files in a component folder.
function Copy-Component([string]$Source, [string]$Destination) {
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    Get-ChildItem -LiteralPath $Destination -Recurse -File -Force |
        Where-Object Name -NotIn $userManaged | Remove-Item -Force
    foreach ($file in Get-ChildItem -LiteralPath $Source -Recurse -File -Force | Where-Object Name -NotIn $userManaged) {
        $target = Join-Path $Destination $file.FullName.Substring($Source.Length + 1)
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    }
}

$appOutput = Join-Path $root "src\ParallaxStudio.App\bin\$Configuration\net10.0-windows\win-x64"

# Stage the isolated DVD probe beside the app. A native DVD crash must terminate the
# helper process rather than the Parallax Studio UI process.
$probeOutput = Join-Path $root "src\ParallaxStudio.DvdProbe\bin\$Configuration\net10.0-windows\win-x64"
$probeRuntime = Join-Path $appOutput 'dvd-probe'
if (-not (Test-Path -LiteralPath (Join-Path $probeOutput 'ParallaxStudio.DvdProbe.exe'))) {
    throw "DVD safety probe build output was not found: $probeOutput"
}
Copy-Component $probeOutput $probeRuntime
Write-Host "DVD safety probe staged: $probeRuntime" -ForegroundColor Green

# Stage the isolated DVD playback host beside the app. DVD native failures stay
# inside this child process instead of terminating the WPF application.
$dvdHostOutput = Join-Path $root "src\ParallaxStudio.DvdPlaybackHost\bin\$Configuration\net10.0-windows\win-x64"
$dvdHostRuntime = Join-Path $appOutput 'dvd-host'
if (-not (Test-Path -LiteralPath (Join-Path $dvdHostOutput 'ParallaxStudio.DvdPlaybackHost.exe'))) {
    throw "DVD playback host build output was not found: $dvdHostOutput"
}
Copy-Component $dvdHostOutput $dvdHostRuntime
Write-Host "Isolated DVD playback host staged: $dvdHostRuntime" -ForegroundColor Green

Write-Host 'libmpv is not part of the build. Choose libmpv-2.dll in Settings, under Playback engine.' -ForegroundColor DarkCyan

if ($Run) {
    Write-Host 'Launching Parallax Studio...' -ForegroundColor Cyan
    & dotnet run --project $appProject -c $Configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw "Parallax Studio exited with code $LASTEXITCODE." }
}
else {
    Write-Host 'Build complete.' -ForegroundColor Green
}
