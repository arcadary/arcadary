#!/usr/bin/env bash
# Replays the recordings of a read-only Verified library with the launcher's libretro host and the packaged cores.
# Usage: tools/test-library.sh [--container] --library PATH [--cores DIR] [--output DIR] [--system NAME] [--game NAME]
#        [--release SHA1] [--route NAME] [--chapter N]
# Without --cores it uses the cores in build/arcadary-linux-x64.tar.gz (mise run package). --container runs the check in
# the pinned Steam Runtime sniper SDK image, which must already be present locally: this never pulls it.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
container=0 library='' cores='' output="$root/build/library-check/$(date -u +%Y%m%dT%H%M%SZ)"
args=()
while (($#)); do
  case $1 in
    --container) container=1; shift ;;
    --library) library=$(cd -- "${2:?Pass a path after --library}" && pwd -P); shift 2 ;;
    --cores) cores=$(cd -- "${2:?Pass a path after --cores}" && pwd -P); shift 2 ;;
    --output) output=${2:?Pass a path after --output}; shift 2 ;;
    *) args+=("$1"); shift ;;
  esac
done
if [[ -z $library ]]; then
  echo 'Pass --library with the path of the Verified library.' >&2
  exit 2
fi

if [[ $(uname -s) == Darwin && $(uname -m) == arm64 ]]; then
  if [[ -z $cores ]] || ((container)); then
    echo 'On macOS arm64, pass --cores with local libretro dylibs and omit --container.' >&2
    exit 2
  fi
elif [[ $(uname -s) != Linux || $(uname -m) != x86_64 ]]; then
  echo 'test:library supports Linux x86-64 and macOS arm64.' >&2
  exit 2
fi

output=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$output")
temp=$(cd -- "${TMPDIR:-/tmp}" && pwd -P)
for scratch in "$output" "$temp"; do
  case "${scratch%/}/" in
    "${library%/}/"*) echo 'The report and temporary files must be outside the library.' >&2; exit 2 ;;
  esac
done
work=$(mktemp -d "$temp/arcadary-library-check.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
if [[ -z $cores ]]; then
  archive="$root/build/arcadary-linux-x64.tar.gz"
  if [[ ! -s $archive ]]; then
    echo "No packaged launcher at $archive. Run mise run package or pass --cores." >&2
    exit 2
  fi
  cores="$work/package"
  mkdir "$cores"
  # Both GNU tar and bsdtar accept exact member names via -T.
  tar -tzf "$archive" | sed -n '/_libretro[.]so$/p' > "$work/cores.txt" || exit 2
  if [[ ! -s $work/cores.txt ]]; then
    echo "No libretro cores in $archive. Run mise run package or pass --cores." >&2
    exit 2
  fi
  tar -xzf "$archive" -C "$cores" -T "$work/cores.txt" || exit 2
fi

dotnet build "$root/tools/library-check/Arcadary.LibraryCheck.csproj" -c Release --nologo -v quiet -o "$work/runner" > "$work/build.log" ||
  { cat "$work/build.log" >&2; exit 2; }
build=$(git -C "$root" describe --always --dirty 2>/dev/null || echo unknown)
check=(--library "$library" --cores "$cores" --output "$output" --build "$build" "${args[@]}")

if ((container)); then
  image=$(python3 "$root/tools/core-pins.py" build mesen linux-x64 | cut -f4)
  if ! docker image inspect "$image" > /dev/null 2>&1; then
    echo "The Steam Runtime SDK image $image is not present locally. Pull it first; this check never pulls." >&2
    exit 2
  fi
  runtime_dir=$(dotnet --list-runtimes | sed -n 's/^Microsoft\.NETCore\.App 10\..* \[\(.*\)\]$/\1/p' | tail -n 1)
  if [[ -z $runtime_dir ]]; then
    echo 'The runner requires an installed .NET 10 runtime.' >&2
    exit 2
  fi
  dotnet_root=$(realpath -e -- "$runtime_dir/../..")
  mkdir -p -- "$output"
  # Same paths inside and outside, so the report's rerun commands work on the host.
  docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
    -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
    -v "$dotnet_root:/opt/dotnet:ro" -v "$work:$work" -v "$library:$library:ro" -v "$cores:$cores:ro" -v "$output:$output" \
    "$image" /opt/dotnet/dotnet "$work/runner/Arcadary.LibraryCheck.dll" "${check[@]}"
else
  dotnet "$work/runner/Arcadary.LibraryCheck.dll" "${check[@]}"
fi
