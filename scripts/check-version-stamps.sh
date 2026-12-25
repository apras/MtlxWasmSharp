#!/bin/bash
# check-version-stamps.sh — verify that every version "stamp"
# recorded in the repo agrees with its source of truth.
#
# The stamp set is listed in docs/RELEASING.md ("Version stamp
# set"). When you bump a version, update the whole set, then run
# this script. Exit 0 = all stamps agree; exit 1 = at least one
# mismatch (each mismatch is printed).
#
# Sources of truth:
#   Library version  : src/MtlxWasmSharp/MtlxWasmSharp.csproj (<Version>)
#   Wasmtime version : same csproj (Wasmtime PackageReference)
#   MaterialX version: same csproj description / build scripts pin
#                      (checked via the RELEASING correspondence row)
set -uo pipefail
cd "$(dirname "$0")/.."

FAIL=0
mismatch() { echo "MISMATCH: $*"; FAIL=1; }
ok() { echo "ok: $*"; }

PROJ="src/MtlxWasmSharp/MtlxWasmSharp.csproj"
LIB_VER="$(grep -oP '<Version>\K[^<]+' "$PROJ" | head -1)"
WASMTIME_VER="$(grep -oP 'PackageReference Include="Wasmtime" Version="\K[^"]+' "$PROJ" | head -1)"

if [ -z "$LIB_VER" ] || [ -z "$WASMTIME_VER" ]; then
  echo "FATAL: could not parse $PROJ" >&2
  exit 2
fi
echo "sources of truth: library $LIB_VER, Wasmtime $WASMTIME_VER"

# --- Library version: fetch-script defaults and the RELEASING row ---
for f in scripts/fetch-module.sh scripts/fetch-module.ps1; do
  grep -q "v$LIB_VER" "$f" \
    && ok "$f defaults to v$LIB_VER" \
    || mismatch "$f does not default to v$LIB_VER"
done
grep -q "^| $LIB_VER |" docs/RELEASING.md \
  && ok "RELEASING correspondence row == $LIB_VER" \
  || mismatch "docs/RELEASING.md has no correspondence row for $LIB_VER"
grep "^| $LIB_VER |" docs/RELEASING.md | grep -q "$WASMTIME_VER" \
  && ok "RELEASING correspondence row lists Wasmtime $WASMTIME_VER" \
  || mismatch "docs/RELEASING.md correspondence row lacks Wasmtime $WASMTIME_VER"

# --- MaterialX pin: build scripts and workflows must agree ---------
for f in build.sh build-backends.sh \
         .github/workflows/ci.yml .github/workflows/release.yml; do
  grep -q "1.39.5" "$f" \
    && ok "$f pins MaterialX 1.39.5" \
    || mismatch "$f does not mention MaterialX 1.39.5"
done

if [ "$FAIL" -ne 0 ]; then
  echo "version stamp check FAILED — see docs/RELEASING.md \"Version stamp set\""
  exit 1
fi
echo "all version stamps agree"
