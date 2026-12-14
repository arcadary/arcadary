#!/usr/bin/env bash
# Builds a private Windows x86-64 preview zip from the pinned core sources.
# Runs in an MSYS2 MINGW64 shell with dotnet on PATH, as the Windows workflow does.
# The NES core is required; the SNES, Atari 2600 and Atari 7800 cores are added when they build.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
die() { echo "package-windows: $*" >&2; exit 1; }
[[ ${MSYSTEM:-} == MINGW64 ]] || die "run this in an MSYS2 MINGW64 shell"

core_pins() { python3 "$root/tools/core-pins.py" "$@"; }
shasum() { [[ ${1:-} == -a && ${2:-} == 256 ]] && shift 2; sha256sum "$@"; }
export -f shasum
hash_of() { sha256sum "$1" | cut -d' ' -f1; }
jobs=$(nproc)
work=$(mktemp -d "$(cygpath -u "${RUNNER_TEMP:-/tmp}")/arcadary-windows.XXXXXXXX")
output="$work/Arcadary"
mkdir -p "$output/source" "$work/src" "$work/logs"

source_archive() {
  local core=$1 repository commit prefix
  repository=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["cores"][sys.argv[2]]["repository"])' \
    "$root/core/src/data/emulator-cores.json" "$core")
  commit=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["cores"][sys.argv[2]]["commit"])' \
    "$root/core/src/data/emulator-cores.json" "$core")
  prefix="$core-${commit:0:7}"
  git init -q "$work/git-$core"
  git -C "$work/git-$core" fetch -q --depth 1 "$repository" "$commit"
  [[ $(git -C "$work/git-$core" rev-parse 'FETCH_HEAD^{commit}') == "$commit" ]] || die "fetched the wrong $core commit"
  git -C "$work/git-$core" archive --format=tar.gz --prefix="$prefix/" -o "$output/source/$prefix.tar.gz" "$commit"
  tar -xzf "$output/source/$prefix.tar.gz" -C "$work/src"
  printf '%s\n' "$work/src/$prefix"
}

built=()

build_core() {
  local core=$1 library=$2 directory=$3
  if make -C "$directory" -j"$jobs" platform=win CC=gcc CXX=g++ > "$work/logs/$core.log" 2>&1 &&
     [[ -f $directory/$library ]]; then
    install -m 755 "$directory/$library" "$output/$library"
    built+=("$core")
  else
    tail -30 "$work/logs/$core.log" >&2
    return 1
  fi
}

mesen=$(source_archive mesen)
build_core mesen mesen_libretro.dll "$mesen/Libretro" || die "could not build Mesen"

bsnes=$(source_archive bsnes)
sed -i 's/Size = 4_KiB \* sizeof(void\*)/Size = 64_KiB * sizeof(void*)/' "$bsnes/bsnes/sfc/sfc.hpp"
build_core bsnes bsnes_libretro.dll "$bsnes" || echo "package-windows: skipping bsnes" >&2

for core in tia prosystem; do
  IFS=$'\t' read -r _ path sha256 <<< "$(core_pins source "$core")"
  archive=$(bash "$root/tools/fetch.sh" "$path")
  [[ $(hash_of "$archive") == "$sha256" ]] || die "unexpected $core source archive"
  mkdir "$work/src/$core"
  tar -xzf "$archive" -C "$work/src/$core" --strip-components=1
  rm -rf "$work/src/$core/tests/oracle/csim" "$work/src/$core/tests/unit/roms/6502_functional_test.bin"
  [[ -z $(find "$work/src/$core" \( -iname '*.bin' -o -iname '*.rom' -o -iname '*.a26' -o -iname '*.a78' \)) ]] ||
    die "the $core source contains a ROM image"
  tar -czf "$output/source/$core-source.tar.gz" -C "$work/src" "$core"
  build_core "$core" "${core}_libretro.dll" "$work/src/$core" || echo "package-windows: skipping $core" >&2
done

dav1d_source=$(bash "$root/tools/fetch.sh" build/downloads/dav1d/dav1d-1.5.5.tar.xz)
tar -xf "$dav1d_source" -C "$work/src"
meson setup "$work/dav1d" "$work/src/dav1d-1.5.5" --buildtype=release --wrap-mode=nodownload \
  -Ddefault_library=shared -Dbitdepths=8 -Denable_tools=false -Denable_tests=false -Denable_examples=false > "$work/logs/dav1d.log" 2>&1 || { tail -30 "$work/logs/dav1d.log" >&2; die "could not configure dav1d"; }
ninja -C "$work/dav1d" >> "$work/logs/dav1d.log" 2>&1 || { tail -30 "$work/logs/dav1d.log" >&2; die "could not build dav1d"; }
dav1d=$(find "$work/dav1d/src" -maxdepth 1 -name 'libdav1d*.dll' | head -1)
[[ -n $dav1d ]] || die "dav1d did not produce a DLL"
install -m 755 "$dav1d" "$output/libdav1d-7.dll"
install -m 755 /mingw64/bin/libzstd.dll "$output/libzstd.dll"

# Copy any MinGW runtime DLL that a native library still links against.
for _ in 1 2 3; do
  for library in "$output"/*.dll; do
    objdump -p "$library" | awk '/DLL Name:/ { print $3 }' | while read -r dependency; do
      if [[ -f /mingw64/bin/$dependency && ! -f $output/$dependency ]]; then
        install -m 755 "/mingw64/bin/$dependency" "$output/$dependency"
      fi
    done
  done
done

godot_zip=Godot_v4.7.1-stable_mono_win64.zip
godot_url=https://github.com/godotengine/godot-builds/releases/download/4.7.1-stable
templates=$(bash "$root/tools/fetch.sh" build/downloads/Godot_v4.7.1-stable_mono_export_templates.tpz)
curl -fsSL --retry 2 -o "$work/SHA512-SUMS.txt" "$godot_url/SHA512-SUMS.txt"
curl -fsSL --retry 2 -o "$work/$godot_zip" "$godot_url/$godot_zip"
(cd "$work" && grep -E "  $godot_zip\$" SHA512-SUMS.txt | sha512sum -c --status) || die "unexpected Godot editor download"
unzip -q "$work/$godot_zip" -d "$work/godot"
godot=$(find "$work/godot" -name '*_console.exe' | head -1)
[[ -n $godot ]] || die "no Godot console executable in $godot_zip"
mkdir "$work/templates"
unzip -q -j "$templates" 'templates/windows_release_x86_64.exe' -d "$work/templates"

stage="$work/stage"
mkdir "$stage"
rsync -a --exclude=.godot --exclude=bin --exclude=obj "$root/client" "$root/core" "$root/LICENSE" "$stage/"
cat > "$stage/client/export_presets.cfg" <<EOF
[preset.0]
name="Windows"
platform="Windows Desktop"
runnable=true
export_filter="all_resources"
include_filter=""
exclude_filter=""

[preset.0.options]
custom_template/release="$(cygpath -m "$work/templates/windows_release_x86_64.exe")"
debug/export_console_wrapper=1
binary_format/architecture="x86_64"
codesign/enable=false
application/modify_resources=false
dotnet/embed_build_outputs=false
EOF
dotnet new sln --verbosity quiet --format sln --name Arcadary.Client --output "$(cygpath -w "$stage/client")"
dotnet sln "$(cygpath -w "$stage/client/Arcadary.Client.sln")" add "$(cygpath -w "$stage/client/Arcadary.Client.csproj")"
"$godot" --headless --quiet --path "$(cygpath -w "$stage/client")" --export-release Windows "$(cygpath -w "$output/Arcadary.exe")"
[[ -f $output/Arcadary.exe && -s $output/Arcadary.pck ]] || die "Godot export did not write Arcadary.exe and Arcadary.pck"
for file in Arcadary.Client.dll Arcadary.Core.dll Concentus.dll hostfxr.dll coreclr.dll; do
  [[ -s $output/data_Arcadary.Client_windows_x86_64/$file ]] || die "Godot export is missing $file"
done

cp "$root/LICENSE" "$output/LICENSE.txt"
cp "$root/core/src/data/emulator-cores.json" "$root/tools/package-windows.sh" "$output/source/"
cp "$dav1d_source" "$output/source/"
{
  echo "Arcadary private Windows preview, built from $(git -C "$root" rev-parse HEAD)"
  echo "compiler $(g++ --version | sed -n 1p)"
  echo "cores ${built[*]}"
  echo "Every core and dav1d were built from the source archives in source/ by source/package-windows.sh."
  echo "MinGW-w64 runtime DLLs, if present, are under the GCC Runtime Library Exception; libzstd.dll is BSD-3-Clause."
  for notice in mesen-LICENSE bsnes-LICENSE bsnes-GPLv3 dav1d Concentus tia-NOTICE tia-COPYING prosystem-NOTICE prosystem-LICENSE prosystem-CoreTone-LICENSE; do
    [[ -f $root/docs/licenses/$notice.txt ]] && { printf '\n\n'; cat "$root/docs/licenses/$notice.txt"; }
  done
} > "$output/THIRD_PARTY_NOTICES.txt"
(cd "$output" && find . -type f ! -name SHA256SUMS.txt -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS.txt)

mkdir -p "$root/build"
archive="$root/build/arcadary-windows-x64.zip"
rm -f "$archive"
(cd "$work" && python3 -m zipfile -c "$archive" Arcadary)
echo "package-windows: wrote $archive with cores: ${built[*]}"
