#!/usr/bin/env bash
# Build MaterialX 1.39.5 with ALL shader-generation backends
# (GenGlsl + GenOsl + GenMdl + GenMsl + GenSlang) into build-full /
# install-full. The spike's build-mtlx / install-mtlx stay untouched.
set -euo pipefail
cd "$(dirname "$0")"
# A local checkout carries emsdk at ~/emsdk; CI provisions emcc on
# PATH instead (setup-emsdk), in which case there is nothing to source.
# shellcheck disable=SC1091
if [ -f ~/emsdk/emsdk_env.sh ]; then source ~/emsdk/emsdk_env.sh >/dev/null; fi
emcc --version | head -1
if [ ! -f install-full/lib/libMaterialXGenSlang.a ]; then
  echo "=== configuring MaterialX (all Gen backends) ==="
  emcmake cmake -S src-mtlx -B build-full \
    -DCMAKE_BUILD_TYPE=Release \
    -DMATERIALX_BUILD_PYTHON=OFF \
    -DMATERIALX_BUILD_VIEWER=OFF \
    -DMATERIALX_BUILD_GRAPH_EDITOR=OFF \
    -DMATERIALX_BUILD_TESTS=OFF \
    -DMATERIALX_BUILD_DOCS=OFF \
    -DMATERIALX_BUILD_SHARED_LIBS=OFF \
    -DMATERIALX_BUILD_RENDER=OFF \
    -DMATERIALX_BUILD_GEN_GLSL=ON \
    -DMATERIALX_BUILD_GEN_OSL=ON \
    -DMATERIALX_BUILD_GEN_MDL=ON \
    -DMATERIALX_BUILD_GEN_MSL=ON \
    -DMATERIALX_BUILD_GEN_SLANG=ON \
    -DCMAKE_INSTALL_PREFIX="$PWD/install-full" \
    -DCMAKE_CXX_FLAGS="-fwasm-exceptions -sWASM_LEGACY_EXCEPTIONS=0 -msimd128" \
    -DCMAKE_C_FLAGS="-fwasm-exceptions -sWASM_LEGACY_EXCEPTIONS=0 -msimd128"
  echo "=== building MaterialX (all Gen backends) ==="
  cmake --build build-full -j"$(nproc)"
  cmake --install build-full
else
  echo "=== install-full present, skipping ==="
fi
ls -lh install-full/lib/libMaterialX*.a
