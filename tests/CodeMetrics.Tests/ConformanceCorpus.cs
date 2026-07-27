using System.Text.Json.Nodes;

namespace CodeMetrics.Tests;

/// <summary>One vendored corpus case: its raw JSON plus the vocabulary-binding metadata around it.</summary>
internal sealed class ConformanceCase
{
    public ConformanceCase(JsonObject raw)
    {
        Raw = raw;
        Name = (string?)raw["name"] ?? throw new InvalidOperationException("corpus case has no name");
        Tool = (string?)raw["tool"] ?? throw new InvalidOperationException($"corpus case {Name} has no tool");
        Requires = StringArray(raw["requires"]);
        AppliesTo = StringArray(raw["appliesTo"]);
    }

    public JsonObject Raw { get; }

    public string Name { get; }

    /// <summary>The authoring tool, or <c>$any</c> for a vocabulary-bound case (spec §12.1).</summary>
    public string Tool { get; }

    /// <summary>Capability tokens the case needs (spec §12.5).</summary>
    public IReadOnlyList<string> Requires { get; }

    /// <summary>Named tools the case applies to, when it is about tools rather than capabilities (spec §12.6).</summary>
    public IReadOnlyList<string> AppliesTo { get; }

    /// <summary>True when the case carries placeholders that must be bound before it can run.</summary>
    public bool IsVocabularyBound => Tool == "$any";

    /// <summary>
    /// The case with its <c>files</c>, <c>cli</c>, <c>findings</c> and <c>expect</c> subtrees bound to
    /// codemetrics' vocabulary. Everything else (name, description, today, requires) is metadata the
    /// spec does not bind.
    /// </summary>
    public JsonObject Bind()
    {
        var bound = new JsonObject();
        foreach (var (key, value) in Raw)
        {
            bound[key] = key is "files" or "cli" or "findings" or "expect"
                ? ConformanceVocabulary.Bind(value)
                : value?.DeepClone();
        }

        return bound;
    }

    private static IReadOnlyList<string> StringArray(JsonNode? node)
        => node is JsonArray array ? [.. array.Select(x => (string?)x).Where(x => x is not null).Select(x => x!)] : [];
}

/// <summary>
/// The vendored cross-language <c>.dependably</c> conformance corpus, and codemetrics' record of what
/// it does with each case: replay, waive, skip for a missing capability, or record as a divergence.
/// <para>
/// Every case lands in exactly one of those four buckets and the coverage tests in
/// <see cref="ConformanceTests"/> prove it. Filtering by filename prefix — the shape this adapter
/// used to have — is how a corpus grows cases nobody runs.
/// </para>
/// </summary>
internal static class ConformanceCorpus
{
    /// <summary>
    /// Cases codemetrics cannot replay because they are authored in another tool's literal vocabulary
    /// (spec §12.1): the config lives in a section codemetrics never reads, so driving the real loader
    /// over them resolves an empty config and asserts nothing. A waiver may only cover such a case —
    /// the coverage tests enforce that a <c>codemetrics</c>-authored case can never be waived.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Waived =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["exceptions-common-and-tool-union"] =
                "cslint case: the tool half of the union lives in the `cslint` section and both halves " +
                "name cslint rule ids (OP004/OP005), so under codemetrics the tool half is invisible and " +
                "the common half's rule ids resolve to no gate. The same union is pinned for codemetrics " +
                "by DependablyConfigV1Tests.CommonAndOwnExceptionsUnion.",
            ["exceptions-expired"] =
                "npm-check case: the exception lives in the `npm-check` section, which codemetrics never " +
                "reads, so no exception is resolved and there is nothing for the expiry clock to act on. " +
                "codemetrics' own expiry behaviour is pinned by DependablyExceptionTests.",
            ["exceptions-id-advisory"] =
                "nucheck case: the exception lives in the `nucheck` section and names the " +
                "`vulnerable-package` rule, neither of which codemetrics resolves.",
            ["exceptions-package-selector"] =
                "npm-check case: the exception lives in the `npm-check` section, and a package selector " +
                "is not applicable to codemetrics findings at all (spec §6.7).",
            ["exceptions-package-version-pin"] =
                "nucheck case: the exception lives in the `nucheck` section, and codemetrics findings " +
                "carry no package and no version, so an @version pin has nothing to pin against.",
            ["exceptions-suppressed-still-counted"] =
                "npm-check case: the exception lives in the `npm-check` section, so codemetrics resolves " +
                "no exception and suppresses nothing. The suppressed-but-still-counted contract is " +
                "pinned for codemetrics by ExceptionApplier's own tests.",
            ["exceptions-unused-warns"] =
                "npm-check case: the exception lives in the `npm-check` section, so codemetrics resolves " +
                "no exception and can report none as unused.",
            ["validation-exception-bad-expires"] =
                "npm-check case: the malformed `expires` sits in the `npm-check` section, which " +
                "codemetrics never parses, so EXCEPTION_BAD_EXPIRES cannot fire. codemetrics raises the " +
                "same code from its own section — DependablyExceptionTests pins it.",
            ["validation-exception-bad-selector-own-section"] =
                "npm-check case: `symbol` is the selector npm-check never emits, but codemetrics does, " +
                "so the case's premise inverts here. codemetrics' own-section selector rejection is " +
                "pinned by DependablyConfigV1Tests.OwnSectionPackageSelectorIsBadSelector.",
            ["validation-exception-missing-reason"] =
                "npm-check case: the exception sits in the `npm-check` section, which codemetrics never " +
                "parses. codemetrics raises EXCEPTION_MISSING_REASON from its own section — " +
                "DependablyExceptionTests pins it.",
            ["validation-exception-no-selector"] =
                "npm-check case: the exception sits in the `npm-check` section, which codemetrics never " +
                "parses. codemetrics raises EXCEPTION_NO_SELECTOR from its own section — " +
                "DependablyExceptionTests pins it.",
        };

    /// <summary>
    /// Cases codemetrics replays and genuinely fails. Each is a defect in
    /// <see cref="CodeMetricsConfig"/>, not a waiver: the case is replayed and asserted to STILL fail,
    /// so fixing the defect trips this suite and forces the entry to be deleted. An entry can never
    /// outlive the bug it records.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> KnownDivergences =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["validation-unknown-rule-own-section-errors"] =
                "Spec §8 requires an unknown rule id in the tool's own section to be UNKNOWN_RULE. " +
                "CodeMetricsConfig.ReadRuleMetrics skips any id outside the six metric rules " +
                "(`if (!MetricRules.Contains(rule.Name)) continue;`) and nothing else validates the " +
                "`rules` map, so `codemetrics.rules` silently swallows a typo'd or foreign rule id and " +
                "the load succeeds. UNKNOWN_RULE is only raised for an exception `rule`. The existing " +
                "DependablyConfigV1Tests.NonMetricRuleIdIgnoredForThresholds pins the wrong behaviour.",
            ["merge-scalar-failon-override"] =
                "Spec §4.2 requires every tool to accept `error` and `warning`/`warn` as aliases on the " +
                "failOn severity ladder. CliArgs.FailOnSeverityLevels maps only " +
                "critical/high/moderate/low/info, so `failOn: { \"severity\": \"warning\" }` — legal in " +
                "every sibling tool's config and used by cslint's own §7.1 `strict: true` rewrite — is " +
                "rejected as INVALID_FAIL_ON and the whole file fails to load.",
        };

    /// <summary>
    /// Axes a case may declare that codemetrics' resolved config cannot project, with the reason. The
    /// replay asserts every other declared axis; this registry plus
    /// <see cref="UnsupportedAxisInventory"/> is what keeps the omission reviewable instead of silent.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> UnsupportedAxisReasons =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["resolved.rules"] =
                "codemetrics projects a `rules` entry down to one number — the metric threshold from " +
                "options.max (options.min for `mi`) — and keeps no per-rule severity. A severity-only " +
                "entry, or one whose options carry no threshold, therefore leaves nothing in " +
                "CodeMetricsConfig to observe; an `off` entry is observable (it clears the gate) and is " +
                "asserted.",
            ["resolved.allowedRegistryHosts"] =
                "`allowedRegistryHosts` is a known section key so it never warns, but codemetrics reads " +
                "source and resolves no packages, so it models no registry allowlist and exposes no " +
                "merged value to assert.",
            ["resolved.failOn.count"] =
                "`failOn.count` is a budget over warning-class findings. codemetrics' file gate is the " +
                "per-metric threshold map plus failOn.severity; CodeMetricsConfig exposes no count, so " +
                "the merged value is unobservable.",
        };

    /// <summary>
    /// Every (case, axis) pair the replay cannot assert, pinned. Adding a case, re-vendoring a changed
    /// one, or letting an assertion quietly stop running all move this list, and the coverage test
    /// fails until the change is looked at.
    /// </summary>
    public static readonly string[] UnsupportedAxisInventory =
    [
        "discovery-deprecated-filename::resolved.rules.cyclomatic",
        "discovery-explicit-config::resolved.rules.cyclomatic",
        "discovery-prefers-dependably::resolved.rules.cyclomatic",
        "merge-lists-union-and-dedupe::resolved.allowedRegistryHosts",
        "merge-rules-per-id::resolved.rules.cognitive",
        "merge-rules-per-id::resolved.rules.cyclomatic",
        "merge-scalar-failon-override::resolved.failOn.count",
        "sections-unknown-toplevel-ignored::resolved.failOn.count",
        "validation-unknown-key-in-common-ignored::resolved.failOn.count",
        "validation-unknown-key-warns::resolved.failOn.count",
        "validation-unknown-rule-in-common-ignored::resolved.rules.cyclomatic",
    ];

    /// <summary>Every vendored case, ordered by name.</summary>
    public static readonly IReadOnlyList<ConformanceCase> Cases = LoadCases();

    /// <summary>Cases whose capability requirements codemetrics does not meet, with the unmet token.</summary>
    public static readonly IReadOnlyList<(ConformanceCase Case, string Capability)> CapabilitySkips =
        [.. Cases.Select(c => (Case: c, Capability: UnmetCapability(c)))
                 .Where(x => x.Capability is not null)
                 .Select(x => (x.Case, x.Capability!))];

    /// <summary>Cases replayed against the real loader and expected to conform.</summary>
    public static readonly IReadOnlyList<ConformanceCase> Replayed =
        [.. Cases.Where(c => !Waived.ContainsKey(c.Name)
                          && !KnownDivergences.ContainsKey(c.Name)
                          && UnmetCapability(c) is null)];

    /// <summary>Cases replayed and asserted to still fail.</summary>
    public static readonly IReadOnlyList<ConformanceCase> Divergent =
        [.. Cases.Where(c => KnownDivergences.ContainsKey(c.Name))];

    public static ConformanceCase ByName(string name)
        => Cases.FirstOrDefault(c => c.Name == name)
           ?? throw new InvalidOperationException($"no vendored corpus case named \"{name}\"");

    /// <summary>
    /// The capability token a case needs that codemetrics lacks, or null when it is applicable.
    /// <c>appliesTo</c> (spec §12.6) is honoured too, though the current corpus uses only
    /// <c>requires</c>.
    /// </summary>
    public static string? UnmetCapability(ConformanceCase caseDef)
    {
        foreach (var capability in caseDef.Requires)
        {
            if (!ConformanceVocabulary.Supports(capability)) return capability;
        }

        if (caseDef.AppliesTo.Count > 0 && !caseDef.AppliesTo.Contains(ConformanceVocabulary.Tool))
        {
            return $"appliesTo:{string.Join("/", caseDef.AppliesTo)}";
        }

        return null;
    }

    /// <summary>
    /// The reason a skip is honest rather than a gap: the capability's registered reason, or — for an
    /// <c>appliesTo</c> skip — the tool list the case is scoped to.
    /// </summary>
    public static string SkipReason(string capability)
        => ConformanceVocabulary.MissingCapabilities.TryGetValue(capability, out var reason)
            ? reason
            : $"the case is scoped to named tools ({capability[("appliesTo:".Length)..]}) and codemetrics " +
              "is not among them (spec §12.6).";

    /// <summary>
    /// The axes of a bound case that codemetrics' resolved config cannot project. Computed from the
    /// case alone — the replay skips exactly these, and the coverage test pins exactly these, so the
    /// two can never drift apart.
    /// </summary>
    public static IReadOnlyList<string> UnsupportedAxes(JsonObject bound)
    {
        var axes = new List<string>();
        if (bound["expect"] is not JsonObject expect) return axes;
        if (expect["resolved"] is not JsonObject resolved) return axes;

        if (resolved["rules"] is JsonObject rules)
        {
            foreach (var (id, entry) in rules)
            {
                if (!RuleEntryIsObservable(id, entry)) axes.Add($"resolved.rules.{id}");
            }
        }

        if (resolved.ContainsKey("allowedRegistryHosts")) axes.Add("resolved.allowedRegistryHosts");
        if (resolved["failOn"] is JsonObject failOn && failOn.ContainsKey("count")) axes.Add("resolved.failOn.count");

        return axes;
    }

    /// <summary>The registry key for an axis: the per-rule-id axes share one reason.</summary>
    public static string AxisKind(string axis)
        => axis.StartsWith("resolved.rules.", StringComparison.Ordinal) ? "resolved.rules" : axis;

    /// <summary>
    /// A rule entry is observable when codemetrics' resolved config changes shape because of it:
    /// severity <c>off</c> clears the metric's gate, and a threshold option installs one. A
    /// severity-only entry changes nothing observable.
    /// </summary>
    private static bool RuleEntryIsObservable(string ruleId, JsonNode? entry)
    {
        var (severity, options) = SplitRuleEntry(entry);
        if (severity == "off") return true;

        var thresholdKey = ruleId.Equals("mi", StringComparison.OrdinalIgnoreCase) ? "min" : "max";
        return options is not null && options.ContainsKey(thresholdKey);
    }

    /// <summary>Splits a rule entry into its severity and its options object (spec §4.1).</summary>
    public static (string? Severity, JsonObject? Options) SplitRuleEntry(JsonNode? entry) => entry switch
    {
        JsonValue value when value.TryGetValue<string>(out var severity) => (severity, null),
        JsonArray array => ((string?)array.ElementAtOrDefault(0), array.ElementAtOrDefault(1) as JsonObject),
        _ => (null, null),
    };

    private static IReadOnlyList<ConformanceCase> LoadCases()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "conformance", "dependably", "cases");
        return [.. Directory.EnumerateFiles(directory, "*.json")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .Select(file => new ConformanceCase(
                JsonNode.Parse(File.ReadAllText(file)) as JsonObject
                ?? throw new InvalidOperationException($"corpus case {file} is not a JSON object")))];
    }
}
