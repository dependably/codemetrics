namespace CodeMetrics;

public enum OutputFormat { Console, Json }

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
    string? ConfigPath);

public static class CliArgs
{
    // Default number of rows per console offender table (overridable via --top).
    private const int DefaultTopRows = 10;

    public static CliOptions? Parse(string[] args)
    {
        if (args.Length == 0) return null;

        var b = new Builder();
        for (int i = 0; i < args.Length; i++)
            if (!Consume(b, args, ref i)) return null; // help requested or a malformed flag

        return b.Build();
    }

    /// <summary>
    /// Applies the token at <paramref name="i"/> to the builder, advancing <paramref name="i"/> past a
    /// consumed value. Returns false to abort parsing (help requested, or a flag is missing/invalid).
    /// </summary>
    private static bool Consume(Builder b, string[] args, ref int i)
    {
        switch (args[i])
        {
            case "--no-semantic":
                b.NoSemantic = true;
                return true;
            case "--no-dedup":
                b.NoDedup = true;
                return true;
            case "-h":
            case "--help":
                return false;
            default:
                // Flags that take a value consume the next token; everything else is the path.
                if (!ValuedOptions.Contains(args[i]))
                {
                    // Reject an unrecognized flag-looking token rather than silently treating it as the
                    // path. Swallowing a typo'd flag (e.g. `--fail-no` for `--fail-on`) would drop the CI
                    // gate and let a dirty repo exit 0 — a silent correctness failure. Usage error path.
                    if (args[i].StartsWith('-'))
                    {
                        Console.Error.WriteLine($"unknown option: '{args[i]}'");
                        return false;
                    }
                    b.Path ??= args[i];
                    return true;
                }
                if (++i >= args.Length) return false;
                return ApplyValued(b, args[i - 1], args[i]);
        }
    }

    /// <summary>Flags that consume the following token as their value.</summary>
    private static readonly HashSet<string> ValuedOptions = new(StringComparer.Ordinal)
        { "--format", "--json", "--top", "--max-degree", "--exclude", "--fail-on", "--config" };

    private static bool ApplyValued(Builder b, string flag, string value)
    {
        switch (flag)
        {
            case "--format":
                b.Format = value.Equals("json", StringComparison.OrdinalIgnoreCase)
                    ? OutputFormat.Json
                    : OutputFormat.Console;
                return true;
            case "--json":
                b.JsonPath = value;
                return true;
            case "--top":
                return int.TryParse(value, out b.Top);
            case "--max-degree":
                return int.TryParse(value, out b.MaxDegree) && b.MaxDegree >= 1;
            case "--exclude":
                b.Exclude.Add(value);
                return true;
            case "--fail-on":
                return TryParseFailOn(value, b.FailOn);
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
        public OutputFormat Format = OutputFormat.Console;
        public string? JsonPath;
        public int Top = DefaultTopRows;
        public bool NoSemantic;
        public int MaxDegree = Environment.ProcessorCount;
        public bool NoDedup;
        public readonly List<string> Exclude = new();
        public readonly Dictionary<string, double> FailOn = new();
        public string? ConfigPath;

        public CliOptions? Build() => Path is null
            ? null
            : new CliOptions(Path, Format, JsonPath, Top, NoSemantic, MaxDegree, NoDedup, Exclude, FailOn, ConfigPath);
    }

    private static readonly HashSet<string> FailOnMetrics =
        new(StringComparer.OrdinalIgnoreCase) { "cyclomatic", "cognitive", "mi", "nesting", "lcom4", "coupling" };

    private static bool TryParseFailOn(string spec, Dictionary<string, double> into)
    {
        var eq = spec.IndexOf('=');
        if (eq <= 0) return false;
        var metric = spec[..eq].Trim().ToLowerInvariant();
        if (!FailOnMetrics.Contains(metric)) return false;
        if (!double.TryParse(spec[(eq + 1)..], out var value)) return false;
        into[metric] = value;
        return true;
    }

    public static void PrintUsage()
    {
        Console.WriteLine("codemetrics <path> [--format console|json] [--json <file>] [--top N]");
        Console.WriteLine("           [--no-semantic] [--max-degree N] [--no-dedup] [--exclude <glob>]");
        Console.WriteLine("           [--fail-on <metric>=<value>]");
        Console.WriteLine();
        Console.WriteLine("  <path>          directory or .cs file to analyze");
        Console.WriteLine("  --format        console (default) or json to stdout");
        Console.WriteLine("  --json <file>   also write full results as json to <file>");
        Console.WriteLine("  --top N         rows per console table (default 10)");
        Console.WriteLine("  --no-semantic   skip type/namespace metrics; syntactic only, constant memory,");
        Console.WriteLine("                  no compilation (for very large repositories)");
        Console.WriteLine($"  --max-degree N  parallelism (default {Environment.ProcessorCount}, this machine)");
        Console.WriteLine("  --no-dedup      do not collapse byte-identical files (dedup is on by default)");
        Console.WriteLine("  --exclude <g>   skip paths matching glob (repeatable; substring if no wildcard)");
        Console.WriteLine("  --fail-on <m>=<v>  exit non-zero if any finding breaches; repeatable.");
        Console.WriteLine("                  m: cyclomatic|cognitive|nesting|lcom4|coupling (max) or mi (min)");
        Console.WriteLine("  --config <file> .dependably-check JSON to read failOn/exclude defaults from.");
        Console.WriteLine("                  Discovered from <path> up to the repo root when omitted; CLI");
        Console.WriteLine("                  --fail-on/--exclude override/extend it.");
    }
}
