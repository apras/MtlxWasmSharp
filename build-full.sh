#!/usr/bin/env bash
# Build out-full/mtlx.wasm: the full-API module.
#   - MaterialX from install-full (all Gen backends; see
#     build-backends.sh)
#   - native/mx_shim.cpp      (the spike's hand-written 9-function ABI;
#                              kept working unchanged)
#   - native/mx_runtime.cpp   (handle table runtime, library document,
#                              typed-Value factory)
#   - generated/shim_generated.cpp (the generated full API)
# The spike's out/mtlx.wasm is not touched.
set -euo pipefail
cd "$(dirname "$0")"

# A local checkout carries emsdk at ~/emsdk; CI provisions emcc on
# PATH instead (setup-emsdk), in which case there is nothing to source.
# shellcheck disable=SC1091
if [ -f ~/emsdk/emsdk_env.sh ]; then source ~/emsdk/emsdk_env.sh >/dev/null; fi
emcc --version | head -1

if [ ! -f install-full/lib/libMaterialXGenSlang.a ]; then
  ./build-backends.sh
fi

echo "=== embedding libraries ==="
# gen_resources.cs is a file-based C# program (no project file);
# prefer the user-local SDK when present; CI provisions one on PATH.
# (file-based programs need .NET 10+; a system dotnet may be older)
if [ -x "$HOME/.dotnet/dotnet" ]; then export PATH="$HOME/.dotnet:$PATH"; fi
dotnet run native/gen_resources.cs -- src-mtlx/libraries native/embedded_resources.h

echo "=== exports ==="
{
  # spike shim
  echo _mx_init _mx_doc_create _mx_doc_destroy _mx_doc_add_surface_material \
       _mx_doc_set_float _mx_doc_set_color3 _mx_doc_connect_image \
       _mx_doc_write_xml _mx_doc_generate_glsl _mx_pending_ptr \
       _mx_pending_size _mx_pending_clear _mx_last_error
  # runtime
  echo _mxgen_last_error _mxgen_pending_ptr _mxgen_pending_size \
       _mxgen_pending_clear _mxgen_fetch_pending _mx_release \
       _mx_handle_count _mx_full_init _mx_get_library_document \
       _mx_value_create _mx_write_file
  # generated API
  sed 's/^/_/' generated/exports.txt
  echo _malloc _free
} | tr ' ' '\n' | sort -u > /tmp/mxgen_exports.txt
EXPORTS=$(paste -sd, /tmp/mxgen_exports.txt)
echo "exports: $(wc -l < /tmp/mxgen_exports.txt)"

mkdir -p out-full
echo "=== linking out-full/mtlx.wasm ==="
em++ native/mx_shim.cpp native/mx_runtime.cpp generated/shim_generated.cpp \
  -Oz -std=c++17 -ferror-limit=0 \
  -msimd128 \
  -I native -I install-full/include \
  -DMXGEN_HAS_GENOSL -DMXGEN_HAS_GENMDL -DMXGEN_HAS_GENMSL -DMXGEN_HAS_GENSLANG \
  -fwasm-exceptions -sWASM_LEGACY_EXCEPTIONS=0 -sSUPPORT_LONGJMP=wasm \
  -sSTANDALONE_WASM=1 -sWASMFS=1 --no-entry \
  -sALLOW_MEMORY_GROWTH=1 -sMAXIMUM_MEMORY=4294967296 \
  -sSTACK_SIZE=8388608 \
  -sEXPORTED_FUNCTIONS="$EXPORTS" \
  -Wl,--whole-archive \
    install-full/lib/libMaterialXCore.a \
    install-full/lib/libMaterialXFormat.a \
    install-full/lib/libMaterialXGenShader.a \
    install-full/lib/libMaterialXGenGlsl.a \
    install-full/lib/libMaterialXGenOsl.a \
    install-full/lib/libMaterialXGenMdl.a \
    install-full/lib/libMaterialXGenMsl.a \
    install-full/lib/libMaterialXGenSlang.a \
    install-full/lib/libMaterialXGenHw.a \
  -Wl,--no-whole-archive \
  -o out-full/mtlx.wasm

echo "=== result ==="
ls -lh out-full/mtlx.wasm
sha256sum out-full/mtlx.wasm
python3 -c "import brotli; d=open('out-full/mtlx.wasm','rb').read(); c=brotli.compress(d, quality=11); open('out-full/mtlx.wasm.br','wb').write(c); print('brotli: %d bytes (raw %d)' % (len(c), len(d)))"
