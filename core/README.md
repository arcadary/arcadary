# Headless core

`NesCore` is the entry point for the Godot client and other headless callers. It imports iNES and NES 2.0 cartridges into app data, lists imported files, and resolves catalog titles after opt-in. Exact file SHA-1 keys the local library and saves. Lookup tries that checksum first and the headerless SHA-1 second. Catalog ETags and responses are kept in memory for the life of the core. `CatalogConsent` is unset until the player answers.

`Start` takes the path to a trusted Mesen libretro library and the SHA-1 of an imported file. Use the returned session on the thread that started it. `Step` advances one frame, accepting two NES controller states and returning RGBA video and interleaved stereo PCM. `SaveResume` writes a resume point explicitly. Changed battery RAM is persisted about every five seconds of play, on save, and on close. A resume is accepted only when the core binary, battery RAM and state checksum still match.

`mise run test` runs the headless tests. Set `ARCADARY_TEST_MESEN` to a local Mesen libretro library to exercise real playback, battery saves and resume with a synthetic cartridge.
