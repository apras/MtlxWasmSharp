// MxSpike: host mtlx.wasm (MaterialX as a WASI core module) from C#
// via Wasmtime and run the vertical slice end to end:
//   init stdlib -> create document -> build a standard_surface graph
//   -> edit inputs from C# -> wire an image node into base_color
//   -> serialize to .mtlx -> generate ESSL -> sanity-check the output.
//
// Usage: MxSpike <path-to-mtlx.wasm> [outDir]
using System.Text;
using Wasmtime;

string wasmPath = args.Length > 0 ? args[0] : "../out/mtlx.wasm";
string outDir = args.Length > 1 ? args[1] : ".";
Directory.CreateDirectory(outDir);

using var engine = new Engine();
using var module = Module.FromFile(engine, wasmPath);
using var linker = new Linker(engine);
using var store = new Store(engine);

var wasi = new WasiConfiguration()
    .WithInheritedStandardOutput()
    .WithInheritedStandardError();
store.SetWasiConfiguration(wasi);
linker.DefineWasi();

var instance = linker.Instantiate(store, module);
instance.GetFunction("_initialize")?.Invoke();

var memory = instance.GetMemory("memory")
    ?? throw new InvalidOperationException("no exported memory");
var malloc = instance.GetFunction<int, int>("malloc")
    ?? throw new InvalidOperationException("no malloc export");
var free = instance.GetAction<int>("free")
    ?? throw new InvalidOperationException("no free export");

Func<string, Func<int>> reqI = name => instance.GetFunction<int>(name)
    ?? throw new InvalidOperationException($"missing export {name}");
Func<string, Func<int, int>> reqII = name => instance.GetFunction<int, int>(name)
    ?? throw new InvalidOperationException($"missing export {name}");

var mxInit = reqI("mx_init");
var mxDocCreate = reqI("mx_doc_create");
var mxLastError = instance.GetFunction<int, int, int>("mx_last_error")
    ?? throw new InvalidOperationException("missing export mx_last_error");
var mxPendingPtr = reqI("mx_pending_ptr");
var mxPendingSize = reqI("mx_pending_size");
var mxPendingClear = instance.GetAction("mx_pending_clear")
    ?? throw new InvalidOperationException("missing export mx_pending_clear");

int WriteString(string s)
{
    byte[] bytes = Encoding.UTF8.GetBytes(s);
    int ptr = malloc(bytes.Length + 1);
    memory.WriteString(ptr, s, Encoding.UTF8);
    memory.WriteByte(ptr + bytes.Length, 0);
    return ptr;
}

string LastError()
{
    int len = mxLastError(0, 0);
    if (len <= 0) return "(no error text)";
    int buf = malloc(len + 1);
    try
    {
        mxLastError(buf, len + 1);
        return memory.ReadString(buf, len, Encoding.UTF8);
    }
    finally { free(buf); }
}

void Check(int rc, string what)
{
    if (rc < 0) throw new InvalidOperationException($"{what} failed: {LastError()}");
    Console.WriteLine($"ok: {what}");
}

string TakePending()
{
    int ptr = mxPendingPtr();
    int size = mxPendingSize();
    string s = memory.ReadString(ptr, size, Encoding.UTF8);
    mxPendingClear();
    return s;
}

// ---- the slice ------------------------------------------------------

Check(mxInit(), "mx_init (embedded stdlib -> WASMFS, library doc loaded)");

int doc = mxDocCreate();
if (doc < 0) throw new InvalidOperationException($"mx_doc_create failed: {LastError()}");
Console.WriteLine($"ok: mx_doc_create -> handle {doc}");

var addMaterial = instance.GetFunction<int, int, int>("mx_doc_add_surface_material")
    ?? throw new InvalidOperationException("missing export mx_doc_add_surface_material");
{
    int namePtr = WriteString("mat");
    try { Check(addMaterial(doc, namePtr), "mx_doc_add_surface_material(mat)"); }
    finally { free(namePtr); }
}

var setFloat = instance.GetFunction<int, int, int, float, int>("mx_doc_set_float")
    ?? throw new InvalidOperationException("missing export mx_doc_set_float");
{
    int nodePtr = WriteString("mat_surface");
    int inputPtr = WriteString("specular_roughness");
    try { Check(setFloat(doc, nodePtr, inputPtr, 0.35f), "mx_doc_set_float(specular_roughness=0.35)"); }
    finally { free(nodePtr); free(inputPtr); }
}

var setColor = instance.GetFunction<int, int, int, float, float, float, int>("mx_doc_set_color3")
    ?? throw new InvalidOperationException("missing export mx_doc_set_color3");
{
    int nodePtr = WriteString("mat_surface");
    int inputPtr = WriteString("base_color");
    try { Check(setColor(doc, nodePtr, inputPtr, 0.2f, 0.5f, 0.9f), "mx_doc_set_color3(base_color=0.2,0.5,0.9)"); }
    finally { free(nodePtr); free(inputPtr); }
}

var connectImage = instance.GetFunction<int, int, int>("mx_doc_connect_image")
    ?? throw new InvalidOperationException("missing export mx_doc_connect_image");
{
    int filePtr = WriteString("checker.png");
    try { Check(connectImage(doc, filePtr), "mx_doc_connect_image(checker.png)"); }
    finally { free(filePtr); }
}

var writeXml = reqII("mx_doc_write_xml");
Check(writeXml(doc), "mx_doc_write_xml");
string mtlx = TakePending();
string mtlxPath = Path.Combine(outDir, "sample.mtlx");
File.WriteAllText(mtlxPath, mtlx);
Console.WriteLine($"mtlx: {mtlx.Length} chars -> {mtlxPath}");
Console.WriteLine("----- sample.mtlx -----");
Console.WriteLine(mtlx);
Console.WriteLine("-----------------------");

var genGlsl = reqII("mx_doc_generate_glsl");
Check(genGlsl(doc), "mx_doc_generate_glsl (ESSL)");
string glsl = TakePending();
string glslPath = Path.Combine(outDir, "shader.essl");
File.WriteAllText(glslPath, glsl);
Console.WriteLine($"glsl: {glsl.Length} chars -> {glslPath}");

foreach (var probe in new[]
{
    "VERTEX STAGE", "PIXEL STAGE", "standard_surface",
    "specular_roughness", "sampler2D", "checker",
})
{
    Console.WriteLine($"glsl contains '{probe}': {glsl.Contains(probe)}");
}

var destroy = reqII("mx_doc_destroy");
Check(destroy(doc), "mx_doc_destroy");
Console.WriteLine("SPIKE PASS");
