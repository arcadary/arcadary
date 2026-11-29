# Spike reference

The spike repository is a read-only reference.

- Adapted `.github/workflows/ci.yml` using its pinned actions and read-only checkout, and reused the workspace connection from `.uberblick.json`, `.mcp.json`, and the tracked `.codex/config.toml`.
- Adapted the libretro declarations, Mesen callback initialization order, and pixel conversion for software video, audio, and saves.
- Kept whole-file identity distinct from the iNES-headerless lookup hash. The Arcadary service contract defines the file lookup and game document revalidation.
- Review the standalone Bench harness for headless runs and per-frame timing.

The headless smoke test generates its cartridge and uses a supplied local Mesen library.
