#!/usr/bin/env bash
# Ensures each named input from tools/downloads.tsv is in the Arcadary cache with its pinned SHA-256,
# downloading it when missing or different, and prints its absolute path.
#
#   tools/fetch.sh build/downloads/dav1d/dav1d-1.5.5.tar.xz ...
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
cache=${ARCADARY_CACHE:-$HOME/.cache/arcadary}

mkdir -p "$cache"
tmp=$(mktemp -d "$cache/.fetch.XXXXXX")
trap 'rm -rf "$tmp"' EXIT

matches() { [[ -f $1 ]] && printf '%s  %s\n' "$2" "$1" | shasum -a 256 -c --status; }

for path in "$@"; do
  row=$(awk -F'\t' -v path="$path" '$1 == path { print $2 "\t" $3 }' "$root/tools/downloads.tsv")
  [[ -n $row ]] || { echo "fetch: $path is not listed in tools/downloads.tsv" >&2; exit 1; }
  url=${row%%$'\t'*}
  sha256=${row#*$'\t'}
  file="$cache/$path"
  if ! matches "$file" "$sha256"; then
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
