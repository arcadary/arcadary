#!/usr/bin/env bash
# Installs a packaged release from stdin on the target. tools/deploy.sh runs it over SSH;
# tools/test-deploy.sh runs it against a temporary home.
# Usage: install-release.sh <sha256> [--device|--private-c64] < archive
set -euo pipefail
root="$HOME/.local/opt/arcadary-upload"
mkdir -p "$root"
stage=$(mktemp -d "$root/.stage.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT
test "$(uname -m)" = x86_64

cat > "$stage/package.tar.gz"
printf '%s  %s\n' "$1" "$stage/package.tar.gz" | sha256sum --quiet -c -
mkdir "$stage/app"
tar -xzf "$stage/package.tar.gz" -C "$stage/app"
cd "$stage/app"
sha256sum --quiet -c SHA256SUMS
mode=${2:-}
if [[ ( $mode == --device || $mode == --private-c64 ) ]] &&
   [[ ! -s ./mupen64plus_next_libretro.so || ! -s ./swanstation_libretro.so ]]; then
  echo 'The private device preview needs both the Nintendo 64 and PlayStation cores.' >&2
  exit 1
fi
if [[ $mode == --private-c64 ]]; then
  test -s ./vice_x64sc_libretro.so
elif [[ -e ./vice_x64sc_libretro.so ]]; then
  echo 'VICE requires the private C64 installation mode.' >&2
  exit 1
fi
native_libraries=(./mesen_libretro.so ./bsnes_libretro.so ./sameboy_libretro.so ./tia_libretro.so ./prosystem_libretro.so ./libdav1d.so.7)
if [[ -f ./mupen64plus_next_libretro.so ]]; then native_libraries+=(./mupen64plus_next_libretro.so); fi
if [[ -f ./swanstation_libretro.so ]]; then native_libraries+=(./swanstation_libretro.so); fi
if [[ $mode == --private-c64 ]]; then native_libraries+=(./vice_x64sc_libretro.so); fi
dependencies=$(ldd "${native_libraries[@]}")
if grep -F 'not found' <<< "$dependencies"; then exit 1; fi
timeout 30s ./Arcadary.x86_64 --headless --quit-after 3 --log-file "$stage/godot.log" -- "--data=$stage/smoke" > "$stage/startup.log" 2>&1 || {
  cat "$stage/startup.log" >&2
  exit 1
}
if grep -E '(^ERROR:|Unhandled exception|SCRIPT ERROR:)' "$stage/startup.log"; then exit 1; fi

cd "$root"
release="release-${1:0:12}"
mv -Tn "$stage/app" "$release"
ln -s "$release" "$stage/current"
mv -Tf "$stage/current" "$root/current"
printf 'Installed %s/current/launch.sh\n' "$root"
