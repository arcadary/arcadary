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
local_dav1d="$root/build/dav1d/macos-arm64/libdav1d.dylib"
if [[ -z ${ARCADARY_DAV1D:-} && -f $local_dav1d ]]; then
  export ARCADARY_DAV1D="$local_dav1d"
fi
case "$(uname -sm)" in
  'Darwin arm64')
    local_mupen="$root/build/mupen64plus/macos-arm64/mupen64plus_next_libretro.dylib"
    local_flycast="$root/build/flycast/macos-arm64/flycast_libretro.dylib"
    local_swanstation="$root/build/swanstation/macos-arm64/swanstation_libretro.dylib"
    local_sameboy="$root/build/sameboy/macos-arm64/sameboy_libretro.dylib"
    local_puae="$root/build/puae/macos-arm64/puae_libretro.dylib"
    local_mame="$root/build/mame/macos-arm64/arcade_libretro.dylib"
    local_blastem="$root/build/blastem/macos-arm64/blastem_libretro.dylib"
    ;;
  'Linux x86_64')
    local_mupen="$root/build/mupen64plus/linux-x64/mupen64plus_next_libretro.so"
    local_flycast="$root/build/flycast/linux-x64/flycast_libretro.so"
    local_swanstation="$root/build/swanstation/linux-x64/swanstation_libretro.so"
    local_sameboy="$root/build/sameboy/linux-x64/sameboy_libretro.so"
    local_puae="$root/build/puae/linux-x64/puae_libretro.so"
    local_mame="$root/build/mame/linux-x64/arcade_libretro.so"
    local_blastem="$root/build/blastem/linux-x64/blastem_libretro.so"
    ;;
  *)
    local_mupen=""
    local_flycast=""
    local_swanstation=""
    local_sameboy=""
    local_puae=""
    local_mame=""
    local_blastem=""
    ;;
esac
if [[ -z ${ARCADARY_MUPEN64PLUS:-} && -f $local_mupen ]]; then
  export ARCADARY_MUPEN64PLUS="$local_mupen"
fi
if [[ -z ${ARCADARY_FLYCAST:-} && -f $local_flycast ]]; then
  export ARCADARY_FLYCAST="$local_flycast"
fi
if [[ -z ${ARCADARY_SWANSTATION:-} && -f $local_swanstation ]]; then
  export ARCADARY_SWANSTATION="$local_swanstation"
fi
if [[ -z ${ARCADARY_PUAE:-} && -f $local_puae ]]; then
  export ARCADARY_PUAE="$local_puae"
fi
if [[ -z ${ARCADARY_MAME:-} && -f $local_mame ]]; then
  export ARCADARY_MAME="$local_mame"
fi
if [[ -z ${ARCADARY_BLASTEM:-} && -f $local_blastem ]]; then
  export ARCADARY_BLASTEM="$local_blastem"
fi
cached_core() {
  local pin path
  pin=$(python3 "$root/tools/core-pins.py" binary "$1" macos-arm64) || return
  IFS=$'\t' read -r path _ <<< "$pin"
  bash "$root/tools/fetch.sh" --offline "$path"
}
if [[ -z ${ARCADARY_SAMEBOY:-} && -f $local_sameboy ]]; then
  export ARCADARY_SAMEBOY="$local_sameboy"
fi
if [[ $(uname -s) == Darwin && $(uname -m) == arm64 ]]; then
  local_bsnes="$root/build/bsnes/macos-arm64/bsnes_libretro.dylib"
  if [[ -z ${ARCADARY_BSNES:-} && -f $local_bsnes ]]; then
    export ARCADARY_BSNES="$local_bsnes"
  fi
  if [[ -z ${ARCADARY_TIA:-} ]] &&
    local_tia=$(cached_core tia 2>/dev/null); then
    export ARCADARY_TIA="$local_tia"
  fi
  if [[ -z ${ARCADARY_PROSYSTEM:-} ]] &&
    local_prosystem=$(cached_core prosystem 2>/dev/null); then
    export ARCADARY_PROSYSTEM="$local_prosystem"
  fi
fi
dotnet build "$root/client/Arcadary.Client.csproj" --nologo
exec env XDG_DATA_HOME="$data/data" XDG_CONFIG_HOME="$data/config" XDG_CACHE_HOME="$data/cache" \
  "$godot" --path "$root/client" --log-file "$data/godot.log" -- "--data=$data"
