#!/usr/bin/env bash
set -euo pipefail

repository=https://github.com/libretro/swanstation.git
commit=631f0fb31b809e0f889d7c551fe695788e39c1d3
source_directory="SwanStation-${commit:0:7}"
image="registry.gitlab.steamos.cloud/steamrt/sniper/sdk@sha256:bb30053d3cd19d35c76ae69b2790dbaa1430448006f8240cb6d7e723f2d1940e"

if [[ $# != 1 || ! $1 =~ ^(macos-arm64|linux-x64)$ ]]; then
    echo "Usage: $0 macos-arm64|linux-x64" >&2
    exit 2
fi

target=$1
root=$(cd "$(dirname "$0")/.." && pwd)
cache="${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/downloads/swanstation"
destination="$root/build/swanstation/$target"
mkdir -p "$root/build/swanstation" "$cache"
scratch=$(mktemp -d "$root/build/swanstation/.build.XXXXXXXX")
trap 'rm -rf "$scratch"' EXIT

if [[ ! -f $cache/$source_directory.tar.gz ]]; then
    echo "swanstation: fetching $repository at $commit" >&2
    git init -q "$scratch/git"
    git -C "$scratch/git" fetch -q --depth 1 "$repository" "$commit"
    if [[ $(git -C "$scratch/git" rev-parse 'FETCH_HEAD^{commit}') != "$commit" ]]; then
        echo "swanstation: fetched the wrong commit" >&2
        exit 1
    fi
    git -C "$scratch/git" archive --format=tar.gz --prefix="$source_directory/" \
        -o "$scratch/$source_directory.tar.gz" "$commit"
    mv "$scratch/$source_directory.tar.gz" "$cache/$source_directory.tar.gz"
fi
cp "$cache/$source_directory.tar.gz" "$scratch/"
tar -xzf "$scratch/$source_directory.tar.gz" -C "$scratch"
work="$scratch/$source_directory"

case "$target" in
    macos-arm64)
        if [[ $(uname -sm) != "Darwin arm64" ]]; then
            echo "The macos-arm64 build needs an Apple Silicon Mac." >&2
            exit 1
        fi
        make -C "$work" -f Makefile.libretro -j"$(sysctl -n hw.ncpu)" platform=osx arch=arm64 "GIT_VERSION=${commit:0:7}"
        library=swanstation_libretro.dylib
        ;;
    linux-x64)
        docker image inspect "$image" >/dev/null 2>&1 || docker pull --platform linux/amd64 "$image"
        docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
            --volume "$work:/work" --workdir /work "$image" bash -c \
            'make -f Makefile.libretro -j"$(nproc)" platform=unix "GIT_VERSION=$1"' -- "${commit:0:7}"
        library=swanstation_libretro.so
        ;;
esac

mkdir -p "$destination"
install -m 755 "$work/$library" "$destination/$library"
cp "$scratch/$source_directory.tar.gz" "$work/LICENSE" "$destination/"
(
    cd "$destination"
    printf 'source %s commit %s\n' "$repository" "$commit"
    printf 'target %s\n' "$target"
    if [[ $target == linux-x64 ]]; then printf 'image %s\n' "$image"; fi
    shasum -a 256 "$library" "$source_directory.tar.gz"
) > "$destination/provenance.txt"
printf 'Built %s/%s\n' "$destination" "$library"
