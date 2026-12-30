using System.Diagnostics;
using System.Security.Cryptography;

namespace MtlxWasmSharp.Tests;

// Module auto-discovery scenarios, ported from
// tests/run-discovery-tests.sh. Each scenario runs the
// MxDiscoveryTests probe as a child process in its own arrangement:
// a fresh copy of the test output as the application directory, a
// controlled HOME / XDG_DATA_HOME / cwd, and a cleared environment.
// The probe has to run in a separate process because the runtime is
// a singleton and its own application base directory is part of what
// is being arranged. Requires the built module in out-full/
// (./build-full.sh).
public sealed class DiscoveryTests
{
    private static string Module =>
        Path.Combine(TestPaths.RepoRoot, "out-full", "mtlx.wasm");

    private static string ModuleBrotli =>
        Path.Combine(TestPaths.RepoRoot, "out-full", "mtlx.wasm.br");

    public DiscoveryTests()
    {
        TestPaths.RequireFile(Module, "run ./build-full.sh first");
        TestPaths.RequireFile(ModuleBrotli, "run ./build-full.sh first");
    }

    private sealed class Scenario : IDisposable
    {
        public required string Root { get; init; }
        public required string App { get; init; }
        public required string Home { get; init; }
        public required string Cwd { get; init; }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch { /* best effort */ }
        }
    }

    private static Scenario NewScenario(string name)
    {
        string root = Path.Combine(Path.GetTempPath(),
            "mtlx-discovery-" + name + "-" + Guid.NewGuid().ToString("N"));
        string app = Path.Combine(root, "app");
        string home = Path.Combine(root, "home");
        string cwd = Path.Combine(root, "cwd");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(cwd);
        CopyDirectory(AppContext.BaseDirectory, app);
        return new Scenario { Root = root, App = app, Home = home, Cwd = cwd };
    }

    private static void CopyDirectory(string source, string dest)
    {
        // AppContext.BaseDirectory ends with a directory separator;
        // go through relative paths so the mapping stays exact.
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(dest, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static (int ExitCode, string Output) RunProbe(
        Scenario s, string mode, string? cwd = null,
        IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = cwd ?? s.Cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(Path.Combine(s.App, "MxDiscoveryTests.dll"));
        psi.ArgumentList.Add(mode);
        // Mirror the shell harness's `env -i`: only PATH (plus
        // DOTNET_ROOT when set), HOME and XDG_DATA_HOME are passed.
        psi.Environment.Clear();
        psi.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } dr)
            psi.Environment["DOTNET_ROOT"] = dr;
        psi.Environment["HOME"] = s.Home;
        psi.Environment["XDG_DATA_HOME"] = Path.Combine(s.Home, "xdg-data");
        if (extraEnv != null)
            foreach (var kv in extraEnv)
                psi.Environment[kv.Key] = kv.Value;

        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(120_000))
        {
            p.Kill(entireProcessTree: true);
            Assert.Fail("discovery probe timed out");
        }
        return (p.ExitCode, stdout + stderr.GetAwaiter().GetResult());
    }

    private static void ExpectLoad(Scenario s, string? cwd = null,
        IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        var (exit, output) = RunProbe(s, "expect-load", cwd, extraEnv);
        Assert.True(exit == 0, $"probe failed (exit {exit}):\n{output}");
        Assert.Contains("[PASS]", output);
    }

    [Fact(DisplayName = "discovery.env")]
    public void Discovery_Env()
    {
        using var s = NewScenario("env");
        ExpectLoad(s, extraEnv: new Dictionary<string, string>
        {
            ["MTLX_WASM_SHARP_WASM_PATH"] = Module,
        });
    }

    [Fact(DisplayName = "discovery.assembly")]
    public void Discovery_Assembly()
    {
        using var s = NewScenario("assembly");
        File.Copy(Module, Path.Combine(s.App, "mtlx.wasm"));
        ExpectLoad(s);
    }

    [Fact(DisplayName = "discovery.userdir")]
    public void Discovery_UserDir()
    {
        using var s = NewScenario("userdir");
        string dir = Path.Combine(s.Home, "xdg-data", "MtlxWasmSharp");
        Directory.CreateDirectory(dir);
        File.Copy(Module, Path.Combine(dir, "mtlx.wasm"));
        ExpectLoad(s);
    }

    [Fact(DisplayName = "discovery.br")]
    public void Discovery_Brotli()
    {
        using var s = NewScenario("br");
        File.Copy(ModuleBrotli, Path.Combine(s.App, "mtlx.wasm.br"));
        string hash = Convert.ToHexString(
            SHA256.HashData(File.ReadAllBytes(Module))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(s.App, "mtlx.wasm.sha256"),
            $"{hash}  mtlx.wasm\n");
        var (exit, output) = RunProbe(s, "expect-load");
        Assert.True(exit == 0, $"probe failed (exit {exit}):\n{output}");
        // The module must have been materialized into the brotli cache.
        string resolved = output.Split('\n')
            .FirstOrDefault(l => l.StartsWith("RESOLVED=")) ?? "";
        Assert.Contains("brotli-modules", resolved);
    }

    [Fact(DisplayName = "discovery.clone")]
    public void Discovery_Clone()
    {
        using var s = NewScenario("clone");
        // cwd inside the repo: the upward search finds out-full/.
        ExpectLoad(s, cwd: Path.Combine(TestPaths.RepoRoot, "tests"));
    }

    [Fact(DisplayName = "discovery.missing")]
    public void Discovery_Missing()
    {
        using var s = NewScenario("missing");
        var (exit, output) = RunProbe(s, "expect-missing");
        Assert.True(exit == 0, $"probe failed (exit {exit}):\n{output}");
        Assert.Contains("[PASS]", output);
    }
}
