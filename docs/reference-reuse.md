# Spike reference

Read-only reference `bk-one/arcadary` at `f63513912e075a3aa797e409ee5f002e9837b586` in `../arcadary-spike`.

- Adapted `.github/workflows/ci.yml` using its pinned actions and read-only checkout, and reused the workspace connection from `.uberblick.json`, `.mcp.json`, and the tracked `.codex/config.toml`.
- Adapted the libretro declarations, Mesen callback order and pixel conversion from `src/Engine/Libretro/`. The new host uses the file-based Mesen load path, two NES joypads, and the callbacks needed for software video, audio and saves.
- Reused the separate whole-file and iNES-headerless SHA-1 conventions from `src/Catalog/RomIdentifier.cs`. The local service checkout at `39329a1c2698418b2ed6174db48af01374823907` supplies the lookup redirect and ETag contract.
- Review the standalone `src/Bench/` harness from spike commit `e9a7f927e36c65451dc8971d80caebee40a27f80`. The headless libretro run and per-frame timing are relevant to NES. The PS1 options and Vulkan hardware-render path are outside v1.

No binaries or game files are tracked. The headless smoke test generates its cartridge and uses a supplied local Mesen library.
