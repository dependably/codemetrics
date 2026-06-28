using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeMetrics.Tests;

/// <summary>Helpers for parsing snippets and driving the analyzer over throwaway files.</summary>
internal static class TestSupport
{
    /// <summary>Parses a single method's body from a member snippet wrapped in a class.</summary>
    public static SyntaxNode? MethodBody(string member)
    {
        var tree = CSharpSyntaxTree.ParseText("class C {\n" + member + "\n}");
        var m = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().First();
        return m.Body ?? (SyntaxNode?)m.ExpressionBody;
    }

    public static BodyMetrics Compute(string member) => Complexity.Compute(MethodBody(member));

    /// <summary>Writes sources to a temp dir and runs the analyzer; cleans up after the callback.</summary>
    public static AnalysisReport Analyze(
        IReadOnlyDictionary<string, string> files,
        Func<string, CliOptions>? optionsFor = null,
        Action<MethodMetric>? sink = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var (name, content) in files)
            {
                var full = Path.Combine(dir, name);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
            }
            var options = (optionsFor ?? DefaultOptions)(dir);
            return new RepositoryAnalyzer().Analyze(options, sink);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) { Console.Error.WriteLine($"cleanup failed for {dir}: {ex.Message}"); }
        }
    }

    public static CliOptions DefaultOptions(string path) => new(
        path, OutputFormat.Console, JsonPath: null, Top: 50,
        NoSemantic: false, MaxDegree: 4, NoDedup: false,
        Exclude: Array.Empty<string>(), FailOn: new Dictionary<string, double>(),
        ConfigPath: null);
}
