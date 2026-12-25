#!/usr/bin/env bash
# Full test run:
#   1. Python oracle (official wheel 1.39.5) -> oracle-out/
#   2. dotnet build of the library + test suite
#   3. spike regression: the original MxSpike host against BOTH the
#      spike module (out/) and the full module (out-full/)
#   4. the generated-API test suite against out-full/mtlx.wasm
#   5. module auto-discovery scenarios (tests/run-discovery-tests.sh)
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_ROOT="$HOME/.dotnet"
PATH="$HOME/.dotnet:$PATH"

echo "=== oracle (Python wheel) ==="
oracle/venv/bin/python oracle/oracle_full.py "$PWD/src-mtlx" "$PWD/oracle-out"

echo "=== build ==="
dotnet build tests/MxFullApiTests.csproj -v q --nologo
dotnet build host/MxSpike.csproj -v q --nologo

echo "=== spike regression (original module) ==="
dotnet run --project host/MxSpike.csproj --no-build -- out/mtlx.wasm /tmp/mxspike-orig | tail -2
echo "=== spike regression (full module, superset) ==="
dotnet run --project host/MxSpike.csproj --no-build -- out-full/mtlx.wasm /tmp/mxspike-full | tail -2

echo "=== full API tests ==="
dotnet run --project tests/MxFullApiTests.csproj --no-build -- out-full/mtlx.wasm oracle-out

echo "=== module auto-discovery ==="
bash tests/run-discovery-tests.sh
