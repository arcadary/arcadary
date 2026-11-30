#!/usr/bin/env bash
set -euo pipefail

image="registry.gitlab.steamos.cloud/steamrt/sniper/sdk@sha256:bb30053d3cd19d35c76ae69b2790dbaa1430448006f8240cb6d7e723f2d1940e"
source_archive=dav1d-1.5.5.tar.xz
meson_archive=meson-1.11.2.tar.gz
nasm_archive=nasm-3.02.tar.xz

die() { echo "dav1d: $*" >&2; exit 1; }
hash_of() { shasum -a 256 "$1" | cut -d' ' -f1; }
verify() {
    [ -f "$1" ] || die "missing local input $1"
    [ "$(hash_of "$1")" = "$2" ] || die "SHA-256 mismatch for $1"
}

build() {
    local target="$1" inputs="$2" work="$3" library highest dependencies
    local options=(--buildtype=release -Ddefault_library=shared -Dbitdepths=8
        -Denable_tools=false -Denable_tests=false -Denable_examples=false --wrap-mode=nodownload)
    verify "$inputs/$source_archive" ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e
    verify "$inputs/$meson_archive" 698feae069cef3ecd4d7aaf281d7df359bdfcf555a9a1564383d3b913fa8a736
    cd "$work"
    tar -xf "$inputs/$source_archive"
    tar -xf "$inputs/$meson_archive"
    if [ "$target" = linux-x64 ]; then
        verify "$inputs/$nasm_archive" 87336eba53b4acfe917424ab5d500d2b0054d9f5148d35c2273ccf2cfb712f0d
        tar -xf "$inputs/$nasm_archive"
        (cd nasm-3.02 && ./configure && make -j"$(nproc)" nasm) > nasm.log 2>&1 ||
            { tail -30 nasm.log >&2; die "could not build NASM"; }
        export PATH="$PWD/nasm-3.02:$PATH"
        export CC=gcc
        library=libdav1d.so.7
    else
        export CC=/usr/bin/clang
        library=libdav1d.dylib
    fi
    command -v ninja >/dev/null || die "ninja is required on PATH"
    python3 meson-1.11.2/meson.py setup b dav1d-1.5.5 "${options[@]}"
    ninja -C b
    if [ "$target" = linux-x64 ]; then
        objdump -T "b/src/$library" > symbols.txt
        highest="$(awk '/GLIBC_/ {while (match($0, /GLIBC_[0-9]+([.][0-9]+)+/)) {
                    print substr($0, RSTART + 6, RLENGTH - 6); $0 = substr($0, RSTART + RLENGTH)
                }}' symbols.txt | sort -V | tail -1)"
        [ -n "$highest" ] && [ "$(printf '%s\n' "$highest" 2.31 | sort -V | tail -1)" = 2.31 ] ||
            die "unexpected GLIBC requirement ${highest:-unknown} (maximum 2.31)"
        objdump -p "b/src/$library" > dynamic.txt
        dependencies="$(awk '$1 == "NEEDED" && $2 !~ /^(libc[.]so[.]6|libm[.]so[.]6|libpthread[.]so[.]0|libdl[.]so[.]2)$/ {print $2}' dynamic.txt)"
        [ -z "$dependencies" ] || die "unexpected dependencies $dependencies"
        [ "$(awk '$1 == "SONAME" {print $2}' dynamic.txt)" = "$library" ] || die "unexpected SONAME"
    fi
    mkdir -p output
    cp -L "b/src/$library" "output/$library"
    {
        echo "target $target"
        echo "options ${options[*]}"
        "$CC" --version
        echo "ninja $(ninja --version): $(hash_of "$(command -v ninja)")"
        echo "python $(python3 --version): $(hash_of "$(command -v python3)")"
        echo "$source_archive $(hash_of "$inputs/$source_archive")"
        echo "$meson_archive $(hash_of "$inputs/$meson_archive")"
        if [ "$target" = linux-x64 ]; then
            echo "image $image"
            echo "$nasm_archive $(hash_of "$inputs/$nasm_archive")"
        fi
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
    linux-x64)
        command -v docker >/dev/null || die "Docker is required"
        docker info --format '{{.ServerVersion}}' >/dev/null || die "Docker daemon is unavailable"
        docker image inspect "$image" >/dev/null 2>&1 || die "pinned Steam Runtime SDK image is missing locally"
        ;;
    *) die "usage: $0 macos-arm64|linux-x64" ;;
esac
root="$(cd "$(dirname "$0")/.." && pwd)"
cache="${ARCADARY_CACHE:-$HOME/.cache/arcadary}/build/downloads"
destination="$root/build/dav1d/$target"
mkdir -p "$root/build/dav1d"
tmp="$(mktemp -d "$root/build/dav1d/.build.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/inputs" "$tmp/work"
cp "$cache/dav1d/$source_archive" "$cache/libmpv-linux/$meson_archive" "$tmp/inputs/"
if [ "$target" = linux-x64 ]; then
    cp "$cache/libmpv-linux/$nasm_archive" "$tmp/inputs/"
    docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
        -v "$tmp/inputs:/inputs:ro" -v "$tmp/work:/work" -v "$root/tools/dav1d.sh:/dav1d.sh:ro" \
        "$image" bash /dav1d.sh --container
else
    build "$target" "$tmp/inputs" "$tmp/work"
fi
mkdir -p "$destination"
mv "$tmp/work/output/"* "$destination/"
echo "dav1d: built $destination"
