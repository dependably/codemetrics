namespace CodeMetrics;

public enum OutputFormat { Console, Json }

public sealed record CliOptions(
    string Path,
    OutputFormat Format,
    string? JsonPath,
    int Top,
    bool NoSemantic,
    int MaxDegree);

public static class CliArgs
{
    public static CliOptions? Parse(string[] args)
    {
        if (args.Length == 0) return null;

        string? path = null;
        var format = OutputFormat.Console;
        string? jsonPath = null;
        int top = 10;
        bool noSemantic = false;
        int maxDegree = Environment.ProcessorCount;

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
                case "-h":
                case "--help":
                    return null;
                default:
                    path ??= args[i];
                    break;
            }
        }

        return path is null ? null : new CliOptions(path, format, jsonPath, top, noSemantic, maxDegree);
    }

    public static void PrintUsage()
    {
        Console.WriteLine("codemetrics <path> [--format console|json] [--json <file>] [--top N]");
        Console.WriteLine("           [--no-semantic] [--max-degree N]");
        Console.WriteLine();
        Console.WriteLine("  <path>          directory or .cs file to analyze");
        Console.WriteLine("  --format        console (default) or json to stdout");
        Console.WriteLine("  --json <file>   also write full results as json to <file>");
        Console.WriteLine("  --top N         rows per console table (default 10)");
        Console.WriteLine("  --no-semantic   skip type/namespace metrics; syntactic only, constant memory,");
        Console.WriteLine("                  no compilation (for very large repositories)");
        Console.WriteLine($"  --max-degree N  parallelism (default {Environment.ProcessorCount}, this machine)");
    }
}
