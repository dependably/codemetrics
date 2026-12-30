namespace CodeMetrics;

public enum OutputFormat { Human, Json }

/// <summary>
/// Outcome of parsing the command line. <see cref="Ok"/> carries the parsed <see cref="CliParse.Options"/>;
/// <see cref="Help"/>/<see cref="Version"/> are success short-circuits (exit 0); <see cref="UsageError"/>
/// is an invalid invocation (exit 2). Keeps the suite exit-code convention out of the parser itself.
/// </summary>
public enum CliStatus { Ok, Help, Version, UsageError }

/// <summary>Result of <see cref="CliArgs.Parse"/>: a status plus the options when (and only when) Ok.</summary>
public sealed record CliParse(CliStatus Status, CliOptions? Options);

public sealed record CliOptions(
    string Path,
    OutputFormat Format,
    string? JsonPath,
    int Top,
    bool NoSemantic,
    int MaxDegree,
    bool NoDedup,
    IReadOnlyList<string> Exclude,
    IReadOnlyDictionary<string, double> FailOn,
    string? ConfigPath,
    Severity? FailOnSeverity = null,
    IReadOnlyList<DependablyException>? Exceptions = null);

public static class CliArgs
{
    // Default number of rows per console offender table (overridable via --top).
    private const int DefaultTopRows = 10;

    public static CliParse Parse(string[] args)
    {
        if (args.Length == 0) return new CliParse(CliStatus.UsageError, null); // no path -> usage error (exit 2)

        var b = new Builder();
        for (int i = 0; i < args.Length; i++)
        {
            var status = Consume(b, args, ref i);
            if (status != CliStatus.Ok) return new CliParse(status, null); // help/version/usage-error short-circuit
        }

        var options = b.Build();
        // A flags-only invocation with no path is a usage error (missing required argument -> exit 2).
        return options is null ? new CliParse(CliStatus.UsageError, null) : new CliParse(CliStatus.Ok, options);
    }

    /// <summary>
    /// Applies the token at <paramref name="i"/> to the builder, advancing <paramref name="i"/> past a
    /// consumed value. Returns a non-<see cref="CliStatus.Ok"/> status to stop parsing: help/version was
    /// requested, or a flag is unknown/missing-value/invalid (a usage error).
    /// </summary>
    private static CliStatus Consume(Builder b, string[] args, ref int i)
    {
        switch (args[i])
        {
            case "--no-semantic":
                b.NoSemantic = true;
                return CliStatus.Ok;
            case "--no-dedup":
                b.NoDedup = true;
                return CliStatus.Ok;
            case "-h":
            case "--help":
                return CliStatus.Help;
            case "--version":
                return CliStatus.Version;
            default:
                return ConsumeValueOrPath(b, args, ref i);
        }
    }

    /// <summary>
    /// Handles the token at <paramref name="i"/> when it is not a bare flag: it is either a valued
    /// flag (whose following token is consumed as the value), the single positional path, or an
    /// invalid token (unknown flag, extra positional, missing/invalid value) - each a usage error.
    /// </summary>
    private static CliStatus ConsumeValueOrPath(Builder b, string[] args, ref int i)
    {
        // Flags that take a value consume the next token; everything else is the path.
        if (!ValuedOptions.Contains(args[i]))
        {
            // Reject an unrecognized flag-looking token rather than silently treating it as the
            // path. Swallowing a typo'd flag (e.g. `--fail-no` for `--fail-on`) would drop the CI
            // gate and let a dirty repo exit 0 - a silent correctness failure. Usage error path.
            if (args[i].StartsWith('-'))
            {
                Console.Error.WriteLine($"unknown option: '{args[i]}'");
                return CliStatus.UsageError;
            }
            // Extra positional tokens (beyond the path) are a usage error - a de-dashed gate
            // flag (e.g. `fail-on severity=high`) would otherwise be silently dropped,
            // configuring no gate and letting a dirty repo exit 0.
            if (b.Path is not null)
            {
                Console.Error.WriteLine($"unexpected argument: '{args[i]}'");
                return CliStatus.UsageError;
            }
            b.Path = args[i];
            return CliStatus.Ok;
        }
        if (++i >= args.Length)
        {
            Console.Error.WriteLine($"missing value for option: '{args[i - 1]}'");
            return CliStatus.UsageError;
        }
        // Reject a valued flag that would consume another known flag as its value - e.g.
        // `--exclude --fail-on ...` would swallow `--fail-on` as the glob, silently dropping
        // the CI gate and letting a dirty repo exit 0.
        if (args[i].StartsWith("--") && AllKnownFlags.Contains(args[i]))
        {
            Console.Error.WriteLine($"missing value for option: '{args[i - 1]}'");
            return CliStatus.UsageError;
        }
        if (ApplyValued(b, args[i - 1], args[i])) return CliStatus.Ok;
        Console.Error.WriteLine($"invalid value for '{args[i - 1]}': '{args[i]}'");
        return CliStatus.UsageError;
    }

    /// <summary>Flags that consume the following token as their value.</summary>
    private static readonly HashSet<string> ValuedOptions = new(StringComparer.Ordinal)
        { "--format", "--json", "--top", "--max-degree", "--exclude", "--fail-on", "--config" };

    /// <summary>
    /// All flag names recognised by the parser (valued and non-valued). Used to detect when a
    /// valued flag accidentally consumes another flag as its value.
    /// </summary>
    private static readonly HashSet<string> AllKnownFlags = new(StringComparer.Ordinal)
        { "--no-semantic", "--no-dedup", "-h", "--help", "--version",
          "--format", "--json", "--top", "--max-degree", "--exclude", "--fail-on", "--config" };

    private static bool ApplyValued(Builder b, string flag, string value)
    {
        switch (flag)
        {
            case "--format":
                b.Format = value.Equals("json", StringComparison.OrdinalIgnoreCase)
                    ? OutputFormat.Json
                    : OutputFormat.Human;
                return true;
            case "--json":
                b.JsonPath = value;
                return true;
            case "--top":
                return int.TryParse(value, out b.Top) && b.Top >= 1;
            case "--max-degree":
                return int.TryParse(value, out b.MaxDegree) && b.MaxDegree >= 1;
            case "--exclude":
                if (string.IsNullOrWhiteSpace(value)) return false;
                b.Exclude.Add(value);
                return true;
            case "--fail-on":
                return TryParseFailOn(value, b);
            case "--config":
                b.ConfigPath = value;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Mutable accumulator for the parsed options, materialized by <see cref="Build"/>.</summary>
    private sealed class Builder
    {
        public string? Path;
        public OutputFormat Format = OutputFormat.Human;
        public string? JsonPath;
        public int Top = DefaultTopRows;
        public bool NoSemantic;
        public int MaxDegree = Environment.ProcessorCount;
        public bool NoDedup;
        public readonly List<string> Exclude = new();
        public readonly Dictionary<string, double> FailOn = new();
        public string? ConfigPath;
        public Severity? FailOnSeverity;

        public CliOptions? Build() => Path is null
            ? null
            : new CliOptions(Path, Format, JsonPath, Top, NoSemantic, MaxDegree, NoDedup, Exclude, FailOn, ConfigPath, FailOnSeverity);
    }

    private static readonly HashSet<string> FailOnMetrics =
        new(StringComparer.OrdinalIgnoreCase) { "cyclomatic", "cognitive", "mi", "nesting", "lcom4", "coupling" };

    /// <summary>
    /// The canonical Dependably severity ladder (P2a) accepted by <c>--fail-on severity=&lt;level&gt;</c>,
    /// mapped back to the internal <see cref="Severity"/> band. <c>info</c> is the floor (trips on any
    /// diagnosis, since diagnoses always carry at least Low). Spec §4.2 also requires the aliases
    /// <c>error</c> (→ high) and <c>warning</c>/<c>warn</c> (→ moderate) to be accepted.
    /// </summary>
    private static readonly Dictionary<string, Severity> FailOnSeverityLevels =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["critical"] = Severity.Critical,
            ["high"] = Severity.High,
            ["error"] = Severity.High,
            ["moderate"] = Severity.Medium,
            ["warning"] = Severity.Medium,
            ["warn"] = Severity.Medium,
            ["low"] = Severity.Low,
            ["info"] = Severity.None,
        };

    /// <summary>
    /// Maps a Dependably severity-ladder token (critical|high|moderate|low|info) to the internal
    /// <see cref="Severity"/> band, or null if unrecognised. Shared so the CLI <c>--fail-on
    /// severity=</c> and the <c>.dependably-check</c> <c>failOn.severity</c> key accept the same levels.
    /// </summary>
    internal static Severity? ParseFailOnSeverity(string value) =>
        FailOnSeverityLevels.TryGetValue(value, out var level) ? level : null;

    /// <summary>
    /// Parses one <c>--fail-on key=value</c> spec into the builder. Two forms share the parser:
    /// <c>severity=&lt;critical|high|moderate|low|info&gt;</c> (the unified gate - trip on any diagnosis
    /// at-or-above the level) and <c>&lt;metric&gt;=&lt;number&gt;</c> (the per-metric threshold gate).
    /// Returns false (a usage error) for an unknown key, a bad severity level, or a non-numeric metric.
    /// </summary>
    private static bool TryParseFailOn(string spec, Builder b)
    {
        var eq = spec.IndexOf('=');
        if (eq <= 0) return false;
        var key = spec[..eq].Trim().ToLowerInvariant();
        var value = spec[(eq + 1)..].Trim();

        if (key == "severity")
        {
            if (ParseFailOnSeverity(value) is not { } level) return false;
            b.FailOnSeverity = level;
            return true;
        }

        if (!FailOnMetrics.Contains(key)) return false;
        // Use InvariantCulture so `mi=20.5` parses correctly on comma-decimal locales (de-DE,
        // fr-FR, ...). Also reject NaN/Infinity - a gate threshold of NaN always evaluates false,
        // meaning the gate can never trip and a dirty repo silently exits 0.
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number)
            || !double.IsFinite(number))
            return false;
        b.FailOn[key] = number;
        return true;
    }

    /// <summary>
    /// Writes the usage text. Defaults to stdout (for <c>--help</c>); error paths pass
    /// <see cref="Console.Error"/> so the usage goes to stderr alongside the diagnostic.
    /// </summary>
    public static void PrintUsage(TextWriter? writer = null)
    {
        var w = writer ?? Console.Out;
        w.WriteLine("codemetrics <path> [--format human|json] [--json <file>] [--top N]");
        w.WriteLine("           [--no-semantic] [--max-degree N] [--no-dedup] [--exclude <glob>]");
        w.WriteLine("           [--fail-on <key>=<value>] [--config <file>] [--help] [--version]");
        w.WriteLine();
        w.WriteLine("  <path>          directory or .cs file to analyze; a .csproj, .sln or .slnx");
        w.WriteLine("                  stands for the directory that contains it");
        w.WriteLine("  --format        human (default) or json to stdout (shared finding schema v1)");
        w.WriteLine("  --json <file>   also write full results as json to <file>");
        w.WriteLine("  --top N         rows per console table (default 10)");
        w.WriteLine("  --no-semantic   skip type/namespace metrics; syntactic only, constant memory,");
        w.WriteLine("                  no compilation (for very large repositories)");
        w.WriteLine($"  --max-degree N  parallelism (default {Environment.ProcessorCount}, this machine)");
        w.WriteLine("  --no-dedup      do not collapse byte-identical files (dedup is on by default)");
        w.WriteLine("  --exclude <g>   skip paths matching glob (repeatable; substring if no wildcard)");
        w.WriteLine("  --fail-on <k>=<v>  exit 1 if any finding breaches; repeatable. Two forms:");
        w.WriteLine("                  severity=<critical|high|moderate|low|info> (any diagnosis at-or-");
        w.WriteLine("                  above the level), or <metric>=<number> where metric is");
        w.WriteLine("                  cyclomatic|cognitive|nesting|lcom4|coupling (max) or mi (min)");
        w.WriteLine("  --config <file> .dependably JSON to read rules/failOn/exclude/exceptions from");
        w.WriteLine("                  (.dependably-check is the deprecated alias filename). Discovered");
        w.WriteLine("                  from <path> up to the repo root when omitted; CLI");
        w.WriteLine("                  --fail-on/--exclude override/extend it.");
        w.WriteLine("  --help          print this usage and exit 0");
        w.WriteLine("  --version       print the tool version and exit 0");
    }
}
