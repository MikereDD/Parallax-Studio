# Parallax Studio v1.0-dev.5.17 Test Guide

`1.0-dev.5.17` differs from `1.0-dev.5.16` only in the version number and in documents, so the results below stay valid. The packages are built with `packaging\New-Release.ps1` and its checks.

## Framework-dependent packages (`PX-517`)

```powershell
.\packaging\Test-VersionMapping.ps1
.\packaging\Test-GateDetection.ps1
.\packaging\Test-InstallerUninstallSafety.ps1
.\scripts\Test-UserManagedLibraries.ps1
$env:PARALLAX_STUDIO_LIBMPV = '<folder>\libmpv-2.dll'   # optional: the accepted file, used as a contamination sample
.\packaging\New-Release.ps1
```

Under `src`, only version numbers changed. The real packages are checked in an offline Windows Sandbox, which has no .NET at first: refusal without the runtime, fresh installation, upgrades from the real `1.0-dev.5.12` and `1.0-dev.5.15`, the return to `1.0-dev.5.15`, and the portable package. Microsoft's runtime installer is used in the Sandbox only. Results are recorded in `PX-517-IMPLEMENTATION-e2582c8`.

The three test scripts use work folders under `artifacts`, no longer the system's temporary folder, which can forbid deletion (`F-REV-516-04`).

## Private development package (`PX-515`)

```powershell
.\packaging\Test-VersionMapping.ps1
.\packaging\Test-GateDetection.ps1
.\packaging\Test-InstallerUninstallSafety.ps1
$env:PARALLAX_STUDIO_LIBMPV = '<folder>\libmpv-2.dll'   # optional: the accepted file, used as a contamination sample
.\packaging\New-Release.ps1
```

`src` of `1.0-dev.5.15` differs from `1.0-dev.5.14` only in version numbers, so its test results stay valid. Fresh installation, the upgrade from the real `1.0-dev.5.12` package, the return to it, and the portable package are checked in an offline Windows Sandbox. Results are recorded in `PX-515-IMPLEMENTATION-016c3f9`.

## `1.0-dev.5.14` acceptance record (`PX-514`)

These are retained results. Full evidence is recorded in `PX-514-IMPLEMENTATION-26895a4`, `PX-514-REVIEW-016c3f9` (independent review) and `PX-514-OA-016c3f9` (owner acceptance), all for `016c3f9`.

- Independent review: TMDB 55 of 55, Presentation 1,540 of 1,540, gate detection 33 of 33 and two selected engine checks passed. Findings `F-REV-514-01` and `F-REV-514-02`, see `ROADMAP.md`.
- Owner acceptance on 2026-12-31: **PASS** with one film, one computer, the default layout and theme, and TMDB data made for the test. No optical disc or network stream was played, and the real TMDB service was not used.

## Engine message, TMDB data and packaging checks (`PX-514`)

```powershell
dotnet run --project tests/ParallaxStudio.TmdbArtwork.Tests -c Release
dotnet run --project tests/ParallaxStudio.Presentation.Tests -c Release
dotnet run --project tests/ParallaxStudio.Infrastructure.Tests -c Release -- engine
.\packaging\Test-GateDetection.ps1
```

The solution file does not contain the test projects; `dotnet run` builds them. After `dotnet build ParallaxStudio.sln` alone, an existing test program is out of date.

- `RetentionChecks.cs`: the 180-day limit, original dates of copied and extended entries, the sweep, deletion during every stage of a request, files in use, interrupted deletion, and TMDB's refusals. TMDB is simulated.
- `EngineNoticeAndTmdbChecks.cs`: the message and its button for every kind of open, that nothing is opened again by itself, deletion with a complete throwaway profile, and logo and notice in every theme and text size.
- `EngineChecks.cs`: the reason reaches the caller for files, streams, DVD and Blu-ray, also when the engine file changed after loading.
- `Test-GateDetection.ps1`: markers and checksums, without a stage. `Test-PublicStageGate.ps1` has a new case that needs a stage, so it first runs with the package of `1.0-dev.5.15`.

Manual check, with a new profile:

1. Without an engine, open a film, a DVD and a Blu-ray. Each message must name the engine and offer **Choose file**. Cancel, then choose a wrong file, then the accepted one. The message must go, and nothing may start by itself.
2. Play a film with a TMDB match. In Settings, press **Delete TMDB data** and cancel; nothing may change. Press it again and confirm. Poster, year and plot must go while the film keeps playing, and online posters must be off.
3. Repeat with a `poster.jpg` beside the film. That picture must stay.

## `1.0-dev.5.13` acceptance record (`PX-513`)

These are retained results. Full evidence is recorded in `PX-513-EXTERNAL-ENGINE-7359188` (implementation), `PX-513-EXTERNAL-ENGINE-REVIEW-26895a4` (independent review) and `PX-513-OA-26895a4` (owner acceptance), all for `26895a4`.

- Implementation: Infrastructure 256, Presentation 1,366 and TMDB 36 checks passed in Release and Debug, with the accepted engine.
- Independent review: 38 of 38 engine checks passed. Findings `F1` and `F2`, see `ROADMAP.md`.
- Owner acceptance on 2026-12-31: **PASS** for choosing the engine, both decoding settings, a physical DVD, a physical protected Blu-ray, layouts, Mini Player and streaming services. The build was a development build with locally supplied disc components, which packages do not contain. Playback of a protected disc is not an independent verification of its decryption.
- Not run for this version: `packaging\Test-InstallerUninstallSafety.ps1`. It first ran in `PX-515`.

## External playback engine (`PX-513`)

```powershell
$env:PARALLAX_STUDIO_LIBMPV = '<folder>\libmpv-2.dll'   # the accepted file, see README.md
$env:PARALLAX_TEST_MEDIA    = '<folder>'                # h264_ac3_aac_subs.mkv and mpeg2_mp2.ts
dotnet build ParallaxStudio.sln -c Release
dotnet run --project tests/ParallaxStudio.Infrastructure.Tests -c Release -- engine
```

`EngineChecks.cs` covers refused files (missing, damaged, other architecture, other library, one changed bit), the override, no discovery beside the program, in the working directory or in `PATH`, a planted dependency, choosing an engine without a restart, the real DVD host and probe, and decoding. The decoding checks play into a hidden window and read the decoder mpv reports, so GPU rendering alone does not pass; they need a graphics card that decodes H.264. Without the engine or the films these checks print `SKIP`, which is not a pass. `EngineViewModelChecks.cs` in the Presentation suite covers the setting, its persistence and the messages.

Manual check:

1. Start with a new profile. The start screen must offer to choose the engine, and streaming services must open.
2. Choose another DLL. The message must say why it is refused.
3. Choose the accepted file. A film must play without a restart, and the choice must survive one.
4. Switch **Video decoding** while a film plays. Picture, sound and position must continue. The log names the decoder.

Upgrades: run `packaging\Test-InstallerUninstallSafety.ps1` before the next package. Cases 5 to 8 cover legacy libmpv files.

## `1.0-dev.5.12` acceptance record (`PX-512`)

These are retained results, not new runs for this entry. Full evidence is recorded in `PX-512-G3-4c216c8` (implementation), `PX-512-G3-REVIEW-2fcbdc6` (independent review) and `PX-512-OA-2fcbdc6` (owner acceptance), all for `2fcbdc6`.

- Implementation: Presentation 1,353, TMDB 36 and Infrastructure 243 checks passed in Release and Debug.
- Independent review: Presentation 1,353 and TMDB 36 passed. Infrastructure 242 of 243; the remaining check passed three of three repeats (`F-G3-01`, see `ROADMAP.md`). In both, 21 Infrastructure checks were skipped because they need libmpv beside the tests.
- Owner acceptance on 2026-12-30: **PASS** for Blu-ray, DVD, local films, the introduction card, the Mini Player, and Prime Video, Netflix and Hulu with Mini Player and return. The build was a development build with locally supplied disc components, which the packages do not contain.
- Online TMDB lookup is supported by the log and cache of the owner session. It was not qualified independently.

## Introducing films, and the Mini Player (`PX-512` Gate 3)

Covered by the Presentation suite (`MediaAndMiniPlayerChecks.cs`, and the live WebView2 group for services): when the card appears, waits, holds, ends and stays away; confirmed and unconfirmed media, late matches, discs with several titles; size, place and shape of the Mini Player on real and missing screens; its real window through every change of shape; the page and session of a service; subtitle commands under rapid changes. The Infrastructure suite covers the exact return of the subtitle position and the picture shape.

Manual check:

1. Open a film with a TMDB match, one without, and a disc. The card must show only what is certain, and must not return when the film is opened again.
2. Press `P` from Immersive, Basic and fullscreen, and return each time. The film must not jump, and the window must return to its place.
3. Drag the Mini Player by its picture, and resize it at every edge and corner. The picture must keep its shape.
4. With subtitles on, move the pointer until the transport appears. The subtitles must stay readable.
5. Repeat 1 to 3 with a DVD and a Blu-ray.
6. Open each signed-in service, start a video, switch to the Mini Player, and use the page's own fullscreen. Sign-in, picture and sound must continue.

Not covered by the suites: physical discs and signed-in services (see the owner acceptance above), HDR, mixed display scaling, screen readers, and real pointer dragging.

## Basic and Immersive (`PX-512` Gate 2)

Covered by the Presentation suite (`OverlayPresentationChecks.cs`): when controls show, stay and fade; pins and window edges; layouts, pages, `Esc` and problem messages; the floating windows in the real main window (place, order, move, resize, minimize, narrow window, fullscreen, layout changes on one video surface); keyboard focus between them; and unusable window sizes in the settings file. The keyboard group prints `SKIP` when Windows does not let the test window become active.

Manual check, with a film playing:

1. Leave the pointer still: only video remains. Move it in the upper half, then the lower half. Rest at the left and right edges.
2. Pin a panel, minimize and restore, then enter and leave fullscreen. The panel must stay.
3. Drag the window by its top region and resize it at every edge and corner.
4. Switch between Immersive and Basic several times, also in Settings and while paused. The film must not jump or stop.
5. Use only the keyboard: `Tab`, `F6`, `I`, `T`, `Esc`, `Space`, the arrows and `F`.
6. Repeat 1 to 4 with a DVD and a Blu-ray.
7. Open a service in both layouts. No Parallax control may cover its page.

Not covered: physical discs, HDR, mixed display scaling, screen readers, and real pointer dragging.

## Presentation foundation (`PX-512` Gate 1)

Covered by the Presentation suite (`PresentationFoundationChecks.cs`, `ServiceHandoffChecks.cs`): layout and window shape rules, restoring windows across monitors and gaps, settings from the previous version, the video surface and saved size through fullscreen in a real window, contrast in every theme, and every window at every text size, density and typeface for small, thin or cut-off text. Also `PX-511` `N1` and `N2`.

Manual check: change **Text size**, theme and typeface while a film plays; enter and leave fullscreen; close in fullscreen and start again. The film must not stutter, and the window must return to its normal size.

Not covered: mixed display scaling, screen readers, and physical discs after these changes.

## WebView2 streaming services

```powershell
dotnet run --project tests/ParallaxStudio.Presentation.Tests -c Release
```

Covered automatically (`StreamingServicesChecks.cs`): HTTPS-by-default validation, explicit local/self-hosted HTTP opt-in (rejecting public HTTP even when opted in), embedded-credential and unsafe-scheme rejection, origin-only redaction in logs and UI metadata, safe profile-ID validation, lazy WebView2 initialization (no `services\` directory or `WebView2` instance created on startup), `services.json` persistence round-trip and fail-closed read-error protection (`R6`), per-service isolated profile directories, default profile preservation on removal with **Saved profiles** restore/permanent-delete lifecycle and delete-before-remove retry safety (`R2`), pending optical-disc open cancellation and stop-failure abort (`R3`), live edit reload (`R5`), late native stop-snapshot title guard (`R9`), and real WebView2 Runtime loopback checks covering permission denial (`M1`), navigation policy & blocked-status retention (`M2`/`R8`), unsolicited popup blocking + bounded neutrally titled user-initiated popups (`R1`/`M3`), external URI scheme blocking (`M4`), real HTML5 fullscreen bridge (`M8`), and browser disposal on close (`M9`).

Not covered automatically: live provider authentication, DRM playback (PlayReady/Widevine), audio output, and HTML5 fullscreen rendering inside real WebView2 Runtime. Owner demonstration on NETZACH verified **Prime Video**, **Netflix**, and **Hulu** for authentication, video, audio, playback controls, and session persistence across restart (all **PASS**; Netflix hardware DRM produces a black OS screenshot while playing normally on screen).

Independent review of `464e969` on 2026-12-30: **ACCEPT WITH LIMITS**, accepted by CD. These are retained results, not new runs for this entry. Full evidence is recorded in `PX-511-R1-REVIEW-464e969`.

- Release Presentation suite: the first unmodified run failed one group with a "file in use" error, most likely a port clash in the live WebView2 test. The closing run passed 813/813, and 40 of 40 repeats of the live group passed.
- Mutations: all ten original faults (`M1`–`M10`) were detected by the intended assertion. Of 14 additional faults, seven were detected as intended, one was caught by an unrelated error, and six were missed: popup window permissions, navigation policy and external schemes, microphone access, downloads, and the `F11` exit. All six behaviors passed when checked directly.
- `N1` to `N4` were reproduced by running the same checks on this candidate and, where it had the feature, on `5d15ac2`. `N1` and `N2` used the real view model with simulated playback.
- Not tested in the review: provider sign-in, DRM, physical discs, a physical keyboard (including `F11` while the page has the keyboard), the confirmation before a permanent delete, and packaging. Debug, TMDB and Infrastructure results are the implementer's.

## Network playback

```powershell
dotnet run --project tests/ParallaxStudio.Infrastructure.Tests -c Release -- network
dotnet run --project tests/ParallaxStudio.Presentation.Tests -c Release
```

The first command takes about four minutes. The `network engine:` checks run the production service with the accepted libmpv (`PARALLAX_STUDIO_LIBMPV` or `native\libmpv-2.dll`) against a scripted server on the loopback interface; without that file they print `SKIP`, which is not a pass. They need no internet access, use no certificate store and write only to a temporary folder. Optional environment variables:

- `PARALLAX_TEST_REAL_VIDEO=1` renders into a hidden window. Some pause and end behavior depends on a real video output.
- `PARALLAX_TEST_FULL_DEADLINE=1` adds one check that waits for the full 45 seconds.

Covered: address validation, whitespace normalization and fail-closed protocol selection (`REV-510-01`), redaction, hostile manifests and playlists, redirects, certificates, byte ranges, live length, buffering, interruption, deadlines, replacement, shutdown, pause across sources, saved-position isolation, seek-movement confirmation versus linear drift across speeds/pause/buffering (`REV-510-02`), the dialog and the shortcut, clicks and drags on the timeline handle in both windows (`COR-01`), and fullscreen and maximized bounds across taskbar positions, monitors and display scaling (`OA-F2`).

Not covered automatically: actual packaged executable startup under profile isolation (`REV-510-03`, deferred; verified at assembly level in isolation), audible output, `Ctrl+U` pressed on a real keyboard, fullscreen with a stream, physical discs before or after a stream, real internet radio and live services, proxies, IPv6 and slow or changing connections.

Manual check with a stream you may use: open it with `Ctrl+U`, watch loading, pause, seek if offered, stop, then open a local file and confirm that it starts playing and resumes at its own saved position. Close the application while a stream plays. The log must show only the server name.

## Playback outcome isolation

Run the Infrastructure `R4:` group and Presentation `--outcomes` checks, then the complete suites. These fixtures use synthetic optical requests. Check separate and combined log/end ordering, lost events, delayed diagnostics, an identified error with a different code, Stop/retry and stale continuations. In the playlist tests a redirect names its descendants explicitly; a numerically adjacent but unlisted start must not qualify. For isolated native checks use only generated local media, with the pinned libmpv, and verify actual playback state and the active entry, not elapsed time alone.

### R5R-D2 — saved-position ownership (unreleased)

Run `dotnet run --project tests/ParallaxStudio.Presentation.Tests -c Release -- --outcomes` with an isolated test profile. The in-memory resume store must apply both writes and removals. Hold B's open behind a gate with B saved at 300 seconds; publish A at 1001 seconds before allowing B to open. Both the saved value and B's single seek must be 300. Check pause and forced Stop, cancellation, failed open, shutdown, and rapid A → B → A replacement with a distinct request ID. Only the current request may clear a completed entry. Keep the delayed-load and cancellation checks enabled.

### Saved-position retention follow-up (F1/F2/F4)

- Run `dotnet run --project tests/ParallaxStudio.Infrastructure.Tests -c Release -- retention:`. The synthetic libmpv must reject `sub-add` and `seek` without ending an advancing file. A subsequent engine error must still produce a terminal failure.
- In the Presentation `--outcomes` group, verify that 100 seconds is still stored immediately before shutdown and 400 afterwards (normal, refused control, missing file or simulated disc refusal). B stays at 300. A cancelled or refused replacement can restore A's pause and completion handling only while A remains active. Check overlapping attempts, different request IDs, terminal events and interrupted resume lookup/seek. Removing the shutdown write must fail the normal case.
- For native verification, use a disposable profile, generated audio, disabled online artwork and pinned libmpv. Compare no subtitle and valid subtitle with invalid and empty `.srt` files. Confirm the command failure and advancing engine position, then compare Stop and shutdown saves to the final position. Repeat with missing B and simulated disc refusal. A simulated refusal is not physical-disc qualification.

### Completed retention qualification — candidate `23c7722`

Implementation and independent review are complete. Gemini's technical disposition is **ACCEPT WITH LIMITS**, with CD concurrence. The work is integrated on private `main` at `ff3b3a2`. These are retained qualification results, not new runs for documentation reconciliation. Full evidence is recorded in `PxRetention-1798530425` (implementation) and `PxRetention-Review-23c7722` (independent review). SUP-3 R5 and R5R-D2 remain closed as **ACCEPT WITH LIMITS**. Public release remains **BLOCKED by PX-A02**.

**Implementation qualification (Astra):**

- Debug and Release builds: PASS, zero warnings and errors.
- Full automated suites: Presentation 305, Infrastructure 206, TMDB artwork 36 — **547 passed** total. Focused checks overlap these suites and are not added to this total.
- Native libmpv candidate scenarios: **12/12 passed**; implementer mutations: **3/3 detected**.
- Frozen source-to-commit identity: **152/152**; managed DLL hash checks: **77/77**.
- Qualification replays following rate-limit recovery: **zero**.

**Independent qualification (Gemini):**

- Current and historical evidence available to the reviewer: **318/318 payloads verified**; the independent review then sealed its own **76 payloads**.
- Native libmpv candidate scenarios: **12/12 passed**; focused infrastructure retention checks: **1/1**; focused presentation outcomes: **65/65**.
- Retained D2 ownership checks: **18/18**; selected adversarial checks: **10/10**; independent edge-case probes: **11/11**.
- X03: the incoming file retained its own **300-second** checkpoint and resumed from it.
- X04: **zero observed overwrites and zero incorrect starting positions across 25 forced replacements**. This bounded observation is not proof that a race is impossible.
- Three implementer mutations independently reproduced and detected; three additional independent guard mutations survived. Preservation postflight: PASS.
- The reviewer reused the verified full implementation qualification matrix rather than repeating it. Independent focused checks are not another full-suite total.

**Mutation distinctions and deferred hardening:**

- `mut-command`, `mut-ended` and `mut-shutdown`: the three implementer mutations were detected independently as well as by the implementer.
- `mut-restore-cancel`: meaningful surviving mutation and committed test gap (**F-REV-01**); the production cancellation guard is present and correct. Future coverage should cancel an earlier refused replacement while a newer replacement remains pending.
- `mut-bind-clear`: surviving defense-in-depth guard mutation, equivalent under the reviewed real-service behavior; this is not universal equivalence across other backends.
- `mut-stillplaying-path`: surviving mutation equivalent for single-file opens under the reviewed request-identity behavior; playlist redirects remain outside this assignment.
- The committed `FakeMpv` property-setting stub does not exercise refusal (**F-REV-03**); the independent edge-case probe verified recoverable property-setting failures. Permanent test hardening remains deferred. See `ROADMAP.md` for all four F-REV findings, including the pre-existing pause-retry and playback-status behavior.

**Qualification limitations — basis for ACCEPT WITH LIMITS:**

- Disc refusals were simulated; no physical-disc qualification was performed.
- Native subtitle-command checks used generated WAV media and bypassed the interactive UI/file picker. Other refused controls, including seek and property-setting controls, were checked synthetically rather than natively on libmpv.
- Native probes used an in-memory resume store. JSON persistence implementation was unchanged and inspected; these probes did not exercise real profiles or installed-application playback.
- Forced-replacement observations were bounded to 25 rounds, and the reviewer reused the verified full implementation matrix rather than rerunning it.
- Windows exebox failed with access denied while pinning its temporary directory. This documented tooling limitation was addressed with explicit child-process isolation and preservation checks, not a successful exebox run or a system-security change.

The older **SUP-3 F4** concerning provider-absent protected-playback qualification remains **deferred and unverified**; it is not the completed retention F4 shutdown-save regression coverage. No qualification is repeated merely to qualify these documentation changes.

## Public packaging validation

Run the automated suites first, then build the public artifacts from a clean, committed tree:

```powershell
.\packaging\New-Release.ps1 -InstallerRoundTrip
```

This builds the verified stage, the portable ZIP, the installer and `SHA256SUMS.txt`. It then runs:

- `packaging\Test-PublicStageGate.ps1`: contamination fixtures, where each case must be refused, plus end-to-end refusal by both artifact builders;
- `packaging\Test-ReleaseArtifacts.ps1`: 12 artifact checks, including a silent install into a disposable folder that is compared byte-for-byte with the stage and then uninstalled. The round trip shares the installer's AppId, so it is refused before any change while Parallax Studio is installed.

Ledgers are written to `artifacts\package\<version>\gate-fixtures.json` and `release-verification.json`.

Version mapping regression, needed after any change to version syntax or numeric file versions. It builds and installs nothing:

```powershell
.\packaging\Test-VersionMapping.ps1
```

It checks that issued versions keep their file versions, that every supported version is ordered and unique within Windows limits, that noncanonical and unsupported versions are refused, and that the project files agree with `VERSION`.

### Completed version-packaging qualification — candidate `e1618b2`

Independent technical disposition: **ACCEPT WITH LIMITS**, accepted by CD. These are retained results, not new runs for documentation reconciliation. Full evidence is recorded in `PxVersion-1798556000` (implementation) and `PxVersion-Review-1798556000` (independent review). Integration status and deferred findings F-VER-01 to F-VER-04 are in `ROADMAP.md`.

**Implementation qualification (Claude):**

- Mapping: 5,999 issued-scheme and 94,900,000 extended versions strictly increasing; 44,979 module calls match that arithmetic. The previous module fails 4 of 7 checks; 9/9 deliberate faults detected.
- Isolated `1.0-dev.5.9` and `1.0-dev.5.10` packages: 12/12 release checks and 23/23 gate cases for each.
- Offline Windows Sandbox: 26/26 checks, including `5.9` to `5.10` and `5.6` to `5.10` upgrades and both portable packages.

**Independent qualification (Gemini):**

- Mapping test repeated in an isolated clone: 7/7. Separate enumeration, 6,000 interior versions, 13 boundary cases and 30 refusals: passed.
- Five of six additional faults detected; the survivor is F-VER-03.
- Package identities and embedded versions checked directly. Sandbox evidence was inspected, not rerun.

**Qualification limitations — basis for ACCEPT WITH LIMITS:**

- No upgrade was tested from `1.0-dev.5.7`, `1.0-dev.5.8` or the previously accepted `1.0-dev.5.9` installer. The `5.9` input was a fresh build of the candidate.
- The `1.0-dev.5.10` input was a disposable clone with only its version strings changed, not a real `5.10` release.
- The sandbox profile held three files. Populated settings or resume data, media playback, in-use upgrades and custom installation folders were not tested.
- The uninstall-ownership, infrastructure and presentation suites were not rerun, because `src` and `installer/ParallaxStudio.iss` are unchanged.
- Installing `5.9` over `5.10` succeeds. This is existing installer behavior and is unchanged.
- The numeric file version of stable `1.0` remains an open release-policy decision. Public release remains **BLOCKED by PX-A02**.

### Uninstall ownership and manual installer checks

Uninstall ownership regression (PX-A01), safe while Parallax Studio is installed:

```powershell
.\packaging\Test-InstallerUninstallSafety.ps1
```

It compiles a test-only copy of `installer\ParallaxStudio.iss` (test AppId, test name, disposable profile, synthetic payload; all other lines are the production script) and performs real silent installs and uninstalls in a new folder `artifacts\uninstall-safety-<time>-<process>`, or the one given with `-WorkDir`. An existing folder is refused. It checks that unowned files in a populated destination survive uninstall, that every installed file and the registration are removed, that a fresh destination is removed completely, that destinations overlapping the user-data folder are refused, and that the user-data folder is unchanged. The current version must remove unchanged libmpv copies recorded by the legacy installer, and keep a replaced copy and one that no installer recorded. A legacy case (PX-A01-U1) installs the `a46004a` installer script, adds unowned files, upgrades in place with the current script and uninstalls: the unowned files must survive both steps, and installer-owned files, folders and the registration must be removed. Two cases upgrade from the `1.0-dev.5.12` script with prepared uninstall logs (`F-515-01`): recorded files must go when every path is split between two blocks, and files must stay when the log names another path, is damaged or is cut short. Added files, including a `libdvdcss-2.dll`, must stay in all of them. Further cases upgrade from the `1.0-dev.5.15` script with synthetic runtime files (`PX-517`): migration, refusals without any change, missing and incomplete runtimes, files held for a moment by another program, Setup stopped by force during removal and during copying, and the return to the self-contained version. During the test a Start Menu group named `Parallax Studio Uninstall Safety Test` appears briefly. A silent setup that waits for user input is stopped after 120 seconds and reported as a failure. The real installation, its registration and its Start Menu shortcuts are fingerprinted before and after and must be unchanged. `-IssPath <older script> -ExpectUnsafe` reproduces the PX-A01 data loss against a pre-fix script.

Manual installer checks (per-user install, no UAC; the .NET 10 Desktop Runtime x64 is installed):

1. Run the installer with defaults. Confirm no UAC prompt appears and the installation folder is `%LOCALAPPDATA%\Programs\Parallax Studio`. Confirm the publisher `Typezer∅`, the version and the icon in Apps & features.
2. Launch Parallax Studio from the Start Menu shortcut. Confirm the window title shows the version, then open and play a local video file.
3. Confirm `dvd-host\` and `dvd-probe\` exist in the installation folder. Confirm no `libmpv*`, `libmmbd*`, `libaacs*`, `libbdplus*` or `libdvdcss*` files are present.
4. Uninstall from Apps & features. Confirm the installation folder and shortcuts are gone, and that `%LOCALAPPDATA%\ParallaxStudio` is unchanged.
5. Reinstall. Confirm the previous settings and resume data are picked up.
6. Extract the portable ZIP to a new, empty folder and confirm it launches and plays a local file.


## Build/runtime sanity

1. Run `./build.ps1 -Run`.
2. Confirm that the build downloads and copies no optical-disc library.
3. When MakeMKV is installed, confirm that the app log names the provider and its state.
4. Confirm `%LOCALAPPDATA%\ParallaxStudio\logs\parallax-studio.log` is being written.

### User-managed libraries (automated)

```powershell
.\scripts\Test-UserManagedLibraries.ps1
.\scripts\Test-UserManagedLibraries.ps1 -Configuration Release
```

The check puts harmless text files with the names of the optical-disc libraries into the application folder, `dvd-host`, `dvd-probe` and the outputs of both helper projects. It then runs `build.ps1`, `dotnet build`, `dotnet build --no-incremental`, `dotnet clean` and `build.ps1 -Clean`, and compares checksums after each. No file may be added, replaced or deleted. Libraries that are already there are only read, and the text files are removed at the end. It loads no library and needs no disc.

## Protected-Blu-ray provider and notice (automated)

`.\scripts\Test-Infrastructure.ps1` includes `provider:` and `protection:` checks. They use synthetic PE headers and synthetic disc folders only: no MakeMKV binary is copied, loaded or executed, and no disc is read. They cover the Missing, Present but unusable (non-PE, truncated, malformed, x86, missing exports, not a DLL, missing or 32-bit backend), Statically compatible and Staged states, configured-path precedence, supporting-file diagnostics, refresh after install/change/removal, and the Protected, Unprotected and Unknown disc classifications. The `PX-B01` checks corrupt one export structure at a time (zero function address, ordinal outside the function table, missing function table, truncated export table, function outside the image, function in non-executable data, forwarded export); the `PX-B02` checks corrupt the backend (headers only, raw-data pointer outside the file, raw range past the end, AMD64 with a PE32 header, truncated optional header, no executable entry point). Each must be Present but unusable and must stay so with matching staged aliases.

The `staged:` checks validate the staged files on their own: MakeMKV updates before and during a session, an absent or unusable installed DLL, a missing or x86 backend, standard libaacs/libbdplus, partial or mixed aliases, corrupted aliases and the marker of older development builds. The `runtime:` checks feed synthetic engine events and poll samples to the runtime observer: the 10-second threshold, seeks, pauses, buffering, stalls, errors before and after confirmation, failed opens, events of other loads, lost event history and an unidentified provider. The `tracker:` checks attribute events by libmpv entry id. The `wiring:` checks run the real playback service, poll loop and event translation against synthetic libmpv exports: queued events of a replaced, retried or stopped disc, split and coalesced polls, late log messages, stale provider results, event-queue overflow before, during and after confirmation, and ordinary playback. The `module:` checks identify a loaded provider by content.

`.\scripts\Test-Presentation.ps1` includes the notice checks. An unprotected Blu-ray is opened and browsed without a provider or `KEYDB.cfg`, and with no notice. DVDs and local files raise no notice. A protected or unknown disc is attempted and raises one nonblocking notice with state-specific wording. Title changes and reopening the browser do not repeat the notice, dismissal holds for the disc, another disc raises a new notice, and a restart resets suppression. A statically compatible provider is never described as ready, a staged provider raises no notice in advance, and the MakeMKV link opens only from its command. Provider transitions (Missing, Present but unusable, Statically compatible, Staged and removal) update or clear a visible notice without raising it again, a cached title-browser reopen re-inspects the provider without reclassifying the disc, and a dismissed notice stays dismissed. Runtime observations clear a visible notice only for confirmed playback of the same disc and newest load, and a staged provider whose disc fails to open raises one notice without recommending a rebuild. The wording checks refuse any verdict or promise about playback from a static state, and follow the notice from the first state to a loaded provider, a confirmation or a failed open.

Manual public-package check (owner-run, with your own discs): open an unprotected Blu-ray and confirm it plays with no notice. For a protected Blu-ray the expected result depends on the machine, so record first whether a provider is available there. A package without a provider is not by itself a machine without one.

- **A provider is available to libbluray:** the notice appears once and says a provider is installed, or not detected. The log identifies the loaded module. The notice closes by itself after about 10 seconds of playback.
- **No provider is available:** use a clean, disposable Windows environment, not a machine where a provider was disabled. The notice appears once and says no provider was detected. The disc fails to open, the notice and status bar say so, and Parallax stays usable. After **Dismiss**, a retry of the same disc does not bring the notice back. A new session shows it again.

**Learn about MakeMKV** opens `https://www.makemkv.com/` only when clicked.

## Blu-ray regression

1. Insert a known protected Blu-ray, on a computer where you installed a provider for it. Playback is not guaranteed.
2. Confirm the disc is detected automatically.
3. Play the main feature and confirm video/audio load without an AACS failure.
4. Reopen an already populated title browser and confirm cached metadata appears immediately. For a fresh uncached scan, confirm Parallax stops optical playback first to avoid drive contention, then discovers titles without starting one automatically.
5. Switch to a bonus title and verify tracks, subtitles, chapters, seeking, and fullscreen.

## DVD playback-host lifecycle checks

Run the automated host lifecycle checks on Windows with the .NET 10 SDK:

```powershell
.\scripts\Test-Infrastructure.ps1
.\scripts\Test-Infrastructure.ps1 -Configuration Release
```

They launch `ParallaxStudio.DvdHostStub`, a test-only stand-in that speaks the real
host protocol without loading libmpv, so no drive or disc is needed. They cover
repeated start/stop, hung requests and I/O-gate timeouts, hosts that ignore shutdown,
slow teardown, mid-session process death, cancelled and timed-out starts, and rapid
concurrent replacement through both `DvdPlaybackHostClient` and `MpvPlaybackService`.
They do not replace the physical DVD regression below.

During the physical DVD regression, also confirm:

1. Each title switch (C5 → stop → C1 → C2 … C4) succeeds on the first attempt.
   `parallax-studio.log` shows `Stopping DVD host session N … replaced by a new DVD
   host session` followed by `DVD host session N+1 connected`, with no
   `ObjectDisposedException` and no `stopped responding` entry.
2. Switching from DVD playback to a local file or Blu-ray works on the first attempt.
3. Closing Parallax Studio during DVD playback exits within about 5 seconds and
   leaves no `ParallaxStudio.DvdPlaybackHost.exe` in Task Manager.
4. A slow disc spin-up never produces `did not answer 'snapshot' within 10 s`. If it
   does, record the log section; the request timeout may need tuning for that drive.

## DVD full-title-map validation

1. Insert a known TV/movie DVD and browse titles.
2. On the Doctor Who regression disc, select C5 (44:36) first. The initial full-disc map may take several seconds.
3. Confirm C5 maps to the approximately 44:43 DVD program instead of incorrectly loading C1.
4. Stop and select C1 (1:07:26). Confirm it maps to the approximately 1:07:32 DVD program, including the zero-based first authored selector when required.
5. Try C2, C3, and C4 and confirm each selection keeps its own mapped runtime.
6. Verify pause, seek, tracks, subtitles, chapters, fullscreen, stop, and title switching.
7. Eject the disc and confirm the UI remains alive and clears stale optical-media state.

8. On the Doctor Who Complete Series 2018 D13 disc, expect `Full DVD title map built with 8 confident matches`, with metadata 3, 4 and 5 labelled `(calibrated)`. Every title must play and log `DVD title reconciled … matched metadata title N`. Also check the mapping in the log. Metadata title 6 must still map to DVD title 8, and no title may be forced into sequential order. Record the `DVD title-map inputs` line and any `not mapped (ambiguous|unmatched)` warnings.

Expected DVD log anchors include:

```text
Full DVD title map built with ... confident matches
DVD title reconciled: ...
```

## Premium cinematic shell regression

Build both configurations before running the UI checks:

```powershell
dotnet build .\ParallaxStudio.sln -c Debug
dotnet build .\ParallaxStudio.sln -c Release
```

Choose the accepted libmpv in Settings before testing actual playback.

1. At 1380×860 and 1020×680, cycle through OLED Black, Dark Monochrome, Graphite,
   Midnight Indigo, Aurora Pulse, and Obsidian Gold, then cycle back. Check the
   window lighting, card rims, timeline, focus rings, and active badges update
   immediately. Repeat with Cadence, Precision, and Clear typography.
2. Tab through selectors, buttons, timeline, and volume. Verify visible focus,
   hover, pressed, and disabled states, including readable text on primary
   buttons. Use arrow keys and type-to-select in theme selectors; these inputs
   must not seek, change volume, mute, or enter fullscreen.
3. Open a local video and verify video/audio, play/pause, stop, seeking, volume,
   mute, file drop, and existing keyboard shortcuts. Click both ends of the
   timeline, drag the thumb, and use its arrow/Home/End/Page keys. The thumb must
   follow the pointer while dragging and commit the seek on release.
4. Enter and leave fullscreen from normal and maximized windows. Confirm the
   video fits its host, controls float over it in fullscreen, and the layout,
   window bounds, and margins return correctly.
5. With multiple optical drives/discs, scroll the Disc menu at minimum window
   size. Confirm scan and both disc actions remain reachable. Browse titles
   during playback, cancel discovery, and select a title. Check long names and
   classification labels wrap, and the active title has an accent border and a
   readable PLAYING badge.
6. Open Audio, Subtitles, and Chapters. Check long stream labels, active badges,
   scrolling, external subtitle loading, subtitle delay, and chapter changes.
   In Basic, return to Info. In Immersive, close the panel; the video must be clear.
7. Repeat resize, panel, and focus checks at 125%, 150%, and 200% display scaling.
   Check the native video stays opaque and unobstructed; its ancestors must not
   acquire WPF bitmap effects or animated transforms.

Automated offscreen shell checks cover theme switching, minimum/default layout,
synthetic disc/title/track/chapter states, resource/binding errors, and rendered
previews. They do not replace the physical Blu-ray/DVD regressions above.
## Player Experience v2 validation

Validate these cases in the current player:

- Launch with no media: the native video HWND is collapsed and the start screen is visible.
- Open a local video: the landing state disappears, the native video surface appears, and playback remains hardware/native.
- Media Details shows video codec plus resolution/frame rate when mpv reports them, selected audio plus channel/sample-rate information, subtitle state, source type, duration, and chapter count.
- Change **Settings → Playback → Seek interval** between 5/10/15/30 seconds; both transport buttons and Left/Right arrow keys use the selected interval immediately.
- Enable **Resume playback**, play a local file beyond 30 seconds, close/stop Parallax, reopen the same file, and confirm it resumes near the saved position.
- A resume point within the final minute of a title is discarded so the next open starts fresh.
- Disable **Remember volume**, restart, and confirm Parallax starts at its neutral 68% level rather than restoring the previous session volume.
- Enable **Double-click for fullscreen** and confirm a double-click on the native video surface enters/exits fullscreen without interrupting playback.
- Re-run protected Blu-ray playback, Blu-ray title browsing, DVD isolated playback, DVD title reconciliation, track switching, chapter navigation, Cinema Auto-Expand, and fullscreen auto-hide regressions.

## Polish and intelligence v3 validation

Run the automated presentation checks from the repository root on Windows with
the .NET 10 SDK. The checks use generated image fixtures and synthetic metadata;
they do not require a media file, optical drive, protected disc, or a running mpv
playback session.

```powershell
.\scripts\Test-Presentation.ps1
.\scripts\Test-Presentation.ps1 -Configuration Release
dotnet build .\ParallaxStudio.sln -c Debug
dotnet build .\ParallaxStudio.sln -c Release
```

Then run these checks in the application with an accepted playback engine chosen:

1. **Now Playing and progress:** launch idle, open a local video, pause, seek,
   resume, stop, and reach the end. Check title hierarchy, PLAYING/PAUSED/loading
   state, elapsed/total time, remaining time, and the compact progress strip.
   An unknown runtime must show a loading placeholder and zero progress rather
   than a fabricated duration or a divide-by-zero value. Long titles must remain
   readable without pushing actions outside the card.
2. **Artwork order and fallback:** place distinctly identifiable images beside
   a video. Confirm same-basename art takes priority, then `poster`, then
   `folder`, then `cover`; each name supports `.jpg`, `.jpeg`, and `.png` in
   that extension order. Remove each winner and reopen the media to confirm the
   next candidate. Try corrupt images, an exclusively locked image, absent art,
   portrait art, and landscape art. Check graceful fallback, correct proportions,
   and that loaded covers can be replaced or deleted while playback continues.
3. **Source changes and failed opens:** switch rapidly between local files with
   different artwork and between a local file and a disc. A late image/metadata
   result from the previous source must not overwrite the new title. Attempt a
   file that disappears before opening and a disc/title that cannot be opened.
   If the prior media remains paused/playing, its presentation must recover;
   otherwise show the idle/error state without stale art or permanent loading.
4. **Details and badges:** verify the source/resolution/HDR/audio badges stay
   compact, and empty Media Details fields disappear. Confirm source labels,
   optical title numbers, runtime, selected audio/subtitles, and chapter count
   match playback. Use media whose decoder properties arrive after the first
   track list: resolution and PQ/HLG badges must update when reported. Do not
   infer HDR, Atmos, DTS-HD, or other profiles from a filename or generic codec.
   Unknown fields must remain absent while the loading status explains pending
   details.
5. **Optical transitions:** repeat protected Blu-ray playback and the DVD
   full-title-map checks above. Verify provisional/loading details clear on a
   title switch and update after runtime reconciliation. The displayed DVD title
   must retain the verified native program mapping; a UI refresh must not start
   a new title scan, reload a title, or change the selected playback program.
   Eject during loading and verify the app remains responsive.
6. **Appearance and persistence:** change Comfortable/Compact density and reduced
   motion while idle, playing, and paused. Check sidebar and transport spacing,
   button/dropdown/slider feedback, keyboard focus, and restart persistence.
   Reduced motion must affect decorative transitions while retaining clear
   control feedback. Enter fullscreen and verify floating controls, mouse
   movement, configured auto-hide timeout, cursor hiding, and Escape behavior
   continue to work in both densities and motion modes.
7. **Layout and theme coverage:** test 1380×860 and the 1020×680 minimum, all six
   themes and three typography profiles, then repeat at 125%, 150%, and 200%
   display scaling. Check Now Playing, artwork, wrapping badges, scrollable
   details/settings, and reachable transport actions. The native video surface
   must stay opaque and unobstructed; its ancestors must not acquire WPF bitmap
   effects or animated transforms.

Automated presentation checks and successful builds do not establish physical
disc compatibility. Protected Blu-ray playback, DVD isolation/title mapping,
disc changes, and fullscreen video still require the hardware regressions above.

## TMDB artwork validation

Run the deterministic TMDB resolver checks without a live API token:

```powershell
.\scripts\Test-TmdbArtwork.ps1
.\scripts\Test-TmdbArtwork.ps1 -Configuration Release
```

The checks cover disabled online artwork, missing credentials, cache hits, exact
title/year matching, ambiguous-title refusal, network failure, corrupt and
oversized poster responses, cancellation, and optical cache identity. They also
cover overview selection from the accepted movie/runtime/TV candidate, rejected
metadata, cache-only reloads, runtime isolation, and bounded/corrupt metadata.
Presentation checks exercise preferred local art while metadata is pending or
offline, source/title/stop clearing, and the actual plot visibility, wrapping,
theme, height, and expand/collapse bindings.

### Now Playing plot

- Verify normal and long overviews; the `PLOT` section initially shows about four
  lines, and `Full plot` / `Show less` uses the suite command-button style.
- Null, empty, or whitespace overviews must hide the entire section. Plot text
  must never appear in optical title-browser rows.
- Local art must appear immediately and remain selected while the accepted TMDB
  candidate supplies the plot. No separate fuzzy search is allowed for plots.
- Prime a lookup with caching enabled, then relaunch offline (or without a token).
  With **Online posters** still enabled, poster and plot should reload from
  `%LOCALAPPDATA%\ParallaxStudio\cache\artwork\tmdb`. JSON sidecars share each
  poster's hash basename, including runtime-specific identities; they contain
  accepted ID, type, title, year, optional overview, and a poster SHA-256 binding,
  never credentials. A sidecar without a matching poster digest is ignored so a
  failed/interrupted replacement cannot pair a new poster with an old plot.
- Missing, corrupt, invalid, or oversized JSON must not invalidate a cached
  poster. Metadata files are limited to 64 KiB and overview text to 4,000
  characters; writes use a temporary file and atomic move. A valid poster-only
  legacy cache remains usable. With online lookup enabled and a token available,
  its poster is published before the normal conservative resolver backfills
  missing/invalid metadata; accepted metadata binds to the existing poster bytes.
  No poster redownload or manual cache clearing is needed. Ambiguous/rejected
  candidates leave the poster intact with no plot or sidecar. Offline, token-free,
  or disabled online lookup keeps cached artwork without attempting backfill.
- Switch source/title or stop while metadata is pending: no old plot or expanded
  state may remain. Pause and seek must preserve the current plot.

For live validation, set a TMDB API Read Access Token in
`PARALLAX_TMDB_TOKEN`, fully relaunch Parallax Studio, and verify:

1. A local movie with no sidecar artwork uses the built-in fallback immediately
   and then replaces it asynchronously with the TMDB poster.
2. Same-basename or `poster`/`folder`/`cover` local artwork still wins over cache
   and TMDB.
3. `Blade Runner 2049 [2017]` resolves by exact title and bracketed year.
4. A `They Live` Blu-ray can receive a poster without reading artwork from the
   physical disc; eject/reinsert should reuse the Parallax-owned cache.
5. Moving the same optical title between drive letters does not split its poster
   cache identity.
6. An ambiguous title-only query is refused instead of showing a guessed poster.
7. Disable **Online posters** and confirm no HTTP lookup/backfill occurs; valid
   cached artwork remains usable.
8. Disable **Cache downloaded posters** and confirm live lookup still works but
   no new cache file is retained.
9. Rapidly switch sources while a lookup is in flight; the existing media
   generation guard must prevent the prior result from replacing the newer
   source's artwork.
10. Re-run protected Blu-ray, isolated DVD, local playback, fullscreen, density,
    and reduced-motion regressions. The TMDB service must not alter playback.
