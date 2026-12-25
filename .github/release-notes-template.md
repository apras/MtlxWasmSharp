## MtlxWasmSharp {{VERSION}}

MaterialX for C# / .NET, powered by WebAssembly — generated typed bindings for the real MaterialX {{MATERIALX_VERSION}}, hosted in-process via Wasmtime. No Python and no native MaterialX build are needed at runtime.

### Version correspondence

| MtlxWasmSharp | MaterialX | Wasmtime (.NET) | Emscripten | .NET |
|---|---|---|---|---|
| {{VERSION}} | {{MATERIALX_VERSION}} | {{WASMTIME_VERSION}} | {{EMSCRIPTEN_VERSION}} | {{DOTNET_VERSION}} |

### Assets

- `mtlx.wasm.br` — the module, brotli q11 ({{MODULE_BR_SIZE}} bytes). Uncompressed: {{MODULE_SIZE}} bytes, sha256 `{{MODULE_SHA256}}` (also in the attached `mtlx.wasm.sha256`).
- `MtlxWasmSharp.{{VERSION}}.nupkg` — the NuGet package with the same module bundled under `runtimes/any/native`; on nuget.org as well (published via NuGet Trusted Publishing from the same run).

In a clone of this repo, fetch and verify the module with:

    bash scripts/fetch-module.sh {{TAG}}

(Windows: `./scripts/fetch-module.ps1 {{TAG}}`). The script verifies the sha256 against the `.sha256` asset published in the same Release before installing it to `out-full/mtlx.wasm`. `Mx.Initialize()` then finds the module automatically — in a clone's `out-full/`, next to your application, under `runtimes/any/native`, or in the per-user module directory; `MTLX_WASM_SHARP_WASM_PATH` pins an explicit path.

### Verification

The GitHub Actions release workflow rebuilt the module from source at this tag and ran the full local gate on Linux — the Python-wheel oracle comparison, the spike regression against both modules, the generated-API suite (26/26 checks; all eight shader backends byte-identical to the official Python wheel 1.39.5), and the module auto-discovery scenarios:

{{RUN_URL}}

### Known limitations (summary)

- Experimental: the API surface may change without notice. Coverage is 130 of 153 classes and 1,150 of 1,478 methods; the uncovered set is listed in SUMMARY.md.
- The module is single-threaded; all calls into the runtime are serialized through one gate lock, so one process cannot process documents in parallel.
- Value types are managed structs; classes held by value return snapshot copies from accessors, not live views.
- The Render modules are not included: there is no GPU path inside a WASI guest.
- Full list: README section "Limitations" and SUMMARY.md.

### Development disclosure

This library was written by **Muse (Muse Wonder)**, Meta's personal AI agent, working under the direction of the maintainer — see the README section "Development". It is not an official MaterialX, Academy Software Foundation, or Meta project.

### Licenses

MtlxWasmSharp is Apache 2.0 (LICENSE in the repo). MaterialX is a project of the Academy Software Foundation and is also Apache-2.0 licensed; Wasmtime is dual-licensed Apache-2.0 / MIT.
