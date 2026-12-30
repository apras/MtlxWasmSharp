// MxDiscoveryTests: probe for Mx.Initialize() auto-discovery
// (MxRuntime.Load()). The xUnit suite (tests/MtlxWasmSharp.Tests,
// DiscoveryTests) runs this program as a child process, once per
// scenario, in an arrangement it sets up: each scenario runs in its
// own process (the runtime is a singleton) from a fresh copy of the
// test build output.
// Usage: MxDiscoveryTests expect-load | expect-missing
using MtlxWasmSharp;

string mode = args.Length > 0 ? args[0] : "expect-load";
try
{
    Mx.Initialize();
}
catch (FileNotFoundException ex)
{
    if (mode == "expect-missing" && ex.Message.Contains("Searched:"))
    {
        Console.WriteLine("[PASS] discovery.missing (FileNotFoundException lists the searched paths)");
        return 0;
    }
    Console.WriteLine($"[FAIL] discovery: unexpected FileNotFoundException: {ex.Message}");
    return 1;
}
catch (Exception ex)
{
    Console.WriteLine($"[FAIL] discovery: unexpected {ex.GetType().Name}: {ex.Message}");
    return 1;
}
if (mode == "expect-missing")
{
    Console.WriteLine("[FAIL] discovery.missing: Initialize() succeeded but no module should be findable");
    return 1;
}
if (!MxRuntime.IsLoaded)
{
    Console.WriteLine("[FAIL] discovery: IsLoaded is false after Initialize()");
    return 1;
}
string version = Mx.Version;
if (!version.StartsWith("1.39", StringComparison.Ordinal))
{
    Console.WriteLine($"[FAIL] discovery: unexpected MaterialX version '{version}'");
    return 1;
}
using var doc = Mx.CreateDocument();
if (!doc.Validate())
{
    Console.WriteLine("[FAIL] discovery: a document with the library imported does not validate");
    return 1;
}
Console.WriteLine($"[PASS] discovery.load version={version}");
Console.WriteLine($"RESOLVED={MxRuntime.ResolvedModulePath}");
return 0;
