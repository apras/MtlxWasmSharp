using MtlxWasmSharp;

namespace MtlxWasmSharp.Tests;

/// <summary>Initializes the (singleton) runtime once per test class
/// against the module and oracle output selected by
/// <see cref="TestPaths"/>. Mx.Initialize is idempotent, so sharing
/// the fixture across classes is safe.</summary>
public sealed class ApiFixture
{
    public ApiFixture()
    {
        TestPaths.RequireFile(TestPaths.WasmPath,
            "build the module first (./build-full.sh) or set MTLX_TEST_WASM");
        TestPaths.RequireFile(Path.Combine(TestPaths.OracleDir, "version.txt"),
            "generate the oracle output first (see run-tests.sh) " +
            "or set MTLX_TEST_ORACLE_DIR");
        Mx.Initialize(TestPaths.WasmPath);
    }

    public string OracleFile(string name) => Path.Combine(TestPaths.OracleDir, name);
}
