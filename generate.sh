#!/usr/bin/env bash
# Regenerate generated/{model.json,shim_generated.cpp,Generated.cs,
# coverage.json,exports.txt} from the MaterialX headers of
# $MX_INSTALL_DIR (default install-mtlx; use install-full with
# MX_COMPONENTS covering all Gen backends for the full build).
#
# The generator is file-based C# (generator/prepare_inventory.cs and
# generator/gen_mxapi.cs, run directly with `dotnet run` -- no
# project files, no Python anywhere in the generation path).
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.dotnet:$PATH"
export MX_INSTALL_DIR="${MX_INSTALL_DIR:-install-mtlx}"
export MX_COMPONENTS="${MX_COMPONENTS:-MaterialXCore,MaterialXFormat,MaterialXGenShader,MaterialXGenGlsl}"
# The ClangSharp extractor is shared with the UsdWasmSharp project and
# is not part of this repo; point these at a local build of it.
: "${USD_EXTRACTOR_DLL:?set USD_EXTRACTOR_DLL to the UsdExtractor.dll path}"
: "${MX_CLANG_RESOURCE_DIR:?set MX_CLANG_RESOURCE_DIR to the clang resource dir}"
dotnet run generator/prepare_inventory.cs
dotnet "$USD_EXTRACTOR_DLL" \
  --umbrella generated/umbrella.h --targets generated/targets.txt \
  --out generated/model.json \
  --resource-dir "$MX_CLANG_RESOURCE_DIR" \
  -- -x c++ -std=c++17 \
     -I"$PWD/$MX_INSTALL_DIR/include" \
     -I/usr/include/c++/15 -I/usr/include/x86_64-linux-gnu/c++/15 \
     -I/usr/include/x86_64-linux-gnu
dotnet run generator/gen_mxapi.cs
cp generated/Generated.cs src/MtlxWasmSharp/Generated.cs
