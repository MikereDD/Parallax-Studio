# Parallax Studio user guide

For installation and the first steps, see the [README](../README.md).

## Layouts

A layout decides where the controls are. Change it in **Settings**, **Layout**, or with the button at the top right, which shows the name of the other layout.

- **Immersive** (default): video fills the window. Sources, playback, media information and playback options float over it when needed and fade when idle. Panels can be pinned.
- **Basic**: a permanent side panel and transport around the video. The panel can be hidden, also automatically during playback.

## Viewing modes

A viewing mode is temporary and works from either layout. Leaving it returns to the layout you came from.

- **Fullscreen** (`F`): the same floating controls in both layouts. Mouse movement, control timeout, cursor hiding, and Escape behavior are configurable; window bounds, the previous maximized state and the layout are restored on exit.
- **Mini Player** (`P`): a small picture that stays on top, for films, discs, streams and services, without interrupting playback.

## Features

- **Introductions:** a short card with poster, title, year and plot when a film or disc starts, from confirmed matches only. It appears in the Immersive layout and in fullscreen.
- **Streaming services:** add websites such as streaming providers under **My Services**. Each opens inside Parallax with its own separate browser profile, and you sign in on the provider's page.
- **Now Playing v2:** a stronger title hierarchy, local artwork, playback progress, and compact source/video/audio badges. Media Details separates the available stream information from source, runtime, and chapter information, with loading feedback while optical metadata settles.
- **Local playback:** open or drop a video, then select audio, subtitles, and chapters; load external subtitles and adjust subtitle delay.
- **Network streams:** open a direct media file, an HLS stream or live audio by its HTTP or HTTPS address (`Ctrl+U`). Live streams are shown without a length and cannot be sought. Redirects, MPEG-DASH, remote playlists and HLS streams with WebVTT subtitles are not supported. Addresses, positions and history are not saved.
- **Player Experience v2:** a cinematic idle screen, local-file resume, selectable 5/10/15/30-second seek intervals, optional volume persistence, and optional double-click fullscreen. By default, resume starts after 30 seconds of playback and discards positions within the last minute of a title.
- **Appearance:** six themes—Dark Monochrome, OLED Black, Graphite, Midnight Indigo, Obsidian Gold, and Aurora Pulse—with Cadence, Precision, and Clear typography profiles. Appearance settings include reduced motion and comfortable/compact layout density.
- **Optical intelligence:** automatic drive/disc-change detection, cancellable title discovery, Blu-ray playback through libmpv/libbluray, and isolated DVD playback with runtime-based title reconciliation.

## Playback engine

Since `1.0-dev.5.13`, Parallax Studio does **not** include libmpv, which plays local files, discs and network streams. You supply it once:

1. Obtain `libmpv-2.dll` from the official **mpv 0.42.0 GPL** build for **Windows x64**. Its SHA-256 is `59d68b9670699b30d2c3d47bd29b1856dbde92ade136fa57711413a5c3e07b10`.
2. Keep it in a folder of your choice.
3. In Parallax Studio, open **Settings**, **Playback engine**, and choose the file. The start screen, and the message that appears when playback is refused without an engine, offer the same.

Only this exact file is accepted. The application, the DVD host and the DVD probe check it before every use and never search for another one. Parallax Studio does not download it. `PARALLAX_STUDIO_LIBMPV` can name the file instead of the setting; it goes through the same checks. Streaming services, settings and disc information work without an engine.

**Video decoding** in Settings is **Automatic** (graphics hardware when possible, otherwise software) or **Software**. DVD video is decoded in software in both cases.

## Artwork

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

## Blu-ray

Blu-ray playback uses libmpv/libbluray. Parallax can browse titles, identify likely main/bonus content, switch titles, and expose audio, subtitle, and chapter navigation. No build and no package contains or copies a provider for protected discs. AACS-protected Blu-ray playback is therefore not provided and not guaranteed. It can work on a machine where libbluray finds a compatible provider that the user installed; this has been observed on one machine (see [OPTICAL_MEDIA.md](OPTICAL_MEDIA.md)). Parallax still detects an installed MakeMKV and uses it for title discovery.

Unprotected Blu-rays play in every build and never require MakeMKV or `KEYDB.cfg`. When a Blu-ray that looks protected (it has an `AACS` directory), or whose protection cannot be determined, is opened without a provider beside Parallax, Parallax still attempts playback and shows a dismissible in-app notice, **Blu-ray playback may be limited**, at most once per disc per session. The notice says whether a LibMMBD provider was not detected, cannot be used, or is installed. It does not predict whether the disc plays. It is updated when a provider is loaded or the disc fails to open, and offers a button that opens the official MakeMKV website. The notice is cleared once Parallax has identified LibMMBD in its own process and seen 10 seconds of clean playback of that disc. With a usable provider beside Parallax it appears only if the disc fails to open. Provider checks read files and the list of loaded modules only; they never load LibMMBD or start MakeMKV. DVDs, local files and streams never show the notice.

## DVD

DVD playback uses libmpv/libdvdnav. Protected DVDs are not qualified and not promised. DVD playback is intentionally isolated in `ParallaxStudio.DvdPlaybackHost.exe` and controlled from the main application through a private named pipe. This process boundary prevents a native DVD backend failure from taking down the Parallax Studio UI.

MakeMKV and libdvdnav do not always number DVD titles the same way. Parallax probes the full libdvdnav edition table and maps discovered MakeMKV entries by runtime. Uncertain entries are rejected instead of silently playing the wrong program. Title discovery and reconciliation may take several seconds; the shell keeps source/title context visible while navigation and stream metadata become available.

Interactive DVD menus are not yet implemented.

## Disc detection and navigation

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

## Your data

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

Uninstalling keeps this folder. Delete it yourself for a complete removal; this also removes saved sign-ins.
