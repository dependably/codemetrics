using System.Text.Json;

namespace CodeMetrics;

/// <summary>
/// The command-line entry point, factored out of the top-level <c>Program.cs</c> so it can be driven
/// from tests. Returns the process exit code: 0 success, 1 usage/path/config error, 2 a breached
/// <c>--fail-on</c> gate.
/// </summary>
public static class App
{
    /// <summary>Process exit code when a <c>--fail-on</c> threshold is breached (the CI gate).</summary>
    private const int GateBreachExitCode = 2;

    public static int Run(string[] args)
    {
        var options = CliArgs.Parse(args);
        if (options is null)
        {
            CliArgs.PrintUsage();
            return 1;
        }

        if (!Directory.Exists(options.Path) && !File.Exists(options.Path))
        {
            Console.Error.WriteLine($"path not found: {options.Path}");
            return 1;
        }

        // Shared .dependably-check config, discovered from the analysis target up to the repo root.
        // CLI options win: --fail-on overrides a config threshold for the same metric; --exclude adds
        // to the config's globs.
        try
        {
            options = ApplyConfig(options);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
        {
            Console.Error.WriteLine($"config error: {ex.Message}");
            return 1;
        }

        var report = RunAnalysis(options);

        if (options.Format == OutputFormat.Console)
            ConsoleReporter.Write(report, options.Top);

        // CI gate: non-zero exit when --fail-on thresholds are breached.
        if (options.FailOn.Count > 0 && report.Meta.GateBreaches > 0)
        {
            Console.Error.WriteLine($"gate: {report.Meta.GateBreaches} finding(s) breached --fail-on thresholds");
            return GateBreachExitCode;
        }

        return 0;
    }

    private static CliOptions ApplyConfig(CliOptions options)
    {
        var startDir = Directory.Exists(options.Path)
            ? options.Path
            : Path.GetDirectoryName(Path.GetFullPath(options.Path)) ?? Directory.GetCurrentDirectory();
        var config = CodeMetricsConfig.Load(options.ConfigPath, startDir);

        var failOn = new Dictionary<string, double>(config.FailOn, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in options.FailOn) failOn[kv.Key] = kv.Value; // CLI overrides per metric
        var exclude = config.Exclude.Concat(options.Exclude).Distinct(StringComparer.Ordinal).ToList();

        return options with { FailOn = failOn, Exclude = exclude };
    }

    private static AnalysisReport RunAnalysis(CliOptions options)
    {
        // Set up streaming JSON sinks. Per-method records are written as they are produced, so the full
        // method list is never held in memory (critical for very large repositories and --no-semantic).
        var sinks = new List<JsonResultStream>();
        if (options.JsonPath is not null) sinks.Add(JsonResultStream.ToFile(options.JsonPath));
        if (options.Format == OutputFormat.Json) sinks.Add(JsonResultStream.ToStdout());

        var report = RepositoryAnalyzer.Analyze(options, BuildSink(sinks));

        foreach (var s in sinks) s.Finish(report);
        if (options.JsonPath is not null) Console.Error.WriteLine($"wrote {options.JsonPath}");
        return report;
    }

    private static Action<MethodMetric>? BuildSink(List<JsonResultStream> sinks)
    {
        if (sinks.Count == 0) return null;
        var gate = new object();
        foreach (var s in sinks) s.Begin();
        return m =>
        {
            lock (gate)
                foreach (var s in sinks) s.WriteMethod(m);
        };
    }
}
