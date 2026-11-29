# Spike reference

Read-only reference `bk-one/arcadary` at `f63513912e075a3aa797e409ee5f002e9837b586` in `../arcadary-spike`.

- Adapted `.github/workflows/ci.yml` using its pinned actions and read-only checkout, and reused the workspace connection from `.uberblick.json`, `.mcp.json`, and the tracked `.codex/config.toml`.
- Review `src/Engine/Libretro/` and the relevant `tests/Engine.Tests/LibretroSessionTests.cs` scenarios before porting the host. Start with the Mesen callback initialization order and the smallest lifecycle needed for playback and saves.
- Review `src/Catalog/RomIdentifier.cs`, `tests/Catalog.Tests/IdentifierTests.cs`, and the service lookup contract before porting NES hashing. The spike distinguishes whole-file identity from iNES-headerless lookup. Preserve that distinction if both hashes are needed.
- Review the standalone `src/Bench/` harness from spike commit `e9a7f927e36c65451dc8971d80caebee40a27f80`. The headless libretro run and per-frame timing are relevant to NES. The PS1 options and Vulkan hardware-render path are outside v1.

No launcher source, tests, binaries, or game files were imported during bootstrap.
