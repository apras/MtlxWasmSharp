using MtlxWasmSharp;

namespace MtlxWasmSharp.Tests;

// Ported from the MxFullApiTests console runner: one case per shader
// backend, byte-compared against the Python wheel's output. As in
// the runner, a backend whose oracle output is marked UNAVAILABLE
// is skipped, and output that is structurally complete but not
// byte-identical is a failure (so the diff gets investigated), not
// a pass.
public sealed class ShaderGenerationTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fx;

    public ShaderGenerationTests(ApiFixture fx) => _fx = fx;

    private static ShaderGenerator? CreateGenerator(string name) => name switch
    {
        "essl" => EsslShaderGenerator.Create(),
        "glsl" => GlslShaderGenerator.Create(),
        "vk" => VkShaderGenerator.Create(),
        "wgsl" => WgslShaderGenerator.Create(),
        "osl" => OslShaderGenerator.Create(),
        "mdl" => MdlShaderGenerator.Create(),
        "msl" => MslShaderGenerator.Create(),
        "slang" => SlangShaderGenerator.Create(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory(DisplayName = "gen")]
    [InlineData("essl")]
    [InlineData("glsl")]
    [InlineData("vk")]
    [InlineData("wgsl")]
    [InlineData("osl")]
    [InlineData("mdl")]
    [InlineData("msl")]
    [InlineData("slang")]
    public void Gen_Backend(string name)
    {
        string oraclePath = _fx.OracleFile($"shader_{name}.txt");
        string oracleText = File.Exists(oraclePath) ? File.ReadAllText(oraclePath) : "";
        if (oracleText.StartsWith("UNAVAILABLE") || oracleText.Length == 0)
        {
            Assert.Skip("oracle unavailable: " + oracleText.Trim());
            return;
        }

        using var doc = Mx.CreateDocument();
        var material = GraphSupport.BuildGraph(doc);
        using var gen = CreateGenerator(name)!;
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
            return;
        if (text.Contains("standard_surface") && text.Contains("specular_roughness"))
            Assert.Fail(
                $"not byte-identical ({text.Length} vs {oracleText.Length} chars) " +
                "but structurally complete; treating as failure so the diff " +
                "gets investigated");
        else
            Assert.Fail($"output incomplete ({text.Length} chars)");
    }
}
