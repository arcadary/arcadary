#!/usr/bin/env bash
set -euo pipefail

build() {
    local source=$1 output=$2
    shift 2
    cmake -S "$source" -B "$output" -DCMAKE_BUILD_TYPE=Release \
        -DLIBRETRO=ON -DUSE_OPENGL=ON -DUSE_VULKAN=OFF -DUSE_DX11=OFF \
        -DUSE_HOST_LIBZIP=OFF -DUSE_OPENMP=OFF -DUSE_LUA=OFF -DUSE_BREAKPAD=OFF "$@"
    cmake --build "$output" --parallel "${ARCADARY_BUILD_JOBS:-8}"
}

if [[ ${1:-} == --container ]]; then
    export CCACHE_DISABLE=1
    build /work/source /work/native -G Ninja '-DCMAKE_SHARED_LINKER_FLAGS=-static-libgcc -static-libstdc++'
    exit
fi

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$script_dir/.." && pwd)
target=${1:-}
case "$target" in
    macos-arm64) [[ $(uname -sm) == 'Darwin arm64' ]]; library=flycast_libretro.dylib ;;
    linux-x64) library=flycast_libretro.so ;;
    windows-x64) [[ ${MSYSTEM:-} == MINGW64 ]]; library=flycast_libretro.dll ;;
    *) echo "Usage: $0 macos-arm64|linux-x64|windows-x64 [output-directory]" >&2; exit 2 ;;
esac
pin_target=$target
if [[ $target == windows-x64 ]]; then pin_target=linux-x64; fi
pin=$(python3 "$script_dir/core-pins.py" build flycast "$pin_target")
IFS=$'\t' read -r repository commit tree image <<< "$pin"
destination=${2:-"$root/build/flycast/$target"}
mkdir -p "$(dirname "$destination")"
destination="$(cd "$(dirname "$destination")" && pwd)/$(basename "$destination")"
work=$(mktemp -d "$(dirname "$destination")/.flycast.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
source_archive="$tree.tar.gz"
source="$work/source"
checkout="$work/checkout"

git init -q "$checkout"
git -C "$checkout" fetch -q --depth 1 "$repository" "$commit"
[[ $(git -C "$checkout" rev-parse 'FETCH_HEAD^{commit}') == "$commit" ]]
git -C "$checkout" checkout -q --detach "$commit"
submodules=(core/deps/asio core/deps/libchdr core/deps/tinygettext core/deps/xbyak)
git -C "$checkout" submodule update --init --recursive --depth 1 --jobs 4 -- "${submodules[@]}"

# Exclude upstream media fixtures. Export tracked files from each exact gitlink.
mkdir "$source"
git -C "$checkout" archive "$commit" -- . ':(exclude)tests' | tar -xf - -C "$source"
export_checkout() {
    local prefix=$1
    mkdir -p "$source/$prefix"
    git -C "$checkout/$prefix" archive HEAD | tar -xf - -C "$source/$prefix"
}
for module in "${submodules[@]}" core/deps/tinygettext/external/tinycmmc; do
    export_checkout "$module"
done
test -s "$source/LICENSE"
test -z "$(find "$source" \( -iname '*.gdi' -o -iname '*.cdi' -o -iname '*.chd' -o -iname '*.rom' \) -print)"
mv "$source" "$work/$tree"
COPYFILE_DISABLE=1 tar -czf "$work/$source_archive" -C "$work" "$tree"
mv "$work/$tree" "$source"

case "$target" in
    macos-arm64) build "$source" "$work/native" -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_POLICY_VERSION_MINIMUM=3.5 ;;
    windows-x64)
        build "$source" "$work/native" -G Ninja -DCMAKE_POLICY_VERSION_MINIMUM=3.5 \
            '-DCMAKE_SHARED_LINKER_FLAGS=-static-libgcc -static-libstdc++'
        ;;
    linux-x64)
        docker image inspect "$image" >/dev/null 2>&1 || docker pull --platform linux/amd64 "$image"
        docker run --rm --pull never --platform linux/amd64 --network none --user "$(id -u):$(id -g)" \
            -v "$work:/work" -v "$script_dir/flycast.sh:/flycast.sh:ro" "$image" bash /flycast.sh --container
        ;;
esac
mkdir -p "$destination"
install -m 755 "$work/native/$library" "$destination/$library"
cp "$work/$source_archive" "$source/LICENSE" "$destination/"
(
    cd "$destination"
    printf 'source %s commit %s\n' "$repository" "$commit"
    printf 'target %s\n' "$target"
    if [[ $target == linux-x64 ]]; then printf 'image %s\n' "$image"; fi
    git -C "$checkout" submodule status --recursive -- "${submodules[@]}"
    shasum -a 256 "$library" "$source_archive"
) > "$destination/provenance.txt"
printf 'Built %s/%s\n' "$destination" "$library"
