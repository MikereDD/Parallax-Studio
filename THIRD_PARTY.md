# Third-Party Runtime Components

Parallax Studio uses or interoperates with third-party native software. This file documents the technical boundary. It is not a substitute for the license texts or redistribution terms supplied by each upstream project.

In public builds this file is shipped as `THIRD-PARTY-NOTICES.md`, next to the `licenses` folder.

## Bundled in public builds

The Windows installer and portable ZIP contain the following third-party components and nothing else.

### libmpv

| | |
| --- | --- |
| File | `libmpv-2.dll`, present in the application, `dvd-host` and `dvd-probe` folders (identical copies) |
| Version | mpv `v0.41.0-1227-ge471496c5` (mpv-player/mpv commit `e471496c56f0f49c133bd88b50aed62b845f1909`) |
| Build | shinchiro/mpv-winbuild-cmake release `20261021`, archive `mpv-dev-x86_64-v3-20261021-git-e471496c56.7z` |
| SHA-256 | `9197a10dd712a15d652ccb2e915f47e377605599bc9faa9a137bb8a1ef2bb6c4` (pinned in `packaging/public-release-policy.json`) |
| License texts | `licenses/mpv/Copyright.txt`, `licenses/mpv/LICENSE.GPL.txt`, `licenses/mpv/LICENSE.LGPL.txt`, taken from that mpv commit |
| Upstream source | https://github.com/mpv-player/mpv/tree/e471496c56f0f49c133bd88b50aed62b845f1909 |
| Build recipe | https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261021 |

According to upstream mpv's `Copyright` file, mpv as a whole is licensed under GPLv2 or later by default, and under LGPLv2.1 or later only when built without GPL-only files. This binary is a third-party build that also statically links further libraries (for example FFmpeg, libbluray, libdvdnav, libjpeg-turbo and libssh), each under its own license.

A complete per-library license inventory for this build, and how the related source-availability obligations will be met, is an **open item that must be resolved before public distribution**. It is tracked in `ROADMAP.md`.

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

## Not included in public builds

The public installer and portable ZIP do **not** include, download or install any of the following. The packaging gate rejects them by name, by known hash and by content marker (see `docs/PACKAGING.md`).

| Component | Status |
| --- | --- |
| MakeMKV, LibMMBD (`libmmbd64.dll`), MakeMKV CLI | External application installed by the user; detected at runtime |
| libaacs, libbdplus | Development bootstrap only |
| libdvdcss | Development bootstrap only; users who need CSS-protected DVD playback supply `libdvdcss-2.dll` themselves |

## Development bootstrap

The pinned dependency manifest is `native-dependencies.json`. It describes libmpv, libaacs, libbdplus and libdvdcss. Bootstrap downloads are verified and staged for local development use only.

## MakeMKV / LibMMBD

MakeMKV is **not downloaded by the Parallax Studio bootstrap, not stored in the source repository and not included in public builds**.

When MakeMKV is already installed on the developer's or user's machine, Parallax Studio can use:

- `libmmbd64.dll` as the current protected Blu-ray compatibility provider;
- `makemkvcon64.exe` or `makemkvcon.exe` for optical-disc title discovery metadata.

The local development build script may copy the installed `libmmbd64.dll` into the local application output. It may also stage local compatibility aliases expected by the libbluray/libmpv path. Those files originate from the user's MakeMKV installation, not from the Parallax Studio repository, and public packaging never uses that output.

## Project-owned code

Parallax Studio's own source is licensed under the Apache License 2.0 (`LICENSE`, shipped as `LICENSE.txt`). Upstream components remain governed by their respective projects and licenses. Parallax Studio's license does not relicense or alter the terms of any bundled or external third-party component.
