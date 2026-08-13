using System.Text.Json;

namespace CodeMetrics;

/// <summary>A deprecation / unknown-key / validation notice emitted while loading <c>.dependably</c> (spec §11).</summary>
public sealed record DependablyWarning(string Code, string Message);

/// <summary>
/// The shared repo-root <c>.dependably</c> config, consumed across the Dependably suite.
/// <c>.dependably-check</c> is a deprecated alias filename (still read for the migration
/// window, with a stderr warning). codemetrics reads the <c>common</c> section and its own
/// <c>codemetrics</c> section (no ecosystem alias); the tool section overrides <c>common</c> for
/// scalars, unions the list keys, and merges <c>rules</c> per metric id.
/// <code>
/// { "version": 1,
///   "codemetrics": {
///     "rules": { "cyclomatic": ["error", { "max": 25 }], "mi": ["error", { "min": 20 }] },
///     "failOn": { "severity": "high" },
///     "exclude": ["**/Generated/**", "Migrations"],
///     "exceptions": [{ "rule": "cyclomatic", "path": "src/Parser/**", "reason": "grandfathered #142" }]
///   } }
/// </code>
/// The per-metric threshold gate is expressed as a <c>rules</c> entry: every metric except
/// <c>mi</c> uses a <c>max</c> option (fail-above); <c>mi</c> uses <c>min</c> (fail-below). A
/// severity of <c>off</c> disables that metric's gate. The legacy <c>failOn.&lt;metric&gt;: N</c>
/// form is a deprecated alias for <c>rules: { "&lt;metric&gt;": ["error", { "max": N }] }</c>
/// (canonical <c>rules</c> wins; a DEPRECATED_KEY warning is emitted). <c>failOn.severity</c>
/// gates on interpreted-diagnosis severity (the ladder the CLI <c>--fail-on severity=</c> accepts).
/// CLI options merge over the file. Unknown top-level sections are ignored; an unknown key inside
/// the <c>codemetrics</c> section warns, while one inside <c>common</c> is ignored because it may
/// belong to a sibling tool. A rule id in <c>codemetrics.rules</c> outside the six metric ids is
/// rejected as UNKNOWN_RULE; the same id in <c>common.rules</c> is tolerated for the same reason.
/// See docs/dependably-config-spec.md in the Dependably spec repository.
/// </summary>
public sealed class CodeMetricsConfig
{
    /// <summary>The canonical config file name discovered by walking up the directory tree.</summary>
    public const string FileName = ".dependably";

    /// <summary>The deprecated alias filename, still read for the migration window.</summary>
    public const string DeprecatedFileName = ".dependably-check";

    /// <summary>The canonical section key for codemetrics (there is no ecosystem alias).</summary>
    public const string SectionKey = "codemetrics";

    /// <summary>Highest <c>.dependably</c> format version this build understands.</summary>
    public const int SupportedVersion = 1;

    /// <summary>The metric rule ids codemetrics recognises; each maps to a threshold gate.</summary>
    private static readonly HashSet<string> MetricRules =
        new(StringComparer.OrdinalIgnoreCase) { "cyclomatic", "cognitive", "mi", "nesting", "lcom4", "coupling" };

    /// <summary>The <c>mi</c> metric fails when a value drops BELOW its threshold; all others fail ABOVE.</summary>
    private const string MinMetric = "mi";

    private static readonly string[] KnownSectionKeys =
        ["rules", "exceptions", "exclude", "failOn", "allowedRegistryHosts", "allowedLocalFeeds"];

    private CodeMetricsConfig(
        IReadOnlyDictionary<string, double> failOn,
        IReadOnlyList<string> exclude,
        Severity? failOnSeverity,
        IReadOnlyList<DependablyException> exceptions,
        IReadOnlyList<DependablyWarning> warnings)
    {
        FailOn = failOn;
        Exclude = exclude;
        FailOnSeverity = failOnSeverity;
        Exceptions = exceptions;
        Warnings = warnings;
    }

    /// <summary>Metric thresholds (metric name -> value), derived from <c>rules</c> (and the legacy alias).</summary>
    public IReadOnlyDictionary<string, double> FailOn { get; }

    /// <summary>Severity gate from <c>failOn.severity</c> (trip on any diagnosis at-or-above), or null.</summary>
    public Severity? FailOnSeverity { get; }

    /// <summary>Exclude globs to add to any passed on the command line (union of common + codemetrics).</summary>
    public IReadOnlyList<string> Exclude { get; }

    /// <summary>Parsed <c>exceptions</c> entries (common + codemetrics), suppressing specific findings (spec §6).</summary>
    public IReadOnlyList<DependablyException> Exceptions { get; }

    /// <summary>Deprecation / unknown-key / validation notices (stderr; never affect exit codes).</summary>
    public IReadOnlyList<DependablyWarning> Warnings { get; }

    /// <summary>An empty config (no gates, no excludes), used when no file is found.</summary>
    public static CodeMetricsConfig Empty { get; } =
        new(new Dictionary<string, double>(), [], null, [], []);

    /// <summary>
    /// Loads the config. When <paramref name="explicitPath"/> is given it is read directly (bypassing
    /// discovery and accepting either file shape); otherwise <c>.dependably</c> (or the deprecated
    /// <c>.dependably-check</c>) is discovered by walking up from <paramref name="startDirectory"/>.
    /// Returns <see cref="Empty"/> when no file is found. Throws when an existing file cannot be parsed.
    /// </summary>
    public static CodeMetricsConfig Load(string? explicitPath, string startDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            if (!File.Exists(explicitPath))
            {
                throw new FileNotFoundException($"Config file not found: {explicitPath}", explicitPath);
            }

            return Parse(explicitPath, []);
        }

        var discovered = Discover(startDirectory);
        return discovered is null ? Empty : Parse(discovered, FilenameWarnings(discovered));
    }

    /// <summary>
    /// Walks up from <paramref name="startDirectory"/> looking for a shared config file.
    /// <c>.dependably</c> is preferred over the deprecated <c>.dependably-check</c> at each level.
    /// Stops at the filesystem root, or at a directory containing a <c>.git</c> entry (the repo
    /// boundary) after checking that directory. Returns the file path, or null when none is found.
    /// </summary>
    public static string? Discover(string startDirectory)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));

        while (directory is not null)
        {
            foreach (var name in new[] { FileName, DeprecatedFileName })
            {
                var candidate = Path.Combine(directory.FullName, name);
                if (File.Exists(candidate)) return candidate;
            }

            var gitPath = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath)) return null;

            directory = directory.Parent;
        }

        return null;
    }

    private static List<DependablyWarning> FilenameWarnings(string path)
    {
        var warnings = new List<DependablyWarning>();
        var dir = Path.GetDirectoryName(path)!;
        if (Path.GetFileName(path) == DeprecatedFileName)
        {
            warnings.Add(new DependablyWarning("DEPRECATED_FILENAME",
                $"{DeprecatedFileName} is deprecated; rename it to {FileName}"));
        }
        else if (File.Exists(Path.Combine(dir, DeprecatedFileName)))
        {
            warnings.Add(new DependablyWarning("BOTH_FILES_PRESENT",
                $"both {FileName} and {DeprecatedFileName} found in {dir}; using {FileName} ({DeprecatedFileName} is ignored — delete it)"));
        }

        return warnings;
    }

    private static CodeMetricsConfig Parse(string path, List<DependablyWarning> warnings)
    {
        JsonDocument document;
        try
        {
            using var stream = File.OpenRead(path);
            document = JsonDocument.Parse(stream);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Failed to parse {path}: {ex.Message}", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new DependablyConfigException($"Config must be a JSON object: {path}", "CONFIG_SHAPE");
            }

            ValidateVersion(root, path);

            WarnUnknownKeys(root, SectionKey, warnings);

            var failOn = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            ApplyMetricGates(root, failOn, warnings);

            var exclude = UnionStringArray(root, "exclude");

            var failOnSeverity = ParseFailOnSeverity(root);

            var exceptions = new List<DependablyException>();
            exceptions.AddRange(DependablyExceptions.Parse(
                GetProperty(root, "common", "exceptions"), "common", DependablyExceptions.CodeMetricsSelectors, null));
            exceptions.AddRange(DependablyExceptions.Parse(
                GetProperty(root, SectionKey, "exceptions"), "own", DependablyExceptions.CodeMetricsSelectors, DependablyExceptions.KnownRules));

            return new CodeMetricsConfig(failOn, exclude, failOnSeverity, exceptions, warnings);
        }
    }

    private static void ValidateVersion(JsonElement root, string path)
    {
        if (root.TryGetProperty("version", out var v)
            && (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version > SupportedVersion))
        {
            throw new DependablyConfigException(
                $"Unsupported .dependably version in {path} (this build supports up to {SupportedVersion})", "CONFIG_VERSION");
        }
    }

    /// <summary>
    /// Builds the per-metric threshold gate from each read section's <c>rules</c> map and the legacy
    /// <c>failOn.&lt;metric&gt;</c> alias. common is applied first, then codemetrics overrides per metric
    /// id (spec §5). Within a section the canonical <c>rules</c> entry wins over the legacy alias for the
    /// same metric; the alias always emits a DEPRECATED_KEY warning when present.
    /// </summary>
    private static void ApplyMetricGates(JsonElement root, Dictionary<string, double> into, List<DependablyWarning> warnings)
    {
        foreach (var section in new[] { "common", SectionKey })
        {
            var legacy = ReadLegacyFailOnMetrics(root, section, warnings);
            var canonical = ReadRuleMetrics(root, section);

            // Canonical `rules` wins over the legacy `failOn.<metric>` alias for the same id (spec §7.2).
            foreach (var kv in legacy)
            {
                if (!canonical.ContainsKey(kv.Key)) ApplyGate(into, kv.Key, kv.Value);
            }

            foreach (var kv in canonical)
            {
                ApplyGate(into, kv.Key, kv.Value);
            }
        }
    }

    /// <summary>Applies (or, when the value is null == severity <c>off</c>, removes) one metric's threshold.</summary>
    private static void ApplyGate(Dictionary<string, double> into, string metric, double? threshold)
    {
        if (threshold is { } t) into[metric] = t;
        else into.Remove(metric); // an `off` rule clears any gate inherited from common
    }

    /// <summary>
    /// Reads a section's <c>rules</c> map into (metric -> threshold-or-null). A value of null means the
    /// rule is present but <c>off</c> (clears the gate). Only the six metric rule ids are threshold-
    /// bearing. In the tool's own section a rule id outside that set is unknown and rejected as
    /// <c>UNKNOWN_RULE</c> (spec §8) — codemetrics has no "known but non-metric" rule id at all, so
    /// anything else in <c>codemetrics.rules</c> is by definition a typo or a foreign id. The same id in
    /// <c>common</c> is silently ignored: <c>common</c> is shared with every sibling tool, so an id
    /// codemetrics doesn't recognise there is more likely a sibling tool's than a typo.
    /// </summary>
    private static Dictionary<string, double?> ReadRuleMetrics(JsonElement root, string section)
    {
        var result = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        if (GetProperty(root, section, "rules") is not { ValueKind: JsonValueKind.Object } rules) return result;

        foreach (var rule in rules.EnumerateObject())
        {
            if (!MetricRules.Contains(rule.Name))
            {
                if (section == SectionKey)
                {
                    throw new DependablyConfigException(
                        $"Unknown rule \"{rule.Name}\" in rules (known rules: {string.Join(", ", DependablyExceptions.KnownRules)})",
                        "UNKNOWN_RULE");
                }

                continue;
            }

            result[rule.Name.ToLowerInvariant()] = ReadRuleThreshold(rule.Name, rule.Value);
        }

        return result;
    }

    /// <summary>
    /// Unpacks a rule entry into its two shapes (spec §8): a bare severity string, or a
    /// <c>[severity, options]</c> array whose optional second element is the options object. Validates
    /// only the entry's shape — whether the severity <em>word</em> is legal, and what the options mean,
    /// is <see cref="ReadRuleThreshold"/>'s job.
    /// </summary>
    private static (string? Severity, JsonElement? Options) ReadRuleEntry(string metric, JsonElement entry)
    {
        if (entry.ValueKind == JsonValueKind.String) return (entry.GetString(), null);

        if (entry.ValueKind != JsonValueKind.Array)
        {
            throw new DependablyConfigException(
                $"rule \"{metric}\" must be a severity string or [severity, options]", "INVALID_SEVERITY");
        }

        var items = entry.EnumerateArray().ToList();
        if (items.Count == 0 || items[0].ValueKind != JsonValueKind.String)
        {
            throw new DependablyConfigException($"rule \"{metric}\" has an invalid severity", "INVALID_SEVERITY");
        }

        if (items.Count == 1) return (items[0].GetString(), null);

        if (items[1].ValueKind != JsonValueKind.Object)
        {
            throw new DependablyConfigException($"rule \"{metric}\" options must be an object", "INVALID_RULE_OPTIONS");
        }

        return (items[0].GetString(), items[1]);
    }

    /// <summary>
    /// Parses a single metric rule entry: a severity string (<c>error</c>/<c>warn</c>/<c>off</c>) or a
    /// two-element <c>[severity, options]</c> array. Returns the threshold from <c>options.max</c>
    /// (or <c>options.min</c> for <c>mi</c>), or null when the severity is <c>off</c>.
    /// </summary>
    private static double? ReadRuleThreshold(string metric, JsonElement entry)
    {
        var (severity, options) = ReadRuleEntry(metric, entry);

        if (severity is not ("error" or "warn" or "off"))
        {
            throw new DependablyConfigException($"invalid severity \"{severity}\" for rule \"{metric}\"", "INVALID_SEVERITY");
        }

        if (severity == "off") return null;

        var thresholdKey = metric.Equals(MinMetric, StringComparison.OrdinalIgnoreCase) ? "min" : "max";
        if (options is { } opts && opts.TryGetProperty(thresholdKey, out var t))
        {
            if (t.ValueKind != JsonValueKind.Number || !t.TryGetDouble(out var value) || !double.IsFinite(value))
            {
                throw new DependablyConfigException(
                    $"rule \"{metric}\" option \"{thresholdKey}\" must be a finite number", "INVALID_RULE_OPTIONS");
            }

            return value;
        }

        // A metric rule set to error/warn with no threshold option carries no gate to install.
        return null;
    }

    /// <summary>
    /// Reads the legacy <c>failOn.&lt;metric&gt;: N</c> per-metric aliases from a section into
    /// (metric -> threshold). Each such key emits a DEPRECATED_KEY warning. <c>failOn.severity</c> and
    /// <c>failOn.count</c> are not metrics and are skipped here (severity is read separately).
    /// </summary>
    private static Dictionary<string, double> ReadLegacyFailOnMetrics(JsonElement root, string section, List<DependablyWarning> warnings)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (GetProperty(root, section, "failOn") is not { ValueKind: JsonValueKind.Object } failOn) return result;

        foreach (var prop in failOn.EnumerateObject())
        {
            if (prop.Name.Equals("severity", StringComparison.OrdinalIgnoreCase)
                || prop.Name.Equals("count", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!MetricRules.Contains(prop.Name)) continue; // unrecognised failOn key: silently ignored (tolerant)

            if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetDouble(out var value) || !double.IsFinite(value))
            {
                throw new DependablyConfigException($"invalid failOn value for \"{prop.Name}\"", "INVALID_FAIL_ON");
            }

            var canonical = prop.Name.Equals(MinMetric, StringComparison.OrdinalIgnoreCase) ? "min" : "max";
            warnings.Add(new DependablyWarning("DEPRECATED_KEY",
                $"\"{section}.failOn.{prop.Name}\" is deprecated; use rules: {{ \"{prop.Name.ToLowerInvariant()}\": [\"error\", {{ \"{canonical}\": {value:0.##} }}] }}"));
            result[prop.Name.ToLowerInvariant()] = value;
        }

        return result;
    }

    /// <summary>Reads <c>failOn.severity</c> from common then codemetrics (the latter overriding).</summary>
    private static Severity? ParseFailOnSeverity(JsonElement root)
    {
        Severity? severity = null;
        foreach (var section in new[] { "common", SectionKey })
        {
            if (GetProperty(root, section, "failOn") is not { ValueKind: JsonValueKind.Object } failOn) continue;
            if (!failOn.TryGetProperty("severity", out var sevEl)) continue;

            if (sevEl.ValueKind != JsonValueKind.String || CliArgs.ParseFailOnSeverity(sevEl.GetString() ?? "") is not { } level)
            {
                throw new DependablyConfigException(
                    $"invalid failOn.severity \"{(sevEl.ValueKind == JsonValueKind.String ? sevEl.GetString() : sevEl.ValueKind.ToString())}\"",
                    "INVALID_FAIL_ON");
            }

            severity = level;
        }

        return severity;
    }

    /// <summary>
    /// Warns about keys the tool does not recognise in its own section (spec §8). Only the own section
    /// is checked: <c>common</c> is shared with every sibling tool in the suite, so a key that is unknown
    /// here is routinely a key another tool reads, and warning on it would train users to ignore the
    /// warning. This mirrors the same tolerance <c>common</c> already gets for unknown rule ids.
    /// </summary>
    private static void WarnUnknownKeys(JsonElement root, string section, List<DependablyWarning> warnings)
    {
        if (!TryGetObject(root, section, out var el)) return;

        foreach (var name in el.EnumerateObject().Select(prop => prop.Name).Where(name => !KnownSectionKeys.Contains(name)))
        {
            warnings.Add(new DependablyWarning("UNKNOWN_KEY", $"unknown key \"{section}.{name}\" in .dependably — ignoring"));
        }
    }

    // Union `common.<arrayKey>` and `codemetrics.<arrayKey>` (spec §5 list union), deduped ordinally.
    private static List<string> UnionStringArray(JsonElement root, string arrayKey)
    {
        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in new[] { "common", SectionKey })
        {
            if (GetProperty(root, section, arrayKey) is not { ValueKind: JsonValueKind.Array } arr) continue;

            foreach (var element in arr.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String) continue;
                var value = element.GetString();
                if (!string.IsNullOrWhiteSpace(value) && seen.Add(value)) values.Add(value);
            }
        }

        return values;
    }

    private static JsonElement? GetProperty(JsonElement root, string section, string key)
        => TryGetObject(root, section, out var sectionEl) && sectionEl.TryGetProperty(key, out var el) ? el : null;

    private static bool TryGetObject(JsonElement root, string section, out JsonElement element)
    {
        if (root.TryGetProperty(section, out var el) && el.ValueKind == JsonValueKind.Object)
        {
            element = el;
            return true;
        }

        element = default;
        return false;
    }
}
