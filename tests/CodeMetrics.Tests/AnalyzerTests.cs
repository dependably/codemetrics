using Xunit;

namespace CodeMetrics.Tests;

public class AnalyzerTests
{
    private const string TwoTypes = """
        namespace N;
        public class A
        {
            private int _f;
            public int Get() => _f;
            public void Set(int v) { _f = v; }
            public B Make() => new B();
        }
        public class B { public void Hello() { } }
        """;

    private static TypeMetric TypeNamed(AnalysisReport r, string name) => r.Types.First(t => t.Name == name);

    [Fact]
    public void CountsTypesAndMethods()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = TwoTypes });
        Assert.Equal(2, r.Summary.Types);
        Assert.Equal(4, r.Summary.Methods); // Get, Set, Make, Hello
        Assert.True(r.Meta.SemanticEnabled);
        Assert.Equal(1, r.Meta.FilesAnalyzed);
    }

    [Fact]
    public void Lcom4SeparatesUnrelatedMethods()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = TwoTypes });
        // Get & Set share _f (one cluster); Make touches no A member (its own cluster) => 2.
        Assert.Equal(2, TypeNamed(r, "A").Lcom4);
        Assert.Equal(1, TypeNamed(r, "B").Lcom4); // single method
    }

    [Fact]
    public void InRepoCouplingCountsReferenceToSiblingType()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = TwoTypes });
        var a = TypeNamed(r, "A");
        Assert.True(a.InRepoCoupling >= 1, "A references B, an in-repo type");
        Assert.True(a.ClassCoupling >= a.InRepoCoupling, "total coupling includes the in-repo subset");
        Assert.Equal(1, a.DepthOfInheritance); // derives from object
    }

    [Fact]
    public void NamespaceIsReported()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = TwoTypes });
        var n = r.Namespaces.First(x => x.Name == "N");
        Assert.Equal(2, n.TypeCount);
    }

    [Fact]
    public void DedupCollapsesIdenticalFiles()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["a.cs"] = TwoTypes,
            ["copy/a.cs"] = TwoTypes, // byte-identical
        });
        Assert.Equal(2, r.Meta.FilesDiscovered);
        Assert.Equal(1, r.Meta.FilesAnalyzed);
        Assert.Equal(1, r.Meta.DuplicatesSkipped);
    }

    [Fact]
    public void NoDedupKeepsIdenticalFiles()
    {
        var r = TestSupport.Analyze(
            new Dictionary<string, string> { ["a.cs"] = TwoTypes, ["copy/a.cs"] = TwoTypes },
            optionsFor: p => TestSupport.DefaultOptions(p) with { NoDedup = true });
        Assert.Equal(2, r.Meta.FilesAnalyzed);
        Assert.Equal(0, r.Meta.DuplicatesSkipped);
    }

    [Fact]
    public void ExcludeGlobDropsFiles()
    {
        var r = TestSupport.Analyze(
            new Dictionary<string, string> { ["keep.cs"] = "class K { void M() { } }", ["drop.cs"] = "class D { void M() { } }" },
            optionsFor: p => TestSupport.DefaultOptions(p) with { Exclude = new[] { "drop.cs" } });
        Assert.Contains(r.Types, t => t.Name == "K");
        Assert.DoesNotContain(r.Types, t => t.Name == "D");
    }

    [Fact]
    public void GateCountsBreaches()
    {
        var src = "class C { int M(int x) { return x > 0 ? 1 : 2; } }"; // cyclomatic 2
        var r = TestSupport.Analyze(
            new Dictionary<string, string> { ["c.cs"] = src },
            optionsFor: p => TestSupport.DefaultOptions(p) with { FailOn = new Dictionary<string, double> { ["cyclomatic"] = 1 } });
        Assert.True(r.Meta.GateBreaches >= 1);
    }

    [Fact]
    public void NoSemanticSkipsTypesButKeepsMethods()
    {
        var r = TestSupport.Analyze(
            new Dictionary<string, string> { ["src.cs"] = TwoTypes },
            optionsFor: p => TestSupport.DefaultOptions(p) with { NoSemantic = true });
        Assert.False(r.Meta.SemanticEnabled);
        Assert.Empty(r.Types);
        Assert.Equal(4, r.Summary.Methods);
    }

    [Fact]
    public void StreamingSinkSeesEveryMethod()
    {
        var seen = new List<string>();
        var gate = new object();
        TestSupport.Analyze(
            new Dictionary<string, string> { ["src.cs"] = TwoTypes },
            sink: m => { lock (gate) seen.Add(m.Name); });
        Assert.Equal(4, seen.Count);
        Assert.Contains("Get", seen);
        Assert.Contains("Hello", seen);
    }
}
