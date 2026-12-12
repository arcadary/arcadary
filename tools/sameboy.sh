#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 || $1 != linux-x64 ]]; then
    echo "Usage: $0 linux-x64" >&2
    exit 2
fi

script_dir=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$script_dir/.." && pwd)
target=$1
core_pin=$(python3 "$script_dir/core-pins.py" build sameboy "$target")
IFS=$'\t' read -r repository commit source_directory image <<< "$core_pin"
tool_pin=$(python3 "$script_dir/core-pins.py" build-tool sameboy rgbds "$target")
IFS=$'\t' read -r rgbds_repository rgbds_commit <<< "$tool_pin"
rgbds_directory="rgbds-${rgbds_commit:0:7}"
cache="$root/build/sameboy-source-cache"
destination="$root/build/sameboy/$target"
mkdir -p "$root/build/sameboy" "$cache"
scratch=$(mktemp -d "$root/build/sameboy/.build.XXXXXXXX")
trap 'rm -rf "$scratch"' EXIT

source_archive() {
    local remote=$1 revision=$2 directory=$3
    shift 3
    local supplied="$script_dir/$directory.tar.gz" cached="$cache/$directory.tar.gz"
    if [[ -f $supplied ]]; then
        cp "$supplied" "$scratch/$directory.tar.gz"
    elif [[ -f $cached ]]; then
        cp "$cached" "$scratch/$directory.tar.gz"
    else
        local checkout="$scratch/$directory.git"
        git -C "$scratch" init -q "$checkout"
        git -C "$checkout" fetch -q --depth 1 "$remote" "$revision"
        if [[ $(git -C "$checkout" rev-parse 'FETCH_HEAD^{commit}') != "$revision" ]]; then
            echo "sameboy: wrong source commit from $remote" >&2
            exit 1
        fi
        git -C "$checkout" archive --format=tar.gz --prefix="$directory/" \
            -o "$scratch/$directory.tar.gz" "$revision" -- . "$@"
        cp "$scratch/$directory.tar.gz" "$cached"
    fi
    if [[ $(gzip -dc "$scratch/$directory.tar.gz" | git get-tar-commit-id) != "$revision" ]]; then
        echo "sameboy: wrong source archive for $directory" >&2
        exit 1
    fi
}

# The upstream CI directory contains prebuilt game test fixtures unrelated to the core.
source_archive "$repository" "$commit" "$source_directory" ':(exclude).github'
source_archive "$rgbds_repository" "$rgbds_commit" "$rgbds_directory" ':(exclude)test'
docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
    -v "$scratch:/output" "$image" bash -eu -o pipefail -c '
        export LC_ALL=C
        build=$(mktemp -d)
        tar -xzf "/output/$1.tar.gz" -C "$build"
        tar -xzf "/output/$2.tar.gz" -C "$build"
        # The SDK cannot pass the parallel make jobserver through GCC’s LTO linker.
        make -s -C "$build/$2" -j"$(nproc)" CXXFLAGS="-O3 -DNDEBUG" rgbasm rgblink rgbgfx
        export PATH="$build/$2:$PATH"
        make -s -C "$build/$1" -j"$(nproc)" bootroms
        # Match SameBoy’s own Makefile for its four-byte format tags and flattened
        # stereo initializers. Keep -Wall and all other diagnostics in the libretro build.
        CFLAGS="-Wno-multichar -Wno-missing-braces" make -s -C "$build/$1/libretro" -j"$(nproc)" platform=unix \
            BOOTROMS_DIR="$build/$1/build/bin/BootROMs" "GIT_VERSION=+$3"
        library="$build/$1/sameboy_libretro.so"
        highest=$(objdump -T "$library" | grep -oE "GLIBC_[0-9.]+" | cut -d_ -f2 | sort -V | tail -1)
        if [[ $(printf "%s\n" "$highest" 2.31 | sort -V | tail -1) != 2.31 ]]; then
            echo "sameboy: unexpected GLIBC requirement $highest (maximum 2.31)" >&2
            exit 1
        fi
        install -m 755 "$library" /output/sameboy_libretro.so
        gcc --version | sed -n "1p" > /output/compiler.txt
        sed -n "s/^VERSION[[:space:]]*[:=]*[[:space:]]*//p" "$build/$1/version.mk" > /output/version.txt
    ' -- "$source_directory" "$rgbds_directory" "${commit:0:7}"

(
    cd "$scratch"
    printf 'source %s commit %s\n' "$repository" "$commit"
    printf 'target %s\nversion %s+%s\nimage %s\n' "$target" "$(cat version.txt)" "${commit:0:7}" "$image"
    printf 'rgbds %s commit %s\n' "$rgbds_repository" "$rgbds_commit"
    printf 'recipe %s\n' "$(shasum -a 256 "$script_dir/sameboy.sh" | cut -d ' ' -f1)"
    printf 'compiler %s\n' "$(cat compiler.txt)"
    shasum -a 256 sameboy_libretro.so "$source_directory.tar.gz" "$rgbds_directory.tar.gz"
) > "$scratch/provenance.txt"

mkdir -p "$destination"
mv -f "$scratch/sameboy_libretro.so" "$scratch/$source_directory.tar.gz" "$scratch/$rgbds_directory.tar.gz" "$scratch/provenance.txt" "$destination/"
printf 'Built %s/sameboy_libretro.so\n' "$destination"
