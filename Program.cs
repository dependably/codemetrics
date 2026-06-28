using System.Text.Json;
using CodeMetrics;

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
    var startDir = Directory.Exists(options.Path)
        ? options.Path
        : Path.GetDirectoryName(Path.GetFullPath(options.Path)) ?? Directory.GetCurrentDirectory();
    var config = CodeMetricsConfig.Load(options.ConfigPath, startDir);

    var failOn = new Dictionary<string, double>(config.FailOn, StringComparer.OrdinalIgnoreCase);
    foreach (var kv in options.FailOn) failOn[kv.Key] = kv.Value; // CLI overrides per metric
    var exclude = config.Exclude.Concat(options.Exclude).Distinct(StringComparer.Ordinal).ToList();

    options = options with { FailOn = failOn, Exclude = exclude };
}
catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
{
    Console.Error.WriteLine($"config error: {ex.Message}");
    return 1;
}

// Set up streaming JSON sinks. Per-method records are written as they are produced, so the full
// method list is never held in memory (critical for very large repositories and for --no-semantic).
var sinks = new List<JsonResultStream>();
if (options.JsonPath is not null) sinks.Add(JsonResultStream.ToFile(options.JsonPath));
if (options.Format == OutputFormat.Json) sinks.Add(JsonResultStream.ToStdout());

Action<MethodMetric>? methodSink = null;
if (sinks.Count > 0)
{
    var gate = new object();
    foreach (var s in sinks) s.Begin();
    methodSink = m =>
    {
        lock (gate)
            foreach (var s in sinks) s.WriteMethod(m);
    };
}

var report = new RepositoryAnalyzer().Analyze(options, methodSink);

foreach (var s in sinks) s.Finish(report);
if (options.JsonPath is not null) Console.Error.WriteLine($"wrote {options.JsonPath}");

if (options.Format == OutputFormat.Console)
    ConsoleReporter.Write(report, options.Top);

// CI gate: non-zero exit when --fail-on thresholds are breached.
if (options.FailOn.Count > 0 && report.Meta.GateBreaches > 0)
{
    Console.Error.WriteLine($"gate: {report.Meta.GateBreaches} finding(s) breached --fail-on thresholds");
    return 2;
}

return 0;

/// <summary>
/// Streams an <c>{ Methods, Types, Namespaces, Summary }</c> JSON document directly to a stream via
/// <see cref="Utf8JsonWriter"/>. Methods are written incrementally as the analyzer produces them;
/// the remaining (bounded) sections and the summary are written on <see cref="Finish"/>. Element
/// shapes are identical to the previous whole-graph serialization — only the top-level property
/// order differs (Summary is emitted last because it depends on every method).
/// </summary>
sealed class JsonResultStream
{
    private static readonly JsonSerializerOptions ElementOptions = new() { WriteIndented = true };

    private readonly Stream _stream;
    private readonly Utf8JsonWriter _writer;
    private readonly bool _ownsStream;

    private JsonResultStream(Stream stream, bool ownsStream)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        _writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
    }

    public static JsonResultStream ToFile(string path)
        => new(new FileStream(path, FileMode.Create, FileAccess.Write), ownsStream: true);

    public static JsonResultStream ToStdout()
        => new(Console.OpenStandardOutput(), ownsStream: false);

    public void Begin()
    {
        _writer.WriteStartObject();
        _writer.WritePropertyName("Methods");
        _writer.WriteStartArray();
    }

    public void WriteMethod(MethodMetric metric) => JsonSerializer.Serialize(_writer, metric, ElementOptions);

    public void Finish(AnalysisReport report)
    {
        _writer.WriteEndArray();
        WriteArray("Types", report.Types);
        WriteArray("Namespaces", report.Namespaces);
        WriteArray("Diagnoses", report.Diagnoses);
        _writer.WritePropertyName("Summary");
        JsonSerializer.Serialize(_writer, report.Summary, ElementOptions);
        _writer.WritePropertyName("Meta");
        JsonSerializer.Serialize(_writer, report.Meta, ElementOptions);
        _writer.WriteEndObject();
        _writer.Flush();
        _stream.Write("\n"u8);
        _stream.Flush();
        if (_ownsStream) _stream.Dispose(); else _writer.Dispose();
    }

    private void WriteArray<T>(string name, IReadOnlyList<T> items)
    {
        _writer.WritePropertyName(name);
        _writer.WriteStartArray();
        foreach (var item in items) JsonSerializer.Serialize(_writer, item, ElementOptions);
        _writer.WriteEndArray();
    }
}
