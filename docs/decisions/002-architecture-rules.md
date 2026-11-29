# Architecture rules

Decided 2026-11-29. Ben asked for rules that keep the architecture clean, derived from the spike (`bk-one/arcadary`). The rules are in [AGENTS.md](../../AGENTS.md#architecture); this page gives the evidence behind them.

## What went wrong in the spike

- Godot types never left the client, but logic did move into it. Screens read save files (`GameScreen.cs:701`), ran uploads with `Task.Run` (`PlayScreen.cs:648`) and started the network server (`Main.cs`). Six client files that ran without Godot were compile-linked into the client tests.
- Libraries reached sideways. The engine referenced the catalog only to choose a Mega Drive TV standard, and `PageCheck` compile-linked files from two other projects.
- Files grew without a limit: `LibretroSession.cs` reached 1,772 lines, and seven more files passed 800.
- Issue #16 cut the suite from 220 tests to about 150. Ten days later it held 417 tests, about half the size of the source, because the rule existed only in a review prompt. Godot key-replay scripts made `check` slow, and their timeouts blocked at least eight deploys (#274).
- Scope crept beyond "NES, add games, play". Artwork lookup was built and then removed (#397), along with C64, replays and video, statistics and public-repository tooling. PR #77 changed 2 files and still took 45 comments over six round-limit stops; #112 redefined a blocking finding as a result.
- The instructions reached about 60 KB, mostly per-core notes and decision history.

## What worked and was kept

- `[UnmanagedCallersOnly]` static callbacks, one active session per process, thread-checked core calls, host-owned strings freed after deinit, and save writes made of temp, fsync and rename, off the frame thread.
- Headless tests against a small test core rather than Godot or real cores.
- `TimeProvider` and `HttpMessageHandler` passed in where tests needed them.

## Gap carried as a rule

The spike's client never handled SIGTERM, so a quit from Steam could lose the resume state. The rules require every quit path to write it.
