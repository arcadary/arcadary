# Playthrough video format

Ben decided on 2026-11-30 that each chapter is one WebM file with AV1 video and Opus audio. Encode 8-bit YUV 4:2:0 with SVT-AV1 at CRF 40, a keyframe at the chapter start, and a 10-second keyframe interval. Encode Opus at 64 kbit/s and 48 kHz. The game document lists the ordered chapter titles, display times, and URLs under `videos[].chapters[]`.

## Size and licensing

The comparison used a 73-second NES clip at 768 × 720 and 60 fps. Size drove the choice. H.264 was ruled out because of patent licensing. AV1 measured SSIM ≥ 0.998 at CRF 35 and 45. CRF 40 is the publishing setting.

| Encoder | Setting | Size |
| --- | --- | ---: |
| Theora | q8 | 40.8 MB |
| H.264 | CRF 18 | 6.1 MB |
| VP9 | CRF 30 | 7.4 MB |
| AV1 | CRF 35 | 4.1 MB |
| AV1 | CRF 45 | 1.8 MB |

## Core playback

NES v1 plays the first playthrough for a game and system. It supports play, pause, and seeks by 10 seconds in either direction. The catalog streams each chapter into a local cache file. A small WebM reader in the .NET core demuxes AV1 and Opus. The core loads dav1d 1.5.5 from a supplied native library path and calls it through P/Invoke. It decodes Opus with the managed Concentus 2.2.3 implementation.

The player prefetches and opens the next chapter ahead of time and keeps a bounded PCM buffer and a few video frames. Trimmed 48 kHz audio supplies the playback clock. The catalog start times place each chapter on the timeline, and the last chapter's container duration ends it. WebM cues locate the video keyframe for a seek, and Opus is primed with the declared seek pre-roll. Frames reach the client as 8-bit I420 planes with their colour matrix and range, and the client converts them to RGB in its shader.

dav1d uses BSD-2-Clause and Concentus uses a BSD-style license. Both are compatible with the launcher's GPL-3.0 license. Ship both sets of notices with the package.

## Building dav1d

Run `mise run dav1d -- macos-arm64` on Apple Silicon or `mise run dav1d -- linux-x64` with the local pinned Steam Runtime SDK image. `tools/dav1d.sh` reads the checksum-pinned Meson and Linux-only NASM archives from `build/downloads/libmpv-linux/` in the Arcadary cache. The task writes the shared library and its provenance to `build/dav1d/<target>/`. See [local tasks](../development.md#local-tasks).
