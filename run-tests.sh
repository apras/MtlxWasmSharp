#!/usr/bin/env bash
# Full test run:
#   1. Python oracle (official wheel 1.39.5) -> oracle-out/
#   2. dotnet build of the library + test suite
#   3. spike regression: the original MxSpike host against BOTH the
#      spike module (out/) and the full module (out-full/)
#   4. the xUnit suite (dotnet test): the generated-API checks
#      against the oracle, plus the module auto-discovery scenarios
#      (each scenario runs the MxDiscoveryTests probe as a child
#      process in an isolated arrangement)
# The spike regression stays a shell step: MxSpike hosts the raw
# module directly (below the library layer), including the original
# spike module, so it is an executable harness rather than a test
# of the library API.
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_ROOT="$HOME/.dotnet"
PATH="$HOME/.dotnet:$PATH"

echo "=== oracle (Python wheel) ==="
oracle/venv/bin/python oracle/oracle_full.py "$PWD/src-mtlx" "$PWD/oracle-out"

echo "=== build ==="
dotnet build tests/MtlxWasmSharp.Tests/MtlxWasmSharp.Tests.csproj -v q --nologo
dotnet build host/MxSpike.csproj -v q --nologo

echo "=== spike regression (original module) ==="
dotnet run --project host/MxSpike.csproj --no-build -- out/mtlx.wasm /tmp/mxspike-orig | tail -2
echo "=== spike regression (full module, superset) ==="
dotnet run --project host/MxSpike.csproj --no-build -- out-full/mtlx.wasm /tmp/mxspike-full | tail -2

echo "=== xUnit suite (API checks + discovery scenarios) ==="
MTLX_TEST_WASM="$PWD/out-full/mtlx.wasm" MTLX_TEST_ORACLE_DIR="$PWD/oracle-out" \
  dotnet test tests/MtlxWasmSharp.Tests/MtlxWasmSharp.Tests.csproj --no-build
