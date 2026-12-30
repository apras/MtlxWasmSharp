namespace MtlxWasmSharp.Tests;

/// <summary>Assertion helpers shared by the API tests. EqualStrings
/// keeps the console runner's first-difference diagnostic, which is
/// what makes a shader/XML mismatch debuggable.</summary>
internal static class Check
{
    public static void EqualStrings(string expected, string actual)
    {
        if (expected == actual) return;
        int i = 0;
        while (i < Math.Min(expected.Length, actual.Length) && expected[i] == actual[i]) i++;
        Assert.Fail(
            $"strings differ: lengths {expected.Length} vs {actual.Length}, " +
            $"first diff at {i}: expected ...{Snippet(expected, i)} / " +
            $"actual ...{Snippet(actual, i)}");
    }

    private static string Snippet(string s, int i)
    {
        int from = Math.Max(0, i - 20);
        int len = Math.Min(60, s.Length - from);
        return "'" + s.Substring(from, len).Replace("\n", "\\n") + "'";
    }
}
