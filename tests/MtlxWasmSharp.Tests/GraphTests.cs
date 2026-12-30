using MtlxWasmSharp;

namespace MtlxWasmSharp.Tests;

// Ported from the MxFullApiTests console runner. DisplayNames keep
// the runner's check names so old and new results line up 1:1.
public sealed class GraphTests : IClassFixture<ApiFixture>
{
    private readonly ApiFixture _fx;

    public GraphTests(ApiFixture fx) => _fx = fx;

    [Fact(DisplayName = "version")]
    public void Version()
    {
        string oracleVersion = File.ReadAllText(_fx.OracleFile("version.txt")).Trim();
        Check.EqualStrings(oracleVersion, Mx.Version);
    }

    [Fact(DisplayName = "graph.nodes")]
    public void Graph_Nodes()
    {
        using var doc = MxCore.CreateDocument()!;
        GraphSupport.BuildGraph(doc, connectImage: false);
        Assert.True(doc.GetNodes().Count == 3, $"count={doc.GetNodes().Count}");
    }

    [Fact(DisplayName = "graph.roughness")]
    public void Graph_Roughness()
    {
        using var doc = MxCore.CreateDocument()!;
        GraphSupport.BuildGraph(doc, connectImage: false);
        var surface = doc.GetNode("mat_surface")!;
        Check.EqualStrings("0.35",
            surface.GetInput("specular_roughness")!.GetValueString());
    }

    [Fact(DisplayName = "graph.basecolor")]
    public void Graph_BaseColor()
    {
        using var doc = MxCore.CreateDocument()!;
        GraphSupport.BuildGraph(doc, connectImage: false);
        var surface = doc.GetNode("mat_surface")!;
        var bc = surface.GetInput("base_color")!;
        // The reference (Python wheel) also returns "" for the value
        // string once the input is connected; check before connecting.
        Check.EqualStrings("0.2, 0.5, 0.9", bc.GetValueString());
    }

    [Fact(DisplayName = "graph.connection")]
    public void Graph_Connection()
    {
        using var doc = MxCore.CreateDocument()!;
        GraphSupport.BuildGraph(doc, connectImage: false);
        var surface = doc.GetNode("mat_surface")!;
        var bc = surface.GetInput("base_color")!;
        bc.SetConnectedNode(doc.GetNode("mat_surface_tex"));
        Assert.True(bc.GetConnectedNode()?.GetName() == "mat_surface_tex",
            $"connected={bc.GetConnectedNode()?.GetName()}");
    }

    [Fact(DisplayName = "xml.roundtrip")]
    public void Xml_Roundtrip()
    {
        using var doc = MxCore.CreateDocument()!;
        GraphSupport.BuildGraph(doc, connectImage: false);
        var surface = doc.GetNode("mat_surface")!;
        surface.GetInput("base_color")!
            .SetConnectedNode(doc.GetNode("mat_surface_tex"));
        string xml = MxFormat.WriteToXmlString(doc);
        string oracleXml = File.ReadAllText(_fx.OracleFile("oracle_sample.mtlx"));
        Check.EqualStrings(oracleXml, xml);
    }

    [Fact(DisplayName = "xml.reread")]
    public void Xml_ReRead()
    {
        using var doc = MxCore.CreateDocument()!;
        GraphSupport.BuildGraph(doc, connectImage: false);
        var surface = doc.GetNode("mat_surface")!;
        surface.GetInput("base_color")!
            .SetConnectedNode(doc.GetNode("mat_surface_tex"));
        string xml = MxFormat.WriteToXmlString(doc);
        // Re-read our own XML and re-serialize: must be stable.
        using var doc2 = MxCore.CreateDocument()!;
        MxFormat.ReadFromXmlString(doc2, xml);
        Check.EqualStrings(xml, MxFormat.WriteToXmlString(doc2));
    }

    [Fact(DisplayName = "doc.validate")]
    public void Doc_Validate()
    {
        using var doc = MxCore.CreateDocument()!;
        GraphSupport.BuildGraph(doc, connectImage: false);
        var surface = doc.GetNode("mat_surface")!;
        surface.GetInput("base_color")!
            .SetConnectedNode(doc.GetNode("mat_surface_tex"));
        Assert.True(doc.Validate());
    }
}
