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

        string? path = null;
        var format = OutputFormat.Console;
        string? jsonPath = null;
        int top = DefaultTopRows;
        bool noSemantic = false;
        int maxDegree = Environment.ProcessorCount;
        bool noDedup = false;
        var exclude = new List<string>();
        var failOn = new Dictionary<string, double>();
        string? configPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--format":
                    if (++i >= args.Length) return null;
                    format = args[i].Equals("json", StringComparison.OrdinalIgnoreCase)
                        ? OutputFormat.Json
                        : OutputFormat.Console;
                    break;
                case "--json":
                    if (++i >= args.Length) return null;
                    jsonPath = args[i];
                    break;
                case "--top":
                    if (++i >= args.Length || !int.TryParse(args[i], out top)) return null;
                    break;
                case "--no-semantic":
                    noSemantic = true;
                    break;
                case "--max-degree":
                    if (++i >= args.Length || !int.TryParse(args[i], out maxDegree) || maxDegree < 1)
                        return null;
                    break;
                case "--no-dedup":
                    noDedup = true;
                    break;
                case "--exclude":
                    if (++i >= args.Length) return null;
                    exclude.Add(args[i]);
                    break;
                case "--fail-on":
                    if (++i >= args.Length || !TryParseFailOn(args[i], failOn)) return null;
                    break;
                case "--config":
                    if (++i >= args.Length) return null;
                    configPath = args[i];
                    break;
                case "-h":
                case "--help":
                    return null;
                default:
                    path ??= args[i];
                    break;
            }
        }

        return path is null
            ? null
            : new CliOptions(path, format, jsonPath, top, noSemantic, maxDegree, noDedup, exclude, failOn, configPath);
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
