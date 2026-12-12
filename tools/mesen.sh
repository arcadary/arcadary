#!/usr/bin/env bash
set -euo pipefail

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
if [[ ${1:-} == --container ]]; then
    repository=$2
    commit=$3
    source_directory=$4
    image=$5
else
    pin=$(python3 "$script_dir/core-pins.py" build mesen "${1:-}")
    IFS=$'\t' read -r repository commit source_directory image <<< "$pin"
fi
source_archive="$source_directory.tar.gz"

die() { echo "mesen: $*" >&2; exit 1; }
hash_of() { shasum -a 256 "$1" | cut -d' ' -f1; }

build() {
    local target="$1" inputs="$2" work="$3" library highest dependencies
    cd "$work"
    tar -xzf "$inputs/$source_archive"
    if [ "$target" = linux-x64 ]; then
        library=mesen_libretro.so
        export CC=gcc CXX=g++ LDFLAGS="-static-libstdc++ -static-libgcc"
        make -C "$source_directory/Libretro" -j"$(nproc)" LTO="-flto=$(nproc)" LD="env -u MAKEFLAGS $CXX" > make.log 2>&1 ||
            { tail -30 make.log >&2; die "could not build Mesen"; }
        objdump -T "$source_directory/Libretro/$library" > symbols.txt
        highest="$(awk '/GLIBC_/ {while (match($0, /GLIBC_[0-9]+([.][0-9]+)+/)) {
                    print substr($0, RSTART + 6, RLENGTH - 6); $0 = substr($0, RSTART + RLENGTH)
                }}' symbols.txt | sort -V | tail -1)"
        [ -n "$highest" ] && [ "$(printf '%s\n' "$highest" 2.31 | sort -V | tail -1)" = 2.31 ] ||
            die "unexpected GLIBC requirement ${highest:-unknown} (maximum 2.31)"
        objdump -p "$source_directory/Libretro/$library" > dynamic.txt
        dependencies="$(awk '$1 == "NEEDED" && $2 !~ /^(libc[.]so[.]6|libm[.]so[.]6|libpthread[.]so[.]0|libdl[.]so[.]2|ld-linux-x86-64[.]so[.]2)$/ {print $2}' dynamic.txt)"
        [ -z "$dependencies" ] || die "unexpected dependencies $dependencies"
    else
        library=mesen_libretro.dylib
        export CC=/usr/bin/clang CXX=/usr/bin/clang++ ARCHFLAGS="-arch arm64"
        make -C "$source_directory/Libretro" platform=osx -j"$(sysctl -n hw.ncpu)" > make.log 2>&1 ||
            { tail -30 make.log >&2; die "could not build Mesen"; }
    fi
    mkdir -p output
    cp "$source_directory/Libretro/$library" "output/$library"
    cp "$inputs/$source_archive" "output/$source_archive"
    {
        echo "target $target"
        echo "source $repository commit $commit"
        echo "compiler $("$CXX" --version | sed -n '1p')"
        [ "$target" != linux-x64 ] || echo "image $image"
        echo "$source_archive $(hash_of "$inputs/$source_archive")"
        echo "$library $(hash_of "output/$library")"
    } > output/provenance.txt
}

if [ "${1:-}" = --container ]; then
    build linux-x64 /inputs /work
    exit
fi

target="${1:-}"
case "$target" in
    macos-arm64) [ "$(uname -sm)" = "Darwin arm64" ] || die "macos-arm64 needs an Apple Silicon Mac" ;;
    linux-x64) ;;
    *) die "usage: $0 macos-arm64|linux-x64" ;;
esac
root=$(cd "$script_dir/.." && pwd)
cache="${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/downloads/mesen"
destination="$root/build/mesen/$target"
mkdir -p "$root/build/mesen" "$cache"
tmp="$(mktemp -d "$root/build/mesen/.build.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/inputs" "$tmp/work"

if [ ! -f "$cache/$source_archive" ]; then
    echo "mesen: fetching $repository at $commit" >&2
    git init -q "$tmp/git"
    git -C "$tmp/git" fetch -q --depth 1 "$repository" "$commit"
    [ "$(git -C "$tmp/git" rev-parse 'FETCH_HEAD^{commit}')" = "$commit" ] || die "fetched the wrong commit"
    git -C "$tmp/git" archive --format=tar.gz --prefix="$source_directory/" -o "$tmp/$source_archive" "$commit"
    mv "$tmp/$source_archive" "$cache/$source_archive"
fi
cp "$cache/$source_archive" "$tmp/inputs/"

if [ "$target" = linux-x64 ]; then
    docker image inspect "$image" > /dev/null 2>&1 || docker pull --platform linux/amd64 "$image"
    docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
        -v "$tmp/inputs:/inputs:ro" -v "$tmp/work:/work" -v "$script_dir/mesen.sh:/mesen.sh:ro" \
        "$image" bash /mesen.sh --container "$repository" "$commit" "$source_directory" "$image"
else
    build "$target" "$tmp/inputs" "$tmp/work"
fi
rm -rf "$destination"
mkdir -p "$destination"
mv "$tmp/work/output/"* "$destination/"
echo "mesen: built $destination"
