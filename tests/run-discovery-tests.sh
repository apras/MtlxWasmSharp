#!/usr/bin/env bash
# Verify Mx.Initialize() auto-discovery (MxRuntime.Load()) in
# isolated arrangements: one process per scenario, each from a fresh
# copy of the test program's build output (so the application base
# directory differs), with a controlled HOME / XDG_DATA_HOME / cwd.
# Scenarios: env var, next to the application, per-user module
# directory, brotli form (+ sha256) next to the application, inside a
# repo clone (upward search into out-full/), and nowhere (the error
# must list the searched paths).
# Requires the built module in out-full/ (./build-full.sh).
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_ROOT="$HOME/.dotnet"
PATH="$HOME/.dotnet:$PATH"

MODULE="$PWD/out-full/mtlx.wasm"
[ -f "$MODULE" ] || { echo "error: $MODULE not found; run ./build-full.sh first" >&2; exit 1; }

echo "=== build discovery tests ==="
dotnet build tests/MxDiscoveryTests/MxDiscoveryTests.csproj -c Release -v q --nologo
OUT_DIR="$PWD/tests/MxDiscoveryTests/bin/Release/net10.0"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
FAILED=0
fail() { echo "[FAIL] scenario $1"; FAILED=1; }

# run_app <appdir> <home> <cwd> <mode> [KEY=VAL ...]
run_app() {
  local app="$1" home="$2" cwd="$3" mode="$4"; shift 4
  (cd "$cwd" && env -i PATH="$PATH" HOME="$home" XDG_DATA_HOME="$home/xdg-data" \
     "$@" dotnet "$app/MxDiscoveryTests.dll" "$mode")
}

new_app() { # <name> -> echoes the app dir
  local app="$WORK/$1/app"
  mkdir -p "$app" "$WORK/$1/home" "$WORK/$1/cwd"
  cp -r "$OUT_DIR"/. "$app"/
  echo "$app"
}

echo "--- scenario: env (MTLX_WASM_SHARP_WASM_PATH) ---"
APP="$(new_app env)"
run_app "$APP" "$WORK/env/home" "$WORK/env/cwd" expect-load \
  MTLX_WASM_SHARP_WASM_PATH="$MODULE" || fail env

echo "--- scenario: assembly (module next to the application) ---"
APP="$(new_app assembly)"
cp "$MODULE" "$APP/mtlx.wasm"
run_app "$APP" "$WORK/assembly/home" "$WORK/assembly/cwd" expect-load || fail assembly

echo "--- scenario: userdir (per-user module directory) ---"
APP="$(new_app userdir)"
mkdir -p "$WORK/userdir/home/xdg-data/MtlxWasmSharp"
cp "$MODULE" "$WORK/userdir/home/xdg-data/MtlxWasmSharp/mtlx.wasm"
run_app "$APP" "$WORK/userdir/home" "$WORK/userdir/cwd" expect-load || fail userdir

echo "--- scenario: br (brotli module + sha256 next to the application) ---"
APP="$(new_app br)"
cp "$PWD/out-full/mtlx.wasm.br" "$APP/mtlx.wasm.br"
( cd "$APP" && sha256sum "$MODULE" | awk '{print $1"  mtlx.wasm"}' > mtlx.wasm.sha256 )
OUT="$(run_app "$APP" "$WORK/br/home" "$WORK/br/cwd" expect-load)" || fail br
echo "$OUT"
case "$OUT" in
  *"RESOLVED="*"brotli-modules"*) : ;;
  *) echo "[FAIL] scenario br: module was not materialized into the brotli cache"; FAILED=1 ;;
esac

echo "--- scenario: clone (upward search from inside the repo) ---"
APP="$(new_app clone)"
run_app "$APP" "$WORK/clone/home" "$PWD/tests" expect-load || fail clone

echo "--- scenario: missing (no module anywhere) ---"
APP="$(new_app missing)"
run_app "$APP" "$WORK/missing/home" "$WORK/missing/cwd" expect-missing || fail missing

if [ "$FAILED" -ne 0 ]; then
  echo "discovery tests FAILED"
  exit 1
fi
echo "discovery tests: all scenarios PASS"
