#!/usr/bin/env bash
# Regression tests for setup.sh: runs it against fake engine zips in a throwaway folder.
# Needs python3; dotnet is stubbed so only the engine handling is exercised. Usage: bash tests/setup/test-setup.sh
set -uo pipefail
EXE=godot.linuxbsd.editor.double.x86_64.mono
SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)/setup.sh"
WORK="$(mktemp -d)"
ROOT="$WORK/opencw" ENGINE="$WORK/opencw/engine"
failures=0
trap 'rm -rf "$WORK"' EXIT

check() { if [ "$2" = 0 ]; then printf 'PASS %s\n' "$1"; else printf 'FAIL %s\n' "$1"; failures=$((failures+1)); fi; }
make_zip() {
    local src="$WORK/src-$1"; mkdir -p "$src"
    printf '%s' "$2" > "$src/${3:-$EXE}"
    [ -z "${4:-}" ] || { mkdir -p "$src/GodotSharp/Tools/nupkgs"; printf sdk > "$src/GodotSharp/Tools/nupkgs/Godot.NET.Sdk.$4.nupkg"; }
    (cd "$src" && python3 -m zipfile -c "$WORK/$1" .)
    echo "$WORK/$1"
}
write_sum() { echo "$(sha256sum "$2" | cut -d' ' -f1)  $(basename "$1")" > "$1.sha256"; }
run_setup() { local rc=0; HOME="$WORK" bash "$ROOT/setup.sh" --no-launch ${1:+"$1"} >"$WORK/last.log" 2>&1 || rc=$?; [ -z "${SETUP_TEST_DEBUG:-}" ] || cat "$WORK/last.log"; return $rc; }
engine_is() { [ "$(cat "$ENGINE/$EXE" 2>/dev/null)" = "$1" ] && [ ! -e "$ROOT/engine.staging" ] && [ ! -e "$ROOT/engine.previous" ]; }

mkdir -p "$WORK/Downloads" "$ROOT"
mkdir -p "$WORK/bin"
printf '#!/bin/sh\ncase "$1" in --list-sdks) echo "10.0.100 [/fake]" ;; --version) echo 10.0.100 ;; esac\n' > "$WORK/bin/dotnet"
chmod +x "$WORK/bin/dotnet"
printf '#!/bin/sh\nexit 0\n' > "$WORK/bin/cmake"
chmod +x "$WORK/bin/cmake"
export PATH="$WORK/bin:$PATH"
mkdir -p "$ROOT"
cp "$SCRIPT" "$ROOT/"

a=$(make_zip godot-4.8.0-dev-double-mono-linux64-a.zip "engine A"); write_sum "$a" "$a"
run_setup "$a" && engine_is "engine A"; check "clean install succeeds" $?

b=$(make_zip godot-4.8.0-dev-double-mono-linux64-b.zip "engine B"); write_sum "$b" "$b"
run_setup "$b" && engine_is "engine B"; check "update replaces an existing engine" $?

run_setup "$a" && engine_is "engine A"; check "selected zip uses its own checksum, not the newest one" $?

bad=$(make_zip godot-4.8.0-dev-double-mono-linux64-bad.zip "engine bad"); write_sum "$bad" "$b"
! run_setup "$bad" && engine_is "engine A"; check "checksum mismatch keeps the engine" $?

echo "not a zip" > "$WORK/godot-4.8.0-dev-double-mono-linux64-corrupt.zip"
! run_setup "$WORK/godot-4.8.0-dev-double-mono-linux64-corrupt.zip" && engine_is "engine A"; check "corrupt zip keeps the engine" $?

noexe=$(make_zip godot-4.8.0-dev-double-mono-linux64-noexe.zip "x" readme.txt)
! run_setup "$noexe" && engine_is "engine A"; check "zip without the editor keeps the engine" $?

mv "$ENGINE" "$ROOT/engine.previous"; mkdir "$ROOT/engine.staging"
run_setup && engine_is "engine A"; check "interrupted swap is recovered" $?

printf '#!/bin/sh\nexit 1\n' > "$WORK/bin/cmake"
! run_setup && ! grep -q "C# build" "$WORK/last.log"; check "failed Radicle build stops setup" $?

printf '#!/bin/sh\nexit 0\n' > "$WORK/bin/cmake"
FEED="$ROOT/nuget/godot-double-precision" NUPKGS="$ENGINE/GodotSharp/Tools/nupkgs"
mkdir -p "$NUPKGS"
printf new > "$NUPKGS/New.1.nupkg"; printf symbols > "$NUPKGS/New.1.snupkg"
run_setup && [ "$(cat "$FEED/New.1.nupkg")" = new ] && [ ! -e "$FEED/New.1.snupkg" ]; check "engine packages are added to the feed" $?

printf kept > "$FEED/New.1.nupkg"
run_setup && [ "$(cat "$FEED/New.1.nupkg")" = kept ]; check "a package already in the feed is left alone" $?

rm "$FEED/New.1.nupkg"
printf '#!/bin/sh\nd="$2"; [ ! -d "$d" ] || d="$d/New.1.nupkg"; printf cut > "$d"; exit 1\n' > "$WORK/bin/cp"; chmod +x "$WORK/bin/cp"
! run_setup && [ ! -e "$FEED/New.1.nupkg" ]; check "an interrupted package copy never gets the package name" $?
rm "$WORK/bin/cp"
run_setup && [ "$(cat "$FEED/New.1.nupkg")" = new ] && [ ! -e "$FEED/New.1.nupkg.tmp" ]; check "the next run completes an interrupted copy" $?

# SDK pin: from here on the checkout has a csproj, committed at .107.
CSPROJ="$ROOT/OpenCommonwealth.csproj"
printf '<Project Sdk="Godot.NET.Sdk/4.8.0-dev-double.107"></Project>\n' > "$CSPROJ"
! run_setup && ! grep -q "== Radicle" "$WORK/last.log"; check "installed engine without the pinned SDK stops before Radicle" $?

wrong=$(make_zip godot-4.8.0-dev-double-mono-linux64-243.zip "engine 243" "" 4.8.0-dev-double.243)
! run_setup "$wrong" && engine_is "engine A" && [ ! -e "$FEED/Godot.NET.Sdk.4.8.0-dev-double.243.nupkg" ]; check "zip with a different SDK than the pin keeps the engine" $?

right=$(make_zip godot-4.8.0-dev-double-mono-linux64-107.zip "engine 107" "" 4.8.0-dev-double.107)
run_setup "$right" && engine_is "engine 107"; check "zip with the pinned SDK is installed" $?

git init -q "$ROOT" && git -C "$ROOT" add OpenCommonwealth.csproj \
    && git -C "$ROOT" -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false commit -qm pin
printf '<!-- Sdk="x" --><Project\n  Sdk = '"'"' Godot.NET.Sdk/4.8.0-dev-double.107 '"'"'>\n</Project>\n' > "$CSPROJ"
run_setup "$right"; check "csproj with other valid XML attribute syntax matches the committed pin" $?
printf '<Project Sdk="Godot.NET.Sdk/4.8.0-dev-double.243"></Project>\n' > "$CSPROJ"
! run_setup "$right" && grep -q "checkout -- OpenCommonwealth.csproj" "$WORK/last.log" && ! grep -q "== Engine" "$WORK/last.log"
check "csproj rewritten away from the committed pin stops setup" $?

[ "$failures" = 0 ] || { echo "$failures test(s) failed"; exit 1; }
echo "all setup tests passed"
