// MxFullApiTests: exercise the generated MaterialXWasmSharp API and
// compare against the official Python wheel's output (oracle_full.py)
// - the reference (正解).
// Usage: MxFullApiTests <mtlx.wasm> <oracleDir>
using MaterialXWasmSharp;

string wasmPath = args[0];
string oracleDir = args[1];

int passed = 0, failed = 0, skipped = 0;
void Pass(string name) { passed++; Console.WriteLine($"[PASS] {name}"); }
void Fail(string name, string why) { failed++; Console.WriteLine($"[FAIL] {name}: {why}"); }
void Skip(string name, string why) { skipped++; Console.WriteLine($"[SKIP] {name}: {why}"); }
void Check(string name, bool cond, string why = "")
{
    if (cond) Pass(name); else Fail(name, why);
}
void Eq(string name, string expected, string actual)
{
    if (expected == actual) { Pass(name); return; }
    int i = 0;
    while (i < Math.Min(expected.Length, actual.Length) && expected[i] == actual[i]) i++;
    Fail(name, $"lengths {expected.Length} vs {actual.Length}, first diff at {i}: " +
               $"expected ...{Snippet(expected, i)} / actual ...{Snippet(actual, i)}");
}
string Snippet(string s, int i)
{
    int from = Math.Max(0, i - 20);
    int len = Math.Min(60, s.Length - from);
    return "'" + s.Substring(from, len).Replace("\n", "\\n") + "'";
}

Mx.Initialize(wasmPath);

// ---- version ----
string oracleVersion = File.ReadAllText(Path.Combine(oracleDir, "version.txt")).Trim();
Eq("version", oracleVersion, Mx.Version);

// ---- graph build (no library) + XML round trip ----
Node BuildGraph(Document doc, bool connectImage = true)
{
    var surface = doc.AddNode("standard_surface", "mat_surface", "surfaceshader")!;
    surface.SetInputValue("base", 1.0f);
    surface.SetInputValue("base_color", new Color3(0.9f, 0.3f, 0.1f));
    surface.SetInputValue("specular_roughness", 0.5f);
    surface.SetInputValue("specular_roughness", 0.35f);
    surface.SetInputValue("base_color", new Color3(0.2f, 0.5f, 0.9f));
    var material = doc.AddNode("surfacematerial", "mat", "material")!;
    var shaderInput = material.AddInput("surfaceshader", "surfaceshader")!;
    shaderInput.SetConnectedNode(surface);
    var image = doc.AddNode("image", "mat_surface_tex", "color3")!;
    var fileInput = image.AddInput("file", "filename")!;
    fileInput.SetValueString("checker.png");
    if (connectImage)
        surface.GetInput("base_color")!.SetConnectedNode(image);
    return material;
}

using (var doc = MxCore.CreateDocument()!)
{
    var material = BuildGraph(doc, connectImage: false);
    Check("graph.nodes", doc.GetNodes().Count == 3, $"count={doc.GetNodes().Count}");
    var surface = doc.GetNode("mat_surface")!;
    var bc = surface.GetInput("base_color")!;
    Eq("graph.roughness", "0.35", surface.GetInput("specular_roughness")!.GetValueString());
    // The reference (Python wheel) also returns "" for the value
    // string once the input is connected; check before connecting.
    Eq("graph.basecolor", "0.2, 0.5, 0.9", bc.GetValueString());
    bc.SetConnectedNode(doc.GetNode("mat_surface_tex"));
    Check("graph.connection", bc.GetConnectedNode()?.GetName() == "mat_surface_tex");
    string xml = MxFormat.WriteToXmlString(doc);
    string oracleXml = File.ReadAllText(Path.Combine(oracleDir, "oracle_sample.mtlx"));
    Eq("xml.roundtrip", oracleXml, xml);

    // Re-read our own XML and re-serialize: must be stable.
    using var doc2 = MxCore.CreateDocument()!;
    MxFormat.ReadFromXmlString(doc2, xml);
    Eq("xml.reread", xml, MxFormat.WriteToXmlString(doc2));
    Check("doc.validate", doc.Validate() == true);
}

// ---- typed values vs the oracle's canonical strings ----
int valueCases = 0, valueOk = 0;
foreach (string line in File.ReadAllLines(Path.Combine(oracleDir, "values.txt")))
{
    if (string.IsNullOrWhiteSpace(line)) continue;
    var parts = line.Split('\t');
    string type = parts[0], expected = parts[1];
    valueCases++;
    using var v = MxValue.CreateFromStrings(type, expected);
    if (v.GetTypeString() == type && v.GetValueString() == expected) valueOk++;
    else Console.WriteLine($"  value mismatch {type}: '{v.GetValueString()}' vs '{expected}'");
}
Check($"values.roundtrip ({valueOk}/{valueCases})", valueOk == valueCases);

// Typed C# helpers produce the same canonical strings.
using (var doc = MxCore.CreateDocument()!)
{
    var node = doc.AddNode("constant", "probe", "float")!;
    var m = node.SetInputValue("m", new Matrix33(1, 0, 0, 0, 1, 0, 0, 0, 1));
    Eq("typed.matrix33", "1, 0, 0, 0, 1, 0, 0, 0, 1", m.GetValueString());
    var c = node.SetInputValue("c", new Color3(0.2f, 0.5f, 0.9f));
    Eq("typed.color3", "0.2, 0.5, 0.9", c.GetValueString());
    var f = node.SetInputValue("f", 0.35f);
    Eq("typed.float", "0.35", f.GetValueString());
    // Managed math sanity (C++ formulas): cross/dot/normalize/inverse.
    var x = new Vector3(1, 0, 0).Cross(new Vector3(0, 1, 0));
    Check("math.cross", x.Equals(new Vector3(0, 0, 1)), x.ToString());
    var inv = Matrix33.CreateScale(new Vector2(2, 4)).GetInverse();
    Check("math.inverse", Math.Abs(inv[0] - 0.5f) < 1e-6 && Math.Abs(inv[4] - 0.25f) < 1e-6, inv.ToString());
    var n = new Vector3(3, 0, 4).GetNormalized();
    Check("math.normalize", Math.Abs(n.GetMagnitude() - 1f) < 1e-6, n.ToString());
}

// ---- shader generation per backend ----
using (var doc = Mx.CreateDocument())
{
    var material = BuildGraph(doc);
    (string Name, Func<ShaderGenerator?> Make)[] backends =
    {
        ("essl", () => EsslShaderGenerator.Create()),
        ("glsl", () => GlslShaderGenerator.Create()),
        ("vk", () => VkShaderGenerator.Create()),
        ("wgsl", () => WgslShaderGenerator.Create()),
        ("osl", () => OslShaderGenerator.Create()),
        ("mdl", () => MdlShaderGenerator.Create()),
        ("msl", () => MslShaderGenerator.Create()),
        ("slang", () => SlangShaderGenerator.Create()),
    };
    foreach (var (name, make) in backends)
    {
        string oraclePath = Path.Combine(oracleDir, $"shader_{name}.txt");
        string oracleText = File.Exists(oraclePath) ? File.ReadAllText(oraclePath) : "";
        if (oracleText.StartsWith("UNAVAILABLE") || oracleText.Length == 0)
        {
            Skip($"gen.{name}", "oracle unavailable: " + oracleText.Trim());
            continue;
        }
        try
        {
            using var gen = make()!;
            var context = GenContext.New(gen)!;
            using var fsp = FileSearchPath.New("/")!;
            context.RegisterSourceCodeSearchPath(fsp);
            GenContext? ctx = context;
            using var shader = gen.Generate("mx_spike_shader", material, ref ctx)!;
            var parts = new List<string>();
            foreach (var (stage, label) in new[] { ("vertex", "VERTEX"), ("pixel", "PIXEL") })
            {
                try
                {
                    string code = shader.GetSourceCode(stage);
                    if (!string.IsNullOrEmpty(code))
                        parts.Add($"// ==== {label} STAGE ====\n{code}");
                }
                catch (MxException) { /* stage absent for this backend */ }
            }
            string text = string.Join("\n", parts);
            if (text == oracleText)
            {
                Pass($"gen.{name} (byte-identical, {text.Length} chars)");
            }
            else if (text.Contains("standard_surface") && text.Contains("specular_roughness"))
            {
                failed++;
                Console.WriteLine($"[FAIL] gen.{name}: not byte-identical " +
                    $"({text.Length} vs {oracleText.Length} chars) but structurally complete; " +
                    "treating as failure so the diff gets investigated");
            }
            else
            {
                Fail($"gen.{name}", $"output incomplete ({text.Length} chars)");
            }
        }
        catch (Exception e)
        {
            Fail($"gen.{name}", $"{e.GetType().Name}: {e.Message}");
        }
    }
}

// ---- error path: malformed XML -> MxException, not a trap ----
try
{
    using var doc = MxCore.CreateDocument()!;
    MxFormat.ReadFromXmlString(doc, "<materialx><unclosed>");
    Fail("error.xml", "no exception thrown");
}
catch (MxException e)
{
    Pass($"error.xml (MxException: {e.Message.Substring(0, Math.Min(40, e.Message.Length))}...)");
}
catch (Exception e)
{
    Fail("error.xml", $"wrong exception type {e.GetType().Name}");
}

// ---- handle lifecycle: dispose + reuse ----
{
    var d = MxCore.CreateDocument()!;
    d.AddNode("constant", "x", "float");
    d.Dispose();
    using var d2 = MxCore.CreateDocument()!;
    d2.AddNode("constant", "y", "float");
    Check("handles.reuse-after-dispose", d2.GetNodes().Count == 1);
    try
    {
        d.GetNodes();
        Fail("handles.disposed-throws", "no exception");
    }
    catch (ObjectDisposedException) { Pass("handles.disposed-throws"); }
}

Console.WriteLine($"TESTS: {passed} passed, {failed} failed, {skipped} skipped");
return failed == 0 ? 0 : 1;
