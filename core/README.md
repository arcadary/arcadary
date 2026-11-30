# Headless core

`NesCore` is the entry point for the Godot client and other headless callers. It imports iNES and NES 2.0 cartridges into app data and lists imported files. Exact file SHA-1 keys the local library and saves.

On each Game Info open, use `GetCachedGame(fileSha1)` to show details already retrieved in this session, then await `LookupAsync(fileSha1, cancellationToken)` in the background. Both return no catalog details until the player opts in. The core resolves the exact checksum through `GET /v1/files/{sha1}.json` and falls back to the headerless checksum. It then requests `GET /v1/games/{public_id}.json`. A headerless match can identify the game without verifying the exact file. The core returns typed game details and the release containing the matched checksum, when present. Game documents are revalidated with `If-None-Match`; a `304` keeps the cached document and a `200` replaces it. Use local or cached details if the request fails.

`Start` takes the path to a trusted Mesen libretro library and the SHA-1 of an imported file. Use the returned session on the thread that started it. `Step` advances one frame, accepting two NES controller states and returning RGBA video and interleaved stereo PCM. `SaveResume` writes a resume point explicitly. Changed battery RAM is persisted about every five seconds of play, on save, and on close. A resume is accepted only when the core binary, battery RAM and state checksum still match.

`mise run test` runs the headless tests. Set `ARCADARY_TEST_MESEN` to a local Mesen libretro library to exercise real playback, battery saves and resume with a synthetic cartridge.
