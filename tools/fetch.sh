#!/usr/bin/env bash
# Ensures each named input is in the Arcadary cache with its pinned SHA-256.
# Emulator pins come from emulator-cores.json and other inputs from downloads.tsv.
#
#   tools/fetch.sh build/downloads/dav1d/dav1d-1.5.5.tar.xz ...
set -euo pipefail

script_dir=$(cd "$(dirname "$0")" && pwd)
cache=${ARCADARY_CACHE:-$HOME/.cache/arcadary}

offline=0
if [[ ${1:-} == --offline ]]; then
  offline=1
  shift
fi
tmp=
trap 'if [[ -n $tmp ]]; then rm -rf "$tmp"; fi' EXIT

matches() { [[ -f $1 ]] && printf '%s  %s\n' "$2" "$1" | shasum -a 256 -c --status; }

for path in "$@"; do
  if ! row=$(python3 "$script_dir/core-pins.py" artifact "$path" 2>/dev/null); then
    row=$(awk -F'\t' -v path="$path" '$1 == path { print $2 "\t" $3 }' "$script_dir/downloads.tsv")
    [[ -n $row ]] || { echo "fetch: $path has no valid artifact pin" >&2; exit 1; }
  fi
  url=${row%%$'\t'*}
  sha256=${row#*$'\t'}
  file="$cache/$path"
  if ! matches "$file" "$sha256"; then
    if [[ $offline == 1 ]]; then
      echo "fetch: no cached copy of $path matching SHA-256 $sha256" >&2
      exit 1
    fi
    if [[ -z $tmp ]]; then
      mkdir -p "$cache"
      tmp=$(mktemp -d "$cache/.fetch.XXXXXX")
    fi
    echo "fetch: downloading $url" >&2
    mkdir -p "$(dirname "$file")"
    rm -rf "${tmp:?}"/*
    if [[ $url == *.zip ]]; then
      curl -fL --retry 2 -o "$tmp/download.zip" "$url"
      unzip -q -j "$tmp/download.zip" "$(basename "$path")" -d "$tmp"
    else
      curl -fL --retry 2 -o "$tmp/$(basename "$path")" "$url"
    fi
    if ! matches "$tmp/$(basename "$path")" "$sha256"; then
      echo "fetch: $url is not the pinned build of $path (expected SHA-256 $sha256)" >&2
      exit 1
    fi
    chmod a-w "$tmp/$(basename "$path")"
    mv -f "$tmp/$(basename "$path")" "$file"
  fi
  echo "$file"
done
