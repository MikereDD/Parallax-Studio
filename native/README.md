# Local native folder

Nothing in this folder is part of Parallax Studio. The repository contains no native library, no script downloads one into this folder, and no build copies one out of it. `.gitignore` keeps libraries placed here out of Git.

The folder has one use: the engine tests and the packaging gate read `native/libmpv-2.dll` when it exists. The tests use it only if it is the accepted file (see `../README.md`). `PARALLAX_STUDIO_LIBMPV` can name a file elsewhere instead.

Up to `1.0-dev.5.15` a development bootstrap could download libaacs, libbdplus and libdvdcss into this folder, and builds copied them and an installed MakeMKV LibMMBD into their output. Both were removed (`PX-516`). Files left over from that time are not used by the build and are not deleted. Public packaging reads their checksums so that it can refuse them.

Parallax Studio never included or downloaded AACS keys.

See `../docs/OPTICAL_MEDIA.md`, `../docs/COMPLIANCE.md` and `../THIRD_PARTY.md` for the full boundary.
