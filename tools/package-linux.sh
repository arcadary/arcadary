#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
pinned() { [[ -r $1 ]] && printf '%s  %s\n' "$2" "$1" | shasum -a 256 -c --status; }

archive_name=arcadary-linux-x64.tar.gz
if [[ ${1:-} == --device ]]; then
  ARCADARY_INCLUDE_N64_PREVIEW=1
  ARCADARY_INCLUDE_PS1_PREVIEW=1
  archive_name=arcadary-linux-x64-private-device.tar.gz
elif [[ ${ARCADARY_INCLUDE_PS1_PREVIEW:-0} == 1 ]]; then
  archive_name=arcadary-linux-x64-private-ps1.tar.gz
fi

preview_build() {
  local core=$1 repository=$2 commit=$3 library=$4 source=$5
  local build provenance
  for build in "$root/build/$core/linux-x64" "${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/$core/linux-x64"; do
    provenance="$build/provenance.txt"
    if grep -qxF "source $repository commit $commit" "$provenance" 2>/dev/null &&
       grep -qxF 'target linux-x64' "$provenance" &&
       pinned "$build/$library" "$(awk -v file="$library" '$2 == file { print $1 }' "$provenance")" &&
       pinned "$build/$source" "$(awk -v file="$source" '$2 == file { print $1 }' "$provenance")"; then
      printf '%s\n' "$build"
      return
    fi
  done
  return 1
}

if [[ ${ARCADARY_INCLUDE_PS1_PREVIEW:-0} == 1 ]]; then
  swanstation_commit=$(sed -n 's/^commit=//p' "$root/tools/swanstation.sh")
  swanstation_library=swanstation_libretro.so
  swanstation_source="SwanStation-${swanstation_commit:0:7}.tar.gz"
  swanstation_built() {
    swanstation_build=$(preview_build swanstation https://github.com/libretro/swanstation.git \
      "$swanstation_commit" "$swanstation_library" "$swanstation_source")
  }
  swanstation_built || bash "$root/tools/swanstation.sh" linux-x64
  if ! swanstation_built; then
    echo 'The Linux x86-64 SwanStation core and source do not match provenance.txt.' >&2
    exit 1
  fi
  swanstation_provenance="$swanstation_build/provenance.txt"
fi

if [[ ${ARCADARY_INCLUDE_N64_PREVIEW:-0} == 1 ]]; then
  mupen_commit=$(sed -n 's/^commit=//p' "$root/tools/mupen64plus.sh")
  mupen_library=mupen64plus_next_libretro.so
  mupen_source="Mupen64Plus-Next-${mupen_commit:0:7}.tar.gz"
  mupen_built() {
    mupen_build=$(preview_build mupen64plus https://github.com/libretro/mupen64plus-libretro-nx.git \
      "$mupen_commit" "$mupen_library" "$mupen_source")
  }
  mupen_built || bash "$root/tools/mupen64plus.sh" linux-x64
  if ! mupen_built; then
    echo 'The Linux x86-64 Mupen64Plus-Next core and source do not match provenance.txt.' >&2
    exit 1
  fi
  mupen_provenance="$mupen_build/provenance.txt"
fi

archive=${GODOT_EXPORT_TEMPLATES:-$(bash "$root/tools/fetch.sh" build/downloads/Godot_v4.7.1-stable_mono_export_templates.tpz)}
if [[ ! -f $archive ]]; then
  echo "Missing Godot 4.7.1 .NET export templates at $archive." >&2
  exit 1
fi

mesen_commit=$(sed -n 's/^commit=//p' "$root/tools/mesen.sh")
mesen_source="Mesen-${mesen_commit:0:7}.tar.gz"
mesen_build="$root/build/mesen/linux-x64"
mesen="$mesen_build/mesen_libretro.so"
mesen_built() {
  grep -qxF "source https://github.com/libretro/Mesen commit $mesen_commit" "$mesen_build/provenance.txt" 2>/dev/null &&
    pinned "$mesen" "$(awk '$1 == "mesen_libretro.so" {print $2}' "$mesen_build/provenance.txt")" &&
    [[ -r $mesen_build/$mesen_source ]]
}
mesen_built || bash "$root/tools/mesen.sh" linux-x64
if ! mesen_built; then
  echo "The Linux x86-64 Mesen core in $mesen_build does not match its provenance.txt." >&2
  exit 1
fi
mesen_sha256=$(shasum -a 256 "$mesen" | cut -d' ' -f1)

bsnes_commit=$(sed -n 's/^commit=//p' "$root/tools/bsnes.sh")
bsnes_source="bsnes-${bsnes_commit:0:7}.tar.gz"
bsnes_build="$root/build/bsnes/linux-x64"
bsnes="$bsnes_build/bsnes_libretro.so"
bsnes_built() {
  grep -qxF "recipe $(shasum -a 256 "$root/tools/bsnes.sh" | cut -d' ' -f1)" "$bsnes_build/provenance.txt" 2>/dev/null &&
  grep -qxF "source https://github.com/libretro/bsnes-libretro.git commit $bsnes_commit" "$bsnes_build/provenance.txt" 2>/dev/null &&
    pinned "$bsnes" "$(awk '$1 == "bsnes_libretro.so" {print $2}' "$bsnes_build/provenance.txt")" &&
    pinned "$bsnes_build/$bsnes_source" "$(awk -v source="$bsnes_source" '$1 == source {print $2}' "$bsnes_build/provenance.txt")"
}
bsnes_built || bash "$root/tools/bsnes.sh" linux-x64
if ! bsnes_built; then
  echo "The Linux x86-64 bsnes core and source in $bsnes_build do not match provenance.txt." >&2
  exit 1
fi

tia=${ARCADARY_LINUX_TIA:-$(bash "$root/tools/fetch.sh" cores/linux-x64/tia_libretro.so)}
tia_sha256=0f5af470c52a72113c3d3265d1b95a2974197f02fbc215e4b9b8d375ab61ea21
if ! pinned "$tia" "$tia_sha256"; then
  echo 'Missing or unexpected Linux x86-64 Tia core. Set ARCADARY_LINUX_TIA to the pinned local build.' >&2
  exit 1
fi

tia_upstream_path=build/downloads/tia-6ae5bf9-upstream.tar.gz
tia_source_sha256=$(awk -F '\t' -v path="$tia_upstream_path" '$1 == path { print $3 }' "$root/tools/downloads.tsv")
if [[ ! $tia_source_sha256 =~ ^[0-9a-f]{64}$ ]]; then
  echo 'The Tia corresponding source must be pinned in tools/downloads.tsv before packaging.' >&2
  exit 1
fi
tia_source=${ARCADARY_TIA_SOURCE:-$(bash "$root/tools/fetch.sh" "$tia_upstream_path")}
if ! pinned "$tia_source" "$tia_source_sha256"; then
  echo 'Missing or unexpected Tia source. Set ARCADARY_TIA_SOURCE to the pinned source archive.' >&2
  exit 1
fi

prosystem=${ARCADARY_LINUX_PROSYSTEM:-$(bash "$root/tools/fetch.sh" cores/linux-x64/prosystem_libretro.so)}
prosystem_sha256=5e11828417eaeafef64e842d6a1e2ddb8cd0b210b3daf7cba82d7a74b8efbe23
if ! pinned "$prosystem" "$prosystem_sha256"; then
  echo 'Missing or unexpected Linux x86-64 ProSystem core. Set ARCADARY_LINUX_PROSYSTEM to the pinned local build.' >&2
  exit 1
fi

prosystem_source=${ARCADARY_PROSYSTEM_SOURCE:-$(bash "$root/tools/fetch.sh" build/downloads/prosystem-8a88014-source.tar.gz)}
prosystem_source_sha256=23401c8b104ef24db111bbc4b13e37f224ffe16febfb89c704c70cdb269603bc
if ! pinned "$prosystem_source" "$prosystem_source_sha256"; then
  echo 'Missing or unexpected ProSystem source. Set ARCADARY_PROSYSTEM_SOURCE to the pinned source archive.' >&2
  exit 1
fi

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

dotnet new sln --format sln --name Arcadary.Client --output "$stage/client"
dotnet sln "$stage/client/Arcadary.Client.sln" add "$stage/client/Arcadary.Client.csproj"
"$godot" --headless --path "$stage/client" --export-release Linux "$stage/output/Arcadary.x86_64"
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
install -m 755 "$tia" "$stage/output/tia_libretro.so"
tia_root=tia-6ae5bf998fe7a7842294089db17fc86fd73db1f0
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
tia_archive=tia-6ae5bf9-source.tar.gz
COPYFILE_DISABLE=1 tar --no-xattrs -czf "$stage/output/$tia_archive" -C "$stage/tia-source" "$tia_root"
tia_archive_sha256=$(shasum -a 256 "$stage/output/$tia_archive" | awk '{ print $1 }')
install -m 755 "$prosystem" "$stage/output/prosystem_libretro.so"
install -m 644 "$prosystem_source" "$stage/output/prosystem-8a88014-source.tar.gz"
install -m 755 "$dav1d" "$stage/output/libdav1d.so.7"
mkdir "$stage/output/source"
cp "$mesen_build/$mesen_source" "$mesen_build/provenance.txt" "$root/tools/mesen.sh" "$stage/output/source/"
cp "$bsnes_build/$bsnes_source" "$root/tools/bsnes.sh" "$stage/output/source/"
cp "$bsnes_build/provenance.txt" "$stage/output/source/bsnes-provenance.txt"
printf '%s  %s\n' "$mesen_sha256" mesen_libretro.so "$tia_sha256" tia_libretro.so \
  "$tia_archive_sha256" "$tia_archive" \
  "$prosystem_sha256" prosystem_libretro.so \
  "$prosystem_source_sha256" prosystem-8a88014-source.tar.gz \
  "$(shasum -a 256 "$mesen_build/$mesen_source" | cut -d' ' -f1)" "source/$mesen_source" \
  "$(shasum -a 256 "$bsnes" | cut -d' ' -f1)" bsnes_libretro.so \
  "$(shasum -a 256 "$bsnes_build/$bsnes_source" | cut -d' ' -f1)" "source/$bsnes_source" \
  "$dav1d_sha256" libdav1d.so.7 > "$stage/output/SHA256SUMS"
{
  printf '%s\n%s\n\n' "Mesen ${mesen_commit:0:7} (GPL-3.0-or-later)" \
    "Built from https://github.com/libretro/Mesen commit $mesen_commit. Its source is in source/$mesen_source, built by source/mesen.sh as recorded in source/provenance.txt."
  cat "$root/docs/licenses/mesen-LICENSE.txt"
  printf '\n\n%s\n%s\n' "bsnes $(sed -n 's/^version //p' "$bsnes_build/provenance.txt") (GPL-3.0-or-later, ISC, MIT)" \
    "The corresponding source and build instructions are in source/$bsnes_source, source/bsnes.sh and source/bsnes-provenance.txt."
  for notice in bsnes-LICENSE bsnes-GPLv3 bsnes-SameBoy-LICENSE; do
    printf '\n\n'
    cat "$root/docs/licenses/$notice.txt"
  done
  printf '\n\n%s\n\n' 'dav1d 1.5.5 (BSD-2-Clause)'
  cat "$root/docs/licenses/dav1d.txt"
  printf '\n\n%s\n\n' 'Concentus 2.2.3 (BSD-3-Clause)'
  cat "$root/docs/licenses/Concentus.txt"
  for notice in tia-NOTICE tia-COPYING prosystem-NOTICE prosystem-LICENSE prosystem-CoreTone-LICENSE; do
    printf '\n\n'
    cat "$root/docs/licenses/$notice.txt"
  done
} > "$stage/output/THIRD_PARTY_NOTICES"

if [[ ${ARCADARY_INCLUDE_N64_PREVIEW:-0} == 1 ]]; then
  install -m 755 "$mupen_build/$mupen_library" "$stage/output/$mupen_library"
  cp "$mupen_build/$mupen_source" "$root/tools/mupen64plus.sh" "$stage/output/source/"
  cp "$mupen_provenance" "$stage/output/source/mupen64plus-provenance.txt"
  (
    cd "$stage/output"
    shasum -a 256 "$mupen_library" "source/$mupen_source" >> SHA256SUMS
  )
  {
    printf '\n\n%s\n%s\n\n' "Mupen64Plus-Next ${mupen_commit:0:7} (GPL-2.0)" \
      "The pinned source and build instructions are in source/$mupen_source, source/mupen64plus.sh and source/mupen64plus-provenance.txt. Component notices are in the source archive."
    tar -xOzf "$mupen_build/$mupen_source" "${mupen_source%.tar.gz}/LICENSE"
  } >> "$stage/output/THIRD_PARTY_NOTICES"
fi

if [[ ${ARCADARY_INCLUDE_PS1_PREVIEW:-0} == 1 ]]; then
  install -m 755 "$swanstation_build/$swanstation_library" "$stage/output/$swanstation_library"
  cp "$swanstation_build/$swanstation_source" "$root/tools/swanstation.sh" "$stage/output/source/"
  cp "$swanstation_provenance" "$stage/output/source/swanstation-provenance.txt"
  (
    cd "$stage/output"
    shasum -a 256 "$swanstation_library" "source/$swanstation_source" \
      source/swanstation.sh source/swanstation-provenance.txt >> SHA256SUMS
  )
  {
    printf '\n\n%s\n%s\n\n' "SwanStation ${swanstation_commit:0:7} (GPL-3.0)" \
      "The pinned SwanStation tree, build script and provenance are in source/$swanstation_source, source/swanstation.sh and source/swanstation-provenance.txt."
    tar -xOzf "$swanstation_build/$swanstation_source" "${swanstation_source%.tar.gz}/LICENSE"
    printf '\n\n%s\n\n' 'OpenBIOS fallback (MIT)'
    tar -xOzf "$swanstation_build/$swanstation_source" "${swanstation_source%.tar.gz}/dep/openbios/LICENSE.txt"
  } >> "$stage/output/THIRD_PARTY_NOTICES"
fi

cat > "$stage/output/launch.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)
data="${XDG_DATA_HOME:-$HOME/.local/share}/arcadary-upload"
mkdir -p "$data"
exec "$root/Arcadary.x86_64" --log-file "$data/godot.log" -- "--data=$data"
EOF
chmod +x "$stage/output/launch.sh"
COPYFILE_DISABLE=1 tar --no-xattrs -czf "$stage/$archive_name" -C "$stage/output" .
mv -f "$stage/$archive_name" "$root/build/$archive_name"
printf 'Packaged %s\n' "$root/build/$archive_name"
