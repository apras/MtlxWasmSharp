using MtlxWasmSharp;

namespace MtlxWasmSharp.Tests;

// Ported from the MxFullApiTests console runner.
public sealed class HandleLifecycleTests : IClassFixture<ApiFixture>
{
    public HandleLifecycleTests(ApiFixture fx) { _ = fx; }

    [Fact(DisplayName = "handles.reuse-after-dispose")]
    public void Handles_ReuseAfterDispose()
    {
        var d = MxCore.CreateDocument()!;
        d.AddNode("constant", "x", "float");
        d.Dispose();
        using var d2 = MxCore.CreateDocument()!;
        d2.AddNode("constant", "y", "float");
        Assert.True(d2.GetNodes().Count == 1, $"count={d2.GetNodes().Count}");
    }

    [Fact(DisplayName = "handles.disposed-throws")]
    public void Handles_DisposedThrows()
    {
        var d = MxCore.CreateDocument()!;
        d.AddNode("constant", "x", "float");
        d.Dispose();
        Assert.Throws<ObjectDisposedException>(() => d.GetNodes());
    }
}
