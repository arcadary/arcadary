#!/usr/bin/env bash
set -euo pipefail

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
if [[ ${1:-} == --container ]]; then
    repository=$2
    commit=$3
    source_directory=$4
    image=$5
else
    pin=$(python3 "$script_dir/core-pins.py" build bsnes "${1:-}")
    IFS=$'\t' read -r repository commit source_directory image <<< "$pin"
fi
source_archive="$source_directory.tar.gz"

die() { echo "bsnes: $*" >&2; exit 1; }
hash_of() { shasum -a 256 "$1" | cut -d' ' -f1; }

build() {
    # Arcadary patch level 2: exact savestates on both targets (see the patch), larger coroutine
    # stacks on Linux.
    local target="$1" source="$2" work="$3" patch_file="$4" library compiler highest suffix="+${commit:0:7}.arc2"
    local recipe_hash version
    recipe_hash="$(hash_of "${BASH_SOURCE[0]}")"
    cd "$work"
    tar -xzf "$source"
    cd "$source_directory"
    patch -p1 -s < "$patch_file"
    version=$(sed -nE 's/^[[:space:]]*static const string Version[[:space:]]*=[[:space:]]*"([^"]+)";.*/\1/p' bsnes/emulator/emulator.hpp)
    [[ $version =~ ^[a-zA-Z0-9._+-]+$ ]] || die "could not read the pinned source version"
    if [ "$target" = linux-x64 ]; then
        library=bsnes_libretro.so
        compiler=g++
        # bsnes calls the managed frontend on its coroutine stack. A 32 KiB stack
        # can overflow during .NET JIT compilation on Linux x86-64.
        grep -Fq 'Size = 4_KiB * sizeof(void*)' bsnes/sfc/sfc.hpp || die "unexpected bsnes coroutine stack definition"
        sed -i 's/Size = 4_KiB \* sizeof(void\*)/Size = 64_KiB * sizeof(void*)/' bsnes/sfc/sfc.hpp
        make -j"$(nproc)" platform=unix GIT_VERSION="$suffix" CC=gcc CXX="$compiler" \
            LIBS="-static-libstdc++ -static-libgcc" > ../make.log 2>&1 ||
            { tail -30 ../make.log >&2; die "could not build bsnes"; }
        objdump -T "$library" > ../symbols.txt
        highest="$(awk '/GLIBC_/ {while (match($0, /GLIBC_[0-9]+([.][0-9]+)+/)) {
                    print substr($0, RSTART + 6, RLENGTH - 6); $0 = substr($0, RSTART + RLENGTH)
                }}' ../symbols.txt | sort -V | tail -1)"
        [ -n "$highest" ] && [ "$(printf '%s\n' "$highest" 2.31 | sort -V | tail -1)" = 2.31 ] ||
            die "unexpected GLIBC requirement ${highest:-unknown} (maximum 2.31)"
    else
        library=bsnes_libretro.dylib
        compiler=/usr/bin/clang++
        make -j"$(sysctl -n hw.ncpu 2>/dev/null || echo 2)" platform=osx GIT_VERSION="$suffix" \
            CC=/usr/bin/clang CXX="$compiler" fpic=-fPIC > ../make.log 2>&1 ||
            { tail -30 ../make.log >&2; die "could not build bsnes"; }
    fi
    mkdir ../output
    cp "$library" "$source" "$patch_file" ../output/
    {
        echo "target $target"
        echo "source $repository commit $commit"
        echo "version $version$suffix"
        echo "recipe $recipe_hash"
        echo "compiler $("$compiler" --version | sed -n '1p')"
        [ "$target" != linux-x64 ] || echo "image $image"
        echo "$source_archive $(hash_of "$source")"
        echo "$library $(hash_of "$library")"
        echo "patch $(basename "$patch_file") $(hash_of "$patch_file")"
    } > ../output/provenance.txt
}

if [ "${1:-}" = --container ]; then
    # Compile on the container filesystem. The bind mount receives only the finished artifacts.
    build_dir="$(mktemp -d)"
    build linux-x64 "/inputs/$source_archive" "$build_dir" /patches/bsnes-exact-savestates.patch
    cp -R "$build_dir/output" /work/output
    exit
fi

target="${1:-}"
case "$target" in
    macos-arm64) [ "$(uname -sm)" = "Darwin arm64" ] || die "macos-arm64 needs an Apple Silicon Mac" ;;
    linux-x64) ;;
    *) die "usage: $0 macos-arm64|linux-x64" ;;
esac
root=$(cd "$script_dir/.." && pwd)
cache="${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/downloads/bsnes"
destination="$root/build/bsnes/$target"
mkdir -p "$root/build/bsnes" "$cache"
tmp="$(mktemp -d "$root/build/bsnes/.build.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/work"

if [ ! -f "$cache/$source_archive" ]; then
    git init -q "$tmp/git"
    git -C "$tmp/git" fetch -q --depth 1 "$repository" "$commit"
    [ "$(git -C "$tmp/git" rev-parse 'FETCH_HEAD^{commit}')" = "$commit" ] || die "fetched the wrong commit"
    git -C "$tmp/git" archive --format=tar.gz --prefix="$source_directory/" \
        -o "$tmp/$source_archive" "$commit" -- . \
        ':(exclude)bsnes/gb/.github' ':(exclude)bsnes/target-bsnes/resource/system/ipl.rom'
    mv "$tmp/$source_archive" "$cache/$source_archive"
fi

if [ "$target" = linux-x64 ]; then
    docker image inspect "$image" > /dev/null 2>&1 || docker pull --platform linux/amd64 "$image"
    docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
        -v "$cache:/inputs:ro" -v "$tmp/work:/work" -v "$script_dir/bsnes.sh:/bsnes.sh:ro" \
        -v "$script_dir/patches:/patches:ro" \
        "$image" bash /bsnes.sh --container "$repository" "$commit" "$source_directory" "$image"
else
    build "$target" "$cache/$source_archive" "$tmp/work" "$script_dir/patches/bsnes-exact-savestates.patch"
fi
mkdir -p "$destination"
mv "$tmp/work/output/"* "$destination/"
echo "bsnes: built $destination"
