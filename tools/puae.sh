#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 1 || $# -gt 2 || ! $1 =~ ^(macos-arm64|linux-x64)$ ]]; then
    echo "Usage: $0 macos-arm64|linux-x64 [/path/to/libretro-uae]" >&2
    exit 2
fi

target=$1
checkout=${2:-}
script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$script_dir/.." && pwd)
pin=$(python3 "$script_dir/core-pins.py" build puae "$target")
IFS=$'\t' read -r repository commit source_directory image <<< "$pin"
destination="$root/build/puae/$target"
mkdir -p "$root/build/puae"
scratch=$(mktemp -d "$root/build/puae/.build.XXXXXXXX")
trap 'rm -rf "$scratch"' EXIT
source_archive="$source_directory.tar.gz"
if [[ -f $script_dir/$source_archive && -z $checkout ]]; then
    cp "$script_dir/$source_archive" "$scratch/"
else
    revision=HEAD
    if [[ -z $checkout ]]; then
        checkout="$scratch/git"
        git init -q "$checkout"
        git -C "$checkout" fetch -q --depth 1 "$repository" "$commit"
        revision=FETCH_HEAD
    fi
    if [[ $(git -C "$checkout" rev-parse --verify "$revision^{commit}") != "$commit" ]]; then
        echo "Use a PUAE checkout at $commit from $repository." >&2
        exit 1
    fi
    git -C "$checkout" archive --format=tar.gz --prefix="$source_directory/" -o "$scratch/$source_archive" "$commit"
fi
tar -xzf "$scratch/$source_archive" -C "$scratch"
work="$scratch/$source_directory"
# Exact savestates: see the comments in the patch and docs/development.md.
patch_file="$script_dir/patches/puae-exact-savestates.patch"
patch -d "$work" -p1 -s < "$patch_file"
# The core embeds __DATE__ and __TIME__: build at the commit's time so the binary reproduces.
source_date=$(python3 -c 'import sys, tarfile; print(tarfile.open(sys.argv[1]).next().mtime)' "$scratch/$source_archive")
version="${commit:0:7}.arc1"

case "$target" in
    macos-arm64)
        if [[ $(uname -sm) != "Darwin arm64" ]]; then
            echo "The macos-arm64 build needs an Apple Silicon Mac." >&2
            exit 1
        fi
        SOURCE_DATE_EPOCH=$source_date make -C "$work" -j"$(sysctl -n hw.ncpu)" platform=osx "GIT_VERSION=$version"
        library=puae_libretro.dylib
        ;;
    linux-x64)
        docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
            --env SOURCE_DATE_EPOCH="$source_date" --volume "$work:/work" --workdir /work "$image" bash -c \
            'make -j8 platform=unix "GIT_VERSION=$1"' -- "$version"
        library=puae_libretro.so
        sha256=$(python3 "$script_dir/core-pins.py" release puae linux-x64)
        printf '%s  %s\n' "$sha256" "$work/$library" | shasum -a 256 -c --status || {
            echo "The Linux PUAE build differs from the approved release checksum." >&2
            exit 1
        }
        ;;
esac

mkdir -p "$destination"
install -m 755 "$work/$library" "$destination/$library"
cp "$scratch/$source_archive" "$work/COPYING" "$patch_file" "$destination/"
(
    cd "$destination"
    printf 'source %s commit %s\n' "$repository" "$commit"
    printf 'target %s\n' "$target"
    if [[ $target == linux-x64 ]]; then printf 'image %s\n' "$image"; fi
    shasum -a 256 "$library" "$source_archive" "$(basename "$patch_file")"
) > "$destination/provenance.txt"
printf 'Built %s/%s\n' "$destination" "$library"
