# N64 replay checkpoints

A checkpoint lets Play from Here resume the input log partway through a recording. The input cursor counts emulator steps from power-on. The video timeline maps displayed time to that cursor, including around edits.

## Render threads

Angrylion gives each render thread its own dither seed and starts one thread per processor by default. The picture hashes then depend on the device: a recording made on 24 processors fails its first check on 12. Every N64 replay therefore sets `mupen64plus-angrylion-multithread` to 24, the count the published recordings were made with, and keeps it after the player takes over. Record new N64 playthroughs with 24 threads. To reproduce another device's default, set `ANGRYLION_NUM_THREADS` in the environment. It has no effect on replays.

## Exact restore

The opt-in Mupen64Plus-Next build captures the standard native state alongside replay save RAM and Angrylion's video history, including its dither seeds. Capture runs as part of a regular emulator step with the recorded input held. The caller counts that step once, even if the native core cannot capture on that step. Keep that input with the checkpoint and hold it while restoring in a fresh replay session.

The first frames after restore can still contain renderer differences. The effective seek anchor is the frame reached after a short lead-in using the recorded inputs. Store the exact picture SHA-1 for that frame from the uninterrupted replay. The restore code checks it before exposing the session. The playthrough integration can then continue the normal picture checks as it replays the suffix. Early Mario 64 tests found four differing pictures immediately after load, including the capture frame. An eight-step lead-in reached a matching picture at each tested anchor. Capture ahead of the desired anchor so the lead-in ends at the intended source frame.

Build the optional core from the pinned archive with:

```sh
mise run mupen64plus -- macos-arm64 --replay-checkpoints
```

The build produces `build/mupen64plus-checkpoints/macos-arm64/` with the native library, source archive, patch, and provenance. The corresponding Linux target is `linux-x64`. The ordinary core's save files and format are supported by the same launcher code.

Run the checkpoint regression from the launcher checkout after the build:

```sh
ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS="$PWD/build/mupen64plus-checkpoints/macos-arm64/mupen64plus_next_libretro.dylib" \
  mise exec -- dotnet test core/tests/Arcadary.Core.Tests.csproj \
  --filter FullyQualifiedName~VerifiedNintendo64CheckpointReplaysTheExactSuffixAndTakesOver
```

The regression verifies capture, the restored picture, the recorded suffix, and live handoff with the test cartridge. The playthrough-page work below adds preparation and reuse of checkpoints for installed games.

## Verification on Mac

A cold replay of the final Super Mario 64 edit matched 29 published picture hashes before reaching the one-hour point. Fresh sessions restored the 30-minute and one-hour video checkpoints and matched 601 consecutive picture hashes, gameplay RAM samples, and save RAM samples from each point. A separate restored session accepted fresh analog input and moved Mario away from the neutral-input result. The first preparation to the one-hour video mark took about 21 minutes 32 seconds in this test.

## Playthrough-page PR

- Show **Prepare Play from Here** through the usual controller navigation on N64 playthroughs longer than one hour when the matching local game, input recording, and a compatible core are available.
- Run a cancellable job only when the player starts it. Use the existing replay worker and show progress and time remaining. Queue preparation while a game session owns the native core. Stop after the last useful anchor.
- Start with one-hour intervals in the source input log. Capture before each effective anchor, keeping the capture input, lead-in inputs and verified picture hash together. A long edit can make one video hour cover several source hours.
- Compress completed checkpoints on the device and save them atomically to a bounded cache. One Mario 64 checkpoint with renderer history and save RAM compressed from 17.8 MiB to 1.85 MiB with zstd level 3. Bind entries to the recording, game checksum, native core build and replay settings. Retain the completed entries when the player cancels, and protect the player's regular saves.
- For Play from Here, map the selected video position to its source frame and choose the latest compatible, verified anchor at or before it. Advance through the input log from that cursor, including a partial input run at the anchor. If a checkpoint fails verification, try an earlier one or replay from power-on.
- Verify the cut boundaries, cancel and retry, cache invalidation, save isolation, and live analog takeover. Qualify the exact core builds on Steam Deck and Steam Machine, and measure first preparation and subsequent seeks on-device before enabling the action for those builds.
