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

var result = new RepositoryAnalyzer().Analyze(options.Path);

if (options.JsonPath is not null || options.Format == OutputFormat.Json)
{
    var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });

    if (options.JsonPath is not null)
    {
        File.WriteAllText(options.JsonPath, json);
        Console.Error.WriteLine($"wrote {options.JsonPath}");
    }

    if (options.Format == OutputFormat.Json)
        Console.WriteLine(json);
}

if (options.Format == OutputFormat.Console)
    ConsoleReporter.Write(result, options.Top);

return 0;
