#!/usr/bin/env bash
# Build out/mtlx.wasm: MaterialX v1.39.5 (Core/Format/GenShader/GenGlsl)
# as a standalone WASI core module + the hand-written mx_shim.
# Flag family mirrors UsdWasmSharp's build-module.sh (emsdk 7.0.5,
# single-thread, new wasm exceptions, WASMFS, standalone).
set -euo pipefail
cd "$(dirname "$0")"

# A local checkout carries emsdk at ~/emsdk; CI provisions emcc on
# PATH instead (setup-emsdk), in which case there is nothing to source.
# shellcheck disable=SC1091
if [ -f ~/emsdk/emsdk_env.sh ]; then source ~/emsdk/emsdk_env.sh >/dev/null; fi
emcc --version | head -1

# ---------------------------------------------------------- MaterialX
if [ ! -f install-mtlx/lib/libMaterialXCore.a ]; then
  echo "=== configuring MaterialX ==="
  emcmake cmake -S src-mtlx -B build-mtlx \
    -DCMAKE_BUILD_TYPE=Release \
    -DMATERIALX_BUILD_PYTHON=OFF \
    -DMATERIALX_BUILD_VIEWER=OFF \
    -DMATERIALX_BUILD_GRAPH_EDITOR=OFF \
    -DMATERIALX_BUILD_TESTS=OFF \
    -DMATERIALX_BUILD_DOCS=OFF \
    -DMATERIALX_BUILD_SHARED_LIBS=OFF \
    -DMATERIALX_BUILD_RENDER=OFF \
    -DMATERIALX_BUILD_GEN_GLSL=ON \
    -DMATERIALX_BUILD_GEN_OSL=OFF \
    -DMATERIALX_BUILD_GEN_MDL=OFF \
    -DMATERIALX_BUILD_GEN_MSL=OFF \
    -DMATERIALX_BUILD_GEN_SLANG=OFF \
    -DCMAKE_INSTALL_PREFIX="$PWD/install-mtlx" \
    -DCMAKE_CXX_FLAGS="-fwasm-exceptions -sWASM_LEGACY_EXCEPTIONS=0 -msimd128" \
    -DCMAKE_C_FLAGS="-fwasm-exceptions -sWASM_LEGACY_EXCEPTIONS=0 -msimd128"
  echo "=== building MaterialX ==="
  cmake --build build-mtlx -j"$(nproc)"
  cmake --install build-mtlx
else
  echo "=== MaterialX install present, skipping build ==="
fi
ls -lh install-mtlx/lib/libMaterialX*.a

# ---------------------------------------------------------- resources
echo "=== embedding libraries ==="
# gen_resources.cs is a file-based C# program (no project file);
# prefer the user-local SDK when present; CI provisions one on PATH.
# (file-based programs need .NET 10+; a system dotnet may be older)
if [ -x "$HOME/.dotnet/dotnet" ]; then export PATH="$HOME/.dotnet:$PATH"; fi
dotnet run native/gen_resources.cs -- src-mtlx/libraries native/embedded_resources.h

# ---------------------------------------------------------- link shim
mkdir -p out
echo "=== linking out/mtlx.wasm ==="
em++ native/mx_shim.cpp \
  -Oz -std=c++17 -ferror-limit=0 \
  -msimd128 \
  -I native -I install-mtlx/include \
  -fwasm-exceptions -sWASM_LEGACY_EXCEPTIONS=0 -sSUPPORT_LONGJMP=wasm \
  -sSTANDALONE_WASM=1 -sWASMFS=1 --no-entry \
  -sALLOW_MEMORY_GROWTH=1 -sMAXIMUM_MEMORY=4294967296 \
  -sSTACK_SIZE=8388608 \
  -sEXPORTED_FUNCTIONS=_mx_init,_mx_doc_create,_mx_doc_destroy,_mx_doc_add_surface_material,_mx_doc_set_float,_mx_doc_set_color3,_mx_doc_connect_image,_mx_doc_write_xml,_mx_doc_generate_glsl,_mx_pending_ptr,_mx_pending_size,_mx_pending_clear,_mx_last_error,_malloc,_free \
  -Wl,--whole-archive \
    install-mtlx/lib/libMaterialXCore.a \
    install-mtlx/lib/libMaterialXFormat.a \
    install-mtlx/lib/libMaterialXGenShader.a \
    install-mtlx/lib/libMaterialXGenGlsl.a \
    install-mtlx/lib/libMaterialXGenHw.a \
  -Wl,--no-whole-archive \
  -o out/mtlx.wasm

echo "=== result ==="
ls -lh out/mtlx.wasm
sha256sum out/mtlx.wasm
python3 -c "import brotli,sys; d=open('out/mtlx.wasm','rb').read(); c=brotli.compress(d, quality=11); open('out/mtlx.wasm.br','wb').write(c); print('brotli: %d bytes (raw %d)' % (len(c), len(d)))" \
  || echo "brotli python module unavailable, skipped"
