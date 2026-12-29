# Parallax Studio 1.0-dev.5.10 — Release Notes

Parallax Studio is a modern Windows video and optical-media player. This is a **development build**.

## Install

- **Installer:** run `ParallaxStudio-1.0-dev.5.10-win-x64-Setup.exe`. It installs for the current user under `%LOCALAPPDATA%\Programs\Parallax Studio` and does not need administrator rights.
- **Portable:** extract `ParallaxStudio-1.0-dev.5.10-win-x64-self-contained-portable.zip` to any folder and run `ParallaxStudio.App.exe`. Keep the `dvd-host` and `dvd-probe` folders next to the executable.

Both packages are self-contained and do not require a separate .NET installation. Windows 10 or 11 x64 is required. Windows 11 on Arm runs the x64 build through emulation.

## Settings and user data

Settings, resume positions, artwork cache and logs are stored in `%LOCALAPPDATA%\ParallaxStudio`, never in the installation folder.

- Uninstalling removes the application files and keeps this folder. Delete it manually if you want a completely clean removal.
- Upgrading with a newer installer keeps it unchanged.
- The portable build uses the same folder.

## Included components

- Parallax Studio application, isolated DVD playback host (`dvd-host`) and DVD safety probe (`dvd-probe`)
- .NET 10 runtime (self-contained)
- libmpv (`libmpv-2.dll`), the playback engine

License and notice files are in `LICENSE.txt`, `THIRD-PARTY-NOTICES.md` and the `licenses` folder.

## Not included: optional optical-disc components

Local video files, unencrypted DVDs and unencrypted Blu-ray discs need nothing extra.

Parallax Studio does **not** include, download or install any of the following:

- MakeMKV, or its LibMMBD library (`libmmbd64.dll`)
- libaacs or libbdplus (AACS / BD+ providers)
- libdvdcss (CSS DVD provider)

Protected discs may require components that you obtain and install yourself:

- **Protected Blu-ray: not included and not guaranteed.** Parallax Studio detects an installed MakeMKV (`C:\Program Files (x86)\MakeMKV` or `C:\Program Files\MakeMKV`, or `PARALLAX_STUDIO_LIBMMBD`) and uses it for disc title discovery. This package contains no AACS provider. Whether a protected disc plays depends on whether the bundled Blu-ray decoder finds a compatible provider on your machine. If it does not, the disc fails to open ("AACS encryption detected but cannot find libaacs").
  When you open a Blu-ray that looks protected, or whose protection cannot be determined, Parallax Studio still tries to play it and shows a dismissible notice, **Blu-ray playback may be limited**, once per disc. The notice says whether a LibMMBD provider was not detected, cannot be used, or is installed but not staged with this build, and offers a link to the official MakeMKV website. It closes by itself once playback of the disc is confirmed. Nothing is opened, downloaded or installed unless you click the link.
- **Unprotected Blu-ray:** plays without MakeMKV and without an AACS `KEYDB.cfg`. No notice is shown.
- **CSS-protected DVD:** requires a user-supplied `libdvdcss-2.dll` placed beside the DVD host (`dvd-host\libdvdcss-2.dll`). Without it, unencrypted DVDs still play.

The suitability of these components and the right to use them are your responsibility.

## Changes in this build

See `CHANGELOG.md` in the source repository for the full history. Highlights:

- Network streams: direct HTTP/HTTPS media, HLS and live audio (`Ctrl+U`). Not supported: redirected addresses, MPEG-DASH, remote playlists, HLS with WebVTT subtitles, addresses with a user name or password, and seeking in live streams
- Network entries in local playlists follow the same security rules
- Delayed local-file loads now complete presentation and restore saved playback positions once playback starts, while keeping Stop, replacement, and failure isolation bound to the owning request
- Status text now updates to `Playback stopped.` when the active request stops without a failure
- Protected-Blu-ray notice clears after confirmed playback of the disc, and provider status is reported more accurately
- Playback failures follow the current request. Native log lines without an owner stay in the log; the player may show a generic message instead of guessing a cause. Local playlist redirects now follow the active entry.
- Nonblocking protected-Blu-ray notice with static LibMMBD provider checks; unprotected Blu-rays no longer require `KEYDB.cfg`
- Uninstall removes only installed files, and installing into the user-data folder is refused
- First Windows installer and portable ZIP
- Verified public packaging that excludes optional optical-provider components
- TMDB plot overview in Now Playing
- Safer DVD title mapping, DVD host lifecycle hardening and physical-disc identity caching
