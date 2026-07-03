using Xunit;

namespace CodeMetrics.Tests;

/// <summary>Covers the diagnosis branches and severity helpers not exercised by DiagnosticsTests.</summary>
public class DiagnosticsExtraTests
{
    private static MethodMetric Method(string name = "M", string type = "C", string ns = "App",
        string file = "C.cs", int cyclomatic = 1, int cognitive = 0, double mi = 100, int nesting = 0, int parameters = 0)
        => new(name, type, ns, file, 1, 1, parameters, cyclomatic, cognitive, 0, mi, nesting);

    private static TypeMetric Type(string name = "C", string ns = "App", string file = "C.cs",
        int methodCount = 1, int wmc = 1, int children = 0, int dit = 1, int coupling = 1, int inRepo = 1, int lcom = 1,
        int fieldCount = 0)
        => new(name, ns, file, "class", false, 10, methodCount, fieldCount, wmc, dit, children, coupling, inRepo, lcom, 100);

    private static NamespaceMetric Ns(string name = "App", int typeCount = 3, int abstractCount = 0,
        double abstractness = 0.0, int ca = 8, int ce = 1, double instability = 0.1, double distance = 0.8)
        => new(name, typeCount, abstractCount, abstractness, ca, ce, instability, distance);

    [Theory]
    [InlineData(7, Severity.None)]
    [InlineData(8, Severity.Low)]
    [InlineData(15, Severity.Medium)]
    [InlineData(25, Severity.High)]
    [InlineData(40, Severity.Critical)]
    public void CognitiveBands(int v, Severity expected) => Assert.Equal(expected, Diagnostics.Cognitive(v));

    [Theory]
    [InlineData(2, Severity.None)]
    [InlineData(3, Severity.Low)]
    [InlineData(4, Severity.Medium)]
    [InlineData(6, Severity.High)]
    public void NestingBands(int v, Severity expected) => Assert.Equal(expected, Diagnostics.Nesting(v));

    [Theory]
    [InlineData(1, Severity.None)]
    [InlineData(2, Severity.Low)]
    [InlineData(4, Severity.Medium)]
    [InlineData(8, Severity.High)]
    public void Lcom4Bands(int v, Severity expected) => Assert.Equal(expected, Diagnostics.Lcom4(v));

    [Theory]
    [InlineData(11, Severity.None)]
    [InlineData(12, Severity.Low)]
    [InlineData(20, Severity.Medium)]
    [InlineData(40, Severity.High)]
    public void InRepoCouplingBands(int v, Severity expected) => Assert.Equal(expected, Diagnostics.InRepoCoupling(v));

    // Depth-of-inheritance band: a shallow hierarchy (DIT <= 2) is None (so the DEPTH OF INHERITANCE table
    // suppresses itself), rising to Low/Medium/High as the chain deepens.
    [Theory]
    [InlineData(2, Severity.None)]
    [InlineData(3, Severity.Low)]
    [InlineData(4, Severity.Medium)]
    [InlineData(6, Severity.High)]
    public void DepthBands(int v, Severity expected) => Assert.Equal(expected, Diagnostics.Depth(v));

    // Human banner uses the shared ladder vocabulary, padded to a fixed width for column alignment.
    [Theory]
    [InlineData(Severity.Critical, "critical")]
    [InlineData(Severity.High, "high    ")]
    [InlineData(Severity.Medium, "moderate")]
    [InlineData(Severity.Low, "low     ")]
    [InlineData(Severity.None, "        ")]
    public void MarkRendersEachBand(Severity s, string expected) => Assert.Equal(expected, Diagnostics.Mark(s));

    // The shared-schema severity ladder (None never emitted as a finding -> collapses to the floor).
    [Theory]
    [InlineData(Severity.Critical, "critical")]
    [InlineData(Severity.High, "high")]
    [InlineData(Severity.Medium, "moderate")]
    [InlineData(Severity.Low, "low")]
    [InlineData(Severity.None, "info")]
    public void SeverityLadderMapsBands(Severity s, string expected) => Assert.Equal(expected, Diagnostics.SeverityLadder(s));

    [Theory]
    [InlineData("complex-method", "complexity")]
    [InlineData("deep-nesting", "complexity")]
    [InlineData("dispatch-table", "complexity")]
    [InlineData("god-class", "cohesion")]
    [InlineData("low-cohesion", "cohesion")]
    [InlineData("fragile-base", "architecture")]
    [InlineData("architectural-rigidity", "architecture")]
    [InlineData("hub", "architecture")]
    public void CategoryGroupsKinds(string kind, string expected) => Assert.Equal(expected, Diagnostics.Category(kind));

    [Fact]
    public void LongParameterListIsFlagged()
    {
        Assert.Equal("long-parameter-list", Diagnostics.ForMethod(Method(parameters: 8))!.Kind);
        Assert.Equal(Severity.Medium, Diagnostics.ForMethod(Method(parameters: 10))!.Severity);
    }

    [Fact]
    public void ComplexMethodWithoutHotspotIsFlagged()
    {
        // Genuinely complex (cognitive in the Medium band, not just branch count), healthy MI ->
        // not a hotspot, not a flat dispatch table, not deep, no long params -> "complex-method".
        var d = Diagnostics.ForMethod(Method(cyclomatic: 25, cognitive: 16, mi: 100));
        Assert.NotNull(d);
        Assert.Equal("complex-method", d!.Kind);
    }

    [Fact]
    public void UnremarkableMethodHasNoDiagnosis()
        => Assert.Null(Diagnostics.ForMethod(Method(cyclomatic: 3, cognitive: 2, mi: 90)));

    [Fact]
    public void LowCohesionWithoutGodClass()
    {
        // LCOM4 >= 8 with state and real work but low coupling/few methods -> "low-cohesion", not "god-class".
        var ds = Diagnostics.ForType(Type(lcom: 8, inRepo: 1, methodCount: 2, wmc: 30, fieldCount: 3)).ToList();
        Assert.Contains(ds, d => d.Kind == "low-cohesion");
        Assert.DoesNotContain(ds, d => d.Kind == "god-class");
    }

    [Fact]
    public void LowCohesionNotFlaggedForStatelessHelper()
    {
        // A stateless static helper (FieldCount 0) has an LCOM4 of ~method-count by construction;
        // that is not a cohesion problem, so it must not be flagged.
        var ds = Diagnostics.ForType(Type(lcom: 9, inRepo: 1, methodCount: 10, wmc: 31, fieldCount: 0)).ToList();
        Assert.DoesNotContain(ds, d => d.Kind == "low-cohesion");
    }

    [Fact]
    public void HighSeverityGodClass()
        // fieldCount >= 1 is now required for the god-class rule (/): LCOM4 and coupling
        // are meaningless for stateless code, so a genuine god class must have instance state.
        => Assert.Equal(Severity.High,
            Diagnostics.ForType(Type(inRepo: 30, lcom: 6, methodCount: 10, wmc: 30, fieldCount: 2)).First(d => d.Kind == "god-class").Severity);

    [Fact]
    public void ArchitecturalRigidityNamespace()
    {
        var d = Diagnostics.ForNamespace(Ns(distance: 0.85));
        Assert.NotNull(d);
        Assert.Equal("architectural-rigidity", d!.Kind);
        Assert.Equal(Severity.High, d.Severity);
    }

    [Fact]
    public void HealthyNamespaceHasNoDiagnosis()
        => Assert.Null(Diagnostics.ForNamespace(Ns(ca: 1, distance: 0.1)));

    [Fact]
    public void TestNamespaceIsSkipped()
        => Assert.Null(Diagnostics.ForNamespace(Ns(name: "App.Tests", distance: 0.85)));

    [Theory]
    [InlineData("App.Testing", true)]
    [InlineData("App.Domain", false)]
    public void IsTestNamespaceVariants(string ns, bool expected)
        => Assert.Equal(expected, Diagnostics.IsTestNamespace(ns));
}
