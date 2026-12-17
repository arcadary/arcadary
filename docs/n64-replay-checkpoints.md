# N64 replay checkpoints

A checkpoint lets Play from Here resume the input log partway through a recording. The input cursor counts emulator steps from power-on. The video timeline maps displayed time to that cursor, including around edits.

## Render threads

Angrylion gives each render thread its own dither seed and starts one thread per processor by default. The picture hashes then depend on the device: a recording made on 24 processors fails its first check on 12. Every N64 replay therefore sets `mupen64plus-angrylion-multithread` to 24, the count the published recordings were made with, and keeps it after the player takes over. Record new N64 playthroughs with 24 threads. To reproduce another device's default, set `ANGRYLION_NUM_THREADS` in the environment. It has no effect on replays.

## Exact restore

The Mupen64Plus-Next build captures the standard native state alongside replay save RAM and the Angrylion state it leaves out: the video history, the hidden coverage and depth bits of RDRAM, and the seeds of its dithering and of the noise that games draw with. Capture runs as part of a regular emulator step with the recorded input held. The caller counts that step once, even if the native core cannot capture on that step. Keep that input with the checkpoint and hold it while restoring in a fresh replay session.

The first frames after restore can still contain renderer differences. The effective seek anchor is the frame reached after a short lead-in using the recorded inputs. Store the exact picture SHA-1 for that frame from the uninterrupted replay. The restore code checks it before exposing the session. The playthrough integration can then continue the normal picture checks as it replays the suffix. Early Mario 64 tests found four differing pictures immediately after load, including the capture frame. An eight-step lead-in reached a matching picture at each tested anchor. Capture ahead of the desired anchor so the lead-in ends at the intended source frame.

`mise run mupen64plus -- macos-arm64` applies `tools/patches/mupen64plus-replay-checkpoints.patch` and puts it beside the native library, source archive and provenance. The Linux target is `linux-x64`. The save formats are the same as without the patch. A core without it still plays and replays, from power-on only.

Run the checkpoint regressions from the launcher checkout after the build:

```sh
ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS="$PWD/build/mupen64plus/macos-arm64/mupen64plus_next_libretro.dylib" \
  mise exec -- dotnet test core/tests/Arcadary.Core.Tests.csproj \
  --filter FullyQualifiedName~N64Tests
```

The regressions verify capture, the restored picture, the recorded suffix, live handoff and the stored positions below with the test cartridge.

## Stored positions

Play from Here keeps anchors while it replays a recording: one every 36,000 frames (ten minutes of play) and one just before the chosen moment. The next jump starts from the latest anchor at or before its target. It restores the capture, runs the eight lead-in frames with the recorded inputs and compares the picture with the one the uninterrupted replay showed. The recording's own picture checks continue from there. An anchor that is damaged or restores a different picture is deleted, and the jump uses an earlier one or power-on. When one of the recording's own checks fails after a restore, the jump replays from power-on once, so a recording that does not match fails without trying every anchor. Anchors reached before a cancel are kept.

Anchors are files in `cache/replay-anchors`, compressed with Zstandard and limited to 256 MiB in total. Past the limit, the ones used longest ago go first. The file name binds an anchor to the recording, the game file and the exact core build. The player's saves are not involved. Without libzstd, every jump replays from power-on.

After a restore, sound can differ from an uninterrupted replay by a fraction of a sample, because the audio resampler starts at a new phase.

## Verification on Mac

A cold replay of the final Super Mario 64 edit matched 29 published picture hashes before reaching the one-hour point. Fresh sessions restored the 30-minute and one-hour video checkpoints and matched 601 consecutive picture hashes, gameplay RAM samples, and save RAM samples from each point. A separate restored session accepted fresh analog input and moved Mario away from the neutral-input result. The first preparation to the one-hour video mark took about 21 minutes 32 seconds in this test.

## Playthrough-page PR

- Show **Prepare Play from Here** through the usual controller navigation on N64 playthroughs longer than one hour when the matching local game, input recording, and a compatible core are available.
- Run a cancellable job only when the player starts it. Use the existing replay worker and show progress and time remaining. Queue preparation while a game session owns the native core. Stop after the last useful anchor.
- Store the anchors described above. A long edit can make one video hour cover several source hours.
- Verify cancel and retry. Qualify the exact core builds on Steam Deck and Steam Machine, and measure first preparation and subsequent seeks on-device before enabling the action for those builds.
