#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
if [[ ! -f "$root/client/project.godot" ]]; then
  echo 'The Godot project is pending (client/project.godot).' >&2
  exit 1
fi

if [[ -n ${GODOT_BIN:-} ]]; then
  godot=$GODOT_BIN
else
  godot=$(command -v godot || command -v Godot) || {
    echo 'Godot is unavailable. Set GODOT_BIN to an installed executable.' >&2
    exit 1
  }
fi

data="$root/build/run-data"
mkdir -p "$data"
dotnet build "$root/client/Arcadary.Client.csproj" --nologo
exec env XDG_DATA_HOME="$data/data" XDG_CONFIG_HOME="$data/config" XDG_CACHE_HOME="$data/cache" \
  "$godot" --path "$root/client" --log-file "$data/godot.log" -- "--data=$data"
