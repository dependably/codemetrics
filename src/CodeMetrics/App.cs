using System.Reflection;
using System.Text.Json;

namespace CodeMetrics;

/// <summary>
/// The command-line entry point, factored out of the top-level <c>Program.cs</c> so it can be driven
/// from tests. Returns the process exit code per the suite-wide convention:
/// <list type="bullet">
/// <item><description><c>0</c> - ran OK, nothing actionable (clean), or <c>--help</c>/<c>--version</c>.</description></item>
/// <item><description><c>1</c> - ran OK but a <c>--fail-on</c> gate was breached (the CI/hook BLOCK signal).</description></item>
/// <item><description><c>2</c> - usage error (bad flag/arg) or operational error (bad path, bad config, unexpected exception).</description></item>
/// </list>
/// </summary>
public static class App
{
    /// <summary>Exit code when a <c>--fail-on</c> threshold is breached: findings/BLOCK signal (suite convention).</summary>
    private const int GateBreachExitCode = 1;

    /// <summary>Exit code for a usage error (bad flag or argument).</summary>
    private const int UsageErrorExitCode = 2;

    /// <summary>Exit code for an operational error (bad input path, bad config, or an unexpected exception).</summary>
    private const int OperationalErrorExitCode = 2;

    /// <summary>
    /// <c>--fail-on</c> metrics evaluated only in the semantic tier; under <c>--no-semantic</c> they are
    /// inert, so combining them is a usage error rather than a silent no-op gate.
    /// </summary>
    private static readonly string[] SemanticOnlyGates = { "lcom4", "coupling" };

    public static int Run(string[] args)
    {
        // Top-level guard: an unexpected failure becomes a clear one-line stderr message and exit 2,
        // not an uncontrolled crash (~134) with a stack trace dumped at the user.
        try
        {
            return RunCore(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return OperationalErrorExitCode;
        }
    }

    private static int RunCore(string[] args)
    {
        var parse = CliArgs.Parse(args);
        if (ResolveEarlyExit(parse) is { } earlyExit) return earlyExit;

        var options = parse.Options!;

        if (!Directory.Exists(options.Path) && !File.Exists(options.Path))
        {
            Console.Error.WriteLine($"path not found: {options.Path}");
            return OperationalErrorExitCode; // bad input path is an operational error
        }

        if (ResolveAnalysisRoot(options.Path) is not { } root)
        {
            Console.Error.WriteLine(
                $"unsupported path: {options.Path} (expected a directory, a .cs file, a .csproj, or a .sln/.slnx)");
            return OperationalErrorExitCode; // analyzing nothing and exiting 0 would read as a clean repo
        }
        options = options with { Path = root };

        // Shared `.dependably-check` config, discovered from the analysis target up to the repo root.
        // CLI options win: --fail-on overrides a config threshold for the same metric; --exclude adds
        // to the config's globs.
        try
        {
            options = ApplyConfig(options);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException
                                       or IOException or UnauthorizedAccessException
                                       or DependablyConfigException)
        {
            // IOException also stands in for DirectoryNotFoundException and other OS-level read
            // failures, and UnauthorizedAccessException for a permission-denied config file.
            // DependablyConfigException carries the shared typed error codes (CONFIG_SHAPE,
            // CONFIG_VERSION, INVALID_SEVERITY, EXCEPTION_*, …) — all operational config errors.
            Console.Error.WriteLine($"config error: {ex.Message}");
            return OperationalErrorExitCode; // bad/missing config is an operational error
        }

        if (CheckInertSemanticGates(options) is { } gateError) return gateError;

        // Set up streaming JSON sinks. Per-method records are written as they are produced, so the full
        // method list is never held in memory (critical for very large repositories and --no-semantic).
        var sinks = new List<JsonResultStream>();
        if (options.JsonPath is not null) sinks.Add(JsonResultStream.ToFile(options.JsonPath));
        if (options.Format == OutputFormat.Json) sinks.Add(JsonResultStream.ToStdout());

        var (report, exitCode, gated) = RunAnalysis(options, sinks);

        // Exception notices (suppressed count, unused, expired) are stderr-only and never gate (spec §6).
        if (report.ExceptionNotices is { Count: > 0 } notices)
            foreach (var notice in notices) Console.Error.WriteLine($"note: {notice}");

        if (options.Format == OutputFormat.Human)
            ConsoleReporter.Write(report, options.Top);

        if (gated)
            Console.Error.WriteLine($"gate: {report.Meta.GateBreaches} finding(s) breached --fail-on thresholds");

        return exitCode;
    }

    private static readonly string[] ProjectFileExtensions = { ".csproj", ".sln", ".slnx" };

    /// <summary>
    /// Maps the path argument to what the analyzer walks: a directory or a single <c>.cs</c> file is
    /// used as given, and a project/solution file stands for the directory that contains it (the
    /// sources of an SDK-style project live beside its <c>.csproj</c>, and a solution sits at the root
    /// of the tree it describes). Returns null for any other file: the analyzer would discover no
    /// sources for it and report an empty, clean-looking run.
    /// </summary>
    internal static string? ResolveAnalysisRoot(string path)
    {
        if (Directory.Exists(path)) return path;

        var extension = Path.GetExtension(path);
        if (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)) return path;
        if (!ProjectFileExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) return null;

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        return string.IsNullOrEmpty(directory) ? null : directory;
    }

    /// <summary>
    /// Maps a non-Ok parse outcome (help/version/usage error) to its exit code, printing the
    /// appropriate output, or returns null when parsing succeeded and analysis should proceed.
    /// </summary>
    private static int? ResolveEarlyExit(CliParse parse)
    {
        switch (parse.Status)
        {
            case CliStatus.Help:
                CliArgs.PrintUsage();                // help is requested output -> stdout, exit 0
                return 0;
            case CliStatus.Version:
                Console.WriteLine($"codemetrics {ToolVersion()}");
                return 0;
            case CliStatus.UsageError:
                CliArgs.PrintUsage(Console.Error);   // usage error -> usage to stderr, exit 2
                return UsageErrorExitCode;
            default:
                return null;
        }
    }

    /// <summary>
    /// Gate integrity: the lcom4/coupling thresholds are only evaluated in the semantic tier
    /// (RepositoryAnalyzer.CountTypeGateBreaches), so under --no-semantic they can never fire and the
    /// process would exit 0 on a dirty repo - a gate the operator believes is armed. Returns the usage
    /// error code for that inert combination (checked after ApplyConfig, so a config-sourced failOn is
    /// caught too), or null when the configuration is sound.
    /// </summary>
    private static int? CheckInertSemanticGates(CliOptions options)
    {
        if (!options.NoSemantic) return null;

        var inertGates = SemanticOnlyGates
            .Where(g => options.FailOn.ContainsKey(g))
            .ToList();
        if (inertGates.Count == 0) return null;

        Console.Error.WriteLine(
            $"usage error: --fail-on {string.Join("/", inertGates)} require(s) the semantic tier " +
            "and cannot be evaluated under --no-semantic (the gate would silently never fire)");
        return UsageErrorExitCode;
    }

    /// <summary>
    /// Runs the analysis, resolves the exit code (gate breach -> 1) BEFORE finishing the JSON so the
    /// envelope's summary.exitCode is the real process code, and finishes every sink. Any exception
    /// during analysis aborts every sink (disposing writer+stream and deleting the partial .tmp file so
    /// no corrupt JSON is left at the requested output path) and rethrows to the top-level guard.
    /// </summary>
    private static (AnalysisReport Report, int ExitCode, bool Gated) RunAnalysis(
        CliOptions options, List<JsonResultStream> sinks)
    {
        // All sinks are opened (Begin called in BuildSink).
        try
        {
            var report = RepositoryAnalyzer.Analyze(options, BuildSink(sinks, options));

            // CI gate: exit 1 (the BLOCK signal) when --fail-on thresholds are breached.
            bool gateConfigured = options.FailOn.Count > 0 || options.FailOnSeverity is not null;
            bool gated = gateConfigured && report.Meta.GateBreaches > 0;
            int exitCode = gated ? GateBreachExitCode : 0;

            foreach (var s in sinks) s.Finish(report, exitCode);
            if (options.JsonPath is not null) Console.Error.WriteLine($"wrote {options.JsonPath}");

            return (report, exitCode, gated);
        }
        catch
        {
            // Abort every sink: disposes writer+stream and deletes the partial .tmp file.
            foreach (var s in sinks)
            {
                try { s.Dispose(); }
                catch { /* Best-effort cleanup on an already-failing path: a dispose failure must not mask the original exception. */ }
            }
            throw;
        }
    }

    /// <summary>
    /// The tool version, read from the assembly's informational version (the NuGet package version,
    /// stamped at build) with any build/SCM metadata suffix (after '+') trimmed.
    /// </summary>
    internal static string ToolVersion()
    {
        var asm = typeof(App).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus >= 0 ? info[..plus] : info;
        }
        return asm.GetName().Version?.ToString() ?? "unknown";
    }

    private static CliOptions ApplyConfig(CliOptions options)
    {
        var startDir = Directory.Exists(options.Path)
            ? options.Path
            : Path.GetDirectoryName(Path.GetFullPath(options.Path)) ?? Directory.GetCurrentDirectory();
        var config = CodeMetricsConfig.Load(options.ConfigPath, startDir);

        // Deprecation / unknown-key / rewrite notices go to stderr and never affect exit codes
        // or JSON payloads (spec §2.7).
        foreach (var w in config.Warnings) Console.Error.WriteLine($"warning: {w.Message}");

        var failOn = new Dictionary<string, double>(config.FailOn, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in options.FailOn) failOn[kv.Key] = kv.Value; // CLI overrides per metric
        var exclude = config.Exclude.Concat(options.Exclude).Distinct(StringComparer.Ordinal).ToList();
        var failOnSeverity = options.FailOnSeverity ?? config.FailOnSeverity; // CLI severity wins over config

        return options with
        {
            FailOn = failOn,
            Exclude = exclude,
            FailOnSeverity = failOnSeverity,
            Exceptions = config.Exceptions,
        };
    }

    private static Action<MethodMetric>? BuildSink(List<JsonResultStream> sinks, CliOptions options)
    {
        if (sinks.Count == 0) return null;
        var gate = new object();
        foreach (var s in sinks) s.Begin(ToolVersion(), options.Path);
        return m =>
        {
            lock (gate)
                foreach (var s in sinks) s.WriteMethod(m);
        };
    }
}
