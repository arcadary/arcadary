# Arcadary development

This checkout contains the initial C# core, headless tests, and the Godot .NET Library and Add games screens. See the [architecture decisions](decisions/).

## Layout

- [`core/`](../core/) owns SHA-1 identification, the libretro host, saves, resume state, configuration, and conditional service lookups, and playthrough decoding. Core tests run headlessly.
- [`client/`](../client/) owns the Godot project, screens, controller navigation, and shader. It calls one narrow interface into the core.
- [`tools/`](../tools/) holds local tooling. The Bench harness is a candidate for review and reuse.
- [`docs/`](./) holds decisions, [spike reuse notes](reference-reuse.md), and [wireframes](wireframes/).

The service is maintained in `arcadary/service`. The spike repository is a read-only reference.

## Local tasks

| Task | Behavior at bootstrap |
| --- | --- |
| `mise run check` | Checks the shell scripts and runs the headless core tests. |
| `mise run test:playthrough` | Runs the launcher on synthetic NES games and cached catalog/chapter fixtures. Set `ARCADARY_DAV1D` to dav1d 1.5.5. CI checks rendered pixels under Xvfb. Pass `-- --headless` to check decoding and texture delivery without pixel readback. |
| `mise run test` | Runs the headless C# core tests with `dotnet test`. |
| `mise run dav1d -- macos-arm64\|linux-x64` | Fetches the pinned sources and builds the 8-bit dav1d shared library into `build/dav1d/<target>/`. |
| `mise run mesen -- macos-arm64\|linux-x64` | Fetches the pinned libretro/Mesen source commit and builds the core and a copy of its source into `build/mesen/<target>/`. |
| `mise run run` | Builds and starts the Godot client with isolated data under `build/run-data/`. Set `GODOT_BIN` to select an installed executable. On macOS it picks up `build/dav1d/macos-arm64/libdav1d.dylib` if present. Set `ARCADARY_DAV1D` to use a different build. |
| `mise run package` | Fetches missing inputs, builds dav1d if needed and exports a Linux x86-64 NES preview to `build/arcadary-linux-x64.tar.gz`. |
| `mise run test:deploy` | Packages and runs the deploy's install and startup checks without SSH. Linux x86-64 runs them directly. Other hosts use the local Steam Runtime SDK image (`registry.gitlab.steamos.cloud/steamrt/sniper/sdk`), or `ARCADARY_DEPLOY_IMAGE`, and never pull it. |
| `mise run deploy` | Packages and deploys to `deck@steammachine`. Use `mise run deploy -- user@host` to choose a different SSH target. |

Set `ARCADARY_TEST_DAV1D` to a built library to enable the native playthrough tests. The WebM reader and managed Opus tests run on every test invocation.

```sh
mise run dav1d -- macos-arm64
ARCADARY_TEST_DAV1D="$PWD/build/dav1d/macos-arm64/libdav1d.dylib" mise run test
```

`tools/fetch.sh` keeps the pinned inputs listed in `tools/downloads.tsv` in the Arcadary cache at `${ARCADARY_CACHE:-$HOME/.cache/arcadary}`. It downloads a missing or changed file and refuses any download whose SHA-256 differs from its row. `tools/dav1d.sh` and `tools/package-linux.sh` call it for their inputs.

`tools/dav1d.sh` builds from the dav1d 1.5.5 source and Meson. Apple Silicon uses system clang and Ninja on PATH. The Linux build also uses NASM and pulls the digest-pinned Steam Runtime 3 sniper SDK Docker image if it is not installed. The build itself runs with networking disabled. Its output is `build/dav1d/linux-x64/libdav1d.so.7`.

`tools/mesen.sh` builds the Mesen libretro core from libretro/Mesen commit `db07fcf`, the `commit` line at its top. It fetches that one commit with git, checks the commit ID and keeps `Mesen-db07fcf.tar.gz` in the Arcadary cache. Linux builds run in the same sniper image as dav1d with networking disabled, link the C++ runtime statically and must not need more than GLIBC 2.31. Apple Silicon uses system clang. The output is `build/mesen/<target>/mesen_libretro.so` or `.dylib`, the source archive and `provenance.txt`. Run the native Mesen tests against a local build with `ARCADARY_TEST_MESEN="$PWD/build/mesen/macos-arm64/mesen_libretro.dylib" mise run test`. To move to another Mesen commit, change `commit` and the version shown in `core/src/LauncherLicences.cs` together.

Packaging uses the Godot 4.7.1 .NET export templates, the Mesen build and the pinned Linux x86-64 dav1d build. `mise run package` fetches what is missing and builds Mesen and dav1d when `build/mesen/linux-x64/` or `build/dav1d/linux-x64/` lacks them. Set `GODOT_EXPORT_TEMPLATES` or `ARCADARY_LINUX_DAV1D` to use a local copy instead. Packaging refuses a Mesen core whose SHA-256 differs from the `mesen_libretro.so` line in its `provenance.txt`, rebuilding it first. The archive includes the executable, resource pack, .NET runtime, both native libraries, the Mesen source with `tools/mesen.sh` and the build's `provenance.txt` in `source/`, and the Mesen and decoder notices.

Deployment verifies the archive and checks both native libraries against `SHA256SUMS`. It checks their dependencies and startup on the target before updating `~/.local/opt/arcadary-upload/current/launch.sh`. Add that script to Steam as a non-Steam shortcut. The preview uses its own `arcadary-upload` directory under `XDG_DATA_HOME` or `~/.local/share`. Open Add Games and use the address displayed on the launcher from a browser on the same network. Turn on **Start automatically** there to start the listener on future launches. Opening the upload page can then bring up a pairing code while the Library is visible. **End session** stops the current listener until Add Games opens again or the launcher restarts with automatic start enabled.

The launcher has one 500 MB (500,000,000-byte) budget per app data directory for screenshots in `cache/media/` and playthrough chapters in `cache/videos/`. It retains downloaded title screenshots and selected covers from cached game documents, including across restarts. Other screenshots and chapters are downloaded on demand and rotate by least recent use across both folders. The requested file and open or prefetched chapters are protected until released. The cache can exceed its budget while files are protected or if retained artwork alone exceeds it. Playthrough inputs in `cache/recordings/` stay outside the media budget.

Codex and Claude project configuration point to the existing `arcadary-corpus` workspace through the installed `ub` command. Use your existing Uberblick sign-in. The repository contains the workspace address and ID only.

Arcadary is licensed under GPL-3.0. See [LICENSE](../LICENSE).

See [Pull request review](review-workflow.md) for the interactive handoff and launcher setup.
