// check-version-stamps.cs — verify that every version "stamp"
// recorded in the repo agrees with its source of truth.
//
// The stamp set is listed in docs/RELEASING.md ("Version stamp
// set"). When you bump a version, update the whole set, then run
// this script. Exit 0 = all stamps agree; exit 1 = at least one
// mismatch (each mismatch is printed).
//
// Sources of truth:
//   Library version  : src/MtlxWasmSharp/MtlxWasmSharp.csproj (<Version>)
//   Wasmtime version : same csproj (Wasmtime PackageReference)
//   MaterialX version: same csproj description / build scripts pin
//                      (checked via the RELEASING correspondence row)
//
// File-based C# program: run with `dotnet run scripts/check-version-stamps.cs`
// (no project file, no build step). Replaces check-version-stamps.sh.
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

string ScriptDir([CallerFilePath] string p = "") => Path.GetDirectoryName(p)!;
Directory.SetCurrentDirectory(Path.GetFullPath(Path.Combine(ScriptDir(), "..")));

int fail = 0;
void Mismatch(string msg) { Console.WriteLine($"MISMATCH: {msg}"); fail = 1; }
void Ok(string msg) => Console.WriteLine($"ok: {msg}");

const string Proj = "src/MtlxWasmSharp/MtlxWasmSharp.csproj";
string projText = File.Exists(Proj) ? File.ReadAllText(Proj) : "";
string libVer = Regex.Match(projText, @"<Version>([^<]+)").Groups[1].Value;
string wasmtimeVer = Regex.Match(projText, @"PackageReference Include=""Wasmtime"" Version=""([^""]+)").Groups[1].Value;

if (libVer == "" || wasmtimeVer == "")
{
    Console.Error.WriteLine($"FATAL: could not parse {Proj}");
    return 2;
}
Console.WriteLine($"sources of truth: library {libVer}, Wasmtime {wasmtimeVer}");

// --- Library version: fetch-script defaults and the RELEASING row ---
foreach (var f in new[] { "scripts/fetch-module.sh", "scripts/fetch-module.ps1" })
{
    if (File.ReadAllText(f).Contains($"v{libVer}"))
        Ok($"{f} defaults to v{libVer}");
    else
        Mismatch($"{f} does not default to v{libVer}");
}
string[] releasing = File.ReadAllLines("docs/RELEASING.md");
var rowLines = releasing.Where(l => l.StartsWith($"| {libVer} |")).ToList();
if (rowLines.Count > 0)
    Ok($"RELEASING correspondence row == {libVer}");
else
    Mismatch($"docs/RELEASING.md has no correspondence row for {libVer}");
if (rowLines.Any(l => l.Contains(wasmtimeVer)))
    Ok($"RELEASING correspondence row lists Wasmtime {wasmtimeVer}");
else
    Mismatch($"docs/RELEASING.md correspondence row lacks Wasmtime {wasmtimeVer}");

// --- MaterialX pin: build scripts and workflows must agree ---------
foreach (var f in new[] { "build.sh", "build-backends.sh",
                          ".github/workflows/ci.yml", ".github/workflows/release.yml" })
{
    if (File.ReadAllText(f).Contains("1.39.5"))
        Ok($"{f} pins MaterialX 1.39.5");
    else
        Mismatch($"{f} does not mention MaterialX 1.39.5");
}

if (fail != 0)
{
    Console.WriteLine("version stamp check FAILED — see docs/RELEASING.md \"Version stamp set\"");
    return 1;
}
Console.WriteLine("all version stamps agree");
return 0;
