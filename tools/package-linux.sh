#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
dav1d=${ARCADARY_LINUX_DAV1D:-"$root/build/dav1d/linux-x64/libdav1d.so.7"}
dav1d_provenance="$(dirname "$dav1d")/provenance.txt"
if [[ ! -r $dav1d || ! -s $dav1d_provenance ]]; then
  echo 'Missing Linux x86-64 dav1d library or provenance.txt. Run `mise run dav1d -- linux-x64`.' >&2
  exit 1
fi
dav1d_sha256=$(awk '$1 == "libdav1d.so.7" { print $2 }' "$dav1d_provenance")
if [[ ! $dav1d_sha256 =~ ^[0-9a-f]{64}$ ]] || ! printf '%s  %s\n' "$dav1d_sha256" "$dav1d" | shasum -a 256 -c --status; then
  echo 'Linux dav1d library does not match provenance.txt. Run `mise run dav1d -- linux-x64`.' >&2
  exit 1
fi
dav1d_source="${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/downloads/dav1d/dav1d-1.5.5.tar.xz"
dav1d_source_sha256=ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e
if [[ ! -r $dav1d_source ]] || ! printf '%s  %s\n' "$dav1d_source_sha256" "$dav1d_source" | shasum -a 256 -c --status; then
  echo 'Missing or unexpected pinned dav1d-1.5.5 source archive for the license notice.' >&2
  exit 1
fi

archive=${GODOT_EXPORT_TEMPLATES:-"$HOME/.cache/arcadary/build/downloads/Godot_v4.7.1-stable_mono_export_templates.tpz"}
if [[ ! -f $archive ]]; then
  echo "Missing Godot 4.7.1 .NET export templates. Set GODOT_EXPORT_TEMPLATES to the cached .tpz." >&2
  exit 1
fi

mesen=${ARCADARY_LINUX_MESEN:-"$HOME/.cache/arcadary/cores/linux-x64/mesen_libretro.so"}
mesen_sha256=552f8ab6ac1fd08bd555f589eb999be73a469c79ccfa929f884adb2cf3366b43
if [[ ! -r $mesen ]] || ! printf '%s  %s\n' "$mesen_sha256" "$mesen" | shasum -a 256 -c --status; then
  echo 'Missing or unexpected Linux x86-64 Mesen core. Set ARCADARY_LINUX_MESEN to the pinned local build.' >&2
  exit 1
fi

godot=${GODOT_BIN:-$(command -v Godot || command -v godot)}
mkdir -p "$root/build"
stage=$(mktemp -d "$root/build/package.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT

rsync -a --exclude=.godot --exclude=bin --exclude=obj "$root/client" "$root/core" "$stage/"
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
printf '%s  mesen_libretro.so\n' "$mesen_sha256" > "$stage/output/mesen.sha256"
install -m 755 "$dav1d" "$stage/output/libdav1d.so.7"
printf '%s  libdav1d.so.7\n' "$dav1d_sha256" > "$stage/output/dav1d.sha256"
{
  printf 'dav1d 1.5.5\n\n'
  tar -xOf "$dav1d_source" dav1d-1.5.5/COPYING
  printf '\nConcentus 2.2.3\n\n'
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
