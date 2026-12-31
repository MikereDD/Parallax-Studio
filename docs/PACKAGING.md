# Public Release Packaging

This document describes how Parallax Studio's public Windows artifacts are produced and verified, what they contain, and what they deliberately leave out.

Public packaging is separate from the development build. `build.ps1` produces a **development** output under `src\*\bin\`. A user can keep optical-disc libraries there, and versions up to `1.0-dev.5.15` copied some into it, so public packaging never reads it.

> **Not cleared for publication.** This document describes the packages as they are built today: self-contained, with the .NET runtime. Redistributing some of those files has conditions that these packages do not meet (`L06`). The approved direction is framework-dependent packages. That change is not implemented and needs its own authorization. See [COMPLIANCE.md](COMPLIANCE.md).

## Artifacts

All artifacts are written to `artifacts\release\<version>\`:

| File | Purpose |
| --- | --- |
| `ParallaxStudio-<version>-win-x64-Setup.exe` | Windows installer (Inno Setup) |
| `ParallaxStudio-<version>-win-x64-self-contained-portable.zip` | Portable build; extract and run |
| `*.sha256` | One `sha256sum`-format line per artifact |
| `SHA256SUMS.txt` | Combined checksum list for release publication |

The naming follows the Cadence Studio convention. `<version>` comes from the repository `VERSION` file, for example `1.0-dev.5.7`.

## Version numbers

Windows version resources hold four numbers, so each development version also has a numeric file version. `ConvertTo-PxFileVersion` in `packaging\ParallaxPackaging.psm1` defines the mapping. Every packaging step uses it, and packaging stops if the numbers committed in the project files disagree.

**Syntax:** `1.0-dev.A[.B[.C[.D]]]`, lower case, in ASCII digits.

| Range | Components allowed | Numeric file version | Example |
| --- | --- | --- | --- |
| Below `1.0-dev.5.10` (issued scheme) | each 0–9 | `1.0.0.ABCD` | `1.0-dev.5.9` → `1.0.0.5900` |
| `1.0-dev.5.10` up to `1.0-dev.99.99.99.99` | each 0–99 | `1.0.(A×100+B).(C×100+D)` | `1.0-dev.5.10` → `1.0.510.0`, `1.0-dev.5.10.2.3` → `1.0.510.203` |

- **Omitted components** count as 0. `1.0-dev.5.10` means A=5, B=10, C=0, D=0.
- **One spelling per version.** A trailing `.0` is refused (`1.0-dev.5.9.0`, `1.0-dev.0`) because it would share a number with the shorter form. A zero in the middle is valid (`1.0-dev.5.10.0.1`).
- **Also refused:** leading zeros (`5.09`), components above 99, more than four components, signs, suffixes, surrounding whitespace, any other prefix (`v1.0-dev`, `1.1-dev`) and upper-case `DEV`.
- **Multi-digit components below `5.10`** are refused (`1.0-dev.5.9.10`, `1.0-dev.4.10`). The issued scheme has no free numbers there: `5.9` through `5.9.9.9` already use 5900–5999. After `5.9.x`, continue with `5.10`.
- **Whitespace in the `VERSION` file.** The refusals above apply to the text passed to `ConvertTo-PxFileVersion`, which trims nothing. `Get-PxVersionInfo` first removes all leading and trailing whitespace from the file contents (line endings, blank lines, spaces and tabs), then calls the converter. A `VERSION` file with such padding is therefore accepted, and names and metadata use the trimmed version. The staged copy of `VERSION` keeps its original bytes. Write the file as the version followed by one line ending.

Within this mapping, numeric order follows version order over the whole range, and no two versions share a number. The largest field is 9999; Windows allows 65535. The 12 versions committed with issued-scheme numbers, `1.0-dev.5.3.1.1` to `1.0-dev.5.9`, keep them. Git history and the changelog contain no `1.0-dev.6` or later version; those use the new scheme, because `1.0.0.6000` would sort below `1.0.510.0`.

**Early hand-set numbers.** Before `1.0-dev.5.3.1.1`, the project files carried smaller numbers that do not follow the mapping. Eight commits, all dated 2026-08-01, introduced them:

| Application version (`AppIdentity.cs`) | Project-file informational version | Numeric file version |
| --- | --- | --- |
| `1.0-dev.4.1` | `1.0-dev.4.1` | `1.0.0.300` |
| `1.0-dev.4.2` | `1.0-dev.4.2` | `1.0.0.300` |
| `1.0-dev.4.3` | `1.0-dev.4.3` | `1.0.0.300` |
| `1.0-dev.5` | `1.0-dev.4.3` | `1.0.0.300` |
| `1.0-dev.5.1.2` | `1.0-dev.5.1.2` | `1.0.0.512` |
| `1.0-dev.5.1.4.1` | `1.0-dev.5.1.4.1` | `1.0.0.513` |
| `1.0-dev.5.2.1` | `1.0-dev.5.2.1` | `1.0.0.521` |
| `1.0-dev.5.3` | `1.0-dev.5.3` | `1.0.0.530` |

That is eight application versions, seven project-file informational versions and five numeric file versions. All five numbers sort below every issued-scheme number listed above.

**What is known about early packages.** The packaging scripts, the installer script and `VERSION` first appear in commit `0f2f3ad` (`1.0-dev.5.6`, 2026-11-21); no earlier commit in its history contains them. No package of an earlier version was found on the build machine. This does not prove that none was ever made by other means or kept elsewhere.

The installer does not compare version numbers: an upgrade replaces the installed files whatever their file version is. Installed `Apps & features` entries show the text version, such as `1.0-dev.5.10`. Tools that compare that text alphabetically would place `5.10` before `5.9`; use the numeric file version for ordering.

`packaging\Test-VersionMapping.ps1` checks the mapping over the whole range, the refusals and the metadata agreement.

**Open decision, stable releases:** no numeric version is defined for the stable `1.0` release. `1.0.0.0` would sort below every development build. Choosing the stable number is a release-policy decision to make before `1.0`; the packaging scripts accept development versions only.

## Building the release

Requirements: .NET 10 SDK, Inno Setup 6.4 or newer and PowerShell 7.2 or newer. libmpv is not needed.

```powershell
# From a clean, committed working tree:
.\packaging\New-Release.ps1

# Include a silent per-user install/uninstall round trip of the installer:
.\packaging\New-Release.ps1 -InstallerRoundTrip
```

`New-Release.ps1` refuses to overwrite an existing release folder unless `-Force` is passed. It also refuses a dirty working tree. `-AllowDirtySource` is for local iteration only: it marks the stage `sourceDirty: true`, and verification accepts such a stage only when the same switch is passed.

The individual steps can also be run on their own:

| Script | Step |
| --- | --- |
| `packaging\Publish-ParallaxStudio.ps1` | Source snapshot → isolated publish → verified public stage |
| `packaging\New-PortableRelease.ps1` | Verified stage → deterministic portable ZIP |
| `packaging\New-Installer.ps1` | Verified stage → installer |
| `packaging\Test-VersionMapping.ps1` | Version syntax and numeric file-version regression (builds nothing) |
| `packaging\Test-GateDetection.ps1` | Known checksums and content markers of the gate, including that no Microsoft file matches (builds nothing) |
| `packaging\Test-PublicStageGate.ps1` | Contamination fixture suite |
| `packaging\Test-InstallerUninstallSafety.ps1` | Installs, upgrades and uninstalls test copies of the installer (see `TESTING.md`). Not part of `New-Release.ps1`; run it before each package |
| `packaging\Test-ReleaseArtifacts.ps1` | Final artifact verification (12 checks) |

Nothing in this flow tags, uploads or publishes a release.

## Flow

```text
committed source ──snapshot──▶ artifacts\package\<v>\source   (no native\ folder)
                 ──publish───▶ artifacts\package\<v>\publish   (self-contained, win-x64, per component)
                 ──allowlist─▶ artifacts\package\<v>\stage     (verified public stage)
                 ──gate──────▶ approved / REFUSED
stage ──▶ portable ZIP   (gate re-run, entries verified against the stage)
stage ──▶ installer      (gate re-run, stage digest recorded in installer-build.json)
      ──▶ SHA256SUMS.txt ──▶ fixture suite ──▶ artifact verification
```

### 1. Source snapshot

The tracked files at `HEAD` are copied into `artifacts\package\<version>\source`. Nothing under `native\` is copied, and no project copies a library from there.

### 2. Isolated publish

The application, the DVD playback host and the DVD safety probe are each published self-contained for `win-x64`. Debug symbols are disabled, and `ContinuousIntegrationBuild` is enabled.

### 3. Allowlisted stage

Each component's files are copied into the stage only if they are explained by one of these sources:

- **Its published `deps.json`.** Runtime-pack assets are additionally matched byte-for-byte (SHA-256) against the restored Microsoft runtime pack.
- **Runtime-pack satellite resources.** A `<culture>\X.resources.dll` file is allowed only for runtime-pack assemblies the component ships, and only with bytes identical to the pack.
- **The component's own apphost, `deps.json` and `runtimeconfig.json`.**

Root documents and license files come from the policy. `release-manifest.json` is generated without timestamps.

Stage layout:

```text
ParallaxStudio.App.exe, .NET runtime, WPF, WebView2 SDK files
dvd-host\   ParallaxStudio.DvdPlaybackHost.exe, .NET runtime
dvd-probe\  ParallaxStudio.DvdProbe.exe, .NET runtime
licenses\   dotnet-runtime, dotnet-wpf, webview2
LICENSE.txt, README.md, RELEASE-NOTES.md, THIRD-PARTY-NOTICES.md, VERSION, release-manifest.json
```

### 4. Contamination gate (fails closed)

`Test-PxPublicStage` in `packaging\ParallaxPackaging.psm1` re-derives the allowlist from the stage itself and refuses the stage when any of the following is true:

| Rule | Meaning |
| --- | --- |
| `ProhibitedFileName` | `libmpv-2.dll`, `mpv-2.dll`, `libmmbd.staged`, `libmmbd64.dll`, `libmmbd.dll`, `libaacs.dll`, `libaacs.standard.dll`, `libbdplus.dll`, `libbdplus.standard.dll`, `libdvdcss-2.dll`, `libdvdcss.dll`, MakeMKV executables, `KEYDB.cfg` (case-insensitive, any folder) |
| `ProhibitedNamePattern` | `*libmpv*`, `*mmbd*`, `*makemkv*`, `*dvdcss*`, `*aacs*`, `*bdplus*`, `*.staged`, `*.pdb` |
| `KnownProviderContent` | The file's SHA-256 matches a known libmpv or known provider material on the build machine, whatever its name |
| `ProviderContentMarker` | A native binary contains `libmmbd`, `MakeMKV`, `makemkv`, `GuinpinSoft`, `dvdcss_open`, `aacs_open`, `bdplus_init`, `mpv_create`, `mpv_initialize` or `mpv_client_api_version` (ASCII or UTF-16) |
| `RuntimePackHashMismatch` | A runtime file differs from the Microsoft runtime pack |
| `IdentityMismatch` | A Parallax-built file (assembly, launcher, `deps.json`, `runtimeconfig.json`), document, license/notice or the release manifest differs from the identity recorded in `build-identity.json` |
| `UnpinnedFile` | A declared file has no recorded identity, so it cannot be proven to be the expected file |
| `IdentityManifestMissing` | `build-identity.json` is missing or unreadable |
| `EmbeddedExecutable` | A non-executable file (document, JSON) contains an embedded Windows executable image |
| `Unexplained` | A file is not declared by any component or by the policy, so its identity cannot be established |
| `RuntimeAssemblyNotManaged` / `NotPortableExecutable` | A declared assembly is not the kind of file it claims to be |
| `MissingDeclaredFile` / `RequiredFileMissing` | The stage is incomplete |
| `ReparsePoint` | Links and junctions are not allowed |

The **known provider content** reference set is rebuilt on every gate run from:

- the libmpv builds listed in the policy (`prohibitedContentHashes`): the accepted one and the one in packages up to `1.0-dev.5.12`. When another libmpv is accepted, add its checksum there;
- every `.dll` and `.exe` in a local MakeMKV installation;
- `PARALLAX_STUDIO_LIBMMBD` and `PARALLAX_STUDIO_LIBMPV`;
- every `libmmbd.staged` marker and prohibited file in the development `bin` outputs;
- `native\libmpv-2.dll`, and `native\libaacs.dll`, `native\libbdplus.dll` and `native\libdvdcss-2.dll` where the removed bootstrap left them;
- a `native-dependencies.lock.json` left by the removed bootstrap.

**Build identity.** When the stage is composed, `Publish-ParallaxStudio.ps1` writes `artifacts\package\<version>\build-identity.json`. It records the SHA-256 of every Parallax-built file, taken from the controlled publish output, and of every document, license and notice, taken from its approved source, plus the generated release manifest. Each staged copy is checked to be byte-identical to its source when the record is written. The gate then requires every non-runtime-pack file to match this record. Together with the runtime-pack check, every staged file is proven to be the expected file, not just the right kind of file. This detects changes made to the stage after publishing; it does not defend against tampering with the build record itself.

The gate runs when the stage is created and again inside the ZIP and installer builders. A stage altered after publishing is therefore refused at packaging time. If a file's identity cannot be established, the package build fails rather than including it.

A renamed libmpv is found by its checksum if it is a known build, and otherwise by the names of its own functions, also when it was built without disc components.

### 5. Portable ZIP

Entries are written in ordinal path order, using the source commit time as each entry's timestamp. The same stage therefore produces the same ZIP bytes.

The archive is reopened, and every entry is hash-compared with the stage before it receives its final name.

### 6. Installer

`installer\ParallaxStudio.iss` installs the verified stage.

`installer-build.json` records the installer hash and a digest of the stage manifest it was compiled from.

| Behavior | Detail |
| --- | --- |
| Install location | Per-user `%LOCALAPPDATA%\Programs\Parallax Studio` with lowest privileges; no administrator rights or UAC prompt (Cadence Studio convention) |
| Publisher | `Typezer∅` |
| Shortcuts | Start Menu **Parallax Studio** and **Release Notes**; optional desktop shortcut (unchecked by default) |
| Apps & features | Name, version, publisher and icon, with a working uninstaller |
| Upgrade | A stable `AppId` makes newer installers upgrade in place |
| Legacy libmpv | Versions up to `1.0-dev.5.12` installed `libmpv-2.dll` in three folders and mpv license texts. An upgrade deletes such a file only if both hold: the uninstall log of the previous Setup, registered under this `AppId` for exactly this folder, records its path, and its SHA-256 is one that was shipped. The log is read before it is replaced. Setup stores it in checked blocks of at most 4096 bytes, and a path can continue in the next block, so the blocks are joined before paths are compared. In every other case, including a damaged, incomplete or unknown log format, the file stays. A file that stays is not loaded by Parallax Studio unless the user chooses it and it passes the engine checks |
| Uninstall | Removes only what Setup installed and recorded in its uninstall log, then each installer-owned folder (generated from the stage into a `[Dirs]` section) once it is empty. Upgrades replace the previous uninstall log (`UninstallLogMode=overwrite`), so the recursive folder deletion recorded by installers before `5f74133` does not survive an upgrade (PX-A01-U1). Files that Setup did not install survive, including files in a custom or shared destination. **Keeps `%LOCALAPPDATA%\ParallaxStudio`** |
| Destination guard | A destination equal to, inside, or a parent of `%LOCALAPPDATA%\ParallaxStudio` is refused before anything is installed or registered, both in the wizard and for silent `/DIR=` installs |
| Wizard | Inno Setup `modern dark` style, consistent with the suite's Dark Monochrome theme |

### 7. Verification

`Test-ReleaseArtifacts.ps1` records a PASS/FAIL ledger in `artifacts\package\<version>\release-verification.json`:

1. the public stage contains only approved files;
2. no libmpv and no mpv license texts are in the package;
3. the DVD playback host is present;
4. the DVD safety probe is present;
5. prohibited provider libraries are absent from the stage and the ZIP;
6. MakeMKV/LibMMBD material and markers are absent;
7. the contamination fixture suite passed for this exact stage;
8. license and notice files are present;
9. version metadata is correct (VERSION, `AppIdentity`, executables and DLLs, installer version resource, artifact names) and the source is clean;
10. the portable ZIP is byte-identical to the stage;
11. the installer was compiled from this stage. With `-InstallerRoundTrip`, a silent install into a disposable folder is compared byte-for-byte with the stage, then uninstalled. The round trip uses the real AppId, so it is **refused before any change** when an installation with that AppId is already registered (per-user or machine-wide). `New-Release.ps1 -InstallerRoundTrip` refuses before building, and check 11 fails with the diagnostic. The existing installation is never uninstalled or altered;
12. the `.sha256` files and `SHA256SUMS.txt` match the artifacts, and the release folder contains nothing else.

`Test-PublicStageGate.ps1` copies the stage into a disposable fixture and contaminates it one case at a time. Each case must be refused with the expected rule, and the clean control must pass before and after.

It then runs `New-PortableRelease.ps1` and `New-Installer.ps1` against a contaminated stage. Both must refuse it and produce no artifact. Results are written to `artifacts\package\<version>\gate-fixtures.json`.

## Bundled and excluded components

**Bundled:**

- Parallax Studio, `ParallaxStudio.DvdPlaybackHost` and `ParallaxStudio.DvdProbe`
- the .NET 10 runtime and WPF (self-contained)
- the Microsoft Edge WebView2 SDK files (`Microsoft.Web.WebView2` `1.0.4370.26`): `WebView2Loader.dll` and the managed `Microsoft.Web.WebView2.*` assemblies, beside the application only. The gate requires them and their license

**Not bundled, downloaded or installed:**

| Component | Notes |
| --- | --- |
| libmpv | The playback engine, supplied by the user and chosen in Settings (see `README.md`). Only the qualified file is accepted |
| MakeMKV, LibMMBD (`libmmbd64.dll`), MakeMKV CLI | Detected at runtime from the user's own MakeMKV installation or `PARALLAX_STUDIO_LIBMMBD`. Title discovery works; protected Blu-ray playback depends on the machine and is not guaranteed (see `OPTICAL_MEDIA.md`). |
| Microsoft Edge WebView2 Runtime | A Windows component. Without it, streaming services show an explanation with a download link, and everything else works |
| libaacs, libbdplus | Not used by the public build |
| libdvdcss | Not used as a separate file: the accepted libmpv contains it. The libmpv in packages up to `1.0-dev.5.12` contained it too, which this document did not say |

Local files and unencrypted discs need only libmpv. The optical playback architecture itself is unchanged.

## User data

Settings, resume positions, artwork/metadata cache and logs are stored in `%LOCALAPPDATA%\ParallaxStudio`. The installer never writes there and refuses to install into it, and the uninstaller never removes it. There is no recursive cleanup of the installation folder: uninstall removes only installer-owned files (independent review finding PX-A01).

The portable build uses the same folder. Delete it manually for a completely clean removal.

## Licensing notes

- Parallax Studio is licensed under Apache-2.0 (`LICENSE.txt`).
- libmpv is not part of the packages, so they carry no mpv license texts. `THIRD-PARTY-NOTICES.md` describes the file the user supplies.
- .NET runtime notices are copied from the runtime pack used by the publish. WPF notices are in `licenses\dotnet-wpf`. They cover the files under the MIT license only. Six files are under the Microsoft .NET Library License or the Windows SDK License; `THIRD_PARTY.md` names them.
- The WebView2 SDK license and its third-party notice are in `licenses\webview2`, copied from the NuGet package used by the build.

The items in [COMPLIANCE.md](COMPLIANCE.md) are an **open release prerequisite**. Parallax Studio must not bundle, mirror or download the engine, or the basis of this approach changes.

## Not yet implemented

- A signed update manifest and in-app updater (Cadence Studio's model) is a future milestone.
- Code signing of the installer and executables.
- Each of the three components carries its own self-contained runtime.
