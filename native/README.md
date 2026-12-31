# Native runtime dependencies

The `native/` directory is the local source/development staging area for Parallax Studio's native playback dependencies. Native DLLs and bootstrap downloads are intentionally excluded from Git; the manifest and documentation remain tracked.

Run:

```powershell
.\build.ps1 -Bootstrap -InstallBootstrapTools -Run
```

The bootstrap reads `native-dependencies.json`, verifies downloaded artifacts, and stages optional disc libraries for development builds:

- `libaacs.dll` — optional standard AACS provider
- `libbdplus.dll` — optional standard BD+ provider
- `libdvdcss-2.dll` — optional CSS DVD provider; currently pinned to libdvdcss 1.5.0

libmpv is not among them. It is supplied by the user and chosen in Settings (see `../README.md`). Builds do not copy a `libmpv-2.dll` from this folder; the engine tests use it if it is the accepted file.

No AACS keys are included or downloaded by Parallax Studio.

## MakeMKV LibMMBD

MakeMKV is not downloaded into this directory. When a local MakeMKV installation contains `libmmbd64.dll`, `build.ps1` stages that installed file into the **application build output**, not into this source `native/` folder.

For the local protected Blu-ray path the build keeps standard providers as `libaacs.standard.dll` / `libbdplus.standard.dll` when available, then stages the local MakeMKV provider as `libmmbd64.dll` and as the runtime compatibility aliases `libaacs.dll` / `libbdplus.dll`. SHA-256 comparison verifies the aliases match the selected local provider.

The source tree therefore remains free of MakeMKV binaries.

Public packaging (`packaging/New-Release.ps1`) copies nothing from this folder. libmpv, `libaacs.dll`, `libbdplus.dll` and `libdvdcss-2.dll` are rejected by the public-stage gate. See `../docs/PACKAGING.md`.

See `../docs/OPTICAL_MEDIA.md` and `../THIRD_PARTY.md` for the full boundary.
