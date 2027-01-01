# Building Parallax Studio

## Requirements

- Windows 10 or Windows 11, x64
- the [playback engine](USER_GUIDE.md#playback-engine), for playback and for the engine tests
- .NET 10 SDK
- a DVD/Blu-ray optical drive for disc playback
- optional: **MakeMKV installed locally** for MakeMKV-assisted title discovery (never bundled, downloaded or copied)

Visual Studio with the **.NET desktop development** workload is optional; the `dotnet` CLI and included PowerShell build script are sufficient.

## Build and run

The normal development command is:

```powershell
.\build.ps1 -Run
```

The build downloads NuGet packages only. It does not download, install or copy a playback engine or an optical-disc library. You install and manage those yourself; see [User-managed playback dependencies](#user-managed-playback-dependencies).

Or use the .NET CLI directly:

```powershell
dotnet restore .\ParallaxStudio.sln
dotnet build .\ParallaxStudio.sln -c Debug
dotnet run --project .\src\ParallaxStudio.App\ParallaxStudio.App.csproj
```

The direct CLI path does not stage the isolated DVD playback host or the DvdProbe utility beside the app output — `build.ps1` copies them into `dvd-host\` and `dvd-probe\` under the app output, so DVD title mapping and isolated DVD playback require the `build.ps1` path (or an equivalent manual copy). When those components are missing, DVD features fail with an explicit missing-component error rather than silently misbehaving.

`.\scripts\Test-UserManagedLibraries.ps1` checks that the build and clean commands neither add nor touch optical-disc libraries.

See [TESTING.md](../TESTING.md) for the UI, local playback, protected Blu-ray, and DVD regression checks.

## User-managed playback dependencies

Parallax Studio detects and uses software that you installed independently. It does not include, download, install, copy, replace or delete any of it. Obtaining it, and the right to use it, are your responsibility.

| Component | Role | How Parallax Studio treats it |
|---|---|---|
| `libmpv-2.dll` | Core playback engine | You choose the file, see [Playback engine](USER_GUIDE.md#playback-engine) |
| MakeMKV | Blu-ray/DVD title discovery through its command-line program; its `libmmbd64.dll` can act as a provider for protected Blu-rays | Detected in the standard installation folders. `PARALLAX_STUDIO_LIBMMBD` can name another `libmmbd64.dll` |
| libaacs, libbdplus | Providers that libbluray can use for protected Blu-rays | Not selected by Parallax Studio. libbluray looks for them itself. A pair beside the application is recognized and reported if it is a LibMMBD |
| libdvdcss | Part of the accepted libmpv | A separate `libdvdcss-2.dll` is not used |

An installed LibMMBD that passes the static checks is offered to libbluray through the process-local variables `LIBAACS_PATH` and `LIBBDPLUS_PATH`. The file stays where you installed it. Whether a protected disc plays depends on the machine and is not guaranteed.

**Your files stay yours.** `Directory.Build.targets` names the libraries concerned. `build.ps1`, `dotnet build` and `dotnet clean` keep every file with such a name that they find in an output folder, also when it lies beside the application or in `dvd-host` or `dvd-probe`. Development builds up to `1.0-dev.5.15` copied libraries into the output; those copies stay until you delete them.

Development outputs can therefore contain your own libraries. Public artifacts are never built from `bin\`: `packaging\New-Release.ps1` publishes from an isolated source snapshot into an allowlisted stage, and a fail-closed gate refuses the package if any provider material is found, by name, by known hash or by content marker. See [PACKAGING.md](PACKAGING.md).

See [OPTICAL_MEDIA.md](OPTICAL_MEDIA.md), [native/README.md](../native/README.md), [THIRD_PARTY.md](../THIRD_PARTY.md) and [COMPLIANCE.md](COMPLIANCE.md) for the implementation, dependency and licensing boundaries.

## Source layout

The picture remains on a native mpv HWND. The WPF shell and floating fullscreen controls are arranged around that surface; playback is not copied into a WPF bitmap or processed through shell effects.

```text
ParallaxStudio/
├── docs/                                User guide, building, optical media, packaging and compliance
├── installer/                           Inno Setup script for the Windows installer
├── native/                              Local folder for the engine tests; no library is tracked or built from it
├── packaging/                           Public stage, contamination gate, ZIP/installer/checksum tooling
├── scripts/                             Test and check scripts
├── src/
│   ├── ParallaxStudio.App/              WPF UI, ViewModels, themes, HWND video host
│   ├── ParallaxStudio.Core/             Playback/disc/track/resume models and contracts
│   ├── ParallaxStudio.Infrastructure/   libmpv, disc discovery, persistence, logging
│   ├── ParallaxStudio.DvdProbe/         Isolated DVD safety/runtime probe
│   └── ParallaxStudio.DvdPlaybackHost/  Isolated DVD playback process
├── ARCHITECTURE.md
├── CHANGELOG.md
├── ROADMAP.md
├── TESTING.md
├── RELEASE-NOTES.md
├── THIRD_PARTY.md
├── VERSION
├── Directory.Build.targets
└── ParallaxStudio.sln
```

Parallax Studio is an independent Typezer∅ Studio application. It does not share settings, resume state, or runtime files with the original PowerShell/WinForms Parallax. The original player remains the behavioral reference while functionality is ported and improved in focused vertical slices.

## Branding

The current Parallax Studio mark combines a dark cinematic `P`, an inset play symbol, layered depth rings, and a film-strip element. Multi-resolution Windows and PNG assets live under `src/ParallaxStudio.App/Assets/`; the executable uses `parallax-studio.ico` and the WPF shell uses the matching raster family.
