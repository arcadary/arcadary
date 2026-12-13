#!/usr/bin/env bash
set -euo pipefail

if [[ $# -gt 1 ]]; then
    echo 'Usage: vice.sh [source archive]' >&2
    exit 2
fi

tools=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$tools/.." && pwd)
build_pin=$(python3 "$tools/core-pins.py" build vice-x64sc linux-x64)
IFS=$'\t' read -r repository commit _ image <<< "$build_pin"
source_pin=$(python3 "$tools/core-pins.py" source vice-x64sc)
IFS=$'\t' read -r _ source_path source_sha256 <<< "$source_pin"
binary_sha256=$(python3 "$tools/core-pins.py" release vice-x64sc linux-x64)

source_archive=${1:-"$tools/${source_path##*/}"}
if [[ $# -eq 0 && ! -f $source_archive ]]; then
    source_archive=$(bash "$tools/fetch.sh" "$source_path")
fi
source_archive="$(cd "$(dirname "$source_archive")" && pwd)/$(basename "$source_archive")"
printf '%s  %s\n' "$source_sha256" "$source_archive" | shasum -a 256 -c

output="$root/build/vice/linux-x64"
mkdir -p "$output"
stage=$(mktemp -d "$output/.vice.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT

# The export list is the only change to upstream VICE. SOURCE_DATE_EPOCH is the commit time.
docker run --rm -i --pull never --platform linux/amd64 --network none \
    -e LC_ALL=C -e TZ=UTC -e SOURCE_DATE_EPOCH=1795556807 \
    -v "$source_archive:/vice-source.tar.gz:ro" -v "$stage:/output" \
    "$image" bash -s -- "$commit" <<'BUILD'
set -euo pipefail
commit=$1
mkdir /vice-build
tar -xzf /vice-source.tar.gz --strip-components=1 -C /vice-build
cd /vice-build
grep -qxF '   global: retro_*;' libretro/link.T
sed -i '/^   global: retro_\*;$/a\           resources_set_int;\n           lib_rand_seed;' libretro/link.T
make -j4 -s platform=unix EMUTYPE=x64sc DEBUG=0 "GIT_VERSION=\" ${commit:0:7}\"" > /output/build.log 2>&1 || {
    tail -n 40 /output/build.log >&2
    exit 1
}
strip --strip-unneeded vice_x64sc_libretro.so
nm -D --defined-only vice_x64sc_libretro.so | awk '{print $NF}' > /output/exports.txt
grep -qxF resources_set_int /output/exports.txt
grep -qxF lib_rand_seed /output/exports.txt
grep -qxF retro_get_system_info /output/exports.txt
if grep -vE '^(retro_.*|resources_set_int|lib_rand_seed)$' /output/exports.txt; then exit 1; fi
ldd vice_x64sc_libretro.so > /output/dependencies.txt
if grep -F 'not found' /output/dependencies.txt; then exit 1; fi
install -m 755 vice_x64sc_libretro.so /output/
gcc --version | sed -n '1p' > /output/compiler.txt
BUILD

printf '%s  %s\n' "$binary_sha256" "$stage/vice_x64sc_libretro.so" | shasum -a 256 -c
{
    printf 'source %s commit %s\ntarget linux-x64\nimage %s\n' "$repository" "$commit" "$image"
    printf 'compiler %s\n' "$(cat "$stage/compiler.txt")"
    printf '%s  %s\n' "$source_sha256" "${source_path##*/}" "$binary_sha256" vice_x64sc_libretro.so
} > "$stage/vice-provenance.txt"
cp "$source_archive" "$stage/${source_path##*/}"
mv -f "$stage/${source_path##*/}" "$stage/vice-provenance.txt" "$stage/vice_x64sc_libretro.so" "$output/"
printf 'Built %s/vice_x64sc_libretro.so\n' "$output"
