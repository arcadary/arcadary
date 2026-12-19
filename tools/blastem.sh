#!/usr/bin/env bash
set -euo pipefail

target=${1:-}
case "$target" in
  macos-arm64)
    [[ $(uname -sm) == 'Darwin arm64' ]] || { echo 'BlastEm requires an Apple Silicon Mac for this target.' >&2; exit 1; }
    library=blastem_libretro.dylib
    ;;
  linux-x64)
    library=blastem_libretro.so
    ;;
  *)
    echo "Usage: $0 macos-arm64|linux-x64" >&2
    exit 2
    ;;
esac

script_dir=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$script_dir/.." && pwd)
pins() { python3 "$script_dir/core-pins.py" "$@"; }
build_pin=$(pins build blastem "$target")
IFS=$'\t' read -r _ _ _ image <<< "$build_pin"
source_pin=$(pins source blastem)
IFS=$'\t' read -r _ source_path source_sha256 <<< "$source_pin"
archive=${ARCADARY_BLASTEM_SOURCE:-"$script_dir/${source_path##*/}"}
if [[ ! -f $archive && -z ${ARCADARY_BLASTEM_SOURCE:-} ]]; then
  archive=$(bash "$script_dir/fetch.sh" "$source_path")
fi
printf '%s  %s\n' "$source_sha256" "$archive" | shasum -a 256 -c --status || {
  echo 'BlastEm source differs from the pinned SHA-256.' >&2
  exit 1
}

destination="$root/build/blastem/$target"
mkdir -p "$root/build/blastem"
work=$(mktemp -d "$root/build/blastem/.build.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
tar -xzf "$archive" -C "$work" --strip-components=1
if [[ $target == linux-x64 ]]; then
  docker image inspect "$image" >/dev/null 2>&1 || docker pull --platform linux/amd64 "$image"
  # BlastEm's Python CPU generator iterates sets while emitting C code.
  docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
    --env PYTHONHASHSEED=0 --volume "$work:/work" --workdir /work "$image" make -f Makefile.libretro -j8 CC=gcc NOLTO=1
  sha256=$(pins release blastem linux-x64)
  printf '%s  %s\n' "$sha256" "$work/$library" | shasum -a 256 -c --status || {
    echo 'BlastEm build differs from the pinned Linux SHA-256.' >&2
    exit 1
  }
else
  make -C "$work" -f Makefile.libretro -j8 CC=/usr/bin/clang
fi
mkdir -p "$destination"
install -m 755 "$work/$library" "$destination/$library"
printf 'Built %s/%s\n' "$destination" "$library"
