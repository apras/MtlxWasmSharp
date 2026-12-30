namespace MtlxWasmSharp.Tests;

/// <summary>Locates the repository root, the WASM module under test
/// and the oracle output directory. run-tests.sh sets MTLX_TEST_WASM
/// / MTLX_TEST_ORACLE_DIR explicitly; the defaults assume the
/// standard layout (module built into out-full/, oracle generated
/// into oracle-out/) so `dotnet test` also works standalone inside
/// a clone.</summary>
internal static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static string WasmPath { get; } =
        Environment.GetEnvironmentVariable("MTLX_TEST_WASM") is { Length: > 0 } p
            ? Path.GetFullPath(p)
            : Path.Combine(RepoRoot, "out-full", "mtlx.wasm");

    public static string OracleDir { get; } =
        Environment.GetEnvironmentVariable("MTLX_TEST_ORACLE_DIR") is { Length: > 0 } p
            ? Path.GetFullPath(p)
            : Path.Combine(RepoRoot, "oracle-out");

    private static string FindRepoRoot()
    {
        // Walk up from <root>/tests/MtlxWasmSharp.Tests/bin/<cfg>/net10.0/.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "run-tests.sh")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "could not locate the repository root (run-tests.sh) above " +
            AppContext.BaseDirectory);
    }

    public static void RequireFile(string path, string hint)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException($"missing {path}; {hint}");
    }
}
