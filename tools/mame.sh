#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 1 || $# -gt 2 || ! $1 =~ ^(macos-arm64|linux-x64)$ ]]; then
  echo "Usage: $0 macos-arm64|linux-x64 [/path/to/pinned-mame-source.tar.gz]" >&2
  exit 2
fi

target=$1
tools=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$tools/.." && pwd)
core_pins() { python3 "$tools/core-pins.py" "$@"; }
IFS=$'\t' read -r repository commit _ image <<< "$(core_pins build mame "$target")"
IFS=$'\t' read -r _ source_path source_sha256 <<< "$(core_pins source mame)"
source=${2:-"$tools/${source_path##*/}"}
if [[ $# -eq 1 && ! -f $source ]]; then
  source=$(bash "$tools/fetch.sh" --offline "$source_path")
fi
if ! printf '%s  %s\n' "$source_sha256" "$source" | shasum -a 256 -c --status; then
  echo "Use the pinned MAME source archive for $commit (SHA-256 $source_sha256)." >&2
  exit 1
fi
jobs=${ARCADARY_MAME_JOBS:-8}
if [[ ! $jobs =~ ^[1-9][0-9]*$ ]]; then
  echo 'ARCADARY_MAME_JOBS must be a positive integer.' >&2
  exit 2
fi

# A build takes about an hour. Keep its folder until the core is installed, so a failed run continues.
scratch="$root/build/mame/.build-$target-${source_sha256:0:12}"
if [[ ! -f $scratch/.unpacked ]]; then
  rm -rf "$scratch"
  mkdir -p "$scratch"
  tar -xzf "$source" -C "$scratch" --strip-components=1
  touch "$scratch/.unpacked"
fi

case "$target" in
  macos-arm64)
    if [[ $(uname -sm) != 'Darwin arm64' ]]; then
      echo 'The macos-arm64 build needs an Apple Silicon Mac.' >&2
      exit 1
    fi
    make -C "$scratch" -f Makefile.libretro -j"$jobs" SUBTARGET=arcade platform=osx CROSS_COMPILE=1 \
      LIBRETRO_APPLE_PLATFORM=arm64-apple-macos11 "LIBRETRO_APPLE_ISYSROOT=$(xcrun --show-sdk-path)"
    library=arcade_libretro.dylib
    ;;
  linux-x64)
    docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
      --volume "$scratch:/work" --workdir /work "$image" \
      make -f Makefile.libretro -j"$jobs" SUBTARGET=arcade platform=unix \
      OVERRIDE_CC=gcc-14 OVERRIDE_CXX=g++-14 DONT_USE_NETWORK=1
    library=arcade_libretro.so
    ;;
esac

# MAME names the arcade subtarget mamearcade.
built="$scratch/mame$library"
if [[ ! -s $built ]]; then
  echo "The build did not produce $built." >&2
  exit 1
fi
destination="$root/build/mame/$target"
mkdir -p "$destination"
install -m 755 "$built" "$destination/$library"
cp "$scratch/COPYING" "$destination/"
(
  cd "$destination"
  printf 'source %s commit %s SHA-256 %s\n' "$repository" "$commit" "$source_sha256"
  printf 'target %s, arcade subtarget\n' "$target"
  if [[ -n ${image:-} ]]; then printf 'image %s\n' "$image"; fi
  shasum -a 256 "$library"
) > "$destination/provenance.txt"
rm -rf "$scratch"
printf 'Built %s/%s\n' "$destination" "$library"
