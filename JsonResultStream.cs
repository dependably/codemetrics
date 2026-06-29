using System.Text.Json;

namespace CodeMetrics;

/// <summary>
/// Streams the shared Dependably finding-schema v1 envelope directly to a stream via
/// <see cref="Utf8JsonWriter"/>. The document is:
/// <code>
/// { tool, toolVersion, schemaVersion, target,
///   extra: { metrics: { Methods[], Types[], Namespaces[], Summary }, Meta },
///   summary: { scanned, findings, bySeverity, exitCode },
///   findings: [ ... ] }
/// </code>
/// Per-method metric records are streamed into <c>extra.metrics.Methods</c> as the analyzer produces
/// them (the full method list is never materialized); the bounded sections, the summary, and the
/// interpreted <c>findings</c> (diagnoses) are written on <see cref="Finish"/>. <c>findings</c> is always
/// COMPLETE — never a truncated subset of the human output.
/// </summary>
internal sealed class JsonResultStream
{
    private const string SchemaVersion = "1.0";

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

    /// <summary>Opens the envelope through <c>extra.metrics.Methods</c>, ready to stream method records.</summary>
    public void Begin(string toolVersion, string target)
    {
        _writer.WriteStartObject();
        _writer.WriteString("tool", "codemetrics");
        _writer.WriteString("toolVersion", toolVersion);
        _writer.WriteString("schemaVersion", SchemaVersion);
        _writer.WriteString("target", target);
        _writer.WritePropertyName("extra");
        _writer.WriteStartObject();
        _writer.WritePropertyName("metrics");
        _writer.WriteStartObject();
        _writer.WritePropertyName("Methods");
        _writer.WriteStartArray();
    }

    public void WriteMethod(MethodMetric metric) => JsonSerializer.Serialize(_writer, metric, ElementOptions);

    public void Finish(AnalysisReport report, int exitCode)
    {
        _writer.WriteEndArray();                          // close extra.metrics.Methods
        WriteArray("Types", report.Types);
        WriteArray("Namespaces", report.Namespaces);
        _writer.WritePropertyName("Summary");
        JsonSerializer.Serialize(_writer, report.Summary, ElementOptions);
        _writer.WriteEndObject();                          // close extra.metrics
        _writer.WritePropertyName("Meta");
        JsonSerializer.Serialize(_writer, report.Meta, ElementOptions);
        _writer.WriteEndObject();                          // close extra

        WriteSummary(report, exitCode);
        WriteFindings(report.Diagnoses);

        _writer.WriteEndObject();                          // close root
        _writer.Flush();
        _stream.Write("\n"u8);
        _stream.Flush();
        if (_ownsStream) _stream.Dispose(); else _writer.Dispose();
    }

    private void WriteSummary(AnalysisReport report, int exitCode)
    {
        int critical = 0, high = 0, moderate = 0, low = 0, info = 0;
        foreach (var d in report.Diagnoses)
            switch (Diagnostics.SeverityLadder(d.Severity))
            {
                case "critical": critical++; break;
                case "high": high++; break;
                case "moderate": moderate++; break;
                case "low": low++; break;
                default: info++; break;
            }

        _writer.WritePropertyName("summary");
        _writer.WriteStartObject();
        _writer.WriteNumber("scanned", report.Meta.FilesAnalyzed);
        _writer.WriteNumber("findings", report.Diagnoses.Count);
        _writer.WritePropertyName("bySeverity");
        _writer.WriteStartObject();
        _writer.WriteNumber("critical", critical);
        _writer.WriteNumber("high", high);
        _writer.WriteNumber("moderate", moderate);
        _writer.WriteNumber("low", low);
        _writer.WriteNumber("info", info);
        _writer.WriteEndObject();
        _writer.WriteNumber("exitCode", exitCode);
        _writer.WriteEndObject();
    }

    private void WriteFindings(IReadOnlyList<Diagnosis> diagnoses)
    {
        _writer.WritePropertyName("findings");
        _writer.WriteStartArray();
        foreach (var d in diagnoses) WriteFinding(d);
        _writer.WriteEndArray();
    }

    private void WriteFinding(Diagnosis d)
    {
        _writer.WriteStartObject();
        _writer.WriteString("severity", Diagnostics.SeverityLadder(d.Severity));
        _writer.WriteString("ruleId", d.Kind);
        _writer.WriteString("category", Diagnostics.Category(d.Kind));
        _writer.WriteString("message", $"{d.Title}: {d.Detail}");

        var (file, line) = ResolveLocation(d);
        _writer.WritePropertyName("location");
        _writer.WriteStartObject();
        if (file is null) _writer.WriteNull("file"); else _writer.WriteString("file", file);
        if (line is null) _writer.WriteNull("line"); else _writer.WriteNumber("line", line.Value);
        _writer.WriteNull("column");                       // codemetrics does not track columns
        _writer.WriteEndObject();

        var remediation = Diagnostics.Remediation(d.Kind);
        if (remediation is null) _writer.WriteNull("remediation");
        else _writer.WriteString("remediation", remediation);
        _writer.WriteEndObject();
    }

    /// <summary>
    /// Resolves a diagnosis' <c>location</c> from its <see cref="Diagnosis.Location"/> string.
    /// Namespace-scoped diagnoses (architectural-rigidity) are not file-scoped → file/line null.
    /// File-scoped diagnoses carry "<c>file.cs</c>" (type) or "<c>file.cs:line</c>" (method).
    /// </summary>
    private static (string? File, int? Line) ResolveLocation(Diagnosis d)
    {
        if (d.Kind == "architectural-rigidity") return (null, null);
        var loc = d.Location;
        int colon = loc.LastIndexOf(':');
        if (colon > 0 && int.TryParse(loc.AsSpan(colon + 1), out var line))
            return (loc[..colon], line);
        return (loc, null);
    }

    private void WriteArray<T>(string name, IReadOnlyList<T> items)
    {
        _writer.WritePropertyName(name);
        _writer.WriteStartArray();
        foreach (var item in items) JsonSerializer.Serialize(_writer, item, ElementOptions);
        _writer.WriteEndArray();
    }
}
