# Third-Party Runtime Components

Parallax Studio uses or interoperates with third-party native software. This file documents the technical boundary. It is not a substitute for the license texts or redistribution terms supplied by each upstream project.

In public builds this file is shipped as `THIRD-PARTY-NOTICES.md`, next to the `licenses` folder.

## Bundled in public builds

The Windows installer and portable ZIP contain the following third-party components and marks and nothing else.

### .NET runtime and WPF

The application, DVD host and DVD probe are self-contained. Each includes the Microsoft .NET 10 runtime, and the application also includes WPF. Every runtime file is verified byte-for-byte against the Microsoft runtime pack during packaging.

| Notices | Location |
| --- | --- |
| .NET runtime (MIT) | `licenses/dotnet-runtime/LICENSE.TXT`, `licenses/dotnet-runtime/THIRD-PARTY-NOTICES.TXT`, copied from the runtime pack used for the build |
| WPF (MIT) | `licenses/dotnet-wpf/LICENSE.TXT`, `licenses/dotnet-wpf/THIRD-PARTY-NOTICES.TXT`, from dotnet/wpf `v10.0.11` |

### Microsoft Edge WebView2 SDK

The application folder contains the SDK files that host user-configured streaming websites.

| | |
| --- | --- |
| Files | `WebView2Loader.dll`, `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Wpf.dll`, `Microsoft.Web.WebView2.WinForms.dll` |
| Version | NuGet package `Microsoft.Web.WebView2` `1.0.4370.26` |
| License texts | `licenses/webview2/LICENSE.txt` (BSD-style, Microsoft Corporation) and `licenses/webview2/NOTICE.txt`, copied from that package |

The Microsoft Edge WebView2 Runtime itself is a Windows component. It is not bundled, downloaded or installed.

### TMDB logo

Settings shows the logo of The Movie Database (TMDB), because TMDB's API terms require it. `Assets/tmdb-logo.svg` is the unchanged file "Alt short (blue)" from <https://www.themoviedb.org/about/logos-attribution>, SHA-256 `8e7b30f73a4020692ccca9c88bafe5dcb6f8a62a4c6bc55cd9ba82bb2cd95f6c`; `Assets/TmdbLogo.xaml` draws the same path and colors. The logo is a trademark of TMDB and is not covered by the license of this project. Do not change its colors or proportions.

This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB. No TMDB data and no token are included.

## Supplied by the user: libmpv

Parallax Studio plays media with libmpv but does not include, download or install it. The user chooses the file in Settings.

| | |
| --- | --- |
| Accepted file | `libmpv-2.dll` from the official mpv 0.42.0 GPL build for Windows x64 |
| SHA-256 | `59d68b9670699b30d2c3d47bd29b1856dbde92ade136fa57711413a5c3e07b10` |
| License of that build | GPL version 3 or later, as reported by the build itself |
| Contains | FFmpeg, libbluray, libdvdnav, libdvdcss and other libraries, each under its own license |

Parallax Studio packages up to `1.0-dev.5.12` contained another build of libmpv, which also contained libdvdcss code; earlier versions of this file did not say so.

Open questions, which this file does not answer:

- **L01:** whether an Apache-2.0 application written to load a GPL libmpv has GPL obligations when it ships without it.
- **L02:** whether, and where, Parallax Studio may link to or give instructions for a build that contains libdvdcss.
- **L03:** codec patents. Reduced, because no codecs are shipped, but not eliminated.
- **L04:** TMDB terms if the project ever earns money.
- **L05:** whether TMDB would apply the exclusion of "descrambling equipment" in its API terms to a player that can use a separately installed component for protected discs.

## Not included in public builds

The public installer and portable ZIP do **not** include, download or install any of the following. The packaging gate rejects them by name, by known hash and by content marker (see `docs/PACKAGING.md`).

| Component | Status |
| --- | --- |
| MakeMKV, LibMMBD (`libmmbd64.dll`), MakeMKV CLI | External application installed by the user; detected at runtime |
| libaacs, libbdplus | Development bootstrap only |
| libdvdcss | Not included. The optional development bootstrap can stage `libdvdcss-2.dll`, but the accepted libmpv contains its own copy and does not use it |

## Development bootstrap

The pinned dependency manifest is `native-dependencies.json`. It describes libaacs, libbdplus and libdvdcss. Bootstrap downloads are verified and staged for local development use only.

## MakeMKV / LibMMBD

MakeMKV is **not downloaded by the Parallax Studio bootstrap, not stored in the source repository and not included in public builds**.

When MakeMKV is already installed on the developer's or user's machine, Parallax Studio can use:

- `libmmbd64.dll` as the current protected Blu-ray compatibility provider;
- `makemkvcon64.exe` or `makemkvcon.exe` for optical-disc title discovery metadata.

The local development build script may copy the installed `libmmbd64.dll` into the local application output. It may also stage local compatibility aliases expected by the libbluray/libmpv path. Those files originate from the user's MakeMKV installation, not from the Parallax Studio repository, and public packaging never uses that output.

## Project-owned code

Parallax Studio's own source is licensed under the Apache License 2.0 (`LICENSE`, shipped as `LICENSE.txt`). Upstream components remain governed by their respective projects and licenses. Parallax Studio's license does not relicense or alter the terms of any bundled or external third-party component.
