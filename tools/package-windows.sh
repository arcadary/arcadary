#!/usr/bin/env bash
# Builds the Windows x86-64 preview zip from the pinned core sources.
# Runs in an MSYS2 MINGW64 shell with dotnet on PATH, as the Windows workflow does.
# The NES core is required; every other core is added when it builds.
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

pin() {
  python3 -c 'import functools,json,sys; print(functools.reduce(lambda o, k: o[k], sys.argv[2:], json.load(open(sys.argv[1]))))' \
    "$root/core/src/data/emulator-cores.json" "$@"
}

fetch_source() {
  local repository=$1 commit=$2 prefix=$3
  shift 3
  git init -q "$work/git-$prefix"
  git -C "$work/git-$prefix" fetch -q --depth 1 "$repository" "$commit"
  [[ $(git -C "$work/git-$prefix" rev-parse 'FETCH_HEAD^{commit}') == "$commit" ]] || die "fetched the wrong $prefix commit"
  git -C "$work/git-$prefix" archive --format=tar.gz --prefix="$prefix/" -o "$output/source/$prefix.tar.gz" "$commit" -- . "$@"
  tar -xzf "$output/source/$prefix.tar.gz" -C "$work/src"
  printf '%s\n' "$work/src/$prefix"
}

source_archive() {
  local core=$1 commit
  shift
  commit=$(pin cores "$core" commit)
  fetch_source "$(pin cores "$core" repository)" "$commit" "$core-${commit:0:7}" "$@"
}

built=()
skipped=()

# build_core CORE LIBRARY DIRECTORY [MAKE ARGUMENTS...]
build_core() {
  local core=$1 library=$2 directory=$3 found
  shift 3
  if make -C "$directory" -j"$jobs" platform=win CC=gcc CXX=g++ "$@" > "$work/logs/$core.log" 2>&1 &&
     found=$(find "$directory" "$(dirname "$directory")" -maxdepth 2 -name "$library" | head -1) && [[ -n $found ]]; then
    install -m 755 "$found" "$output/$library"
    built+=("$core")
  else
    echo "package-windows: $core did not build" >&2
    tail -40 "$work/logs/$core.log" >&2
    skipped+=("$core")
    return 1
  fi
}

mesen=$(source_archive mesen)
build_core mesen mesen_libretro.dll "$mesen/Libretro" || die "could not build Mesen"

bsnes=$(source_archive bsnes)
patch -d "$bsnes" -p1 -s < "$root/tools/patches/bsnes-exact-savestates.patch"
sed -i 's/Size = 4_KiB \* sizeof(void\*)/Size = 64_KiB * sizeof(void*)/' "$bsnes/bsnes/sfc/sfc.hpp"
build_core bsnes bsnes_libretro.dll "$bsnes" || true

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
  build_core "$core" "${core}_libretro.dll" "$work/src/$core" || true
done

blastem=$(source_archive blastem)
build_core blastem blastem_libretro.dll "$blastem" -f Makefile.libretro NOLTO=1 || die "could not build BlastEm"

sameboy_windows() {
  local sameboy rgbds rgbds_commit
  sameboy=$(source_archive sameboy ':(exclude).github')
  rgbds_commit=$(pin cores sameboy build_tools rgbds commit)
  rgbds=$(fetch_source "$(pin cores sameboy build_tools rgbds repository)" "$rgbds_commit" "rgbds-${rgbds_commit:0:7}" ':(exclude)test')
  sed -n "/^cat > \"\$scratch\/prepare.py\" <<'PYTHON'\$/,/^PYTHON\$/p" "$root/tools/sameboy.sh" | sed '1d;$d' > "$work/sameboy-prepare.py"
  python3 "$work/sameboy-prepare.py" "$sameboy" &&
    make -C "$rgbds" -j"$jobs" CXXFLAGS="-O3 -DNDEBUG" rgbasm rgblink rgbgfx > "$work/logs/rgbds.log" 2>&1 &&
    PATH="$rgbds:$PATH" make -C "$sameboy" -j"$jobs" CC=gcc bootroms >> "$work/logs/rgbds.log" 2>&1 ||
    { tail -40 "$work/logs/rgbds.log" >&2; skipped+=(sameboy); return 1; }
  build_core sameboy sameboy_libretro.dll "$sameboy/libretro" BOOTROMS_DIR="$sameboy/build/bin/BootROMs"
}
sameboy_windows || true

vice=$(source_archive vice-x64sc)
for symbol in "int resources_set_int(" "void lib_rand_seed("; do
  definition=$(grep -rlE "^${symbol//(/\\(}" "$vice" --include='*.c' | head -1 || true)
  if [[ -n $definition ]]; then
    sed -i -E "s/^${symbol//(/\\(}/__declspec(dllexport) &/" "$definition"
  else
    echo "package-windows: no VICE definition of ${symbol%(}" >&2
  fi
done
if build_core vice vice_x64sc_libretro.dll "$vice" EMUTYPE=x64sc DEBUG=0; then
  exports=$(objdump -p "$output/vice_x64sc_libretro.dll")
  for symbol in resources_set_int lib_rand_seed; do
    grep -qw "$symbol" <<< "$exports" ||
      echo "package-windows: VICE does not export $symbol, so C64 games will refuse to start" >&2
  done
fi

puae=$(source_archive puae)
patch -d "$puae" -p1 -s < "$root/tools/patches/puae-exact-savestates.patch"
build_core puae puae_libretro.dll "$puae" || true

mupen=$(source_archive mupen64plus)
patch -d "$mupen" -p1 -s < "$root/tools/patches/mupen64plus-replay-checkpoints.patch"
build_core mupen64plus mupen64plus_next_libretro.dll "$mupen" \
  HAVE_THR_AL=1 LLE=1 HAVE_PARALLEL_RSP=0 HAVE_PARALLEL_RDP=0 || true

swanstation=$(source_archive swanstation)
build_core swanstation swanstation_libretro.dll "$swanstation" -f Makefile.libretro || true

bash "$root/tools/flycast.sh" windows-x64 "$work/flycast" > "$work/logs/flycast.log" 2>&1 ||
  { tail -40 "$work/logs/flycast.log" >&2; die "could not build Flycast"; }
install -m 755 "$work/flycast/flycast_libretro.dll" "$output/flycast_libretro.dll"
cp "$work/flycast/"*.tar.gz "$root/tools/flycast.sh" "$output/source/"
cp "$work/flycast/provenance.txt" "$output/source/flycast-provenance.txt"
built+=(flycast)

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

# Collect the licence files of every MSYS2 package that a shipped DLL comes from.
mingw_notices="$work/mingw-notices.txt"
: > "$mingw_notices"
declare -A mingw_dlls=()
for library in "$output"/*.dll; do
  name=${library##*/}
  [[ -f /mingw64/bin/$name ]] && cmp -s "$library" "/mingw64/bin/$name" || continue
  package=$(pacman -Qqo "/mingw64/bin/$name") || die "no MSYS2 package owns $name"
  mingw_dlls[$package]+=" $name"
done
for package in $(printf '%s\n' "${!mingw_dlls[@]}" | sort); do
  licences=$(pacman -Qlq "$package" | grep -E '/share/licenses/.+[^/]$' || true)
  [[ -n $licences ]] || die "MSYS2 package $package ships no licence file"
  printf '\n\n%s (%s)\n' "$package" "${mingw_dlls[$package]# }" >> "$mingw_notices"
  while read -r licence; do
    printf '\n%s\n\n' "${licence##*/}" >> "$mingw_notices"
    cat "$licence" >> "$mingw_notices"
  done <<< "$licences"
done

stage="$work/stage"
mkdir "$stage"
rsync -a --exclude=.godot --exclude=bin --exclude=obj "$root/client" "$root/core" "$root/LICENSE" "$stage/"
mkdir "$stage/docs" && cp -R "$root/docs/licenses" "$stage/docs/"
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
cp "$root/core/src/data/emulator-cores.json" "$root/tools/"{package-windows.sh,core-pins.py,fetch.sh,downloads.tsv,sameboy.sh} "$output/source/"
cp "$dav1d_source" "$output/source/"
cp -R "$root/tools/patches" "$output/source/"
{
  echo "Arcadary Windows preview, built from $(git -C "$root" rev-parse HEAD)"
  echo "compiler $(g++ --version | sed -n 1p)"
  echo "cores ${built[*]}"
  echo "not built ${skipped[*]:-none}"
  echo "VICE, PUAE, Mupen64Plus-Next and SwanStation notices follow below. This VICE build embeds Commodore firmware (see docs/decisions/006-windows-preview-ships-every-core.md)."
  echo "Every core and dav1d were built from the source archives in the matching Windows source ZIP by source/package-windows.sh, with bsnes, PUAE and Mupen64Plus-Next patched by source/patches/."
  echo "The licences of the MinGW-w64 DLLs (libzstd and the GCC and winpthreads runtimes) follow the core notices."
  for notice in mesen-LICENSE bsnes-LICENSE bsnes-GPLv3 bsnes-SameBoy-LICENSE sameboy-LICENSE dav1d Concentus tia-NOTICE tia-COPYING prosystem-NOTICE prosystem-LICENSE prosystem-CoreTone-LICENSE blastem-NOTICE; do
    [[ -f $root/docs/licenses/$notice.txt ]] && { printf '\n\n'; cat "$root/docs/licenses/$notice.txt"; }
  done
  for required in "$blastem/COPYING" "$blastem/libchdr/LICENSE.txt" "$blastem/lzma/LICENSE.txt" "$blastem/zlib/LICENSE" \
      "$vice/COPYING" "$vice/vice/COPYING" "$puae/COPYING" "$mupen/LICENSE" \
      "$mupen/mupen64plus-core/LICENSES" "$mupen/mupen64plus-rsp-hle/LICENSES" \
      "$mupen/GLideN64/LICENSE" "$swanstation/LICENSE" "$swanstation/dep/openbios/LICENSE.txt"; do
    [[ -s $required ]] || die "missing Windows licence notice: $required"
  done
  find "$vice" "$puae" "$mupen" "$swanstation" -type f \
    \( -iname 'copying*' -o -iname 'licen[cs]e*' -o -iname 'copyright*' -o -iname 'notice*' \) -print0 |
    sort -z | while IFS= read -r -d '' notice; do
      printf '\n\n%s\n' "${notice#"$work/src/"}"
      cat "$notice"
    done
  printf '\n\n%s\n%s\n\n' "Flycast 2.7 (GPL-2.0-or-later)" \
    "The corresponding source and component notices ship in the Flycast source archive with source/flycast.sh and source/flycast-provenance.txt."
  cat "$work/flycast/LICENSE"
  printf '\n\n'
  cat "$root/docs/licenses/flycast-fonts.txt"
  cat "$mingw_notices"
} > "$output/THIRD_PARTY_NOTICES.txt"
mv "$output/source" "$work/source"
(cd "$output" && find . -type f ! -name SHA256SUMS.txt -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS.txt)

mkdir -p "$root/build"
archive="$root/build/arcadary-windows-x64.zip"
sources="$root/build/arcadary-windows-source.zip"
rm -f "$archive" "$sources"
(cd "$work" && python3 -m zipfile -c "$sources" source && python3 -m zipfile -c "$archive" Arcadary)
echo "package-windows: wrote $archive with cores: ${built[*]}; not built: ${skipped[*]:-none}"
[[ -z ${GITHUB_ACTIONS:-} ]] || echo "::notice title=Windows cores::built ${built[*]}; not built ${skipped[*]:-none}"
# A release must not lose a core silently: on GitHub Actions every core has to build.
[[ -z ${GITHUB_ACTIONS:-} || ${#skipped[@]} -eq 0 ]] || die "cores not built on GitHub Actions: ${skipped[*]}"
