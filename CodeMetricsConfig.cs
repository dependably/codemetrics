using System.Text.Json;

namespace CodeMetrics;

/// <summary>
/// The shared repo-root <c>.dependably-check</c> config, consumed across the Dependably
/// suite. codemetrics reads the <c>common</c> and <c>codemetrics</c> sections (the latter
/// overriding the former). Recognised keys:
/// <code>
/// { "codemetrics": {
///     "failOn":  { "severity": "high", "cyclomatic": 25, "cognitive": 30, "nesting": 5, "lcom4": 4, "coupling": 20, "mi": 20 },
///     "exclude": ["**/Generated/**", "Migrations"]
/// } }
/// </code>
/// The <c>failOn.severity</c> key gates on interpreted-diagnosis severity (the same ladder the CLI
/// <c>--fail-on severity=</c> accepts). CLI options merge over the file: <c>--fail-on</c> overrides a
/// config threshold for the same metric (and a CLI severity overrides a config severity), and
/// <c>--exclude</c> adds to the config's globs. Unknown keys/sections are ignored.
/// </summary>
public sealed class CodeMetricsConfig
{
    public const string FileName = ".dependably-check";

    private static readonly HashSet<string> FailOnMetrics =
        new(StringComparer.OrdinalIgnoreCase) { "cyclomatic", "cognitive", "mi", "nesting", "lcom4", "coupling" };

    private CodeMetricsConfig(
        IReadOnlyDictionary<string, double> failOn, IReadOnlyList<string> exclude, Severity? failOnSeverity)
    {
        FailOn = failOn;
        Exclude = exclude;
        FailOnSeverity = failOnSeverity;
    }

    /// <summary>Metric thresholds (metric name → value), validated against the known metrics.</summary>
    public IReadOnlyDictionary<string, double> FailOn { get; }

    /// <summary>Severity gate from <c>failOn.severity</c> (trip on any diagnosis at-or-above), or null.</summary>
    public Severity? FailOnSeverity { get; }

    /// <summary>Exclude globs to add to any passed on the command line.</summary>
    public IReadOnlyList<string> Exclude { get; }

    /// <summary>An empty config (no gates, no excludes), used when no file is found.</summary>
    public static CodeMetricsConfig Empty { get; } = new(new Dictionary<string, double>(), [], null);

    /// <summary>
    /// Loads the config. When <paramref name="explicitPath"/> is given it is read directly;
    /// otherwise <c>.dependably-check</c> is discovered by walking up from
    /// <paramref name="startDirectory"/>. Returns <see cref="Empty"/> when no file is found.
    /// Throws when an existing file cannot be parsed (the path is included in the message).
    /// </summary>
    public static CodeMetricsConfig Load(string? explicitPath, string startDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            if (!File.Exists(explicitPath))
                throw new FileNotFoundException($"Config file not found: {explicitPath}", explicitPath);
            return Parse(explicitPath);
        }

        var discovered = Discover(startDirectory);
        return discovered is null ? Empty : Parse(discovered);
    }

    /// <summary>
    /// Walks up from <paramref name="startDirectory"/> looking for a <c>.dependably-check</c>
    /// file. The walk stops at the filesystem root, or at the repo boundary (a <c>.git</c>
    /// entry) after checking that directory. Returns the file path, or null when none is found.
    /// </summary>
    public static string? Discover(string startDirectory)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));

        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, FileName);
            if (File.Exists(candidate)) return candidate;

            var gitPath = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath)) return null;

            directory = directory.Parent;
        }

        return null;
    }

    private static CodeMetricsConfig Parse(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;

            var failOn = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var exclude = new List<string>();
            var seenExclude = new HashSet<string>(StringComparer.Ordinal);
            Severity? failOnSeverity = null;

            // common first, then codemetrics overrides/extends.
            foreach (var section in new[] { "common", "codemetrics" })
            {
                if (GetObject(root, section) is not { } s) continue;
                ReadFailOn(s, failOn, ref failOnSeverity);
                ReadExclude(s, exclude, seenExclude);
            }

            return new CodeMetricsConfig(failOn, exclude, failOnSeverity);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Failed to parse {path}: {ex.Message}", ex);
        }
    }

    private static void ReadFailOn(JsonElement section, Dictionary<string, double> into, ref Severity? severity)
    {
        if (!section.TryGetProperty("failOn", out var failOn) || failOn.ValueKind != JsonValueKind.Object)
            return;

        foreach (var prop in failOn.EnumerateObject())
        {
            // The `severity` key gates on diagnosis severity (a ladder string), parsed with the same
            // mapping as the CLI's --fail-on severity=. A later section (codemetrics) overrides common.
            // A KNOWN key with an invalid value is a loud error (like the CLI's exit 2), not a silent
            // no-op that disables the gate — mirroring the suite "bad config -> config error" contract.
            // Only unrecognised keys stay silently ignored.
            if (prop.Name.Equals("severity", StringComparison.OrdinalIgnoreCase))
                severity = ReadFailOnSeverity(prop);
            else
                ReadFailOnMetric(prop, into);
        }
    }

    /// <summary>Parses the <c>failOn.severity</c> value, throwing on a non-string or unknown level.</summary>
    private static Severity ReadFailOnSeverity(JsonProperty prop)
    {
        if (prop.Value.ValueKind == JsonValueKind.String
            && CliArgs.ParseFailOnSeverity(prop.Value.GetString() ?? "") is { } level)
            return level;
        throw new InvalidDataException($"invalid failOn value for '{prop.Name}'");
    }

    /// <summary>
    /// Applies one <c>failOn</c> metric threshold. Unrecognised keys are silently ignored; a known
    /// metric with a non-numeric value is a loud error (matching the suite's bad-config contract).
    /// </summary>
    private static void ReadFailOnMetric(JsonProperty prop, Dictionary<string, double> into)
    {
        if (!FailOnMetrics.Contains(prop.Name)) return;
        if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var value))
            into[prop.Name.ToLowerInvariant()] = value;
        else
            throw new InvalidDataException($"invalid failOn value for '{prop.Name}'");
    }

    private static void ReadExclude(JsonElement section, List<string> into, HashSet<string> seen)
    {
        if (!section.TryGetProperty("exclude", out var exclude) || exclude.ValueKind != JsonValueKind.Array)
            return;

        foreach (var element in exclude.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String) continue;
            var glob = element.GetString();
            if (!string.IsNullOrWhiteSpace(glob) && seen.Add(glob)) into.Add(glob);
        }
    }

    private static JsonElement? GetObject(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Object
            ? child : null;
}
