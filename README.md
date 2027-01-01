<p align="center">
  <img src="src/ParallaxStudio.App/Assets/parallax-studio-icon-256.png" width="128" alt="Parallax Studio icon">
</p>

<h1 align="center">Parallax Studio</h1>

<p align="center">
  A free, open-source video player for Windows, for your files, discs and streams.<br>
  Part of the <strong>Typezer∅ Studio Suite</strong>.
</p>

<p align="center">
  <img src="docs/images/immersive.jpg" width="900" alt="A film playing in the Immersive layout. The picture fills the window; the introduction card with poster and title and the playback controls float over it.">
</p>

> **Development preview.** Parallax Studio works, but it is not a stable 1.0 yet. It is tested on Windows 11 x64. Windows 10 and Windows on Arm are untested.

## What it does

- **Local video**, including 4K. Open or drop a file, choose audio, subtitles and chapters, and continue later where you stopped.
- **Hardware-accelerated decoding** when your graphics hardware supports the format, software decoding otherwise.
- **DVD, Blu-ray and 4K UHD Blu-ray discs**, with a title browser. [Please read the note on discs](#discs).
- **Network media:** open a direct HTTP or HTTPS file, an HLS stream or live audio by its address.
- **Streaming websites:** add the sites you use. Each opens inside Parallax Studio with a browser profile of its own, and you sign in on the site itself.
- **Two layouts:** *Immersive* and *Basic*, plus fullscreen and a *Mini Player*. [See them below](#layouts-and-viewing-modes).
- **Artwork and film information** from images beside your files or, if you want, from TMDB.
- **Six dark themes**, three text sizes and a reduced-motion setting.

## Layouts and viewing modes

A **layout** decides where the controls are. Choose one in Settings or with the button at the top right; playback continues.

| Layout | What it looks like |
|---|---|
| **Immersive** (default) | The picture fills the window. Controls and panels float over it and fade when idle |
| **Basic** | Controls stay around the picture, with a side panel for information, audio, subtitles and chapters |

A **viewing mode** is temporary and works from either layout.

| Viewing mode | What it looks like |
|---|---|
| **Fullscreen** (`F`) | The picture fills the screen, with floating controls in both layouts |
| **Mini Player** (`P`) | A small window that can stay on top while you do something else |

<table>
  <tr>
    <td width="50%"><img src="docs/images/basic.jpg" alt="The Basic layout: picture on the left, side panel with media details on the right, playback controls below."><br><sub>Basic layout</sub></td>
    <td width="50%"><img src="docs/images/mini-player.jpg" alt="The Mini Player: a small window with the picture, pause button, position and volume."><br><sub>Mini Player</sub></td>
  </tr>
  <tr>
    <td><img src="docs/images/chapters.jpg" alt="The chapter list floating over the picture in the Immersive layout."><br><sub>Chapters in the Immersive layout</sub></td>
    <td><img src="docs/images/start.png" alt="The start screen with the buttons Open video, Scan discs and Network stream."><br><sub>Start screen</sub></td>
  </tr>
</table>

<sub>Screenshots of version 1.0-dev.5.16. The film and its poster were made for these pictures.</sub>

## Before you start

Parallax Studio needs two things that you install yourself. It does not include or download them.

1. **Microsoft .NET 10 Desktop Runtime (x64)**, from <https://dotnet.microsoft.com/download/dotnet/10.0>. Installing it needs administrator rights.
2. **The playback engine**, `libmpv-2.dll` from the official **mpv 0.42.0 GPL** build for **Windows x64**. Keep it in a folder of your choice and select it under **Settings**, **Playback engine**.

Only this exact engine file is accepted. Its SHA-256 is `59d68b9670699b30d2c3d47bd29b1856dbde92ade136fa57711413a5c3e07b10`. Streaming websites and settings work without it.

## Install

Published versions are on the [releases page](https://github.com/MikereDD/Parallax-Studio/releases). If it is empty, nothing has been published yet; you can [build Parallax Studio from source](docs/BUILDING.md).

- **Setup** (`ParallaxStudio-<version>-win-x64-Setup.exe`) installs for your user account without administrator rights. It upgrades an earlier version and keeps your settings.
- **Portable** (`ParallaxStudio-<version>-win-x64-framework-dependent-portable.zip`): extract it **into a new, empty folder**, never over an older version, and run `ParallaxStudio.App.exe`.

**Windows will probably warn you.** The files have no Windows publisher certificate, so SmartScreen can show an "unrecognized app" message, and Smart App Control can block them. Check the files before you decide to continue.

### Check the files

Each release has a list of checksums, `SHA256SUMS.txt`, and a signature (`.sig`) for every file. With OpenSSL and the [public key](docs/release-key/typezero-parallax-release-01.pem):

```powershell
Get-FileHash .\ParallaxStudio-<version>-win-x64-Setup.exe     # compare with SHA256SUMS.txt
openssl dgst -sha256 -verify typezero-parallax-release-01.pem -signature SHA256SUMS.txt.sig SHA256SUMS.txt
```

The second command must answer `Verified OK`. The SHA-256 fingerprint of the key `typezero-parallax-release-01` is

`20924ded5849d9e56838a87e565b77d461c04df57e5e59c84daf8dedc53dfb7a`

The signature shows that the file comes from the holder of this key. It is not a Windows certificate and does not stop the warning.

## Discs

Disc playback depends on the disc, the drive and software that you install yourself. **Parallax Studio contains no decryption software and does not promise that a particular disc plays.**

- Unprotected DVDs and Blu-rays need only the playback engine.
- Parallax Studio can use an installed copy of MakeMKV to read title information and, for Blu-ray, its library. It does not include, download or copy MakeMKV. For a disc that looks protected, a notice in the application offers a button that opens the MakeMKV website; nothing opens unless you click it.
- 4K UHD Blu-ray was confirmed with **one disc and one drive**. Other discs and drives may not work, and HDR output was not checked.
- Protected DVDs are not qualified. DVD menus are not supported.

You are responsible for having the right to use these components and for following the law where you live. Details: [docs/OPTICAL_MEDIA.md](docs/OPTICAL_MEDIA.md).

## Streaming websites

Parallax Studio shows the website as Microsoft Edge WebView2 does. It adds no access of its own: you need your own account, and a site can change or stop working at any time. Parallax Studio is not affiliated with, sponsored by or endorsed by any streaming provider.

## TMDB

Online artwork and film information are optional and off until you provide your own TMDB access token. [How to set it up](docs/USER_GUIDE.md#online-artwork-with-tmdb).

> This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.

## Privacy

- No account, no advertising, and no usage data is sent to the developer.
- Settings, saved positions, the log and the browser profiles of your streaming websites stay on your computer, in `%LOCALAPPDATA%\ParallaxStudio`. The log can contain titles and disc names, so read it before you share it.
- Parallax Studio contacts TMDB only when you have set it up, and otherwise only the addresses and websites you open. Those receive what a browser or player normally sends. Microsoft Edge WebView2, which shows the websites, can contact Microsoft by itself.

## Known limits

- Network streams: no MPEG-DASH, no redirects, no remote playlists and no HLS with WebVTT subtitles.
- DVDs start slowly, and DVD video is always decoded in software.
- A disc that the drive cannot read is reported with a misleading message, and closing Parallax Studio can hang while the drive is still trying.
- There is no automatic update.

## More

| | |
|---|---|
| [User guide](docs/USER_GUIDE.md) | Layouts and viewing modes, keyboard, engine, artwork, TMDB, your data |
| [Building](docs/BUILDING.md) | Requirements, commands, source layout |
| [Optical media](docs/OPTICAL_MEDIA.md) | How discs are played, and what is not promised |
| [Third parties](THIRD_PARTY.md) | Components, licenses, what is not included |
| [Compliance](docs/COMPLIANCE.md) | Distribution rules, and legal questions that are still open |
| [Roadmap](ROADMAP.md) and [changelog](CHANGELOG.md) | Plans and history |

Questions and problems: [GitHub issues](https://github.com/MikereDD/Parallax-Studio/issues). Please remove titles, addresses and account names from logs first.

## License

Parallax Studio's own source code is licensed under the [Apache License 2.0](LICENSE). Other components keep their own licenses; see [THIRD_PARTY.md](THIRD_PARTY.md).
