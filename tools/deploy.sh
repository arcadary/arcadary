#!/usr/bin/env bash
set -euo pipefail

target=${1:-deck@steammachine}
if [[ $# -gt 1 || ! $target =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.-]*@[a-zA-Z0-9][a-zA-Z0-9.-]*$ ]]; then
  echo 'Usage: mise run deploy [-- user@host]' >&2
  exit 2
fi

root=$(cd "$(dirname "$0")/.." && pwd)
archive="$root/build/arcadary-linux-x64.tar.gz"
checksum=$(shasum -a 256 < "$archive")
checksum=${checksum%% *}

remote=$(cat <<'EOF'
set -euo pipefail
root="$HOME/.local/opt/arcadary-upload"
mkdir -p "$root"
stage=$(mktemp -d "$root/.stage.XXXXXXXX")
trap 'rm -rf "$stage"' EXIT
test "$(uname -m)" = x86_64

cat > "$stage/package.tar.gz"
printf '%s  %s\n' "$1" "$stage/package.tar.gz" | sha256sum -c -
mkdir "$stage/app"
tar -xzf "$stage/package.tar.gz" -C "$stage/app"
cd "$stage/app"
sha256sum -c mesen.sha256 dav1d.sha256
dependencies=$(ldd ./mesen_libretro.so ./libdav1d.so.7)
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
EOF
)
remote=${remote//\'/\'\\\'\'}
ssh -T -o ConnectTimeout=8 -o StrictHostKeyChecking=yes "$target" "bash -c '$remote' -- $checksum" < "$archive"
