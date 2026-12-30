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

    // ---- Ancestor-path suppression: tokens matched against the *absolute* path let a
    // directory *above* the analysis root silently exclude or test-suppress the whole
    // repo, exiting 0 on dirty code. The fix relativizes to the analysis root before matching. ----

    // A class with a genuinely complex method (cyclomatic ~31, cognitive ~30, low MI) - reliably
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
    /// directory (e.g. "test" or "packages") - reproducing CI checkouts like /home/runner/test/workspace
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
    public void TestAncestorSegmentDoesNotSuppressDiagnoses()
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
    public void PackagesAncestorSegmentDoesNotExcludeFiles()
    {
        var r = AnalyzeUnderAncestor("packages",
            new Dictionary<string, string> { ["src.cs"] = TwoTypes });
        // OLD behavior: "/packages/" matched DefaultExcludes against the absolute path, excluding EVERY
        // file -> analyzed 0, exit 0, and any --fail-on trivially passed.
        Assert.Equal(1, r.Meta.FilesAnalyzed);
        Assert.Equal(2, r.Summary.Types);
    }

    [Fact]
    public void InRepoTestsSubdirIsStillTestContext() // regression guard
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
    public void InRepoBinDirIsStillExcluded() // regression guard
    {
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["bin/Generated.cs"] = "namespace App; public class Gen { public void M() { } }",
            ["src/Keep.cs"] = "namespace App; public class Keep { public void M() { } }",
        });
        Assert.Contains(r.Types, t => t.Name == "Keep");
        Assert.DoesNotContain(r.Types, t => t.Name == "Gen");
    }

    // ---- complex TEST-context methods must not occupy slots in the bounded max(50,top)
    // flagged heap. ForMethod returns null for test code, so an admitted test method yields no
    // diagnosis but can still evict a real production finding before BuildDiagnoses runs. ShouldFlag
    // now gates on !IsTestContext, so a repo whose worst-50 candidates are all test code still
    // surfaces the lone production offender. ----

    // A tests/-pathed *Tests class holding `count` genuinely complex methods (cyclomatic ~31 each,
    // High band) - every one is test-context, so ForMethod would return null for all of them. Under
    // the OLD ShouldFlag they still flood (and dominate) the 50-slot flagged heap.
    private static string ComplexTestFlood(int count)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace App;");
        sb.AppendLine("public class FloodTests {");
        for (var i = 0; i < count; i++)
        {
            sb.AppendLine($"  public int Classify{i}(int n) {{");
            for (var j = 0; j < 30; j++)
                sb.AppendLine($"    if (n == {j}) return {j};");
            sb.AppendLine("    return -1;");
            sb.AppendLine("  }");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    [Fact]
    public void TestMethodFloodDoesNotEvictProductionFinding()
    {
        // 80 complex test methods (> max(50, top=50)) each admitted at High band under the OLD
        // ShouldFlag, plus one clean PRODUCTION method whose only smell is 8 parameters - it is
        // admitted only at Low band (ParameterBand), so it sorts smallest and is the first evicted.
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["tests/FloodTests.cs"] = ComplexTestFlood(80),
            ["src/Api.cs"] = "namespace App; public class Api { " +
                "public void Configure(int a, int b, int c, int d, int e, int f, int g, int h) { } }",
        });

        // The production long-parameter-list finding must survive. OLD behavior: the 80 High-band test
        // methods filled the 50-slot heap and evicted the Low-band production method before diagnosis,
        // leaving it absent (and the test methods themselves produce zero diagnoses via ForMethod).
        Assert.Contains(r.Diagnoses,
            d => d.Kind == "long-parameter-list" && d.Subject.Contains("Api.Configure"));
        // And no test-context method leaks a diagnosis (they never had one; now they never take a slot).
        Assert.DoesNotContain(r.Diagnoses, d => d.Subject.Contains("FloodTests"));
    }

    // ---- LCOM4 must union method->method edges that run through a GENERIC private helper.
    // First and Second share no field; their only connection is the generic Helper<T>. A call to
    // Helper(a) surfaces as the *constructed* Helper<int>, which the OLD code recorded verbatim while the
    // method index is keyed by the *original definition* Helper<T> - so the edge was dropped and LCOM4
    // read 3 (three singleton components). Normalizing callees to OriginalDefinition unions them -> 1. ----
    private const string GenericHelperCohesion = """
        namespace N;
        public class Registry
        {
            private T Helper<T>(T x) => x;
            public int First(int a) => Helper(a);
            public string Second(string b) => Helper(b);
        }
        """;

    [Fact]
    public void Lcom4UnionsMethodsThroughGenericHelper()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = GenericHelperCohesion });
        // Golden: 1 (cohesive). OLD (constructed-vs-original mismatch) produced 3 - a spurious
        // low-cohesion signal on a genuinely cohesive generic class.
        Assert.Equal(1, TypeNamed(r, "Registry").Lcom4);
    }

    // ---- a nested type's references and SLOC must NOT inflate the enclosing type. Outer
    // touches only Widget; Inner touches only Gadget. The OLD DescendantNodes walk pulled Inner's body
    // into Outer, so Outer's InRepoCoupling read 2 (Widget + Gadget) and Outer's SLOC double-counted
    // Inner's lines. Pruning descent at nested type declarations (and subtracting nested spans from SLOC)
    // scopes each type to its direct members, matching CollectLcom/Rollup and Visual Studio. ----
    private const string NestedTypeCoupling = """
        namespace N;
        public class Outer
        {
            public Widget MakeWidget() => new Widget();
            public class Inner
            {
                public Gadget MakeGadget() => new Gadget();
            }
        }
        public class Widget { }
        public class Gadget { }
        """;

    [Fact]
    public void NestedTypeDoesNotInflateEnclosingCoupling()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = NestedTypeCoupling });
        var outer = TypeNamed(r, "Outer");
        var inner = TypeNamed(r, "Inner");
        // Golden: Outer -> {Widget} only (1); OLD counted {Widget, Gadget} = 2 by absorbing Inner's body.
        Assert.Equal(1, outer.InRepoCoupling);
        Assert.Equal(1, inner.InRepoCoupling); // Inner -> {Gadget}
    }

    [Fact]
    public void NestedTypeSlocIsNotDoubleCounted()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = NestedTypeCoupling });
        var outer = TypeNamed(r, "Outer");
        var inner = TypeNamed(r, "Inner");
        // Inner's own SLOC: "public class Inner" + the MakeGadget line = 2 (braces excluded).
        Assert.Equal(2, inner.Sloc);
        // Outer's SLOC is its OWN lines only: "public class Outer" + the MakeWidget line = 2. The OLD
        // code counted 4 (the two Inner lines again). Outer must exclude the nested span.
        Assert.Equal(2, outer.Sloc);
    }

    // ---- decision: REGISTER in-repo enum/delegate declarations into the repo boundary.
    // Rationale: ClassCoupling already counts a repo enum/delegate (they pass the SpecialType.None
    // filter), but InRepoCoupling - "the actionable one" per ARCHITECTURE.md - and namespace Ca/Ce/typeCount
    // omitted them because ProcessTypes only visited TypeDeclarationSyntax. That asymmetry silently
    // dropped real in-repo dependencies. We now register a lightweight TypeData (identity/namespace/kind/
    // SLOC only; LCOM4/DIT stay 0 - meaningless for these kinds) so the coupling and namespace graphs see
    // them. Alternative (documenting the exclusion) was rejected: the boundary side-effect is a real,
    // undocumented undercount, not an intended design. ----
    private const string EnumAndDelegateReference = """
        namespace N;
        public enum Color { Red, Green, Blue }
        public delegate void Notify(int code);
        public class Painter
        {
            public Color Favorite() => Color.Red;
            public void Register(Notify n) { }
        }
        """;

    [Fact]
    public void InRepoEnumAndDelegateCountTowardCoupling()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = EnumAndDelegateReference });
        var painter = TypeNamed(r, "Painter");
        // Golden: Painter -> {Color, Notify} in-repo (2). OLD read 0 (neither entered inRepo), while
        // ClassCoupling still saw them - the exact asymmetry this test pins.
        Assert.Equal(2, painter.InRepoCoupling);
        Assert.True(painter.ClassCoupling >= 2);
        // Enum and delegate are now first-class members of the boundary.
        Assert.Contains(r.Types, t => t.Name == "Color" && t.Kind == "enum");
        Assert.Contains(r.Types, t => t.Name == "Notify" && t.Kind == "delegate");
    }

    [Fact]
    public void NamespaceTypeCountIncludesEnumAndDelegate()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = EnumAndDelegateReference });
        var n = r.Namespaces.First(x => x.Name == "N");
        // Golden: 3 (Painter + Color + Notify). OLD undercounted at 1 (Painter only).
        Assert.Equal(3, n.TypeCount);
    }

    // nested-block namespaces. The method side must join every enclosing namespace segment
    // (outermost-first) so it agrees with the semantic type side; FirstOrDefault recorded only "B".
    private const string NestedBlockNamespace = """
        namespace A
        {
            namespace B
            {
                public class C
                {
                    public void M() { }
                }
            }
        }
        """;

    [Fact]
    public void NestedBlockNamespaceMethodMatchesType()
    {
        var seen = new List<MethodMetric>();
        var gate = new object();
        var r = TestSupport.Analyze(
            new Dictionary<string, string> { ["src.cs"] = NestedBlockNamespace },
            sink: m => { lock (gate) seen.Add(m); });

        var method = seen.Single(m => m.Name == "M");
        var type = r.Types.Single(t => t.Name == "C");
        // OLD: method.Namespace == "B" (only the innermost segment) while the type yielded "A.B".
        Assert.Equal("A.B", method.Namespace);
        Assert.Equal(type.Namespace, method.Namespace);
    }

    // one unreadable subdirectory must not abort the whole run. With IgnoreInaccessible=false
    // (the old SearchOption overload) EnumerateFiles threw UnauthorizedAccessException mid-iteration and
    // killed the run; the fix skips the inaccessible directory and still analyzes the readable files.
    // Unix file-permission path; skipped on Windows and when running as root (root bypasses permissions).
    [Fact]
    public void UnreadableSubdirectoryDoesNotAbortRun()
    {
        if (OperatingSystem.IsWindows()) return;
        if (Environment.IsPrivilegedProcess) return;

        var dir = Path.Combine(Path.GetTempPath(), "cm-inacc-" + Guid.NewGuid().ToString("N"));
        var locked = Path.Combine(dir, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(dir, "keep.cs"),
            "namespace K; public class Keep { public void M() { } }");
        File.WriteAllText(Path.Combine(locked, "hidden.cs"), "class H { void M() { } }");
        File.SetUnixFileMode(locked, UnixFileMode.None); // remove all perms -> traversal would throw
        try
        {
            var r = RepositoryAnalyzer.Analyze(TestSupport.DefaultOptions(dir), null);
            Assert.True(r.Summary.Methods >= 1);
            Assert.Contains(r.Types, t => t.Name == "Keep");
        }
        finally
        {
            File.SetUnixFileMode(locked,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) { Console.Error.WriteLine($"cleanup failed for {dir}: {ex.Message}"); }
        }
    }

    // ---- (regressed enumeration): the fix swapped the SearchOption overload for an
    // EnumerationOptions whose constructor defaults AttributesToSkip = Hidden|System. On Unix a
    // dot-prefixed directory is Hidden, so `.cs` under any dot-dir silently vanished from analysis
    // (empirically `types 2` became `types 1`). Setting AttributesToSkip = 0 restores the old glob's
    // reach; genuine build/vcs dirs are still dropped by IsExcluded, not by the OS hidden bit. ----
    [Fact]
    public void SourceUnderHiddenDotDirectoryIsStillAnalyzed() // regression
    {
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            [".gen/Hidden.cs"] = "namespace App; public class Hidden { public void M() { } }",
            ["src/Plain.cs"] = "namespace App; public class Plain { public void M() { } }",
            // Genuine build/vcs dirs must STILL be dropped by IsExcluded even though `.git` is itself a
            // dot-dir now visible to the enumerator (AttributesToSkip=0 no longer hides it).
            ["bin/Built.cs"] = "namespace App; public class Built { public void M() { } }",
            ["obj/Obj.cs"] = "namespace App; public class Obj { public void M() { } }",
            [".git/Git.cs"] = "namespace App; public class Git { public void M() { } }",
        });
        // OLD (AttributesToSkip default = Hidden|System): the `.gen` dot-dir was hidden-skipped, so
        // Hidden vanished and only Plain survived (types == 1).
        Assert.Contains(r.Types, t => t.Name == "Hidden");
        Assert.Contains(r.Types, t => t.Name == "Plain");
        Assert.DoesNotContain(r.Types, t => t.Name == "Built");
        Assert.DoesNotContain(r.Types, t => t.Name == "Obj");
        Assert.DoesNotContain(r.Types, t => t.Name == "Git");
    }

    // ---- (end-to-end): a clean-metric method with a long parameter list must reach
    // report.Diagnoses. Diagnostics.ShouldFlag admits it (params >= 7) and ForMethod labels it. ----
    [Fact]
    public void CleanEightParamMethodIsDiagnosedLongParameterList()
    {
        var src = "namespace App; public class Svc { "
            + "public int Wide(int a, int b, int c, int d, int e, int f, int g, int h) => a; }";
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = src });
        Assert.Contains(r.Diagnoses,
            d => d.Kind == "long-parameter-list" && d.Subject.Contains("Wide"));
    }

    // ---- (eviction pin): the bounded _flagged heap ranks by FlaggedBand. On the OLD
    // key that band was Diagnostics.MethodSeverity alone, so a clean-metric param-heavy method scored
    // band None (0) and near-zero magnitude - evicted before BuildDiagnoses whenever the heap overflows
    // (cap = max(50, top)). Folding the parameter-implied band into the ranking key lifts a >=10-param
    // method to Medium, so it out-ranks the flood of merely-Low param-heavy methods and survives.
    // The 61 methods live in ONE file (one syntax tree -> one thread-local heap) so the overflow is
    // deterministic regardless of --max-degree. On the OLD key all 61 tie at band 0 / magnitude 1 and
    // the highest-line entry (the 10-param, placed last) is evicted first -> its finding disappears. ----
    [Fact]
    public void ParamHeavyFindingSurvivesHeapEviction() // (eviction)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace App; public class Flood {");
        // 60 clean 7-param methods: each is a long-parameter-list finding (band Low after the fix),
        // and well over the heap cap of 50 so the heap must evict.
        for (var i = 0; i < 60; i++)
            sb.AppendLine($"  public int M{i}(int a, int b, int c, int d, int e, int f, int g) => a;");
        // One clean 10-param method, LAST (highest line): band None on the old key, band Medium on the
        // fixed key. It is the finding whose survival distinguishes the two ranking keys.
        sb.AppendLine("  public int Wide10(int a, int b, int c, int d, int e, int f, int g, int h, int i, int j) => a;");
        sb.AppendLine("}");

        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = sb.ToString() });

        // OLD ranking key: Wide10 (band 0, magnitude 1, highest line) is evicted first -> no diagnosis
        // carrying "10 parameters". NEW key: Wide10 (band Medium) out-ranks every Low param method and
        // is retained.
        Assert.Contains(r.Diagnoses,
            d => d.Kind == "long-parameter-list" && d.Detail.Contains("10 parameters"));
    }

    // ---- test-namespace referrers must NOT inflate a production namespace's afferent
    // coupling (Ca). On the OLD code both the production and the test consumer count -> Ca 2; after the
    // fix Ca is production-only fan-in -> Ca 1. ----
    [Fact]
    public void ProductionAfferentCouplingExcludesTestReferrers()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["src/widget.cs"] = "namespace Prod; public class Widget { public int Value() => 1; }",
            ["src/consumer.cs"] =
                "namespace ConsumerNs; public class Consumer { public Prod.Widget Use() => new Prod.Widget(); }",
            // Test referrer: test namespace AND under tests/ AND *Tests type name.
            ["tests/widget_tests.cs"] =
                "namespace Prod.Tests; public class WidgetTests { public Prod.Widget Make() => new Prod.Widget(); }",
        });

        var prod = r.Namespaces.First(n => n.Name == "Prod");
        Assert.Equal(1, prod.AfferentCoupling); // only ConsumerNs.Consumer; the test referrer is excluded
    }

    // ---- an all-options/DTO/enum/validator namespace is marked ConcreteDataOnly (exempt
    // from the zone-of-pain diagnosis); a logic namespace is not. ----
    [Fact]
    public void ConcreteDataOnlyFlagsOptionsBagButNotLogicNamespace()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["opts.cs"] = """
                namespace App.Configuration;
                public class OciOptions { public string Url { get; set; } = ""; }
                public class OciUpstreamRegistryOptions { public string Name { get; set; } = ""; }
                public enum OciAuthType { None, Basic }
                public class OciOptionsValidator { public bool Validate(OciOptions o) => o is not null; }
                """,
            ["svc.cs"] = """
                namespace App.Services;
                public class RegistryService { public int Work() => 1; public int More() => 2; }
                """,
        });

        Assert.True(r.Namespaces.First(n => n.Name == "App.Configuration").ConcreteDataOnly);
        Assert.False(r.Namespaces.First(n => n.Name == "App.Services").ConcreteDataOnly);
    }

    // ---- InterfaceCount pins the number of DIRECTLY-declared interfaces (this type's own base
    // list), NOT the transitive AllInterfaces. IB extends IA, so a class listing `IB, IC` directly
    // declares 2 interfaces even though it transitively implements 3 (IB + IA + IC). ----
    private const string InterfaceAdapter = """
        namespace N;
        public interface IA { void A(int x); }
        public interface IB : IA { void B(int x); }
        public interface IC { void C(int x); }
        public class Adapter : IB, IC
        {
            public void A(int x) { }
            public void B(int x) { }
            public void C(int x) { }
        }
        """;

    [Fact]
    public void InterfaceCountIsDirectlyDeclaredNotTransitive()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = InterfaceAdapter });
        // Adapter's base list is {IB, IC} = 2. The transitive set (AllInterfaces) would be 3 (IB+IA+IC);
        // counting that would over-state the adapter shape, so the directly-declared count is pinned.
        Assert.Equal(2, TypeNamed(r, "Adapter").InterfaceCount);
    }

    // ---- a many-interface framework adapter with by-construction-high LCOM4 must NOT be
    // flagged low-cohesion, while the SAME shape with few interfaces still IS. Models the ASP.NET Identity
    // `AppUserStore` FP: ~20 interface-mandated one-liners that each operate on the `user` parameter
    // (not instance state) form 20 singleton LCOM4 components. On the OLD code (no InterfaceCount gate)
    // BOTH classes were flagged low-cohesion; the fix exempts only the >= 4-interface adapter. ----
    private static string DisjointMethodClass(string className, string baseList)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace N;");
        sb.AppendLine("public interface I1 { int P1(int x); }");
        sb.AppendLine("public interface I2 { int P2(int x); }");
        sb.AppendLine("public interface I3 { int P3(int x); }");
        sb.AppendLine("public interface I4 { int P4(int x); }");
        sb.AppendLine($"public class {className}{baseList}");
        sb.AppendLine("{");
        sb.AppendLine("  private int _f;                 // instance state so FieldCount >= 1");
        sb.AppendLine("  public int Seed() => _f;         // the one method that touches the field");
        // The interface-mandated members: each operates ONLY on its parameter -> its own LCOM4 component.
        sb.AppendLine("  public int P1(int x) => x + 1;");
        sb.AppendLine("  public int P2(int x) => x + 2;");
        sb.AppendLine("  public int P3(int x) => x + 3;");
        sb.AppendLine("  public int P4(int x) => x + 4;");
        // Further parameter-only one-liners to push LCOM4 well past the >= 8 band and WMC past 20.
        for (var i = 0; i < 18; i++)
            sb.AppendLine($"  public int M{i}(int a) => a + {i};");
        sb.AppendLine("}");
        return sb.ToString();
    }

    // ---- regression: FieldCount must count C# 12 primary-constructor parameters as instance
    // state. added a `FieldCount >= 1` guard to the god-class rule to exclude stateless static classes,
    // but FieldCount counted only explicit IFieldSymbol members - a DI-injection primary ctor
    // (`class Handler(IDep dep, ...)`) captures its deps as synthesized fields that read as FieldCount 0,
    // so real DI-handler classes written with primary constructors were wrongly dropped. ----
    [Fact]
    public void FieldCountCountsPrimaryConstructorParameters() // regression
    {
        const string src = """
            namespace N;
            public interface IA { }
            public interface IB { }
            // DI-injection primary ctor: two injected deps captured as instance state.
            public class Handler(IA a, IB b)
            {
                public void Use() { var _ = a; var __ = b; }
            }
            // Primary ctor PLUS an explicit field: both count additively (2 params + 1 field = 3).
            public class Mixed(IA a, IB b)
            {
                private int _f;
                public int Use() { _f++; var _ = a; var __ = b; return _f; }
            }
            // Genuine stateless utility: static class, only static members, no primary ctor -> 0.
            public static class Utility
            {
                public static int Add(int x, int y) => x + y;
            }
            // Positional record: primary-ctor params are PUBLIC properties (public API), not injected
            // private state, and records are not god-class candidates -> deliberately NOT counted.
            public record Point(int X, int Y);
            """;
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = src });
        // Pre-fix code counted explicit IFieldSymbol members only -> Handler was 0. Fixed: 2 injected deps.
        Assert.Equal(2, TypeNamed(r, "Handler").FieldCount);
        Assert.Equal(3, TypeNamed(r, "Mixed").FieldCount);   // 2 primary-ctor params + 1 explicit field
        Assert.Equal(0, TypeNamed(r, "Utility").FieldCount); // stateless static utility stays 0
        Assert.Equal(0, TypeNamed(r, "Point").FieldCount);   // positional record params excluded by design
    }

    // Builds a TarballHandler-shape type over `2*methods` injected in-repo interfaces. Each method
    // touches TWO distinct deps (so in-repo coupling reaches 2*methods) with two branches (cyclomatic 3 ->
    // WMC = 3*methods) and shares no state with any other method (so LCOM4 = methods). `useStaticClass`
    // renders the SAME coupling/cohesion/size shape as a stateless static utility (no primary ctor, no
    // fields, static members) - the genuinely-excluded shape (ServiceRegistration).
    private static string GodClassShape(string name, int methods, bool useStaticClass)
    {
        int deps = methods * 2;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace N;");
        for (var i = 0; i < deps; i++)
            sb.AppendLine($"public interface I{i} {{ int Do(int a); }}");
        if (useStaticClass)
        {
            sb.AppendLine($"public static class {name}");
            sb.AppendLine("{");
            for (var m = 0; m < methods; m++)
                // Static: two distinct in-repo deps referenced via parameter types (count toward coupling).
                sb.AppendLine($"  public static int M{m}(I{m} da, I{m + methods} db, int a) {{ if (a > 0) a++; if (a > 1) a--; return da.Do(a) + db.Do(a); }}");
        }
        else
        {
            var ps = string.Join(", ", Enumerable.Range(0, deps).Select(i => $"I{i} d{i}"));
            sb.AppendLine($"public sealed class {name}({ps})");
            sb.AppendLine("{");
            for (var m = 0; m < methods; m++)
                // Instance methods each touch TWO different injected deps and share no member -> disjoint LCOM4.
                sb.AppendLine($"  public int M{m}(int a) {{ if (a > 0) a++; if (a > 1) a--; return d{m}.Do(a) + d{m + methods}.Do(a); }}");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    [Fact]
    public void GodClassFlaggedForPrimaryConstructorHandlerEndToEnd() // regression
    {
        // TarballHandler shape: primary-ctor DI (16 injected deps -> coupling >= 15), 10 disjoint
        // two-branch methods (MethodCount 10 >= 8, WMC 30 >= 20, LCOM4 10 >= 3). On the PRE-FIX code this
        // read FieldCount 0 and the guard wrongly excluded it; now it is flagged god-class again.
        var handler = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["h.cs"] = GodClassShape("TarballHandler", methods: 10, useStaticClass: false),
        });
        var h = TypeNamed(handler, "TarballHandler");
        Assert.True(h.FieldCount >= 1, $"precondition: primary-ctor deps count as state, was {h.FieldCount}");
        Assert.True(h.InRepoCoupling >= 15, $"precondition: coupling, was {h.InRepoCoupling}");
        Assert.True(h.Lcom4 >= 3, $"precondition: LCOM4, was {h.Lcom4}");
        Assert.True(h.MethodCount >= 8, $"precondition: methods, was {h.MethodCount}");
        Assert.True(h.WeightedMethods >= 20, $"precondition: WMC, was {h.WeightedMethods}");
        Assert.Contains(handler.Diagnoses, d => d.Kind == "god-class" && d.Subject == "TarballHandler");

        // Same coupling/cohesion/size shape but a genuine stateless static utility (FieldCount 0) is NOT
        // a god class - LCOM4/coupling are meaningless for stateless code (ServiceRegistration).
        var util = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["u.cs"] = GodClassShape("ServiceRegistration", methods: 10, useStaticClass: true),
        });
        var u = TypeNamed(util, "ServiceRegistration");
        Assert.Equal(0, u.FieldCount);
        Assert.True(u.InRepoCoupling >= 15, $"precondition: coupling, was {u.InRepoCoupling}");
        Assert.DoesNotContain(util.Diagnoses, d => d.Kind == "god-class" && d.Subject == "ServiceRegistration");
    }

    [Fact]
    public void TypeDiagnosisCarriesFileLineLocation() // regression: type diagnoses now carry file:line
    {
        // Type-level diagnoses used to locate to the bare file name; the analyzer now records the type's
        // declaration line so the row is jump-to-able like the method rows. Fails on old code (no :line).
        var r = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["h.cs"] = GodClassShape("TarballHandler", methods: 10, useStaticClass: false),
        });
        var god = r.Diagnoses.Single(d => d.Kind == "god-class" && d.Subject == "TarballHandler");
        Assert.Matches(@"^h\.cs:\d+$", god.Location);
        Assert.True(TypeNamed(r, "TarballHandler").StartLine > 0);
    }

    [Fact]
    public void LowCohesionExemptsManyInterfaceAdapterEndToEnd()
    {
        // Adapter directly implements 4 interfaces -> exempt despite LCOM4 well above the band.
        var adapter = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["store.cs"] = DisjointMethodClass("UserStore", " : I1, I2, I3, I4"),
        });
        var store = TypeNamed(adapter, "UserStore");
        Assert.Equal(4, store.InterfaceCount);
        Assert.True(store.Lcom4 >= 8, $"precondition: LCOM4 should be high, was {store.Lcom4}");
        // OLD code (no InterfaceCount gate) flagged this. Fixed: exempted.
        Assert.DoesNotContain(adapter.Diagnoses, d => d.Kind == "low-cohesion" && d.Subject == "UserStore");

        // The SAME disjoint-method shape with no interfaces is a genuine low-cohesion smell -> still fires.
        var plain = TestSupport.Analyze(new Dictionary<string, string>
        {
            ["init.cs"] = DisjointMethodClass("SchemaInitializer", ""),
        });
        var init = TypeNamed(plain, "SchemaInitializer");
        Assert.Equal(0, init.InterfaceCount);
        Assert.Contains(plain.Diagnoses, d => d.Kind == "low-cohesion" && d.Subject == "SchemaInitializer");
    }

    // ---- (partial-type primary-ctor FieldCount): both partial declarations of one type
    // in ONE file are processed by the SAME thread, so PopulateDeclFacts runs twice on the same TypeData.
    // The pre-fix `data.FieldCount = fieldCount` was last-write-wins: with the primary-ctor partial declared
    // FIRST, the second (plain) partial clobbered the count back to 0, re-opening the false negative for
    // partial primary-ctor classes. Fixed with Math.Max. Fails on pre-fix code (reports 0). ----
    [Fact]
    public void PartialClassPrimaryConstructorFieldCountSurvivesSameThreadDeclarations()
    {
        const string src = """
            namespace N;
            public interface IDep { }
            // The partial carrying the primary ctor is declared FIRST...
            public partial class Split(IDep a, IDep b)
            {
                public void UseA() { var _ = a; }
            }
            // ... and this plain partial is processed second on the same thread; pre-fix it overwrote to 0.
            public partial class Split
            {
                public void UseB() { var _ = b; }
            }
            """;
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["split.cs"] = src });
        Assert.Equal(2, TypeNamed(r, "Split").FieldCount); // pre-fix: 0 (second partial clobbered the count)
    }

    // ---- (const/static fields are not instance state): FieldCount must count only
    // instance, non-const/non-static fields (plus primary-ctor params). A `private const int` creates no
    // shared state between instance methods, so counting it defeated the `FieldCount >= 1` stateless guard -
    // `StartupExtensions` (an `internal static class` whose only fields are 4 `private const int`) stayed
    // flagged god-class. Fails on pre-fix code (FieldCount 4 -> flagged). ----
    [Fact]
    public void ConstAndStaticFieldsDoNotCountTowardFieldCount()
    {
        const string src = """
            namespace N;
            internal static class StartupExtensions
            {
                private const int A = 1;
                private const int B = 2;
                private static int _cache = 0;
                public static int Sum() => A + B + _cache;
            }
            public class Stateful
            {
                private const int K = 3;      // const: not counted
                private readonly int _dep;    // instance: counted
                public Stateful(int d) { _dep = d; }
                public int Use() => _dep + K;
            }
            """;
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = src });
        Assert.Equal(0, TypeNamed(r, "StartupExtensions").FieldCount); // pre-fix: 3 (2 const + 1 static)
        Assert.Equal(1, TypeNamed(r, "Stateful").FieldCount);              // only the instance field
    }

    [Fact]
    public void StaticClassWithConstFieldsNotFlaggedGodClassEndToEnd()
    {
        // StartupExtensions category: an internal static class whose only fields are `private const int`,
        // wearing the full god-class coupling/size shape. Pre-fix, FieldCount counted the const fields (>= 1),
        // so the stateless guard passed and it was flagged god-class. Fixed: const/static don't count -> 0.
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace N;");
        for (var i = 0; i < 20; i++) sb.AppendLine($"public interface I{i} {{ int Do(int a); }}");
        sb.AppendLine("internal static class StartupExtensions");
        sb.AppendLine("{");
        sb.AppendLine("  private const int Retry = 3;");
        sb.AppendLine("  private const int Timeout = 30;");
        sb.AppendLine("  private const int Max = 100;");
        sb.AppendLine("  private const int Min = 1;");
        for (var m = 0; m < 10; m++)
            sb.AppendLine($"  public static int M{m}(I{m} da, I{m + 10} db, int a) {{ if (a > 0) a++; if (a > 1) a--; return da.Do(a) + db.Do(a); }}");
        sb.AppendLine("}");
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["s.cs"] = sb.ToString() });
        var t = TypeNamed(r, "StartupExtensions");
        Assert.Equal(0, t.FieldCount); // pre-fix: 4 (const fields counted -> guard defeated)
        Assert.True(t.InRepoCoupling >= 15, $"precondition: coupling, was {t.InRepoCoupling}");
        Assert.DoesNotContain(r.Diagnoses, d => d.Kind == "god-class" && d.Subject == "StartupExtensions");
    }

    // ---- (error-type base +1): under the reference-free compilation Roslyn binds the
    // FIRST unresolved base-list entry as the base CLASS (error-type BaseType), NOT an interface - so a class
    // implementing N unresolved external interfaces reports sym.Interfaces.Length == N-1. The +1 error-type-
    // base correction restores the true count. Fails on pre-fix code (reports N-1). ----
    [Fact]
    public void InterfaceCountIncludesErrorTypeBaseForUnresolvedExternalInterfaces()
    {
        // Six UNRESOLVED store interfaces (none defined in source): sym.Interfaces == 5, +1 error-type base = 6.
        const string sixStore = """
            namespace N;
            public class AppUserStore
                : IUserStore, IUserPasswordStore, IUserEmailStore,
                  IUserTwoFactorStore, IUserAuthenticatorKeyStore, IUserSecurityStampStore
            {
                private int _f;
                public int Seed() => _f;
            }
            """;
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["store.cs"] = sixStore });
        Assert.Equal(6, TypeNamed(r, "AppUserStore").InterfaceCount); // pre-fix: 5
    }

    [Fact]
    public void LowCohesionExemptsFourExternalInterfaceAdapterEndToEnd()
    {
        // Four UNRESOLVED external interfaces -> sym.Interfaces 3 + error-type base 1 = InterfaceCount 4,
        // hitting InterfaceAdapterFloor. Pre-fix this read 3 (below the floor) and was wrongly flagged
        // low-cohesion despite being a mandated multi-contract adapter. Fixed: exempted.
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace N;");
        sb.AppendLine("public class ExternalAdapter : IExtA, IExtB, IExtC, IExtD");
        sb.AppendLine("{");
        sb.AppendLine("  private int _f;                  // instance state so FieldCount >= 1");
        sb.AppendLine("  public int Seed() => _f;");
        for (var i = 0; i < 22; i++) sb.AppendLine($"  public int M{i}(int a) => a + {i};");
        sb.AppendLine("}");
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["a.cs"] = sb.ToString() });
        var t = TypeNamed(r, "ExternalAdapter");
        Assert.Equal(4, t.InterfaceCount); // pre-fix: 3 (error-type base bound as class, not counted)
        Assert.True(t.Lcom4 >= 8, $"precondition: LCOM4 should be high, was {t.Lcom4}");
        Assert.DoesNotContain(r.Diagnoses, d => d.Kind == "low-cohesion" && d.Subject == "ExternalAdapter");
    }

    // ---- LCOM4 counts inherited state as shared state ----

    private const string InheritedMembers = """
        namespace N;
        public class Base
        {
            protected int State;
            protected int Limit { get; set; }
            protected static int Shared;
            protected int Send(int x) => x;
        }
        public class UsesField : Base
        {
            public int Read() => State;
            public void Write() { State = 1; }
            public int Unrelated() => 3;
        }
        public class UsesProperty : Base
        {
            public int Read() => Limit;
            public void Write() { Limit = 1; }
        }
        public class UsesStaticOrMethod : Base
        {
            public int A() => Shared;
            public int B() => Shared;
            public int C(int x) => Send(x);
            public int D(int x) => Send(x);
        }
        """;
    [Fact]
    public void Lcom4UnionsMethodsThroughInheritedField()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = InheritedMembers });
        // Read & Write share the inherited State (before: each was its own component, LCOM4 3);
        // Unrelated touches nothing => 2.
        Assert.Equal(2, TypeNamed(r, "UsesField").Lcom4);
    }

    [Fact]
    public void Lcom4UnionsMethodsThroughInheritedProperty()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = InheritedMembers });
        Assert.Equal(1, TypeNamed(r, "UsesProperty").Lcom4); // before: 2
    }

    [Fact]
    public void Lcom4IgnoresInheritedStaticsAndInheritedMethods()
    {
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = InheritedMembers });
        // A static is not instance state, and calling the same base-class helper does not make two
        // methods belong together - all four stay separate.
        Assert.Equal(4, TypeNamed(r, "UsesStaticOrMethod").Lcom4);
    }

    [Fact]
    public void Lcom4UnionsMethodsThroughPrimaryConstructorParameter()
    {
        const string source = """
            namespace N;
            public class Handler(int dependency)
            {
                public int A() => dependency;
                public int B() => dependency + 1;
                public int Unrelated() => 3;
            }
            """;
        var r = TestSupport.Analyze(new Dictionary<string, string> { ["src.cs"] = source });
        // A & B share the captured primary-constructor parameter, as they would a field holding it
        // (before: 3 - the parameter is counted as a field but was not a shared member).
        Assert.Equal(2, TypeNamed(r, "Handler").Lcom4);
    }
}
