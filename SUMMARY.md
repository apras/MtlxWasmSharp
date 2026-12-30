# MtlxWasmSharp — generator-driven full typed C# API (private spike)

Status: **complete**. The hand-written 9-function spike grew into a
generator-driven typed C# API over the whole public MaterialX 1.39.5
surface (Core / Format / GenShader / GenGlsl / GenOsl / GenMdl /
GenMsl / GenSlang), hosted from C# via Wasmtime, with the generated
shaders **byte-identical to the official Python wheel for all eight
shader backends**. Renamed to MtlxWasmSharp on 2026-12-25 and kept in a local git
repo; GitHub publication is in preparation.

## Results at a glance

| | |
|---|---|
| Classes generated | **130 / 153** targets (23 excluded, listed below) |
| Methods generated | **1150 / 1478** (77.8%; see exclusion notes — operators and const-twin duplicates dominate) |
| Constructors | 86 (as static `New(...)` factories) |
| Free functions | 54 / 65 (grouped as `MxCore`, `MxFormat`, `MxGenShader`, `MxGenGlsl`, `MxGenOsl`, `MxGenMdl`, `MxGenMsl`, `MxGenSlang`) |
| Enums | 6, with members/values parsed from the headers |
| C ABI exports | 1457 (`mxgen_*`) + spike + runtime exports |
| Module size | **4,401,448 B raw / 531,873 B brotli** (spike module: 2,593,055 / 355,039) |
| Tests | **26 passed, 0 failed** (`run-tests.sh`), incl. spike regression on both modules |

## Architecture

Same shape as UsdWasmSharp, reused wherever it fits:

- **Extractor**: the UsdWasmSharp ClangSharp extractor reads the
  MaterialX headers into a model (153 target classes / 128→155
  records). One target is unreachable: `OcioColorManagementSystem`
  (its header is entirely `#ifdef MATERIALX_BUILD_OCIO`; OCIO is not
  installed).
- **Generator** (`generator/gen_mxapi.cs`, file-based C#): model → C ABI
  shim (`generated/shim_generated.cpp`) + typed C# facade
  (`generated/Generated.cs`) + `coverage.json` + `exports.txt`.
  Conventions mirror the USD facade: handle-based objects with a
  storage-root kind tag, tagged-wire arguments, pending-buffer
  results, C++ exceptions caught per export and surfaced as
  `MxException`, genuine WASM traps as `MxTrapException`.
- **Runtime** (`src/MtlxWasmSharp/`): `MxRuntime.cs` (Wasmtime
  hosting, gate lock, wire reader/writer), `MxTypes.cs` (value
  structs + typed-Value facade), generated `Generated.cs`.
  `native/mx_common.h` / `native/mx_runtime.cpp` hold the shared
  shim runtime (handle table, library document, typed-Value
  factory).
- **Module**: Emscripten 7.0.5, single-thread, new Wasm exceptions
  (`-fwasm-exceptions -sWASM_LEGACY_EXCEPTIONS=0` also in the CMake
  flags — the spike's lesson), WASMFS, whole-archive, stdlib
  embedded and loaded into a shared library document at init.
  The full module is a **superset** of the spike module: the
  original `MxSpike` host passes unchanged against both.

## Shader backends

All in, each verified byte-identical against the Python wheel on
the test graph:

| Backend | In | Oracle size |
|---|---|---|
| GenGlsl (ESSL / GLSL / Vulkan / WGSL generators) | ✓ | 83,890 / 84,939 / 84,231 / 84,754 chars |
| GenOsl | ✓ | 22,636 chars |
| GenMdl | ✓ | 20,123 chars |
| GenMsl | ✓ | 117,149 chars |
| GenSlang | ✓ | 97,136 chars |

The Render / Geometry / RenderGlsl modules stay **out** (GPU-bound;
no GPU path exists inside a WASI guest) — as specified.

## Value types

- `Vector2/3/4`, `Color3/4`, `Matrix33/44` map to **C# structs with
  managed math** following the C++ formulas in
  `MaterialXCore/Types.h` (add/sub/mul/div, dot/cross, magnitude,
  normalize, sRGB transforms, transpose/determinant/adjugate/
  inverse, transforms, CreateTranslation/Scale/Rotation). On the
  wire they travel as float arrays (row-major). Their C++ classes
  are excluded from wrapper generation for this reason (28 methods).
- The typed `Value` system maps to the generated `Value` handle
  class; `MxValue` is the typed factory/accessor facade.
  `Value::createValue<T>` is a template, so creation goes through
  `Value::createValueFromStrings` with exact type/value strings —
  which is exactly what the C++ templates do internally.
  `MxTyped.SetInputValue` / `SetValue` extension methods mirror the
  C++ `setInputValue<T>` / `setValue<T>` templates the same way
  (set type string, then value string). All 15 value types
  round-trip with canonical strings identical to the wheel's.

## Design decisions worth knowing

1. **Value-mode snapshot semantics.** Classes without a
   `shared_ptr` alias (plain structs/objects such as `GenOptions`,
   `TypeDesc`, `ShaderMetadata`) are held as owned copies in the
   handle table. Methods returning sub-objects **by reference**
   (e.g. `GenContext::getOptions()`) therefore return a snapshot
   copy, not a live view: mutate the returned object, then pass it
   back (e.g. `setOptions`) — reads see the copy's state. This
   matches the handle model's constraints and is the same trade-off
   as the USD facade's value types.
2. **Public data fields are not exposed.** The extractor model
   carries field types but no field names, so struct-like classes
   (`GenOptions`, `XmlReadOptions`, `UnitTransform`, …) expose
   their methods/ctors but not direct field access. Defaults are
   used where a field would be set. Closing this gap needs an
   extractor extension (field names + offsets), not generator work.
3. **Template methods are not in the model** (`Element::addChild<T>`,
   `InterfaceElement::setInputValue<T>`, `Value::createValue<T>`,
   `getTypeString<T>`). The typed-Value facade covers the
   value-typed cases; `addChild<T>`-style generic construction is
   reachable through the non-template `addChild` + `setType`.
4. **Non-polymorphic hierarchy**: `ShaderPort` (base of
   `ShaderInput`/`ShaderOutput`) has no virtual functions, so
   handle retrieval for that root uses `static_pointer_cast`
   (the C# wrapper type picks the class, as in the C++ API's own
   usage). All other roots use `dynamic_pointer_cast`.
5. **Raw-pointer parameters** (`ShaderNode*` etc.) are treated as
   inputs (a single star cannot reseat a `shared_ptr`); raw-pointer
   container elements (`vector<ShaderNode*>`) become borrowed
   handles owned by the receiver object.
6. **`shared_ptr<container>`** (`ShaderMetadataVecPtr`) is wrapped:
   decoded into a temporary container, then stored as a
   `shared_ptr` to it; encoded by dereferencing.
7. **Duplicate C# signatures** (42): C++ const/non-const twins and
   arity-variant twins collapse to one C# method — the functionality
   is covered, only the duplicate spelling is dropped.

## Exclusions (from `generated/coverage.json`)

- Operators: 170 (not surfaced as C# methods; arithmetic lives on
  the managed structs where applicable).
- Iterators: `Edge`, `TreeIterator`, `GraphIterator`,
  `InheritanceIterator`, `ShaderGraphEdgeIterator` classes and 64
  operator/iterator-returning methods — traversal returns
  collections instead (`getChildren`, `getNodes`, … all generated).
- Exception classes (7): native exceptions surface as `MxException`.
- Value types (7 classes): mapped to C# structs (above).
- RAII scope guards (2): `ScopedFloatFormatting`,
  `ScopedSetVariableName` — not host-side objects.
- `ShaderPortFlag`: constants container, no callable API.
- `OcioColorManagementSystem`: OCIO not installed/built.
- Callbacks (`std::function`): 5 methods (e.g. node-impl creator
  registration, traversal predicates).
- Streams: 2 methods.
- `emitStructuredResourceBindings` (4 flattened entries): the base
  class declares 4 params, every derived context overrides with 5;
  the 4-param form is hidden and uncallable through derived
  objects. The 5-param overrides are generated.
- `SlangShaderGenerator::requiresLighting` (1): redeclared
  `protected` in the derived class; the extractor record carries
  the base's public access.
- Free functions (11): templates (`getTypeString`), stream/FILE*
  helpers, and parse failures of the header scanner
  (`StructMemberDesc` element type, `std::string_view` param).

## Layout

```
build.sh            spike module build (unchanged, still works)
build-backends.sh   MaterialX -> install-full (all Gen backends)
build-full.sh       full module -> out-full/mtlx.wasm (+ .br)
generate.sh         extractor + generator (env: MX_INSTALL_DIR,
                    MX_COMPONENTS; defaults = spike configuration)
generator/          prepare_inventory.cs, gen_mxapi.cs (file-based C#)
generated/          model.json, shim_generated.cpp, Generated.cs,
                    coverage.json, exports.txt
native/             mx_shim.cpp (spike), mx_common.h, mx_runtime.cpp
src/MtlxWasmSharp/   MxRuntime.cs, MxTypes.cs, Generated.cs
tests/              MtlxWasmSharp.Tests (xUnit v3: API checks vs
                    the Python oracle + discovery scenarios);
                    MxDiscoveryTests (discovery probe program)
oracle/             oracle.py (spike), oracle_full.py (this work)
run-tests.sh        oracle -> build -> spike regression x2 ->
                    dotnet test
```

## How to run

```sh
./build-backends.sh   # once: MaterialX with all backends
MX_INSTALL_DIR=install-full \
MX_COMPONENTS="MaterialXCore,MaterialXFormat,MaterialXGenShader,MaterialXGenGlsl,MaterialXGenOsl,MaterialXGenMdl,MaterialXGenMsl,MaterialXGenSlang" \
  ./generate.sh       # regenerate the API surface
./build-full.sh       # link out-full/mtlx.wasm
./run-tests.sh        # oracle + builds + all tests
```

## Test results (2026-12-22)

- Spike regression: **SPIKE PASS** on the original module and on
  the full module (superset confirmed).
- Suite: **26 passed, 0 failed, 0 skipped** — version, graph
  build/connect, XML round-trip byte-identical to the wheel
  (including re-read stability), `Document::validate`, 15/15 typed
  value round-trips, typed-helper canonical strings, managed math,
  **all 8 shader backends byte-identical**, malformed-XML →
  `MxException` (not a trap), handle dispose/reuse semantics.
- One test expectation was corrected during development: after an
  input is connected, `getValueString()` returns "" — verified
  identical in the Python wheel, so the library is faithful and
  the test now checks the value before connecting.
