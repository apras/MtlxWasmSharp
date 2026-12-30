using MtlxWasmSharp;

namespace MtlxWasmSharp.Tests;

// Ported from the MxFullApiTests console runner. The runner's single
// aggregate check "values.roundtrip (n/n)" becomes one theory case
// per line of the oracle's values.txt, so a mismatch names the exact
// type instead of only lowering the aggregate count.
public sealed class ValueTests : IClassFixture<ApiFixture>
{
    public static IEnumerable<object[]> ValueCases()
    {
        string path = Path.Combine(TestPaths.OracleDir, "values.txt");
        TestPaths.RequireFile(path,
            "generate the oracle output first (see run-tests.sh) " +
            "or set MTLX_TEST_ORACLE_DIR");
        foreach (string line in File.ReadAllLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split('\t');
            yield return new object[] { parts[0], parts[1] };
        }
    }

    [Theory(DisplayName = "values.roundtrip")]
    [MemberData(nameof(ValueCases))]
    public void Values_Roundtrip(string type, string expected)
    {
        using var v = MxValue.CreateFromStrings(type, expected);
        Assert.True(
            v.GetTypeString() == type && v.GetValueString() == expected,
            $"value mismatch {type}: '{v.GetValueString()}' vs '{expected}'");
    }

    // Typed C# helpers produce the same canonical strings.

    [Fact(DisplayName = "typed.matrix33")]
    public void Typed_Matrix33()
    {
        using var doc = MxCore.CreateDocument()!;
        var node = doc.AddNode("constant", "probe", "float")!;
        var m = node.SetInputValue("m", new Matrix33(1, 0, 0, 0, 1, 0, 0, 0, 1));
        Check.EqualStrings("1, 0, 0, 0, 1, 0, 0, 0, 1", m.GetValueString());
    }

    [Fact(DisplayName = "typed.color3")]
    public void Typed_Color3()
    {
        using var doc = MxCore.CreateDocument()!;
        var node = doc.AddNode("constant", "probe", "float")!;
        var c = node.SetInputValue("c", new Color3(0.2f, 0.5f, 0.9f));
        Check.EqualStrings("0.2, 0.5, 0.9", c.GetValueString());
    }

    [Fact(DisplayName = "typed.float")]
    public void Typed_Float()
    {
        using var doc = MxCore.CreateDocument()!;
        var node = doc.AddNode("constant", "probe", "float")!;
        var f = node.SetInputValue("f", 0.35f);
        Check.EqualStrings("0.35", f.GetValueString());
    }

    // Managed math sanity (C++ formulas): cross/dot/normalize/inverse.

    [Fact(DisplayName = "math.cross")]
    public void Math_Cross()
    {
        var x = new Vector3(1, 0, 0).Cross(new Vector3(0, 1, 0));
        Assert.True(x.Equals(new Vector3(0, 0, 1)), x.ToString());
    }

    [Fact(DisplayName = "math.inverse")]
    public void Math_Inverse()
    {
        var inv = Matrix33.CreateScale(new Vector2(2, 4)).GetInverse();
        Assert.True(
            Math.Abs(inv[0] - 0.5f) < 1e-6 && Math.Abs(inv[4] - 0.25f) < 1e-6,
            inv.ToString());
    }

    [Fact(DisplayName = "math.normalize")]
    public void Math_Normalize()
    {
        var n = new Vector3(3, 0, 4).GetNormalized();
        Assert.True(Math.Abs(n.GetMagnitude() - 1f) < 1e-6, n.ToString());
    }
}
