using MtlxWasmSharp;

namespace MtlxWasmSharp.Tests;

// Ported from the MxFullApiTests console runner.
public sealed class ErrorPathTests : IClassFixture<ApiFixture>
{
    public ErrorPathTests(ApiFixture fx) { _ = fx; }

    [Fact(DisplayName = "error.xml")]
    public void Error_Xml()
    {
        // Malformed XML -> MxException, not a trap. Throws<T> also
        // pins the exception type, like the runner's catch chain did.
        using var doc = MxCore.CreateDocument()!;
        Assert.Throws<MxException>(
            () => MxFormat.ReadFromXmlString(doc, "<materialx><unclosed>"));
    }
}
