#!/usr/bin/env bash
set -euo pipefail

commit=631f0fb31b809e0f889d7c551fe695788e39c1d3
source_directory="SwanStation-${commit:0:7}"
image="registry.gitlab.steamos.cloud/steamrt/sniper/sdk@sha256:bb30053d3cd19d35c76ae69b2790dbaa1430448006f8240cb6d7e723f2d1940e"

if [[ $# != 2 || ! $1 =~ ^(macos-arm64|linux-x64)$ ]]; then
    echo "Usage: $0 macos-arm64|linux-x64 <local SwanStation Git checkout>" >&2
    exit 2
fi

target=$1
source_checkout=$2
root=$(cd "$(dirname "$0")/.." && pwd)
destination="$root/build/swanstation/$target"
mkdir -p "$root/build/swanstation"
scratch=$(mktemp -d "$root/build/swanstation/.build.XXXXXXXX")
trap 'rm -rf "$scratch"' EXIT

if ! git -C "$source_checkout" cat-file -e "$commit^{commit}" 2>/dev/null; then
    echo "The local SwanStation checkout needs commit $commit." >&2
    exit 1
fi
git -C "$source_checkout" archive --format=tar.gz --prefix="$source_directory/" \
    -o "$scratch/$source_directory.tar.gz" "$commit"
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
        docker image inspect "$image" >/dev/null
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
    printf 'source https://github.com/libretro/swanstation.git commit %s\n' "$commit"
    printf 'target %s\n' "$target"
    if [[ $target == linux-x64 ]]; then printf 'image %s\n' "$image"; fi
    shasum -a 256 "$library" "$source_directory.tar.gz"
) > "$destination/provenance.txt"
printf 'Built %s/%s\n' "$destination" "$library"
