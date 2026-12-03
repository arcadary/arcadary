# Spike reference

The spike repository is a read-only reference.

- Adapted `.github/workflows/ci.yml` using its pinned actions and read-only checkout, and reused the workspace connection from `.uberblick.json`, `.mcp.json`, and the tracked `.codex/config.toml`.
- Adapted the libretro declarations, Mesen callback initialization order, and pixel conversion for software video, audio, and saves.
- Kept whole-file identity distinct from the iNES-headerless lookup hash. The Arcadary service contract defines the file lookup and game document revalidation.
- Took the download URLs and SHA-256 pins for the Godot export templates, Meson and NASM from `tools/artifacts.tsv` into `tools/downloads.tsv`. The spike's Linux Mesen nightly pin was later replaced by a build from a pinned source commit (`tools/mesen.sh`).
- Review the standalone Bench harness for headless runs and per-frame timing.

The headless smoke test generates its cartridge and uses a supplied local Mesen library.
