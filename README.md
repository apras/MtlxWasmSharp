# MaterialX WasmSharp spike (private trial)

Vertical slice proving the "MaterialX version of UsdWasmSharp" core:
MaterialX v1.39.5 itself (Core / Format / GenShader / GenGlsl) built
with Emscripten into a standalone WASI core module, hosted from C#
via Wasmtime, with programmatic graph editing and ESSL generation.

Layout:
- `src-mtlx/`    MaterialX v1.39.5 source (git clone, not tracked here)
- `build.sh`     emcmake build + resource embedding + shim link -> out/mtlx.wasm
- `native/`      hand-written C ABI shim (mx_shim.cpp) + gen_resources.py
- `host/`        C# console host (Wasmtime 51.0.2, net10.0)
- `oracle/`      official Python-wheel oracle building the same graph
- `out/`         mtlx.wasm (+ .br), sample.mtlx, shader.essl

Run:
1. `./build.sh`
2. `cd host && dotnet run -- ../out/mtlx.wasm ../out`
3. `oracle/venv/bin/python oracle/oracle.py src-mtlx out`
