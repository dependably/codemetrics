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

    // ---- Ancestor-path suppression (issue #9): tokens matched against the *absolute* path let a
    // directory *above* the analysis root silently exclude (Site B) or test-suppress (Site A) the whole
    // repo, exiting 0 on dirty code. The fix relativizes to the analysis root before matching. ----

    // A class with a genuinely complex method (cyclomatic ~31, cognitive ~30, low MI) — reliably
    // diagnosed as an unmaintainable hotspot at High/Critical, so a `--fail-on severity=high` gate must
    // trip on it. Type/namespace names are ordinary, so ONLY a `tests/`-style path could suppress it.
    private static string ComplexService(string typeName = "Service")
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace App;");
        sb.AppendLine($"public class {typeName} {{");
        sb.AppendLine("  public int Classify(int n) {");
        for (var i = 0; i < 30; i++)
            sb.AppendLine($"    if (n == {i}) return {i};");
        sb.AppendLine("    return -1;");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// Runs the analyzer over a repo whose root is deliberately nested under an <paramref name="ancestor"/>
    /// directory (e.g. "test" or "packages") — reproducing CI checkouts like /home/runner/test/workspace
    /// or /Users/me/packages/repo. The ancestor is ABOVE the analysis root, so it must not affect results.
    /// </summary>
    private static AnalysisReport AnalyzeUnderAncestor(
        string ancestor,
        IReadOnlyDictionary<string, string> files,
        Func<string, CliOptions>? optionsFor = null)
    {
        var unique = Path.Combine(Path.GetTempPath(), "cm-anc-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(unique, ancestor, "repo");
        Directory.CreateDirectory(root);
        try
        {
            foreach (var (name, content) in files)
            {
                var full = Path.Combine(root, name);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
            }
            return RepositoryAnalyzer.Analyze((optionsFor ?? TestSupport.DefaultOptions)(root), null);
        }
        finally
        {
            try { Directory.Delete(unique, recursive: true); }
            catch (Exception ex) { Console.Error.WriteLine($"cleanup failed for {unique}: {ex.Message}"); }
        }
    }

    [Fact]
    public void TestAncestorSegmentDoesNotSuppressDiagnoses() // issue #9 Site A
    {
        var r = AnalyzeUnderAncestor("test",
            new Dictionary<string, string> { ["src.cs"] = ComplexService() },
            optionsFor: p => TestSupport.DefaultOptions(p) with { FailOnSeverity = Severity.High });
        // OLD behavior: the "/test/" ancestor made IsTestContext classify the file as test code, so
        // ForMethod returned null, findings were empty, and the gate passed (0 breaches) on dirty code.
        Assert.NotEmpty(r.Diagnoses);
        Assert.Contains(r.Diagnoses, d => d.Subject.Contains("Classify"));
        Assert.True(r.Meta.GateBreaches >= 1, "the severity=high gate must trip on the complex method");
    }

    [Fact]
    public void PackagesAncestorSegmentDoesNotExcludeFiles() // issue #9 Site B
    {
        var r = AnalyzeUnderAncestor("packages",
            new Dictionary<string, string> { ["src.cs"] = TwoTypes });
        // OLD behavior: "/packages/" matched DefaultExcludes against the absolute path, excluding EVERY
        // file → analyzed 0, exit 0, and any --fail-on trivially passed.
        Assert.Equal(1, r.Meta.FilesAnalyzed);
        Assert.Equal(2, r.Summary.Types);
    }

    [Fact]
    public void InRepoTestsSubdirIsStillTestContext() // issue #9 regression guard (Site A)
    {
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["tests/Probe.cs"] = ComplexService("Service"), // genuine in-repo tests/ dir
            ["src/Other.cs"] = ComplexService("Other"),
        });
        // The tests/ file's complex method is suppressed; the src/ one is diagnosed. The two differ only
        // by containing type so both are analyzed (not deduped) and distinguishable in the subject.
        Assert.Contains(r.Diagnoses, d => d.Subject.Contains("Other.Classify"));
        Assert.DoesNotContain(r.Diagnoses, d => d.Subject.Contains("Service.Classify"));
    }

    [Fact]
    public void InRepoBinDirIsStillExcluded() // issue #9 regression guard (Site B)
    {
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["bin/Generated.cs"] = "namespace App; public class Gen { public void M() { } }",
            ["src/Keep.cs"] = "namespace App; public class Keep { public void M() { } }",
        });
        Assert.Contains(r.Types, t => t.Name == "Keep");
        Assert.DoesNotContain(r.Types, t => t.Name == "Gen");
    }
}
