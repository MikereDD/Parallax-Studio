# Parallax Studio 1.0-dev.5.15 — Release Notes

Parallax Studio is a modern Windows video and optical-media player. This is a **private development build**. It is not digitally signed and not meant for distribution.

## Install

- **Installer:** run `ParallaxStudio-1.0-dev.5.15-win-x64-Setup.exe`. It installs for the current user under `%LOCALAPPDATA%\Programs\Parallax Studio` and does not need administrator rights.
- **Portable:** extract `ParallaxStudio-1.0-dev.5.15-win-x64-self-contained-portable.zip` to any folder and run `ParallaxStudio.App.exe`. Keep the `dvd-host` and `dvd-probe` folders next to the executable.

Both packages are self-contained and do not require a separate .NET installation. Windows 10 or 11 x64 is required. Windows 11 on Arm runs the x64 build through emulation. This version was tested on Windows 11 only.

Streaming services need the Microsoft Edge WebView2 Runtime, which Windows 11 includes. Without it, Parallax Studio explains what is missing, and everything else works.

## Set up the playback engine

Parallax Studio does not include libmpv, the engine that plays files, discs and network streams. You supply it once:

1. Obtain `libmpv-2.dll` from the official **mpv 0.42.0 GPL** build for **Windows x64**. Its SHA-256 is `59d68b9670699b30d2c3d47bd29b1856dbde92ade136fa57711413a5c3e07b10`.
2. Keep it in a folder of your choice, outside the installation folder.
3. Open **Settings**, **Playback engine**, and choose the file. You can also use **Choose file** in the message that appears when something cannot be played without an engine.

Only this exact file is accepted, and nothing is searched for or downloaded. If the file is missing, changed or of another version, Parallax Studio says so. Streaming services, settings and disc information work without it.

**Upgrading from 1.0-dev.5.12 or earlier:** those versions contained another libmpv. Setup removes the copies it installed itself, if they are unchanged. It keeps files you added or replaced. Without an engine, playback is unavailable until you choose one. A `libmpv-2.dll` left in an old portable folder is not used.

**Going back to 1.0-dev.5.12:** run its installer. It brings its own engine, and your settings, resume positions, services and sign-ins stay. That version does not know the engine choice and the video decoding setting and drops them when it saves, so choose the engine again after returning to this version.

## Settings and user data

Settings, resume positions, artwork cache, logs, your list of streaming services and their browser profiles, including saved sign-ins, are stored in `%LOCALAPPDATA%\ParallaxStudio`, never in the installation folder.

- Uninstalling removes the application files and keeps this folder. Delete it manually if you want a completely clean removal.
- Upgrading with a newer installer keeps it unchanged.
- The portable build uses the same folder.
- On first start, settings move to a new version. All choices are kept, and the previous file is kept once beside it, for example as `settings.json.schema7.bak`.

## Included components

- Parallax Studio application, isolated DVD playback host (`dvd-host`) and DVD safety probe (`dvd-probe`)
- .NET 10 runtime (self-contained)
- Microsoft Edge WebView2 SDK files, which connect to the WebView2 Runtime of Windows

License and notice files are in `LICENSE.txt`, `THIRD-PARTY-NOTICES.md` and the `licenses` folder.

## Not included: optical-disc components

With the playback engine, unencrypted DVDs and unencrypted Blu-ray discs need nothing extra.

Parallax Studio does **not** include, download or install any of the following:

- MakeMKV, or its LibMMBD library (`libmmbd64.dll`)
- libaacs or libbdplus (AACS / BD+ providers)
- libdvdcss (CSS DVD library)

Protected discs may require components that you obtain and install yourself:

- **Protected Blu-ray: not included and not guaranteed.** Parallax Studio detects an installed MakeMKV (`C:\Program Files (x86)\MakeMKV` or `C:\Program Files\MakeMKV`, or `PARALLAX_STUDIO_LIBMMBD`) and uses it for disc title discovery. This package contains no AACS provider. Whether a protected disc plays depends on whether the Blu-ray decoder in libmpv finds a compatible provider on your machine. If it does not, the disc fails to open ("AACS encryption detected but cannot find libaacs").
  When you open a Blu-ray that looks protected, or whose protection cannot be determined, Parallax Studio still tries to play it and shows a dismissible notice, **Blu-ray playback may be limited**, once per disc. The notice says whether a LibMMBD provider was not detected, cannot be used, or is installed but not staged with this build, and offers a link to the official MakeMKV website. It closes by itself once playback of the disc is confirmed. Nothing is opened, downloaded or installed unless you click the link.
- **Unprotected Blu-ray:** plays without MakeMKV and without an AACS `KEYDB.cfg`. No notice is shown.
- **CSS-protected DVD: not qualified and not promised.** The accepted libmpv file contains libdvdcss, so a separate `libdvdcss-2.dll` has no effect.

The suitability of these components and the right to use them are your responsibility.

**Correction:** the release notes of versions up to 1.0-dev.5.12 said that libdvdcss was not included. No separate file was, but the libmpv in those packages contained libdvdcss code.

## What is new since 1.0-dev.5.12

- **You supply the playback engine**, and Parallax Studio checks it before every use (see above).
- **Hardware video decoding.** Until now, video was always decoded in software. **Automatic** uses the graphics hardware when possible and software otherwise. Settings also offers **Software**.
- **Discs name a missing engine.** Opening a DVD or Blu-ray without an engine now says so. Before, the message only pointed to the log.
- **TMDB.** Settings shows the TMDB logo and notice. Posters and plots from TMDB are deleted after 180 days, and **Delete TMDB data** removes them at once.

## What was new in 1.0-dev.5.11 and 1.0-dev.5.12

- **Immersive and Basic.** In Immersive, the default, video fills the window and controls float over it when needed. Basic keeps a side panel and the transport around the video. Switch at any time without disturbing playback.
- **Films introduce themselves.** In Immersive and fullscreen, a card shows poster, title, year and plot for a few seconds when a film or disc starts. Without a confirmed match it shows only what is certain. `I` brings the information back.
- **Mini Player** (`P`). A small picture that stays on top, for files, discs, streams and streaming services. Playback continues without interruption.
- **Streaming services.** Add services by name and website under **My Services**. Each has its own separate browser profile, and you sign in on the provider's page. The sign-in is kept only in that profile.
- **Text size, typeface and themes.** Three text sizes scale all text, the chosen typeface applies everywhere, and contrast was raised in all six themes where it was too low.
- **Subtitles** move up while floating controls would cover them. Not on DVDs.
- Fullscreen covers the whole monitor, and clicking the timeline handle no longer starts a seek.

Parallax Studio also plays direct HTTP and HTTPS media, HLS and internet radio (`Ctrl+U`), added in 1.0-dev.5.10.

See `CHANGELOG.md` in the source repository for the full history.

## Known limitations

- Hardware decoding was tested on one computer with Direct3D 11. DVD video (MPEG-2) is always decoded in software.
- **DVDs can take a while to start.** In one test a disc needed about half a minute.
- **DVD subtitles** near the lower edge can be covered while the floating controls are visible.
- Closing the application can take long if an optical drive stops responding.
- Streaming providers decide what works in an embedded browser, and may show another layout in a small window.
- Online posters and plots need your own TMDB access token in the `PARALLAX_TMDB_TOKEN` environment variable. Local artwork works without it.
- TMDB data that reaches its limit while Parallax Studio is closed is deleted at the next start. Versions before 1.0-dev.5.14 keep it without limit, also in the shared cache folder.
- Log files of earlier versions can contain film titles and years from TMDB. Parallax Studio does not change old logs.
- Network streams: redirected addresses, MPEG-DASH, remote playlists, HLS with WebVTT subtitles, addresses with a user name or password, and seeking in live streams are not supported.
- Not tested: HDR, monitors with different display scaling, screen readers and Windows 10.
- The installer and the application are not digitally signed, so Windows may show a warning.
