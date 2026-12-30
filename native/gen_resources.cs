// gen_resources.cs - Embed the MaterialX `libraries/` tree as a C
// byte blob + index.
//
// Same pattern as UsdWasmSharp: resources are baked into the module
// as C arrays (not --embed-file, which would pull in a JS env
// import) and written into WASMFS by mx_init at startup.
//
// File-based C# program (no project file):
//   dotnet run native/gen_resources.cs -- <libraries_dir> <out_header>
// Guest paths are the paths relative to the parent of
// <libraries_dir>, e.g. "libraries/stdlib/stdlib_defs.mtlx".
using System.Text;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: gen_resources.cs <libraries_dir> <out_header>");
    return 1;
}
var libDir = Path.GetFullPath(args[0]);
var outPath = args[1];
var parent = Path.GetDirectoryName(libDir)!;

var entries = new List<(string Guest, int Offset, int Size)>();
var blob = new List<byte>();
foreach (var (dir, files) in ResourceWalk.Walk(libDir))
{
    foreach (var name in files)
    {
        var full = Path.Combine(dir, name);
        var guest = ResourceWalk.RelPath(full, parent);
        var data = File.ReadAllBytes(full);
        entries.Add((guest, blob.Count, data.Length));
        blob.AddRange(data);
    }
}
entries.Sort((x, y) =>
{
    var c = string.CompareOrdinal(x.Guest, y.Guest);
    if (c != 0) return c;
    c = x.Offset.CompareTo(y.Offset);
    return c != 0 ? c : x.Size.CompareTo(y.Size);
});

var sb = new StringBuilder();
sb.Append("#pragma once\n#include <cstdint>\n\n");
sb.Append("static const unsigned char kMxResourceBlob[] = {\n");
for (var i = 0; i < blob.Count; i += 20)
{
    sb.Append("    ");
    var n = Math.Min(20, blob.Count - i);
    for (var j = 0; j < n; j++)
    {
        if (j > 0) sb.Append(", ");
        sb.Append("0x").Append(blob[i + j].ToString("x2"));
    }
    sb.Append(",\n");
}
sb.Append("};\n\n");
sb.Append("struct MxResourceEntry { const char* path; uint32_t offset; uint32_t size; };\n");
sb.Append("static const MxResourceEntry kMxResources[] = {\n");
foreach (var (guest, off, size) in entries)
    sb.Append($"    {{ \"{guest}\", {off}, {size} }},\n");
sb.Append("};\n");
sb.Append($"static const int kMxResourceCount = {entries.Count};\n");
File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"embedded {entries.Count} files, {blob.Count} bytes -> {outPath}");
return 0;

// --------------------------------------------------------------- helpers
// Directory traversal mirroring os.walk: subdirectories in OS
// (readdir) order, file names sorted per directory.
static class ResourceWalk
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
}
