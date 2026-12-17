#!/usr/bin/env bash
set -euo pipefail

target=${1:-${ARCADARY_DEPLOY_TARGET:-}}
if [[ -z $target ]]; then
  echo 'No deploy target. Set ARCADARY_DEPLOY_TARGET=user@host or run: mise run deploy -- user@host' >&2
  exit 2
fi
if [[ $# -gt 1 || ! $target =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.-]*@[a-zA-Z0-9][a-zA-Z0-9.-]*$ ]]; then
  echo 'Usage: mise run deploy [-- user@host]' >&2
  exit 2
fi

root=$(cd "$(dirname "$0")/.." && pwd)
archive="$root/build/arcadary-linux-x64.tar.gz"
checksum=$(shasum -a 256 < "$archive")
checksum=${checksum%% *}

remote=$(<"$root/tools/install-release.sh")
remote=${remote//\'/\'\\\'\'}
ssh -T -o ConnectTimeout=8 -o StrictHostKeyChecking=yes "$target" "bash -c '$remote' -- $checksum" < "$archive"
