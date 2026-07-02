using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace CodeMetrics.Tests;

public class MetricsTests
{
    [Fact]
    public void HalsteadVolumeOfKnownBody()
    {
        // { int x = 1; } -> operators {int,=}, operands {x,1}; n1+n2=4, N=4; V = 4 * log2(4) = 8.
        var bm = TestSupport.Compute("void M() { int x = 1; }");
        Assert.Equal(8.0, bm.HalsteadVolume, 3);
    }

    [Fact]
    public void HalsteadVolumeIsZeroForEmptyBody()
        => Assert.Equal(0.0, TestSupport.Compute("void M() { }").HalsteadVolume, 3);

    [Fact]
    public void HalsteadDistinguishesLiteralFromIdentifier()
    {
        // { string x = "x"; } -> operators {string,=} (n1=2), operands {identifier x, string "x"}.
        // token.ValueText makes both operands key as "x", collapsing n2 to 1 -> V = 4 * log2(3) = 6.34.
        // Kind-qualified keys keep them distinct: n2=2, vocabulary=4, N=4 -> V = 4 * log2(4) = 8.
        var bm = TestSupport.Compute("void M() { string x = \"x\"; }");
        Assert.Equal(8.0, bm.HalsteadVolume, 3);
    }

    [Theory]
    // raw = 171 - 5.2 ln V - 0.23 CC - 16.2 ln LOC, normalized *100/171, clamped to [0,100].
    [InlineData(100.0, 1, 10, 64.0)]
    [InlineData(1.0, 1, 1, 99.9)]        // near-max
    [InlineData(1_000_000.0, 100, 100_000, 0.0)] // clamped to 0
    public void MaintainabilityIndex(double volume, int cyclomatic, int sloc, double expected)
        => Assert.Equal(expected, SourceLines.MaintainabilityIndex(volume, cyclomatic, sloc), 1);

    [Fact]
    public void SlocSkipsBlankCommentAndBraceOnlyLines()
    {
        const string src =
            "class C\n" +
            "{\n" +
            "    void M()\n" +
            "    {\n" +
            "        int x = 1;\n" +
            "\n" +                  // blank
            "        // comment\n" + // comment-only
            "        return;\n" +
            "    }\n" +
            "}\n";
        var tree = CSharpSyntaxTree.ParseText(src);
        var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().First();
        // Counted: "void M()", "int x = 1;", "return;" = 3.
        Assert.Equal(3, SourceLines.Sloc(method));
    }

    [Fact]
    public void SlocSkipsBlockCommentLines()
    {
        const string src =
            "class C\n" +
            "{\n" +
            "    void M()\n" +
            "    {\n" +
            "        /* block start\n" +      // block-comment-only lines (3) must be skipped
            "           still comment\n" +
            "           block end */\n" +
            "        int x = 1;\n" +
            "        int y = 2; /* trailing */\n" + // code before the block comment -> counted
            "        return;\n" +
            "    }\n" +
            "}\n";
        var tree = CSharpSyntaxTree.ParseText(src);
        var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().First();
        // Counted: "void M()", "int x = 1;", "int y = 2; ...", "return;" = 4. The 3 /* */ lines skip.
        Assert.Equal(4, SourceLines.Sloc(method));
    }
}
