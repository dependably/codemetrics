using System.Text.Json.Nodes;
using Xunit;

namespace CodeMetrics.Tests;

/// <summary>
/// Replays the vendored cross-language <c>.dependably</c> conformance corpus
/// (conformance/dependably/cases/*.json — see conformance/VENDOR.md for the pinned spec commit)
/// through codemetrics' REAL config entry point, <see cref="CodeMetricsConfig.Load"/>.
/// <para>
/// Driving the loader is the whole point. A suite that reaches past <c>Load</c> into
/// <c>DependablyExceptions.Parse</c> and <c>Matches</c> exercises the primitives and would still
/// pass with a broken loader — discovery, section precedence, merge and warning emission all live
/// above those primitives and would go untested. Each case is materialised into a throwaway repo
/// (with a <c>.git</c> marker so the walk-up stops at the boundary), loaded exactly as the CLI
/// loads it, and asserted against only the <c>expect</c> keys it actually declares.
/// </para>
/// <para>
/// Vocabulary-bound cases (<c>"tool": "$any"</c>) are bound to codemetrics' own names first —
/// see <see cref="ConformanceVocabulary"/> for the seven placeholders and spec §12 for the
/// contract. Cases codemetrics cannot replay are registered by name and reason in
/// <see cref="ConformanceCorpus"/>, never filtered silently.
/// </para>
/// </summary>
public sealed class ConformanceTests : IDisposable
{
    /// <summary>Stand-in row so a registry that has legitimately reached zero entries still has a test.</summary>
    private const string NoCases = "(none)";

    /// <summary>Fallback clock for a case that declares no <c>today</c>; such a case cannot depend on expiry.</summary>
    private static readonly DateOnly DefaultToday = new(2026, 7, 3);

    /// <summary>
    /// The spec §4.2 finding-severity ladder, including the <c>error</c>/<c>warning</c>/<c>warn</c>
    /// aliases every tool MUST accept. Written out here rather than borrowed from
    /// <c>CliArgs.ParseFailOnSeverity</c> so the corpus is asserted against the contract, not against
    /// codemetrics' reading of it.
    /// </summary>
    private static readonly Dictionary<string, Severity> Ladder =
        new Dictionary<string, Severity>(StringComparer.OrdinalIgnoreCase)
        {
            ["critical"] = Severity.Critical,
            ["high"] = Severity.High,
            ["moderate"] = Severity.Medium,
            ["low"] = Severity.Low,
            ["info"] = Severity.None,
            ["error"] = Severity.High,
            ["warning"] = Severity.Medium,
            ["warn"] = Severity.Medium,
        };

    private readonly string _root;

    public ConformanceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "cm-conformance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public static TheoryData<string> ReplayedCases() =>
        NamesWithFallback(ConformanceCorpus.Replayed.Select(c => c.Name));

    public static TheoryData<string> DivergentCases() =>
        NamesWithFallback(ConformanceCorpus.Divergent.Select(c => c.Name));

    public static TheoryData<string> WaivedCases() =>
        NamesWithFallback(ConformanceCorpus.Waived.Keys);

    public static TheoryData<string, string> CapabilitySkippedCases()
    {
        var data = new TheoryData<string, string>();
        if (ConformanceCorpus.CapabilitySkips.Count == 0)
        {
            data.Add(NoCases, NoCases);
            return data;
        }

        foreach (var (caseDef, capability) in ConformanceCorpus.CapabilitySkips)
        {
            data.Add(caseDef.Name, capability);
        }

        return data;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leaked temp directory is not a test failure; the OS reclaims it.
        }
        catch (UnauthorizedAccessException)
        {
            // Same: cleanup is best-effort.
        }
    }

    [Theory]
    [MemberData(nameof(ReplayedCases))]
    public void Conforms_to_the_shared_corpus(string name)
    {
        if (name == NoCases) return;
        Replay(ConformanceCorpus.ByName(name));
    }

    [Theory]
    [MemberData(nameof(DivergentCases))]
    public void Known_divergence_still_fails(string name)
    {
        if (name == NoCases) return;

        var conforms = true;
        try
        {
            Replay(ConformanceCorpus.ByName(name));
        }
        catch (Exception)
        {
            conforms = false;
        }

        Assert.False(
            conforms,
            $"{name} now conforms — delete its ConformanceCorpus.KnownDivergences entry so the case is replayed for real.");
    }

    [Theory]
    [MemberData(nameof(CapabilitySkippedCases))]
    public void Skipped_for_a_capability_codemetrics_lacks(string name, string capability)
    {
        if (name == NoCases) return;

        Assert.Equal(name, ConformanceCorpus.ByName(name).Name);
        Assert.True(
            ConformanceCorpus.SkipReason(capability).Length > 40,
            $"{name} is skipped for \"{capability}\" without a reason a reader can act on.");
    }

    [Theory]
    [MemberData(nameof(WaivedCases))]
    public void Waived_for_a_stated_reason(string name)
    {
        if (name == NoCases) return;

        var waived = ConformanceCorpus.ByName(name);
        Assert.NotEqual(ConformanceVocabulary.Tool, waived.Tool);
        Assert.True(
            ConformanceCorpus.Waived[name].Length > 40,
            $"{name} is waived without a reason a reader can act on.");
    }

    [Theory]
    [MemberData(nameof(DivergentCases))]
    public void Divergence_recorded_for_a_stated_reason(string name)
    {
        if (name == NoCases) return;

        Assert.Equal(name, ConformanceCorpus.ByName(name).Name);
        Assert.True(
            ConformanceCorpus.KnownDivergences[name].Length > 40,
            $"{name} is recorded as a divergence without a reason a reader can act on.");
    }

    [Fact]
    public void Accounts_for_every_vendored_case()
    {
        var accounted = new HashSet<string>(ConformanceCorpus.Replayed.Select(c => c.Name), StringComparer.Ordinal);
        accounted.UnionWith(ConformanceCorpus.Waived.Keys);
        accounted.UnionWith(ConformanceCorpus.KnownDivergences.Keys);
        accounted.UnionWith(ConformanceCorpus.CapabilitySkips.Select(s => s.Case.Name));

        AssertNone(
            ConformanceCorpus.Cases.Select(c => c.Name).Where(n => !accounted.Contains(n)),
            "vendored but neither replayed, waived, skipped for a capability, nor recorded as a divergence");
        Assert.NotEmpty(ConformanceCorpus.Cases);
    }

    [Fact]
    public void Sorts_each_case_into_exactly_one_bucket()
    {
        var doubleBooked = ConformanceCorpus.Cases
            .Where(c => (ConformanceCorpus.Waived.ContainsKey(c.Name) ? 1 : 0)
                      + (ConformanceCorpus.KnownDivergences.ContainsKey(c.Name) ? 1 : 0)
                      + (ConformanceCorpus.UnmetCapability(c) is null ? 0 : 1) > 1)
            .Select(c => c.Name);

        AssertNone(doubleBooked, "registered in more than one bucket");
    }

    [Fact]
    public void Replays_every_case_authored_for_codemetrics()
    {
        var own = ConformanceCorpus.Cases.Where(c => c.Tool == ConformanceVocabulary.Tool).ToList();
        Assert.NotEmpty(own);

        var shirked = own
            .Where(c => ConformanceCorpus.Waived.ContainsKey(c.Name) || ConformanceCorpus.UnmetCapability(c) is not null)
            .Select(c => c.Name);

        AssertNone(shirked, "authored for codemetrics but not replayed");
    }

    [Fact]
    public void Replays_every_vocabulary_bound_case_it_has_the_capability_for()
    {
        var shirked = ConformanceCorpus.Cases
            .Where(c => c.IsVocabularyBound && ConformanceCorpus.UnmetCapability(c) is null)
            .Where(c => ConformanceCorpus.Waived.ContainsKey(c.Name))
            .Select(c => c.Name);

        AssertNone(shirked, "vocabulary-bound and within codemetrics' capabilities but waived anyway");
    }

    [Fact]
    public void Binds_every_placeholder_before_the_loader_sees_one()
    {
        var leftovers = ConformanceCorpus.Replayed
            .Concat(ConformanceCorpus.Divergent)
            .SelectMany(c => Placeholders(c.Bind()).Select(p => $"{c.Name}: {p}"));

        AssertNone(leftovers, "left unbound and would have reached the loader as-is (spec §12.7)");
    }

    [Fact]
    public void Refuses_a_placeholder_it_cannot_bind()
    {
        // Spec §12.7: an unbound placeholder must fail the run. $alias is the live case — codemetrics
        // has no alias section, so a case that slipped past the capability skip must not reach the
        // loader, where an unbound $tool would become an unknown top-level section and be ignored
        // silently (§3.5), letting the case pass while asserting nothing.
        Assert.Throws<InvalidOperationException>(() => ConformanceVocabulary.BindString("$alias"));
        Assert.Throws<InvalidOperationException>(() => ConformanceVocabulary.BindString("$somePlaceholderAddedLater"));
        Assert.Equal(ConformanceVocabulary.SchemaKey, ConformanceVocabulary.BindString(ConformanceVocabulary.SchemaKey));
        Assert.Equal(ConformanceVocabulary.Tool, ConformanceVocabulary.BindString("$tool"));
    }

    [Fact]
    public void Refuses_a_capability_token_it_has_never_been_taught()
    {
        Assert.Throws<InvalidOperationException>(() => ConformanceVocabulary.Supports("teleportation"));
        Assert.True(ConformanceVocabulary.Supports("pathSelector"));
        Assert.False(ConformanceVocabulary.Supports("alias"));
    }

    [Fact]
    public void Binds_the_rule_placeholders_to_real_registries()
    {
        Assert.Contains(ConformanceVocabulary.Rule1, DependablyExceptions.KnownRules);
        Assert.Contains(ConformanceVocabulary.Rule2, DependablyExceptions.KnownRules);
        Assert.NotEqual(ConformanceVocabulary.Rule1, ConformanceVocabulary.Rule2);

        // $foreignRule is nucheck's; $unknownRule is nobody's. Neither may be codemetrics'.
        Assert.DoesNotContain(ConformanceVocabulary.ForeignRule, DependablyExceptions.KnownRules);
        Assert.DoesNotContain(ConformanceVocabulary.UnknownRule, DependablyExceptions.KnownRules);
        Assert.NotEqual(ConformanceVocabulary.ForeignRule, ConformanceVocabulary.UnknownRule);
    }

    [Fact]
    public void Binds_the_foreign_key_to_a_key_codemetrics_does_not_define()
    {
        // Behavioural rather than a list comparison: the key is foreign exactly when codemetrics'
        // own-section validation does not recognise it (spec §8).
        var path = Path.Combine(_root, CodeMetricsConfig.FileName);
        File.WriteAllText(
            path,
            $$"""{ "{{ConformanceVocabulary.Tool}}": { "{{ConformanceVocabulary.ForeignKey}}": ["x"] } }""");

        var config = CodeMetricsConfig.Load(path, _root);

        Assert.Contains(
            config.Warnings,
            w => w.Code == "UNKNOWN_KEY"
                 && w.Message.Contains(ConformanceVocabulary.ForeignKey, StringComparison.Ordinal));
    }

    [Fact]
    public void Pins_every_axis_the_resolved_config_cannot_project()
    {
        var encountered = ConformanceCorpus.Replayed
            .Concat(ConformanceCorpus.Divergent)
            .SelectMany(c => ConformanceCorpus.UnsupportedAxes(c.Bind()).Select(axis => $"{c.Name}::{axis}"))
            .OrderBy(entry => entry, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(ConformanceCorpus.UnsupportedAxisInventory, encountered);

        foreach (var entry in encountered)
        {
            var kind = ConformanceCorpus.AxisKind(entry[(entry.IndexOf("::", StringComparison.Ordinal) + 2)..]);
            Assert.True(
                ConformanceCorpus.UnsupportedAxisReasons.TryGetValue(kind, out var reason) && reason.Length > 40,
                $"{entry} is skipped without a registered reason.");
        }
    }

    /// <summary>Fails naming every offender, so one run tells the reader the whole story.</summary>
    private static void AssertNone(IEnumerable<string> offenders, string what)
    {
        var found = offenders.ToList();
        Assert.True(found.Count == 0, $"{found.Count} case(s) {what}: {string.Join(", ", found)}");
    }

    private static TheoryData<string> NamesWithFallback(IEnumerable<string> names)
    {
        var materialised = names.ToList();

        // xUnit treats an empty [MemberData] set as an error, and a registry reaching zero entries is
        // the goal, not a failure. Emit one inert row so the suite stays green when that happens.
        if (materialised.Count == 0) materialised.Add(NoCases);

        var data = new TheoryData<string>();
        foreach (var name in materialised)
        {
            data.Add(name);
        }

        return data;
    }

    /// <summary>Every string in a bound case's replayed subtrees that still looks like a placeholder.</summary>
    private static IEnumerable<string> Placeholders(JsonObject bound)
    {
        foreach (var key in new[] { "files", "cli", "findings", "expect" })
        {
            foreach (var text in Strings(bound[key]))
            {
                if (ConformanceVocabulary.LooksLikePlaceholder(text)) yield return text;
            }
        }
    }

    private static IEnumerable<string> Strings(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    yield return key;
                    foreach (var nested in Strings(value)) yield return nested;
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    foreach (var nested in Strings(item)) yield return nested;
                }

                break;
            case JsonValue leaf when leaf.TryGetValue<string>(out var text):
                yield return text;
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Loads the case the way the CLI does and asserts every <c>expect</c> key it declares, minus the
    /// axes <see cref="ConformanceCorpus.UnsupportedAxes"/> reports codemetrics cannot project. An
    /// absent key is not asserted, so a case can pin one axis without over-constraining the rest.
    /// </summary>
    private void Replay(ConformanceCase caseDef)
    {
        var bound = caseDef.Bind();
        var unsupported = ConformanceCorpus.UnsupportedAxes(bound);
        Materialize(bound["files"]);

        var startDirectory = ResolveStartDirectory(bound);
        var explicitPath = ResolveExplicitPath(bound);
        var expect = bound["expect"] as JsonObject ?? [];

        if (expect["error"] is JsonValue errorValue && errorValue.TryGetValue<string>(out var expectedCode))
        {
            var thrown = Assert.Throws<DependablyConfigException>(
                () => CodeMetricsConfig.Load(explicitPath, startDirectory));
            Assert.Equal(expectedCode, thrown.Code);
            return;
        }

        // A declared `"error": null` (and an absent `error`) both mean the load must succeed; an
        // unexpected throw fails the case as itself rather than being translated.
        var config = CodeMetricsConfig.Load(explicitPath, startDirectory);

        if (expect["selectedFile"] is JsonValue selectedValue && selectedValue.TryGetValue<string>(out var selected))
        {
            var discovered = CodeMetricsConfig.Discover(startDirectory);
            Assert.NotNull(discovered);
            Assert.Equal(selected, Path.GetRelativePath(_root, discovered).Replace('\\', '/'));
        }

        var run = RunFindings(bound, config);

        if (expect["warnings"] is JsonArray expectedWarnings)
        {
            Assert.Equal(
                Sorted(expectedWarnings.Select(w => (string?)w ?? string.Empty)),
                Sorted(EmittedWarnings(config, run)));
        }

        if (expect["resolved"] is JsonObject resolved)
        {
            AssertResolved(resolved, config, unsupported);
        }

        if (expect["suppressedFindings"] is JsonArray suppressed)
        {
            Assert.NotNull(run);
            Assert.Equal(suppressed.Select(x => (int)x!).OrderBy(x => x), run.Suppressed.OrderBy(x => x));
        }

        // codemetrics reports unused and expired exceptions as stderr notices rather than as indices
        // into the resolved list, so these two axes are compared by cardinality.
        if (expect["unusedExceptions"] is JsonArray unused)
        {
            Assert.NotNull(run);
            Assert.Equal(unused.Count, run.Unused);
        }

        if (expect["expiredExceptions"] is JsonArray expired)
        {
            Assert.NotNull(run);
            Assert.Equal(expired.Count, run.Expired);
        }

        if (expect["gated"] is JsonValue gatedValue && gatedValue.TryGetValue<bool>(out var expectedGated))
        {
            Assert.NotNull(run);
            Assert.Equal(expectedGated, IsGated(config, run));
        }
    }

    private static void AssertResolved(JsonObject resolved, CodeMetricsConfig config, IReadOnlyList<string> unsupported)
    {
        if (resolved["rules"] is JsonObject rules)
        {
            foreach (var (ruleId, entry) in rules)
            {
                if (unsupported.Contains($"resolved.rules.{ruleId}")) continue;
                AssertRule(ruleId, entry, config);
            }
        }

        if (resolved["exclude"] is JsonArray exclude)
        {
            Assert.Equal(exclude.Select(x => (string?)x ?? string.Empty).ToList(), config.Exclude.ToList());
        }

        if (resolved["failOn"] is JsonObject failOn
            && failOn["severity"] is JsonValue severityValue
            && severityValue.TryGetValue<string>(out var token))
        {
            Assert.True(
                Ladder.TryGetValue(token, out var expected),
                $"corpus severity token \"{token}\" is not on the spec §4.2 ladder");
            Assert.Equal(expected, config.FailOnSeverity);
        }
    }

    /// <summary>
    /// Asserts one observable rule entry. codemetrics keeps a metric threshold, not a severity, so the
    /// two observable shapes are: <c>off</c> clears the metric's gate, and a threshold option installs
    /// one. Everything else is registered as an unsupported axis and never reaches here.
    /// </summary>
    private static void AssertRule(string ruleId, JsonNode? entry, CodeMetricsConfig config)
    {
        var (severity, options) = ConformanceCorpus.SplitRuleEntry(entry);
        if (severity == "off")
        {
            Assert.False(config.FailOn.ContainsKey(ruleId), $"rule \"{ruleId}\" is off but still carries a gate");
            return;
        }

        var thresholdKey = ruleId.Equals("mi", StringComparison.OrdinalIgnoreCase) ? "min" : "max";
        Assert.True(config.FailOn.TryGetValue(ruleId, out var actual), $"rule \"{ruleId}\" installed no threshold gate");
        Assert.Equal((double)options![thresholdKey]!, actual);
    }

    /// <summary>
    /// Reconstructs the run's gate decision. codemetrics' real gate (App.RunAnalysis) is
    /// <c>gateConfigured &amp;&amp; report.Meta.GateBreaches &gt; 0</c>, and a synthetic corpus finding
    /// never flows through RepositoryAnalyzer to become a breach — so the same decision is rebuilt
    /// from the resolved config and the findings that survived suppression.
    /// </summary>
    private static bool IsGated(CodeMetricsConfig config, FindingRun run)
        => (config.FailOn.Count > 0 || config.FailOnSeverity is not null) && run.Survivors > 0;

    private static FindingRun? RunFindings(JsonObject bound, CodeMetricsConfig config)
    {
        if (bound["findings"] is not JsonArray findings) return null;

        var applier = new ExceptionApplier(config.Exceptions, Today(bound));
        var suppressed = new List<int>();
        for (var i = 0; i < findings.Count; i++)
        {
            var finding = findings[i] as JsonObject;
            var rule = Text(finding, "rule") ?? Text(finding, "ruleId") ?? string.Empty;
            if (applier.IsSuppressed(rule, Text(finding, "path"), Text(finding, "symbol"))) suppressed.Add(i);
        }

        var notices = applier.Notices();
        return new FindingRun(
            suppressed,
            findings.Count - suppressed.Count,
            notices.Count(n => n.StartsWith("unused exception", StringComparison.Ordinal)),
            notices.Count(n => n.StartsWith("exception expired", StringComparison.Ordinal)));
    }

    private static List<string> EmittedWarnings(CodeMetricsConfig config, FindingRun? run)
    {
        var codes = config.Warnings.Select(w => w.Code).ToList();
        if (run is not null)
        {
            if (run.Unused > 0) codes.Add("UNUSED_EXCEPTION");
            if (run.Expired > 0) codes.Add("EXPIRED_EXCEPTION");
        }

        return codes;
    }

    private static List<string> Sorted(IEnumerable<string> values)
        => [.. values.Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal)];

    private static DateOnly Today(JsonObject bound)
        => bound["today"] is JsonValue value && value.TryGetValue<string>(out var text) && DateOnly.TryParse(text, out var parsed)
            ? parsed
            : DefaultToday;

    private static string? Text(JsonObject? obj, string key)
        => obj?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// Writes a case's <c>files</c> into the throwaway repo, with a <c>.git</c> marker so discovery
    /// stops at the boundary instead of walking out into the real filesystem.
    /// </summary>
    private void Materialize(JsonNode? files)
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        if (files is not JsonObject obj) return;

        foreach (var (relative, content) in obj)
        {
            var target = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var text = content is JsonValue value && value.TryGetValue<string>(out var raw)
                ? raw
                : content?.ToJsonString() ?? "null";
            File.WriteAllText(target, text);
        }
    }

    private string ResolveStartDirectory(JsonObject bound)
    {
        if (bound["startDir"] is not JsonValue value
            || !value.TryGetValue<string>(out var subdirectory)
            || string.IsNullOrEmpty(subdirectory))
        {
            return _root;
        }

        var directory = Path.Combine(_root, subdirectory.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private string? ResolveExplicitPath(JsonObject bound)
        => bound["cli"]?["config"] is JsonValue value
           && value.TryGetValue<string>(out var relative)
           && !string.IsNullOrEmpty(relative)
            ? Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar))
            : null;

    /// <summary>One replay's findings outcome: which indices were suppressed, and what was left over.</summary>
    private sealed record FindingRun(IReadOnlyList<int> Suppressed, int Survivors, int Unused, int Expired);
}
