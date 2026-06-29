using System.Text.Json;

namespace CodeMetrics;

/// <summary>
/// Streams an <c>{ Methods, Types, Namespaces, Diagnoses, Summary, Meta }</c> JSON document directly
/// to a stream via <see cref="Utf8JsonWriter"/>. Methods are written incrementally as the analyzer
/// produces them; the remaining (bounded) sections and the summary are written on <see cref="Finish"/>.
/// Element shapes are identical to a whole-graph serialization — only the top-level property order
/// differs (Summary is emitted last because it depends on every method).
/// </summary>
internal sealed class JsonResultStream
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
