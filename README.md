<p align="center">
  <img src="src/ParallaxStudio.App/Assets/parallax-studio-icon-256.png" width="128" alt="Parallax Studio icon">
</p>

<h1 align="center">Parallax Studio</h1>

<p align="center">
  A free, open-source video player for Windows, for your files, discs and streams.<br>
  Part of the <strong>Typezer∅ Studio Suite</strong>.
</p>

<!-- SCREENSHOT 1 (main picture): Immersive layout, controls visible, self-made or freely licensed film. docs/images/immersive.png -->

> **Development preview.** Parallax Studio works, but it is not a stable 1.0 yet. It is tested on Windows 11 x64. Windows 10 and Windows on Arm are untested.

## What it does

- **Local video**, including 4K. Open or drop a file, choose audio, subtitles and chapters, and continue later where you stopped.
- **Hardware-accelerated decoding** when your graphics hardware supports the format, software decoding otherwise.
- **DVD, Blu-ray and 4K UHD Blu-ray discs**, with a title browser. [Please read the note on discs](#discs).
- **Network media:** open a direct HTTP or HTTPS file, an HLS stream or live audio by its address.
- **Streaming websites:** add the sites you use. Each opens inside Parallax Studio with a browser profile of its own, and you sign in on the site itself.
- **Three ways to watch:** *Immersive* fills the window with the picture, *Basic* keeps a side panel, and the *Mini Player* stays on top while you do something else.
- **Artwork and film information** from images beside your files or, if you want, from TMDB.
- **Six dark themes**, three text sizes and a reduced-motion setting.

<!-- SCREENSHOTS 2 to 4: Basic layout, Mini Player, start screen. docs/images/basic.png, mini-player.png, start.png -->

## Before you start

Parallax Studio needs two things that you install yourself. It does not include or download them.

1. **Microsoft .NET 10 Desktop Runtime (x64)**, from <https://dotnet.microsoft.com/download/dotnet/10.0>. Installing it needs administrator rights.
2. **The playback engine**, `libmpv-2.dll` from the official **mpv 0.42.0 GPL** build for **Windows x64**. Keep it in a folder of your choice and select it under **Settings**, **Playback engine**.

Only this exact engine file is accepted. Its SHA-256 is `59d68b9670699b30d2c3d47bd29b1856dbde92ade136fa57711413a5c3e07b10`. Streaming websites and settings work without it.

## Install

**No packages have been published yet.** Until then, [build it from source](docs/BUILDING.md):

```powershell
.\build.ps1 -Run
```

<!-- When packages are published, replace this section: Setup, portable ZIP into a NEW EMPTY folder, checksums, signature, Windows warning for unsigned files. -->

## Discs

Disc playback depends on the disc, the drive and software that you install yourself. **Parallax Studio contains no decryption software and does not promise that a particular disc plays.**

- Unprotected DVDs and Blu-rays need only the playback engine.
- Parallax Studio can use an installed copy of MakeMKV to read title information and, for Blu-ray, its library. It does not include, download or copy MakeMKV.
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
| [User guide](docs/USER_GUIDE.md) | Layouts, keyboard, engine, artwork, TMDB, your data |
| [Building](docs/BUILDING.md) | Requirements, commands, source layout |
| [Optical media](docs/OPTICAL_MEDIA.md) | How discs are played, and what is not promised |
| [Third parties](THIRD_PARTY.md) | Components, licenses, what is not included |
| [Compliance](docs/COMPLIANCE.md) | Distribution rules and open legal questions |
| [Roadmap](ROADMAP.md) and [changelog](CHANGELOG.md) | Plans and history |

Questions and problems: [GitHub issues](https://github.com/MikereDD/Parallax-Studio/issues). Please remove titles, addresses and account names from logs first.

## License

Parallax Studio's own source code is licensed under the [Apache License 2.0](LICENSE). Other components keep their own licenses; see [THIRD_PARTY.md](THIRD_PARTY.md).
