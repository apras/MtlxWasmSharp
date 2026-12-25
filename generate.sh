#!/usr/bin/env bash
# Regenerate generated/{model.json,shim_generated.cpp,Generated.cs,
# coverage.json,exports.txt} from the MaterialX headers of
# $MX_INSTALL_DIR (default install-mtlx; use install-full with
# MX_COMPONENTS covering all Gen backends for the full build).
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_ROOT="$HOME/.dotnet"
export MX_INSTALL_DIR="${MX_INSTALL_DIR:-install-mtlx}"
export MX_COMPONENTS="${MX_COMPONENTS:-MaterialXCore,MaterialXFormat,MaterialXGenShader,MaterialXGenGlsl}"
python3 generator/prepare_inventory.py
"$HOME/.dotnet/dotnet" ~/usd-wasm-fullapi/extractor/bin/Release/net10.0/linux-x64/UsdExtractor.dll \
  --umbrella generated/umbrella.h --targets generated/targets.txt \
  --out generated/model.json \
  --resource-dir ~/usd-materialx-imaging-measure/tools/extractor/clang-resource/usr/lib/llvm-21/lib/clang/21 \
  -- -x c++ -std=c++17 \
     -I"$PWD/$MX_INSTALL_DIR/include" \
     -I/usr/include/c++/15 -I/usr/include/x86_64-linux-gnu/c++/15 \
     -I/usr/include/x86_64-linux-gnu
python3 generator/gen_mxapi.py
cp generated/Generated.cs src/MaterialXWasmSharp/Generated.cs
