# MtlxWasmSharp

**MaterialX for C# / .NET, powered by WebAssembly**

> **Status: experimental.** The API surface may change without notice.

MtlxWasmSharp is a generated, typed C# binding for the real
[MaterialX](https://materialx.org/) 1.39.5, compiled to a standalone
WebAssembly (WASI) module and hosted in-process from .NET via
[Wasmtime](https://github.com/bytecodealliance/wasmtime). No Python
and no native MaterialX build are needed at runtime: parsing, graph
editing, validation and shader generation all run inside the Wasm
sandbox, and native exceptions surface as managed `MxException`s.

This is not an official MaterialX or Academy Software Foundation
project, and it is not endorsed by them.

## Coverage

The facade is generated from the MaterialX C++ headers
(Core / Format / GenShader and every shader backend):

- 130 of 153 classes, 1,150 of 1,478 methods, 86 constructors
  (as static `New(...)` factories), 54 of 65 free functions, 6 enums
- All eight shader backends — GLSL, ESSL, Vulkan GLSL, WGSL, OSL,
  MDL, MSL, Slang — produce output **byte-identical to the official
  Python wheel** on the test graph
- 26/26 test checks pass against the Python wheel as the reference
  (`./run-tests.sh`)

Not covered, by design or by generator limits: C++ operators
(managed structs cover arithmetic for value types), iterator classes
(traversal returns collections), `std::function` callbacks, stream
APIs, exception classes (see above), and direct access to public
data fields of struct-like classes. The Render modules are excluded:
there is no GPU path inside a WASI guest. [SUMMARY.md](SUMMARY.md)
has the full breakdown and the design notes.

## Quick start

You need the module (`mtlx.wasm`); see *Installing* below.

```csharp
using MtlxWasmSharp;

Mx.Initialize();   // auto-discovery; or Mx.Initialize("path/to/mtlx.wasm")

using var doc = MxCore.CreateDocument()!;
var surface = doc.AddNode("standard_surface", "mat_surface", "surfaceshader")!;
surface.SetInputValue("base_color", new Color3(0.9f, 0.3f, 0.1f));
surface.SetInputValue("specular_roughness", 0.35f);
var material = doc.AddNode("surfacematerial", "mat", "material")!;
material.AddInput("surfaceshader", "surfaceshader")!.SetConnectedNode(surface);

using var gen = GlslShaderGenerator.Create()!;
var context = GenContext.New(gen)!;
using var shader = gen.Generate("shader", material, ref context)!;
string pixelShader = shader.GetSourceCode("pixel");
```

## Installing

From a clone of this repo, fetch the prebuilt module from a GitHub
Release and verify it (the sha256 is checked against the `.sha256`
asset published in the same Release):

```sh
bash scripts/fetch-module.sh v0.1.0   # Windows: ./scripts/fetch-module.ps1 v0.1.0
```

This installs `out-full/mtlx.wasm`. `Mx.Initialize()` finds the
module automatically: in a clone's `out-full/`, next to your
application, under `runtimes/any/native`, or in the per-user module
directory (`~/.local/share/MtlxWasmSharp` on Linux,
`%LOCALAPPDATA%\MtlxWasmSharp` on Windows); the
`MTLX_WASM_SHARP_WASM_PATH` environment variable pins an explicit
path. A brotli-compressed module (`mtlx.wasm.br`, the form shipped
in the NuGet package) is decompressed into the per-user cache on
first use and verified against its sibling `mtlx.wasm.sha256`.

A NuGet package (`MtlxWasmSharp`, with the module bundled) is
packed with every release; it will appear on nuget.org once the
maintainer publishes it there.

## Building

The library itself is plain C# (.NET 10 SDK):

```sh
dotnet build src/MtlxWasmSharp
```

The test suite also needs the prebuilt module in `out-full/` and
the Python oracle environment:

```sh
./run-tests.sh
```

Building the module from source takes more: Emscripten 7.0.5 and a
MaterialX 1.39.5 checkout in `src-mtlx/`.

```sh
./build-backends.sh   # MaterialX with all shader backends
./build-full.sh       # link out-full/mtlx.wasm
```

Regenerating the facade (`./generate.sh`) additionally needs the
ClangSharp extractor shared with the UsdWasmSharp project; set
`USD_EXTRACTOR_DLL` and `MX_CLANG_RESOURCE_DIR` (see the script).

## Limitations

- Single-threaded module; the runtime serializes calls through one
  gate lock, so one process cannot process documents in parallel.
- Value types (`Vector3`, `Color3`, `Matrix44`, ...) are C# structs
  with managed math, not wrappers.
- Classes held by value return snapshot copies from accessors, not
  live views: mutate the copy and pass it back (e.g. `SetOptions`).
- No GitHub Release has been published yet. Once the first release
  (v0.1.0) is out, the module and the NuGet package are distributed
  as described in *Installing*; until then, build from source.

## Development

This project was written by **Muse (Muse Wonder)**, Meta's
personal AI agent, working under the direction of the maintainer.
It is not a Meta project and is not endorsed by Meta. The files
`Generated.cs` and `shim_generated.cpp` are machine-generated from
the MaterialX C++ headers by the generator in `generator/`; they
are not hand-written and have not been reviewed line by line by a
human.

## License

The code in this repository is licensed under the Apache License
2.0 — see [LICENSE](LICENSE). MaterialX is a project of the
Academy Software Foundation and is also Apache-2.0 licensed;
Wasmtime is dual-licensed Apache-2.0 / MIT. No warranty is
provided (see the license disclaimer).
