#!/usr/bin/env bash
# Installs a packaged release from stdin on the target. tools/deploy.sh runs it over SSH;
# tools/test-deploy.sh runs it against a temporary home.
# Usage: install-release.sh <sha256> < archive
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
native_libraries=(./{mesen,bsnes,sameboy,tia,prosystem,blastem,mupen64plus_next,swanstation,flycast,puae,vice_x64sc,arcade}_libretro.so ./libdav1d.so.7)
for library in "${native_libraries[@]}"; do
  if [[ ! -s $library ]]; then
    echo "The package is missing $library." >&2
    exit 1
  fi
done
dependencies=$(ldd "${native_libraries[@]}")
if grep -F 'not found' <<< "$dependencies"; then exit 1; fi
timeout 30s ./Arcadary.x86_64 --headless --quit-after 3 --log-file "$stage/godot.log" -- "--data=$stage/smoke" > "$stage/startup.log" 2>&1 || {
  cat "$stage/startup.log" >&2
  exit 1
}
if grep -E '(^ERROR:|Unhandled exception|SCRIPT ERROR:)' "$stage/startup.log"; then exit 1; fi

cd "$root"
# Serialize activation and cleanup, including concurrent SSH deployments.
exec 9<.
flock -x 9
release="release-${1:0:12}"
[[ $release =~ ^release-[0-9a-f]{12}$ && ! -L $release ]] || exit 1
mv -Tn "$stage/app" "$release"
if [[ -d $stage/app ]]; then
  (cd "$release" && sha256sum --quiet -c "$stage/app/SHA256SUMS")
fi
ln -s "$release" "$stage/current"
mv -Tf "$stage/current" "$root/current"
printf 'Installed %s/current/launch.sh\n' "$root"

# Only prune complete installer-owned bundles after the new current link is live.
running=$(readlink /proc/[0-9]*/exe 2>/dev/null || true)
for dir in release-*; do
  [[ $dir =~ ^release-[0-9a-f]{12}$ && -d $dir && ! -L $dir ]] || continue
  [[ $dir != "$release" && $running != *"$root/$dir/"* ]] || continue
  [[ -f $dir/Arcadary.x86_64 && -f $dir/Arcadary.pck && -f $dir/launch.sh ]] || continue
  rm -rf --one-file-system -- "$dir"
done
