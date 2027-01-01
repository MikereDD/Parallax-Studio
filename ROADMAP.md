# Parallax Studio Roadmap

Parallax Studio uses its own version line. Development builds remain under the `v1.0-dev.x` series until the modern application reaches validated feature parity and stability suitable for `v1.0`.

## v1.0-dev.5.17 Public preview preparation (`PX-519`)

Status: prepared. Publication needs the final authorization of the owner. `L02` and `L05` are open; see [docs/COMPLIANCE.md](docs/COMPLIANCE.md).

- [x] README, user guide, building guide and screenshots
- [x] Dedicated release key `typezero-parallax-release-01` and detached signatures
- [ ] Update the public GitHub repository and publish the release

## v1.0-dev.5.16 Framework-dependent packages (`PX-517`)

Status: closed as **ACCEPT WITH LIMITS** on 2026-12-31 (`PX-517-CLOSURE-1bfab3d`), and accepted by the owner for private use (`PX-517-OA-1bfab3d`). Public release remains **BLOCKED** by the items in [docs/COMPLIANCE.md](docs/COMPLIANCE.md); `L02` and `L05` are open.

- [x] Installer and portable package without the .NET runtime; the user installs the .NET 10 Desktop Runtime (x64)
- [x] Gate, tests and verification refuse every runtime file, among them the six under Microsoft's own terms (`L06`)
- [x] Setup checks for a usable runtime and explains what is missing. No download, no installation
- [x] Upgrade from self-contained versions: a checked plan, then removal of recorded and unchanged files only
- [x] Test scripts work when the system's temporary folder forbids deletion (`F-REV-516-04`)

Limits:

- Installing the runtime needs administrator rights, Parallax Studio does not
- An upgrade is refused when native runtime files were changed or the earlier uninstall log cannot be read. The message names the way out
- A Setup stopped by force can leave one unused temporary file `is-*.tmp`
- A portable version must not be extracted over an older one
- Windows 10 and Windows on Arm were not tested

## Public release readiness (`PX-516`)

Status: closed as **ACCEPT WITH LIMITS** on 2026-12-31 (`PX-516-CLOSURE-e2582c8`). Reviewed independently and integrated on private `main` at `e2582c8`. No version change and no package. Public release remains **BLOCKED**; [docs/COMPLIANCE.md](docs/COMPLIANCE.md) holds the current state of every item and what is still required.

- [x] Reassess `L01` to `L05` for source, portable and installer distribution
- [x] Remove the download of libaacs, libbdplus and libdvdcss, and the copying of LibMMBD and other libraries during builds
- [x] Keep user-managed libraries through every build and clean command, with `scripts\Test-UserManagedLibraries.ps1`
- [x] Correct messages that asked for a separate `libdvdcss-2.dll` or spoke of staging
- [x] Name the Microsoft files that are not under the MIT license (`L06`)
- [x] Framework-dependent installer and portable package (`PX-517`)
- [ ] Update the public GitHub repository, which still shows `1.0-dev.5.5.6` with the old bootstrap. Prepared in `PX-519`
- [ ] Legal advice on `L02` before binaries are published; an answer from TMDB or an owner decision on `L05`

Limits:

- An output of an older development build keeps the libraries that build copied until someone deletes them
- A new development output has no provider beside the application any more. Whether a protected Blu-ray plays then depends on libbluray finding the installed one. This was not tested with a disc

## v1.0-dev.5.15 Private development package (`PX-515`)

Status: closed as **ACCEPT WITH LIMITS** on 2026-12-31 (`PX-515-CLOSURE-fe3946e`). Integrated on private `main` at `fe3946e` and installed for private use on one computer. Public release remains **BLOCKED** by the items in [docs/COMPLIANCE.md](docs/COMPLIANCE.md).

- [x] Correct the recognition of files from earlier versions in Setup (`F-515-01`), with tests for split, altered, damaged and incomplete uninstall logs
- [x] Test the upgrade from `1.0-dev.5.12`, the last packaged version
- [x] Use a new work folder for each installer safety test (`F-515-03`)
- [x] Reconcile this file and `CHANGELOG.md` (`F-515-02`)

Limits:

- The packages and the application are not signed. There is no update manifest or updater, and the file names differ from the Typezer∅ release standard
- Returning to `1.0-dev.5.12` keeps the profile, but that version does not know the engine choice and the decoding preference and drops them when it saves. After coming back, choose the engine again
- Playback of discs with this package was not tested. Protected discs remain unqualified
- Setup keeps files of earlier versions when it cannot read their uninstall log. They are not used

## v1.0-dev.5.14 Engine message, TMDB terms and packaging checks (`PX-514`)

Status: closed as **ACCEPT WITH LIMITS** on 2026-12-31 (`PX-514-CLOSURE-016c3f9`). Reviewed independently, accepted by the owner, and integrated on private `main` at `016c3f9`. Not packaged on its own.

- [x] **Choose file** in the message about a missing engine, also for DVD and Blu-ray
- [x] TMDB logo, notice, 180-day limit and **Delete TMDB data**, after a review of TMDB's API terms on 2026-12-31
- [x] `F1`: the packaging gate recognizes libmpv by its own markers and known checksums
- [x] The changed `packaging\Test-PublicStageGate.ps1` needs a complete stage, so it first runs with the package of `1.0-dev.5.15`. `New-Release.ps1` fails when it does not pass
- [x] Add an upgrade from `1.0-dev.5.12` to `packaging\Test-InstallerUninstallSafety.ps1`. Done in `PX-515`

Findings of the independent review, both informational:

- **F-REV-514-01:** the tests do not catch two deliberate faults: a very narrow race on the first write to the TMDB cache, and a title that a periodic refresh corrects anyway. The code is correct according to the review
- **F-REV-514-02:** in a cache folder that can be neither read nor written, the marker for an unfinished deletion cannot be stored. The failure is still reported

Limits of the TMDB data handling:

- Nothing is deleted while the application is closed. Entries that are due go at the next start, before anything is shown
- For entries written up to `1.0-dev.5.13` the file date is the only date. A copy made by a tool that sets a new file date looks younger than it is
- Versions up to `1.0-dev.5.13` use the same folder and know no limit. Old logs can contain titles and years from TMDB
- Two copies of the application that run at the same time do not know about each other. A lookup in one can store data after a deletion in the other
- Whether a suspended account answers with code 10 or 31 follows TMDB's documentation. It was tested with simulated answers only
- **Retained copies of profiles outside the application** (test copies and backups on the build machine) also contain TMDB data. The oldest known entries date from 2026-11-10, so six months end on **2027-05-10**. Their disposition needs a separate owner decision before that date

## v1.0-dev.5.13 External playback engine (`PX-513`)

Status: closed as **ACCEPT WITH LIMITS** on 2026-12-31 (`PX-513-CLOSURE-26895a4`). Reviewed independently, accepted by the owner, and integrated on private `main` at `26895a4`. Not packaged. Packaging and publication each need separate authorization.

- [x] User-supplied libmpv, chosen in Settings and shared by the application, DVD host and DVD probe
- [x] Architecture, function and SHA-256 checks before loading; no search for libraries
- [x] Hardware decoding with software fallback and an Automatic/Software choice
- [x] libmpv removed from the packaging configuration, installer and bootstrap; documents corrected
- [x] Run `packaging\Test-InstallerUninstallSafety.ps1` before the next package. It installs and upgrades test copies and covers the removal of legacy libmpv files. First run in `PX-515`, which found and corrected `F-515-01`
- [x] One check with a real optical drive: in the owner acceptance (`PX-513-OA-26895a4`) a physical DVD and a physical protected Blu-ray played, on a development build with locally supplied disc components. This shows playback on that computer. Decryption of protected discs was not verified independently
- [x] `F1` (Low): the packaging gate found a renamed libmpv only through the disc components inside it. Corrected in `PX-514`
- [x] `F2` (informational): Setup compared engine and license checksums in one combined list. Since `PX-517` each path has checksums of its own
- [ ] Qualify each later libmpv version before accepting its SHA-256

Retained limitations:

- An upgraded installation has no engine until the user chooses one. Returning to 5.12 and then to 5.13 loses the engine choice and the decoding preference
- DVD video decodes in software, and DVDs start slowly (37 seconds in the owner acceptance)
- Hardware decoding was observed on one computer only. A failing graphics driver was not simulated
- Not covered: Hulu with this version, HDR, Windows 10, other graphics cards

Licensing questions `L01` to `L04` from `PX-A02` and `L05` from `PX-514` were reassessed in `PX-516`. Their current state is in [docs/COMPLIANCE.md](docs/COMPLIANCE.md).

## v1.0-dev.5.12 Presentation (`PX-512`)

Status: closed as **ACCEPT WITH LIMITS** on 2026-12-30. Gates 1 (`eb13b83`), 2 (`4c216c8`) and 3 (`2fcbdc6`) were each accepted with limits, and the owner accepted `2fcbdc6` (`PX-512-OA-2fcbdc6`). The design is recorded in `PX-512-DESIGN-c2b376c`. Integrated on private `main` at `7359188` and packaged for private use (`PX-512-PRIVATE-RELEASE-5.12`). Public release remains **BLOCKED by PX-A02**.

- [x] Gate 1: shared views, presentation state and controller, settings 7, theme meanings, text sizes, themed dialogs, `N1` and `N2`
- [x] Gate 2: redesigned Basic, Immersive overlays and fullscreen, and the Gate 1 review findings `F-G1-01` to `F-G1-03`
- [x] Gate 3: media reveal, Mini Player for films, discs, network streams and services, subtitles above floating controls, and `F-G2-02` and `F-G2-03`
- [x] Owner check of the Mini Player and return with signed-in Prime Video, Netflix and Hulu
- [x] Owner check of physical DVD and Blu-ray playback with the new presentation, on a development build with locally supplied disc components
- [x] Release packages with the WebView2 SDK files and license

Accepted limitations and deferred work:

- [ ] Slow DVD start. In the owner session a disc took 34 seconds to load, and stopping an earlier attempt needed the DVD process to be ended after 3 seconds. The cause was not investigated
- [ ] Raise subtitles on DVDs too. Floating controls can cover them. This needs a new command for the DVD process
- [ ] Bound the wait for a stalled optical drive when closing (`F-G2-01`, deferred hardening)
- [ ] `F-G3-01` (tests): the check `network service: loading, buffering, seeking and the end follow the engine` can fail now and then, because its simulated file ends before the length is known. Three of three repeats passed. Make the check wait for the length
- [ ] Online TMDB lookup: the owner session's log and cache show two successful lookups. This was not qualified independently, and slow or failing servers were not tested
- [ ] Mixed display scaling. The application is still only system-DPI aware
- Not qualified: HDR, screen readers and Windows 10

## v1.0-dev.5.11 WebView2 Streaming Services

Status: closed as **ACCEPT WITH LIMITS**. The independent review of `464e969` (`PX-511-R1-REVIEW-464e969`) confirmed that the core defect in each of the findings `R1`–`R11` is corrected; CD accepted it on 2026-12-30 and authorized integration. It is on private `main` and was first packaged with `1.0-dev.5.12`.

- [x] Reusable, lazily initialized embedded WebView2 host (`StreamingServiceHost`) with missing-runtime and browser-crash fallback panels
- [x] User-configurable **My Services** library (`services.json`, fail-closed on read failure) supporting add, edit (live-reloading active service), open, and remove by name and URL
- [x] Isolated persistent per-service browser profiles under `%LOCALAPPDATA%\ParallaxStudio\services\<id>\`, preserved by default on removal with explicit **Saved profiles** restore / permanent-delete management and delete-before-remove retry safety (`R2`)
- [x] HTTPS-by-default policy with explicit local/self-hosted HTTP opt-in; TLS certificate validation never bypassed; origin-only logging/redaction
- [x] Unsolicited popups blocked (`IsUserInitiated`), user-initiated HTTP(S) popups bounded (`MaxOpenPopups = 2`) in neutrally titled `StreamingAuthPopupWindow` sharing the isolated profile; downloads, external schemes, and host bridges blocked (`R1`)
- [x] Surface switching cancels pending native playback intents (including async optical-disc opens) and aborts on failed stop (`R3`); HTML5 fullscreen bridge, `F11`/`Esc` exit, and preserved themes/keyboard bindings
- [x] Real WebView2 security and lifecycle regression checks in `Presentation.Tests` (`R4`)
- [x] Owner demonstration confirmed **PASS** for authentication, DRM video, audio, playback controls, and session persistence across restart on **Prime Video**, **Netflix**, and **Hulu**
- [x] Independent verification of `PX-511-R1` corrections, with limits

Remaining limitations:

- Requires Microsoft Edge WebView2 Runtime on the host machine (native playback remains unaffected if absent)
- Live DRM playback compatibility depends on each streaming provider's current WebView2/Edge EME policy; hardware-protected DRM surfaces (observed on Netflix) render black in OS screenshots while displaying video normally on screen
- Browser profile storage uses the standard `%LOCALAPPDATA%\ParallaxStudio\services\<id>\` root (`AppPaths` / `SpecialFolder.LocalApplicationData`, same `REV-510-03` boundary)
- A sign-in popup must open soon after the user's click. In testing 4 seconds worked and 7 seconds was blocked. The owner demonstrations predate this rule, so watch the next sign-in on each service
- `services.json` and `preserved-services.json` store addresses exactly as entered, including any token in them
- Public release remains **BLOCKED by PX-A02**

Follow-ups from the independent review. None is fixed in `1.0-dev.5.11`:

- [x] `N1`, fixed in `PX-512` Gate 1 (Low, regression from the `R3` correction): opening a service during a film does not save the current position first. Up to about 10 seconds of progress can be lost
- [x] `N2`, fixed in `PX-512` Gate 1 (Low, older than the corrections): a file, stream or disc opened while a service is waiting for native playback to stop can leave both active
- [ ] `N3` (Low, new code in the `R2` correction): if `preserved-services.json` is damaged, unreadable or locked, some saved profiles can no longer be restored, only deleted. The browser data itself is kept
- [ ] `N4` (Low, regression from the `R5` correction): saving any edit to the open service, even only its name, returns it to its start page
- [ ] `N5` (Low, tests): nothing protects the popup window's permission, navigation and external-scheme handlers, microphone denial, download blocking or the `F11` exit against future changes. The live test also uses a fixed port range and can fail when a port is taken
- [x] WebView2 packaging, done in `1.0-dev.5.12`: the packages contain the WebView2 SDK license and notice, and the gate requires them and the SDK files

## v1.0-dev.5.10 — Native network playback

Status: closed as **ACCEPT WITH LIMITS** (integrated on local `main` at `5697abd`; optional desktop acceptance check waived following conclusive Windows Sandbox evidence and independent review `PX-510-NET-OA-CORRECTION-REVIEW`).

- [x] Direct HTTP/HTTPS media, HLS on demand, live HLS and live audio through libmpv
- [x] Security policy enforced for every engine entry, including entries of local playlists
- [x] 45-second loading limit, buffering, truthful length, seeking and ending
- [x] No saved addresses, positions, history or online lookups for network streams
- [x] Independent correction verification, owner acceptance, `COR-01` / `OA-F2` corrections, and independent review, with limits

Deferred, each needs its own decision:

- WebVTT subtitles in HLS. The qualified format list refuses such streams completely
- Redirects. Many media links use them, for example Internet Archive; all are refused for now. Secure redirects need their own qualification (`OA-F4`)
- MPEG-DASH. The pinned engine hangs when a DASH stream is interrupted; revisit with a newer libmpv
- Remote M3U/PLS playlists, URL history, reconnecting and DVR
- Local files opened after a paused or finished local file can start paused. This is existing behavior and was not changed
- Actual packaged executable profile isolation (`REV-510-03`, pre-existing `AppPaths` / `SpecialFolder.LocalApplicationData` behavior; remains an owner-acceptance check)
- Accepted limitations from owner acceptance: a false seek confirmation is possible if updates stall for over two seconds while the server ignores the seek (`COR-02`); "Playback finished." after a far seek that the server ignores (`OA-F1`); single-key shortcuts are ignored while the timeline has the keyboard (`OA-F3`); playback errors are small and easy to miss (`OA-F5`). Switching from a stream to a physical disc and physical DVDs were not tested

## v1.0-dev.5.9 Blu-ray provider capability reporting and SUP-3 closure (SUP-3)

See SUP-3 under Supplemental work items. Version `1.0-dev.5.9` is consumed by SUP-3 closure (including delayed local-file completion `R4R-D1` and permanent regression coverage). Network playback is not part of `1.0-dev.5.9`.

## v1.0-dev.5.7 Interim LibMMBD detection and protected Blu-ray notice

- [x] Static LibMMBD provider inspection with Missing / Present but unusable / Statically compatible / Active states; no vendor code loaded or executed
- [x] Provider re-evaluated on each Blu-ray attempt, without a restart
- [x] Blu-ray protection classification (Protected / Unprotected / Unknown) as a routing signal
- [x] Unprotected Blu-rays never blocked by a missing `KEYDB.cfg`
- [x] Nonblocking, dismissible protected-Blu-ray notice, once per disc per session, with an optional MakeMKV link
- [ ] Protected Blu-ray playback in public builds without redistributing LibMMBD (Parallax Disc Engine, separate project)

## v1.0-dev.5.6 Installer and public release packaging


- [x] Windows installer (Inno Setup): per-user `%LOCALAPPDATA%\Programs` install without administrator rights (Cadence convention), publisher `Typezer∅`, Start Menu/desktop shortcuts, Apps & features entry, in-place upgrade
- [x] Uninstall removes application files and preserves `%LOCALAPPDATA%\ParallaxStudio`
- [x] Uninstall removes only installer-owned files; destinations overlapping user data are refused (PX-A01)
- [x] Self-contained win-x64 portable ZIP built deterministically from the same verified stage
- [x] Verified public stage built from an isolated source snapshot, never from development `bin\` output
- [x] Fail-closed contamination gate for MakeMKV/LibMMBD, libaacs, libbdplus and libdvdcss (by name, known hash and content marker), with runtime-pack hash provenance
- [x] Contamination fixture suite, including end-to-end refusal by the ZIP and installer builders
- [x] SHA-256 sidecars and `SHA256SUMS.txt`
- [x] Release artifact verification (12 checks, optional installer round trip)
- [x] Single `VERSION` source with consistency checks across `AppIdentity`, project files and installer metadata
- [x] License inventory and source-availability obligations of the bundled libmpv: superseded for new packages, which do not contain it since `PX-513`. It stays open for packages up to `1.0-dev.5.12`, which contain it
- [ ] Code signing for the installer and executables
- [ ] Signed update manifest and in-app updater (Typezer∅ Windows release standard, as in Cadence Studio)
- [ ] Share one .NET runtime between the app, DVD host and DVD probe to reduce package size
- [ ] Reliable protected Blu-ray playback in public builds. Installer validation found that a user-installed LibMMBD was not used; on 2026-12-27 a public build did use one that was present in System32. The outcome depends on the machine, and the lookup path is not established

## Optical-media milestone — v1.0-dev.5.5.x

- [x] Protected Blu-ray playback through locally installed MakeMKV LibMMBD when available
- [x] MakeMKV-backed Blu-ray title discovery and direct title switching
- [x] DVD playback isolated from the WPF process
- [x] DVD title discovery with serialized drive access and cancellation
- [x] Full-disc DVD title mapping by runtime instead of raw numeric assumptions
- [x] Audio, subtitle, chapter, seek, volume, and fullscreen controls during disc playback
- [x] Automatic optical-media change detection and disc-specific title caches
- [ ] Validate DVD mappings across additional publishers, TV sets, and movie discs
- [ ] Persist verified DVD mappings between sessions
- [ ] Improve unknown/structural DVD title naming with optional metadata enrichment
- [ ] Harden disc ejection and host recovery during active playback
- [ ] Interactive DVD menus (deferred until direct-title playback is fully hardened)

## v1.0-dev.1 — Foundation

- [x] Independent solution and project identity
- [x] C# / WPF / XAML application shell
- [x] MVVM base classes and commands
- [x] Central theme and reusable control styles
- [x] Native WPF child-window video host
- [x] Core playback, track, disc, resume, settings, and logging contracts
- [x] Direct dynamic libmpv adapter
- [x] Foundation open, pause, stop, seek, and volume commands
- [x] Independent settings, resume store, and logging
- [x] Optical-drive discovery
- [x] Fullscreen and keyboard routing foundation
- [x] App icon, build scripts, architecture notes, roadmap, and changelog

## v1.0-dev.2 — Playback state and controls

- [x] Dedicated libmpv polling/event handling with safe cancellation
- [x] Observe core pause, time, duration, idle, load, and end state
- [x] Accurate position/duration slider with seeking
- [x] Play, pause, stop, relative seek, volume, and mute
- [x] File drag-and-drop
- [x] Media-open/native errors surfaced through status/logging
- [ ] Complete shortcut parity and frame-step polish

## v1.0-dev.3 — Tracks and chapters

- [x] Parse media tracks into Core models
- [x] Audio and subtitle track picker with readable labels
- [x] Subtitle Off state
- [x] Chapter parsing and timestamp navigation
- [x] Refresh tracks after media/title changes
- [x] Preserve active session selections where supported

## v1.0-dev.4 — Resume and session reliability

- [ ] Per-file watch-later checkpoints using the independent resume store
- [ ] Resume thresholds that avoid saving near the beginning or credits-end
- [ ] Restore prompt / automatic resume policy matching proven Parallax behavior
- [ ] Periodic crash-safe checkpoints
- [x] Window/appearance settings foundation
- [ ] Corrupt-state recovery UI and diagnostic export

## v1.0-dev.5 — DVD and Blu-ray workflows

- [x] Disc picker/detection with drive label, type, and readiness
- [x] DVD and Blu-ray device configuration through libmpv
- [x] Blu-ray main-feature playback and direct title switching
- [x] MakeMKV-backed title discovery
- [x] Protected Blu-ray LibMMBD compatibility path
- [x] DVD isolated playback host
- [x] DVD full-disc title mapping/reconciliation
- [x] Chapter/audio/subtitle navigation for active disc titles
- [ ] Persist disc mappings and user corrections
- [ ] Single-title play-all episode splitting and gap-detection workflow
- [x] Clear encrypted-disc dependency and failure reporting
- [x] Disc eject / media-change handling

## v1.0-dev.6 — Fullscreen and control auto-hide

- [ ] Borderless multi-monitor fullscreen on the active display
- [ ] Auto-hide controls and cursor after inactivity
- [ ] Immediate reveal on mouse or keyboard activity
- [ ] Reliable `F`, double-click, and `Esc` transitions
- [ ] Preserve and restore normal-window geometry
- [ ] Prevent focus loss and phantom taskbar exposure

## v1.0-dev.7 — Player polish

- [ ] Refined cinematic seek and volume sliders
- [ ] Premium command states and focus treatment
- [ ] Compact and expanded player layouts
- [ ] Now-playing/title-browser presentation polish
- [ ] High-DPI, ultrawide, multi-monitor, HDR, and VRR validation
- [ ] Accessibility names, keyboard focus, contrast, and screen-reader pass
- [x] New Parallax Studio application icon
- [ ] Final cross-suite branding and presentation polish

## v1.0-dev.8 — Screenshots, packaging, and hardening

- [ ] Screenshot command and configurable save folder
- [x] Portable ZIP publish (v1.0-dev.5.6)
- [x] Self-contained Windows x64 publish (v1.0-dev.5.6)
- [x] Windows installer (v1.0-dev.5.6)
- [ ] Automated Core and Infrastructure tests
- [ ] Long-playback, repeated-open, disc, resume, and fullscreen soak tests
- [ ] Upgrade-safe settings schema and reproducible version stamping
- [ ] Third-party redistribution/license review for packaged native components (exclusions enforced in v1.0-dev.5.6; libmpv no longer packaged since v1.0-dev.5.13)
- [x] README screenshots and user guide (`docs/USER_GUIDE.md`)
- [ ] Application updater using the Typezer∅ Windows release standard

## Supplemental work items (owner direction, 2026-12-27)

These are separate work items. They do not interrupt or re-gate an active milestone, and each needs its own implementation authorization and version assignment.

### SUP-1 — Mini Player / floating window

Status: implemented in `1.0-dev.5.12` (`PX-512` Gate 3) within the limits listed there. Mixed display scaling is not qualified.

- [x] Toggle between the standard interface and Mini Player, and restore the full interface
- [x] Resizable floating window that maintains the video's display aspect ratio
- [x] Optional **Always on Top**, remembered across restarts
- [x] Window size and position remembered across restarts, separately from the standard window
- [x] Minimal controls (play/pause, seek, volume, mute) that appear on mouse movement and hide automatically
- [x] Position, audio track and subtitle selection preserved across mode switches, without restarting the playback session
- [ ] Multiple monitors and mixed DPI scaling
- [x] Safe recovery when the remembered monitor is disconnected
- [x] Local files and optical media first; streaming only where the provider and WebView2 technically support it

Design constraints:

- One playback session. Mini Player is a presentation mode of the existing main window, like fullscreen. The `VideoSurfaceHost` HWND given to libmpv (`wid`) and to the DVD playback host stays the same.
- Never remove `VideoSurfaceHost` from the visual tree to switch modes. The playback service does not re-attach an initialized libmpv context to a new HWND. (On .NET 10 the HWND survives removal and even a move to another window; earlier versions of this note said it is destroyed.)
- Controls stay in a separate owned window, because WPF content cannot cover the native video surface. The same applies to WebView2, whose composition control cannot play protected video.
- Prerequisites found in the current fullscreen code: window geometry is not separated by mode, physical monitor pixels are used as WPF units, and the on-screen check tests the virtual desktop's bounding box instead of real monitors.

### SUP-2 — UHD Blu-ray validation

Status: **Initial physical UHD playback demonstrated — formal validation pending.**

One physical UHD disc (*Akira*, 3840×2160 HEVC Main 10, PQ source, Japanese Dolby TrueHD 5.1, 22 chapters, 2:04:19) played in a 1.0-dev.5.7 development build on 2026-12-27, including seeking and PGS subtitles. After an application restart the owner confirmed picture, sound, seeking, English subtitles and stability again on the same LG BU40N drive (firmware 1.00). Playback of this disc is reproducible on that setup. This is not UHD qualification or a support claim. See [docs/OPTICAL_MEDIA.md](docs/OPTICAL_MEDIA.md).

- [ ] Sustained playback
- [ ] Additional UHD discs
- [ ] Chapter navigation
- [ ] Audio track switching
- [ ] Actual audio output format (the first session opened a stereo output)
- [ ] Actual HDR display output
- [x] Reproducibility after application restart (one disc, one drive; owner-confirmed 2026-12-27)
- [x] Reproducibility across development and installed builds: the same disc and drive with the installed `1.0-dev.5.16`, picture and sound confirmed by the owner on 2026-12-31 (`PX-518`)
- [x] Runtime provider identification (staged LibMMBD module and MakeMKV backend process captured during playback)

A second UHD disc could not be read by the drive, also outside Parallax Studio. Whether the disc or the drive was at fault is open. Two findings are deferred: an unreadable disc is reported as an AACS error (`F-518-01`), and closing Parallax Studio can hang while a disc read is stuck (`F-518-02`).

Purchasing another optical drive is deferred until the existing hardware has been evaluated.

### SUP-3 — Blu-ray provider reporting and loading feedback

Status: implemented across `v1.0-dev.5.8` and `v1.0-dev.5.9` (including delayed local-file completion `R4R-D1` and permanent regression coverage for `R4-Q1`, `R4R-O1`, `R4R-D1`, and `R5R-O3`). Findings F1 to F3, R1-D1, R2-D1, R3-D1 to R3-D5, R4R-D1, and R5R-D1 are addressed. SUP-3 R5 closed on 2026-12-28 as **ACCEPT WITH LIMITS** and is on private `main`. Public release remains **BLOCKED by PX-A02**.

- [x] Validate the staged `libaacs.dll`/`libbdplus.dll` themselves, so a MakeMKV update no longer makes a working provider look unusable
- [x] Report a staged provider that differs from the installed MakeMKV version as diagnostic information, not as a failure
- [x] Separate static provider state from what is observed at runtime for one disc and load
- [x] Clear the notice for the current disc and session only after an identified provider and 10 seconds of clean playback, never on file load alone and never by suppressing it unconditionally
- [x] Log the provider module that is actually loaded, not only the files that are present
- [x] Report an installed provider that is not staged without predicting whether a disc plays (F1)
- [x] Attribute playback events to a request by libmpv entry id (F2) and treat lost event history as incomplete evidence (F3)
- [x] Use an error as the cause of a failure only when it belongs to the current request; keep and mark every other error in the log (R1-D1)
- [x] Complete delayed local-file presentation and single-execution resume for owning requests without weakening cancellation or supersession (`R4R-D1`)
- [ ] Show an "Opening disc" state while a disc loads instead of the bare native surface, which paints gray on current Windows (deferred)

### R5R-D2 — Saved-position integrity during file replacement

Status: implementation and independent review complete. Candidate `96d70b2` corrects the cross-file saved-position corruption described below. Independent verdict: **ACCEPT WITH LIMITS**. Integrated on private `main` at `4f08555`. The accepted `1.0-dev.5.9` artifacts are unchanged.

- **Origin:** Pre-dates SUP-3 (dates from commit `98a88bf`, 2026-10-25; reproduces identically on R4 and R5).
- **Affected behavior:** When opening a second local file while an earlier file (at least 30 s in) is playing, a poll of the earlier file can persist the old file's playback position under the new file's path, overwriting the new file's saved resume position and causing it to resume at the wrong timestamp.
- **Cause:** The view model changed the checkpoint path and reset its throttle before the playback service acquired the open gate. The departing request could still publish a valid poll in that interval.
- **Independent reproduction evidence & limitations:** Demonstrated in `PxSUP3-R5-Review-1da168b` (`probes/adversarial`): `X03` (deterministic gate before `OpenFileAsync`: new file's saved 300 s overwritten with 1001 s on every run in both R4 and R5) and `X04` (forced poll contention: 4/25 and 1/25 on R4, 2/25 and 2/25 on R5). Real-world occurrence frequency was not measured.
- **Original correction:** Each new intent revokes checkpoint ownership. A completed file open binds the requested path to its playback request ID after resume lookup and any seek. Polls and completion cleanup must match that owner. Stop captures the departing owner and snapshot before cancellation. See `TESTING.md` for the gated regression; retain X04 as a supplemental contention check.

**Saved-position retention follow-up (unreleased):** F1/F2/F4 implementation and independent review are complete for candidate `23c7722`. Gemini's technical disposition is **ACCEPT WITH LIMITS**, with CD concurrence. Integrated on private `main` at `ff3b3a2` by owner-authorized fast-forward and synchronized to private Forgejo on 2026-12-29. F3 was resolved in the original documentation update. SUP-3 R5 and R5R-D2 remain closed as **ACCEPT WITH LIMITS**; public release remains **BLOCKED by PX-A02**. See `TESTING.md` for the separately attributed qualification results, mutation distinctions and limitations.

- **F1:** A refused control on settled playback reports an error without treating the command as an end-file event. Terminal failures still invalidate checkpoint ownership.
- **F2:** Suspend writes during replacement. Restore only a completed file owner when the current attempt is refused and the same request and path remain active. Never grant ownership to a pending resume or to an optical title.
- **F4:** Cover forced shutdown saves and cancellation during resume lookup or seek. See `TESTING.md` for controls and evidence boundaries.

**Unverified observations, not confirmed defects:** A failed playlist entry might suppress saves for later entries. A race in `SetVolumeAsync` might pair an old position with a new request ID. Neither hypothesis was tested.

### Deferred independent retention-review findings

All four findings are nonblocking for the technically accepted candidate and deferred to separately authorized work; integration included no implementation of them:

- **F-REV-01 — Informational, test gap:** Removing `intent.IsCancellationRequested` from `RestoreAfterRefusal` survived the committed outcome tests. The production guard is present and correct according to the independent review. Deferred test hardening should cancel an earlier refused replacement while a newer replacement remains pending.
- **F-REV-02 — Low/Informational, pre-existing implementation defect:** `TogglePauseAsync` changes `_paused` before the native pause-property operation succeeds. Following a refusal, an immediate retry can write the opposite value before the next playback poll corrects the cached state; the independent probe observed `pauseWrites=[yes->no]`. The candidate's recoverable-command handling keeps playback active and makes this retry behavior reachable. Deferred playback-control correction; no saved-position integrity impact was demonstrated.
- **F-REV-03 — Informational, test gap:** The committed `FakeMpv` property-setting stub does not exercise property-setting refusal. Independent edge-case probing verified recoverable property-setting failures. Deferred permanent test hardening.
- **F-REV-04 — Informational, pre-existing behavior:** `BeginIntent` clears `_presentedRequest`, and `RestoreAfterRefusal` does not restore it. Later terminal events from the original request may not refresh `StatusText`. Checkpoint persistence and EOF cleanup remain unaffected according to the independent review. Deferred playback-status correction.

### Multi-digit development-version packaging (unreleased)

Status on 2026-12-29: implementation and independent review complete for candidate `e1618b2`. Gemini's technical disposition is **ACCEPT WITH LIMITS**, accepted by CD, with no material production defects. It is integrated on private `main` and has been used for every version since `1.0-dev.5.10`. Public release remains **BLOCKED by PX-A02**. See `docs/PACKAGING.md`, "Version numbers", for the mapping and `TESTING.md` for qualification results and limits.

All four review findings are nonblocking:

- **F-VER-01 — documentation reconciled, test deferred:** The converter refuses surrounding whitespace, while the `VERSION` file reader trims it first. `docs/PACKAGING.md` now states both. A regression check that reads padded `VERSION` files through `Get-PxVersionInfo` is deferred.
- **F-VER-02 — documentation reconciled:** Statements that early versions were never packaged now give the evidence and its limits. The historical count is eight application versions, seven project-file informational versions and five numeric file versions.
- **F-VER-03 — deferred test improvement:** The regression test places a non-ASCII digit only in the first position of a component, so a fault that accepts one in the second position (such as `1.0-dev.5.1` followed by U+0669) survives. The production pattern is ASCII-only and refuses both. Add that input, and make the malformed-input check depend less on exact error text, so that it shows whether an older module accepts bad input.
- **F-VER-04 — deferred qualification improvements:** In a future installer qualification, cover:
  - unowned files checked by content and through uninstall after an upgrade;
  - a populated profile with settings and resume positions;
  - application exit codes and error or warning log lines;
  - application launch and preservation checks after the `1.0-dev.5.6` upgrade, after a downgrade and after returning to the newer version;
  - upgrades from `1.0-dev.5.7`, `1.0-dev.5.8` and the previously accepted `1.0-dev.5.9`;
  - custom installation folders and upgrades while the application is running;
  - the remaining registration values and Start Menu shortcut targets.

### Remaining development sequence

1. F1/F2/F4 integration preparation: complete.
2. F1/F2/F4 owner-authorized local fast-forward integration: complete at `ff3b3a2`.
3. F1/F2/F4 local integration and preservation verification: complete within its recorded limits.
4. F1/F2/F4 private Forgejo synchronization: complete at `ff3b3a2`.
5. Multi-digit development-version packaging, required before the next development version: complete.
6. Streaming development: complete in `1.0-dev.5.10` and `1.0-dev.5.11`.

This sequence does not expand existing milestones. SUP-4, Parallax Share and updater work remain separate future scopes.

### Deferred Observations and Existing Deferred Scope

- **R5R-O2 (deferred):** If one playlist entry fails and the next entry starts and loads in separate polls, `"File loading failed"` can remain displayed because `Apply` replaces it only on a direct `Faulted`-to-`Playing` transition (`X02`, pre-existing in R4 and R5).
- **A5 / R3-D6:** Deferred to `SUP-4`.
- **SUP-3 F4 — provider-absent protected-playback qualification:** Deferred and unverified. This older qualification gap is distinct from the completed saved-position retention F4 shutdown-persistence coverage.
- **P1.5:** Untested.
- **PX-A02:** Remains a public-release blocker. New packages no longer contain libmpv (`PX-513`); the licensing questions `L01` to `L05` are open.
- **SUP-3 R5 owner physical-disc acceptance:** Closed with limits on 2026-12-28. R5R-D2 does not reopen it.
- **Stable-release numeric version (release-policy decision):** `1.0.0.0` would sort below every development build, so the numeric file version of stable `1.0` must be decided before that release. No stable mapping is implemented. See `docs/PACKAGING.md`, "Version numbers".
- **Owner-profile TMDB cache cleanup (24 files from R4 review):** Separate authorization required.

### SUP-4 — Indexed Blu-ray titles without a playlist name

Status: recorded, not started. Needs its own authorization. This is an inherited limitation, not part of SUP-3.

MakeMKV names some bonus titles by their stream file (`.m2ts`) instead of a playlist (`.mpls`). The title mapping treats that name as a playlist, finds no matching libbluray edition and refuses the title before playback. On the disc tested, titles 11 (`00008.m2ts`) and 8 (`00005.m2ts`) are refused, while title 2 (`01004.mpls`) resolves and plays. The refusal is deliberate behavior on uncertain evidence; replacing the extension, assuming equal numbers or forcing a runtime match is not safe.

- [ ] Keep the source file name separate from a validated playlist name
- [ ] Define which evidence is enough for a stream-only title, and keep refusing ambiguous or conflicting matches
- [ ] Find out separately why a loading indication can remain visible after a refusal (open question, cause not established)

## v1.0 — Stable

- [ ] Proven Parallax playback, disc, tracks, resume, fullscreen, and control workflows ported
- [ ] No dependency on the PowerShell/WinForms runtime
- [ ] Stable native resource ownership and shutdown
- [ ] Clean install, run, update, and recovery paths
- [ ] Original Parallax remains available as the stable classic implementation

## Parked until after v1.0

- URL history UI
- Shader profile management
- Advanced video/audio filters
- Playlist and media-library features
- Windows media controls and taskbar thumbnail commands
- Automatic metadata providers beyond the minimal disc-title enrichment needed for optical-media usability
