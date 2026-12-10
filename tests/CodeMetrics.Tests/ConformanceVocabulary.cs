using System.Text.Json.Nodes;

namespace CodeMetrics.Tests;

/// <summary>
/// codemetrics' binding of the conformance corpus's symbolic vocabulary (spec §12).
/// <para>
/// A corpus case whose <c>tool</c> field is <c>$any</c> is written in placeholders rather than in
/// any one tool's words, and the replaying adapter substitutes its own names before the case runs.
/// Substitution is whole-string only (§12.2): a placeholder is an entire object key or an entire
/// string value, never a fragment, so <c>$rule1</c> can never eat the front of a <c>$rule10</c>.
/// A placeholder with no binding is a hard failure (§12.7) — an unbound <c>$tool</c> would become
/// an unknown top-level section, which §3.5 requires be ignored silently, and the case would then
/// pass while asserting nothing.
/// </para>
/// </summary>
internal static class ConformanceVocabulary
{
    /// <summary>The canonical section key codemetrics reads (spec §3.3).</summary>
    public const string Tool = CodeMetricsConfig.SectionKey;

    /// <summary>A rule id from codemetrics' own registry (<see cref="DependablyExceptions.KnownRules"/>).</summary>
    public const string Rule1 = "cyclomatic";

    /// <summary>A second, distinct rule id from the same registry.</summary>
    public const string Rule2 = "cognitive";

    /// <summary>
    /// A rule id in a sibling tool's registry and not in codemetrics': nucheck's
    /// <c>vulnerable-package</c> (the rule its <c>exceptions-id-advisory</c> case is authored around).
    /// </summary>
    public const string ForeignRule = "vulnerable-package";

    /// <summary>A rule id in no tool's registry — nonsense by construction, so no sibling can adopt it.</summary>
    public const string UnknownRule = "no-such-rule-in-any-registry";

    /// <summary>
    /// A key a sibling tool defines inside its own section and codemetrics does not: nucheck's
    /// <c>ignoreUnusedPackages</c> legacy key (spec §7.1).
    /// </summary>
    public const string ForeignKey = "ignoreUnusedPackages";

    /// <summary>The <c>$schema</c> top-level key is configuration, not a placeholder (spec §12.3).</summary>
    public const string SchemaKey = "$schema";

    /// <summary>
    /// The binding table. <c>$alias</c> is deliberately absent: codemetrics publishes no deprecated
    /// alias section key (spec §3.3), so every case that needs one is skipped by capability before
    /// binding runs. Leaving it unbound is what makes an accidental replay fail loudly.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Bindings =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["$tool"] = Tool,
            ["$rule1"] = Rule1,
            ["$rule2"] = Rule2,
            ["$foreignRule"] = ForeignRule,
            ["$unknownRule"] = UnknownRule,
            ["$foreignKey"] = ForeignKey,
        };

    /// <summary>Capability tokens (spec §12.5) codemetrics has.</summary>
    public static readonly IReadOnlySet<string> Capabilities =
        new HashSet<string>(StringComparer.Ordinal) { "pathSelector", "symbolSelector", "idSelector" };

    /// <summary>
    /// Capability tokens codemetrics lacks, each with the reason a reader needs. A case requiring one
    /// of these is skipped and reported by name — not silently filtered, and not forced through.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> MissingCapabilities =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["alias"] =
                "codemetrics publishes no deprecated alias section key (spec §3.3 lists one only for " +
                "npm-check, nucheck and pycheck), so there is no section for the case's $alias to name " +
                "and no DEPRECATED_ALIAS_SECTION warning it could ever emit.",
            ["packageSelector"] =
                "codemetrics findings describe a code location (path/symbol/id) and never carry a " +
                "package, so a package selector is EXCEPTION_BAD_SELECTOR in its own section (spec §6.7).",
        };

    /// <summary>
    /// Whether codemetrics satisfies a capability token. An unrecognised token throws rather than
    /// defaulting either way: a token this adapter has never heard of is a corpus contract it has
    /// not been taught, and guessing would silently skip or silently force the case.
    /// </summary>
    public static bool Supports(string capability)
    {
        if (Capabilities.Contains(capability)) return true;
        if (MissingCapabilities.ContainsKey(capability)) return false;
        throw new InvalidOperationException(
            $"unknown conformance capability token \"{capability}\" — teach ConformanceVocabulary " +
            "whether codemetrics has it before the corpus can be replayed (spec §12.5).");
    }

    /// <summary>
    /// Whole-string substitution over a case subtree: every object key and every string value that is
    /// a placeholder is replaced outright (spec §12.2). Returns a freshly built tree so the source
    /// node keeps its parent.
    /// </summary>
    public static JsonNode? Bind(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var bound = new JsonObject();
                foreach (var (key, value) in obj) bound[BindString(key)] = Bind(value);
                return bound;
            case JsonArray array:
                var items = new JsonArray();
                foreach (var item in array) items.Add(Bind(item));
                return items;
            case JsonValue value2 when value2.TryGetValue<string>(out var text):
                return JsonValue.Create(BindString(text));
            case JsonValue scalar:
                return JsonNode.Parse(scalar.ToJsonString());
            default:
                return null;
        }
    }

    /// <summary>Binds one whole string, or returns it unchanged when it is not a placeholder.</summary>
    public static string BindString(string value)
    {
        if (value.Length == 0 || value[0] != '$') return value;
        if (value == SchemaKey) return value;
        if (Bindings.TryGetValue(value, out var bound)) return bound;

        throw new InvalidOperationException(
            $"unbound conformance placeholder \"{value}\": codemetrics has no binding for it, and " +
            "replaying the case with the placeholder in place would assert nothing (spec §12.7).");
    }

    /// <summary>True when a string looks like a placeholder that survived binding.</summary>
    public static bool LooksLikePlaceholder(string value)
        => value.Length > 1 && value[0] == '$' && value != SchemaKey;
}
