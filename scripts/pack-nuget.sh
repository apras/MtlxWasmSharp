#!/usr/bin/env bash
# Pack the NuGet package (MtlxWasmSharp).
#
# The package bundles the WASM module in brotli-compressed form
# (out-full/mtlx.wasm.br, the same form as the GitHub Release
# assets) plus its sha256 (out-full/mtlx.wasm.sha256). This script
# (re)compresses the built module (quality 11) when the .br is
# stale, writes the .sha256 in the committed format
# ("<hash>  mtlx.wasm"), and then runs `dotnet pack`. The csproj
# refuses a bare `dotnet pack` when the .br or the .sha256 is
# missing, so a module-less package cannot be produced by accident.
#
# Usage:
#   bash scripts/pack-nuget.sh [output-dir]     (default: artifacts/nuget)
# Requires: the built module in out-full/ (./build-full.sh, or
# scripts/fetch-module.sh for a released one), dotnet, and the
# brotli CLI or python3 with the brotli module.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$REPO_ROOT"
OUT="${1:-$REPO_ROOT/artifacts/nuget}"
DOTNET="${DOTNET:-dotnet}"

WASM="out-full/mtlx.wasm"
BR="out-full/mtlx.wasm.br"
SHA="out-full/mtlx.wasm.sha256"
if [ ! -f "$WASM" ]; then
  echo "error: $WASM not found; build it first (./build-full.sh) or" >&2
  echo "fetch a released module (scripts/fetch-module.sh)." >&2
  exit 1
fi
if [ -f "$BR" ] && [ "$BR" -nt "$WASM" ]; then
  echo "up to date: $BR"
else
  echo "compressing $WASM -> $BR (brotli quality 11)"
  if command -v brotli >/dev/null 2>&1; then
    brotli -q 11 -f -o "$BR" "$WASM"
  elif python3 -c 'import brotli' 2>/dev/null; then
    python3 - "$WASM" "$BR" <<'PY'
import brotli, sys
data = open(sys.argv[1], "rb").read()
open(sys.argv[2], "wb").write(brotli.compress(data, quality=11))
PY
  else
    echo "error: no brotli tool found (need the brotli CLI or python3-brotli)." >&2
    exit 1
  fi
fi
(cd out-full && sha256sum mtlx.wasm) > "$SHA"
echo "wrote $SHA"

mkdir -p "$OUT"
"$DOTNET" pack src/MtlxWasmSharp/MtlxWasmSharp.csproj -c Release -o "$OUT"
ls -l "$OUT"
echo "packed NuGet package into $OUT"
