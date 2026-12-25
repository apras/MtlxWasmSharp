// MxRuntime.cs - hand-written Wasmtime hosting for the MaterialX
// full-API module (mtlx.wasm), mirroring UsdWasmSharp's runtime
// conventions: a single gate lock, tagged-wire calls to generated
// exports, pending-buffer results, C++ exceptions surfaced as
// MxException and genuine WASM traps as MxTrapException.
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Wasmtime;

namespace MtlxWasmSharp;

/// <summary>A C++ exception from inside the module, translated at the
/// ABI boundary (the shim catches std::exception per export).</summary>
public sealed class MxException(string message) : Exception(message);

/// <summary>A WASM trap: the guest aborted (bad memory access, stack
/// overflow, unreachable). Distinct from MxException: the instance
/// should be considered unusable after a trap.</summary>
public sealed class MxTrapException(string message, Exception inner)
    : Exception(message, inner)
{
    public Exception Trap => inner;
}

/// <summary>Base class for generated handle wrappers.</summary>
public abstract class MxHandleObject : IDisposable
{
    public int Handle { get; private set; }
    private bool _disposed;

    protected MxHandleObject(int handle) => Handle = handle;

    internal static T? Wrap<T>(int handle, Func<int, T> make)
        where T : MxHandleObject
        => handle == 0 ? null : make(handle);

    protected void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(GetType().Name);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != 0)
        {
            MxRuntime.Release(Handle);
            Handle = 0;
        }
        GC.SuppressFinalize(this);
    }
}

/// <summary>Tagged-wire writer (mirror of the shim's MxReader).</summary>
public sealed class WireWriter
{
    private readonly List<byte> _b = new();
    public byte[] ToArray() => _b.ToArray();
    private void Raw(byte[] bytes) => _b.AddRange(bytes);
    private void U8(byte v) => _b.Add(v);
    private void U32(uint v) => Raw(BitConverter.GetBytes(v));
    private void U64(ulong v) => Raw(BitConverter.GetBytes(v));

    public void WriteNone() => U8(0);
    public void WriteBool(bool v) { U8(1); U8((byte)(v ? 1 : 0)); }
    public void WriteInt(int v) { U8(2); Raw(BitConverter.GetBytes(v)); }
    public void WriteLong(long v) { U8(3); Raw(BitConverter.GetBytes(v)); }
    public void WriteUInt(uint v) { U8(4); U32(v); }
    public void WriteULong(ulong v) { U8(5); U64(v); }
    public void WriteFloat(float v) { U8(6); Raw(BitConverter.GetBytes(v)); }
    public void WriteDouble(double v) { U8(7); Raw(BitConverter.GetBytes(v)); }
    public void WriteString(string? v)
    {
        if (v is null) { WriteNone(); return; }
        U8(8);
        byte[] bytes = Encoding.UTF8.GetBytes(v);
        U32((uint)bytes.Length);
        Raw(bytes);
    }
    public void WriteHandle(MxHandleObject? o)
    {
        if (o is null || o.Handle == 0) { WriteNone(); return; }
        U8(9);
        Raw(BitConverter.GetBytes(o.Handle));
    }
    public void WriteFloatArray(float[] v)
    {
        U8(10);
        U32((uint)v.Length);
        foreach (float f in v) Raw(BitConverter.GetBytes(f));
    }
    public void WriteList<T>(IReadOnlyList<T> items, Action<T> writeElem)
    {
        U8(11);
        U32((uint)items.Count);
        foreach (var item in items) writeElem(item);
    }
    public void WriteMap<T>(IReadOnlyDictionary<string, T> map, Action<T> writeValue)
    {
        U8(12);
        U32((uint)map.Count);
        foreach (var kv in map)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(kv.Key);
            U32((uint)bytes.Length);
            Raw(bytes);
            writeValue(kv.Value);
        }
    }
}

/// <summary>Tagged-wire reader (mirror of the shim's MxWriter).</summary>
public sealed class WireReader
{
    private readonly byte[] _b;
    private int _pos;
    public WireReader(byte[] b) => _b = b;
    private byte U8() => _pos < _b.Length ? _b[_pos++] : throw new MxException("wire: truncated");
    private T Pod<T>(Func<byte[], int, T> f, int n)
    {
        if (_pos + n > _b.Length) throw new MxException("wire: truncated");
        T v = f(_b, _pos);
        _pos += n;
        return v;
    }
    public void ReadNone()
    {
        if (U8() != 0) throw new MxException("wire: expected none");
    }
    public bool ReadBool() { if (U8() != 1) throw new MxException("wire: expected bool"); return U8() != 0; }
    public int ReadInt() { if (U8() != 2) throw new MxException("wire: expected int32"); return Pod(BitConverter.ToInt32, 4); }
    public long ReadLong()
    {
        byte t = U8();
        if (t == 3) return Pod(BitConverter.ToInt64, 8);
        if (t == 2) return Pod(BitConverter.ToInt32, 4);
        throw new MxException("wire: expected int64");
    }
    public uint ReadUInt() { if (U8() != 4) throw new MxException("wire: expected uint32"); return Pod(BitConverter.ToUInt32, 4); }
    public ulong ReadULong() { if (U8() != 5) throw new MxException("wire: expected uint64"); return Pod(BitConverter.ToUInt64, 8); }
    public float ReadFloat() { if (U8() != 6) throw new MxException("wire: expected float"); return Pod(BitConverter.ToSingle, 4); }
    public double ReadDouble() { if (U8() != 7) throw new MxException("wire: expected double"); return Pod(BitConverter.ToDouble, 8); }
    public string ReadString()
    {
        byte t = U8();
        if (t == 0) return "";
        if (t != 8) throw new MxException("wire: expected string");
        uint n = Pod(BitConverter.ToUInt32, 4);
        if (_pos + n > _b.Length) throw new MxException("wire: truncated string");
        string s = Encoding.UTF8.GetString(_b, _pos, (int)n);
        _pos += (int)n;
        return s;
    }
    public int ReadHandle()
    {
        byte t = U8();
        if (t == 0) return 0;
        if (t != 9) throw new MxException("wire: expected handle");
        return Pod(BitConverter.ToInt32, 4);
    }
    public float[] ReadFloatArray()
    {
        if (U8() != 10) throw new MxException("wire: expected float array");
        uint n = Pod(BitConverter.ToUInt32, 4);
        var v = new float[n];
        for (uint i = 0; i < n; i++) v[i] = Pod(BitConverter.ToSingle, 4);
        return v;
    }
    public List<T> ReadList<T>(Func<T> readElem)
    {
        if (U8() != 11) throw new MxException("wire: expected list");
        uint n = Pod(BitConverter.ToUInt32, 4);
        var list = new List<T>((int)n);
        for (uint i = 0; i < n; i++) list.Add(readElem());
        return list;
    }
    public Dictionary<string, T> ReadMap<T>(Func<T> readValue)
    {
        if (U8() != 12) throw new MxException("wire: expected map");
        uint n = Pod(BitConverter.ToUInt32, 4);
        var map = new Dictionary<string, T>();
        for (uint i = 0; i < n; i++)
        {
            uint klen = Pod(BitConverter.ToUInt32, 4);
            if (_pos + klen > _b.Length) throw new MxException("wire: truncated string");
            string key = Encoding.UTF8.GetString(_b, _pos, (int)klen);
            _pos += (int)klen;
            map[key] = readValue();
        }
        return map;
    }
}

/// <summary>Wasmtime host for mtlx.wasm. Load once, then use the
/// generated API. All calls are serialized through Gate.</summary>
public static class MxRuntime
{
    public static readonly object Gate = new();

    private static Engine? _engine;
    private static Store? _store;
    private static Instance? _instance;
    private static Memory? _memory;
    private static Func<int, int>? _malloc;
    private static Action<int>? _free;
    private static readonly Dictionary<string, Func<int, int, int, int, int, int>> _exports = new();
    private static bool _trapped;

    public static bool IsLoaded => _instance != null;

    /// <summary>Environment variable that pins the module path for
    /// <see cref="Load()"/> auto-discovery (the same convention as
    /// UsdWasmSharp's USD_WASM_SHARP_WASM_PATH).</summary>
    public const string WasmPathEnvironmentVariable = "MTLX_WASM_SHARP_WASM_PATH";

    private static readonly string[] ModuleFileNames = { "mtlx.wasm" };

    /// <summary>The module file actually loaded (after discovery and
    /// any brotli materialization); null before Load.</summary>
    public static string? ResolvedModulePath { get; private set; }

    /// <summary>Per-user directory for the module and its brotli
    /// cache: %LOCALAPPDATA%\MtlxWasmSharp on Windows,
    /// ~/.local/share/MtlxWasmSharp on Linux (via
    /// SpecialFolder.LocalApplicationData). May be empty when the OS
    /// reports no per-user data directory.</summary>
    public static string UserModuleDirectory
    {
        get
        {
            string root = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root))
            {
                // GetFolderPath returns "" on Unix when the XDG
                // directory does not exist yet (fresh account), but
                // the brotli cache has to work there too -- compute
                // the same location from the environment instead.
                if (OperatingSystem.IsWindows())
                {
                    root = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
                }
                else if (OperatingSystem.IsMacOS())
                {
                    string home = Environment.GetEnvironmentVariable("HOME") ?? "";
                    root = home.Length == 0 ? ""
                        : Path.Combine(home, "Library", "Application Support");
                }
                else
                {
                    string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? "";
                    if (xdg.Length > 0 && Path.IsPathFullyQualified(xdg))
                    {
                        root = xdg;
                    }
                    else
                    {
                        string home = Environment.GetEnvironmentVariable("HOME") ?? "";
                        root = home.Length == 0 ? ""
                            : Path.Combine(home, ".local", "share");
                    }
                }
            }
            return string.IsNullOrEmpty(root)
                ? "" : Path.Combine(root, "MtlxWasmSharp");
        }
    }

    /// <summary>Load the module found by auto-discovery: the
    /// MTLX_WASM_SHARP_WASM_PATH environment variable when set, else
    /// a search of the application base directory, the per-user
    /// module directory, the current directory, and their parents.
    /// Each directory is probed for mtlx.wasm and mtlx.wasm.br; the
    /// brotli form is decompressed into the per-user cache and
    /// verified against a sibling mtlx.wasm.sha256 when present.</summary>
    public static void Load()
    {
        lock (Gate)
        {
            if (_instance != null) return;
            Load(ResolveModulePath());
        }
    }

    private static string ResolveModulePath()
    {
        string? env = Environment.GetEnvironmentVariable(WasmPathEnvironmentVariable);
        if (!string.IsNullOrEmpty(env))
        {
            string p = Path.GetFullPath(env);
            if (File.Exists(p)) return p;
            throw new FileNotFoundException(
                $"{WasmPathEnvironmentVariable} is set but the file does " +
                $"not exist: {p} (unset it to use auto-discovery)", p);
        }

        var searched = new List<string>();
        var seenDirs = new HashSet<string>(StringComparer.Ordinal);
        string? assemblyDir = Path.GetDirectoryName(typeof(MxRuntime).Assembly.Location);
        string baseDir = AppContext.BaseDirectory;
        string currentDir = Environment.CurrentDirectory;

        // Phase 1: application base / assembly directory, then the
        // per-user module directory (scripts/fetch-module.sh can
        // install there via OUT).
        foreach (string? dir in new[] { baseDir, assemblyDir, UserModuleDirectory })
            if (ProbeDirectory(dir, searched, seenDirs) is { } hit1) return hit1;
        // Phase 2: current directory.
        if (ProbeDirectory(currentDir, searched, seenDirs) is { } hit2) return hit2;
        // Phase 3: upward from base, current, and the per-user dir
        // (this finds out-full/mtlx.wasm anywhere inside a clone).
        foreach (string start in new[] { baseDir, currentDir, UserModuleDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;
            var dir = new DirectoryInfo(Path.GetFullPath(start)).Parent;
            for (int depth = 0; dir != null && depth < 8; depth++, dir = dir.Parent)
                if (ProbeDirectory(dir.FullName, searched, seenDirs) is { } hit3)
                    return hit3;
        }

        throw new FileNotFoundException(
            "Could not find the MtlxWasmSharp WASM module " +
            $"(mtlx.wasm). Searched:\n  " +
            string.Join("\n  ", searched) +
            $"\nSet {WasmPathEnvironmentVariable} to the module path, or place " +
            "the module next to the application (or under runtimes/any/native), " +
            "or fetch it with scripts/fetch-module.sh.");
    }

    /// <summary>Probe one directory and its runtimes/*/native and
    /// out-full subdirectories; records every candidate file path in
    /// <paramref name="searched"/> for the error message.</summary>
    private static string? ProbeDirectory(string? dir, List<string> searched,
                                          HashSet<string> seenDirs)
    {
        if (string.IsNullOrEmpty(dir)) return null;
        string rid = RuntimeInformation.RuntimeIdentifier;
        foreach (string sub in new[]
                 { "", "runtimes/any/native", $"runtimes/{rid}/native", "out-full" })
        {
            // Trim trailing separators (AppContext.BaseDirectory has
            // one) so the same directory dedupes in seenDirs.
            string candidateDir = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(sub.Length == 0 ? dir : Path.Combine(dir, sub)));
            if (!seenDirs.Add(candidateDir)) continue;
            foreach (string name in ModuleFileNames)
            {
                string candidate = Path.Combine(candidateDir, name);
                searched.Add(candidate);
                if (File.Exists(candidate)) return candidate;
            }
            // Brotli-compressed form, as shipped in the NuGet package
            // and the GitHub Release assets: decompressed on demand by
            // MaterializeBrotliModule. Raw files win when both exist.
            foreach (string name in ModuleFileNames)
            {
                string candidate = Path.Combine(candidateDir, name + ".br");
                searched.Add(candidate);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    /// <summary>Return a loadable .wasm path for a resolved module
    /// path. A raw .wasm is returned unchanged. A brotli-compressed
    /// module (path ending in .wasm.br, the form bundled in the
    /// NuGet package) is decompressed once into the per-user cache
    /// directory, keyed by the compressed file's SHA-256. When a
    /// sibling .wasm.sha256 file sits next to the .br (the package
    /// layout), the decompressed bytes are verified against it and a
    /// mismatch is an error, never a silent load.</summary>
    private static string MaterializeBrotliModule(string resolvedPath)
    {
        if (!resolvedPath.EndsWith(".br", StringComparison.OrdinalIgnoreCase))
            return resolvedPath;

        string brHash;
        using (var fs = File.OpenRead(resolvedPath))
            brHash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        string userDir = UserModuleDirectory;
        if (string.IsNullOrEmpty(userDir))
            throw new MxException(
                "cannot determine the per-user directory for the brotli module cache");
        string dir = Path.Combine(userDir, "brotli-modules");
        Directory.CreateDirectory(dir);
        string moduleName = Path.GetFileNameWithoutExtension(resolvedPath);
        string outPath = Path.Combine(dir, $"{moduleName}-{brHash[..32]}.wasm");

        // Optional integrity record shipped next to the .br:
        // "<sha256>  <basename>" for the decompressed module.
        string? expectedHash = null;
        string shaPath = resolvedPath[..^3] + ".sha256";
        if (File.Exists(shaPath))
            expectedHash = File.ReadAllText(shaPath)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.ToLowerInvariant();

        if (File.Exists(outPath) && expectedHash != null &&
            HashFile(outPath) != expectedHash)
            File.Delete(outPath); // stale/corrupt cache entry: rebuild below
        if (!File.Exists(outPath))
        {
            string tmpPath = outPath + $".tmp-{Environment.ProcessId}";
            using (var input = File.OpenRead(resolvedPath))
            using (var brotli = new BrotliStream(input, CompressionMode.Decompress))
            using (var output = File.Create(tmpPath))
                brotli.CopyTo(output);
            if (expectedHash != null && HashFile(tmpPath) != expectedHash)
            {
                File.Delete(tmpPath);
                throw new MxException(
                    $"Brotli module {resolvedPath} decompressed but its SHA-256 " +
                    $"does not match {shaPath}; the package or download is " +
                    "corrupt. Reinstall the package or re-fetch the module.");
            }
            try { File.Move(tmpPath, outPath); }
            catch (IOException) when (File.Exists(outPath))
            { File.Delete(tmpPath); } // a concurrent Load won
        }
        return outPath;
    }

    private static string HashFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    public static void Load(string wasmPath)
    {
        lock (Gate)
        {
            if (_instance != null) return;
            wasmPath = MaterializeBrotliModule(Path.GetFullPath(wasmPath));
            ResolvedModulePath = wasmPath;
            _engine = new Engine();
            var module = Module.FromFile(_engine, wasmPath);
            var linker = new Linker(_engine);
            _store = new Store(_engine);
            var wasi = new WasiConfiguration()
                .WithInheritedStandardOutput()
                .WithInheritedStandardError();
            _store.SetWasiConfiguration(wasi);
            linker.DefineWasi();
            _instance = linker.Instantiate(_store, module);
            _instance.GetFunction("_initialize")?.Invoke();
            _memory = _instance.GetMemory("memory")
                ?? throw new MxException("no exported memory");
            _malloc = _instance.GetFunction<int, int>("malloc")
                ?? throw new MxException("no malloc export");
            _free = _instance.GetAction<int>("free")
                ?? throw new MxException("no free export");
            Check(GetExport0("mx_init").Invoke(), "mx_init");
            Check(GetExport0("mx_full_init").Invoke(), "mx_full_init");
        }
    }

    private static Func<int> GetExport0(string name)
        => _instance!.GetFunction<int>(name)
           ?? throw new MxException($"missing export {name}");

    private static T Guard<T>(Func<T> f)
    {
        try { return f(); }
        catch (TrapException ex) { _trapped = true; throw new MxTrapException(ex.Message, ex); }
    }

    private static void GuardV(Action f)
    {
        try { f(); }
        catch (TrapException ex) { _trapped = true; throw new MxTrapException(ex.Message, ex); }
    }

    private static void Check(int rc, string what)
    {
        if (rc < 0) throw new MxException($"{what} failed: {LastError()}");
    }

    public static string LastError()
    {
        var fn = _instance!.GetFunction<int, int, int>("mxgen_last_error")
            ?? throw new MxException("missing export mxgen_last_error");
        int len = Guard(() => fn.Invoke(0, 0));
        if (len <= 0) return "(no error text)";
        int buf = Guard(() => _malloc!.Invoke(len + 1));
        try
        {
            Guard(() => fn.Invoke(buf, len + 1));
            return _memory!.ReadString(buf, len, Encoding.UTF8);
        }
        finally { GuardV(() => _free!.Invoke(buf)); }
    }

    internal static void Release(int handle)
    {
        lock (Gate)
        {
            if (_instance == null || _trapped) return;
            var fn = _instance.GetAction<int>("mx_release");
            if (fn != null) GuardV(() => fn.Invoke(handle));
        }
    }

    /// <summary>Call a generated export. Caller must hold Gate
    /// (generated methods do) and consume the reader before the next
    /// call.</summary>
    internal static WireReader Call(string export, int selfHandle, byte[] args)
    {
        if (_instance == null) throw new MxException("MxRuntime.Load has not run");
        if (_trapped) throw new MxTrapException("the module trapped earlier", new InvalidOperationException());
        if (!_exports.TryGetValue(export, out var fn))
        {
            fn = _instance.GetFunction<int, int, int, int, int, int>(export)
                ?? throw new MxException($"no export {export}");
            _exports[export] = fn;
        }
        int inPtr = Guard(() => _malloc!.Invoke(Math.Max(1, args.Length)));
        int outCap = 256 * 1024;
        int outPtr = Guard(() => _malloc!.Invoke(outCap));
        try
        {
            if (args.Length > 0)
                args.CopyTo(_memory!.GetSpan((uint)inPtr, args.Length));
            int rc = Guard(() => fn.Invoke(selfHandle, inPtr, args.Length, outPtr, outCap));
            if (rc < 0) throw new MxException(LastError());
            byte[] result;
            if (rc <= outCap)
            {
                result = _memory!.GetSpan((uint)outPtr, rc).ToArray();
            }
            else
            {
                // Result parked in the shim pending slot; fetch it.
                var fetch = _instance.GetFunction<int, int, int>("mxgen_fetch_pending")
                    ?? throw new MxException("missing export mxgen_fetch_pending");
                int bigPtr = Guard(() => _malloc!.Invoke(rc));
                try
                {
                    int got = Guard(() => fetch.Invoke(bigPtr, rc));
                    if (got != rc) throw new MxException("pending fetch mismatch");
                    result = _memory!.GetSpan((uint)bigPtr, rc).ToArray();
                }
                finally { GuardV(() => _free!.Invoke(bigPtr)); }
            }
            return new WireReader(result);
        }
        finally
        {
            GuardV(() => _free!.Invoke(inPtr));
            GuardV(() => _free!.Invoke(outPtr));
        }
    }

    /// <summary>Write bytes to a file inside the guest filesystem,
    /// creating parent directories as needed. This is the mirror
    /// channel for real host files: mirror a .mtlx and its sibling
    /// files into the guest (e.g. under "/mtlx/") and guest-side
    /// readers such as Document file reads can then open them,
    /// including xi:include resolution between the mirrored files.
    /// Mirrors UsdWasmSharp's SyncFile. Additive: nothing changes
    /// unless a caller uses it.</summary>
    public static void WriteGuestFile(string guestPath, byte[] data)
    {
        lock (Gate)
        {
            if (_instance == null) throw new MxException("MxRuntime.Load has not run");
            if (_trapped) throw new MxTrapException("the module trapped earlier", new InvalidOperationException());
            var fn = _instance.GetFunction<int, int, int, int>("mx_write_file")
                ?? throw new MxException("missing export mx_write_file");
            int pathPtr = WriteCString(guestPath);
            int dataPtr = Guard(() => _malloc!.Invoke(Math.Max(1, data.Length)));
            try
            {
                if (data.Length > 0)
                    data.CopyTo(_memory!.GetSpan((uint)dataPtr, data.Length));
                int rc = Guard(() => fn.Invoke(pathPtr, dataPtr, data.Length));
                if (rc < 0) throw new MxException(LastError());
            }
            finally
            {
                GuardV(() => _free!.Invoke(pathPtr));
                GuardV(() => _free!.Invoke(dataPtr));
            }
        }
    }

    // ---- hand-written runtime exports (typed Value factory, library) ----

    private static int WriteCString(string s)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(s);
        int ptr = Guard(() => _malloc!.Invoke(bytes.Length + 1));
        bytes.CopyTo(_memory!.GetSpan((uint)ptr, bytes.Length));
        _memory.WriteByte(ptr + bytes.Length, 0);
        return ptr;
    }

    /// <summary>Create a Value from exact MaterialX type/value
    /// strings via Value::createValueFromStrings.</summary>
    internal static Value? CreateValue(string type, string valueString)
    {
        lock (Gate)
        {
            var fn = _instance!.GetFunction<int, int, int>("mx_value_create")
                ?? throw new MxException("missing export mx_value_create");
            int tp = WriteCString(type);
            int vp = WriteCString(valueString);
            try
            {
                int h = Guard(() => fn.Invoke(tp, vp));
                if (h < 0) throw new MxException(LastError());
                return MxHandleObject.Wrap(h, x => new Value(x));
            }
            finally
            {
                GuardV(() => _free!.Invoke(tp));
                GuardV(() => _free!.Invoke(vp));
            }
        }
    }

    /// <summary>The shared library document (stdlib + bxdf + lights)
    /// loaded by mx_full_init, for Document.ImportLibrary.</summary>
    public static Document GetLibraryDocument()
    {
        lock (Gate)
        {
            var fn = GetExport0("mx_get_library_document");
            int h = Guard(() => fn.Invoke());
            if (h < 0) throw new MxException(LastError());
            return new Document(h);
        }
    }
}
