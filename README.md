# Parallax Studio

<p align="center">
  <img src="src/ParallaxStudio.App/Assets/parallax-studio-icon-256.png" width="128" alt="Parallax Studio icon">
</p>

<h1 align="center">Parallax Studio</h1>

<p align="center">
  A premium Windows desktop video player in the <strong>Typezer∅ Studio Suite</strong>, built with C#, WPF, XAML, MVVM, and libmpv.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/version-1.0--dev.5.15-2d2d2d" alt="version 1.0-dev.5.15">
  <img src="https://img.shields.io/badge/.NET-10-2d2d2d?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/UI-WPF%20%2B%20XAML-2d2d2d" alt="WPF and XAML">
  <img src="https://img.shields.io/badge/pattern-MVVM-2d2d2d" alt="MVVM">
  <img src="https://img.shields.io/badge/backend-libmpv-2d2d2d" alt="libmpv">
</p>

> **Development status:** active pre-release development. Local-file, Blu-ray, and DVD playback are functional, but the project is not yet a stable v1.0 release.

Parallax Studio is a separate modern implementation of the original PowerShell/WinForms **Parallax** player. The classic application remains independent and is not replaced, modified, or used as a runtime dependency.

## The screening-room experience

Parallax Studio pairs a restrained cinematic shell with native video playback: dark layered surfaces, clear typography, quiet accents, and controls that give the picture room to breathe.

- **Immersive:** video fills the window. Sources, playback, media information and playback options float over it when needed and fade when idle. Panels can be pinned.
- **Basic:** a permanent side panel and transport around the video. The panel can be hidden, also automatically during playback.
- **Fullscreen:** the same floating controls in both layouts. Mouse movement, control timeout, cursor hiding, and Escape behavior are configurable; window bounds, the previous maximized state and the layout are restored on exit.
- **Introductions:** a short card with poster, title, year and plot when a film or disc starts, from confirmed matches only.
- **Mini Player:** a small picture that stays on top, for films, discs, streams and services, without interrupting playback (`P`).
- **Streaming services:** add websites such as streaming providers under **My Services**. Each opens inside Parallax with its own separate browser profile, and you sign in on the provider's page.
- **Now Playing v2:** a stronger title hierarchy, local artwork, playback progress, and compact source/video/audio badges. Media Details separates the available stream information from source, runtime, and chapter information, with loading feedback while optical metadata settles.
- **Local playback:** open or drop a video, then select audio, subtitles, and chapters; load external subtitles and adjust subtitle delay.
- **Network streams:** open a direct media file, an HLS stream or live audio by its HTTP or HTTPS address (`Ctrl+U`). Live streams are shown without a length and cannot be sought. Redirects, MPEG-DASH, remote playlists and HLS streams with WebVTT subtitles are not supported. Addresses, positions and history are not saved.
- **Player Experience v2:** a cinematic idle screen, local-file resume, selectable 5/10/15/30-second seek intervals, optional volume persistence, and optional double-click fullscreen. By default, resume starts after 30 seconds of playback and discards positions within the last minute of a title.
- **Appearance:** six themes—Dark Monochrome, OLED Black, Graphite, Midnight Indigo, Obsidian Gold, and Aurora Pulse—with Cadence, Precision, and Clear typography profiles. Appearance settings include reduced motion and comfortable/compact layout density.
- **Optical intelligence:** automatic drive/disc-change detection, cancellable title discovery, Blu-ray playback through libmpv/libbluray, and isolated DVD playback with runtime-based title reconciliation.

The picture remains on a native mpv HWND. The WPF shell and floating fullscreen controls are arranged around that surface; playback is not copied into a WPF bitmap or processed through shell effects.

### Local artwork

Now Playing looks for images beside a local media file, including a same-basename image (for example, `Arrival.mkv` with `Arrival.jpg`) and shared folder art named `poster.jpg`, `folder.jpg`, or `cover.jpg`. Keep artwork beside the media to use it without an online account or metadata service. Missing or unreadable artwork falls back to the built-in presentation.

### Online artwork with TMDB

If no local artwork is available, Parallax can optionally use a cached or exact-match TMDB poster without blocking playback. The resolver order is local artwork → Parallax TMDB cache → TMDB lookup → built-in fallback. Optical media is never crawled for artwork, so disc playback does not compete with the poster resolver.

TMDB application authentication uses the API Read Access Token from the `PARALLAX_TMDB_TOKEN` environment variable. The token is not stored in `settings.json` or source control. Posters, plots and titles are cached under `%LOCALAPPDATA%\ParallaxStudio\cache\artwork\tmdb\` when caching is enabled.

TMDB allows its data to be kept for at most six months. Parallax deletes each entry 180 days after TMDB supplied it, counted from the original date even when the entry was copied or extended later. It checks at every start, and before anything from the cache is shown. While Parallax is not running it cannot delete anything; entries that are due go at the next start.

**Settings**, **Credits / TMDB**, **Delete TMDB data** removes everything obtained from TMDB and turns online posters off. Your own artwork, settings, saved positions and streaming services stay. Use it when you stop using TMDB or lose access to it: TMDB then requires the deletion. If TMDB reports that the account behind the token is suspended or disabled, Parallax does the same by itself. When TMDB only rejects the token, nothing is deleted and lookups pause, because a typing error looks the same.

Parallax deliberately refuses ambiguous title-only TMDB results instead of guessing between remakes or movie/TV collisions. A bracketed year such as `Blade Runner 2049 [2017]` is used to disambiguate exact matches.

TMDB requires attribution. **Settings**, **Credits / TMDB** shows an approved TMDB logo and the notice that TMDB's API terms prescribe:

> This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.

TMDB's terms allow non-commercial use only, and each token is issued to the person who requested it.

Embedded cover extraction from media containers is still outside this pass. Disc labels, title names, runtime, and stream details continue to depend on what the disc and playback backend expose; structural disc labels cannot supply authoritative episode names.

## Install

Parallax Studio needs the **Microsoft .NET 10 Desktop Runtime (x64)**. Install it once from <https://dotnet.microsoft.com/download/dotnet/10.0>. Parallax Studio does not include, download or install it.

Windows builds are distributed in two forms:

- **Installer** — `ParallaxStudio-<version>-win-x64-Setup.exe` installs per-user to `%LOCALAPPDATA%\Programs\Parallax Studio` without administrator rights. It adds Start Menu shortcuts and an Apps & features entry, and upgrades in place. Without the runtime it explains what is missing and changes nothing.
- **Portable** — extract `ParallaxStudio-<version>-win-x64-framework-dependent-portable.zip` **into a new, empty folder**, never over an older version, and run `ParallaxStudio.App.exe`; keep the `dvd-host` and `dvd-probe` folders beside it.

Every artifact has a SHA-256 file, and `SHA256SUMS.txt` lists all of them. Uninstalling keeps your settings, resume data, configured streaming services (`services.json` and isolated browser profiles including saved sign-ins under `services\`), cache and logs in `%LOCALAPPDATA%\ParallaxStudio`.

### Playback engine

Since `1.0-dev.5.13`, Parallax Studio does **not** include libmpv, which plays local files, discs and network streams. You supply it once:

1. Obtain `libmpv-2.dll` from the official **mpv 0.42.0 GPL** build for **Windows x64**. Its SHA-256 is `59d68b9670699b30d2c3d47bd29b1856dbde92ade136fa57711413a5c3e07b10`.
2. Keep it in a folder of your choice.
3. In Parallax Studio, open **Settings**, **Playback engine**, and choose the file. The start screen, and the message that appears when playback is refused without an engine, offer the same.

Only this exact file is accepted. The application, the DVD host and the DVD probe check it before every use and never search for another one. Parallax Studio does not download it. `PARALLAX_STUDIO_LIBMPV` can name the file instead of the setting; it goes through the same checks. Streaming services, settings and disc information work without an engine.

**Video decoding** in Settings is **Automatic** (graphics hardware when possible, otherwise software) or **Software**. DVD video is decoded in software in both cases.

Public builds contain the Microsoft Edge WebView2 SDK files. Streaming services also need the Microsoft Edge WebView2 Runtime, which Windows 11 includes. The packages do **not** include, download or install libmpv, MakeMKV/LibMMBD, libaacs, libbdplus or libdvdcss. Protected discs may need components you supply yourself; see [RELEASE-NOTES.md](RELEASE-NOTES.md). The packaging process and its contamination checks are documented in [docs/PACKAGING.md](docs/PACKAGING.md).

## Requirements

To build from source:


- Windows 10 or Windows 11, x64
- the playback engine described above, for playback and for the engine tests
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

See [TESTING.md](TESTING.md) for the UI, local playback, protected Blu-ray, and DVD regression checks.

## User-managed playback dependencies

Parallax Studio detects and uses software that you installed independently. It does not include, download, install, copy, replace or delete any of it. Obtaining it, and the right to use it, are your responsibility.

| Component | Role | How Parallax Studio treats it |
|---|---|---|
| `libmpv-2.dll` | Core playback engine | You choose the file, see [Playback engine](#playback-engine) |
| MakeMKV | Blu-ray/DVD title discovery through its command-line program; its `libmmbd64.dll` can act as a provider for protected Blu-rays | Detected in the standard installation folders. `PARALLAX_STUDIO_LIBMMBD` can name another `libmmbd64.dll` |
| libaacs, libbdplus | Providers that libbluray can use for protected Blu-rays | Not selected by Parallax Studio. libbluray looks for them itself. A pair beside the application is recognized and reported if it is a LibMMBD |
| libdvdcss | Part of the accepted libmpv | A separate `libdvdcss-2.dll` is not used |

An installed LibMMBD that passes the static checks is offered to libbluray through the process-local variables `LIBAACS_PATH` and `LIBBDPLUS_PATH`. The file stays where you installed it. Whether a protected disc plays depends on the machine and is not guaranteed.

**Your files stay yours.** `Directory.Build.targets` names the libraries concerned. `build.ps1`, `dotnet build` and `dotnet clean` keep every file with such a name that they find in an output folder, also when it lies beside the application or in `dvd-host` or `dvd-probe`. Development builds up to `1.0-dev.5.15` copied libraries into the output; those copies stay until you delete them.

Development outputs can therefore contain your own libraries. Public artifacts are never built from `bin\`: `packaging\New-Release.ps1` publishes from an isolated source snapshot into an allowlisted stage, and a fail-closed gate refuses the package if any provider material is found, by name, by known hash or by content marker. See [docs/PACKAGING.md](docs/PACKAGING.md).

See [docs/OPTICAL_MEDIA.md](docs/OPTICAL_MEDIA.md), [native/README.md](native/README.md), [THIRD_PARTY.md](THIRD_PARTY.md) and [docs/COMPLIANCE.md](docs/COMPLIANCE.md) for the implementation, dependency and licensing boundaries.

## Optical media

### Blu-ray

Blu-ray playback uses libmpv/libbluray. Parallax can browse titles, identify likely main/bonus content, switch titles, and expose audio, subtitle, and chapter navigation. No build and no package contains or copies a provider for protected discs. AACS-protected Blu-ray playback is therefore not provided and not guaranteed. It can work on a machine where libbluray finds a compatible provider that the user installed; this has been observed on one machine (see [docs/OPTICAL_MEDIA.md](docs/OPTICAL_MEDIA.md)). Parallax still detects an installed MakeMKV and uses it for title discovery.

Unprotected Blu-rays play in every build and never require MakeMKV or `KEYDB.cfg`. When a Blu-ray that looks protected (it has an `AACS` directory), or whose protection cannot be determined, is opened without a provider beside Parallax, Parallax still attempts playback and shows a dismissible in-app notice, **Blu-ray playback may be limited**, at most once per disc per session. The notice says whether a LibMMBD provider was not detected, cannot be used, or is installed. It does not predict whether the disc plays. It is updated when a provider is loaded or the disc fails to open, and offers an optional link to the official MakeMKV website. The notice is cleared once Parallax has identified LibMMBD in its own process and seen 10 seconds of clean playback of that disc. With a usable provider beside Parallax it appears only if the disc fails to open. Provider checks read files and the list of loaded modules only; they never load LibMMBD or start MakeMKV. DVDs, local files and streams never show the notice.

### DVD

DVD playback uses libmpv/libdvdnav. Protected DVDs are not qualified and not promised. DVD playback is intentionally isolated in `ParallaxStudio.DvdPlaybackHost.exe` and controlled from the main application through a private named pipe. This process boundary prevents a native DVD backend failure from taking down the Parallax Studio UI.

MakeMKV and libdvdnav do not always number DVD titles the same way. Parallax probes the full libdvdnav edition table and maps discovered MakeMKV entries by runtime. Uncertain entries are rejected instead of silently playing the wrong program. Title discovery and reconciliation may take several seconds; the shell keeps source/title context visible while navigation and stream metadata become available.

Interactive DVD menus are not yet implemented.

### Disc detection and navigation

Ready Blu-ray and DVD sources appear automatically as drives change. Scans are serialized, and title discovery can be cancelled. The title browser presents disc-provided names, runtime, chapter counts, and likely main/bonus classifications where available. Opening an already populated browser reuses cached title metadata. An uncached title scan stops active optical playback first to avoid competing for the physical drive; selecting a title uses the existing Blu-ray or isolated DVD playback path.

## Keyboard controls

| Key | Action |
|---|---|
| Space | Play/pause |
| Left / Right | Seek by the configured interval |
| Up / Down | Change volume by 5% |
| M | Mute/unmute |
| F | Toggle fullscreen |
| P | Mini Player on or off |
| I | Media information |
| T | Audio, subtitles and chapters |
| Ctrl+U | Open a network stream |
| Escape | Close an open panel or the introduction card, leave the Mini Player, or leave fullscreen when enabled in Settings |

Selectors, text fields, toggles, and sliders retain their own keyboard navigation.

## Branding

The current Parallax Studio mark combines a dark cinematic `P`, an inset play symbol, layered depth rings, and a film-strip element. Multi-resolution Windows and PNG assets live under `src/ParallaxStudio.App/Assets/`; the executable uses `parallax-studio.ico` and the WPF shell uses the matching raster family.

## Runtime data

Parallax Studio keeps its state separate from classic Parallax:

```text
%LOCALAPPDATA%\ParallaxStudio\
├── settings.json                (settings.json.schema6.bak: the previous version's file, kept once)
├── resume.json
├── services.json
├── preserved-services.json
├── services\<profile-id>\
├── cache\
└── logs\parallax-studio.log
```

The persistent log is the first place to inspect native playback, disc discovery, LibMMBD detection, title reconciliation, and runtime failures.

## Solution layout

```text
ParallaxStudio/
├── docs/                                Optical-media, packaging, compliance and implementation notes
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

## Project boundary

Parallax Studio is an independent Typezer∅ Studio application. It does not share settings, resume state, or runtime files with the original PowerShell/WinForms Parallax. The original player remains the behavioral reference while functionality is ported and improved in focused vertical slices.

## Development direction

The current polish/intelligence pass improves Now Playing, local artwork, metadata presentation, and appearance controls while retaining the established native playback boundaries. Further work includes validating the DVD title map across more publishers/discs, persistent verified mappings, richer metadata where available, a signed update channel, and code signing.

See [ROADMAP.md](ROADMAP.md) for the staged plan and [CHANGELOG.md](CHANGELOG.md) for development history.

## License

Parallax Studio's own source code is licensed under the [Apache License 2.0](LICENSE). Third-party native components remain governed by their respective upstream licenses; see [THIRD_PARTY.md](THIRD_PARTY.md).
