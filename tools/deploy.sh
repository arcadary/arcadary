#!/usr/bin/env bash
set -euo pipefail

mode=
if [[ ${1:-} == --device || ${1:-} == --private-c64 ]]; then
  mode=$1
  shift
fi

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
if [[ $mode == --private-c64 ]]; then
  archive="$root/build/arcadary-linux-x64-private-c64.tar.gz"
elif [[ $mode == --device ]]; then
  archive="$root/build/arcadary-linux-x64-private-device.tar.gz"
elif [[ ${ARCADARY_INCLUDE_PS1_PREVIEW:-0} == 1 ]]; then
  archive="$root/build/arcadary-linux-x64-private-ps1.tar.gz"
fi
checksum=$(shasum -a 256 < "$archive")
checksum=${checksum%% *}

remote=$(<"$root/tools/install-release.sh")
remote=${remote//\'/\'\\\'\'}
ssh -T -o ConnectTimeout=8 -o StrictHostKeyChecking=yes "$target" "bash -c '$remote' -- $checksum $mode" < "$archive"
