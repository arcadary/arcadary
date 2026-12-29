# Arcadary development

This checkout contains the initial C# core, headless tests, and the Godot .NET Library and Add games screens. See the [architecture decisions](decisions/).

## Layout

- [`core/`](../core/) owns SHA-1 identification, the libretro host, saves, resume state, configuration, and conditional service lookups, and playthrough decoding. Core tests run headlessly.
- [`client/`](../client/) owns the Godot project, screens, controller navigation, and shader. It calls the concrete `NesCore` façade and consumes engine-independent session and catalog types.
- [`tools/`](../tools/) holds local tooling. The Bench harness is a candidate for review and reuse.
- [`docs/`](./) holds decisions, [spike reuse notes](reference-reuse.md), and [wireframes](wireframes/).

The service is maintained in `arcadary/service`. The spike repository is a read-only reference.

## Local tasks

| Task | Behavior at bootstrap |
| --- | --- |
| `mise run check` | Validates the emulator lock, checks the shell scripts, and runs the headless core tests. |
| `mise run test:playthrough` | Runs the launcher on synthetic NES games and cached catalog/chapter fixtures. Set `ARCADARY_DAV1D` to dav1d 1.5.5. CI checks rendered pixels under Xvfb. Pass `-- --headless` to check decoding and texture delivery without pixel readback. |
| `mise run test` | Runs the headless C# core tests with `dotnet test`. CI runs them on Linux and on `windows-latest`. |
| `mise run dav1d -- macos-arm64\|linux-x64` | Fetches the pinned sources and builds the 8-bit dav1d shared library into `build/dav1d/<target>/`. |
| `mise run mesen -- macos-arm64\|linux-x64` | Fetches the pinned libretro/Mesen source commit and builds the core and a copy of its source into `build/mesen/<target>/`. |
| `mise run bsnes -- macos-arm64\|linux-x64` | Builds the pinned bsnes core and its corresponding source into `build/bsnes/<target>/`. |
| `mise run mupen64plus -- macos-arm64\|linux-x64` | Builds the pinned Nintendo 64 preview core into `build/mupen64plus/<target>/`. |
| `mise run swanstation -- macos-arm64\|linux-x64` | Builds the pinned PlayStation preview core into `build/swanstation/<target>/`. |
| `mise run vice` | Builds the Linux x86-64 VICE core from pinned source using the cached Steam Runtime SDK. |
| `mise run run` | Builds and starts the Godot client with isolated data under `build/run-data/`. Set `GODOT_BIN` to select an installed executable. On macOS it picks up `build/dav1d/macos-arm64/libdav1d.dylib` if present. Set `ARCADARY_DAV1D` to use a different build. |
| `mise run package` | Fetches missing inputs, builds missing cores and exports the Linux x86-64 package to `build/arcadary-linux-x64.tar.gz`. It always contains every supported emulator. There are no variants or flags. |
| `tools/package-windows.sh` | Builds the Windows x86-64 preview zip at `build/arcadary-windows-x64.zip` in an MSYS2 MINGW64 shell. Mesen and BlastEm are required; every other core (bsnes, SameBoy, Tia, ProSystem, VICE, PUAE, Mupen64Plus-Next, SwanStation) is added when it builds, and the log names any that did not. On GitHub Actions the job fails unless every core built. VICE embeds Commodore firmware. The **Windows preview** workflow runs it on `windows-latest` for every push to `main`, for pull requests that change the Windows packaging, and on demand, and uploads separate runtime and dependency source (`arcadary-windows-source.zip`) artifacts. Pushing a `v*` tag also publishes both ZIPs with their SHA-256 checksums as a GitHub pre-release. Windows core builds have no release SHA-256 pins yet. The zip ships every core, including the C64 firmware and the N64 and PS1 previews, as decided in [006](decisions/006-windows-preview-ships-every-core.md). |
| `mise run test:deploy` | Packages and runs the deploy's install and startup checks without SSH. Linux x86-64 runs them directly by default. Set `ARCADARY_DEPLOY_IMAGE` to test in a local Steam Runtime SDK image. Other hosts use a local SDK image by default. The script never pulls it. |
| `mise run deploy` | Builds the package and installs it over SSH. Set `ARCADARY_DEPLOY_TARGET` to the default `user@host` in your local environment, or use `mise run deploy -- user@host`. |

Set `ARCADARY_TEST_DAV1D` to a built library to enable the native playthrough tests. The WebM reader and managed Opus tests run on every test invocation.

The launcher shows only the catalog result for the device it runs on. The DMI vendor `Valve` and product `Fremont` identify a Steam Machine. On other hardware, `SteamDeck=1` identifies a Steam Deck. Other computers, including PCs with SteamOS, show no device results. Run with `SteamDeck=1` to see them during development. The Playthrough smoke test checks both a Steam Deck and another computer.

For the Nintendo 64 preview, build Mupen64Plus-Next and run `mise run run`. The macOS build uses system zlib and libpng. The Linux build uses the pinned Steam Runtime SDK and links to the system OpenGL library. Both builds use Angrylion for software frames and CXD4 for the signal processor. Set `ARCADARY_MUPEN64PLUS` to select the built core explicitly and `ARCADARY_TEST_MUPEN64PLUS` to run the synthetic cartridge test. The build directory contains the pinned source archive and provenance.

The preview accepts `.z64`, `.v64` and `.n64` cartridges up to 64 MiB. It preserves the exact installed bytes and uses the big-endian `.z64` checksum for catalog matching. The pause menu's Controls page shows the bindings. The preview supports up to two controllers and manual resume states. Nintendo 64 playthrough input recordings are outside this preview.

Add Games also accepts ZIP archives containing one supported cartridge, Commodore 64 file or Amiga ADF. Arcadary validates the entry's size and CRC. With **Auto-compress ROMs** off, Arcadary retains the uploaded representation. With it on, Arcadary compares the loose image, any uploaded ZIP, and a Zstandard level 9 frame using 4 KiB allocation units. It writes the frame as `<sha1>.<system-extension>.zst` when it saves at least one block against the best existing representation.

The launcher uses the device's `libzstd.so.1` on SteamOS and the installed `libzstd.1.dylib` on a development Mac. On a host without the library, loose and ZIP cartridges remain available and the launcher reports when Zstandard is required. The cartridge bytes supply the library and catalog checksums, including the usual header and byte-order rules. A core that requires a real path gets a private temporary ROM in the app data cache that is removed when the session closes.

Turning on **Auto-compress ROMs** in Disk usage also starts a pass over existing cartridges when the launcher is idle. Input and gameplay pause the pass. It checkpoints after each cartridge and continues after restart. Arcadary verifies each replacement before removing the source, preserving its title, date added and checksum-keyed progress. Disk usage reports the stored file sizes and estimates the space recovered by the pass in 4 KiB blocks. Turning the switch off stops automatic compression, and previously compressed cartridges remain playable.

Choose **Compress existing games** or press Y in Disk usage to run a one-time pass using the same conversion. This preserves the automatic compression preference.

Gameplay speed depends on the game and device because the Nintendo 64 preview uses software rendering. The GPL-2.0 core and the GPL-3.0 launcher need a licensing review before public distribution together.

### Arcade with MAME

Build MAME 0.289's arcade subtarget with
`mise run mame -- linux-x64 <source-archive>` or
`mise run mame -- macos-arm64 <source-archive>`. The script checks the archive
against `emulator-cores.json`. Linux uses the pinned Steam Runtime SDK and
its GCC 14 toolchain. `mise run run` discovers the local build. An installed
launcher loads the `arcade_libretro.so` next to the executable, or the core in
`ARCADARY_MAME`. The Linux package builds the core when it is missing and
includes it with its source, licence and build script. A build takes about an hour.
Two separate Linux builds of the pinned archive gave the same `release_sha256`.
If a rebuild differs, test the core with an arcade game before updating the pin.
To reuse it across worktrees, copy `build/mame/linux-x64/` to the same path
under `${ARCADARY_CACHE:-$HOME/.cache/arcadary}`.

In the paired Add Games page, drop arcade ZIPs alongside other games. Each ZIP is
checked in this order, and the first match decides:

1. Recognized Kickstart ROMs are installed as firmware, and so are shared arcade chips.
2. One supported game file is added to its own system.
3. A set in the offline chip index, or an exact catalog match, is added as Arcade.
4. Anything else is refused.

File names and suffixes do not make a ZIP an arcade game. Use one self-contained
set per ZIP. The parent of a merged ZIP works when all its required ROMs are in
that ZIP. The launcher imports the archive intact and indexes it by its full
SHA-1. It uses the service's exact-release shortname when catalog lookup is
enabled and falls back to a ZIP named for the MAME set for offline launch.
The shortname persists with the local copy. To correct a wrong one, add the same
ZIP again under the right name. A catalog shortname always wins. Select inserts a
coin, and a tap of Start starts the game. Holding Start opens the launcher menu.
Start on the first controller starts one player, and Start on the second
controller starts two. A release whose players take turns on the first controller
can set `two_player_start: select_start`: hold Select and tap Start for two
players. Button assignments of an Arcade release apply to both controllers.

Some games need chips that MAME keeps in separate ZIPs: device ROMs such as
`namco51.zip` for Galaga, and BIOS files such as `neogeo.zip`. Add those ZIPs once.
The launcher recognizes each chip by its SHA-1, stores it in the MAME save directory
and puts it beside every game that needs it. It also keeps shared chips it finds in a
game's own ZIP. Without them, the game does not start and the launcher names the ZIPs
to add. Only the default BIOS version is used.

For sets where MAME lists both a paddle and a pedal, steer with the left
stick, accelerate with RT and brake with LT. On a keyboard use Left and Right,
T for gas and R for brake. A release can reassign either trigger to a button.
The temporary MAME configuration removes the extra pedal bindings on buttons
1 and 2, so those buttons remain available for the cabinet controls. In Crazy
Taxi they select Drive and Reverse. The generated list in `arcade-driving.txt`
describes inputs only. It includes sets that cannot boot in the preview.

Split sets that need their parent's ZIP, CHDs and other specialized
cabinet inputs are outside this preview. MAME's session data is temporary.
Resume and Play from Here are unavailable for Arcade in this preview.

### Mega Drive with BlastEm

Add a Mega Drive or Genesis cartridge as `.md`, `.gen`, `.smd`, or a `.bin` with a SEGA header. A ZIP can contain one of these files. The launcher retains the original byte stream and hashes the deinterleaved SMD payload for catalog lookup. Cartridges work offline and require no BIOS.

BlastEm is bundled in Linux and Windows packages with its corresponding source. For local development, set `ARCADARY_BLASTEM` to the native libretro library. Run `mise run blastem -- macos-arm64` to build the pinned source for local development. `mise run run` finds the resulting library automatically. Set `ARCADARY_TEST_BLASTEM` to the same library to run the synthetic cartridge playback and resume tests.

### Amiga with PUAE

For the Amiga preview, build the pinned PUAE commit with
`mise run puae -- macos-arm64 /path/to/libretro-uae` or
`mise run puae -- linux-x64 /path/to/libretro-uae`. Use a local checkout at
the commit in [the core lock](../core/src/data/emulator-cores.json). The Linux
build uses the locally installed Steam Runtime SDK image named in that lock.
The task writes the core, corresponding source and checksums to
`build/puae/<target>/`. The development launcher finds the local build
automatically. Set `ARCADARY_PUAE` to select a core explicitly. The Linux
package includes the build and its corresponding source. Packaging builds the
pinned source when it is missing, using the locally installed SDK.

The build applies `tools/patches/puae-exact-savestates.patch`, so a savestate
loads back exactly as continuous play goes on, and builds at the commit's time
(`SOURCE_DATE_EPOCH`), so the Linux binary reproduces its pinned checksum. The
patch adds the core option `puae_savestate_capture`: with it on, PUAE captures
the machine where a restore resumes, in the frame it runs, and
`retro_serialize` returns that capture. It slows emulation, so the launcher
turns it on only for the frame a savepoint saves and pins the cycle-exact CPU
(`puae_cpu_compatibility=exact`) it needs. The input of the captured frame is
not part of the state: run one frame with it before `retro_unserialize`. Disk
contents are not part of it either: `retro_serialize` flushes the drives' disk
files, so the frontend can copy them with the state. States without the patch's
trailer still load as before; Play from here refuses to create one. Set `ARCADARY_TEST_PUAE` and
`ARCADARY_TEST_KICKSTART13` to run the real-core tests, which need Linux
x86-64.

Upload unencrypted Kickstart ROMs through the paired Add Games page as raw files
(`.rom`, `.bin`, or a model-specific filename), a GZip containing one ROM,
or a ZIP containing one or more ROMs. Use separate ZIPs for firmware and games.
The launcher identifies each ROM by its full-image SHA-1 against the pinned
PUAE firmware table and stores it privately in `saves/puae/system` under its
canonical name. This covers the major revisions from Kickstart 1.x through 3.2.2
and selected CDTV and CD32 ROMs. For `mise run run`, the launcher data directory
is `build/run-data`. Add each standard 880 KiB `.adf` separately through Add Games.
The whole floppy image supplies the catalog checksum.

With catalog consent enabled, the launcher uses `kickstart` from the exact Amiga
release in its cached game data. The values are the service's, one PAL profile
each:

| `kickstart` | PUAE model | ROM in `saves/puae/system/` |
|---|---|---|
| `a500-1.3` | `A500` | `kick34005.A500` (Kickstart 1.3 rev 34.005) |
| `a500plus-2.04` | `A500PLUS` | `kick37175.A500` (Kickstart 2.04 rev 37.175) |
| `a1200-3.1` | `A1200OG` | `kick40068.A1200` (Kickstart 3.1 rev 40.068) |

The A500 profile is the offline default and also supports legacy cached releases
with an omitted or null `kickstart`. An unrecognized requirement prompts the
player to update the launcher. If the ROM is missing or invalid, the launcher
names the required ROM and directs the player to Add games. The launcher checks
the local copy by SHA-1 at launch. Manual installation at that path also works.
The boot tests read `ARCADARY_TEST_PUAE`, `ARCADARY_TEST_KICKSTART13`,
`ARCADARY_TEST_KICKSTART204_A500PLUS` and `ARCADARY_TEST_KICKSTART31_A1200`. Firmware and its inventory stay on the device.

For a cataloged multi-disk release, `disk_count` is 2–20 and every file has a
one-based `disk_number`. Disk 1 boots the game. A release can list compatible
secondary disks in `shared_disks`. Each entry names a `sha1` and the matching
`disk_number` on another Amiga release of the same game. An installed copy
belonging to this release takes priority. If that slot is empty, the launcher
can use a listed shared disk. Writes to a shared disk are kept for each boot disk
copy, so choosing another copy of disk 1 starts with a fresh shared disk. The
original disk images stay unchanged.

On Releases, press D-pad Right on an installed row to open **Manage release**.
Choose **Manage disks** for a multi-disk set to see missing disks and select
copies. **Remove release** asks for confirmation, then removes only that
release's installed files. It keeps saved progress and media needed by other
installed releases. The separate **Remove from library** command on Game Info
removes the whole game and its progress.

For games tested with additional drives, set `amiga_drive_count` to the smaller
of the disk count and four. PUAE automatically mounts those disks starting at
DF0. Leave the field absent for a single drive. For example, the December 1994
Sensible World of Soccer PDX set uses two disks and two drives with A500 PAL
and Kickstart 1.3. When swaps are needed, L1 and R1 cycle disks in DF0. Hold
Start and choose Change disk to select one directly. Disks mounted in DF1–DF3
stay in place. A recording of such a set changes disks the same way: the
replay turns each new L1 or R1 press into the disk change before that frame
runs and does not pass the button to PUAE. Without catalog consent or a known set, ADFs launch individually.

The launcher keeps in-game disk writes in app data. Press the right stick to open
or close the virtual keyboard. Launcher snapshots require a separate restore check
before enablement.
Set `ARCADARY_TEST_PUAE` and `ARCADARY_TEST_KICKSTART13` to run the native test
that writes an emulated sector and checks it after reopening the disk.

### Dreamcast with Flycast

The Dreamcast preview uses Flycast with OpenGL. Add Games accepts self-contained
CHD v5 discs with GD-ROM metadata. Convert a player-supplied GDI using
`chdman createcd -i "Game.gdi" -o "Game.chd"` and upload the resulting CHD.
The left stick and independent LT and RT reach the emulated controller.

Build with `mise run flycast -- macos-arm64` or `mise run flycast -- linux-x64`.
The macOS build uses CMake and Xcode command line tools. Linux uses the
digest-pinned Steam Runtime SDK container. The Windows package uses CMake
and Ninja in MSYS2 MINGW64. Each build records the upstream and submodule
revisions and exports their corresponding source. Set `ARCADARY_FLYCAST`
to point to a local core explicitly. Run `ARCADARY_TEST_OPENGL=1 mise run check`
to include the real offscreen OpenGL framebuffer test.

Flycast can boot using its built-in replacement BIOS. Optional player-provided
Dreamcast firmware goes under `saves/flycast/system/dc` in the launcher data.
Flycast manages game-specific VMU files inside the launcher data. Arcadary
checks the core binary checksum before restoring a resume snapshot.

Set `ARCADARY_TEST_FLYCAST` to the native library and `ARCADARY_TEST_DREAMCAST_CHD`
to a playable local disc to test video, audio and resume with `mise run check`.

The Flycast source archive contains generated BIOS and printer glyph tables
and their generators. It does not contain all original editable font inputs.
Before distributing a Flycast binary publicly, verify the input revisions
used for the generated tables and include their corresponding font sources
where the licences require them. The generators identify Neep, JISKan, Sony
12x24rk, Terminus and GNU Unifont 15.0.01. The package includes the Sony and
Terminus notices.

- [Neep source package and copyright](https://sources.debian.org/copyright/license/xfonts-jmk/3.0-23/)
- [Sony and JIS font source archives](https://xorg.freedesktop.org/archive/individual/font/)
- [Terminus upstream source and licence](https://terminus-font.sourceforge.net/)
- [GNU Unifont 15.0.01 release and corresponding source](https://unifoundry.com/pub/unifont/unifont-15.0.01/)

### PlayStation with SwanStation

The PlayStation preview uses SwanStation with software rendering. `mise run run` picks up the local build automatically. Set `ARCADARY_SWANSTATION` to use a different local core library. SwanStation includes an OpenBIOS fallback. An optional BIOS supplied by the player goes under the launcher data directory at `saves/swanstation/system`.

The build fetches the SwanStation commit from the emulator lock with git, checks the commit ID and keeps the source archive in the Arcadary cache. The Linux build uses the same pinned Steam Runtime SDK as the other cores and pulls it if it is not installed.

```sh
mise run swanstation -- macos-arm64
mise run run
```

`mise run package`, `mise run test:deploy` and `mise run deploy` all produce `build/arcadary-linux-x64.tar.gz` with every emulator the launcher supports. A new core belongs in the package from its first release. The [Linux package workflow](../.github/workflows/linux-package.yml) runs weekly and on demand. It builds the full package and checks installation and startup in the pinned Steam Runtime SDK. The installer checks that every core library is present and loads before activating the release. After activation it removes obsolete release bundles without keeping a rollback copy. Older builds still running are kept until a later deployment. Game data lives outside the installation directory.

Packaging builds VICE in `build/vice/linux-x64/` automatically when missing and reuses a matching build. A checksum mismatch stops packaging. Use `mise run vice` to rebuild explicitly. The recipe uses the digest-pinned Steam Runtime SDK already present in Docker, adds the two exports required for deterministic replay, and checks the output against the release SHA-256. Pass an existing source archive with `mise run vice -- /path/to/vice-source.tar.gz`. To package an existing build from another worktree, set `ARCADARY_VICE_LINUX_CORE` and `ARCADARY_VICE_SOURCE` to the binary and source archive. The package includes corresponding source and the recipe. This VICE build contains embedded Commodore firmware.

Mupen64Plus-Next and SwanStation include corresponding source, build provenance and licence notices. Building either from scratch needs Docker. To reuse builds across worktrees, copy the complete `build/mupen64plus/linux-x64/` and `build/swanstation/linux-x64/` directories into the matching paths under `${ARCADARY_CACHE:-$HOME/.cache/arcadary}`.

Public distribution of SwanStation requires verifying the corresponding OpenBIOS source and third-party notices for the pinned build.

Set `ARCADARY_TEST_SWANSTATION` to the matching library to run the synthetic disc test.

Add Games accepts one self-contained PlayStation CD in CHD v5 format per file, up to 1 GiB. CHD can contain the CD's audio and data tracks together. Separate CUE/BIN file sets, external subchannel patches and switching discs through M3U playlists need a later import and playback flow. Arcadary retains the CHD bytes and looks up the SHA-1 of the whole file. Curators register another CHD encoding of the same disc as an equivalent checksum after verification. Save RAM holds a memory card for each installed CHD. The preview supports up to two controllers and manual resume states.

Set `ARCADARY_TEST_TIA` and `ARCADARY_TEST_PROSYSTEM` to the pinned native cores to run the synthetic Atari 2600 and Atari 7800 playback tests. On an arm64 Mac, `mise run run` uses the cached dylibs when present. Set `ARCADARY_TIA` or `ARCADARY_PROSYSTEM` to select a local build for development.

ProSystem runs without an Atari BIOS. An optional local BIOS goes in `saves/prosystem/system` under the launcher data directory, as `7800 BIOS (U).rom` for NTSC or `7800 BIOS (E).rom` for PAL.

The Linux package checks and includes the ProSystem binary, its licence notices, and the corresponding source with build files. Set `ARCADARY_LINUX_PROSYSTEM` and `ARCADARY_PROSYSTEM_SOURCE` to point packaging at local copies of the pinned artifacts.

The package also checks the Tia core and corresponding source. The source archive includes the build files and excludes the simulation oracle under `tests/oracle/csim` and the prebuilt unit test fixture at `tests/unit/roms/6502_functional_test.bin`. Set `ARCADARY_LINUX_TIA` and `ARCADARY_TIA_SOURCE` to use local copies of the pinned artifacts.

```sh
mise run dav1d -- macos-arm64
ARCADARY_TEST_DAV1D="$PWD/build/dav1d/macos-arm64/libdav1d.dylib" mise run test
```

`tools/fetch.sh` uses the emulator lock for core downloads and `tools/downloads.tsv` for other pinned dependencies. It stores verified inputs in `${ARCADARY_CACHE:-$HOME/.cache/arcadary}`. Pass `--offline` to check a cached item without downloading it.

`tools/dav1d.sh` builds from the dav1d 1.5.5 source and Meson. Apple Silicon uses system clang and Ninja on PATH. The Linux build also uses NASM and pulls the digest-pinned Steam Runtime 3 sniper SDK Docker image if it is not installed. The build itself runs with networking disabled. Its output is `build/dav1d/linux-x64/libdav1d.so.7`.

`tools/mesen.sh` fetches the single Mesen commit from the emulator lock with git, checks the commit ID and keeps its source archive in the Arcadary cache. Linux builds run in the same sniper image as dav1d with networking disabled, link the C++ runtime statically and must not need more than GLIBC 2.31. Apple Silicon uses system clang. The output is `build/mesen/<target>/mesen_libretro.so` or `.dylib`, the source archive and `provenance.txt`. Run the native Mesen tests against a local build with `ARCADARY_TEST_MESEN="$PWD/build/mesen/macos-arm64/mesen_libretro.dylib" mise run test`.

The bsnes build uses the same Linux SDK and GLIBC limit. It applies `tools/patches/bsnes-exact-savestates.patch` on both targets: a state is taken with every processor at a clean point without moving the running game, so loading it continues exactly as continuous play does. bsnes may read the controller while it saves: present the next frame's input during `retro_serialize`. On Apple Silicon, build with `mise run bsnes -- macos-arm64` before `mise run run`. Set `ARCADARY_BSNES` to select another local core and `ARCADARY_TEST_BSNES` to run the synthetic SNES gameplay tests against it. The launcher keeps the original cartridge bytes and uses the ROM SHA-1 without any 512-byte copier header for catalog matching.

Game Boy and Game Boy Color use the SameBoy libretro core in DMG and CGB mode respectively. Add Games accepts `.gb` and `.gbc` cartridges and single-cartridge ZIPs. Dual-mode cartridges follow their extension. Color-only cartridges use CGB mode even if named `.gb`. The library groups both systems under Game Boy and the catalog identifies them as `gb` and `gbc`.

The Linux package includes the core built from the locked SameBoy and RGBDS source revisions using the pinned Steam Runtime SDK. Run `mise run sameboy -- linux-x64` to build it separately. The package checks the resulting binary against the approved release hash. On macOS, supply a manually built SameBoy core with `ARCADARY_SAMEBOY`. Set `ARCADARY_TEST_SAMEBOY` to exercise native gameplay, battery RAM, and resume with synthetic cartridges.

Packaging uses the Godot 4.7.1 .NET export templates, the pinned Mesen and bsnes source builds and pinned Linux x86-64 builds of Tia, ProSystem and dav1d. `mise run package` fetches what is missing and builds Mesen and dav1d when `build/mesen/linux-x64/` or `build/dav1d/linux-x64/` lacks them. Packaging refuses a Mesen core or source archive whose SHA-256 differs from its entry in `provenance.txt`, rebuilding it first. Set `GODOT_EXPORT_TEMPLATES` or `ARCADARY_LINUX_DAV1D` to use a local copy instead. The Tia and ProSystem URLs point at libretro nightly builds. A fresh fetch fails unless the downloaded binary matches the locked checksum. Keep a copy of the exact artifacts in the Arcadary cache. The archive includes the executable, resource pack, .NET runtime, native libraries and their notices, and the Mesen source with `tools/mesen.sh` and the build's `provenance.txt` in `source/`.

The package builds bsnes from its locked commit when needed. It includes the verified core, license notices, source archive, build script and provenance. The source archive omits the upstream Game Boy CI cartridge fixtures and the unused standalone IPL file. The libretro build includes the IPL bytes embedded by upstream.

Deployment verifies the archive and checks the native libraries and corresponding source bundles against `SHA256SUMS`. It checks library dependencies and startup on the target before updating `~/.local/opt/arcadary-upload/current/launch.sh`. Add that script to Steam as a non-Steam shortcut. The preview uses its own `arcadary-upload` directory under `XDG_DATA_HOME` or `~/.local/share`. Open Add Games and use the address displayed on the launcher from a browser on the same network. Turn on **Start automatically** there to start the listener on future launches. Opening the upload page can then bring up a pairing code while the Library is visible. **End session** stops the current listener until Add Games opens again or the launcher restarts with automatic start enabled.

For crash diagnosis, read `launches.jsonl` in the launcher's app data directory. Each line records a UTC timestamp, game title, system, installed file SHA-1 and action when the player chooses Play or Play from here. The launcher flushes the entry before starting the game or preparing its savepoint. Repeated attempts each get a line. At 256 KiB the log rolls over to `launches.jsonl.1`, which retains the previous log.

The video tab shows **Sample Play** when the catalog marks the selected video with `is_sample: true`. Samples play on tab entry and are watch-only. The chapter list is shown even when a sample has a single chapter. Full runs and older catalogs use **Playthrough**.

The launcher has one 500 MB (500,000,000-byte) budget per app data directory for screenshots in `cache/media/` and playthrough chapters in `cache/videos/`. It retains downloaded title screenshots and selected covers from cached game documents, including across restarts. Other screenshots and chapters are downloaded on demand and rotate by least recent use across both folders. The requested file and open or prefetched chapters are protected until released. The cache can exceed its budget while files are protected or if retained artwork alone exceeds it. Playthrough inputs in `cache/recordings/` stay outside the media budget.

### Emulator version pins

[emulator-cores.json](../core/src/data/emulator-cores.json) locks the native cores.
A source pin lists the upstream repository, exact commit and build targets. A
prebuilt pin lists the exact binary checksums by target and the corresponding
source archive checksum. The Launcher licence screen reads optional display
versions from the same file. These labels do not establish binary identity.
Explicit development overrides still work.

Source builds for Steam Linux x64 share the digest-pinned Steam Runtime SDK
under `toolchains`. The top-level `mise.toml` pins .NET and Godot separately.
For a macOS development build, keep the generated provenance and record
`xcode-select -p` and `xcrun clang --version`; macOS uses the installed tools.
Mac builds are development-only today. A new release target would need
explicit approved binary hashes for that target.

Add a new core to `cores` with `kind: source` or `kind: prebuilt`. For a source
build, keep compiler options and patches in its build script. Read its Git
revision, source archive stem and toolchain with
`python3 tools/core-pins.py build <core> <target>`. Pin any additional Git
build tools independently in that core's `build_tools` with their full commit and
applicable targets. A recipe reads one with
`python3 tools/core-pins.py build-tool <core> <tool> <target>`.
For prebuilt binaries, use `python3 tools/core-pins.py binary <core> <target>`
to get the cache path and SHA-256. `tools/fetch.sh --offline` checks those cached
bytes without downloading. A core entry alone does not enable or ship that core.

Run `bash tools/package-linux.sh --check-cores` to validate the pins and the
targets used by the current package and development recipes, without building
or downloading. This is part of `mise run check`. A package compares each native
core against its approved release SHA-256 independently of local build provenance.
For source builds, record that approved value under `release_sha256` for the
release target. The prebuilt binary checksum is already its approved value.
Package generation checks the staged binaries again and ships the lock and
artifact identities in `source/` and `SHA256SUMS`.

For an update, change the relevant source, toolchain or artifact pin in a
candidate checkout and build locally. Review the corresponding source and
licence notices. Qualify the exact candidate Launcher assembly and binary
against the sealed recordings, including save/resume and the Play from here
handoff where supported. Retain the package checksums and test results together.
Once the binary is approved, enter its SHA-256 explicitly before packaging.
Builds never rewrite approved hashes automatically.

### Ranked platform data

The All-Time Best picker offers systems whose emulator cores Arcadary supports
and can find in the local installation. All systems still includes every rank.
The row chips use the bundled ranking, catalog releases, and local copies.
Refresh the supplemental snapshot alongside the ranking. Export the following
JSON with a read-only Rails runner in the catalog service, or assemble the same
two fields from the live MCP create_release system enum and every page of search_releases.

```ruby
puts JSON.generate(systems: Release::SYSTEMS, releases: Release.joins(:game).distinct.pluck("games.public_id", :system))
```

Run `python3 tools/generate-ranked-catalog-systems.py catalog.json` in the
launcher checkout after generating the master ranking. This records the full
system vocabulary from the export and just the additional ranked game/system
pairs. Local copies supply ownership separately. Platform names for published
IDs outside the registry are in `AllTimeBest.Label`.

Codex and Claude project configuration point to the existing `arcadary-corpus` workspace through the installed `ub` command. Use your existing Uberblick sign-in. The repository contains the workspace address and ID only.

Arcadary is licensed under GPL-3.0. See [LICENSE](../LICENSE).

See [Pull request review](review-workflow.md) for the interactive handoff and launcher setup.


For private C64 development, set `ARCADARY_VICE` to the local VICE x64sc 3.10 1aee376 library and run `mise run run`. The launcher accepts standard 8 KB and 16 KB CRT and Zaxxon cartridges, 35-track D64 disks, G64 and version 1 NIB disks, T64 containers with a bootable first program, and C64 Datasette TAP images. It uses a private working copy for disk writes and emulates the 1541 drive when a disk is played, unless the release's `true_drive_emulation` setting is `disabled`, for a disk whose loader only runs without it. Replay disks are always write-protected. Recording replay enables 1541 emulation only when the recording specifies `vice_drive_true_emulation` as `enabled`. The current catalog setting does not override the recording. Press the right stick for the C64 keyboard, and hold Start for the launcher menu. Set `ARCADARY_TEST_VICE` to exercise the core in headless tests.

A release's `<button>_action` settings decide what each button of the first controller sends. The buttons are `a`, `b`, `x`, `y` by face label, `start`, `select`, `up`, `down`, `left`, `right`, `l`, `r`, `l2`, `r2`, `l3` and `r3`. Every button can send every input of its system, also when the original controller had no such button, and `none` switches it off. `GamepadBindings` lists the inputs of the consoles. An assignment replaces the button's usual input and wins over a SNES or Nintendo 64 controller profile. Amiga and C64 actions are keys, mouse buttons and joystick inputs that the core maps itself (`AmigaBindings`, `C64Bindings`). Start always reaches the game as a tap, because holding it opens the launcher menu.

A C64 release's `start_key` and `select_key` tap Space, Return or F1 to F8 when Start or Select is tapped; a replay taps the key when the recorded button is released, as the playthrough tools do. A release's `<button>_action` settings (`a`, `b`, `x`, `y` by face label, `start`, `select`, the d-pad, `l`, `r`, `l2`, `r2`, `l3`, `r3`) set the matching `vice_mapper_*` core option in live play, and a recording's stored actions set them in its replay. `C64Bindings` names each C64 key by the host key that VICE's default positional keymap (`retrodep/arch_keymap.c`, x64sc section) places on it: for example `run_stop` is Escape, `commodore` Left Ctrl, `ctrl` Tab, `restore` Page Up, `pound` Insert, `up_arrow` Delete, `left_arrow` backquote, `@` and `*` the bracket keys, `+` and `-` the minus and equals keys, `:` `;` `=` the semicolon, quote and backslash keys. Only configured buttons are forwarded beyond the default fire, d-pad and right stick. Start keeps its tap-only role, holding Start still opens the launcher menu, and the right-stick keyboard hint disappears when `r3_action` reassigns it. A recording carries its own settings in `selectKey` and `buttonActions`.

Arcadary keeps the original NIB bytes for identification. On first play, VICE converts the NIB to a private G64 disk. Arcadary uses that disk for writes and resume states under the original NIB checksum.

Arcadary checks the working disk for changes every five seconds and saves the bytes VICE has written. When it cannot save during shutdown, it retains the working image under `cache/sessions` for recovery.

Per-title gamepad bindings and stick action labels come from the matched catalog release.
Nintendo 64 uses the same cached controller profile for gameplay and Controls. For the first
pad the launcher can reverse physical right Y and exchange the horizontal or vertical axes
before it adds native keyboard input. Catalog rules can read a masked byte in N64 system RAM
to follow a game's own active controls. The launcher neither stores a player layout preference
nor writes emulated memory to select a control mode. Native-input replays bypass physical routing.

### Offline arcade identification

Run `python3 tools/arcade-index.py /path/to/mame0289lx.zip` with the official
[MAME 0.289 list XML](https://github.com/mamedev/mame/releases/tag/mame0289).
Update the generator, archive checksum, notice and embedded index together
when changing MAME. The driving list includes selectable BIOS sets because
the catalog can identify them. The chip index covers coin-operated machines without disks or
selectable BIOS sets. It maps a digest of sorted unique required chip hashes
to a driver. Only root files identify the parent of a merged set. Ambiguous
signatures yield no automatic driver, so the ZIP has to be named after its MAME
set unless the catalog knows it. A catalog match takes precedence. Sets with
selectable BIOS versions and sets from other MAME versions need a catalog match.
Identification alone does not establish that a driver is built or playable.
The same run writes `arcade-parts.gz`, which lists the shared chips each driver needs.
