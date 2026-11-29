# Arcadary working rules

- Ask “Needed for NES v1?” before proposing or implementing a feature. Target Steam Machine and Steam Deck. The Mac Studio is for development.
- Use C#. `core/` is a plain .NET class library, built and tested headlessly. It owns SHA-1 identification, the in-process Mesen libretro host, saves, resume state, configuration, and service lookups. `client/` is a Godot .NET project that references the core through one narrow interface and owns screens, controller navigation, and the shader. Godot dependencies stay in `client/`.
- Keep the service in `arcadary/service`. Look up by checksum after the player opts in. Cache the representation with its ETag, send `If-None-Match` when revalidating, and reuse the cached representation on HTTP 304. Keep local play available offline.
- Add games over the local network from a laptop or phone. Players supply their own game files. Write imported copies only to the app-owned library folder and leave the originals untouched. Keep saves, resume state, config, and caches in separate app data. Use isolated app data for development and tests. Keep game files, saves, core binaries, and credentials out of git.
- Arcadary is GPL-3.0 and loads Mesen in-process. Keep the Steamworks SDK out of v1, including separate helpers. Review notices and corresponding source for the selected core build before distribution.
- Keep the spike repository read-only. Review the libretro glue, NES checksum logic, and Bench harness before selectively porting code. Record what came over. Confirm approval before downloading artifacts for this repository.
- Use a worktree for repository changes. Before committing a PR, do a simplification pass and remove code or tests that do not serve NES v1. Ask before downloads, changes to system settings, or device deployment. Wait for maintainer approval before pushing, opening PRs, filing issues, or creating remote resources.
- Use `arcadary-corpus` for agent memory. Before starting work or looking up a memory, call `get_memories` with your agent name and repository `arcadary/arcadary`, then open the useful entries with `get_doc`. Store reusable operational lessons as `kind: memory` in the corpus, with agent scope only when the lesson is agent-specific. Keep working rules here and architecture decisions in `docs/decisions/`.
- Keep `README.md` short and player-facing. Put developer setup, tool commands, and architecture details in `docs/`.

## Architecture

Reasons and evidence: [docs/decisions/002-architecture-rules.md](docs/decisions/002-architecture-rules.md). `tools/check-architecture.sh` (part of `mise run check`) enforces the rules marked (checked).

- Dependencies point one way: `client/` → `core/`. `core/` references only the BCL and approved packages, never a project that knows Godot. Godot (`GodotSharp`, `using Godot`) appears only in `client/` (checked).
- The client calls the core through one small public surface (`NesCore`, `NesSession` and plain records). Everything else in `core/` is `internal`.
- The client holds no logic: no file, network, clock or `Task.Run` calls. If a screen needs a fact, such as "saved 3 min ago", the core provides it. Client code that runs without Godot belongs in `core/`.
- The core gets its clock, paths and HTTP from its caller (`TimeProvider`, directories, `HttpMessageHandler`). The only mutable static is the one active libretro session.
- No `<Compile Include="../…">` links between projects (checked). A `.cs` file stays under 400 lines; at 600 the check fails (checked). Split by responsibility.

### libretro host
- Native interop (`NativeLibrary`, `delegate* unmanaged`, `UnmanagedCallersOnly`, `Marshal`) stays in `core/src/Libretro.cs` and `core/src/NesSession.cs` (checked).
- Callbacks are `[UnmanagedCallersOnly]` statics with no exception escaping into native code. No delegates or `GCHandle` for callbacks.
- One core per process. Every core call and `Dispose` run on the thread that started the session. Background work, such as writing a save, gets a copy and never touches the core.
- Order: `retro_set_environment`, `retro_init`, then the video, audio and input callbacks, then load. Stop: resume state, save RAM, unload, deinit, free the library, then free the memory handed to the core.
- Memory given to the core lives until after `retro_deinit`. Data from the core is copied inside the callback, with size caps.
- Unknown environment commands and options return false. Refuse the log interface. Answer `GET_TARGET_SAMPLE_RATE`, but resample from the AV info.
- Files are written temp, fsync, rename. Quitting writes the resume state on every path, including SIGTERM and SIGINT from Steam (`PosixSignalRegistration`, handed to the main thread).
- A core-specific workaround lives next to its code with a one-line reason and a test. It is not added here.

### Tests
- Every test names the bug or risk it guards: a lost save, a crash, a wrong identification, a broken 304 reuse. No tests of constants, getters, wording or log text. Near-identical cases go into one `[Theory]` of 2–3 rows that take different paths.
- A bug fix comes with one regression test of the failing case.
- The main suite is headless, with synthetic files. Keep real cores, the network, sleeps and wall-clock time out of the default run (no `Thread.Sleep` or timed `Task.Delay` in tests: checked). Mesen tests carry `[Trait("Category", "RealCore")]`.
- Godot runs once in `check`: one smoke test that boots, shows the library, starts a game and quits. No key-replay or screenshot scripts in `check`; layout is checked by hand.
- Run `mise run check` before handing off a change. `dotnet test` stays under 15 s and `check` under 60 s.

### Scope and changes
- Not in v1: other systems, replays or video recording, play statistics, artwork other than the service's, public-repository tooling, Steamworks.
- A PR stays under about 400 added lines and 15 files, generated files excluded. Split larger work into parts that each work on their own. A spike answers one question on one page and is not merged as a feature.
- A blocking review finding works on `main` and breaks with the PR in realistic use. After two review rounds on variants of one problem, fix the cause in the interactive session: remove the code that creates the edge case rather than adding a guard.
- This file holds rules, one line each, with `AGENTS.md` and `CLAUDE.md` at 80 lines together at most (checked). History and reasons go in `docs/decisions/`. A rule change replaces a line; it does not add a paragraph.
