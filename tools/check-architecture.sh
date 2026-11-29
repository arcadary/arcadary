#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."
failed=0
fail() { echo "architecture: $*" >&2; failed=1; }

sources() { git ls-files --cached --others --exclude-standard -- "$@"; }

while IFS= read -r file; do
  case $file in client/*) continue ;; esac
  if grep -qE '^[[:space:]]*(global[[:space:]]+)?using[[:space:]]+(static[[:space:]]+)?Godot\b|GodotSharp|Godot\.NET\.Sdk' "$file"; then
    fail "$file uses Godot outside client/"
  fi
done < <(sources '*.cs' '*.csproj' '*.props' '*.targets')

while IFS= read -r file; do
  if grep -qE '<Compile[[:space:]]+Include="\.\.' "$file"; then
    fail "$file compiles files from another project; reference the project instead"
  fi
  case $file in client/*) ;; *)
    if grep -qE '<ProjectReference[^>]*client/' "$file"; then
      fail "$file references client/"
    fi ;;
  esac
done < <(sources '*.csproj' '*.props' '*.targets')

interop='NativeLibrary\.|delegate\*[[:space:]]*unmanaged|UnmanagedCallersOnly|Marshal\.'
while IFS= read -r file; do
  case $file in core/src/Libretro.cs | core/src/NesSession.cs | core/tests/*) continue ;; esac
  if grep -qE "$interop" "$file"; then
    fail "$file uses native interop outside the libretro host"
  fi
done < <(sources '*.cs')

while IFS= read -r file; do
  lines=$(wc -l < "$file")
  if (( lines > 600 )); then
    fail "$file has $lines lines (limit 600); split it by responsibility"
  elif (( lines > 400 )); then
    echo "architecture: warning: $file has $lines lines (aim for 400)" >&2
  fi
done < <(sources '*.cs')

while IFS= read -r file; do
  if grep -qE 'Thread\.Sleep|Task\.Delay\([[:space:]]*(TimeSpan\.From|[0-9])' "$file"; then
    fail "$file sleeps; use a fake clock or a synchronous step"
  fi
done < <(sources 'core/tests/*.cs' 'client/tests/*.cs')

instructions=$(cat AGENTS.md CLAUDE.md | wc -l)
if (( instructions > 80 )); then
  fail "AGENTS.md and CLAUDE.md have $instructions lines together (limit 80)"
fi

exit "$failed"
