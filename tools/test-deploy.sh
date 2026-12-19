#!/usr/bin/env bash
# Runs the deploy's on-device install and startup check against the packaged archive, without SSH.
# Linux x86-64 runs it directly unless ARCADARY_DEPLOY_IMAGE selects a local Steam Runtime SDK image.
# Other hosts need a local Steam Runtime SDK image. This script never pulls one.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
archive="$root/build/arcadary-linux-x64.tar.gz"
checksum=$(shasum -a 256 < "$archive")
checksum=${checksum%% *}
home=$(mktemp -d "$root/build/test-deploy.XXXXXXXX")
trap 'rm -rf "$home"' EXIT

installs="$home/.local/opt/arcadary-upload"
old=release-111111111111
stale=release-222222222222
for dir in "$old" "$stale" release-manual; do
  mkdir -p "$installs/$dir"
  touch "$installs/$dir"/{Arcadary.x86_64,Arcadary.pck,launch.sh}
done
ln -s "$old" "$installs/current"
ln -s release-manual "$installs/release-333333333333"

if [[ -z ${ARCADARY_DEPLOY_IMAGE:-} && $(uname -s) == Linux && $(uname -m) == x86_64 ]]; then
  HOME=$home bash "$root/tools/install-release.sh" "$checksum" < "$archive"
else
  image=${ARCADARY_DEPLOY_IMAGE:-$(docker images registry.gitlab.steamos.cloud/steamrt/sniper/sdk -q 2>/dev/null | head -1)}
  if [[ -z $image ]]; then
    echo 'No local Steam Runtime SDK image. Pull registry.gitlab.steamos.cloud/steamrt/sniper/sdk or set ARCADARY_DEPLOY_IMAGE.' >&2
    exit 1
  fi
  docker run --rm -i --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
    -e HOME=/deploy-home -v "$home:/deploy-home" -v "$root/tools/install-release.sh:/install-release.sh:ro" \
    "$image" bash /install-release.sh "$checksum" < "$archive"
fi

release="$home/.local/opt/arcadary-upload/current"
[[ $(readlink "$release") == "release-${checksum:0:12}" ]]
[[ ! -e "$installs/$old" && ! -L "$installs/previous" ]]
[[ ! -e "$installs/$stale" && -f "$installs/release-manual/launch.sh" ]]
[[ -L "$installs/release-333333333333" ]]
launch="$release/launch.sh"
if [[ ! -x $launch ]]; then
  echo "The install did not produce $launch." >&2
  exit 1
fi
echo 'Deploy test passed.'
