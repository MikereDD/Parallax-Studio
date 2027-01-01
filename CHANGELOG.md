## 1.0-dev.5.17 — Public preview preparation

Documents (`PX-519`) and release signing. The application is unchanged except for the version number. `L02` and `L05` are open; see `docs/COMPLIANCE.md`.

- release files get detached signatures with the new key `typezero-parallax-release-01`. The public key is in `docs/release-key`, its fingerprint in the README. There is no Windows publisher certificate
- the README explains installation, the Windows warning and how to check the files

- the README is rewritten for new users and states plainly what is not promised
- it shows screenshots of `1.0-dev.5.16` with a film made for them, and separates the two layouts from the two viewing modes
- documents name MakeMKV without linking to it; the button in the application is unchanged
- the details moved to `docs/USER_GUIDE.md` and `docs/BUILDING.md`
- the status of `PX-517` and of UHD Blu-ray playback (`PX-518`) is brought up to date

## 1.0-dev.5.16 — Framework-dependent packages

`PX-517`, closed as **ACCEPT WITH LIMITS**. Also the first package with the corrections of `PX-516` below. Not signed. Public release remains **BLOCKED**; `L02` and `L05` are open. See `docs/COMPLIANCE.md`.

Packages:

- **the .NET runtime is no longer included.** The installer and the portable ZIP need the Microsoft .NET 10 Desktop Runtime (x64), which the user installs. None of the six Microsoft files of `L06` is distributed any more
- the portable ZIP is now named `...-framework-dependent-portable.zip`
- the gate refuses every .NET runtime file by name, checksum and version information, and every self-contained component

Installer:

- checks for a usable runtime with its real files, not only registry entries. Without it, Setup explains what to install and changes nothing. `/ALLOWMISSINGRUNTIME` permits a first installation only
- upgrading removes the runtime files that an earlier Setup recorded and that are unchanged. Changed and added files stay. The complete plan is checked first, and Setup refuses without any change when a native runtime file would have to stay or a file is in use
- an interrupted upgrade is finished by running Setup again. Cancelling during the installation is disabled

Tests:

- the scripts no longer use the system's temporary folder, and a work folder that cannot be removed no longer hides the result (`F-REV-516-04`)

Under `src`, only version numbers changed.

## Dependency boundary and compliance corrections (`PX-516`)

Integrated at `e2582c8` without a version change, and first packaged with `1.0-dev.5.16`. Public release remains **BLOCKED**; see `docs/COMPLIANCE.md`.

Build:

- removes the optional bootstrap that downloaded libaacs, libbdplus and libdvdcss: `scripts/Get-NativeDependencies.ps1`, `scripts/Verify-NativeDependencies.ps1`, `native-dependencies.json` and the `build.ps1` options `-Bootstrap` and `-InstallBootstrapTools`
- `build.ps1` no longer copies an installed MakeMKV LibMMBD into the output, and projects no longer copy libraries from `native`. `scripts/Test-ProviderStaging.ps1` is removed with them
- building and cleaning keep libraries that the user placed in an output folder. Before, `build.ps1` emptied `dvd-host` and `dvd-probe`, and `dotnet clean` deleted the files beside the application. `scripts/Test-UserManagedLibraries.ps1` checks this

Application:

- a protected DVD that cannot be opened no longer asks for `libdvdcss-2.dll`, which the accepted libmpv does not use
- the protected Blu-ray notice and the log say whether a provider is installed or beside Parallax Studio, instead of speaking of staging. Detection and playback are unchanged

Documents:

- `docs/COMPLIANCE.md` is new: state of `L01` to `L06`, Microsoft redistribution terms, proposed packages and remaining requirements
- `THIRD_PARTY.md` said that .NET and WPF are under the MIT license. Six files are not; it now names them and their licenses
- documents no longer describe a dependency bootstrap or staging

## 1.0-dev.5.15 — Private development package

`PX-515`, for private use. The first package since `1.0-dev.5.12`, so it also brings the external playback engine of `1.0-dev.5.13` and the changes of `1.0-dev.5.14`. The application itself is unchanged since `1.0-dev.5.14`. Not signed. Public release remains **BLOCKED** by `L01` to `L05`. Review and release status are recorded in the `PX-515` evidence.

Installer:

- fixes an upgrade from `1.0-dev.5.12` or earlier that could leave an unused libmpv or mpv license text behind (`F-515-01`). Setup stores the list of its files in blocks of 4096 bytes. When the end of a block fell within the path of such a file, the path was not recognized. Setup now joins the blocks first, and keeps every file when the list differs from the known format in any way. The conditions for deleting a file are the same: recorded by the previous Setup, and unchanged

Packaging checks:

- `packaging/Test-InstallerUninstallSafety.ps1` covers upgrades from the `1.0-dev.5.12` script with split, altered, damaged and incomplete lists, and an added `libdvdcss-2.dll`
- each run uses a new work folder and refuses an existing one. Before, it emptied the folder of the previous run (`F-515-03`)

Documents:

- restores the missing heading of `1.0-dev.5.6` below (`F-515-02`) and corrects outdated status statements in `ROADMAP.md`

## 1.0-dev.5.14 — Engine message, TMDB terms and packaging checks

`PX-514`, closed as **ACCEPT WITH LIMITS** on 2026-12-31 and integrated on `main` at `016c3f9`. Not packaged on its own. Known limitations are listed in `ROADMAP.md`.

Playback engine:

- a message about a missing or unusable engine has a **Choose file** button. It opens the same selection, with the same checks, as Settings. Nothing is opened again by itself afterwards
- DVD and Blu-ray name a missing engine as well. Before, they said only that the disc could not be opened
- when the engine file was moved or replaced after Parallax Studio loaded it, a DVD that fails for this reason says so
- the start screen does not repeat the engine hint while such a message is shown

TMDB, after a review of its API terms:

- Settings shows an approved TMDB logo and the exact notice of the API terms. The previous wording came from TMDB's FAQ
- posters, plots and titles from TMDB are deleted after 180 days. Until now they were kept without limit. The original date counts; copying a poster or adding a plot does not extend it. New entries record the date, and for older ones the file date counts
- **Delete TMDB data** in Settings removes everything from TMDB and turns online posters off. Running requests are stopped and cannot bring data back. Files in use are no longer shown and are deleted at the next start
- the same happens when TMDB reports that the account is suspended or disabled (codes 10 and 31). Any other refusal deletes nothing: lookups pause, and Settings says why. Before, a rejected token looked like a film without a match
- the log no longer contains titles and years returned by TMDB

Packaging:

- the gate recognizes libmpv by its own function names and by the checksums of the known builds (`F1` of the `PX-513` review). Before, it found a renamed copy only because that build also contains disc components. Adds `packaging/Test-GateDetection.ps1`

Development:

- the automated checks no longer use the artwork cache of the user who runs them

## 1.0-dev.5.13 — External playback engine

`PX-513`, closed as **ACCEPT WITH LIMITS** on 2026-12-31 and integrated on `main` at `26895a4`. Not packaged or released. Known limitations are listed in `ROADMAP.md`.

- **libmpv is supplied by the user.** Settings has a **Playback engine** section to choose the file. The start screen offers the same when none is chosen. The location is saved, and a refused file never replaces a working one
- only `libmpv-2.dll` from the official mpv 0.42.0 GPL build for Windows x64 is accepted (qualified in `PX-A02`). Architecture, the 18 functions Parallax uses and the SHA-256 are checked before loading, and the file cannot be changed between the check and loading
- the application, the DVD host and the DVD probe use the same file and the same checks. Nothing is searched for any more: not beside the program, in the working directory or in `PATH`. Libraries that libmpv needs are taken only from the Windows folder. `PARALLAX_STUDIO_LIBMPV` still overrides the setting, with the same checks
- clear messages when the engine is not chosen, missing, damaged, for another architecture, incompatible, changed or another version. Streaming services, settings and disc information work without it. Choosing an engine takes effect without a restart
- **hardware video decoding.** Up to now mpv decoded in software only. **Automatic**, the default, uses `hwdec=auto-safe` and falls back to software; **Software** turns it off. A change applies during playback. The log names the decoder in use. DVD video stays in software, because mpv does not decode MPEG-2 in hardware by default
- packages no longer contain libmpv or its license texts, and the gate refuses them. The development bootstrap no longer downloads libmpv
- an upgrade removes the libmpv copies and mpv license texts of earlier versions only if the previous Setup recorded them as its own and they are unchanged. This part of Setup was compiled only; it was first run, and corrected, in `1.0-dev.5.15`
- corrected documents: the libmpv in earlier packages contained libdvdcss, although the documents said it did not
- settings move to version 8. All choices are kept, and the previous file is kept once

## 1.0-dev.5.12 — Presentation

`PX-512`, closed as **ACCEPT WITH LIMITS**. All three gates were reviewed independently, and the owner accepted Blu-ray, DVD, local films, the introduction card, the Mini Player and three streaming services on a development build. This is the first packaged version since `1.0-dev.5.10`, so its packages also bring the streaming services of `1.0-dev.5.11`. Public release remains **BLOCKED by PX-A02**. Known limitations are listed in `RELEASE-NOTES.md` and `ROADMAP.md`.

Packaging:

- the packages contain the Microsoft Edge WebView2 SDK license and notice, and the gate refuses a package without them or without the SDK files

Films and the Mini Player:

- **Films introduce themselves.** When a file or disc starts in Immersive or fullscreen, a card shows poster, title, year, running time, plot and technical facts for about six seconds. Pointing at it holds it, a click opens the information panel, `Esc` dismisses it, and `I` brings the information back. Without a confirmed match it shows only the name of the file or disc and what the player measured. Each item is introduced once per session. The card and its time can be changed in Settings
- a confirmed title, year and kind now also appear in the information panel, in Basic too
- **Mini Player** (`P`, or the button in the transport): a small window with only the picture, always on top unless unpinned. It keeps the shape of the picture, also for 4:3 and upright video, and remembers its size and place. Play, position, mute, pin, back and close appear when needed. Drag the picture to move it. Playback continues without interruption
- streaming services can use the Mini Player as well. The page is not reloaded; a small bar above it names the site and offers mute, pin, back and close. The page's own fullscreen fills the small window
- subtitles move up while floating controls cover them, and back when the controls hide. Not on DVDs, which play in a separate process

Immersive and Basic:

- **Immersive** is the default layout. Video fills the window, and the controls float over it: sources, layout, settings and window buttons at the top, playback at the bottom, media information on the left, and audio, subtitles, chapters, disc titles and settings on the right. They fade when idle and return with the pointer or keyboard. Rest at the left or right edge to open its panel; the pin keeps a panel open
- **Basic** keeps everything around the video: one side panel with Info, Audio, Subtitles, Chapters and Titles, and a permanent transport. Switch layouts in the top bar or in Settings; the change is immediate and does not disturb playback
- fullscreen shows the same floating controls in both layouts and returns to the layout it came from
- the title bar has Open, Disc, Network and Services. Discs and services open as menus
- without media, a start screen offers files, discs, network streams and services
- failures stay visible until they are dismissed or something new is opened. Before, the next status message replaced them
- new keys: `I` media information, `T` audio, subtitles and chapters, `Tab` and `F6` move into and between floating controls. `Esc` closes an open menu or panel first, then leaves fullscreen. Existing keys are unchanged
- the window can still be resized at its edges when video fills it
- hiding the side panel during playback (formerly Cinema Auto-Expand) is off after the update, because Basic keeps its panel and Immersive gives video the whole window. It can be turned on in Settings
- fullscreen settings now apply to all controls over video. Controls can also be kept on screen
- a settings file with an unusable window size or position no longer prevents the window from opening
- closing the application while drives are being checked no longer leaves it hanging. This was possible since August
- known limitation: on DVDs the floating transport covers subtitles near the lower edge while it is visible

Foundation:

- **Text size** works: Standard, Large and Extra Large scale all text in every window (Settings, Appearance). The setting existed before but had no effect and no control
- the chosen typeface now applies to all text. Before, it reached only a few headings
- text is never smaller than 12, and small text is semibold. Icons are no longer artificially thickened
- all six themes keep their colors, with slightly lighter muted text, small headings and control outlines where contrast was too low
- check boxes, the media details header, confirmations and error messages follow the theme. Enter no longer confirms a permanent deletion
- opening a streaming service saves the current film's position first (`PX-511` `N1`)
- media opened while a streaming service is still starting wins, so both can no longer play at once (`PX-511` `N2`)
- closing the application in fullscreen no longer saves the fullscreen size as the window size. A window saved on a disconnected monitor, or in a gap between monitors, returns to a visible one
- settings move to version 7. All existing choices are kept, and the previous file is kept once as `settings.json.schema6.bak`

## 1.0-dev.5.11 — WebView2 Streaming Services

- adds a reusable, lazily initialized embedded WebView2 streaming-service host (`StreamingServiceHost`) using `Microsoft.Web.WebView2` (`1.0.4370.26`). WebView2 is not instantiated until a streaming service is opened, and local, optical-disc, and direct network playback remain available when the WebView2 Runtime is missing or unavailable
- adds a user-configurable **My Services** library in the sidebar to add, edit, open, and remove streaming services by name and website URL, stored in `%LOCALAPPDATA%\ParallaxStudio\services.json` (metadata only; no authentication tokens or cookies)
- isolates each service in its own persistent WebView2 user-data folder under `%LOCALAPPDATA%\ParallaxStudio\services\<id>\` so normal website authentication and sessions persist across restarts without leaking between services or into logs, diagnostics, or configuration files
- preserves service browser profiles by default when a service is removed, with an explicit unchecked-by-default option to delete saved sign-in and browser data during removal (deleted before removing the entry so failed deletions remain retryable), an explicit **Delete browser data** action in the Edit dialog, and a **Saved profiles** dialog to explicitly restore a preserved profile to its original service or delete it permanently (`R2`)
- requires HTTPS by default, with an explicit per-service opt-in for HTTP on local or self-hosted addresses (`localhost`, loopback, RFC1918/private IP ranges, single-label LAN hostnames, `.local`/`.lan`/`.home`/`.internal`). Public HTTP is refused, embedded credentials are refused, and TLS certificate validation is never bypassed
- blocks unsolicited popups (`IsUserInitiated` required) and bounds user-initiated HTTP(S) popups (`MaxOpenPopups = 2`) inside a neutrally titled in-app `StreamingAuthPopupWindow` sharing the service's isolated `CoreWebView2Environment`, while blocking downloads, external URI schemes, host objects, DevTools, and privacy-sensitive permissions (`R1`)
- provides themed Back, Forward, Reload, Home, Mute/Unmute, Fullscreen (`Esc` and `F11` exit), and Close controls, bridges HTML5 `ContainsFullScreenElementChanged` to Parallax Studio fullscreen (covering the taskbar), cancels pending native playback intents (including asynchronous optical-disc opens) before switching surfaces (`R3`), reloads the active service immediately when edited (`R5`), fails closed if `services.json` is unreadable (`R6`), and reduces logged/displayed service URLs to `scheme://host`
- owner-verified with Prime Video, Netflix, and Hulu: authentication, DRM video, audio, playback controls, and session persistence across restart all passed
- independent review of `464e969`: **ACCEPT WITH LIMITS**, accepted by CD. Known issues: opening a service can lose up to about 10 seconds of a film's saved position (`N1`); opening media while a service is starting can leave both active (`N2`); a damaged or locked `preserved-services.json` can make saved profiles impossible to restore (`N3`); editing the open service returns it to its start page (`N4`); a sign-in popup that opens several seconds after the click is blocked. See `ROADMAP.md` for these and the test and packaging follow-ups. Public release remains **BLOCKED by PX-A02**

## 1.0-dev.5.10 — Native Network Playback

- opens direct HTTP and HTTPS video and audio, HLS on demand, live HLS and live audio through the existing libmpv engine. **Open network stream** is below **Open video**; the shortcut is `Ctrl+U`
- adds a policy that every playlist entry and address passes before the engine opens it: HTTP and HTTPS only, no user name or password, no redirects (including HTTPS to HTTPS), no unencrypted content from a secure source, no local files or other protocols from a remote manifest, and a fixed list of formats. Addresses are normalized after validation before protocol selection, which fails closed to HTTPS-only when uncertain (`REV-510-01`). Certificate and host name checks stay on. Everything else is refused
- applies the same policy to local playlists. Until now a local `.m3u` or `.m3u8` could reach the network without these restrictions. A local HLS manifest with network segments now plays those segments one by one as network entries; manifests with only local segments are unchanged. Entries with other network protocols, such as `ftp://` or `rtsp://`, are refused
- disables the engine's automatic start of an external downloader (`yt-dlp`)
- gives up on a server that does not start a stream within 45 seconds. The limit belongs to its own request
- shows loading and buffering, and reports a finished, interrupted or ended stream instead of a pause. For live streams it says only that the stream ended, because the engine cannot tell a normal end from a lost connection
- offers seeking only when the server supports it and the length is proven to be fixed, and reports a seek as done only when playback demonstrates actual seek movement onto the target rather than ordinary linear progression across playback speeds, pause states, and buffering (`REV-510-02`). Live streams have no timeline; DVR is not supported
- clicking the timeline handle without moving it no longer starts a seek. A stream could never confirm it and showed "Seeking to..." for 15 seconds (`COR-01`). This also applies to local files and discs. A deliberate network seek of less than about one second still cannot be confirmed
- fullscreen covers the whole monitor, including the taskbar, at any display scaling (`OA-F2`). Maximized windows still end at the taskbar
- never writes, applies or removes a saved position for a network stream, and never looks up artwork or plots for one
- reduces network addresses to scheme and server in the log, status text, tooltips and error messages
- does not support HLS streams that carry WebVTT subtitles: the whole stream is refused. The format list was deliberately not extended

This version also contains the following changes made after `1.0-dev.5.9`:

- Retain the active file's saved position after a rejected player control or a refused replacement that leaves the same request playing or paused. Add shutdown regression checks, including interruption during resume. The save format and thresholds are unchanged. F1/F2/F4 implementation and independent review are complete; Gemini's **ACCEPT WITH LIMITS** disposition has CD concurrence. Integrated on private `main` at `ff3b3a2`. See `ROADMAP.md` and `TESTING.md` for deferred findings and qualification limits. Public release remains **BLOCKED by PX-A02**.

- Fix R5R-D2: replacing a playing file no longer lets a late checkpoint or completion from the departing request overwrite or erase the incoming file's saved position.

- Packaging accepts multi-digit development versions. `1.0-dev.5.10` maps to file version `1.0.510.0`, which sorts above `1.0-dev.5.9` (`1.0.0.5900`); versions committed with issued-scheme numbers (`1.0-dev.5.3.1.1` to `1.0-dev.5.9`) keep them. A trailing `.0`, leading zeros and other noncanonical spellings are refused. See `docs/PACKAGING.md`. Adds `packaging/Test-VersionMapping.ps1`. The development version stays `1.0-dev.5.9`. Independent review of `e1618b2`: **ACCEPT WITH LIMITS**, accepted by CD. See `ROADMAP.md` for deferred findings and `TESTING.md` for qualification limits. Public release remains **BLOCKED by PX-A02**.

- `build.ps1` prints the version from `VERSION` instead of a stale fixed value.

## 1.0-dev.5.9 — Delayed File Completion and SUP-3 Qualification Closure

- fixes slow-loading local files (taking longer than the initial 3-second navigation wait) staying on `Opening ...` and skipping saved-position resume (`R4R-D1`). Deferred completion binds to the owning request and cancellation intent, resumes at most once when the first owned `Playing` or `Paused` snapshot arrives, and is revoked on Stop, replacement, delayed failure, or shutdown
- updates status text to `Playback stopped.` when the presented request transitions to `Stopped` without a failure across local and optical media (`R5R-O1`)
- clarifies `docs/OPTICAL_MEDIA.md` incomplete-evidence behavior so identified failed opens are documented as reporting `Load failed` with incomplete evidence unless engine events themselves were lost (`R4R-O4`)
- integrates permanent regression coverage for pending-playlist cleanup (`R4-Q1`), non-adjacent playlist rejection, sibling failure isolation, persistent `Faulted` state, dropped-log vs event-loss separation, view-model `NotObserved`/`LoadFailed` incomplete-evidence boundaries (`R4R-O1`), delayed file-load completion (`R4R-D1`), and resume cancellation / paused-arrival edge cases (`R5R-O3`)
- retains `1.0-dev.5.9` for SUP-3 closure; planned streaming integration moves to `1.0-dev.5.10` and is not implemented in this build

## 1.0-dev.5.8 — Blu-ray Provider Capability Reporting

- fixes a working staged LibMMBD being reported as one "this Parallax Studio build cannot activate" after a MakeMKV update. The staged `libaacs.dll`/`libbdplus.dll` pair is now validated on its own content, with the existing PE, export and backend checks, instead of being compared with the installed `libmmbd64.dll`. A difference is logged as diagnostic information
- replaces the Active state with **Staged**. Static states no longer claim that a provider is in use
- adds a runtime observation per Blu-ray load: Not observed, Provider loaded, Playback confirmed or Load failed. Playback errors is reserved for attributable problems; an unowned log line is not proof. Confirmation needs a loaded module identified as LibMMBD and 10 seconds of clean playback of the same load; seeks, pauses, buffering and earlier loads do not count. It is never saved
- clears a visible protected-Blu-ray notice only after confirmed playback of the same disc. With a staged provider the notice appears only if the disc fails to open, and it does not recommend rebuilding
- logs the provider module found in the Parallax process, and labels the native library lines as file checks
- reports an installed provider that is not staged as exactly that. The notice no longer says that a build cannot activate it, because a public build has been observed using an installed provider. An open notice also says when a provider is loaded and when the disc could not be opened (independent review F1)
- attributes start, load, end and error events to a playback request by libmpv's playlist entry id. Late events of a replaced, retried or stopped file can no longer be taken for the new one, for the runtime observation or for the playback state (independent review F2)
- handles libmpv's event-queue overflow and dropped log messages as incomplete evidence: such a load is never confirmed afterwards, an earlier confirmation is marked, and neither is reported as a playback error (independent review F3)
- shows an error as the cause of a failure only when it is proven to belong to the current request. The cause is cleared whenever a request ends, and assigned in the same step that attributes the error. An error of an earlier disc, or one that cannot be attributed, no longer explains the failure of the next disc; it stays in the log and is marked there. Without an attributed cause the generic message points to the log (independent review R1-D1)
- keeps the failure reason with its playback request, so a replacement file or intentional Stop cannot be reported as a failed disc. An unowned diagnostic no longer hides a failed open
- follows identified local playlist entries instead of leaving the player in Loading after a playlist redirect
- records physical UHD playback of one disc on one drive as reproducible; UHD is not qualified
- public packages are unchanged in what they include: no MakeMKV/LibMMBD, libaacs, libbdplus or libdvdcss. Protected Blu-ray playback in public builds depends on the machine and is not guaranteed

## 1.0-dev.5.7 — Interim LibMMBD Detection and Protected Blu-ray Notice

### Blu-ray
- adds static LibMMBD provider inspection (`LibMmbdProviderInspector`) with four explicit states: Missing, Present but unusable (with the specific reason), Statically compatible (static checks only, not proof of protected-disc playback) and Active (development-staged aliases). It reads PE headers and export names as data and never loads the provider, starts MakeMKV or touches a disc. `makemkvcon64.exe` is the required x64 backend signal; supporting DLLs are diagnostics only
- re-inspects the provider at the start of each Blu-ray attempt, so installing, reconfiguring or removing MakeMKV no longer needs a restart. `LIBAACS_PATH`/`LIBBDPLUS_PATH` are set only for a statically compatible provider and restored otherwise
- fixes a public build reporting "Protected Blu-ray provider ready" for an installed but inactive LibMMBD; `IsMakeMkvLibMmbdAvailable` is now true only for an active provider
- adds Blu-ray protection classification from the disc structure (`AACS` directory: Protected; complete `BDMV` without it: Unprotected; otherwise Unknown) as a playback-routing signal, not cryptographic proof
- replaces the blocking `KEYDB.cfg` dialog that refused Blu-ray playback and title browsing. Unprotected Blu-rays now always open, and `KEYDB.cfg` stays optional for user-supplied libaacs
- hardens static PE validation (independent review PX-B01, PX-B02). A required export now counts only when its name resolves through a valid ordinal to a nonzero, non-forwarded function in executable section data, so names alone, zero or out-of-range mappings and missing function tables are rejected. Headers, machine/optional-header agreement (x64 requires PE32+), optional-header size and every section's file extent are validated, and the backend needs an entry point in executable code. Malformed providers or backends are Present but unusable and can never become Active through matching aliases
- keeps the notice truthful when the provider changes (PX-B03): a visible notice is updated or cleared instead of keeping obsolete wording, without counting as a new notice, and a cached title-browser reopen re-inspects the provider without touching the drive
- adds a dismissible in-window notice, **Blu-ray playback may be limited**, for protected or unknown discs without an active provider, shown at most once per physical disc per session, with an optional link to <https://www.makemkv.com/>
- public packages still do not bundle or activate MakeMKV/LibMMBD; protected Blu-ray playback in public builds remains a documented limitation

### Installer
- fixes uninstall deleting unrelated files (independent review PX-A01): uninstall now removes only installer-owned files, and destinations overlapping `%LOCALAPPDATA%\ParallaxStudio` are refused (see 1.0-dev.5.6 below for the regression test)

## 1.0-dev.5.6 — Installer and Public Release Packaging

First version with the installer and packaging scripts. `1.0-dev.5.5.6` was used as the development label from `a04c063` onward. Its commits predate those scripts and no `1.0-dev.5.5.6` package was found on the build machine, which does not prove that none was made by other means. The changes accumulated under it are listed below.

### Installer and packaging

- adds a Windows installer (`installer/ParallaxStudio.iss`, Inno Setup). It installs per-user under `%LOCALAPPDATA%\Programs\Parallax Studio` with lowest privileges, following the Cadence Studio convention. Publisher is `Typezer∅`. It adds Start Menu and optional desktop shortcuts and an Apps & features entry, and upgrades in place through a stable AppId. Uninstall removes application files and preserves `%LOCALAPPDATA%\ParallaxStudio`
- adds a deterministic self-contained `win-x64` portable ZIP built from the same verified stage as the installer
- adds a verified public stage (`packaging/Publish-ParallaxStudio.ps1`). It publishes the app, DVD playback host and DVD probe from an isolated source snapshot instead of development `bin\` output. Its allowlist comes from each component's `deps.json`, with every runtime-pack file hash-verified against the Microsoft runtime pack
- adds a fail-closed contamination gate (`packaging/ParallaxPackaging.psm1`) that refuses MakeMKV/LibMMBD, libaacs, libbdplus and libdvdcss material by file name, name pattern, known local hash and native content marker. It also refuses unexplained files, a libmpv that does not match its pinned SHA-256, and missing required files
- adds `packaging/Test-PublicStageGate.ps1` contamination fixtures (each case must be refused, including end-to-end refusal by the ZIP and installer builders) and `packaging/Test-ReleaseArtifacts.ps1` with 12 artifact checks and an optional silent install round trip
- adds SHA-256 sidecars and `SHA256SUMS.txt` for release artifacts
- public artifacts bundle libmpv only. MakeMKV/LibMMBD, libaacs, libbdplus and libdvdcss are never bundled, downloaded or installed
- ships Apache-2.0 `LICENSE.txt`, `THIRD-PARTY-NOTICES.md`, upstream mpv license texts from the exact bundled commit, and .NET runtime/WPF notices
- adds `VERSION` as the packaging version source, with consistency checks against `AppIdentity` and the app/host/probe project versions
- adds `RELEASE-NOTES.md` and `docs/PACKAGING.md`
- hardens public-stage verification. A recorded build identity (`build-identity.json`) pins every Parallax-built assembly, launcher, host configuration file, document, license/notice and the release manifest. Swapped Parallax binaries, swapped launchers, altered documents and documents carrying embedded executables are refused
- guards `-InstallerRoundTrip`: it is refused before any change when an installation with the installer's AppId is already registered
- fixes uninstall deleting unrelated files (independent review PX-A01): the recursive `[UninstallDelete]` of the whole installation folder is removed, so uninstall deletes only installer-owned files and folders. Destinations overlapping `%LOCALAPPDATA%\ParallaxStudio` are refused. Adds `packaging/Test-InstallerUninstallSafety.ps1`, which reproduces the defect against the previous script and proves the fix with a test-only installer identity
- fixes upgrades from those earlier installers keeping the unsafe deletion (independent review PX-A01-U1): the installer replaces, rather than appends to, the existing uninstall log (`UninstallLogMode=overwrite`), and lists every payload folder in a generated `[Dirs]` section flagged `uninsalwaysuninstall`, so folders an earlier version created are still removed when empty. The overlap refusal uses a suppressible message box, so a silent install never waits for a click. The uninstall safety test adds a legacy install, upgrade and uninstall case
- known limitation: protected Blu-ray playback does not work in the public package. libbluray does not load a user-installed LibMMBD without the development-only staged aliases. Title discovery, local files and unencrypted discs are unaffected. This is documented, and not changed in this milestone

### Also included since 1.0-dev.5.5.5

- fixes legacy TMDB poster-only caches never acquiring a plot: cached artwork is published before optional conservative metadata backfill, without replacing the poster or requiring manual cache clearing
- adds a restrained, expandable Now Playing plot from the same confidently accepted TMDB result as its poster; local artwork stays preferred and appears without waiting for online metadata
- caches accepted TMDB overview/identity metadata in bounded atomic JSON sidecars next to posters, preserving runtime-specific identities, offline reuse, and graceful fallback for missing/corrupt metadata; ambiguous or rejected lookups expose no plot

- DVD title mapping now accepts a match only when it is unique in both directions within a 15 s runtime window; near-equal or competing titles are refused with an explicit ambiguity reason instead of being assigned by closest delta or index order
- DVD titles left unresolved by the fixed window are matched against a per-disc runtime calibration measured from the uniquely matched titles (proportional model, ±3 s); restores 8/8 titles on Doctor Who 2018 D13 (41:59/41:47 pair and the 3:59:43 aggregate) without widening the fixed window
- refused DVD titles raise `OpticalTitleUnavailableException`; the title browser shows the reason and logs it once instead of reporting a playback error
- post-load DVD reconciliation no longer overwrites a mapping: ambiguous evidence keeps it unverified, and conflicting evidence withdraws both claims
- fixes DVD host teardown throwing `ObjectDisposedException` on every title switch or source change after DVD playback
- bounds every DVD host IPC request, the per-session I/O gate wait, graceful shutdown, exit wait, and termination; a hung host is now reported as faulted and terminated instead of hanging playback controls and application exit
- adds DVD host session ids and service routing generations so a superseded host's teardown or failure can no longer disown or fault its replacement
- ensures cancelled or failed DVD starts terminate any partially started host
- fixes the DVD host never sending its `shutdown` acknowledgment (it cancelled its own response write), which logged `graceful shutdown failed (Disconnected)` on every host stop
- adds `ParallaxStudio.Infrastructure.Tests` with a protocol-compatible DVD host stub (`scripts/Test-Infrastructure.ps1`)
- replaces the earlier app mark with the approved Parallax Studio cinematic `P` / play / film-strip icon
- adds a 1024 px source raster, dedicated PNG sizes, and a multi-resolution Windows `.ico`
- refreshes README, architecture, testing, roadmap, optical-media, native-runtime, and third-party documentation around the proven v1.0-dev.5.5.5 architecture
- documents the local MakeMKV / LibMMBD boundary without treating locally staged MakeMKV binaries as Parallax-owned redistribution assets
- fixes stopped, idle, and faulted transport states displaying Pause; Play/Pause now reflects actual playback state, toggling with no active media no longer publishes a false state, opening a local file clears stale optical title-browser state, and the fullscreen window forwards Escape, Space, arrow, M, and F keys with timeline seeking; also corrects the package `RepositoryUrl` metadata
- makes native-provider staging deterministic: `build.ps1` honors `PARALLAX_STUDIO_LIBMMBD` first and fails clearly when the configured path is missing, protects staged LibMMBD aliases from MSBuild overwrite and IncrementalClean, adds `scripts/Test-ProviderStaging.ps1`, removes the obsolete `"The Road"` title special case, and deletes pre-isolation DVD code proven unreachable
- resolves indexed Blu-ray titles by playlist, runtime, and chapter evidence instead of assuming MakeMKV title ordinals equal libbluray edition indices; ambiguous or conflicting mappings are refused rather than guessed, and post-load runtime/chapter evidence verifies the resolved title
- fixes stale title-browser PLAYING indicators after stop or fault by deriving active state from live optical playback, and adds concise INFO logging for user-initiated stop and high-level artwork-resolution outcomes
- replaces drive-letter-dependent optical session-cache keys with collision-resistant physical-disc identity (SHA-256 over the DVD `VIDEO_TS` IFO set or the Blu-ray `index.bdmv` / `MovieObject.bdmv` / playlist fingerprint); degraded identities stay drive-scoped, and insufficient evidence prevents stale cache reuse instead of guessing

## 1.0-dev.5.5.5 — Full DVD Title Map

- probes the DVD edition table once before the first selected-title playback
- matches all usable MakeMKV entries to libdvdnav selectors by runtime
- supports the zero-based `dvd://0` selector required for the first authored title
- refuses to launch an unmapped entry instead of silently playing the wrong program
- keeps isolated-host reconciliation as a post-load verification step

## 1.0-dev.5.5.4.2 — DVD Reconciliation State-Event Hotfix

- Refreshes the DVD title browser from the authoritative reconciled playback-state event.
- Moves PLAYING and selection to the verified metadata title after runtime/chapter matching.
- Removes dependence on the short initial-load retry window that could expire before the UI consumed the mapping.
- Logs `DVD reconciliation UI applied` when the verified mapping reaches the title panel.

## 1.0-dev.5.5.4.1 — DVD Reconciliation UI Refresh Hotfix

- Keeps title refresh polling alive while a DVD entry is still using the provisional numeric mapping.
- Waits for the playback service to expose a verified runtime/chapter match before completing the title-switch workflow.
- Moves selection and the PLAYING badge to the reconciled metadata entry as soon as the verified mapping appears.
- Preserves playback when an unusual disc cannot be matched confidently; the UI falls back to the provisional entry after the bounded retry window.
- Retains the proven isolated DVD playback host and v1.0-dev.5.5.4 matching algorithm unchanged.

## 1.0-dev.5.5.4 — DVD Title Reconciliation

- Matches the actual isolated-host DVD runtime and chapter count back to MakeMKV discovery metadata.
- Stops assuming that a MakeMKV title index is the same as libdvdnav `dvd://N`.
- Learns verified per-disc mappings in memory as titles are played.
- Reuses learned mappings when the matched title is selected again.
- Moves the PLAYING badge and selected title to the entry that actually loaded.
- Shows the verified DVD program number in title details and the discovery summary.
- Keeps the isolated DVD playback architecture introduced in v1.0-dev.5.5.3.

## 1.0-dev.5.5.3.1 — Isolated DVD Host Build Hotfix

- Fixed the `Task<MediaTrack[]>` to `Task<IReadOnlyList<MediaTrack>>` compile mismatch in the DVD host client.
- Fixed the matching chapter-list return-type mismatch.
- Preserved the isolated DVD playback-host implementation from v1.0-dev.5.5.3 unchanged for runtime testing.

## 1.0-dev.5.5.3

## 1.0-dev.5.5.3 — Isolated DVD Playback Host

- Moved DVD playback out of the WPF process into `ParallaxStudio.DvdPlaybackHost.exe`.
- Added named-pipe IPC for playback state, pause, stop, seeking, volume, mute, tracks, subtitles, and chapters.
- Renders the isolated DVD engine into the existing Parallax video surface.
- Preserves Blu-ray and local-file playback on the established in-process libmpv path.
- Contains native DVD failures inside the child host so the main Parallax Studio window remains open.
- Automatically terminates and replaces the DVD host when switching titles, media types, or closing the app.

- Replaces the legacy 2013 libdvdcss 1.2.12 Windows binary with pinned libdvdcss 1.5.0 from the MSYS2 x64 package built from VideoLAN source.
- Adds an isolated DVD runtime probe process so a native libmpv/DVD failure cannot terminate the Parallax Studio UI process.
- Probes the exact longest-title or numbered-title URL before submitting it to the embedded player.
- Shows a visible safety warning and preserves the app when the probe fails, including the native exit code in diagnostics.
- Removes the experimental DVD edition-switch workaround; selected titles use the exact `dvd://N` source only after the isolated probe succeeds.

## 1.0-dev.5.5.1

- Replaced direct `dvd://N` selected-title loading with a two-stage safe DVD load followed by mpv `edition` selection.
- Keeps playback state in Loading until the final DVD title is loaded and defers track/chapter polling during the transition.
- Validates cached DVD title selection and hides aggregate navigation entries longer than 12 hours.
- Uses real DVD title names when MakeMKV exposes them.

- Adds direct DVD playback through libmpv using `dvd://` and the detected optical drive.
- Adds direct numbered DVD-title playback with audio, subtitle, chapter, timeline, and fullscreen reuse.
- Extends serialized, cancellable title discovery to DVDs through the installed MakeMKV command-line engine.
- Adds DVD-aware title classification for episode-length programs, long features, bonus features, and short menu/intro items.
- Keeps discovery from auto-starting playback and reuses per-disc cached title metadata.
- Adds DVD-specific optical-card actions and corrects Blu-ray-only help/status text.
- Verifies `libdvdcss-2.dll` in the runtime output after each successful build.

## 1.0-dev.5.4.2.1

- Makes Blu-ray title discovery responsive by removing automatic playback from fresh title scans.
- Serializes MakeMKV discovery and libmpv disc-open requests so they do not compete for the optical drive.
- Adds a visible **Cancel scan** action that terminates the MakeMKV process tree and releases the drive.
- Batches title results into the WPF list only after discovery completes, avoiding repeated layout churn.
- Adds automatic optical-media change detection with a two-second lightweight watcher.
- Clears stale title state when a disc is ejected or replaced and automatically recognizes the newly inserted disc.
- Keys the in-memory title cache by disc identity instead of drive letter alone.
- Keeps manual **Scan** as a fallback while normal disc swaps update automatically.

## 1.0-dev.5.4.2

- Fix MakeMKV title discovery after switching titles by retaining the actual Blu-ray device path.
- Keep maximized/restored custom-chrome windows inside the monitor work area above the taskbar.

## 1.0-dev.5.3.1.2

- Fixed WPF DataTemplate trigger placement in the polished audio, subtitle, and chapter cards so the presentation pass compiles correctly.

## 1.0-dev.5.3.1

- Refined audio and subtitle labels into readable language, codec, channel, and role descriptions.
- Added stronger active-track highlighting with a dedicated ACTIVE badge.
- Added polished chapter rows with compact timestamps and a NOW PLAYING badge.
- Preserved live Blu-ray audio, subtitle, and chapter selection behavior.

## 1.0-dev.5.3

- Automatically stages MakeMKV `libmmbd64.dll` as runtime `libaacs.dll` and `libbdplus.dll` after each successful build.
- Preserves the standard bootstrap libraries as `libaacs.standard.dll` and `libbdplus.standard.dll` in build output.
- Verifies all staged provider files with SHA-256 before launch.
- Reports whether LibMMBD runtime aliases are actually active instead of merely detected.

# Changelog

## v1.0-dev.5.1.2

- Expanded first-run native bootstrap to install libmpv, libaacs, libbdplus, and libdvdcss.
- Pinned the libaacs/libbdplus binary release tag and retained a local SHA-256 lock manifest.
- Made optional disc-library download failures warning-only so ordinary playback builds remain usable.
- Preserved the docked Blu-ray title browser layout from dev.5.1.1.


## v1.0-dev.5.1.1

- Fixed the Blu-ray title browser being obscured by the native libmpv video HWND.
- Docked Blu-ray and Tracks panels beside the video surface instead of layering WPF content over it.
- Made the right column size to the active panel and temporarily hide the normal sidebar while a navigation panel is open.
- Preserved video aspect ratio and playback while browsing disc titles.

## v1.0-dev.5.1.1.1

- Added a direct Blu-ray title browser backed by libmpv disc-title properties.
- Added manual playback of numbered Blu-ray titles.
- Added clearer main-feature and title-browsing actions in the optical-media card.

- Added first Blu-ray disc playback foundation.
- Added a Play Blu-ray action for detected ready Blu-ray drives.
- Configures libmpv `bluray-device` and opens `bd://longest` for direct main-feature testing.
- Reuses track, subtitle, chapter, timeline, volume, fullscreen, and clean-shutdown systems during disc playback.
- Adds explicit protected-disc/AACS diagnostic messaging without downloading decryption keys.

## v1.0-dev.4.3

- Replaced native light WPF selectors with a complete Studio-themed ComboBox.
- Added premium themed tabs, list items, scrollbars, selected states, hover states, and disabled states.
- Removed white fallback surfaces from the Tracks, Subtitles, and Chapters panel.
- Added readable empty states for media without alternate tracks, subtitles, or chapters.
- Increased the media panel width and improved spacing and contrast across all current themes.
- Preserved the validated native libmpv bootstrap and dev.4 playback features.

## v1.0-dev.4.2.3

- Simplified native dependency bootstrap to run directly from `build.ps1`.
- Removed helper-script `exit` calls that could terminate the parent build.
- Prefer `C:\Program Files\7-Zip\7z.exe` before PATH shims.
- Added visible startup stages and explicit archive/DLL validation.
- Use direct 7-Zip invocation with reliable PowerShell argument handling.

## v1.0-dev.4.2.3

- Run native dependency bootstrap in an isolated PowerShell process.
- Add explicit bootstrap stage output.
- Add `native/bootstrap.log` with persistent diagnostics.
- Prevent child-script flow control from terminating the parent build silently.

## v1.0-dev.4.1

- Fixed the `MediaChapter` timestamp format string so the Core project compiles correctly.

## v1.0-dev.4

- Added audio-track discovery and live switching.
- Added embedded subtitle discovery with a clear Subtitles Off entry.
- Added external subtitle loading.
- Added subtitle delay controls in 0.1-second increments.
- Added chapter discovery, current-chapter indication, direct chapter selection, and previous/next chapter commands.
- Added a premium tracks/subtitles/chapters side panel.
- Added basic media summary counts to Now Playing.
- Preserved seeking, drag-and-drop, mute, fullscreen, timeline tracking, and clean shutdown.

## v1.0-dev.4.2.3

- Add a pinned native dependency manifest for the libmpv Windows x64-v3 build.
- Add explicit bootstrap and verification scripts for `libmpv-2.dll`.
- Add `build.ps1 -Bootstrap` and optional 7-Zip installation support.
- Keep libdvdcss and libaacs optional and user-supplied.
- Record resolved archive and DLL SHA-256 values in a generated lock file.

## v1.0-dev.5.1.4.1

- Show a visible modal warning when Blu-ray playback is blocked by a missing or empty AACS `KEYDB.cfg`.
- Apply the same readiness warning to both main-feature playback and title browsing.
- Keep the detailed reason in the persistent playback status text.

## v1.0-dev.5.1.4

- Added Blu-ray readiness checks for missing or empty `KEYDB.cfg`.
- Surface libmpv/AACS failures in the app status bar, including no matching processing key.
- Stop logging Blu-ray requests as opened before libmpv confirms successful loading.
- Preserve detailed native-library and libmpv diagnostics.

## v1.0-dev.5.1.3

- Capture libmpv log messages and asynchronous load failures.
- Log Blu-ray source, drive, native disc libraries, and AACS key database presence.
- Surface failed Blu-ray loads in the player status bar.
- Correct diagnostics path documentation to `%LOCALAPPDATA%\ParallaxStudio\logs`.

## v1.0-dev.5.3.1.2

- Fixed the native video surface overlapping and clipping the Tracks, Subtitles & Chapters panel after exiting fullscreen.
- Restores the normal sidebar column to Auto sizing, forces a fresh WPF measure/arrange pass, and momentarily hides the native video host while its child HWND is resized.
- Preserves the previous normal or maximized window state after fullscreen.

## 1.0-dev.5.4.1
- Added MakeMKV-backed Blu-ray title discovery with duration, chapter count, playlist metadata, likely-main-feature ranking, duplicate-duration hints, loading state, and direct title playback.

## v1.0-dev.5.4.1
- Preserve title selection when discovery refreshes.
- Reopen title browser without restarting the current disc.
- Keep the browser open during direct title switches and mark the active title.
- Retry title-state detection after switching and refresh tracks, subtitles, chapters, duration, and timeline.
- Clarify that main-feature playback continues while MakeMKV discovers titles.

## 1.0-dev.5.4.2
- Cache MakeMKV title metadata per Blu-ray disc so title switching and browser reopening do not rescan the physical disc.
- Add useful fallback names and classifications for bonus features, deleted-scene/featurette candidates, short bonus items, and technical intro/warning items.
- Preserve direct title playback, active-title state, tracks, subtitles, chapters, and work-area fixes.
