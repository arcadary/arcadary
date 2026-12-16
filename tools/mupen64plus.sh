#!/usr/bin/env bash
set -euo pipefail

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
if [[ ${1:-} == --container ]]; then
    repository=$2
    commit=$3
    source_directory=$4
    image=$5
    checkpoint_patch=${6:-}
else
    pin=$(python3 "$script_dir/core-pins.py" build mupen64plus "${1:-}")
    IFS=$'\t' read -r repository commit source_directory image <<< "$pin"
fi
source_archive="$source_directory.tar.gz"
nasm_path=build/downloads/libmpv-linux/nasm-3.02.tar.xz

die() { echo "mupen64plus: $*" >&2; exit 1; }

build() {
    local target="$1" source="$2" work="$3" checkpoint_patch="$4" library jobs
    local options=(HAVE_THR_AL=1 LLE=1 HAVE_PARALLEL_RSP=0 HAVE_PARALLEL_RDP=0 "GIT_VERSION=+${commit:0:7}")
    cd "$work"
    tar -xf "$source"
    if [ -n "$checkpoint_patch" ]; then
        patch --batch -d "$source_directory" -p1 < "$checkpoint_patch"
    fi
    if [ "$target" = linux-x64 ]; then
        tar -xf /inputs/nasm-3.02.tar.xz
        (cd nasm-3.02 && ./configure && make -j"$(nproc)" nasm) > nasm.log 2>&1 ||
            { tail -30 nasm.log >&2; die "could not build NASM"; }
        options+=(platform=unix "NASM=$PWD/nasm-3.02/nasm")
        library=mupen64plus_next_libretro.so
        jobs=$(nproc)
    else
        pkg-config --exists libpng || die "the macOS build requires libpng on the pkg-config path"
        export CPATH="$(pkg-config --variable=includedir libpng)${CPATH:+:$CPATH}"
        options+=(platform=osx SYSTEM_LIBPNG=1 SYSTEM_ZLIB=1)
        library=mupen64plus_next_libretro.dylib
        jobs=$(sysctl -n hw.ncpu 2>/dev/null || echo 2)
    fi
    make -C "$source_directory" -j"$jobs" "${options[@]}" > make.log 2>&1 ||
        { tail -30 make.log >&2; die "could not build Mupen64Plus-Next"; }
    mkdir output
    cp "$source_directory/$library" "$source" output/
    [ -z "$checkpoint_patch" ] || cp "$checkpoint_patch" output/
    {
        echo "target $target"
        echo "source $repository commit $commit"
        echo "options ${options[*]}"
        [ "$target" != linux-x64 ] || echo "image $image"
        (cd output && shasum -a 256 "$source_archive" "$library")
        [ -z "$checkpoint_patch" ] || (cd output && shasum -a 256 "$(basename "$checkpoint_patch")")
    } > output/provenance.txt
}

if [ "${1:-}" = --container ]; then
    build linux-x64 "/inputs/$source_archive" /work "$checkpoint_patch"
    exit
fi

target="${1:-}"
case "$target" in
    macos-arm64) [ "$(uname -sm)" = "Darwin arm64" ] || die "macos-arm64 needs an Apple Silicon Mac" ;;
    linux-x64) ;;
    *) die "usage: $0 macos-arm64|linux-x64 [--replay-checkpoints]" ;;
esac
root=$(cd "$script_dir/.." && pwd)
cache="${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/downloads/mupen64plus"
build_directory="$root/build/mupen64plus"
checkpoint_patch=
case "${2:-}" in
    --replay-checkpoints)
        checkpoint_patch="$script_dir/patches/mupen64plus-replay-checkpoints.patch"
        build_directory="$root/build/mupen64plus-checkpoints"
        ;;
    "") ;;
    *) die "usage: $0 macos-arm64|linux-x64 [--replay-checkpoints]" ;;
esac
destination="$build_directory/$target"
mkdir -p "$build_directory" "$cache"
tmp="$(mktemp -d "$build_directory/.build.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT

if [ ! -f "$cache/$source_archive" ]; then
    echo "mupen64plus: fetching $repository at $commit" >&2
    git init -q "$tmp/git"
    git -C "$tmp/git" fetch -q --depth 1 "$repository" "$commit"
    [ "$(git -C "$tmp/git" rev-parse 'FETCH_HEAD^{commit}')" = "$commit" ] || die "fetched the wrong commit"
    git -C "$tmp/git" archive --format=tar.gz --prefix="$source_directory/" \
        -o "$tmp/$source_archive" "$commit"
    mv "$tmp/$source_archive" "$cache/$source_archive"
fi

mkdir "$tmp/work"
if [ "$target" = linux-x64 ]; then
    nasm="$(bash "$script_dir/fetch.sh" "$nasm_path")"
    docker image inspect "$image" > /dev/null 2>&1 || docker pull --platform linux/amd64 "$image"
    mounts=(-v "$cache/$source_archive:/inputs/$source_archive:ro" -v "$nasm:/inputs/nasm-3.02.tar.xz:ro"
        -v "$tmp/work:/work" -v "$script_dir/mupen64plus.sh:/mupen64plus.sh:ro")
    container_patch=
    if [ -n "$checkpoint_patch" ]; then
        container_patch=/inputs/mupen64plus-replay-checkpoints.patch
        mounts+=(-v "$checkpoint_patch:$container_patch:ro")
    fi
    docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
        "${mounts[@]}" "$image" bash /mupen64plus.sh --container "$repository" "$commit" "$source_directory" "$image" "$container_patch"
else
    build "$target" "$cache/$source_archive" "$tmp/work" "$checkpoint_patch"
fi
mkdir -p "$destination"
mv "$tmp/work/output/"* "$destination/"
echo "mupen64plus: built $destination"
