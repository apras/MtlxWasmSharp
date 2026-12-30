// gen_mxapi.cs - Full-API generator for the typed C# layer over
// MaterialX WASM.
//
// Adapted from the UsdWasmSharp generator approach (ClangSharp
// extractor model -> C ABI shim + typed C# facade + coverage
// report), retargeted at MaterialX's public headers (Core / Format
// / GenShader / GenGlsl).
//
// Inputs:
//   generated/model.json   - ClangSharp extractor model (see
//                            prepare_inventory.cs + generate.sh)
//   install-mtlx/include   - MaterialX headers (alias + free-function
//                            discovery by declaration scan)
// Outputs (generated/):
//   shim_generated.cpp     - one C ABI export per method/ctor/free
//                            function, try/catch contained
//   Generated.cs           - typed C# wrappers (handle objects, C#
//                            inheritance mirrors the C++ single
//                            inheritance chain over target classes)
//   coverage.json          - generated/excluded counts with reasons
//   exports.txt            - wasm export names for the build script
//
// Conventions (same as UsdWasmSharp): handle-based objects,
// tagged-wire arguments, pending-buffer results, C++ exceptions
// become error returns (MxException on the C# side), C++ API is
// canon.
//
// File-based C# program (no project file):
//   dotnet run generator/gen_mxapi.cs
// Environment: MX_INSTALL_DIR (default install-mtlx), MX_COMPONENTS
// (comma-separated, default the spike configuration).
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

string ScriptDir([CallerFilePath] string p = "") => Path.GetDirectoryName(p)!;
GenMxApi.Run(Path.GetFullPath(Path.Combine(ScriptDir(), "..")));

// ------------------------------------------------------------- helpers
// File-walking helpers mirroring the semantics the generator relies
// on: directory traversal in OS (readdir) order like os.walk /
// scandir, file names sorted per directory, header text read as
// UTF-8 with invalid bytes dropped and newlines normalized.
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

// Type classification result (the Python generator's info dicts).
sealed class Info
{
    public string Kind = "";
    public string? Cs;
    public string? Cpp;
    public string? Cppq;
    public string? Wire;
    public string? Cls;
    public string? Tmpl;
    public int N;
    public Info? Elem;
    public Info? A;
    public Info? B;
    public bool PointeeConst;
    public bool ElemPtr;
    public bool SharedContainer;
    public bool Borrowed;
    public bool IsPtr;
    public Info Clone() => (Info)MemberwiseClone();
}

sealed class EnumInfo
{
    public string Cs = "";
    public List<(string Name, long Value)> Members = new();
}

sealed class ClassInfo
{
    public string Name = "";
    public JsonObject Rec = null!;
    public string Header = "";
    public List<string> Bases = new();
    public bool Abstract;
    public List<JsonObject> Methods = new();
    public List<JsonObject> Ctors = new();

    public ClassInfo(string name, JsonObject rec, string header)
    {
        Name = name;
        Rec = rec;
        Header = header;
        if (rec["bases"] is JsonArray bases)
            foreach (var b in bases)
                if (b is JsonObject bo)
                    Bases.Add(GenMxApi.BaseName(
                        GenMxApi.JStr(bo["type"]?["spelling"]) ?? ""));
        Abstract = rec["traits"] is JsonObject traits && GenMxApi.JBool(traits["abstract"]);
        if (rec["methods"] is JsonArray methods)
            foreach (var m in methods)
                if (m is JsonObject mo
                    && GenMxApi.JStr(mo["access"]) == "PUBLIC"
                    && !GenMxApi.JBool(mo["destructor"])
                    && !GenMxApi.JBool(mo["isDeleted"]))
                    Methods.Add(mo);
        if (rec["ctors"] is JsonArray ctors)
            foreach (var c in ctors)
                if (c is JsonObject co
                    && GenMxApi.JStr(co["access"]) == "PUBLIC"
                    && !GenMxApi.JBool(co["isDeleted"])
                    && !GenMxApi.JBool(co["isCopy"])
                    && !GenMxApi.JBool(co["isMove"]))
                    Ctors.Add(co);
    }
}

sealed class RawParam
{
    public string? Name;
    public string Spelling = "";
    public JsonNode? TypeNode;
    public bool HasDefault;
}

sealed class FreeFunc
{
    public string Group = "";
    public string Name = "";
    public string Ret = "";
    public List<RawParam> Params = new();
}

// ------------------------------------------------------------- params
sealed class Param
{
    public string Name = "";
    public string Spelling = "";
    public JsonNode? Node;
    public bool HasDefault;
    public Info? Info;
    public string Direction = "in";     // in | out | inout
    public string Form = "value";       // value | ref | rref | ptr
    public bool PtrToShared;
    public string? Reason;

    public Param(RawParam raw, int i)
    {
        Name = string.IsNullOrEmpty(raw.Name) ? $"arg{i}" : raw.Name;
        Spelling = raw.Spelling;
        Node = raw.TypeNode;
        HasDefault = raw.HasDefault;
        Analyze();
    }

    void Analyze()
    {
        var s = Spelling.Trim();
        var form = GenMxApi.PtrOrRef(s);
        var isConst = GenMxApi.IsConstQualified(s);
        if (form == "ptr" && !isConst)
            Direction = HasDefault ? "out" : "inout";
        else if (form == "ref" && !isConst)
            Direction = "inout";
        Form = form;
        var (info, reason) = GenMxApi.Classify(s, Node);
        if (info == null)
        {
            Reason = reason;
            return;
        }
        if (info.Kind == "void")
        {
            Reason = "void parameter";
            return;
        }
        // const char* is a string input; char* with default is an
        // out buffer in C, which we do not support.
        if (form == "ptr" && info.Kind == "prim" && info.Cs == "char")
        {
            if (Direction == "in")
            {
                Info = new Info { Kind = "string", Cs = "string" };
                return;
            }
            Reason = "char* buffer parameter";
            return;
        }
        if (form == "ptr" && isConst && info.Kind == "string")
        {
            Reason = "const char* parameter is not a string input here";
            return;
        }
        Info = info;
        var baseName = GenMxApi.BaseName(s);
        PtrToShared = s.Contains("shared_ptr") || baseName.EndsWith("Ptr");
        if (info.Kind == "object" && form == "ptr" && !PtrToShared)
        {
            // A raw Cls* parameter is an input (often optional); the
            // callee cannot reseat our shared_ptr through it.
            Direction = "in";
        }
    }

    public string CsType
    {
        get
        {
            var t = Info!.Cs!;
            if (Info.Kind == "object")
                t += "?";
            if (Direction == "out")
                return $"out {t}";
            if (Direction == "inout")
                return $"ref {t}";
            return t;
        }
    }

    public string CppArg(string varName)
    {
        var info = Info!;
        if (info.Kind == "object")
        {
            var (_, mode) = GenMxApi.StorageOf(info.Cls!);
            if (mode == "value")
            {
                if (Form == "ptr")
                    return $"{varName}.get()";
                return $"*{varName}";
            }
            if (Form == "ptr")
            {
                if (PtrToShared)
                    return $"&{varName}";
                return $"{varName}.get()";
            }
            if (PtrToShared)
                return varName; // shared_ptr by value or by reference
            if (Form is "ref" or "rref")
                return $"*{varName}";
            return varName; // shared_ptr by value
        }
        if (info.Kind == "string" && Form == "ptr")
            return $"{varName}.c_str()";
        if (Form == "ptr")
            return $"&{varName}";
        return varName;
    }
}

// ------------------------------------------------------------- engine
static class GenMxApi
{
    static string Root = "";
    static string Inc = "";
    static string GenDir = "";
    static string[] Components = Array.Empty<string>();

    // Namespace of the generated C# facade (root namespace of the
    // library).
    const string CsNamespace = "MtlxWasmSharp";

    // ------------------------------------------------------------ tables
    // Value types mapped to C# structs (managed math, see MxTypes.cs).
    static readonly Dictionary<string, int> ValueTypes = new()
    {
        ["Vector2"] = 2, ["Vector3"] = 3, ["Vector4"] = 4,
        ["Color3"] = 3, ["Color4"] = 4, ["Matrix33"] = 9, ["Matrix44"] = 16,
    };

    // Classes not surfaced as wrappers, with the reason.
    static readonly Dictionary<string, string> ExcludedClasses = new()
    {
        ["Vector2"] = "value type mapped to a C# struct (managed math)",
        ["Vector3"] = "value type mapped to a C# struct (managed math)",
        ["Vector4"] = "value type mapped to a C# struct (managed math)",
        ["Color3"] = "value type mapped to a C# struct (managed math)",
        ["Color4"] = "value type mapped to a C# struct (managed math)",
        ["Matrix33"] = "value type mapped to a C# struct (managed math)",
        ["Matrix44"] = "value type mapped to a C# struct (managed math)",
        ["Exception"] = "exception type; native exceptions surface as MxException",
        ["ExceptionTypeError"] = "exception type; native exceptions surface as MxException",
        ["ExceptionParseError"] = "exception type; native exceptions surface as MxException",
        ["ExceptionFileMissing"] = "exception type; native exceptions surface as MxException",
        ["ExceptionFoundCycle"] = "exception type; native exceptions surface as MxException",
        ["ExceptionOrphanedElement"] = "exception type; native exceptions surface as MxException",
        ["ExceptionShaderGenError"] = "exception type; native exceptions surface as MxException",
        ["Edge"] = "operator-based graph iterator; traversal returns collections instead",
        ["TreeIterator"] = "operator-based iterator; traversal returns collections instead",
        ["GraphIterator"] = "operator-based iterator; traversal returns collections instead",
        ["InheritanceIterator"] = "operator-based iterator; traversal returns collections instead",
        ["ShaderGraphEdgeIterator"] = "operator-based iterator; traversal returns collections instead",
        ["ScopedFloatFormatting"] = "RAII scope guard, not a host-side object",
        ["ScopedSetVariableName"] = "RAII scope guard, not a host-side object",
        ["ShaderPortFlag"] = "flag constants container with no callable API",
        ["OcioColorManagementSystem"] = "guarded by MATERIALX_BUILD_OCIO, which is off in this build (OCIO not installed)",
    };

    // Polymorphic shared_ptr hierarchy roots (storage class per
    // hierarchy).
    static readonly List<string> RootHeads = new()
    {
        "Element", "Value", "GenUserData", "UnitConverter",
        "ColorManagementSystem", "ShaderGraphRefactor",
        "ShaderNodeImpl", "ShaderGenerator", "Syntax", "TypeSyntax",
        "ShaderNode", "ShaderPort", "HwResourceBindingContext",
    };

    static readonly HashSet<string> CsKeywords = new()
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch",
        "char", "checked", "class", "const", "continue", "decimal", "default",
        "delegate", "do", "double", "else", "enum", "event", "explicit",
        "extern", "false", "finally", "fixed", "float", "for", "foreach",
        "goto", "if", "implicit", "in", "int", "interface", "internal", "is",
        "lock", "long", "namespace", "new", "null", "object", "operator",
        "out", "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
        "stackalloc", "static", "string", "struct", "switch", "this", "throw",
        "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe",
        "ushort", "using", "virtual", "void", "volatile", "while",
    };

    static readonly Dictionary<string, (string Cs, string Wire)> Primitives = new()
    {
        ["bool"] = ("bool", "Bool"),
        ["int"] = ("int", "I32"), ["int32_t"] = ("int", "I32"),
        ["long"] = ("long", "I64"),
        ["unsigned int"] = ("uint", "U32"), ["uint32_t"] = ("uint", "U32"),
        ["uint"] = ("uint", "U32"),
        ["unsigned long"] = ("ulong", "U64"), ["uint64_t"] = ("ulong", "U64"),
        ["unsigned long long"] = ("ulong", "U64"),
        ["size_t"] = ("ulong", "U64"), ["std::size_t"] = ("ulong", "U64"),
        ["int64_t"] = ("long", "I64"),
        ["uint16_t"] = ("ushort", "U32"), ["int16_t"] = ("short", "I32"),
        ["uint8_t"] = ("byte", "U32"), ["int8_t"] = ("sbyte", "I32"),
        ["unsigned char"] = ("byte", "U32"),
        ["float"] = ("float", "F32"), ["double"] = ("double", "F64"),
        ["char"] = ("char", "I32"),
    };

    // ------------------------------------------------------------ state
    static readonly Dictionary<string, string> Aliases = new();
    static readonly Dictionary<(string Parent, string Name), EnumInfo> Enums = new();
    static readonly Dictionary<string, (string Parent, string Name)> EnumByName = new();
    static Dictionary<string, ClassInfo> Records = new();
    static Dictionary<string, ClassInfo> Targets = new();
    static readonly List<string> Exports = new();
    static readonly Dictionary<string, int> Coverage = new();
    static readonly List<(string Class, string Method, string Reason)> Excluded = new();

    static void Cov(string key, int delta = 1) =>
        Coverage[key] = Coverage.GetValueOrDefault(key) + delta;
    static int CovGet(string key) => Coverage.GetValueOrDefault(key);

    // ------------------------------------------------------------ JSON
    public static string? JStr(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static bool JBool(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static long JLong(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<long>(out var l)) return l;
            if (v.TryGetValue<double>(out var d)) return (long)d;
        }
        return 0;
    }
    static string MethodName(JsonObject m) => JStr(m["name"]) ?? "";

    // ------------------------------------------------------------ model
    static JsonObject LoadModel() =>
        (JsonObject)JsonNode.Parse(
            File.ReadAllText(Path.Combine(GenDir, "model.json")))!;

    static readonly Regex ClassDeclPat = new(
        @"(?:class|struct)\s+MX_(?:CORE|FORMAT|GENSHADER|GENGLSL|GENOSL|GENMDL|GENMSL|GENSLANG)_API\s+(\w+)");

    // name -> header path (from the prepare-inventory scan).
    static Dictionary<string, string> ScanTargets()
    {
        var targets = new Dictionary<string, string>();
        foreach (var comp in Components)
            foreach (var (dp, files) in HeaderWalk.Walk(Path.Combine(Inc, comp)))
                foreach (var fn in files)
                {
                    if (!fn.EndsWith(".h") || fn == "Export.h")
                        continue;
                    var path = Path.Combine(dp, fn);
                    var text = HeaderWalk.ReadText(path);
                    foreach (Match m in ClassDeclPat.Matches(text))
                        targets.TryAdd(m.Groups[1].Value, path);
                }
        return targets;
    }

    static (List<string> Names, Dictionary<string, string> TargetFiles) LoadTargets()
    {
        var names = new List<string>();
        foreach (var ln in File.ReadLines(Path.Combine(GenDir, "targets.txt")))
        {
            var t = ln.Trim();
            if (t.Length > 0)
                names.Add(t);
        }
        // Recompute the declaring file the same way prepare-inventory
        // did.
        return (names, ScanTargets());
    }

    static readonly Regex UsingPat = new(@"^using\s+(\w+)\s*=\s*(.+?);\s*$");

    static void BuildAliases()
    {
        // Namespace-scope `using X = ...;` aliases from the headers.
        foreach (var comp in Components)
            foreach (var (dp, files) in HeaderWalk.Walk(Path.Combine(Inc, comp)))
                foreach (var fn in files)
                {
                    if (!fn.EndsWith(".h"))
                        continue;
                    var text = HeaderWalk.ReadText(Path.Combine(dp, fn));
                    foreach (var line in text.Split('\n'))
                    {
                        var m = UsingPat.Match(line);
                        if (m.Success)
                            Aliases.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim());
                    }
                }
    }

    static readonly Regex AliasPat = new(@"^(const\s+)?([A-Za-z_]\w*)\s*(&&?|\*)?$");

    static string ResolveAlias(string spelling, int depth = 0)
    {
        // Substitute a bare alias name by its canonical spelling.
        if (depth > 6)
            return spelling;
        var s = spelling.Trim();
        var m = AliasPat.Match(s);
        if (m.Success && Aliases.TryGetValue(m.Groups[2].Value, out var canon))
        {
            var outS = (m.Groups[1].Success ? m.Groups[1].Value : "") + canon
                + (m.Groups[3].Success ? " " + m.Groups[3].Value : "");
            return ResolveAlias(outS, depth + 1);
        }
        return s;
    }

    public static string BaseName(string spelling)
    {
        var s = spelling.Trim();
        s = Regex.Replace(s, @"^const\s+", "");
        s = s.TrimEnd('&', '*', ' ').Trim();
        var lt = s.IndexOf('<');
        if (lt >= 0)
            s = s[..lt];
        var parts = s.Split("::");
        return parts[^1].Trim();
    }

    static List<string> SplitTemplateArgs(string inner)
    {
        var parts = new List<string>();
        var depth = 0;
        var cur = new StringBuilder();
        foreach (var ch in inner)
        {
            if (ch == '<')
                depth++;
            else if (ch == '>')
                depth--;
            if (ch == ',' && depth == 0)
            {
                parts.Add(cur.ToString().Trim());
                cur.Clear();
            }
            else
            {
                cur.Append(ch);
            }
        }
        if (cur.ToString().Trim().Length > 0)
            parts.Add(cur.ToString().Trim());
        return parts;
    }

    // ---------------------------------------------------- enum registry
    static void ScanEnums(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj["decl"] is JsonObject decl && JStr(decl["kind"]) == "enum")
            {
                var name = JStr(decl["spelling"]);
                var parent = JStr(decl["parentSpelling"]) ?? "";
                if (!string.IsNullOrEmpty(name) && !Enums.ContainsKey((parent, name)))
                {
                    var members = new List<(string Name, long Value)>();
                    if (decl["members"] is JsonArray arr)
                        foreach (var mm in arr)
                            if (mm is JsonObject mo)
                                members.Add((JStr(mo["name"]) ?? "", JLong(mo["value"])));
                    Enums[(parent, name)] = new EnumInfo
                    {
                        Cs = parent.Length > 0 ? parent + name : name,
                        Members = members,
                    };
                    EnumByName.TryAdd(name, (parent, name));
                }
            }
            foreach (var kv in obj)
                ScanEnums(kv.Value);
        }
        else if (node is JsonArray arr)
        {
            foreach (var v in arr)
                ScanEnums(v);
        }
    }

    // Python str.splitlines(): boundaries are \n, \r, \r\n, \v, \f,
    // \x1c-\x1e, \x85, \u2028, \u2029; no trailing empty element.
    static string[] PySplitLines(string s)
    {
        var lines = new List<string>();
        var cur = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch is '\r' or '\n' or '\v' or '\f' or '\x1c' or '\x1d'
                or '\x1e' or '\x85' or '\u2028' or '\u2029')
            {
                if (ch == '\r' && i + 1 < s.Length && s[i + 1] == '\n')
                    i++;
                lines.Add(cur.ToString());
                cur.Clear();
            }
            else
            {
                cur.Append(ch);
            }
        }
        if (cur.Length > 0)
            lines.Add(cur.ToString());
        return lines.ToArray();
    }

    // Python int(str) for the forms enumerator values take: optional
    // sign, decimal digits, single underscores between digits.
    static bool TryPyInt(string expr, out long val)
    {
        val = 0;
        var i = 0;
        var neg = false;
        if (i < expr.Length && (expr[i] == '+' || expr[i] == '-'))
        {
            neg = expr[i] == '-';
            i++;
        }
        if (i >= expr.Length)
            return false;
        long v = 0;
        var lastWasUnderscore = true; // a digit must come first
        for (; i < expr.Length; i++)
        {
            var c = expr[i];
            if (c == '_')
            {
                if (lastWasUnderscore)
                    return false;
                lastWasUnderscore = true;
                continue;
            }
            if (c < '0' || c > '9')
                return false;
            lastWasUnderscore = false;
            v = v * 10 + (c - '0');
        }
        if (lastWasUnderscore)
            return false;
        val = neg ? -v : v;
        return true;
    }

    static readonly Regex EnumPat = new(@"enum\s+(?:class\s+)?(\w+)\s*\{([^}]*)\}");

    static void FillEnumMembers()
    {
        // The extractor reports enum declarations without their
        // enumerators; parse them from the headers. Enums whose
        // members cannot be parsed are dropped (dependent methods
        // are then excluded as unknown-type, with the reason
        // visible).
        var wanted = new HashSet<string>();
        foreach (var k in Enums.Keys)
            wanted.Add(k.Name);
        var found = new Dictionary<string, List<(string Name, long Value)>>();
        foreach (var comp in Components)
            foreach (var (dp, files) in HeaderWalk.Walk(Path.Combine(Inc, comp)))
                foreach (var fn in files)
                {
                    if (!fn.EndsWith(".h"))
                        continue;
                    var text = HeaderWalk.ReadText(Path.Combine(dp, fn));
                    foreach (Match mm in EnumPat.Matches(text))
                    {
                        var name = mm.Groups[1].Value;
                        if (!wanted.Contains(name) || found.ContainsKey(name))
                            continue;
                        var body = string.Join("\n",
                            PySplitLines(mm.Groups[2].Value)
                                .Where(l => !l.Trim().StartsWith("#")));
                        var members = new List<(string Name, long Value)>();
                        var byname = new Dictionary<string, long>();
                        long val = -1;
                        var ok = true;
                        foreach (var rawItem in body.Split(','))
                        {
                            var item = rawItem.Trim();
                            if (item.Length > 0)
                                // A comma item may span lines when
                                // #if/#else branches were stripped;
                                // the first line is the enumerator
                                // for this platform branch.
                                item = PySplitLines(item)[0].Trim();
                            if (item.Length == 0 || item.StartsWith("//"))
                                continue;
                            string nm;
                            var eq = item.IndexOf('=');
                            if (eq >= 0)
                            {
                                nm = item[..eq].Trim();
                                var expr = item[(eq + 1)..].Trim();
                                var digits = expr.TrimStart('-');
                                if (digits.Length > 0
                                    && digits.All(c => c is >= '0' and <= '9'))
                                {
                                    if (!TryPyInt(expr, out val))
                                    {
                                        ok = false;
                                        break;
                                    }
                                }
                                else if (byname.TryGetValue(expr, out var bv))
                                {
                                    val = bv;
                                }
                                else if (expr.Length == 3 && expr[0] == '\'')
                                {
                                    val = expr[1];
                                }
                                else
                                {
                                    ok = false;
                                    break;
                                }
                            }
                            else
                            {
                                nm = item;
                                val += 1;
                            }
                            if (!Regex.IsMatch(nm, @"\A[A-Za-z_]\w*\z"))
                            {
                                ok = false;
                                break;
                            }
                            members.Add((nm, val));
                            byname[nm] = val;
                        }
                        if (ok && members.Count > 0)
                            found[name] = members;
                    }
                }
        foreach (var key in Enums.Keys.ToList())
        {
            if (Enums[key].Members.Count > 0)
                continue;
            if (found.TryGetValue(key.Name, out var mem))
            {
                Enums[key].Members = mem;
            }
            else
            {
                Enums.Remove(key);
                if (EnumByName.TryGetValue(key.Name, out var cur) && cur == key)
                    EnumByName.Remove(key.Name);
            }
        }
    }

    // ---------------------------------------------------- class model
    static void BuildClasses(JsonObject model, Dictionary<string, string> targetFiles)
    {
        var byName = new Dictionary<string, ClassInfo>();
        var recordsNode = (JsonObject)model["records"]!;
        foreach (var kv in recordsNode)
        {
            var rec = (JsonObject)kv.Value!;
            var f = JStr(rec["file"]) ?? "";
            if (!Path.IsPathRooted(f))
                // model.json records header paths relative to the
                // repo root (machine-independent); absolutize
                // against this checkout.
                f = Path.Combine(Root, f);
            if (!f.Contains("/include/MaterialX"))
                continue; // e.g. the std::exception record
            var name = JStr(rec["name"]) ?? "";
            // Prefer the record whose file matches the target scan.
            if (byName.ContainsKey(name)
                && (!targetFiles.TryGetValue(name, out var tf) || tf != f))
                continue;
            byName[name] = new ClassInfo(name, rec, f);
        }
        Records = byName;
        Targets = new Dictionary<string, ClassInfo>();
        foreach (var kv in targetFiles)
            if (byName.TryGetValue(kv.Key, out var ci))
                Targets[kv.Key] = ci;
    }

    public static List<string> Ancestors(string name)
    {
        // Transitive base-class names (records only), most-derived
        // first.
        var outList = new List<string>();
        void Walk(string n)
        {
            if (!Records.TryGetValue(n, out var ci))
                return;
            foreach (var b in ci.Bases)
                if (Records.ContainsKey(b) && !outList.Contains(b))
                {
                    outList.Add(b);
                    Walk(b);
                }
        }
        Walk(name);
        return outList;
    }

    static string? StorageRoot(string name)
    {
        if (RootHeads.Contains(name))
            return name;
        var anc = Ancestors(name);
        foreach (var head in RootHeads)
            if (anc.Contains(head))
                return head;
        return null;
    }

    static bool HasPtrAlias(string name)
    {
        var canon = Aliases.GetValueOrDefault(name + "Ptr", "")
            .Replace("std::", "").Replace("class ", "");
        return canon.Contains($"shared_ptr<{name}>");
    }

    public static (string Kind, string Mode) StorageOf(string name)
    {
        // (kind, mode): kind is the storage class name; mode
        // root/shared/value.
        var root = StorageRoot(name);
        if (root != null)
            return (root, "root");
        if (HasPtrAlias(name))
            return (name, "shared");
        return (name, "value");
    }

    static Info? MarkElemPtr(Info? info, string spelling)
    {
        // vector<ShaderNode*> elements are raw (borrowed) pointers,
        // not shared_ptr: flag them so encode/decode use the
        // borrowed path.
        if (info != null && info.Kind == "object"
            && spelling.Trim().TrimEnd('&', ' ').EndsWith("*"))
        {
            info = info.Clone();
            info.ElemPtr = true;
        }
        return info;
    }

    // --------------------------------------------------------- classify
    // Info kinds: void, prim, string, cstring, enum, struct, object,
    // list, map, set, pair
    static readonly Regex TemplatePat = new(
        @"^(?:std::)?(vector|unordered_map|map|unordered_set|set|pair|tuple|array|function)\s*<(.+)>$");
    static readonly Regex SharedPtrPat = new(
        @"^(?:std::)?shared_ptr<\s*(const\s+)?(?:class\s+)?([A-Za-z_][\w:]*)\s*>$");

    public static (Info? Info, string? Reason) Classify(
        string spelling, JsonNode? node, int depth = 0)
    {
        // Classify a C++ type spelling. Returns (info, reason).
        if (depth > 8)
            return (null, "type nesting too deep");
        var raw = spelling.Trim();
        var s = ResolveAlias(raw);
        s = Regex.Replace(s, @"\s+", " ");
        // Strip one level of pointer/reference for the core
        // classification; direction/constness is the param
        // analyzer's business.
        var core = Regex.Replace(s, @"^const\s+", "").TrimEnd('&', '*', ' ').Trim();
        var bn = BaseName(core);

        if (core == "void")
            return (new Info { Kind = "void", Cs = "void" }, null);
        if (Primitives.TryGetValue(core, out var prim))
            return (new Info { Kind = "prim", Cs = prim.Cs, Wire = prim.Wire, Cpp = core }, null);
        if (core is "string" or "std::string")
            return (new Info { Kind = "string", Cs = "string" }, null);
        if (core == "char")
            return (new Info { Kind = "prim", Cs = "char", Wire = "I32", Cpp = "int32_t" }, null);

        // Enum (via the model's declaration node)?
        if (node is JsonObject nodeObj && nodeObj["decl"] is JsonObject decl
            && JStr(decl["kind"]) == "enum")
        {
            var key = (JStr(decl["parentSpelling"]) ?? "",
                       JStr(decl["spelling"]) ?? "");
            if (Enums.TryGetValue(key, out var declEnum))
            {
                var (parent, nm) = key;
                var cppq = parent.Length > 0 ? $"mx::{parent}::{nm}" : $"mx::{nm}";
                return (new Info { Kind = "enum", Cs = declEnum.Cs, Cpp = core, Cppq = cppq }, null);
            }
        }
        if (EnumByName.TryGetValue(bn, out var ekey))
        {
            var einfo = Enums[ekey];
            var (parent, nm) = ekey;
            var cppq = parent.Length > 0 ? $"mx::{parent}::{nm}" : $"mx::{nm}";
            return (new Info { Kind = "enum", Cs = einfo.Cs, Cpp = core, Cppq = cppq }, null);
        }

        if (ValueTypes.TryGetValue(bn, out var ncomp))
            return (new Info { Kind = "struct", Cs = bn, Cpp = bn, N = ncomp }, null);

        // Templates.
        var tm = TemplatePat.Match(core);
        if (tm.Success)
        {
            var tmpl = tm.Groups[1].Value;
            var args = SplitTemplateArgs(tm.Groups[2].Value);
            switch (tmpl)
            {
                case "vector":
                {
                    var (sub, reason) = Classify(args[0], null, depth + 1);
                    if (sub == null)
                        return (null, $"vector element: {reason}");
                    sub = MarkElemPtr(sub, args[0]);
                    return (new Info { Kind = "list", Cs = $"List<{sub!.Cs}>", Elem = sub, Cpp = core }, null);
                }
                case "unordered_map":
                case "map":
                {
                    var (k, _) = Classify(args[0], null, depth + 1);
                    var (v, vr) = Classify(args[1], null, depth + 1);
                    if (k == null || k.Kind != "string")
                        return (null, "map with non-string key");
                    if (v == null)
                        return (null, $"map value: {vr}");
                    v = MarkElemPtr(v, args[1]);
                    return (new Info { Kind = "map", Cs = $"Dictionary<string, {v!.Cs}>", Elem = v, Cpp = core, Tmpl = tmpl }, null);
                }
                case "unordered_set":
                case "set":
                {
                    var (sub, reason) = Classify(args[0], null, depth + 1);
                    if (sub == null)
                        return (null, $"set element: {reason}");
                    sub = MarkElemPtr(sub, args[0]);
                    return (new Info { Kind = "set", Cs = $"List<{sub!.Cs}>", Elem = sub, Cpp = core, Tmpl = tmpl }, null);
                }
                case "pair":
                {
                    var (a, ar) = Classify(args[0], null, depth + 1);
                    var (b, br) = Classify(args[1], null, depth + 1);
                    if (a == null)
                        return (null, $"pair first: {ar}");
                    if (b == null)
                        return (null, $"pair second: {br}");
                    return (new Info { Kind = "pair", Cs = $"({a.Cs}, {b.Cs})", A = a, B = b, Cpp = core }, null);
                }
                case "tuple":
                    return (null, "std::tuple");
                case "array":
                    return (null, "std::array");
                case "function":
                    return (null, "callback (std::function)");
            }
        }

        if (core.Contains("function<") || core.StartsWith("std::function"))
            return (null, "callback (std::function)");
        if (bn is "istream" or "ostream" or "iostream")
            return (null, "stream type");
        if (bn.EndsWith("Iterator") || bn == "Edge")
            return (null, "native iterator type");
        if (core is "void *" or "void")
            return (null, "void pointer");

        // shared_ptr<X> / shared_ptr<const X>
        var sm = SharedPtrPat.Match(core);
        if (sm.Success)
        {
            var cls = sm.Groups[2].Value.Split("::")[^1];
            if (Records.ContainsKey(cls))
            {
                var info = new Info { Kind = "object", Cs = cls, Cls = cls };
                if (sm.Groups[1].Success)
                    info.PointeeConst = true;
                return (info, null);
            }
            if (Aliases.TryGetValue(cls, out var aliasTarget))
            {
                // shared_ptr to an alias (e.g. ShaderMetadataVecPtr
                // is a shared_ptr to a vector): classify the target,
                // keeping the shared_ptr wrapper for container
                // targets.
                var (sub, sreason) = Classify(aliasTarget, null, depth + 1);
                if (sub != null && sub.Kind is "list" or "set" or "map")
                {
                    sub = sub.Clone();
                    sub.SharedContainer = true;
                }
                return (sub, sreason);
            }
            return (null, $"shared_ptr to unknown class {cls}");
        }

        // A record class (target or base-layer), by value/reference/
        // pointer.
        if (Records.ContainsKey(bn))
        {
            if (ExcludedClasses.TryGetValue(bn, out var why)
                && !ValueTypes.ContainsKey(bn))
                return (null, $"class {bn} is not surfaced ({why})");
            return (new Info { Kind = "object", Cs = bn, Cls = bn }, null);
        }
        if (ValueTypes.TryGetValue(bn, out var ncomp2))
            return (new Info { Kind = "struct", Cs = bn, Cpp = bn, N = ncomp2 }, null);
        return (null, $"unknown type '{spelling}'");
    }

    public static bool IsConstQualified(string spelling) =>
        spelling.Trim().StartsWith("const ");

    public static string PtrOrRef(string spelling)
    {
        var s = spelling.Trim();
        if (s.EndsWith("&&"))
            return "rref";
        if (s.EndsWith("&"))
            return "ref";
        if (s.EndsWith("*"))
            return "ptr";
        return "value";
    }

    // --------------------------------------------------------- C++ side
    static string CppTypeOf(Info info)
    {
        // The C++ local-variable type for a decoded value.
        if (info.SharedContainer)
        {
            var inner = info.Clone();
            inner.SharedContainer = false;
            return $"std::shared_ptr<{CppTypeOf(inner)}>";
        }
        switch (info.Kind)
        {
            case "prim":
                if (!string.IsNullOrEmpty(info.Cpp))
                    return info.Cpp;
                return info.Cs switch
                {
                    "bool" => "bool", "int" => "int", "long" => "int64_t",
                    "uint" => "uint32_t", "ulong" => "uint64_t",
                    "ushort" => "uint16_t", "short" => "int16_t",
                    "byte" => "uint8_t", "sbyte" => "int8_t",
                    "float" => "float", "double" => "double",
                    "char" => "char",
                    _ => "void",
                };
            case "string":
                return "std::string";
            case "enum":
                return info.Cppq!;
            case "struct":
                return $"mx::{info.Cpp}";
            case "object":
                return $"mx::{info.Cls}";
            case "list":
                return $"std::vector<{CppStorageOf(info.Elem!)}>";
            case "map":
                return $"std::{info.Tmpl ?? "unordered_map"}<std::string, {CppStorageOf(info.Elem!)}>";
            case "set":
                return $"std::{info.Tmpl ?? "unordered_set"}<{CppStorageOf(info.Elem!)}>";
            case "pair":
                return $"std::pair<{CppStorageOf(info.A!)}, {CppStorageOf(info.B!)}>";
            default:
                return "void";
        }
    }

    static string CppStorageOf(Info info)
    {
        // Element type inside a C++ container.
        if (info.Kind == "object")
        {
            if (info.ElemPtr)
                return $"mx::{info.Cls}*";
            var (_, mode) = StorageOf(info.Cls!);
            if (mode == "value")
                return $"mx::{info.Cls}";
            if (info.PointeeConst)
                return $"std::shared_ptr<const mx::{info.Cls}>";
            return $"std::shared_ptr<mx::{info.Cls}>";
        }
        return CppTypeOf(info);
    }

    static readonly HashSet<string> NonpolymorphicRoots = new() { "ShaderPort" };

    static string CppRetrieve(string cls, string varName)
    {
        // Statements producing std::shared_ptr<mx::cls> in `varName`
        // from a handle expr.
        var (kind, mode) = StorageOf(cls);
        var cast = NonpolymorphicRoots.Contains(kind)
            ? "static_pointer_cast" : "dynamic_pointer_cast";
        if (mode == "root")
        {
            if (kind == cls)
                return $"auto {varName} = mxGetHandle<mx::{cls}>(__h, \"{kind}\");\n"
                    + $"        if (__h && !{varName}) return mxFail(\"bad {cls} handle\");";
            return $"auto __root_{varName} = mxGetHandle<mx::{kind}>(__h, \"{kind}\");\n"
                + $"        auto {varName} = __root_{varName} ? std::{cast}<mx::{cls}>(__root_{varName}) : nullptr;\n"
                + $"        if (__h && !{varName}) return mxFail(\"bad {cls} handle\");";
        }
        return $"auto {varName} = mxGetHandle<mx::{cls}>(__h, \"{kind}\");\n"
            + $"        if (__h && !{varName}) return mxFail(\"bad {cls} handle\");";
    }

    static string CppStore(Info info, string expr)
    {
        // Statement(s) encoding an object result into writer w via
        // handle.
        var cls = info.Cls!;
        var (kind, mode) = StorageOf(cls);
        if (info.PointeeConst && mode != "value")
            expr = $"std::const_pointer_cast<mx::{cls}>({expr})";
        if (mode == "root")
            return $"mxEncHandle(w, {expr} ? mxAddHandle<mx::{kind}>(\"{kind}\", "
                + $"std::static_pointer_cast<mx::{kind}>({expr})) : 0);";
        return $"mxEncHandle(w, mxAddHandle<mx::{cls}>(\"{kind}\", {expr}));";
    }

    static string CppEncode(Info info, string expr)
    {
        // C++ statement encoding `expr` (of info's type) into
        // writer w.
        if (info.SharedContainer)
        {
            var inner = info.Clone();
            inner.SharedContainer = false;
            return CppEncode(inner, $"(*{expr})");
        }
        switch (info.Kind)
        {
            case "void":
                return "mxEncNone(w);";
            case "prim":
                return info.Wire switch
                {
                    "Bool" => $"mxEncBool(w, {expr});",
                    "I32" => $"mxEncI32(w, static_cast<int32_t>({expr}));",
                    "I64" => $"mxEncI64(w, static_cast<int64_t>({expr}));",
                    "U32" => $"mxEncU32(w, static_cast<uint32_t>({expr}));",
                    "U64" => $"mxEncU64(w, static_cast<uint64_t>({expr}));",
                    "F32" => $"mxEncF32(w, {expr});",
                    "F64" => $"mxEncF64(w, {expr});",
                    _ => "mxEncNone(w);",
                };
            case "string":
                return $"mxEncStr(w, {expr});";
            case "enum":
                return $"mxEncI64(w, static_cast<int64_t>({expr}));";
            case "struct":
                return $"mxEncFloatArray(w, {expr}, {info.N});";
            case "object":
            {
                var (kind, mode) = StorageOf(info.Cls!);
                if (info.ElemPtr)
                {
                    var owner = "self ? (g_mxTable.count(self) ? g_mxTable[self].ptr : std::shared_ptr<void>()) : std::shared_ptr<void>()";
                    return $"mxEncHandle(w, {expr} ? mxAddBorrowed<mx::{kind}>"
                        + $"(\"{kind}\", const_cast<mx::{kind}*>(static_cast<const mx::{kind}*>({expr})), {owner}) : 0);";
                }
                if (mode == "value")
                    return $"mxEncHandle(w, mxAddHandle<mx::{info.Cls}>"
                        + $"(\"{kind}\", std::make_shared<mx::{info.Cls}>({expr})));";
                return CppStore(info, expr);
            }
            case "list":
            case "set":
            {
                var e = info.Elem!;
                return $"{{ w.u8(MxList); w.pod<uint32_t>(static_cast<uint32_t>({expr}.size())); "
                    + $"for (const auto& __e : {expr}) {{ {CppEncode(e, "__e")} }} }}";
            }
            case "map":
            {
                var e = info.Elem!;
                return $"{{ w.u8(MxMap); w.pod<uint32_t>(static_cast<uint32_t>({expr}.size())); "
                    + $"for (const auto& __kv : {expr}) {{ w.str(__kv.first); {CppEncode(e, "__kv.second")} }} }}";
            }
            case "pair":
                return "{ " + CppEncode(info.A!, $"({expr}).first") + " "
                    + CppEncode(info.B!, $"({expr}).second") + " }";
            default:
                return "mxEncNone(w);";
        }
    }

    static string CppDecodeStorage(Info info, string varName)
    {
        // Decode into a variable of cpp_storage_of(info) type.
        if (info.Kind == "object")
        {
            var (_, mode) = StorageOf(info.Cls!);
            if (info.ElemPtr)
                return CppDecode(info, varName + "_sp") + "\n        "
                    + $"mx::{info.Cls}* {varName} = {varName}_sp ? {varName}_sp.get() : nullptr;";
            if (mode == "value")
                return CppDecode(info, varName + "_sp") + "\n        "
                    + $"mx::{info.Cls} {varName} = *{varName}_sp;";
        }
        return CppDecode(info, varName);
    }

    static string CppDecode(Info info, string varName)
    {
        // C++ statements decoding a value of info's type into
        // `varName`.
        if (info.SharedContainer)
        {
            var inner = info.Clone();
            inner.SharedContainer = false;
            var plain = CppTypeOf(inner);
            return CppDecode(inner, varName + "_tmp") + "\n        "
                + $"std::shared_ptr<{plain}> {varName} = "
                + $"std::make_shared<{plain}>({varName}_tmp);";
        }
        switch (info.Kind)
        {
            case "prim":
            {
                var fn = info.Wire switch
                {
                    "Bool" => "mxDecBool", "I32" => "mxDecI32",
                    "I64" => "mxDecI64", "U32" => "mxDecU32",
                    "U64" => "mxDecU64", "F32" => "mxDecF32",
                    "F64" => "mxDecF64", _ => "mxDecI32",
                };
                return $"{CppTypeOf(info)} {varName} = {fn}(r);";
            }
            case "string":
                return $"std::string {varName} = mxDecStr(r);";
            case "enum":
                return $"{info.Cppq} {varName} = static_cast<{info.Cppq}>(mxDecI64(r));";
            case "struct":
                return $"mx::{info.Cpp} {varName} = mxDecFloatArray<mx::{info.Cpp}>(r, {info.N});";
            case "object":
            {
                var cls = info.Cls!;
                return $"int __h_{varName} = r.handle();\n        "
                    + CppRetrieve(cls, varName).Replace("__h", $"__h_{varName}")
                    + $"\n        (void){varName};";
            }
            case "list":
            {
                var e = info.Elem!;
                return $"{CppTypeOf(info)} {varName};\n        "
                    + "{ if (r.u8() != MxList) throw std::runtime_error(\"wire: expected list\"); "
                    + $"uint32_t __n = r.pod<uint32_t>(); {varName}.reserve(__n); "
                    + "for (uint32_t __i = 0; __i < __n; __i++) { "
                    + CppDecodeStorage(e, "__e")
                    + $" {varName}.push_back(__e); }} }}";
            }
            case "set":
            {
                var e = info.Elem!;
                return $"{CppTypeOf(info)} {varName};\n        "
                    + "{ if (r.u8() != MxList) throw std::runtime_error(\"wire: expected list\"); "
                    + "uint32_t __n = r.pod<uint32_t>(); "
                    + "for (uint32_t __i = 0; __i < __n; __i++) { "
                    + CppDecodeStorage(e, "__e")
                    + $" {varName}.insert(__e); }} }}";
            }
            case "map":
            {
                var e = info.Elem!;
                return $"{CppTypeOf(info)} {varName};\n        "
                    + "{ if (r.u8() != MxMap) throw std::runtime_error(\"wire: expected map\"); "
                    + "uint32_t __n = r.pod<uint32_t>(); "
                    + "for (uint32_t __i = 0; __i < __n; __i++) { std::string __k = r.str(); "
                    + CppDecodeStorage(e, "__e")
                    + $" {varName}[__k] = __e; }} }}";
            }
            case "pair":
                return $"{CppTypeOf(info)} {varName};\n        "
                    + CppDecodeStorage(info.A!, "__pa")
                    + "\n        " + CppDecodeStorage(info.B!, "__pb")
                    + $"\n        {varName} = {{" + "__pa, __pb" + "};";
            default:
                return "";
        }
    }

    // ---------------------------------------------------------- C# side
    static string CsWrite(Info info, string varName)
    {
        switch (info.Kind)
        {
            case "prim":
                if (info.Cs == "char")
                    return $"__w.WriteInt({varName});";
                return info.Wire switch
                {
                    "Bool" => $"__w.WriteBool({varName});",
                    "I32" => $"__w.WriteInt({varName});",
                    "I64" => $"__w.WriteLong({varName});",
                    "U32" => $"__w.WriteUInt({varName});",
                    "U64" => $"__w.WriteULong({varName});",
                    "F32" => $"__w.WriteFloat({varName});",
                    "F64" => $"__w.WriteDouble({varName});",
                    _ => "__w.WriteNone();",
                };
            case "string":
                return $"__w.WriteString({varName});";
            case "enum":
                return $"__w.WriteLong((long){varName});";
            case "struct":
                return $"__w.WriteFloatArray({varName}.ToArray());";
            case "object":
                return $"__w.WriteHandle({varName});";
            case "list":
            case "set":
                return $"__w.WriteList({varName}, __e => {{ {CsWrite(info.Elem!, "__e")} }});";
            case "map":
                return $"__w.WriteMap({varName}, __v => {{ {CsWrite(info.Elem!, "__v")} }});";
            case "pair":
                return "{ " + CsWrite(info.A!, varName + ".Item1") + " "
                    + CsWrite(info.B!, varName + ".Item2") + " }";
            default:
                return "__w.WriteNone();";
        }
    }

    static string CsRead(Info info)
    {
        switch (info.Kind)
        {
            case "void":
                return "__r.ReadNone();";
            case "prim":
                return info.Cs switch
                {
                    "bool" => "__r.ReadBool()", "int" => "__r.ReadInt()",
                    "long" => "__r.ReadLong()", "uint" => "__r.ReadUInt()",
                    "ulong" => "__r.ReadULong()",
                    "ushort" => "(ushort)__r.ReadUInt()",
                    "short" => "(short)__r.ReadInt()",
                    "byte" => "(byte)__r.ReadUInt()",
                    "sbyte" => "(sbyte)__r.ReadInt()",
                    "float" => "__r.ReadFloat()",
                    "double" => "__r.ReadDouble()",
                    "char" => "(char)__r.ReadInt()",
                    _ => "__r.ReadNone()",
                };
            case "string":
                return "__r.ReadString()";
            case "enum":
                return $"({info.Cs})__r.ReadLong()";
            case "struct":
                return $"{info.Cs}.FromArray(__r.ReadFloatArray())";
            case "object":
                return $"MxHandleObject.Wrap(__r.ReadHandle(), __h => new {info.Cs}(__h))";
            case "list":
            case "set":
                if (info.Elem!.Kind == "object")
                    return $"__r.ReadList(() => {CsRead(info.Elem)})"
                        + $".OfType<{info.Elem.Cs}>().ToList()";
                return $"__r.ReadList(() => {CsRead(info.Elem)})";
            case "map":
                if (info.Elem!.Kind == "object")
                    return $"__r.ReadMap(() => {CsRead(info.Elem)})"
                        + ".Where(__kv => __kv.Value != null)"
                        + ".ToDictionary(__kv => __kv.Key, __kv => __kv.Value!)";
                return $"__r.ReadMap(() => {CsRead(info.Elem)})";
            case "pair":
                return $"({CsRead(info.A!)}, {CsRead(info.B!)})";
            default:
                return "__r.ReadNone()";
        }
    }

    static string CsParamName(string name, int i)
    {
        var n = string.IsNullOrEmpty(name) ? $"arg{i}" : name;
        n = Regex.Replace(n, @"\W", "_");
        if (CsKeywords.Contains(n))
            n = "@" + n;
        if (n.Length > 0 && char.IsUpper(n[0]))
            n = char.ToLowerInvariant(n[0]) + n[1..];
        return n;
    }

    static string CsMethodName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return name;
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    // --------------------------------------------------------- emission
    static void NoteExcluded(string cls, string method, string reason)
    {
        Excluded.Add((cls, method, reason));
        Cov("methods_excluded");
    }

    static List<int> ArityVariants(List<Param> paramsList)
    {
        // Full arity plus prefixes where all remaining params
        // default.
        var variants = new List<int> { paramsList.Count };
        var k = paramsList.Count;
        while (k > 0 && paramsList[k - 1].HasDefault)
        {
            k -= 1;
            variants.Add(k);
        }
        return variants;
    }

    static RawParam RawParamOf(JsonObject raw)
    {
        var typeNode = raw["type"] as JsonObject;
        return new RawParam
        {
            Name = JStr(raw["name"]),
            Spelling = typeNode != null ? JStr(typeNode["spelling"]) ?? "" : "",
            TypeNode = typeNode,
            HasDefault = JBool(raw["hasDefault"]),
        };
    }

    static (List<Param>? Params, Info? Ret, string? Reason) AnalyzeMethod(
        string ownerCls, JsonObject m, bool isCtor = false)
    {
        // Returns (params, ret_info, reason).
        var paramsList = new List<Param>();
        if (m["params"] is JsonArray rawParams)
        {
            var i = 0;
            foreach (var rawNode in rawParams)
            {
                var p = new Param(RawParamOf((JsonObject)rawNode!), i);
                if (p.Reason != null)
                    return (null, null, $"parameter '{p.Name}': {p.Reason}");
                paramsList.Add(p);
                i++;
            }
        }
        if (isCtor)
            return (paramsList,
                    new Info { Kind = "object", Cs = ownerCls, Cls = ownerCls },
                    null);
        var retSpelling = m["resultType"] is JsonObject rt
            ? JStr(rt["spelling"]) ?? "void" : "void";
        if (BaseName(retSpelling) == "char" && retSpelling.Contains("*"))
            return (paramsList, new Info { Kind = "string", Cs = "string" }, null);
        var (ret, reason) = Classify(retSpelling, m["resultType"]);
        if (ret == null)
            return (null, null, $"return: {reason}");
        var form = PtrOrRef(retSpelling);
        if (ret.Kind == "object" && (form == "ref" || form == "ptr"))
        {
            ret = ret.Clone();
            ret.Borrowed = true;
            ret.IsPtr = form == "ptr";
        }
        if (ret.Kind != "object" && form == "ptr" && ret.Kind != "string")
            return (null, null, "return: pointer to non-object type");
        return (paramsList, ret, null);
    }

    static string EmitCppCall(string ownerCls, string name, List<Param> paramsList,
        Info retInfo, bool isStatic, int variantN, string callPrefix,
        int? exportIdx = null)
    {
        // Emit one C ABI export. callPrefix builds the invocation
        // target: for methods it is '__obj->' or 'mx::Cls::'; for
        // free functions ''. variantN selects the arity variant
        // (params[:variantN]); the export name carries exportIdx (a
        // per-class counter), NOT the variant number.
        var export = $"mxgen_{ownerCls}_{name}_{exportIdx ?? variantN}";
        Exports.Add(export);
        var lines = new List<string>
        {
            $"extern \"C\" int {export}(int self, const uint8_t* in, int inLen, uint8_t* out, int outCap) {{",
            "    try {",
            "        MxReader r; r.p = in; r.len = static_cast<size_t>(inLen);",
        };
        if (!isStatic)
            lines.Add("        " + CppRetrieve(ownerCls, "__obj").Replace("__h", "self"));
        var useParams = paramsList.Take(variantN).ToList();
        var callArgs = new List<string>();
        var outs = new List<(Param P, string Var)>();
        for (var i = 0; i < useParams.Count; i++)
        {
            var p = useParams[i];
            var varName = $"a{i}";
            if (p.Direction == "out")
            {
                // Default-constructed local; pointer params pass
                // &local.
                if (p.Info!.Kind == "object"
                    && StorageOf(p.Info.Cls!).Mode == "value")
                {
                    lines.Add($"        mx::{p.Info.Cls} {varName}{{}};");
                    callArgs.Add(p.Form == "ptr" ? $"&{varName}" : varName);
                }
                else if (p.Info.Kind == "object")
                {
                    lines.Add($"        std::shared_ptr<mx::{p.Info.Cls}> {varName};");
                    callArgs.Add(p.Form == "ptr" ? $"&{varName}" : varName);
                }
                else
                {
                    lines.Add($"        {CppTypeOf(p.Info)} {varName}{{}};");
                    callArgs.Add(p.Form == "ptr" ? $"&{varName}" : varName);
                }
                outs.Add((p, varName));
            }
            else
            {
                lines.Add("        " + CppDecode(p.Info!, varName));
                callArgs.Add(p.CppArg(varName));
                if (p.Direction == "inout")
                    outs.Add((p, varName));
            }
        }
        var invokeArgs = string.Join(", ", callArgs);
        if (retInfo.Kind == "void")
        {
            lines.Add($"        {callPrefix}{name}({invokeArgs});");
            lines.Add("        MxWriter w; mxEncNone(w);");
        }
        else
        {
            lines.Add($"        decltype(auto) __res = {callPrefix}{name}({invokeArgs});");
            lines.Add("        MxWriter w;");
            // Reference/pointer returns of objects are borrowed from
            // self.
            if (retInfo.Kind == "object" && retInfo.Borrowed)
            {
                var cls = retInfo.Cls!;
                var (kind, mode) = StorageOf(cls);
                if (mode == "value")
                {
                    if (retInfo.IsPtr)
                        lines.Add($"        mxEncHandle(w, __res ? mxAddHandle<mx::{cls}>(\"{kind}\", std::make_shared<mx::{cls}>(*__res)) : 0);");
                    else
                        lines.Add($"        mxEncHandle(w, mxAddHandle<mx::{cls}>(\"{kind}\", std::make_shared<mx::{cls}>(__res)));");
                }
                else
                {
                    var owner = "self ? g_mxTable.count(self) ? g_mxTable[self].ptr : std::shared_ptr<void>() : std::shared_ptr<void>()";
                    var ptrExpr = retInfo.IsPtr ? "__res" : "&__res";
                    lines.Add($"        mxEncHandle(w, mxAddBorrowed<mx::{kind}>(\"{kind}\", const_cast<mx::{kind}*>(static_cast<const mx::{kind}*>({ptrExpr})), {owner}));");
                }
            }
            else
            {
                lines.Add("        " + CppEncode(retInfo, "__res"));
            }
        }
        foreach (var (p, varName) in outs)
        {
            if (p.Info!.Kind == "object")
            {
                var (kind2, mode2) = StorageOf(p.Info.Cls!);
                if (mode2 == "value" && p.Form == "ptr" && !p.PtrToShared)
                    lines.Add("        " + $"mxEncHandle(w, mxAddHandle<mx::{p.Info.Cls}>(\"{kind2}\", std::make_shared<mx::{p.Info.Cls}>({varName})));");
                else
                    lines.Add("        " + CppStore(p.Info, varName));
            }
            else
            {
                lines.Add("        " + CppEncode(p.Info, varName));
            }
        }
        lines.Add("        return mxFinish(w, out, outCap);");
        lines.Add("    } catch (const std::exception& e) { return mxFail(e.what()); }");
        lines.Add($"    catch (...) {{ return mxFail(\"unknown C++ exception in {ownerCls}.{name}\"); }}");
        lines.Add("}");
        return string.Join("\n", lines);
    }

    static string EmitCsMethod(string ownerCls, string name, List<Param> paramsList,
        Info retInfo, bool isStatic, int variantN, bool isCtor = false)
    {
        var export = $"mxgen_{ownerCls}_{name}_{variantN}";
        var useParams = paramsList.Take(variantN).ToList();
        var csName = isCtor ? "New" : CsMethodName(name);
        var sigParams = string.Join(", ",
            useParams.Select((p, i) => $"{p.CsType} {CsParamName(p.Name, i)}"));
        string retCs;
        if (isCtor)
            retCs = ownerCls;
        else if (retInfo.Kind == "void")
            retCs = "void";
        else if (retInfo.Kind == "object")
            retCs = retInfo.Cs + "?";
        else
            retCs = retInfo.Cs!;
        var lines = new List<string>();
        var staticKw = isStatic || isCtor ? "static " : "";
        lines.Add($"    public {staticKw}{retCs} {csName}({sigParams})");
        lines.Add("    {");
        lines.Add("        lock (MxRuntime.Gate)");
        lines.Add("        {");
        if (!(isStatic || isCtor))
            lines.Add("            ThrowIfDisposed();");
        lines.Add("            var __w = new WireWriter();");
        for (var i = 0; i < useParams.Count; i++)
        {
            var p = useParams[i];
            if (p.Direction == "out")
                continue;
            lines.Add("            " + CsWrite(p.Info!, CsParamName(p.Name, i)));
        }
        var selfExpr = isStatic || isCtor ? "0" : "Handle";
        lines.Add($"            var __r = MxRuntime.Call(\"{export}\", {selfExpr}, __w.ToArray());");
        string? resultVar = null;
        if (isCtor)
        {
            lines.Add($"            var __result = new {ownerCls}(__r.ReadHandle());");
            resultVar = "__result";
        }
        else if (retInfo.Kind == "void")
        {
            lines.Add("            __r.ReadNone();");
        }
        else
        {
            lines.Add($"            var __result = {CsRead(retInfo)};");
            resultVar = "__result";
        }
        for (var i = 0; i < useParams.Count; i++)
        {
            var p = useParams[i];
            if (p.Direction is "out" or "inout")
                lines.Add($"            {CsParamName(p.Name, i)} = {CsRead(p.Info!)};");
        }
        if (resultVar != null)
            lines.Add($"            return {resultVar};");
        lines.Add("        }");
        lines.Add("    }");
        return string.Join("\n", lines);
    }

    static string CsVariantSig(string csName, List<Param> paramsList, int vn) =>
        csName + "(" + string.Join(", ",
            paramsList.Take(vn).Select(p => p.CsType)) + ")";

    // ---------------------------------------------------------- classes
    static List<JsonObject> CollectClassMethods(ClassInfo ci)
    {
        // Own methods + methods of non-target intermediate bases,
        // deduped.
        var seen = new Dictionary<string, JsonObject>();
        var order = new List<JsonObject>();
        void Add(ClassInfo recCi)
        {
            foreach (var m in recCi.Methods)
            {
                var mname = MethodName(m);
                if (mname.StartsWith("operator") || mname.Length == 0)
                    continue;
                var spellings = new List<string>();
                if (m["params"] is JsonArray ps)
                    foreach (var pn in ps)
                        spellings.Add(
                            JStr(((JsonObject)pn!)["type"]?["spelling"]) ?? "");
                var key = mname + "\u001f" + string.Join("\u001f", spellings);
                if (!seen.ContainsKey(key))
                {
                    seen[key] = m;
                    order.Add(m);
                }
            }
        }
        Add(ci);
        foreach (var baseName in Ancestors(ci.Name))
        {
            if (Targets.ContainsKey(baseName)
                || ExcludedClasses.ContainsKey(baseName))
                continue; // target bases are C# base classes; excluded have none
            if (Records.TryGetValue(baseName, out var baseCi))
                Add(baseCi);
        }
        return order;
    }

    static string? NearestTargetBase(ClassInfo ci)
    {
        foreach (var b in ci.Bases)
        {
            if (Targets.ContainsKey(b) && !ExcludedClasses.ContainsKey(b))
                return b;
            if (Records.ContainsKey(b) && !Targets.ContainsKey(b))
            {
                // walk through non-target bases (e.g.
                // HwShaderGenerator)
                var sub = NearestTargetBase(Records[b]);
                if (sub != null)
                    return sub;
            }
        }
        return null;
    }

    // Methods whose extractor record does not match the real
    // signature: emitStructuredResourceBindings is declared with 4
    // params on the (non-target) base HwResourceBindingContext and
    // overridden with 5 params on every derived context; the
    // 4-param form is hidden by the overrides and cannot be called
    // through a derived object.
    static readonly Dictionary<(string, string), string> Denylist = BuildDenylist();

    static Dictionary<(string, string), string> BuildDenylist()
    {
        var d = new Dictionary<(string, string), string>();
        foreach (var cls in new[]
        {
            "GlslResourceBindingContext", "VkResourceBindingContext",
            "MslResourceBindingContext", "WgslResourceBindingContext",
        })
            d[(cls, "emitStructuredResourceBindings")] =
                "base 4-param signature is hidden by the 5-param override";
        d[("SlangShaderGenerator", "requiresLighting")] =
            "redeclared protected in SlangShaderGenerator; the extractor "
            + "record carries the base class's public access";
        return d;
    }

    static (List<string> Cpp, List<string> Cs) EmitClass(ClassInfo ci)
    {
        var name = ci.Name;
        var cppParts = new List<string>();
        var csParts = new List<string>();
        var baseName = NearestTargetBase(ci);
        var baseDecl = baseName != null ? $" : {baseName}" : " : MxHandleObject";
        csParts.Add($"/// <summary>Generated wrapper for C++ {name}.</summary>");
        csParts.Add($"public partial class {name}{baseDecl}");
        csParts.Add("{");
        csParts.Add($"    internal {name}(int handle) : base(handle) {{ }}");
        var idx = 0;
        var emittedSigs = new HashSet<string>();
        // Constructors -> static New(...)
        if (!ci.Abstract)
        {
            foreach (var c in ci.Ctors)
            {
                var (cparams, _, creason) = AnalyzeMethod(name, c, isCtor: true);
                if (creason != null)
                {
                    NoteExcluded(name, name + " (ctor)", creason);
                    continue;
                }
                Cov("ctors_generated");
                var ctorEmitted = false;
                foreach (var vn in ArityVariants(cparams!))
                {
                    var sig = CsVariantSig("New", cparams!, vn);
                    if (emittedSigs.Contains(sig))
                        continue;
                    emittedSigs.Add(sig);
                    ctorEmitted = true;
                    var export = $"mxgen_{name}_New_{idx}";
                    Exports.Add(export);
                    var use = cparams!.Take(vn).ToList();
                    var body = new List<string>
                    {
                        $"extern \"C\" int {export}(int self, const uint8_t* in, int inLen, uint8_t* out, int outCap) {{",
                        "    try {",
                        "        MxReader r; r.p = in; r.len = static_cast<size_t>(inLen);",
                    };
                    var args = new List<string>();
                    for (var i = 0; i < use.Count; i++)
                    {
                        body.Add("        " + CppDecode(use[i].Info!, $"a{i}"));
                        args.Add(use[i].CppArg($"a{i}"));
                    }
                    var (kind, mode) = StorageOf(name);
                    if (mode == "value")
                        body.Add($"        auto __obj = std::make_shared<mx::{name}>(mx::{name}({string.Join(", ", args)}));");
                    else
                        body.Add($"        auto __obj = std::make_shared<mx::{name}>({string.Join(", ", args)});");
                    body.Add("        MxWriter w;");
                    if (mode == "root")
                        body.Add($"        mxEncHandle(w, mxAddHandle<mx::{kind}>(\"{kind}\", std::static_pointer_cast<mx::{kind}>(__obj)));");
                    else
                        body.Add($"        mxEncHandle(w, mxAddHandle<mx::{name}>(\"{kind}\", __obj));");
                    body.Add("        return mxFinish(w, out, outCap);");
                    body.Add("    } catch (const std::exception& e) { return mxFail(e.what()); }");
                    body.Add($"    catch (...) {{ return mxFail(\"unknown C++ exception in {name} ctor\"); }}");
                    body.Add("}");
                    cppParts.Add(string.Join("\n", body));
                    csParts.Add(EmitCsMethod(name, "New", cparams!,
                            new Info { Kind = "object", Cs = name, Cls = name },
                            true, vn, isCtor: true)
                        .Replace($"mxgen_{name}_New_{vn}", export)
                        .Replace($"public static {name} New(", $"public static {name} New("));
                    idx += 1;
                }
                if (!ctorEmitted)
                {
                    Cov("ctors_generated", -1);
                    Excluded.Add((name, name + " (ctor)",
                        "duplicate C# signature (const or arity-variant overload)"));
                }
            }
        }
        // Methods (own only; C# inheritance carries the rest).
        foreach (var m in ci.Methods)
        {
            var mname = MethodName(m);
            if (Denylist.TryGetValue((name, mname), out var denyReason))
            {
                Cov("methods_total");
                NoteExcluded(name, mname, denyReason);
                continue;
            }
            if (mname.StartsWith("operator") || mname.Length == 0)
            {
                Cov("methods_total");
                Cov("methods_excluded");
                Excluded.Add((name, mname,
                    "operator; not surfaced as a C# method"));
                continue;
            }
            Cov("methods_total");
            var (mparams, ret, reason) = AnalyzeMethod(name, m);
            if (reason != null)
            {
                NoteExcluded(name, mname, reason);
                continue;
            }
            Cov("methods_generated");
            var isStatic = JBool(m["isStatic"]);
            var methodEmitted = false;
            foreach (var vn in ArityVariants(mparams!))
            {
                var sig = CsVariantSig(CsMethodName(mname), mparams!, vn);
                if (emittedSigs.Contains(sig))
                    continue;
                emittedSigs.Add(sig);
                methodEmitted = true;
                var exportIdx = idx;
                idx += 1;
                var cpp = EmitCppCall(name, mname, mparams!, ret!, isStatic,
                    vn, !isStatic ? "__obj->" : $"mx::{name}::", exportIdx);
                cppParts.Add(cpp);
                var cs = EmitCsMethod(name, mname, mparams!, ret!, isStatic, vn);
                // Align the C# export reference with the C++ export
                // name.
                cs = cs.Replace($"mxgen_{name}_{mname}_{vn}",
                                $"mxgen_{name}_{mname}_{exportIdx}");
                csParts.Add(cs);
            }
            if (!methodEmitted)
            {
                Cov("methods_generated", -1);
                NoteExcluded(name, mname,
                    "duplicate C# signature (const or arity-variant overload)");
            }
        }
        // Flattened methods of non-target intermediate bases.
        foreach (var m in CollectClassMethods(ci))
        {
            if (ci.Methods.Any(own => JsonNode.DeepEquals(own, m)))
                continue;
            var mname = MethodName(m);
            if (Denylist.TryGetValue((name, mname), out var denyReason2))
            {
                Cov("methods_total");
                NoteExcluded(name, mname + " (inherited)", denyReason2);
                continue;
            }
            Cov("methods_total");
            var (fparams, fret, freason) = AnalyzeMethod(name, m);
            if (freason != null)
            {
                NoteExcluded(name, mname + " (inherited)", freason);
                continue;
            }
            Cov("methods_generated");
            var flatEmitted = false;
            foreach (var vn in ArityVariants(fparams!))
            {
                var sig = CsVariantSig(CsMethodName(mname), fparams!, vn);
                if (emittedSigs.Contains(sig))
                    continue;
                emittedSigs.Add(sig);
                flatEmitted = true;
                var exportIdx = idx;
                idx += 1;
                var cpp = EmitCppCall(name, mname, fparams!, fret!, false,
                    vn, "__obj->", exportIdx);
                cppParts.Add(cpp);
                var cs = EmitCsMethod(name, mname, fparams!, fret!, false, vn);
                cs = cs.Replace($"mxgen_{name}_{mname}_{vn}",
                                $"mxgen_{name}_{mname}_{exportIdx}");
                csParts.Add(cs);
            }
            if (!flatEmitted)
            {
                Cov("methods_generated", -1);
                NoteExcluded(name, mname + " (inherited)",
                    "duplicate C# signature (const or arity-variant overload)");
            }
        }
        csParts.Add("}");
        return (cppParts, csParts);
    }

    // -------------------------------------------------- free functions
    static readonly Dictionary<string, string> FreeGroups = new()
    {
        ["MaterialXCore"] = "MxCore", ["MaterialXFormat"] = "MxFormat",
        ["MaterialXGenShader"] = "MxGenShader",
        ["MaterialXGenGlsl"] = "MxGenGlsl",
        ["MaterialXGenOsl"] = "MxGenOsl", ["MaterialXGenMdl"] = "MxGenMdl",
        ["MaterialXGenMsl"] = "MxGenMsl",
        ["MaterialXGenSlang"] = "MxGenSlang",
    };

    static readonly Regex FreeFuncPat = new(
        @"MX_(?:CORE|FORMAT|GENSHADER|GENGLSL|GENOSL|GENMDL|GENMSL|GENSLANG)_API\s+([^;]+?)\s+(\w+)\s*\((.*?)\)\s*;",
        RegexOptions.Singleline);
    static readonly Regex FreeParamPat = new(
        @"^(.*?)\s+(\w+)(\s*=\s*.+)?$", RegexOptions.Singleline);

    static List<FreeFunc> ScanFreeFunctions()
    {
        // Namespace-scope MX_*_API function declarations from the
        // headers.
        var funcs = new List<FreeFunc>();
        foreach (var comp in Components)
            foreach (var (dp, files) in HeaderWalk.Walk(Path.Combine(Inc, comp)))
                foreach (var fn in files)
                {
                    if (!fn.EndsWith(".h"))
                        continue;
                    var path = Path.Combine(dp, fn);
                    var text = HeaderWalk.ReadText(path);
                    text = Regex.Replace(text, @"//[^\n]*", "");
                    text = Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline);
                    foreach (Match m in FreeFuncPat.Matches(text))
                    {
                        var ret = m.Groups[1].Value.Trim();
                        var name = m.Groups[2].Value;
                        var paramsText = m.Groups[3].Value;
                        if (name.StartsWith("operator"))
                            continue;
                        if (ret.Contains(":") || ret.Contains("{")
                            || ret.Contains("}") || ret.Contains("class ")
                            || ret.Contains(";") || ret.Contains("MX_")
                            || ret.Length > 60)
                            continue;
                        if (Targets.ContainsKey(name))
                            continue;
                        var plist = new List<RawParam>();
                        var trimmed = paramsText.Trim();
                        if (trimmed.Length > 0 && trimmed != "void")
                        {
                            foreach (var p0 in SplitTemplateArgs(paramsText))
                            {
                                var p = p0.Trim();
                                var dm = FreeParamPat.Match(p);
                                if (dm.Success)
                                {
                                    plist.Add(new RawParam
                                    {
                                        Name = dm.Groups[2].Value,
                                        Spelling = dm.Groups[1].Value.Trim(),
                                        TypeNode = null,
                                        HasDefault = dm.Groups[3].Success,
                                    });
                                }
                                else
                                {
                                    plist.Add(new RawParam
                                    {
                                        Name = "",
                                        Spelling = p,
                                        TypeNode = null,
                                        HasDefault = p.Contains("="),
                                    });
                                }
                            }
                        }
                        funcs.Add(new FreeFunc
                        {
                            Group = FreeGroups[comp],
                            Name = name,
                            Ret = ret,
                            Params = plist,
                        });
                    }
                }
        return funcs;
    }

    static readonly Dictionary<string, string> FreeDenylist = new()
    {
        ["getTypeString"] = "template function (Types.h); the typed-Value facade (MxValue) covers typed creation",
    };

    static (List<string>? Cpp, List<string>? Cs, string? Reason)
        EmitFreeFunction(FreeFunc fn)
    {
        var group = fn.Group;
        var name = fn.Name;
        if (FreeDenylist.TryGetValue(name, out var deny))
            return (null, null, deny);
        var paramsList = new List<Param>();
        for (var i = 0; i < fn.Params.Count; i++)
        {
            var p = new Param(fn.Params[i], i);
            if (p.Reason != null)
                return (null, null, $"parameter '{p.Name}': {p.Reason}");
            paramsList.Add(p);
        }
        Info ret;
        var retSpelling = fn.Ret;
        if (BaseName(retSpelling) == "char" && retSpelling.Contains("*"))
        {
            ret = new Info { Kind = "string", Cs = "string" };
        }
        else
        {
            var (r, reason) = Classify(retSpelling, null);
            if (r == null)
                return (null, null, $"return: {reason}");
            ret = r;
        }
        var form = PtrOrRef(retSpelling);
        if (ret.Kind == "object" && (form == "ref" || form == "ptr"))
        {
            ret = ret.Clone();
            ret.Borrowed = true;
            ret.IsPtr = form == "ptr";
        }
        var cppParts = new List<string>();
        var csParts = new List<string>();
        foreach (var vn in ArityVariants(paramsList))
        {
            var exportIdx = Exports.Count;
            var cpp = EmitCppCall(group, name, paramsList, ret, true, vn,
                "mx::", exportIdx);
            cppParts.Add(cpp);
            var cs = EmitCsMethod(group, name, paramsList, ret, true, vn);
            cs = cs.Replace($"mxgen_{group}_{name}_{vn}",
                            $"mxgen_{group}_{name}_{exportIdx}");
            csParts.Add(cs);
        }
        return (cppParts, csParts, null);
    }

    // ------------------------------------------------------------- main
    public static void Run(string root)
    {
        Root = root;
        Inc = Path.Combine(Root,
            Environment.GetEnvironmentVariable("MX_INSTALL_DIR") ?? "install-mtlx",
            "include");
        GenDir = Path.Combine(Root, "generated");
        Components = (Environment.GetEnvironmentVariable("MX_COMPONENTS")
            ?? "MaterialXCore,MaterialXFormat,MaterialXGenShader,MaterialXGenGlsl")
            .Split(',');
        BuildAliases();

        var model = LoadModel();
        var (names, targetFiles) = LoadTargets();
        ScanEnums(model);
        FillEnumMembers();
        BuildClasses(model, targetFiles);

        var cppParts = new List<string>
        {
            "// shim_generated.cpp - GENERATED by generator/gen_mxapi.cs. Do not edit.",
            "#include \"mx_common.h\"",
        };
        var targetNames = Targets.Keys.ToList();
        targetNames.Sort(StringComparer.Ordinal);
        foreach (var tname in targetNames)
            cppParts.Add($"#include <{HeaderWalk.RelPath(Targets[tname].Header, Inc)}>");
        cppParts.Add("");
        var csParts = new List<string>
        {
            "// Generated.cs - GENERATED by generator/gen_mxapi.cs. Do not edit.",
            "// Typed C# wrappers for the MaterialX C++ API (WASM-backed).",
            $"namespace {CsNamespace};",
            "",
        };

        // Enums first (only those used by generated signatures are
        // emitted; we emit all discovered to keep it simple and
        // stable).
        var emittedEnums = new HashSet<string>();
        var enumKeys = Enums.Keys.ToList();
        enumKeys.Sort((x, y) =>
        {
            var c = string.CompareOrdinal(x.Parent, y.Parent);
            return c != 0 ? c : string.CompareOrdinal(x.Name, y.Name);
        });
        foreach (var key in enumKeys)
        {
            var info = Enums[key];
            csParts.Add($"public enum {info.Cs}");
            csParts.Add("{");
            foreach (var (mname, val) in info.Members)
                csParts.Add($"    {mname} = {val},");
            csParts.Add("}");
            csParts.Add("");
            emittedEnums.Add(info.Cs);
        }
        Coverage["enums"] = emittedEnums.Count;

        foreach (var name in names)
        {
            if (ExcludedClasses.TryGetValue(name, out var exclReason))
            {
                Cov("classes_excluded");
                if (Targets.TryGetValue(name, out var xci))
                {
                    Cov("methods_total", xci.Methods.Count);
                    foreach (var m in xci.Methods)
                    {
                        Excluded.Add((name, MethodName(m), exclReason));
                        Cov("methods_excluded");
                    }
                }
                else
                {
                    Excluded.Add((name, "", exclReason));
                }
                continue;
            }
            if (!Targets.TryGetValue(name, out var ci))
            {
                Cov("classes_excluded");
                Excluded.Add((name, "",
                    "class definition not found by the extractor (feature macro off)"));
                continue;
            }
            Cov("classes_generated");
            var (c, s) = EmitClass(ci);
            cppParts.AddRange(c);
            csParts.AddRange(s);
            csParts.Add("");
        }

        // Free functions grouped into static classes.
        var funcs = ScanFreeFunctions();
        var groups = new Dictionary<string, List<FreeFunc>>();
        foreach (var fn in funcs)
        {
            if (!groups.TryGetValue(fn.Group, out var list))
                groups[fn.Group] = list = new List<FreeFunc>();
            list.Add(fn);
        }
        var groupNames = groups.Keys.ToList();
        groupNames.Sort(StringComparer.Ordinal);
        foreach (var group in groupNames)
        {
            csParts.Add($"/// <summary>Generated wrappers for MaterialX {group} free functions.</summary>");
            csParts.Add($"public static class {group}");
            csParts.Add("{");
            foreach (var fn in groups[group])
            {
                Cov("functions_total");
                var (c, s, reason) = EmitFreeFunction(fn);
                if (reason != null)
                {
                    Cov("functions_excluded");
                    Excluded.Add((group, fn.Name, reason));
                    continue;
                }
                Cov("functions_generated");
                cppParts.AddRange(c!);
                csParts.AddRange(s!);
            }
            csParts.Add("}");
            csParts.Add("");
        }

        HeaderWalk.WriteText(Path.Combine(GenDir, "shim_generated.cpp"),
            string.Join("\n\n", cppParts) + "\n");
        HeaderWalk.WriteText(Path.Combine(GenDir, "Generated.cs"),
            string.Join("\n", csParts) + "\n");
        var exp = new StringBuilder();
        foreach (var e in Exports)
            exp.Append(e).Append('\n');
        HeaderWalk.WriteText(Path.Combine(GenDir, "exports.txt"), exp.ToString());
        HeaderWalk.WriteText(Path.Combine(GenDir, "coverage.json"),
            BuildCoverageJson(names.Count));
        Console.WriteLine(
            $"classes {CovGet("classes_generated")}/{names.Count} "
            + $"methods {CovGet("methods_generated")}/{CovGet("methods_total")} "
            + $"ctors {CovGet("ctors_generated")} "
            + $"funcs {CovGet("functions_generated")}/{CovGet("functions_total")} "
            + $"exports {Exports.Count}");
    }

    // ------------------------------------------- coverage.json writer
    // Byte-compatible with Python's json.dump(..., indent=2):
    // two-space indent, ": " after keys, non-ASCII escaped as
    // \uXXXX (ensure_ascii), no trailing newline.
    static string BuildCoverageJson(int targetCount)
    {
        var cov = new JObj(new()
        {
            ("classes", new JObj(new()
            {
                ("targets", new JInt(targetCount)),
                ("generated", new JInt(CovGet("classes_generated"))),
                ("excluded", new JInt(CovGet("classes_excluded"))),
            })),
            ("methods", new JObj(new()
            {
                ("total", new JInt(CovGet("methods_total"))),
                ("generated", new JInt(CovGet("methods_generated"))),
                ("excluded", new JInt(CovGet("methods_excluded"))),
            })),
            ("ctors_generated", new JInt(CovGet("ctors_generated"))),
            ("free_functions", new JObj(new()
            {
                ("total", new JInt(CovGet("functions_total"))),
                ("generated", new JInt(CovGet("functions_generated"))),
                ("excluded", new JInt(CovGet("functions_excluded"))),
            })),
            ("enums", new JInt(CovGet("enums"))),
            ("exports", new JInt(Exports.Count)),
            ("exclusions", new JArr(Excluded.Select(e => (JVal)new JObj(new()
            {
                ("class", new JStr(e.Class)),
                ("method", new JStr(e.Method)),
                ("reason", new JStr(e.Reason)),
            })).ToList())),
        });
        var sb = new StringBuilder();
        WriteJson(sb, cov, 0);
        return sb.ToString();
    }

    static void WriteJson(StringBuilder sb, JVal v, int indent)
    {
        switch (v)
        {
            case JObj obj:
                if (obj.Items.Count == 0)
                {
                    sb.Append("{}");
                    break;
                }
                sb.Append("{\n");
                for (var i = 0; i < obj.Items.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteJsonString(sb, obj.Items[i].Key);
                    sb.Append(": ");
                    WriteJson(sb, obj.Items[i].Value, indent + 1);
                    if (i < obj.Items.Count - 1)
                        sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append('}');
                break;
            case JArr arr:
                if (arr.Items.Count == 0)
                {
                    sb.Append("[]");
                    break;
                }
                sb.Append("[\n");
                for (var i = 0; i < arr.Items.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteJson(sb, arr.Items[i], indent + 1);
                    if (i < arr.Items.Count - 1)
                        sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append(']');
                break;
            case JStr str:
                WriteJsonString(sb, str.Value);
                break;
            case JInt num:
                sb.Append(num.Value.ToString(CultureInfo.InvariantCulture));
                break;
        }
    }

    static void WriteJsonString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (ch < 0x20 || ch > 0x7e)
                        sb.Append("\\u").Append(((int)ch).ToString("x4"));
                    else
                        sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
    }
}

// Minimal ordered JSON DOM for the coverage writer.
abstract record JVal;
sealed record JObj(List<(string Key, JVal Value)> Items) : JVal;
sealed record JArr(List<JVal> Items) : JVal;
sealed record JStr(string Value) : JVal;
sealed record JInt(long Value) : JVal;
