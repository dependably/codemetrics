using Xunit;

namespace CodeMetrics.Tests;

public class ComplexityTests
{
    [Theory]
    [InlineData("void M() { }", 1)]                                  // base
    [InlineData("void M(int x) { if (x > 0) { } }", 2)]             // one if
    [InlineData("void M(int x) { if (x > 0 && x < 9) { } }", 3)]    // if + &&
    [InlineData("void M() { for (;;) { } while (true) { } }", 3)]   // two loops
    [InlineData("int M(int x) => x > 0 ? 1 : 2;", 2)]               // ternary
    [InlineData("int M(int x) { switch (x) { case 1: return 1; case 2: return 2; default: return 0; } }", 3)] // 2 case labels (default not counted)
    [InlineData("int M(int x) => x switch { 1 => 1, 2 => 2, _ => 0 };", 4)] // 3 switch-expression arms
    public void Cyclomatic(string member, int expected)
        => Assert.Equal(expected, TestSupport.Compute(member).Cyclomatic);

    [Theory]
    [InlineData("void M() { }", 0)]
    [InlineData("void M(bool a, bool b) { if (a) { } if (b) { } }", 2)]            // two flat ifs
    [InlineData("void M(bool a, bool b) { if (a) { if (b) { } } }", 3)]           // nested: 1 + (1+1)
    [InlineData("void M(bool a, bool b) { if (a) { } else if (b) { } else { } }", 3)] // if + else-if (flat) + else
    [InlineData("void M(bool a, bool b, bool c) { if (a && b && c) { } }", 2)]    // if + one &&-run
    [InlineData("void M(bool a, bool b, bool c) { if (a && b || c) { } }", 3)]    // if + && run + || run
    [InlineData("void M(bool a) { for (;;) { if (a) { } } }", 3)]                 // for(1) + if at nesting 1 (2)
    public void Cognitive(string member, int expected)
        => Assert.Equal(expected, TestSupport.Compute(member).Cognitive);

    [Theory]
    [InlineData("void M() { }", 0)]
    [InlineData("void M(bool a) { if (a) { } }", 1)]
    [InlineData("void M(bool a, bool b) { if (a) { if (b) { } } }", 2)]
    [InlineData("void M(bool a) { for (;;) { while (a) { if (a) { } } } }", 3)]
    public void MaxNesting(string member, int expected)
        => Assert.Equal(expected, TestSupport.Compute(member).MaxNesting);

    [Fact]
    public void NullBodyIsBaseline()
    {
        var bm = Complexity.Compute(null);
        Assert.Equal(1, bm.Cyclomatic);
        Assert.Equal(0, bm.Cognitive);
        Assert.Equal(0, bm.MaxNesting);
        Assert.Equal(0, bm.HalsteadVolume);
    }

    [Fact]
    public void PublicWrappersMatchCompute()
    {
        var body = TestSupport.MethodBody("void M(int x) { if (x > 0 && x < 9) { } }");
        Assert.Equal(Complexity.Compute(body).Cyclomatic, Complexity.Cyclomatic(body));
        Assert.Equal(Complexity.Compute(body).Cognitive, Complexity.Cognitive(body));
    }
}
