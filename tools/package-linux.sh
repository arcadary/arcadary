#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
pinned() { [[ -r $1 ]] && printf '%s  %s\n' "$2" "$1" | shasum -a 256 -c --status; }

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
install -m 755 "$dav1d" "$stage/output/libdav1d.so.7"
mkdir "$stage/output/source"
cp "$mesen_build/$mesen_source" "$mesen_build/provenance.txt" "$root/tools/mesen.sh" "$stage/output/source/"
printf '%s  %s\n' "$mesen_sha256" mesen_libretro.so "$dav1d_sha256" libdav1d.so.7 > "$stage/output/SHA256SUMS"
{
  printf '%s\n%s\n\n' "Mesen ${mesen_commit:0:7} (GPL-3.0-or-later)" \
    "Built from https://github.com/libretro/Mesen commit $mesen_commit. Its source is in source/$mesen_source, built by source/mesen.sh as recorded in source/provenance.txt."
  cat "$root/docs/licenses/mesen-LICENSE.txt"
  printf '\n\n%s\n\n' 'dav1d 1.5.5 (BSD-2-Clause)'
  cat "$root/docs/licenses/dav1d.txt"
  printf '\n\n%s\n\n' 'Concentus 2.2.3 (BSD-3-Clause)'
  cat "$root/docs/licenses/Concentus.txt"
} > "$stage/output/THIRD_PARTY_NOTICES"

cat > "$stage/output/launch.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)
data="${XDG_DATA_HOME:-$HOME/.local/share}/arcadary-upload"
mkdir -p "$data"
exec "$root/Arcadary.x86_64" --log-file "$data/godot.log" -- "--data=$data"
EOF
chmod +x "$stage/output/launch.sh"
COPYFILE_DISABLE=1 tar --no-xattrs -czf "$stage/arcadary-linux-x64.tar.gz" -C "$stage/output" .
mv -f "$stage/arcadary-linux-x64.tar.gz" "$root/build/arcadary-linux-x64.tar.gz"
printf 'Packaged %s\n' "$root/build/arcadary-linux-x64.tar.gz"
