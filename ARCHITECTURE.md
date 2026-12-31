# Parallax Studio Architecture

## Goal

Parallax Studio is a separate modern Windows desktop implementation of Parallax. It preserves the original player's proven behavior while replacing the PowerShell/WinForms implementation with a maintainable C#, WPF, XAML, MVVM, and libmpv architecture.

The original Parallax remains the stable behavioral reference. It is not a runtime dependency and its files are never modified by Parallax Studio.

## Dependency rule

```text
ParallaxStudio.App ──────────────────────┐
        │                                │
        ├──> ParallaxStudio.Core         │
        │                                │
        └──> ParallaxStudio.Infrastructure ───> ParallaxStudio.Core
```

The DVD probe/playback-host executables are process-isolation components. They reuse the playback contracts/protocol needed for DVD work but do not move UI responsibilities out of the App project.

### ParallaxStudio.Core

Core contains player concepts only: playback state/source snapshots, media tracks, chapters, disc sources, resume entries, settings/backend models, service contracts, and application identity.

Core does not reference WPF, Windows dialogs, native DLL loading, JSON files, or libmpv implementation types.

### ParallaxStudio.Infrastructure

Infrastructure owns machine-facing implementations:

- `%LOCALAPPDATA%\ParallaxStudio` paths;
- atomic JSON settings and resume storage;
- application logging;
- optical-drive discovery and disc classification;
- checking, loading and control of the user-supplied `libmpv-2.dll`;
- MakeMKV-assisted title discovery;
- Blu-ray/DVD mapping, native-library diagnostics, and disc-provider selection;
- the client side of the isolated DVD playback host.

The libmpv adapter accepts a native child-window handle through the Core interface. It does not know about WPF or `HwndHost`.

`MpvEngineFile` is the only place that decides which libmpv is used. It takes the location from `PARALLAX_STUDIO_LIBMPV` or, without it, from the settings, and never searches. It checks the architecture, the functions `LibMpvLibrary` binds and the SHA-256, and keeps the file locked until it is loaded. `LibMpvLibrary` loads it with its dependencies restricted to the Windows system folder. The application hands the path of its loaded engine to the DVD host and the DVD probe as an argument, and each of them repeats the check.

### ParallaxStudio.App

App owns presentation and composition: WPF windows/controls/resources, ViewModels and commands, the native `HwndHost` video surface, Windows file dialogs, custom title bar/fullscreen behavior, startup/exception handling, and service composition.

Code-behind remains limited to view responsibilities such as native host lifecycle, window chrome, keyboard routing, fullscreen geometry, and window-state capture. Playback actions and application state stay in ViewModels/services.

## Presentation

`PresentationState` holds two independent choices: the **layout** (Immersive or Basic, the user's lasting preference) and the **window shape** (normal, fullscreen or Mini Player, temporary). Only one shape exists at a time. `PresentationController` is the only code that sizes, places or raises the main window. It never touches playback, and the native video surface keeps its handle.

The interface consists of shared views in `Views/` (`TopBar`, `TransportBar`, `MediaInfoView`, `PlaybackOptionsView`, `DiscTitlesView`, `DiscsView`, `ServicesView`, `SettingsView`, `NoticeView`, `StartView`, `MediaRevealView`, `MiniPlayerBar`), all bound to the one `MainViewModel`. `MainWindow` shows them around the video, or hands over to `OverlayManager`, which shows the same views over it. `MainViewModel.IsOverlayPresentation` decides which: in fullscreen, and in Immersive with media open, but never over a streaming service.

Controls over video are separate owned windows (`OverlayWindow`), because WPF content cannot be drawn above a native child window. This also works while the DVD process draws into the surface. Rules that must hold:

- `OverlayVisibility` alone decides what is visible. It has no timer and no windows. `OverlayManager` supplies time, pointer and focus every 60 ms
- after the main window's `Topmost` changes, every overlay must be raised again, or it stays behind the video
- the main window must be active before a focused overlay hides, or the keyboard is lost
- a region must hide before the rules run again when the user closes it, because the pointer is usually on it
- the video and the overlays let the outer 7 pixels through (`WindowEdges`), so the window can be resized

`TmdbArtworkService` owns the folder `cache\artwork\tmdb` and is the only code that writes or deletes there. Every write and every deletion passes one gate, and a deletion raises a generation number: work that began under an earlier number may neither write nor return anything. An entry's age is the earliest of its file dates and the date recorded in its metadata. A deletion that cannot be completed leaves the marker `delete.pending`, and the cache stays unused until a later sweep has finished. `MainViewModel.Tmdb.cs` connects this to Settings. Only `App` passes the real service; a view model created without one gets a service that knows no folder.

A refused open carries `PlaybackEngineUnavailableException` when the engine is the reason. Only then does `NoticeView` offer **Choose file**.

`MediaReveal` decides when the card that introduces a film appears, with the same separation: rules without timer or window. `MainViewModel.Media.cs` supplies the facts. Title, year and kind count as known only when the TMDB result carries an id. Whatever ends the card, one item gets one chance per session.

The Mini Player is the main window in another shape, not a second window. `MiniPlayerGeometry` holds its size, place and aspect rules; `PresentationController` applies them. `PlaybackSnapshot.DisplayAspect` is the shape of the shown picture after pixel shape and rotation, and zero while unknown. For a service the WebView2 page stays where it is, below a small bar of its own; nothing is drawn over it, and its picture shape is not known.

`IPlaybackService.SetSubtitleLiftAsync` moves subtitles above floating controls. It is cosmetic: it restores the exact original position, is never saved, and cannot fault playback. The DVD process has no such command.

Themes have three layers: palette colors, meanings (`EyebrowBrush`, `ControlBorderBrush`, `FocusRingBrush`, `OverlaySurfaceBrush`) and control styles. Text uses the `StudioFont*` sizes, which `StudioAppearanceService` scales with the text size setting. WPF does not apply implicit styles to derived windows, so every window names `StudioWindow`.

## Native video surface

WPF does not expose an HWND-backed rendering element directly. The App project therefore owns a small `HwndHost` that creates a native child window. For local-file and Blu-ray playback, Infrastructure sets libmpv's `wid` before initialization so mpv renders into that child HWND.

WPF chrome and flyouts stay outside the native rectangle because HWND-hosted content participates in the classic WPF airspace boundary. Native exports are loaded dynamically through `NativeLibrary`, which gives Parallax Studio explicit DLL paths and clean missing-DLL reporting without a third-party .NET wrapper.

## Optical-media architecture

### Blu-ray

Blu-ray remains on the main in-process libmpv path. Parallax configures the disc device, opens libmpv/libbluray sources, and uses a locally installed MakeMKV command-line engine for richer title discovery when available.

Parallax detects a MakeMKV `libmmbd64.dll` through `PARALLAX_STUDIO_LIBMMBD` or in the standard MakeMKV install locations, checks it statically, and points libbluray at it through process-local variables. A LibMMBD pair that the user keeps beside the application under the names libbluray expects is recognized as well. No script, build or package downloads, copies or deletes such a file, and the repository contains none.

### DVD

DVD playback is intentionally out-of-process. In-process libdvdnav failures proved capable of terminating the main WPF application even when the requested title was valid. The stable boundary is therefore:

```text
WPF App/ViewModel
      │
      ├── private named-pipe commands/state
      │
      └── DVD Playback Host
              └── libmpv / libdvdnav / libdvdcss
```

The isolated host renders into the existing Parallax video surface. If the native DVD stack terminates, the main application remains alive and can report/recover from the failure.

A separate probe process is used for bounded inspection and full-disc title-map construction.

### Title discovery and reconciliation

MakeMKV and libdvdnav can expose different title numbering for the same DVD. Parallax therefore treats discovery metadata and playback selectors as separate namespaces. The current mapper compares libdvdnav edition runtimes against MakeMKV-discovered runtimes and only creates confident mappings. Post-load runtime/chapter reconciliation verifies the selected program.

Disc-specific caches are keyed by a content-derived disc identity (hashed VIDEO_TS/BDMV structural evidence) rather than drive letter: the same physical disc keeps its identity across drives, replacing media in the same drive cannot reuse stale title metadata, degraded identities stay drive-scoped, and indistinguishable media never reuse caches. See docs/OPTICAL_MEDIA.md.

See `docs/OPTICAL_MEDIA.md` for operational details.

## Network streams

Network streams use the same service, poll loop, request tracker and video surface as local files. `PlaybackSnapshot.Network` is set only while the current source is a stream; it carries buffering, seeking, proven length, playback speed and the kind of ending. The presentation derives everything from it and confirms seeks only on actual seek movement rather than linear progression.

- **Policy.** `NetworkPolicy` decides what each engine entry is: optical (untouched), local (its references must be local), network (the complete qualified profile, using a validated normalized address and failing closed to HTTPS-only when protocol selection is uncertain) or refused. `NetworkPolicyGuard` applies it from libmpv's `on_load` hook, on its own libmpv client and thread. libmpv waits for the answer before it opens an entry, so playlist entries cannot bypass it, and it fails closed. All options are file-local. They are only safe together: without the forced demuxer, for example, libmpv reopens a refused manifest as a plain playlist.
- **Loading limit.** The start time is part of the current stream's state under the playback gate. It disappears with its request and cannot act on a newer one. libmpv's own network timeout has no effect with its default HTTP implementation.
- **Length.** libmpv reports a duration for live streams too: the newest timestamp received. `NetworkTimeline` accepts a duration only when it cannot come from received data, and drops it when it grows. A duration that stayed the same is not evidence.
- **Ending.** With `keep-open`, libmpv reports an ended stream as a pause. The service detects the end, stops the engine and publishes `Stopped` with the kind of ending. The end of one playlist entry does not end the playlist.
- **Privacy.** Addresses are reduced to scheme and server where they enter the snapshot and in engine messages, and again in the file logger. Streams never get a resume owner and never cause an artwork or TMDB lookup.

The DVD host and the Blu-ray edition probe have their own engine contexts, open only discs and are not part of this.

## WebView2 streaming services

Streaming websites are hosted through a reusable, lazily initialized `StreamingServiceHost` (`Microsoft.Web.WebView2`). No `WebView2` control or browser environment is created until the user opens a configured service from **My Services**.

- **Configuration vs. browser state:** Service definitions (`Id`, `Name`, `Url`, `AllowHttpForLocal`) are stored in `%LOCALAPPDATA%\ParallaxStudio\services.json` via `JsonStreamingServiceStore` (fail-closed on unreadable files so existing links are never overwritten). Each service's persistent `CoreWebView2Environment` user-data folder is isolated under `%LOCALAPPDATA%\ParallaxStudio\services\<id>\`, preserved by default when a service is removed (`preserved-services.json` tracks recoverable metadata) unless the user explicitly deletes browser data.
- **Security and privacy boundaries:** `StreamingServiceUrl` enforces HTTPS by default with explicit per-service opt-in HTTP restricted to local/private hosts, rejects embedded credentials and non-HTTP(S) schemes, and redacts logged/displayed URLs to `scheme://host`. WebView2 disables host objects, web messages, DevTools, downloads, external URI schemes, and privacy-sensitive permissions while allowing media autoplay and preserving TLS certificate validation. Unsolicited popups are blocked; user-initiated HTTP(S) popups are bounded (`MaxOpenPopups = 2`) in a neutrally titled `StreamingAuthPopupWindow` bound to the same isolated `CoreWebView2Environment`.
- **HWND surface switching & fullscreen:** Because both libmpv (`VideoSurfaceHost`) and `WebView2` are Win32 child HWNDs, opening a streaming service cancels any pending native open intent (including asynchronous optical disc opens), stops active native playback, and swaps `VideoHost` to `Collapsed` while showing `StreamingServiceHost`; opening any native media closes the active streaming service and restores `VideoHost`. `CoreWebView2.ContainsFullScreenElementChanged` bridges HTML5 player fullscreen to `MainWindow`'s fullscreen mode (`FullscreenGeometry`).

## State and storage

Parallax Studio uses a separate runtime location:

```text
%LOCALAPPDATA%\ParallaxStudio\
├── settings.json
├── resume.json
├── services.json
├── preserved-services.json
├── services\<profile-id>\
├── cache\
└── logs\parallax-studio.log
```

The original Parallax watch-later files and configuration are not read or written. JSON writes use a temporary file followed by replacement, and invalid JSON is retained with a `.corrupt-<timestamp>` suffix before safe defaults are loaded.

## Porting strategy

Each proven Parallax workflow is ported as a vertical slice:

1. define or refine Core models/contracts;
2. implement the native/persistence adapter;
3. expose state through ViewModels/commands;
4. build the WPF interaction;
5. add recovery, logging, and focused tests;
6. compare behavior with the original Parallax;
7. move forward only after the slice is dependable.

This keeps failures contained instead of combining playback, resume, discs, tracks, fullscreen, and UI changes into one rewrite.

## Testing direction

Core and most Infrastructure code remain WPF-free. Test groups include settings/resume round trips, corrupt JSON recovery, disc classification, track/chapter/title mapping, command marshaling, and state transitions. Native playback integration tests remain Windows-only and require the explicit native runtime and representative optical media.
