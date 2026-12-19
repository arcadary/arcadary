#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
core_pins() { python3 "$root/tools/core-pins.py" "$@"; }
pinned() { [[ -r $1 ]] && printf '%s  %s\n' "$2" "$1" | shasum -a 256 -c --status; }

core_pins check

archive_name=arcadary-linux-x64.tar.gz

vice_sha256=$(core_pins release vice-x64sc linux-x64)
vice_source_pin=$(core_pins source vice-x64sc)
IFS=$'\t' read -r vice_commit vice_source_path vice_source_sha256 <<< "$vice_source_pin"

mame_pin=$(core_pins build mame linux-x64)
IFS=$'\t' read -r mame_repo mame_commit mame_tree mame_image <<< "$mame_pin"
mame_sha256=$(core_pins release mame linux-x64)
mame_source_pin=$(core_pins source mame)
IFS=$'\t' read -r _ mame_source_path mame_source_sha256 <<< "$mame_source_pin"

flycast_pin=$(core_pins build flycast linux-x64)
IFS=$'\t' read -r flycast_repo flycast_commit flycast_tree flycast_image <<< "$flycast_pin"
flycast_library=flycast_libretro.so
flycast_source="$flycast_tree.tar.gz"
flycast_sha256=$(core_pins release flycast linux-x64)

swanstation_pin=$(core_pins build swanstation linux-x64)
IFS=$'\t' read -r swanstation_repo swanstation_commit swanstation_tree swanstation_image <<< "$swanstation_pin"
swanstation_library=swanstation_libretro.so
swanstation_source="$swanstation_tree.tar.gz"
swanstation_sha256=$(core_pins release swanstation linux-x64)

mupen_pin=$(core_pins build mupen64plus linux-x64)
IFS=$'\t' read -r mupen_repo mupen_commit mupen_tree mupen_image <<< "$mupen_pin"
mupen_library=mupen64plus_next_libretro.so
mupen_source="$mupen_tree.tar.gz"
mupen_sha256=$(core_pins release mupen64plus linux-x64)

puae_pin=$(core_pins build puae linux-x64)
IFS=$'\t' read -r puae_repo puae_commit puae_tree puae_image <<< "$puae_pin"
puae_library=puae_libretro.so
puae_source="$puae_tree.tar.gz"
puae_sha256=$(core_pins release puae linux-x64)

mesen_pin=$(core_pins build mesen linux-x64)
IFS=$'\t' read -r mesen_repo mesen_commit mesen_tree mesen_image <<< "$mesen_pin"
mesen_source="$mesen_tree.tar.gz"
mesen_sha256=$(core_pins release mesen linux-x64)

bsnes_pin=$(core_pins build bsnes linux-x64)
IFS=$'\t' read -r bsnes_repo bsnes_commit bsnes_tree bsnes_image <<< "$bsnes_pin"
bsnes_source="$bsnes_tree.tar.gz"
bsnes_sha256=$(core_pins release bsnes linux-x64)

sameboy_pin=$(core_pins build sameboy linux-x64)
IFS=$'\t' read -r sameboy_repo sameboy_commit sameboy_tree sameboy_image <<< "$sameboy_pin"
rgbds_pin=$(core_pins build-tool sameboy rgbds linux-x64)
IFS=$'\t' read -r rgbds_repo rgbds_commit <<< "$rgbds_pin"
sameboy_source="$sameboy_tree.tar.gz"
rgbds_source="rgbds-${rgbds_commit:0:7}.tar.gz"
sameboy_sha256=$(core_pins release sameboy linux-x64)

tia_binary_pin=$(core_pins binary tia linux-x64)
IFS=$'\t' read -r tia_binary_path tia_sha256 <<< "$tia_binary_pin"

prosystem_binary_pin=$(core_pins binary prosystem linux-x64)
IFS=$'\t' read -r prosystem_binary_path prosystem_sha256 <<< "$prosystem_binary_pin"

tia_source_pin=$(core_pins source tia)
IFS=$'\t' read -r tia_commit tia_upstream_path tia_source_sha256 <<< "$tia_source_pin"

prosystem_source_pin=$(core_pins source prosystem)
IFS=$'\t' read -r _ prosystem_source_path prosystem_source_sha256 <<< "$prosystem_source_pin"

blastem_sha256=$(core_pins release blastem linux-x64)
blastem_source_pin=$(core_pins source blastem)
IFS=$'\t' read -r blastem_commit blastem_source_path blastem_source_sha256 <<< "$blastem_source_pin"

if [[ ${1:-} == --check-cores ]]; then
  for core in mesen bsnes mupen64plus swanstation puae mame blastem flycast; do
    core_pins build "$core" macos-arm64 >/dev/null
  done
  for core in tia prosystem; do
    core_pins binary "$core" macos-arm64 >/dev/null
  done
  exit 0
fi

release_pinned() {
  if ! pinned "$1" "$2"; then
    printf 'Refusing to package %s: binary SHA-256 differs from the approved release pin (%s).\n' "$1" "$2" >&2
    exit 1
  fi
}

preview_build() {
  local core=$1 repository=$2 commit=$3 image=$4 library=$5 source=$6
  local build provenance
  for build in "$root/build/$core/linux-x64" "${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/$core/linux-x64"; do
    provenance="$build/provenance.txt"
    if grep -qxF "source $repository commit $commit" "$provenance" 2>/dev/null &&
       grep -qxF 'target linux-x64' "$provenance" &&
       grep -qxF "image $image" "$provenance" &&
       pinned "$build/$library" "$(awk -v file="$library" '$2 == file { print $1 }' "$provenance")" &&
       pinned "$build/$source" "$(awk -v file="$source" '$2 == file { print $1 }' "$provenance")"; then
      printf '%s\n' "$build"
      return
    fi
  done
  return 1
}

flycast_build=$(preview_build flycast "$flycast_repo" "$flycast_commit" "$flycast_image" "$flycast_library" "$flycast_source") || {
  bash "$root/tools/flycast.sh" linux-x64
  flycast_build=$(preview_build flycast "$flycast_repo" "$flycast_commit" "$flycast_image" "$flycast_library" "$flycast_source")
}
release_pinned "$flycast_build/$flycast_library" "$flycast_sha256"

swanstation_built() {
  swanstation_build=$(preview_build swanstation "$swanstation_repo" \
    "$swanstation_commit" "$swanstation_image" "$swanstation_library" "$swanstation_source")
}
swanstation_built || bash "$root/tools/swanstation.sh" linux-x64
if ! swanstation_built; then
  echo 'The Linux x86-64 SwanStation core and source do not match provenance.txt.' >&2
  exit 1
fi
release_pinned "$swanstation_build/$swanstation_library" "$swanstation_sha256"
swanstation_provenance="$swanstation_build/provenance.txt"

mupen_built() {
  mupen_build=$(preview_build mupen64plus "$mupen_repo" \
    "$mupen_commit" "$mupen_image" "$mupen_library" "$mupen_source") &&
    cmp -s "$mupen_build/mupen64plus-replay-checkpoints.patch" "$root/tools/patches/mupen64plus-replay-checkpoints.patch"
}
mupen_built || bash "$root/tools/mupen64plus.sh" linux-x64
if ! mupen_built; then
  echo 'The Linux x86-64 Mupen64Plus-Next core and source do not match provenance.txt.' >&2
  exit 1
fi
release_pinned "$mupen_build/$mupen_library" "$mupen_sha256"
mupen_provenance="$mupen_build/provenance.txt"

puae_built() {
  puae_build=$(preview_build puae "$puae_repo" "$puae_commit" "$puae_image" "$puae_library" "$puae_source") &&
    pinned "$puae_build/$puae_library" "$puae_sha256" &&
    cmp -s "$puae_build/puae-exact-savestates.patch" "$root/tools/patches/puae-exact-savestates.patch"
}
puae_built || bash "$root/tools/puae.sh" linux-x64
if ! puae_built; then
  echo 'The Linux x86-64 PUAE core and source do not match provenance.txt.' >&2
  exit 1
fi
release_pinned "$puae_build/$puae_library" "$puae_sha256"

vice_build="$root/build/vice/linux-x64"
vice=${ARCADARY_VICE_LINUX_CORE:-"$vice_build/vice_x64sc_libretro.so"}
vice_source_name=${vice_source_path##*/}
vice_source=${ARCADARY_VICE_SOURCE:-"$vice_build/$vice_source_name"}
if [[ -z ${ARCADARY_VICE_SOURCE:-} && ! -f $vice_source ]]; then
  vice_source=$(bash "$root/tools/fetch.sh" "$vice_source_path")
fi
if ! pinned "$vice_source" "$vice_source_sha256"; then
  echo 'The package requires the pinned VICE source archive. Set ARCADARY_VICE_SOURCE to that archive.' >&2
  exit 1
fi
if [[ -z ${ARCADARY_VICE_LINUX_CORE:-} && ! -e $vice ]]; then
  bash "$root/tools/vice.sh" "$vice_source"
fi
if ! pinned "$vice" "$vice_sha256"; then
  echo 'Missing or unexpected Linux VICE core. Run mise run vice to rebuild it or check ARCADARY_VICE_LINUX_CORE.' >&2
  exit 1
fi

mame_library=arcade_libretro.so
mame_source_name=${mame_source_path##*/}
mame_source=$(bash "$root/tools/fetch.sh" "$mame_source_path")
mame_built() {
  for mame_build in "$root/build/mame/linux-x64" "${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/mame/linux-x64"; do
    grep -qxF "source $mame_repo commit $mame_commit SHA-256 $mame_source_sha256" "$mame_build/provenance.txt" 2>/dev/null &&
      grep -qxF "image $mame_image" "$mame_build/provenance.txt" &&
      pinned "$mame_build/$mame_library" "$mame_sha256" && return
  done
  return 1
}
mame_built || bash "$root/tools/mame.sh" linux-x64 "$mame_source"
if ! mame_built; then
  echo 'The Linux x86-64 MAME core does not match its provenance.txt or the approved release pin.' >&2
  exit 1
fi

archive=${GODOT_EXPORT_TEMPLATES:-$(bash "$root/tools/fetch.sh" build/downloads/Godot_v4.7.1-stable_mono_export_templates.tpz)}
if [[ ! -f $archive ]]; then
  echo "Missing Godot 4.7.1 .NET export templates at $archive." >&2
  exit 1
fi

mesen_build="$root/build/mesen/linux-x64"
mesen="$mesen_build/mesen_libretro.so"
mesen_built() {
  grep -qxF "source $mesen_repo commit $mesen_commit" "$mesen_build/provenance.txt" 2>/dev/null &&
    grep -qxF "image $mesen_image" "$mesen_build/provenance.txt" &&
    pinned "$mesen" "$(awk '$1 == "mesen_libretro.so" {print $2}' "$mesen_build/provenance.txt")" &&
    pinned "$mesen_build/$mesen_source" "$(awk -v source="$mesen_source" '$1 == source {print $2}' "$mesen_build/provenance.txt")"
}
mesen_built || bash "$root/tools/mesen.sh" linux-x64
if ! mesen_built; then
  echo "The Linux x86-64 Mesen core in $mesen_build does not match its provenance.txt." >&2
  exit 1
fi
release_pinned "$mesen" "$mesen_sha256"

bsnes_build="$root/build/bsnes/linux-x64"
bsnes="$bsnes_build/bsnes_libretro.so"
bsnes_built() {
  grep -qxF "recipe $(shasum -a 256 "$root/tools/bsnes.sh" | cut -d' ' -f1)" "$bsnes_build/provenance.txt" 2>/dev/null &&
  grep -qxF "source $bsnes_repo commit $bsnes_commit" "$bsnes_build/provenance.txt" 2>/dev/null &&
    grep -qxF "image $bsnes_image" "$bsnes_build/provenance.txt" &&
    pinned "$bsnes" "$(awk '$1 == "bsnes_libretro.so" {print $2}' "$bsnes_build/provenance.txt")" &&
    pinned "$bsnes_build/$bsnes_source" "$(awk -v source="$bsnes_source" '$1 == source {print $2}' "$bsnes_build/provenance.txt")" &&
    pinned "$root/tools/patches/bsnes-exact-savestates.patch" \
      "$(awk '$1 == "patch" && $2 == "bsnes-exact-savestates.patch" {print $3}' "$bsnes_build/provenance.txt")"
}
bsnes_built || bash "$root/tools/bsnes.sh" linux-x64
if ! bsnes_built; then
  echo "The Linux x86-64 bsnes core and source in $bsnes_build do not match provenance.txt." >&2
  exit 1
fi
release_pinned "$bsnes" "$bsnes_sha256"

sameboy_build="$root/build/sameboy/linux-x64"
sameboy="$sameboy_build/sameboy_libretro.so"
sameboy_provenance="$sameboy_build/provenance.txt"
sameboy_built() {
  grep -qxF "source $sameboy_repo commit $sameboy_commit" "$sameboy_provenance" 2>/dev/null &&
    grep -qxF "target linux-x64" "$sameboy_provenance" &&
    grep -qxF "image $sameboy_image" "$sameboy_provenance" &&
    grep -qxF "rgbds $rgbds_repo commit $rgbds_commit" "$sameboy_provenance" &&
    grep -qxF "recipe $(shasum -a 256 "$root/tools/sameboy.sh" | cut -d' ' -f1)" "$sameboy_provenance" &&
    pinned "$sameboy" "$(awk '$2 == "sameboy_libretro.so" {print $1}' "$sameboy_provenance")" &&
    pinned "$sameboy_build/$sameboy_source" "$(awk -v source="$sameboy_source" '$2 == source {print $1}' "$sameboy_provenance")" &&
    pinned "$sameboy_build/$rgbds_source" "$(awk -v source="$rgbds_source" '$2 == source {print $1}' "$sameboy_provenance")"
}
sameboy_built || bash "$root/tools/sameboy.sh" linux-x64
if ! sameboy_built; then
  echo 'The Linux x86-64 SameBoy build and sources do not match provenance.txt.' >&2
  exit 1
fi
release_pinned "$sameboy" "$sameboy_sha256"

tia=${ARCADARY_LINUX_TIA:-$(bash "$root/tools/fetch.sh" "$tia_binary_path")}
if ! pinned "$tia" "$tia_sha256"; then
  echo 'Missing or unexpected Linux x86-64 Tia core. Set ARCADARY_LINUX_TIA to the pinned local build.' >&2
  exit 1
fi

tia_source=${ARCADARY_TIA_SOURCE:-$(bash "$root/tools/fetch.sh" "$tia_upstream_path")}
if ! pinned "$tia_source" "$tia_source_sha256"; then
  echo 'Missing or unexpected Tia source. Set ARCADARY_TIA_SOURCE to the pinned source archive.' >&2
  exit 1
fi

prosystem=${ARCADARY_LINUX_PROSYSTEM:-$(bash "$root/tools/fetch.sh" "$prosystem_binary_path")}
if ! pinned "$prosystem" "$prosystem_sha256"; then
  echo 'Missing or unexpected Linux x86-64 ProSystem core. Set ARCADARY_LINUX_PROSYSTEM to the pinned local build.' >&2
  exit 1
fi

prosystem_source=${ARCADARY_PROSYSTEM_SOURCE:-$(bash "$root/tools/fetch.sh" "$prosystem_source_path")}
prosystem_archive=${prosystem_source_path##*/}
if ! pinned "$prosystem_source" "$prosystem_source_sha256"; then
  echo 'Missing or unexpected ProSystem source. Set ARCADARY_PROSYSTEM_SOURCE to the pinned source archive.' >&2
  exit 1
fi

blastem_source=${ARCADARY_BLASTEM_SOURCE:-$(bash "$root/tools/fetch.sh" "$blastem_source_path")}
blastem_archive=${blastem_source_path##*/}
release_pinned "$blastem_source" "$blastem_source_sha256"
blastem=${ARCADARY_LINUX_BLASTEM:-"$root/build/blastem/linux-x64/blastem_libretro.so"}
if [[ -z ${ARCADARY_LINUX_BLASTEM:-} ]] && ! pinned "$blastem" "$blastem_sha256"; then
  ARCADARY_BLASTEM_SOURCE=$blastem_source bash "$root/tools/blastem.sh" linux-x64
fi
release_pinned "$blastem" "$blastem_sha256"

dav1d=${ARCADARY_LINUX_DAV1D:-"$root/build/dav1d/linux-x64/libdav1d.so.7"}
dav1d_sha256=b68530b70456699e09a1339039dff874bd77d123a4ad2106ed491c676dee1153
if [[ -z ${ARCADARY_LINUX_DAV1D:-} ]] && ! pinned "$dav1d" "$dav1d_sha256"; then
  bash "$root/tools/dav1d.sh" linux-x64
fi
if ! pinned "$dav1d" "$dav1d_sha256"; then
  echo 'Missing or unexpected Linux x86-64 dav1d library. Set ARCADARY_LINUX_DAV1D to the pinned local build.' >&2
  exit 1
fi

godot=${GODOT_BIN:-$(command -v Godot || command -v godot)}
mkdir -p "$root/build"
stage=$(mktemp -d "$root/build/package.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT

rsync -a --exclude=.godot --exclude=bin --exclude=obj "$root/client" "$root/core" "$root/LICENSE" "$stage/"
mkdir "$stage/docs" && cp -R "$root/docs/licenses" "$stage/docs/"
mkdir "$stage/templates" "$stage/output"
unzip -q -j "$archive" 'templates/linux_release.x86_64' -d "$stage/templates"

cat > "$stage/client/export_presets.cfg" <<EOF
[preset.0]
name="Linux"
platform="Linux"
runnable=true
export_filter="all_resources"
include_filter=""
exclude_filter=""

[preset.0.options]
custom_template/release="$stage/templates/linux_release.x86_64"
debug/export_console_wrapper=0
binary_format/architecture="x86_64"
dotnet/embed_build_outputs=false
EOF

dotnet new sln --verbosity quiet --format sln --name Arcadary.Client --output "$stage/client"
dotnet sln "$stage/client/Arcadary.Client.sln" add "$stage/client/Arcadary.Client.csproj"
"$godot" --headless --quiet --path "$stage/client" --export-release Linux "$stage/output/Arcadary.x86_64"
test -x "$stage/output/Arcadary.x86_64"
test -s "$stage/output/Arcadary.pck"
runtime="$stage/output/data_Arcadary.Client_linuxbsd_x86_64"
for file in Arcadary.Client.dll Arcadary.Core.dll Concentus.dll libhostfxr.so libhostpolicy.so libcoreclr.so; do
  if [[ ! -s $runtime/$file ]]; then
    printf 'Godot export is missing %s.\n' "$file" >&2
    exit 1
  fi
done
cp "$root/LICENSE" "$stage/output/LICENSE"
install -m 755 "$mesen" "$stage/output/mesen_libretro.so"
install -m 755 "$bsnes" "$stage/output/bsnes_libretro.so"
install -m 755 "$sameboy" "$stage/output/sameboy_libretro.so"
install -m 755 "$tia" "$stage/output/tia_libretro.so"
tia_root="tia-$tia_commit"
tia_oracle="$tia_root/tests/oracle/csim"
tia_test_rom="$tia_root/tests/unit/roms/6502_functional_test.bin"
mkdir "$stage/tia-source"
tar --exclude "$tia_oracle" --exclude "$tia_oracle/*" --exclude "$tia_test_rom" \
  -xzf "$tia_source" -C "$stage/tia-source"
test -f "$stage/tia-source/$tia_root/Makefile"
test ! -e "$stage/tia-source/$tia_oracle"
test ! -L "$stage/tia-source/$tia_oracle"
if [[ -n $(find "$stage/tia-source" \( -iname '*.bin' -o -iname '*.rom' -o -iname '*.a26' -o -iname '*.a78' \)) ]]; then
  echo 'The Tia source package contains a ROM image.' >&2
  exit 1
fi
tia_archive="tia-${tia_commit:0:7}-source.tar.gz"
COPYFILE_DISABLE=1 tar --no-xattrs -czf "$stage/output/$tia_archive" -C "$stage/tia-source" "$tia_root"
tia_archive_sha256=$(shasum -a 256 "$stage/output/$tia_archive" | awk '{ print $1 }')
install -m 755 "$prosystem" "$stage/output/prosystem_libretro.so"
install -m 644 "$prosystem_source" "$stage/output/$prosystem_archive"
install -m 755 "$blastem" "$stage/output/blastem_libretro.so"
install -m 755 "$dav1d" "$stage/output/libdav1d.so.7"
mkdir "$stage/output/source"
install -m 644 "$blastem_source" "$stage/output/source/$blastem_archive"
cp "$root/tools/blastem.sh" "$stage/output/source/"
cp "$root/core/src/data/emulator-cores.json" "$root/tools/"{core-pins.py,fetch.sh,downloads.tsv} "$stage/output/source/"
cp "$mesen_build/$mesen_source" "$mesen_build/provenance.txt" "$root/tools/mesen.sh" "$stage/output/source/"
cp "$bsnes_build/$bsnes_source" "$root/tools/bsnes.sh" "$stage/output/source/"
# The build scripts read their patches from patches/ beside them.
mkdir "$stage/output/source/patches"
cp "$root/tools/patches/bsnes-exact-savestates.patch" "$stage/output/source/patches/"
cp "$bsnes_build/provenance.txt" "$stage/output/source/bsnes-provenance.txt"
cp "$sameboy_build/$sameboy_source" "$sameboy_build/$rgbds_source" "$root/tools/sameboy.sh" "$stage/output/source/"
cp "$sameboy_provenance" "$stage/output/source/sameboy-provenance.txt"
printf '%s  %s\n' "$mesen_sha256" mesen_libretro.so "$tia_sha256" tia_libretro.so \
  "$tia_archive_sha256" "$tia_archive" \
  "$prosystem_sha256" prosystem_libretro.so \
  "$blastem_sha256" blastem_libretro.so \
  "$blastem_source_sha256" "source/$blastem_archive" \
  "$prosystem_source_sha256" "$prosystem_archive" \
  "$(shasum -a 256 "$mesen_build/$mesen_source" | cut -d' ' -f1)" "source/$mesen_source" \
  "$bsnes_sha256" bsnes_libretro.so \
  "$sameboy_sha256" sameboy_libretro.so \
  "$(shasum -a 256 "$bsnes_build/$bsnes_source" | cut -d' ' -f1)" "source/$bsnes_source" \
  "$dav1d_sha256" libdav1d.so.7 > "$stage/output/SHA256SUMS"
(
  cd "$stage/output"
  shasum -a 256 source/{emulator-cores.json,core-pins.py,fetch.sh,downloads.tsv} >> SHA256SUMS
  shasum -a 256 source/blastem.sh source/patches/bsnes-exact-savestates.patch >> SHA256SUMS
  shasum -a 256 "source/$sameboy_source" "source/$rgbds_source" source/{sameboy.sh,sameboy-provenance.txt} >> SHA256SUMS
)
{
  printf '%s\n%s\n\n' "Mesen ${mesen_commit:0:7} (GPL-3.0-or-later)" \
    "Built from $mesen_repo commit $mesen_commit. Its source is in source/$mesen_source, built by source/mesen.sh as recorded in source/provenance.txt."
  cat "$root/docs/licenses/mesen-LICENSE.txt"
  printf '\n\n%s\n%s\n' "bsnes $(sed -n 's/^version //p' "$bsnes_build/provenance.txt") (GPL-3.0-or-later, ISC, MIT)" \
    "The corresponding source and build instructions are in source/$bsnes_source, source/patches/bsnes-exact-savestates.patch, source/bsnes.sh and source/bsnes-provenance.txt."
  for notice in bsnes-LICENSE bsnes-GPLv3 bsnes-SameBoy-LICENSE; do
    printf '\n\n'
    cat "$root/docs/licenses/$notice.txt"
  done
  printf '\n\n%s\n%s\n\n' "SameBoy $(sed -n 's/^version //p' "$sameboy_provenance") (MIT/Expat)" \
    "The corresponding source and build instructions are in source/$sameboy_source, source/sameboy.sh and source/sameboy-provenance.txt. RGBDS is a build tool, with its source in source/$rgbds_source."
  cat "$root/docs/licenses/sameboy-LICENSE.txt"
  printf '\n\n%s\n\n' 'RGBDS (MIT, build tool)'
  tar -xOzf "$sameboy_build/$rgbds_source" "${rgbds_source%.tar.gz}/LICENSE"
  printf '\n\n%s\n\n' 'dav1d 1.5.5 (BSD-2-Clause)'
  cat "$root/docs/licenses/dav1d.txt"
  printf '\n\n%s\n\n' 'Concentus 2.2.3 (BSD-3-Clause)'
  cat "$root/docs/licenses/Concentus.txt"
  for notice in tia-NOTICE tia-COPYING prosystem-NOTICE prosystem-LICENSE prosystem-CoreTone-LICENSE blastem-NOTICE; do
    printf '\n\n'
    cat "$root/docs/licenses/$notice.txt"
  done
  for notice in COPYING libchdr/LICENSE.txt lzma/LICENSE.txt zlib/LICENSE; do
    printf '\n\nBlastEm %s\n\n' "$notice"
    tar -xOzf "$blastem_source" "blastem-$blastem_commit/$notice"
  done
} > "$stage/output/THIRD_PARTY_NOTICES"

install -m 755 "$mupen_build/$mupen_library" "$stage/output/$mupen_library"
cp "$mupen_build/$mupen_source" "$root/tools/mupen64plus.sh" "$stage/output/source/"
cp "$root/tools/patches/mupen64plus-replay-checkpoints.patch" "$stage/output/source/patches/"
cp "$mupen_provenance" "$stage/output/source/mupen64plus-provenance.txt"
(
  cd "$stage/output"
  printf '%s  %s\n' "$mupen_sha256" "$mupen_library" >> SHA256SUMS
  shasum -a 256 "source/$mupen_source" source/patches/mupen64plus-replay-checkpoints.patch >> SHA256SUMS
)
{
  printf '\n\n%s\n%s\n\n' "Mupen64Plus-Next ${mupen_commit:0:7} (GPL-2.0)" \
    "The pinned source and build instructions are in source/$mupen_source, source/patches/mupen64plus-replay-checkpoints.patch, source/mupen64plus.sh and source/mupen64plus-provenance.txt. Component notices are in the source archive."
  tar -xOzf "$mupen_build/$mupen_source" "${mupen_source%.tar.gz}/LICENSE"
} >> "$stage/output/THIRD_PARTY_NOTICES"

install -m 755 "$flycast_build/$flycast_library" "$stage/output/$flycast_library"
cp "$flycast_build/$flycast_source" "$root/tools/flycast.sh" "$stage/output/source/"
cp "$flycast_build/provenance.txt" "$stage/output/source/flycast-provenance.txt"
(
  cd "$stage/output"
  shasum -a 256 "$flycast_library" "source/$flycast_source" source/flycast.sh source/flycast-provenance.txt
) >> "$stage/output/SHA256SUMS"
{
  printf '\n\n%s\n%s\n\n' "Flycast 2.7 ${flycast_commit:0:7} (GPL-2.0-or-later)" \
    "The corresponding source and component notices are in source/$flycast_source. The build recipe and provenance are in source/flycast.sh and source/flycast-provenance.txt."
  tar -xOzf "$flycast_build/$flycast_source" "$flycast_tree/LICENSE"
  printf '\n\n'
  cat "$root/docs/licenses/flycast-fonts.txt"
} >> "$stage/output/THIRD_PARTY_NOTICES"

install -m 755 "$swanstation_build/$swanstation_library" "$stage/output/$swanstation_library"
cp "$swanstation_build/$swanstation_source" "$root/tools/swanstation.sh" "$stage/output/source/"
cp "$swanstation_provenance" "$stage/output/source/swanstation-provenance.txt"
(
  cd "$stage/output"
  printf '%s  %s\n' "$swanstation_sha256" "$swanstation_library" >> SHA256SUMS
  shasum -a 256 "source/$swanstation_source" \
    source/swanstation.sh source/swanstation-provenance.txt >> SHA256SUMS
)
{
  printf '\n\n%s\n%s\n\n' "SwanStation ${swanstation_commit:0:7} (GPL-3.0)" \
    "The pinned SwanStation tree, build script and provenance are in source/$swanstation_source, source/swanstation.sh and source/swanstation-provenance.txt."
  tar -xOzf "$swanstation_build/$swanstation_source" "${swanstation_source%.tar.gz}/LICENSE"
  printf '\n\n%s\n\n' 'OpenBIOS fallback (MIT)'
  tar -xOzf "$swanstation_build/$swanstation_source" "${swanstation_source%.tar.gz}/dep/openbios/LICENSE.txt"
} >> "$stage/output/THIRD_PARTY_NOTICES"

install -m 755 "$puae_build/$puae_library" "$stage/output/$puae_library"
cp "$puae_build/$puae_source" "$root/tools/puae.sh" "$stage/output/source/"
cp "$root/tools/patches/puae-exact-savestates.patch" "$stage/output/source/patches/"
cp "$puae_build/provenance.txt" "$stage/output/source/puae-provenance.txt"
(
  cd "$stage/output"
  printf '%s  %s\n' "$puae_sha256" "$puae_library" >> SHA256SUMS
  shasum -a 256 "source/$puae_source" source/puae.sh source/patches/puae-exact-savestates.patch source/puae-provenance.txt >> SHA256SUMS
)
{
  printf '\n\n%s\n%s\n\n' "PUAE ${puae_commit:0:7} (GPL-2.0)" \
    "The corresponding source and build instructions are in source/$puae_source, source/patches/puae-exact-savestates.patch, source/puae.sh and source/puae-provenance.txt. A500 Kickstart 1.3 is supplied by the player."
  tar -xOzf "$puae_build/$puae_source" "$puae_tree/COPYING"
} >> "$stage/output/THIRD_PARTY_NOTICES"

install -m 755 "$vice" "$stage/output/vice_x64sc_libretro.so"
cp "$vice_source" "$stage/output/source/$vice_source_name"
cp "$root/tools/vice.sh" "$stage/output/source/"
(
  cd "$stage/output"
  printf '%s  %s\n' "$vice_sha256" vice_x64sc_libretro.so "$vice_source_sha256" "source/$vice_source_name"
  shasum -a 256 source/vice.sh
) >> "$stage/output/SHA256SUMS"
printf '\nVICE x64sc 3.10 %s (GPL-2.0-or-later)\nCorresponding source and build instructions are in source/%s and source/vice.sh.\nThis build contains embedded Commodore computer and drive firmware.\n' \
  "${vice_commit:0:7}" "$vice_source_name" >> "$stage/output/THIRD_PARTY_NOTICES"

install -m 755 "$mame_build/$mame_library" "$stage/output/$mame_library"
cp "$mame_source" "$stage/output/source/$mame_source_name"
cp "$root/tools/mame.sh" "$stage/output/source/"
cp "$mame_build/provenance.txt" "$stage/output/source/mame-provenance.txt"
(
  cd "$stage/output"
  printf '%s  %s\n' "$mame_sha256" "$mame_library" "$mame_source_sha256" "source/$mame_source_name"
  shasum -a 256 source/mame.sh source/mame-provenance.txt
) >> "$stage/output/SHA256SUMS"
{
  printf '\n\n%s\n%s\n\n' "MAME 0.289 ${mame_commit:0:7} (GPL-2.0-or-later)" \
    "The corresponding source and build instructions are in source/$mame_source_name, source/mame.sh and source/mame-provenance.txt."
  cat "$mame_build/COPYING"
} >> "$stage/output/THIRD_PARTY_NOTICES"

cat > "$stage/output/launch.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)
data="${XDG_DATA_HOME:-$HOME/.local/share}/arcadary-upload"
mkdir -p "$data"
exec "$root/Arcadary.x86_64" --log-file "$data/godot.log" -- "--data=$data"
EOF
chmod +x "$stage/output/launch.sh"
(cd "$stage/output" && shasum -a 256 -c --status SHA256SUMS)
COPYFILE_DISABLE=1 tar --no-xattrs -czf "$stage/$archive_name" -C "$stage/output" .
mv -f "$stage/$archive_name" "$root/build/$archive_name"
printf 'Packaged %s\n' "$root/build/$archive_name"
