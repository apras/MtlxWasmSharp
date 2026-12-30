// prepare_inventory.cs - Prepare umbrella.h + targets.txt for the
// ClangSharp extractor.
//
// Targets are the exported (MX_*_API) class definitions in the
// in-scope components, discovered by regex over the installed
// headers. The extractor does the real semantic parse; this is only
// discovery.
//
// File-based C# program (no project file):
//   dotnet run generator/prepare_inventory.cs
// Environment: MX_INSTALL_DIR (default install-mtlx), MX_COMPONENTS
// (comma-separated, default the spike configuration).
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

string ScriptDir([CallerFilePath] string p = "") => Path.GetDirectoryName(p)!;
string root = Path.GetFullPath(Path.Combine(ScriptDir(), ".."));
string inc = Path.Combine(root,
    Environment.GetEnvironmentVariable("MX_INSTALL_DIR") ?? "install-mtlx",
    "include");
string[] components = (Environment.GetEnvironmentVariable("MX_COMPONENTS")
    ?? "MaterialXCore,MaterialXFormat,MaterialXGenShader,MaterialXGenGlsl").Split(',');

var pat = new Regex(
    @"(?:class|struct)\s+MX_(?:CORE|FORMAT|GENSHADER|GENGLSL|GENOSL|GENMDL|GENMSL|GENSLANG)_API\s+(\w+)");
var headers = new List<string>();
var targets = new Dictionary<string, string>();
foreach (var comp in components)
{
    foreach (var (dp, files) in HeaderWalk.Walk(Path.Combine(inc, comp)))
    {
        foreach (var fn in files)
        {
            if (!fn.EndsWith(".h") || fn == "Export.h")
                continue;
            var path = Path.Combine(dp, fn);
            headers.Add(path);
            var text = HeaderWalk.ReadText(path);
            foreach (Match m in pat.Matches(text))
                targets.TryAdd(m.Groups[1].Value, path);
        }
    }
}

var genDir = Path.Combine(root, "generated");
Directory.CreateDirectory(genDir);
headers.Sort(StringComparer.Ordinal);
var sb = new StringBuilder();
foreach (var h in headers)
    sb.Append("#include \"").Append(HeaderWalk.RelPath(h, genDir)).Append("\"\n");
HeaderWalk.WriteText(Path.Combine(genDir, "umbrella.h"), sb.ToString());
var names = new List<string>(targets.Keys);
names.Sort(StringComparer.Ordinal);
sb.Clear();
foreach (var n in names)
    sb.Append(n).Append('\n');
HeaderWalk.WriteText(Path.Combine(genDir, "targets.txt"), sb.ToString());
Console.WriteLine($"headers={headers.Count} targets={targets.Count}");
foreach (var n in names)
    Console.WriteLine($"{n} {HeaderWalk.RelPath(targets[n], inc)}");

// --------------------------------------------------------------- helpers
// Shared file-walking helpers mirroring the semantics the generator
// relies on: directory traversal in OS (readdir) order like
// os.walk/scandir, file names sorted per directory, header text read
// as UTF-8 with invalid bytes dropped and newlines normalized.
static class HeaderWalk
{
    public static IEnumerable<(string Dir, List<string> Files)> Walk(string top)
    {
        var files = new List<string>();
        var subdirs = new List<string>();
        foreach (var e in Directory.EnumerateFileSystemEntries(top))
        {
            if (Directory.Exists(e))
            {
                if (!IsSymlink(e))
                    subdirs.Add(e);
            }
            else
            {
                files.Add(Path.GetFileName(e));
            }
        }
        files.Sort(StringComparer.Ordinal);
        yield return (top, files);
        foreach (var d in subdirs)
            foreach (var sub in Walk(d))
                yield return sub;
    }

    static bool IsSymlink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    public static string RelPath(string path, string start) =>
        Path.GetRelativePath(start, path).Replace(Path.DirectorySeparatorChar, '/');

    static readonly Encoding Utf8Ignore = Encoding.GetEncoding(
        "utf-8", EncoderFallback.ReplacementFallback, new SkipInvalidBytes());

    public static string ReadText(string path)
    {
        var text = Utf8Ignore.GetString(File.ReadAllBytes(path));
        return text.Replace("\r\n", "\n").Replace("\r", "\n");
    }

    public static void WriteText(string path, string text) =>
        File.WriteAllText(path, text, new UTF8Encoding(false));

    // Decoder fallback that drops invalid UTF-8 byte sequences
    // (the equivalent of Python's errors="ignore").
    sealed class SkipInvalidBytes : DecoderFallback
    {
        public override int MaxCharCount => 0;
        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer();

        sealed class Buffer : DecoderFallbackBuffer
        {
            public override int Remaining => 0;
            public override bool Fallback(byte[] bytesUnknown, int index) => true;
            public override char GetNextChar() => '\0';
            public override bool MovePrevious() => false;
        }
    }
}
