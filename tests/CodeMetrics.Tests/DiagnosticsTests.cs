using Xunit;

namespace CodeMetrics.Tests;

public class DiagnosticsTests
{
    private static MethodMetric Method(string name = "M", string type = "C", string ns = "App",
        string file = "C.cs", int cyclomatic = 1, int cognitive = 0, double mi = 100, int nesting = 0, int parameters = 0)
        => new(name, type, ns, file, 1, 1, parameters, cyclomatic, cognitive, 0, mi, nesting);

    private static TypeMetric Type(string name = "C", string ns = "App", string file = "C.cs",
        int methodCount = 1, int wmc = 1, int children = 0, int dit = 1, int coupling = 1, int inRepo = 1, int lcom = 1,
        int fieldCount = 0)
        => new(name, ns, file, "class", false, 10, methodCount, fieldCount, wmc, dit, children, coupling, inRepo, lcom, 100);

    [Theory]
    [InlineData(5, Severity.None)]
    [InlineData(6, Severity.Low)]
    [InlineData(11, Severity.Medium)]
    [InlineData(21, Severity.High)]
    [InlineData(50, Severity.Critical)]
    public void CyclomaticBands(int v, Severity expected) => Assert.Equal(expected, Diagnostics.Cyclomatic(v));

    [Theory]
    [InlineData(60.0, Severity.None)]
    [InlineData(59.0, Severity.Low)]
    [InlineData(39.0, Severity.Medium)]
    [InlineData(19.0, Severity.High)]
    [InlineData(9.0, Severity.Critical)]
    public void MaintainabilityBands(double v, Severity expected) => Assert.Equal(expected, Diagnostics.Maintainability(v));

    [Fact]
    public void GodClassRequiresCouplingCohesionAndSize()
    {
        Assert.Contains(Diagnostics.ForType(Type(inRepo: 20, lcom: 4, methodCount: 10, wmc: 30)), d => d.Kind == "god-class");
        // Below any one threshold -> not a god class.
        Assert.DoesNotContain(Diagnostics.ForType(Type(inRepo: 20, lcom: 1, methodCount: 10, wmc: 30)), d => d.Kind == "god-class");
        Assert.DoesNotContain(Diagnostics.ForType(Type(inRepo: 5, lcom: 4, methodCount: 10, wmc: 30)), d => d.Kind == "god-class");
    }

    [Fact]
    public void GodClassNotFlaggedForTrivialCompositionRoot()
    {
        // High coupling + high LCOM4 but trivial WMC = a DI registration / composition façade,
        // not a god class. It must not be relabeled as low-cohesion either.
        var ds = Diagnostics.ForType(Type(inRepo: 62, lcom: 9, methodCount: 9, wmc: 9, fieldCount: 2)).ToList();
        Assert.DoesNotContain(ds, d => d.Kind == "god-class");
        Assert.DoesNotContain(ds, d => d.Kind == "low-cohesion");
    }

    [Fact]
    public void FragileBaseClassNeedsChildrenAndComplexity()
        => Assert.Contains(Diagnostics.ForType(Type(children: 4, wmc: 25)), d => d.Kind == "fragile-base");

    [Fact]
    public void ComplexHotspotMethod()
    {
        // Genuinely hard *and* unmaintainable: high cognitive complexity, not just branch count.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 30, cognitive: 26, mi: 25));
        Assert.NotNull(d);
        Assert.Equal("complex-hotspot", d!.Kind);
    }

    [Fact]
    public void FlatDispatchTableIsNotAHotspot()
    {
        // High cyclomatic but cognitively trivial (a big switch) and shallow — a dispatch table,
        // not a complex method. Cyclomatic alone must not raise a HIGH false alarm.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 32, cognitive: 1, mi: 50));
        Assert.NotNull(d);
        Assert.Equal("dispatch-table", d!.Kind);
        Assert.Equal(Severity.Low, d.Severity);
    }

    [Fact]
    public void DeeplyNestedMethod()
        => Assert.Equal("deep-nesting", Diagnostics.ForMethod(Method(nesting: 4))!.Kind);

    [Theory]
    [InlineData("App", "Foo", "src/Foo.cs", false)]
    [InlineData("App", "FooTests", "src/FooTests.cs", true)]
    [InlineData("App.Tests", "Foo", "src/Foo.cs", true)]
    [InlineData("App", "Foo", "tests/Foo.cs", true)]
    public void TestContextDetection(string ns, string type, string file, bool isTest)
        => Assert.Equal(isTest, Diagnostics.IsTestContext(file, ns, type));

    [Fact]
    public void TestCodeIsExcludedFromDiagnoses()
    {
        Assert.Empty(Diagnostics.ForType(Type(name: "FooTests", inRepo: 20, lcom: 4, methodCount: 10)));
        Assert.Null(Diagnostics.ForMethod(Method(type: "FooTests", cyclomatic: 30, mi: 25)));
    }
}
