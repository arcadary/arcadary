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
| `mise run test` | Runs the headless C# core tests with `dotnet test`. |
| `mise run dav1d -- macos-arm64\|linux-x64` | Builds the 8-bit dav1d shared library into `build/dav1d/<target>/`. |
| `mise run run` | Builds and starts the Godot client with isolated data under `build/run-data/`. Set `GODOT_BIN` to select an installed executable. On macOS it picks up `build/dav1d/macos-arm64/libdav1d.dylib` if present. Set `ARCADARY_DAV1D` to use a different build. |
| `mise run package` | Exports a Linux x86-64 NES preview to `build/arcadary-linux-x64.tar.gz`. |
| `mise run deploy` | Packages and deploys to `deck@steammachine`. Use `mise run deploy -- user@host` to choose a different SSH target. |

Set `ARCADARY_TEST_DAV1D` to a built library to enable the native playthrough tests. The WebM reader and managed Opus tests run on every test invocation.

```sh
mise run dav1d -- macos-arm64
ARCADARY_TEST_DAV1D="$PWD/build/dav1d/macos-arm64/libdav1d.dylib" mise run test
```

`tools/dav1d.sh` reads checksum-pinned archives from the Arcadary cache at `${ARCADARY_CACHE:-$HOME/.cache/arcadary}`. It reads the dav1d source from `build/downloads/dav1d/` and Meson from `build/downloads/libmpv-linux/`. The Linux build also reads NASM from `build/downloads/libmpv-linux/`.

Apple Silicon uses system clang and Ninja on PATH. Linux uses the locally installed Steam Runtime 3 sniper SDK Docker image with networking disabled. Its output is `build/dav1d/linux-x64/libdav1d.so.7`.

Packaging uses the cached Godot 4.7.1 .NET export templates and pinned Linux x86-64 builds of Mesen and dav1d. Before running `mise run package`, run `mise run dav1d -- linux-x64` or point `ARCADARY_LINUX_DAV1D` to the pinned library. Set `GODOT_EXPORT_TEMPLATES` or `ARCADARY_LINUX_MESEN` if either input is stored outside the Arcadary cache. The archive includes the executable, resource pack, .NET runtime, both native libraries and the decoder notices.

Deployment verifies the archive and checks both native libraries against `SHA256SUMS`. It checks their dependencies and startup on the target before updating `~/.local/opt/arcadary-upload/current/launch.sh`. Add that script to Steam as a non-Steam shortcut. The preview uses its own `arcadary-upload` directory under `XDG_DATA_HOME` or `~/.local/share`. Open Add Games and use the address displayed on the launcher from a browser on the same network. Turn on **Start automatically** there to start the listener on future launches. Opening the upload page can then bring up a pairing code while the Library is visible. **End session** stops the current listener until Add Games opens again or the launcher restarts with automatic start enabled.

The launcher has one 500 MB (500,000,000-byte) budget per app data directory for screenshots in `cache/media/` and playthrough chapters in `cache/videos/`. A cache hit refreshes the file's last-write time. After a download, the launcher evicts the least recently used files across both folders, keeping the new file and any open or prefetched chapters. Protected files can temporarily put the cache over budget.

Codex and Claude project configuration point to the existing `arcadary-corpus` workspace through the installed `ub` command. Use your existing Uberblick sign-in. The repository contains the workspace address and ID only.

Arcadary is licensed under GPL-3.0. See [LICENSE](../LICENSE).

See [Pull request review](review-workflow.md) for the interactive handoff and launcher setup.
