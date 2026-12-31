# Optical Media Architecture

This document records the current Parallax Studio DVD/Blu-ray playback design and the boundaries around third-party native components.

## Blu-ray path

Parallax Studio uses libmpv/libbluray for Blu-ray playback. The application configures the optical drive as the Blu-ray device and uses libmpv disc sources for main-feature and direct-title playback.

Title discovery is performed separately through a locally installed MakeMKV command-line executable when available. Discovery data is used for duration, chapter count, playlist/title metadata, likely-main-feature ranking, and the title browser. Discovery is serialized with playback access so MakeMKV and libmpv do not compete for the optical drive.

### Indexed title resolution

MakeMKV title ordinals and libbluray edition indices do not reliably correspond, so Parallax never assumes that MakeMKV title N is libbluray `bd://N`. When an indexed title is selected, the resolver matches the MakeMKV discovery entry to a libbluray edition using playlist, runtime, and chapter evidence; ambiguous or conflicting mappings are refused rather than guessed. After load, the actual runtime and chapter count are checked against the expected title when available, and a mismatch is reported instead of silently playing the wrong content. `bd://longest` main-feature playback is a separate path and does not use indexed-title resolution.

### Protected Blu-ray provider

The preferred development path for protected Blu-rays is a locally installed MakeMKV `libmmbd64.dll`.

At build/run time Parallax checks, in order:

1. `PARALLAX_STUDIO_LIBMMBD`, when explicitly configured;
2. the standard 32-bit Program Files MakeMKV installation directory;
3. the standard Program Files MakeMKV installation directory.

When a local provider is found, `build.ps1` stages the user's `libmmbd64.dll` into the application output and creates runtime compatibility aliases named `libaacs.dll` and `libbdplus.dll`. If the standard bootstrapped providers exist, they are preserved alongside the runtime as `libaacs.standard.dll` and `libbdplus.standard.dll`.

The staging step verifies that the alias files match the local `libmmbd64.dll` before launch and records the provider path and SHA-256 in a `libmmbd.staged` marker beside the aliases. While that marker exists, a plain `dotnet build` never overwrites the aliases with the standard libraries; removing the marker (or running `dotnet clean`) returns the next build to the standard provider. `scripts/Test-ProviderStaging.ps1` checks that the staged provider matches the marker. The playback service also sets process-local `LIBAACS_PATH` and `LIBBDPLUS_PATH` to the selected provider and records the provider state in the log.

If MakeMKV is unavailable, Parallax falls back to the standard bootstrapped `libaacs`/`libbdplus` path. Protected-disc success then depends on that provider's normal configuration and the specific disc.

### Provider states and the protected-Blu-ray notice

Two separate questions are answered separately: what the files on disk allow (static state) and what was observed while a disc played (runtime observation). A static state never claims that a provider is in use or that a disc plays.

Since 1.0-dev.5.7 the provider is inspected statically when the playback engine starts and again at the start of every Blu-ray play or title-browser open, including a cached browser reopen (never during playback or title changes), so installing, reconfiguring or removing MakeMKV is recognized without restarting Parallax. Inspection reads file bytes only. It never loads `libmmbd64.dll`, never starts `makemkvcon` or any other MakeMKV program, and never touches a disc.

| State | Meaning |
| --- | --- |
| **Missing** | No `libmmbd64.dll` candidate exists. The candidates checked are logged. |
| **Present but unusable** | A candidate exists but fails structural validation, is not an x64 DLL, does not export the libaacs/libbdplus/LibMMBD functions libbluray uses, or no structurally valid MakeMKV x64 backend (`makemkvcon64.exe`) is found beside it or in a standard MakeMKV installation. The specific reason is logged and shown. |
| **Statically compatible** | The installed provider passes every static check, but no usable copy is staged beside this build. This is static compatibility only: it is neither proof that protected discs will play nor proof that they will not, because libbluray can find a provider by itself. This is the state of a public package on a machine with MakeMKV installed. |
| **Staged** | `libaacs.dll` and `libbdplus.dll` beside the executable are identical to each other and are themselves a statically valid LibMMBD, and a valid MakeMKV x64 backend exists (development builds made with `build.ps1`). They do not have to match the installed `libmmbd64.dll`. |

Structural validation reads the PE headers, checks that the machine and optional-header format agree (x64 requires PE32+), that the optional header covers its declared data directories, and that every section's raw data lies inside the file. A required export counts only when its name resolves, through an ordinal inside the export function table, to a nonzero, non-forwarded function address in executable section data that is present in the file; a matching name alone is not enough. The backend must be an x64 PE32+ executable whose entry point lies in executable section data. These are structural checks only: they do not prove that the code works, and nothing is loaded or run.

Each staged file goes through the same structural and export checks as the installed provider. Standard libaacs and libbdplus never qualify, because each lacks the other's functions and the LibMMBD marker export. After a MakeMKV update the staged provider usually differs from the installed one. That difference, and a missing or different `libmmbd.staged` marker, is logged as diagnostic information. It is not a failure and does not by itself call for a rebuild.

`libmakemkv64.dll` and `libdriveio64.dll` beside the backend are reported as diagnostics only. `LIBAACS_PATH`/`LIBBDPLUS_PATH` are set only when the installed provider and backend pass every static check, and are restored to their previous values when a later attempt finds none.

Blu-ray protection is classified from the disc's top-level directory structure: an `AACS` directory means **Protected**, a readable `BDMV` with `BDMV\index.bdmv` and no `AACS` directory means **Unprotected**, and anything unreadable, incomplete or ambiguous (for example `BDSVM` without `AACS`) means **Unknown**. This is a playback-routing signal, not cryptographic proof.

### Runtime observation

Since 1.0-dev.5.8 the playback service records what it observes for each Blu-ray load. The observation belongs to one disc and one load, ends with a stop, a new open or an exit, and is never saved.

| Observation | Evidence |
| --- | --- |
| **Not observed** | Default. Also used when the loaded provider cannot be identified as LibMMBD, or when the evidence for this load is incomplete, however well the disc plays. |
| **Provider loaded** | The disc loaded while a `libaacs.dll` (or `libmmbd64.dll`) module was loaded in the Parallax process and that file passed the LibMMBD checks. |
| **Playback confirmed** | Provider loaded, then 10 seconds of clean playback of the same load, then the module check again. |
| **Load failed** | The disc did not load. |
| **Playback errors** | Reserved for proven, request-specific problems. The current libmpv tracker cannot produce this state from an asynchronous log line; such problems make the evidence incomplete. |

Only real playback counts towards the 10 seconds. Seeks, chapter jumps, pauses, buffering, stalls, gaps between polls and events from an earlier load earn nothing. Playback confirmed describes this disc in this session. It is not evidence of sustained playback, of UHD support in general or of other discs.

**Attribution.** `loadfile` returns a playlist entry id that libmpv never reuses, and the start and end events of a file carry the same id. Only events proven to belong to the newest request count for or against it. Events of a replaced or stopped file are ignored, including for the playback state. A file-loaded event has no id and belongs to the file that started last. Asynchronous log messages carry no playlist entry id. A producer can emit lines after termination, even after any number of empty polls or another file starting. Parallax preserves the text but never uses these lines as a request-specific cause, even on the first load. An identified end event still supplies its own native error; without that evidence a failure can have only a generic message. An unassigned playback problem makes runtime evidence incomplete rather than proving playback errors. Without ids, playback works but nothing is confirmed.

**Request ownership.** Starting another open or pressing Stop cancels the old presentation intent. The service publishes its request number, state and failure detail together; the UI does not fetch a separate reason after waiting for metadata. A stopped or superseded request is not an open failure. An identified error end can report a native reason and error code (for example `reason=4, error=-13`), not necessarily the underlying cause. The specific protection hints require matching, attributable text; the pinned library's end errors do not supply those log-only explanations. Consult the log for diagnostic context, not proof of ownership.

**Local playlists.** The pinned libmpv reports redirects with the first inserted ID and entry count. For a local file open, additional IDs are read from the corresponding playlist slice. The service follows an identified child start, updates the displayed file and discards the previous entry's failure. A Stop or replacement revokes the list. Neither the next arbitrary start nor numeric adjacency proves membership. If the redirect is lost or the playlist can no longer be matched, unverified entries may not be recognized. This is not general playlist editing, network or nested-playlist qualification.

**Cause of a failure.** The message shown for a failed disc or title uses only an error proven to belong to the current request, or the result of the title verification. It is cleared when that request ends: on stop, on every new open, and also when libmpv refuses the new request. Otherwise the message is generic and points to the log. Every error stays in the log. Lines that are not a confirmed cause end with one of these marks:

- `[not from the current request]`: an identified earlier event, a superseded drain, or a diagnostic with no live request.
- `[unattributed: may belong to another request]`: no proven owner. This includes asynchronous log lines while a request exists, even before its start and even if native lifecycle IDs are available. The text is preserved, not dismissed as harmless.
- `[log messages were lost, not a playback error]`: libmpv dropped log messages.

**Incomplete evidence.** When libmpv reports that it dropped events or log messages, or a problem cannot be attributed, the evidence for the load is marked incomplete:

- Before confirmation, the load returns to Not observed and is never confirmed. If an identified error end arrives before loading and engine events themselves were not lost (`history-lost`), the load still reports Load failed with incomplete evidence. A new load, identified by its own start event, starts with complete evidence.
- After confirmation, Playback confirmed stays, because it was observed with complete evidence, but it is marked as not covering later playback.
- It is logged as missing evidence. It is not reported as a playback, decoder or decryption error.

The module check lists the modules already loaded in the Parallax process and reads their files. It never loads, frees or calls a library.

### Protected-Blu-ray notice

Playback and title browsing are always attempted. `KEYDB.cfg` is optional: a user-supplied libaacs may still use it, but Parallax no longer refuses a Blu-ray when it is missing. For a Protected or Unknown disc without a staged provider, Parallax shows a dismissible notice in the main window, at most once per physical disc (by its optical identity) per session. Title changes and reopening the title browser do not raise it again; restarting Parallax resets it. If the provider changes while the notice is still visible, the notice is updated to the current state, or cleared when a provider is staged or the disc no longer needs it, without being raised again; a dismissed notice stays dismissed for that disc. The first notice reports what is known before playback: no provider detected, a provider that cannot be used, or a provider that is installed but not staged with this build. It never says that a build cannot use an installed provider. While it is open it follows the attempt: it says when a provider is loaded for the disc, and it says when the disc could not be opened. It closes by itself when playback is confirmed for the same disc and load, and does not return for that disc in the session. Loading alone never closes it. With a staged provider no notice is shown in advance; if an identified end proves an open failure, one notice says so. Unassigned diagnostic lines before, during or after that event cannot suppress the notice. Actual event-queue loss may hide a successful load, in which case the specific failed-open notice is withheld. A cached title-browser reopen re-inspects the provider but reuses the disc's earlier classification, so it never touches the drive. When a disc offers no reusable optical identity, suppression falls back to its drive, label and kind, so "once per disc" is best effort for such discs. A **Learn about MakeMKV** button opens <https://www.makemkv.com/> only when clicked. Failures are still reported by the normal playback status messages.

## UHD Blu-ray status

**Initial physical UHD playback demonstrated — formal validation pending.** On 2026-12-27 a 1.0-dev.5.7 development build with staged LibMMBD aliases played one physical UHD disc, and played it again after an application restart. The remaining checks are listed under SUP-2 in [ROADMAP.md](../ROADMAP.md). This result does not carry over to public builds, which do not stage a provider.

In 1.0-dev.5.7 the protected-disc notice appeared even though playback succeeded. That version accepted staged aliases only when they were byte-identical to the currently installed `libmmbd64.dll`. MakeMKV had been updated after the aliases were staged, so a working provider was reported as one the build could not activate. libbluray does not make that comparison: it loads whatever `libaacs.dll` is beside the application. 1.0-dev.5.8 judges the staged files on their own content instead.

A successful file load is not proof of clean playback either. Earlier sessions loaded a disc and later logged `Blu-ray read error, skipping unit`.

## DVD path

DVD playback uses libmpv/libdvdnav. The user-supplied libmpv contains libdvdcss; a separate `libdvdcss-2.dll` is not used. Protected discs are not qualified and not promised. The application passes the chosen libmpv to the DVD host and the DVD probe, and both check it again before loading.

Earlier in-process DVD tests exposed native failures capable of terminating the WPF application. The production direction therefore isolates DVD playback in a dedicated child process:

```text
ParallaxStudio.App
    │
    ├── private named-pipe control/state IPC
    │
    └── ParallaxStudio.DvdPlaybackHost.exe
            └── libmpv / libdvdnav / libdvdcss
```

The host renders into Parallax Studio's native video surface while the main WPF process remains responsible for the surrounding UI. A DVD-host failure can be reported/restarted without taking down the main application.

A separate DVD probe is retained for bounded native inspection and full title-map construction.

## DVD title reconciliation

DVD authoring is inconsistent. MakeMKV discovery indices and libdvdnav `dvd://N` selectors can refer to different authored programs, and discs can expose aggregate/menu/technical titles in addition to episodes or features.

Parallax Studio therefore does not permanently assume that metadata title N equals DVD program N. v1.0-dev.5.5.5 reads the libdvdnav edition table and compares actual program runtimes against MakeMKV discovery metadata. Confident matches form a per-disc title map. Unknown/ambiguous selections are rejected rather than silently loading a different program.

A match is accepted only when it is the only consistent candidate in both directions: the metadata title has exactly one consistent DVD title, and that DVD title has exactly one consistent metadata title. "Closest" is never evidence. Title or selector order and forced one-to-one elimination are never used to break a tie. Matching runs in two stages:

1. **Direct.** Runtimes within 15 s (`DvdTitleMatcher.RuntimeWindow`). The unique direct matches become *anchors*.
2. **Calibrated.** Runs only if titles are still unresolved, and only with at least 3 anchors, 2 of them 10 minutes or longer. Parallax computes the runtime ratios `r` that explain every anchor at once (`dvd = metadata × (1 + r) ± 3 s`). The remaining titles are then judged against the range that ratio predicts for their own length. If no single ratio fits all anchors, calibration is not used.

On the Doctor Who 2018 D13 disc, the discrepancy grows with length: +1 s at 0:24, +5 to +7 s at 42–67 min, and +29 s at 4:00. The fixed window therefore leaves the 41:59 / 41:47 pair ambiguous and the 4-hour aggregate unmatched. The disc's five direct anchors calibrate `r` to about 0.15–0.22 %. That resolves both, and rejects the swapped assignment, which would need −6 s and +17 s offsets.

Titles that remain unresolved are logged as `not mapped (ambiguous)` or `not mapped (unmatched)`, with the competing or nearest titles. Selecting one shows the reason (`OpticalTitleUnavailableException`) instead of a playback error. Calibrated matches are labelled `(calibrated)` in the map log, and the calibration itself is logged.

After a title loads, its runtime (judged against the same calibration when one exists) and chapter count (±1 chapter) are checked with the same rule:

- **Unique and agreeing:** the mapping is verified.
- **Ambiguous:** the existing mapping is kept, unverified.
- **Unique but disagreeing:** both claims are withdrawn, and logged as a reconciliation conflict.

Future work will persist verified mappings between sessions and add optional metadata enrichment for discs that do not contain useful title names.

## Disc identity and cache direction

All session-scoped optical caches (Blu-ray/DVD title lists, libbluray edition lists, DVD title maps and verified mappings) are keyed by one identity builder, `OpticalDiscIdentity`, with three classes:

- **Strong** — built from the disc itself: disc kind, normalized volume label, and SHA-256 hashed structural evidence (`VIDEO_TS\*.IFO` names/sizes/timestamps/hashes for DVD; `BDMV\index.bdmv` and `MovieObject.bdmv` hashes plus the sorted playlist filename/size fingerprint for Blu-ray). Large stream files (VOB, `.m2ts`) are never read. A strong identity is independent of the drive letter, so the same physical disc keeps its caches when moved between drives, and two discs that merely share a volume label cannot collide. Timestamps are included only as secondary evidence alongside content hashes.
- **Degraded** — when the mandatory identity file (`VIDEO_TS.IFO` / `index.bdmv`) is unreadable but some trustworthy evidence remains (partial structural fingerprints, reported volume size), the identity keeps all of that evidence but is scoped to the drive root. It never becomes portable across drives.
- **Insufficient** — when no distinguishing evidence is readable at all, the service mints a fresh, non-reusable key per establishment so stale title or mapping caches can never be hit across a media transition that left no evidence.

Identity establishment is logged once per session (strong, degraded, or insufficient) with a short fingerprint prefix. Persistent mapping (future work) should reuse the strong identity and continue to avoid assuming volume labels encode a literal disc number.

## Diagnostics

Runtime diagnostics are written to:

```text
%LOCALAPPDATA%\ParallaxStudio\logs\parallax-studio.log
```

Useful messages include the detected disc-decryption provider, native library paths, MakeMKV discovery state, DVD host lifecycle, edition/title tables, playback load events, and title reconciliation results.

## Distribution boundary

The Parallax Studio source repository does not fetch MakeMKV. MakeMKV is an external application that the user installs. Local development builds may copy files from that installation into their local build output.

Public packaging never uses that output. The public installer and portable ZIP exclude libmpv, which the user supplies, as well as MakeMKV, LibMMBD, libaacs, libbdplus and libdvdcss, and the packaging gate refuses any stage that contains them (see [PACKAGING.md](PACKAGING.md)).

Public builds run the same provider inspection. `MpvPlaybackService` detects a user-installed MakeMKV `libmmbd64.dll`, or `PARALLAX_STUDIO_LIBMMBD`, and sets `LIBAACS_PATH`/`LIBBDPLUS_PATH` to it when it is statically compatible. Parallax does not load a provider itself and does not change the DLL search path.

**Protected Blu-ray in public builds: not provided, not ruled out.** The public package contains no provider, so protected playback depends on the machine. Two results are on record:

- **1.0-dev.5.6, 2026-11-21:** an AACS-protected Blu-ray failed with `AACS encryption detected but cannot find libaacs`, although MakeMKV was installed.
- **1.0-dev.5.8 portable package, 2026-12-27, same machine:** a protected Blu-ray played. The Parallax process had loaded `C:\Windows\System32\libmmbd.dll`, a 64-bit LibMMBD identical to the installed MakeMKV one. That file was created on 2026-12-22, after the failed test.

This shows that libbluray can use a provider it finds outside the application folder. How the file was found, and what installed it, has not been established, and it should not be expected on other machines. The runtime observation reports what was actually loaded. A public build that supports protected discs reliably still requires a provider-loading change that does not redistribute LibMMBD; this is tracked in `ROADMAP.md`.

Protected DVD playback was not validated for the packages.
