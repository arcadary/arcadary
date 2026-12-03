# Headless core

`NesCore` is the entry point for the Godot client and other headless callers. It imports iNES and NES 2.0 cartridges into app data and lists imported files. Exact file SHA-1 keys the local library and saves. After opt-in, open Game info with `GetCachedGameDetails` and call `GetGameDetailsAsync` to refresh it in the background. Catalog lookup tries the exact file SHA-1 first and falls back to the headerless SHA-1. It fetches the game page by game ID and identifies the release that contains the matched checksum. Use `IsExactFile` on the lookup result to distinguish exact matches from headerless matches.

The file and game responses and their ETags are stored atomically in app data under `cache/documents/`. Each response is limited to 1 MiB. A 304 reuses the stored response for the ETag sent. Connection failures and 5xx responses can use the saved data and set `IsCached`. A 404 evicts the corresponding response.

`NesGameDetails.AllTimeRank` and each `NesCore.ListGames()` row's `AllTimeRank` expose the global rank (`Rank`) and the systems it covers (`Systems`). Both use the catalog game ID from the file match. Library rows read cached file matches with consent and make no network requests. The rank is null when the file has no known catalog ID or the ID is unranked. Use `AllTimeRanking.Find(catalogGameId)` if you already have the ID. Use the same rank number under every system filter.

The ranking ships inside `Arcadary.Core.dll`. Regenerate it from the repository root with Python 3 and the reviewed catalog mapping.

```sh
python3 tools/generate-all-time-rank.py /path/to/reference-material/rankings/top-100-nes-games.csv \
  /path/to/reference-material/rankings/catalog-ids.json --default-system nes --supported-systems nes
```

`--supported-systems` lists the systems this launcher release supports: entries for other systems are left out and the remaining ranks keep their global numbers. The CSV supplies `Rank` and `Game Title`. Each mapping entry in `matched` supplies `rank`, the same source `title`, and the catalog ID as `game`. Add a `systems` array to a match to set its coverage explicitly, for example `["nes", "snes"]`. Use one entry per game across all systems.

With catalog consent, `GetCachedScreenshotPath` returns the local path to a stored PNG, and `GetScreenshotPathAsync` fetches it into `cache/media/` if needed. WebM chapters fetched for playback or through `GetMediaPathAsync` are stored in `cache/videos/`. Both folders share a 500,000,000-byte budget. Cache hits refresh last-write time, and after each download the cache evicts the oldest files across both folders as needed while protecting the new file and leased chapters. Downloads from `https://media.arcadary.org` are limited to 480 MiB, allow 60 seconds for response headers and 30 seconds of inactivity per read, and become visible in the cache after the transfer completes.

`Start` takes the path to a trusted Mesen libretro library and the SHA-1 of an imported file. With catalog consent, it applies supported `input_overrides` from the exact or headerless checksum match in the cached game document, before the first frame or a resume. Missing or unrecognized settings use Mesen's defaults. Use the returned session on the thread that started it. `Step` advances one frame, accepting two NES controller states and returning RGBA video and interleaved stereo PCM. `SaveResume` writes a resume point explicitly. Changed battery RAM is persisted about every five seconds of play, on save, and on close. A resume is accepted only when the core binary, battery RAM and state checksum still match.

`NesGameDetails.PlaythroughRecordingId` names the recording for the playthrough video when the default release lists one and has a local copy. With catalog consent, `CreateSavepointAsync` fetches that recording once into `cache/recordings/` and replays it on the file up to a time in the video, on a thread of its own. It checks the picture at each recorded checkpoint, reports progress with the time left, and can be cancelled. A `NesSavepointException` carries a message for the player. Pass the returned savepoint to `Start` once the task has completed. That session keeps the player's battery file unchanged until `SaveResume`, which writes the battery file and the resume state together. Replays and savepoint sessions give Mesen an empty save directory under `cache/savepoint/` and delete it when they close. See [Continue playing from here](../docs/decisions/004-continue-playing-from-here.md).

`mise run test` runs the headless tests. Set `ARCADARY_TEST_MESEN` to a local Mesen libretro library to exercise real playback, battery saves, resume and a replayed recording with a synthetic cartridge.
