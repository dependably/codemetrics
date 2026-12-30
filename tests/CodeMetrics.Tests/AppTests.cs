using System.Text.Json;
using Xunit;

namespace CodeMetrics.Tests;

/// <summary>
/// End-to-end tests that drive <see cref="App.Run"/>, exercising the CLI wiring, the console
/// reporter, and the streaming JSON writer (the previously untested presentation/entry layers).
/// </summary>
[Collection("ConsoleRedirect")]
public class AppTests : IDisposable
{
    private readonly string _dir;

    public AppTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "cm-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) { Console.Error.WriteLine($"cleanup failed for {_dir}: {ex.Message}"); }
        GC.SuppressFinalize(this);
    }

    // A nested method (triggers a deep-nesting diagnosis) plus two coupled types in a namespace
    // (populates the type and namespace tables) - enough to exercise every console section with data.
    private const string RichSource = """
        namespace N;
        public class A
        {
            private int _f;
            public int Get() => _f;
            public void Set(int v) { _f = v; }
            public B Make() => new B();
            public void Deep(int x)
            {
                if (x > 0) { if (x > 1) { if (x > 2) { if (x > 3) { System.Console.WriteLine(x); } } } }
            }
        }
        public class B { public void Hello() { } }
        """;

    private string WriteSrc(string name, string content)
    {
        var full = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        var so = new StringWriter();
        var se = new StringWriter();
        try
        {
            Console.SetOut(so);
            Console.SetError(se);
            int code = App.Run(args);
            return (code, so.ToString(), se.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    // Convention: a missing path is a usage error -> exit 2, usage printed to stderr.
    [Fact]
    public void NoArgsPrintsUsageAndReturns2()
    {
        var (code, _, err) = Run();
        Assert.Equal(2, code);
        Assert.Contains("codemetrics <path>", err);
    }

    // Convention: an unknown flag is a usage error -> exit 2.
    [Fact]
    public void UnknownFlagReturns2()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var (code, _, err) = Run(_dir, "--bogus");
        Assert.Equal(2, code);
        Assert.Contains("unknown option", err);
    }

    // Convention: a bad input path is an operational error -> exit 2.
    [Fact]
    public void MissingPathReturns2()
    {
        var (code, _, err) = Run(Path.Combine(_dir, "does-not-exist"));
        Assert.Equal(2, code);
        Assert.Contains("path not found", err);
    }

    // Convention: --help is a success short-circuit -> exit 0, usage printed to stdout.
    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void HelpReturns0AndPrintsUsage(string flag)
    {
        var (code, outp, _) = Run(flag);
        Assert.Equal(0, code);
        Assert.Contains("codemetrics <path>", outp);
    }

    // Convention: --version is a success short-circuit -> exit 0, prints a version.
    [Fact]
    public void VersionReturns0AndPrintsVersion()
    {
        var (code, outp, _) = Run("--version");
        Assert.Equal(0, code);
        Assert.Contains("codemetrics", outp);
        // A real, non-empty version token follows the tool name (e.g. "codemetrics 0.1.0").
        Assert.Matches(@"codemetrics\s+\S+", outp);
    }

    [Fact]
    public void ConsoleReportRendersEverySection()
    {
        WriteSrc("src.cs", RichSource);
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        Assert.Contains("REPOSITORY SUMMARY", outp);
        Assert.Contains("DIAGNOSES", outp);
        Assert.Contains("Deeply nested method", outp);             // a populated diagnosis row
        Assert.Contains("METHODS BY CYCLOMATIC COMPLEXITY", outp);
        Assert.Contains("METHODS BY COGNITIVE COMPLEXITY", outp);
        Assert.Contains("METHODS BY LOWEST MAINTAINABILITY INDEX", outp);
        Assert.Contains("TYPES BY CLASS COUPLING", outp);
        Assert.Contains("NAMESPACES", outp);
    }

    [Fact]
    public void TruncatedTableShowsFooterWithTotal()
    {
        // RichSource has several methods; capping the table at 1 must surface the hidden remainder
        // rather than silently dropping rows (the SUMMARY still reports the full method count).
        WriteSrc("src.cs", RichSource);
        var (code, outp, _) = Run(_dir, "--top", "1");

        Assert.Equal(0, code);
        Assert.Contains("showing top 1 of", outp);
        Assert.Contains("(use --top N)", outp);
    }

    [Fact]
    public void DiagnosesIncludeLocation()
    {
        WriteSrc("src.cs", RichSource);
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        // The deep-nesting diagnosis row must carry its file:line locus (the JSON has always had it).
        var diag = Section(outp, "DIAGNOSES", "METHODS BY CYCLOMATIC COMPLEXITY");
        Assert.Contains("Deeply nested method", diag);
        Assert.Contains("src.cs:", diag);
    }

    [Fact]
    public void DiagnosesSectionShowsMetricLegend()
    {
        WriteSrc("src.cs", RichSource);
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        // The abbreviations used throughout the report are expanded once, up front, under DIAGNOSES.
        var diag = Section(outp, "DIAGNOSES", "METHODS BY CYCLOMATIC COMPLEXITY");
        Assert.Contains("legend", diag);
        Assert.Contains("WMC", diag);
        Assert.Contains("LCOM4", diag);
        Assert.Contains("A/I/D", diag);
    }

    [Fact]
    public void ReportEndsWithPerSeveritySummary()
    {
        WriteSrc("src.cs", RichSource);
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        // The README promises a closing per-severity summary; RichSource's one moderate diagnosis appears
        // in it (0 high, 1 moderate) across the analyzed types.
        Assert.Contains("SUMMARY", outp);
        Assert.Contains("moderate", outp);
        Assert.Contains("across", outp);
        Assert.Contains("types", outp);
    }

    // Returns the console text between the `start` header and the `end` header (exclusive of end).
    private static string Section(string output, string start, string end)
    {
        var from = output.IndexOf(start, StringComparison.Ordinal);
        var to = output.IndexOf(end, StringComparison.Ordinal);
        Assert.InRange(from, 0, output.Length);
        Assert.InRange(to, from, output.Length);
        return output[from..to];
    }

    [Fact]
    public void NoSemanticPrintsNoneForTypeAndNamespaceTables()
    {
        WriteSrc("empty.cs", "class Empty { }"); // no methods -> method tables also say "none"
        var (code, outp, _) = Run(_dir, "--no-semantic");

        Assert.Equal(0, code);
        Assert.Contains("syntactic only", outp);
        Assert.Contains("none", outp);
    }

    [Fact]
    public void JsonFileIsWrittenAsSharedEnvelope()
    {
        WriteSrc("src.cs", RichSource);
        var jsonPath = Path.Combine(_dir, "out.json");

        var (code, _, err) = Run(_dir, "--json", jsonPath);

        Assert.Equal(0, code);
        Assert.Contains("wrote", err);
        Assert.True(File.Exists(jsonPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = doc.RootElement;

        // Shared envelope: the six uniform top-level keys.
        Assert.Equal("codemetrics", root.GetProperty("tool").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("toolVersion").GetString()));
        Assert.Equal("1.0", root.GetProperty("schemaVersion").GetString());
        Assert.Equal(_dir, root.GetProperty("target").GetString());

        // summary: scanned files, findings == findings.length, bySeverity ladder keys, real exit code.
        var summary = root.GetProperty("summary");
        Assert.True(summary.GetProperty("scanned").GetInt32() >= 1);
        var findings = root.GetProperty("findings");
        Assert.Equal(findings.GetArrayLength(), summary.GetProperty("findings").GetInt32());
        Assert.Equal(0, summary.GetProperty("exitCode").GetInt32());
        var bySev = summary.GetProperty("bySeverity");
        foreach (var key in new[] { "critical", "high", "moderate", "low", "info" })
            Assert.True(bySev.TryGetProperty(key, out _));

        // findings: the interpreted diagnoses mapped to the Finding shape (deep-nesting is present here).
        Assert.True(findings.GetArrayLength() >= 1);
        var nesting = findings.EnumerateArray().Single(f => f.GetProperty("ruleId").GetString() == "deep-nesting");
        Assert.Equal("moderate", nesting.GetProperty("severity").GetString()); // nesting depth 4 -> Medium -> moderate
        Assert.Equal("complexity", nesting.GetProperty("category").GetString());
        Assert.Contains("Deeply nested method", nesting.GetProperty("message").GetString());
        Assert.Equal("src.cs", nesting.GetProperty("location").GetProperty("file").GetString());
        Assert.True(nesting.GetProperty("location").GetProperty("line").GetInt32() > 0);

        // Every finding carries the full key set, suppression pair included, so a consumer never has
        // to branch on whether the key is present.
        foreach (var finding in findings.EnumerateArray())
        {
            foreach (var key in new[] { "severity", "ruleId", "category", "message", "location", "remediation", "suppressed", "suppressedBy" })
            {
                Assert.True(finding.TryGetProperty(key, out _), $"finding is missing \"{key}\"");
            }

            Assert.False(finding.GetProperty("suppressed").GetBoolean());
            Assert.Equal(JsonValueKind.Null, finding.GetProperty("suppressedBy").ValueKind);
        }

        // Raw metric tables are preserved verbatim under extra.metrics.
        var metrics = root.GetProperty("extra").GetProperty("metrics");
        Assert.True(metrics.GetProperty("Methods").GetArrayLength() >= 4);
        Assert.Equal(2, metrics.GetProperty("Types").GetArrayLength());
        Assert.NotEqual(0, metrics.GetProperty("Namespaces").GetArrayLength());
        Assert.Equal("N", metrics.GetProperty("Namespaces")[0].GetProperty("Name").GetString());
        Assert.True(metrics.GetProperty("Summary").GetProperty("Methods").GetInt32() >= 4);
        Assert.Equal(1, root.GetProperty("extra").GetProperty("Meta").GetProperty("SchemaVersion").GetInt32());
    }

    // The envelope's summary.exitCode must equal the real process exit code (1 when a gate is breached).
    [Fact]
    public void JsonSummaryExitCodeMatchesGateBreach()
    {
        WriteSrc("c.cs", "class C { int M(int x) { return x > 0 ? 1 : 2; } }"); // cyclomatic 2
        var jsonPath = Path.Combine(_dir, "out.json");

        var (code, _, _) = Run(_dir, "--json", jsonPath, "--fail-on", "cyclomatic=1");

        Assert.Equal(1, code);
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void JsonToStdoutFormatReturnsZero()
    {
        // The stdout JSON sink writes to the real file descriptor (not the redirected writer), so we
        // only assert the run succeeds - this exercises JsonResultStream.ToStdout / Begin / Finish.
        WriteSrc("src.cs", "class C { void M() { } }");
        var (code, _, _) = Run(_dir, "--format", "json");
        Assert.Equal(0, code);
    }

    // Convention: a breached --fail-on gate is the BLOCK signal -> exit 1 (not 2).
    [Fact]
    public void GateBreachReturns1()
    {
        WriteSrc("c.cs", "class C { int M(int x) { return x > 0 ? 1 : 2; } }"); // cyclomatic 2
        var (code, _, err) = Run(_dir, "--fail-on", "cyclomatic=1");

        Assert.Equal(1, code);
        Assert.Contains("gate:", err);
    }

    // A method nested six deep raises a HIGH-severity deep-nesting diagnosis (Nesting band >= 6 => high),
    // unlike RichSource's four-deep method (moderate). Used to exercise the severity arm of the gate.
    private const string HighSeveritySource = """
        class Big
        {
            void M(int x)
            {
                if (x > 0) { if (x > 1) { if (x > 2) { if (x > 3) { if (x > 4) { if (x > 5) {
                    System.Console.WriteLine(x); } } } } } }
            }
        }
        """;

    // Unified gate (P2b): --fail-on severity=<level> trips (exit 1) when a diagnosis at-or-above the
    // level exists. HighSeveritySource raises a high-severity deep-nesting diagnosis.
    [Fact]
    public void FailOnSeverityHighTripsOnHighDiagnosis()
    {
        WriteSrc("a.cs", HighSeveritySource);
        var (code, _, err) = Run(_dir, "--fail-on", "severity=high");

        Assert.Equal(1, code);
        Assert.Contains("gate:", err);
    }

    // The severity gate passes (exit 0) when no diagnosis reaches the level. RichSource's worst diagnosis
    // is the moderate four-deep nesting, so severity=high stays clean.
    [Fact]
    public void FailOnSeverityHighPassesBelowThreshold()
    {
        WriteSrc("a.cs", RichSource);
        var (code, _, _) = Run(_dir, "--fail-on", "severity=high");

        Assert.Equal(0, code);
    }

    // A trivial class with no findings leaves even severity=info clean (nothing to trip on).
    [Fact]
    public void FailOnSeverityPassesWhenNoFindings()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var (code, _, _) = Run(_dir, "--fail-on", "severity=info");

        Assert.Equal(0, code);
    }

    // The severity arm composes with the metric arm: either tripping yields the BLOCK signal (exit 1).
    [Fact]
    public void FailOnSeverityComposesWithMetricGate()
    {
        WriteSrc("a.cs", HighSeveritySource);
        var (code, _, _) = Run(_dir, "--fail-on", "cyclomatic=99", "--fail-on", "severity=high");

        Assert.Equal(1, code); // cyclomatic gate clean, severity gate trips
    }

    // A bad severity level is a usage error -> exit 2 (the metric form already covers the rest).
    [Fact]
    public void FailOnSeverityBogusLevelReturns2()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var (code, _, _) = Run(_dir, "--fail-on", "severity=bogus");

        Assert.Equal(2, code);
    }

    // A .dependably exception matching the offending file grandfathers a metric violation: the gate
    // that would otherwise trip (exit 1) is suppressed and the run exits 0 with a stderr note.
    [Fact]
    public void ExceptionSuppressesMetricGateBreach()
    {
        WriteSrc("c.cs", "class C { int M(int x) { return x > 0 ? 1 : 2; } }"); // cyclomatic 2
        WriteSrc(".dependably",
            """{ "codemetrics": { "exceptions": [{ "rule": "cyclomatic", "path": "c.cs", "reason": "grandfathered #1" }] } }""");
        var (code, _, err) = Run(_dir, "--fail-on", "cyclomatic=1");

        Assert.Equal(0, code); // suppressed -> no gate breach
        Assert.Contains("suppressed", err);
    }

    // An exception on a different file does NOT suppress: the gate still trips (exit 1), and the
    // now-unused exception is reported on stderr so it does not rot.
    [Fact]
    public void NonMatchingExceptionStillGatesAndReportsUnused()
    {
        WriteSrc("c.cs", "class C { int M(int x) { return x > 0 ? 1 : 2; } }"); // cyclomatic 2
        WriteSrc(".dependably",
            """{ "codemetrics": { "exceptions": [{ "rule": "cyclomatic", "path": "other.cs", "reason": "n/a" }] } }""");
        var (code, _, err) = Run(_dir, "--fail-on", "cyclomatic=1");

        Assert.Equal(1, code); // not suppressed
        Assert.Contains("unused exception", err);
    }

    // The deprecated .dependably-check filename is still read, with a stderr deprecation warning.
    [Fact]
    public void DeprecatedConfigFilenameStillReadWithWarning()
    {
        WriteSrc("c.cs", "class C { int M(int x) { return x > 0 ? 1 : 2; } }"); // cyclomatic 2
        WriteSrc(".dependably-check",
            """{ "codemetrics": { "rules": { "cyclomatic": ["error", { "max": 1 }] } } }""");
        var (code, _, err) = Run(_dir);

        Assert.Equal(1, code); // the rules-map gate (max 1) trips on cyclomatic 2
        Assert.Contains(".dependably-check is deprecated", err);
    }

    // Convention: a malformed config is an operational error -> exit 2.
    [Fact]
    public void MalformedConfigReturns2()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var cfg = WriteSrc("bad.dependably-check", "{ not json ");
        var (code, _, err) = Run(_dir, "--config", cfg);

        Assert.Equal(2, code);
        Assert.Contains("config error", err);
    }

    // Convention: an unexpected operational failure is caught at the top level -> one-line stderr, exit 2
    // (not an uncontrolled crash). Induced by targeting --json at a non-existent directory, which throws
    // when the output stream is opened.
    [Fact]
    public void UnexpectedFailureIsCaughtAndReturns2()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var badJson = Path.Combine(_dir, "no-such-dir", "out.json");
        var (code, _, err) = Run(_dir, "--json", badJson);

        Assert.Equal(2, code);
        Assert.Contains("error:", err);
    }

    [Fact]
    public void SingleFilePathIsAccepted()
    {
        var file = WriteSrc("solo.cs", "class C { void M() { } }");
        var (code, outp, _) = Run(file);

        Assert.Equal(0, code);
        Assert.Contains("REPOSITORY SUMMARY", outp);
    }

    // + atomic rename: after Begin writes the opening JSON to .tmp, aborting
    // (Dispose without Finish) must delete the partial .tmp and leave any pre-existing file at the
    // final path intact. Fails on old code because FileMode.Create truncated the final path immediately.
    [Fact]
    public void JsonSinkAbortDeletesTmpAndPreservesExistingFile()
    {
        var jsonPath = Path.Combine(_dir, "out.json");
        var tmpPath = jsonPath + ".tmp";

        // Pre-populate the final path to simulate a previous good run.
        const string sentinel = """{"was":"here"}""";
        File.WriteAllText(jsonPath, sentinel);

        // Simulate a crash after Begin (no Finish): the abort Dispose must clean up.
        var sink = JsonResultStream.ToFile(jsonPath);
        sink.Begin("0.1.0", "abort-test");
        sink.Dispose(); // abort path

        Assert.False(File.Exists(tmpPath), "partial .tmp must be deleted on abort");
        Assert.Equal(sentinel, File.ReadAllText(jsonPath)); // original file must survive
    }

    // atomic rename happy path: no.tmp left after a successful run; the final file is valid JSON.
    [Fact]
    public void JsonSinkNoTmpAfterSuccessfulFinish()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var jsonPath = Path.Combine(_dir, "out.json");
        var tmpPath = jsonPath + ".tmp";

        var (code, _, _) = Run(_dir, "--json", jsonPath);

        Assert.Equal(0, code);
        Assert.True(File.Exists(jsonPath));
        Assert.False(File.Exists(tmpPath), ".tmp must not persist after a successful run (atomic rename)");
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal("codemetrics", doc.RootElement.GetProperty("tool").GetString());
    }

    // -: Utf8JsonWriter must not leak its pooled buffer. Calling Dispose after
    // Finish is idempotent and must not throw (verifies the _done guard).
    [Fact]
    public void JsonSinkDisposeAfterFinishIsIdempotent()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var jsonPath = Path.Combine(_dir, "idem.json");

        var (code, _, _) = Run(_dir, "--json", jsonPath);

        Assert.Equal(0, code);
        Assert.True(File.Exists(jsonPath)); // normal run succeeded
        // If a second Dispose is triggered (e.g., by a using-block in a library caller) it must be silent.
        // The App.Run path uses Finish (not a using), so we exercise this via the direct API.
        var sink = JsonResultStream.ToFile(jsonPath + ".2");
        sink.Begin("0.1.0", "idempotent-test");
        sink.Dispose();
        sink.Dispose(); // second call must not throw
    }

    // lcom4/coupling thresholds are evaluated only in the semantic tier, so under
    // --no-semantic the gate can never fire. Rather than silently exit 0 on a dirty repo (a gate the
    // operator believes is armed), the combination is rejected as a usage error -> exit 2 (fail loud).
    [Fact]
    public void NoSemanticWithLcom4GateReturns2()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var (code, _, err) = Run(_dir, "--no-semantic", "--fail-on", "lcom4=5");

        Assert.Equal(2, code);
        Assert.Contains("--no-semantic", err);
    }

    [Fact]
    public void NoSemanticWithCouplingGateReturns2()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var (code, _, err) = Run(_dir, "--no-semantic", "--fail-on", "coupling=3");

        Assert.Equal(2, code);
        Assert.Contains("--no-semantic", err);
    }

    // A syntactic-tier gate (cyclomatic) under --no-semantic is genuinely armed -> not rejected, still fires.
    [Fact]
    public void NoSemanticWithSyntacticGateStillFires()
    {
        WriteSrc("c.cs", "class C { int M(int x) { return x > 0 ? 1 : 2; } }"); // cyclomatic 2
        var (code, _, _) = Run(_dir, "--no-semantic", "--fail-on", "cyclomatic=1");

        Assert.Equal(1, code); // gate armed and breached (BLOCK), not a usage error
    }

    // the NAMESPACES table must honor --top like every other section (it previously dumped
    // every row). With three namespaces and --top 1, only one row shows and a truncation footer appears.
    private const string ThreeNamespaces = """
        namespace Alpha { public class A { public void M() { } } }
        namespace Beta  { public class B { public void M() { } } }
        namespace Gamma { public class G { public void M() { } } }
        """;

    [Fact]
    public void NamespaceTableHonorsTop()
    {
        WriteSrc("src.cs", ThreeNamespaces);
        var (code, outp, _) = Run(_dir, "--top", "1");

        Assert.Equal(0, code);
        var section = outp[outp.IndexOf("NAMESPACES", StringComparison.Ordinal)..];
        Assert.Contains("showing top 1 of 3", section);
    }

    // tied type rows must resolve to a deterministic Namespace-then-Name ordinal order rather than
    // nondeterministic dictionary order, so JSON/console diffs are stable in CI. Pins the tie-break
    // contract for the DEPTH OF INHERITANCE table. The three leaves each derive through Base -> Mid, so
    // they tie at DIT 3 (a depth that clears the DEPTH-OF-INHERITANCE flag threshold, so the table renders
    // rather than being suppressed as "no inheritance-depth findings").
    private const string TiedInheritance = """
        namespace N
        {
            public class Base { public void B() { } }
            public class Mid : Base { public void D() { } }
            public class Zebra : Mid { public void M() { } }
            public class Apple : Mid { public void M() { } }
            public class Mango : Mid { public void M() { } }
        }
        """;

    [Fact]
    public void TypeTableTieBreakIsDeterministicOrdinal()
    {
        WriteSrc("src.cs", TiedInheritance);
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        var section = Section(outp, "TYPES BY DEPTH OF INHERITANCE", "NAMESPACES");
        int apple = section.IndexOf("Apple", StringComparison.Ordinal);
        int mango = section.IndexOf("Mango", StringComparison.Ordinal);
        int zebra = section.IndexOf("Zebra", StringComparison.Ordinal);
        Assert.InRange(apple, 0, section.Length);
        Assert.True(apple < mango && mango < zebra, "tied DIT rows must sort Apple < Mango < Zebra (ordinal)");
    }

    // A stateless wiring facade: one method taking `deps` in-repo interface parameters, so its in-repo
    // fan-out (class coupling) is high while its weighted-method work stays tiny - the Hub / high-fan-out
    // shape, and a high-coupling row for the CLASS COUPLING table.
    private static string FacadeSource(int deps)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("namespace N;");
        for (var i = 0; i < deps; i++) sb.AppendLine($"public interface I{i} {{ }}");
        sb.Append("public static class Registry { public static void Wire(");
        sb.Append(string.Join(", ", Enumerable.Range(0, deps).Select(i => $"I{i} a{i}")));
        sb.AppendLine(") { } }");
        return sb.ToString();
    }

    // the type-metric tables now carry the same severity column the METHODS tables do, so
    // the reader can tell whether a coupling number is alarming. Fails on old code: the CLASS COUPLING
    // table had no severity banner. Registry's in-repo coupling of 20 lands in the Medium band -> "moderate".
    [Fact]
    public void TypeTablesCarrySeverityColumn()
    {
        WriteSrc("facade.cs", FacadeSource(20));
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        var section = Section(outp, "TYPES BY CLASS COUPLING", "TYPES BY LACK OF COHESION");
        Assert.Contains("Registry", section);
        Assert.Contains("moderate", section); // in-repo coupling 20 -> Medium band banner
    }

    // the Hub / high fan-out diagnosis names a wide-fan-out facade instead of leaving it
    // implicit (or mislabeling it a god class). Fails on old code: the diagnosis did not exist.
    [Fact]
    public void HubDiagnosisNamesHighFanOutFacade()
    {
        WriteSrc("facade.cs", FacadeSource(20));
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        Assert.Contains("Hub / high fan-out", outp);
        Assert.DoesNotContain("God class", outp); // named as a hub, not mislabeled a god class
    }

    // a worst-offenders table with nothing over its threshold is suppressed to a single max
    // line instead of printing a noisy all-shallow list. RichSource's types derive object (DIT 1), so the
    // DEPTH OF INHERITANCE table collapses. Fails on old code: it printed the full (all-1) DIT table.
    [Fact]
    public void ShallowDepthTableIsSuppressedToMaxLine()
    {
        WriteSrc("src.cs", RichSource);
        var (code, outp, _) = Run(_dir);

        Assert.Equal(0, code);
        var section = Section(outp, "TYPES BY DEPTH OF INHERITANCE", "NAMESPACES");
        Assert.Contains("no inheritance-depth findings", section);
        Assert.DoesNotContain("moderate", section); // no per-row banners: the table body is gone
    }

    // UnauthorizedAccessException from File.OpenRead on a config file must reach the
    // 'config error:' handler (previously escaped to the generic 'error:' outer guard).
    // Tests the Unix file-permission path; skipped when running as root or on Windows.
    [Fact]
    public void UnreadableConfigEmitsConfigErrorAndReturns2()
    {
        if (OperatingSystem.IsWindows()) return;          // chmod approach is Unix-only
        if (Environment.IsPrivilegedProcess) return;      // root bypasses permissions; skip

        WriteSrc("c.cs", "class C { void M() { } }");
        var cfgPath = WriteSrc("locked.dependably-check", "{}");

        // Remove all permissions so File.OpenRead throws UnauthorizedAccessException.
        File.SetUnixFileMode(cfgPath, UnixFileMode.None);
        try
        {
            var (code, _, err) = Run(_dir, "--config", cfgPath);
            Assert.Equal(2, code);
            Assert.Contains("config error", err);
        }
        finally
        {
            // Restore read/write so the temp directory can be deleted in Dispose.
            File.SetUnixFileMode(cfgPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // ---- path argument: a project or solution file stands for its directory ----

    [Theory]
    [InlineData("App.sln")]
    [InlineData("App.slnx")]
    [InlineData("App.csproj")]
    public void ProjectOrSolutionPathAnalyzesItsDirectory(string fileName)
    {
        WriteSrc("src/c.cs", "class C { void M() { } }");
        var project = WriteSrc(fileName, "");

        var (code, outp, _) = Run(project);

        Assert.Equal(0, code);
        // Before: the file was accepted, no source was discovered and the run reported "0 analyzed".
        Assert.Contains("1 analyzed", outp);
    }

    [Fact]
    public void UnsupportedFilePathReturns2()
    {
        var notes = WriteSrc("notes.txt", "not source");

        var (code, _, err) = Run(notes);

        Assert.Equal(2, code);
        Assert.Contains("unsupported path", err);
    }

    [Fact]
    public void BareFileNameInTheCurrentDirectoryIsAnalyzed()
    {
        WriteSrc("c.cs", "class C { void M() { } }");
        var old = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        try
        {
            // "c.cs" has no directory part; resolving paths against it used to fail with
            // "The path is empty" and exit 2.
            var (code, outp, err) = Run("c.cs");

            Assert.Equal("", err);
            Assert.Equal(0, code);
            Assert.Contains("1 analyzed", outp);
        }
        finally
        {
            Directory.SetCurrentDirectory(old);
        }
    }
}
