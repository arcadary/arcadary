#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
ffmpeg=/opt/homebrew/bin/ffmpeg

encode() {
    local output="$1" channels="$2" start="$3"
    shift 3
    "$ffmpeg" -hide_banner -loglevel error -y \
        -f lavfi -i testsrc2=size=64x48:rate=12 \
        -f lavfi -i sine=frequency=440:sample_rate=48000 \
        -ss "$start" -t 1 -ac "$channels" \
        -c:v libsvtav1 -preset 6 -crf 40 -pix_fmt yuv420p -svtav1-params keyint=10s \
        -c:a libopus -b:a 64k "$@" "$output"
}

# Consecutive seconds from one periodic tone test sample counts and the audio join.
encode chapter-001.webm 2 0
# Use a BT.709 sequence header to exercise the second colour conversion matrix.
encode chapter-002.webm 2 1 -colorspace bt709
# Exercise mono-to-stereo output with a single channel in OpusHead.
encode mono.webm 1 0
