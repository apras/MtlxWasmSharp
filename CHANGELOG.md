# Changelog

All notable changes to MtlxWasmSharp are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.0] - 2026-12-25

First public release.

### Added

- Generated typed C# bindings for the real MaterialX 1.39.5, compiled
  to a WebAssembly (WASI) module and hosted in-process via Wasmtime
  51.0.2. No Python and no native MaterialX build are needed at
  runtime. Coverage: 130 of 153 classes and 1,150 of 1,478 methods;
  the uncovered set is listed in SUMMARY.md.
- Shader generation for all eight backends (GLSL, ESSL, Vulkan GLSL,
  WGSL, OSL, MDL, MSL, Slang). In the verification suite, the shaders
  generated through these bindings are byte-identical to the official
  Python wheel 1.39.5 across all backends (26/26 checks).
- `Mx.Initialize()` module auto-discovery: the module is found via
  `MTLX_WASM_SHARP_WASM_PATH`, next to the application (including
  under `runtimes/any/native`), in the per-user module directory, or
  by searching upward from the working directory. A lone `.br` is
  materialized into the per-user cache and verified against the
  adjacent `.sha256`.
- NuGet package `MtlxWasmSharp` published on nuget.org, with the
  module bundled under `runtimes/any/native`.
- `scripts/fetch-module.sh` / `.ps1` to fetch the module from the
  GitHub Release and verify its sha256 before installing it.

[Unreleased]: https://github.com/apras/MtlxWasmSharp/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/apras/MtlxWasmSharp/releases/tag/v0.1.0
