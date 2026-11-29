# Spike reference

The spike repository is a read-only reference.

- Adapted `.github/workflows/ci.yml` using its pinned actions and read-only checkout, and reused the workspace connection from `.uberblick.json`, `.mcp.json`, and the tracked `.codex/config.toml`.
- Review the Mesen callback initialization order and the smallest lifecycle needed for playback and saves before porting the libretro host.
- Review the NES checksum logic and service lookup contract. Keep whole-file identity distinct from the iNES-headerless lookup hash.
- Review the standalone Bench harness for headless runs and per-frame timing.

No launcher source, tests, binaries, or game files were imported during bootstrap.
