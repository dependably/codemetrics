using Xunit;

namespace CodeMetrics.Tests;

public class CodeMetricsConfigTests : IDisposable
{
    private readonly string _dir;

    public CodeMetricsConfigTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "cm-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) { Console.Error.WriteLine($"cleanup failed for {_dir}: {ex.Message}"); }
        GC.SuppressFinalize(this);
    }

    private string Write(string name, string content)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void ReadsCodemetricsSection()
    {
        var path = Write(".dependably-check",
            """{ "codemetrics": { "failOn": { "cyclomatic": 25, "mi": 20 }, "exclude": ["/legacy/", "Gen.cs"] } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]);
        Assert.Equal(20, cfg.FailOn["mi"]);
        Assert.Contains("/legacy/", cfg.Exclude);
        Assert.Contains("Gen.cs", cfg.Exclude);
    }

    [Fact]
    public void IgnoresUnknownMetricsAndSections()
    {
        var path = Write(".dependably-check",
            """{ "other": { "x": 1 }, "codemetrics": { "failOn": { "bogus": 5, "cognitive": 30 } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.False(cfg.FailOn.ContainsKey("bogus"));
        Assert.Equal(30, cfg.FailOn["cognitive"]);
    }

    [Fact]
    public void ReadsFailOnSeverity()
    {
        var path = Write(".dependably-check",
            """{ "codemetrics": { "failOn": { "severity": "high", "cyclomatic": 25 } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(Severity.High, cfg.FailOnSeverity);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]); // severity coexists with metric thresholds
    }

    [Fact]
    public void IgnoresUnknownFailOnSeverity()
    {
        var path = Write(".dependably-check", """{ "codemetrics": { "failOn": { "severity": "bogus" } } }""");
        Assert.Null(CodeMetricsConfig.Load(path, _dir).FailOnSeverity);
    }

    [Fact]
    public void CodemetricsSeverityOverridesCommon()
    {
        var path = Write(".dependably-check",
            """{ "common": { "failOn": { "severity": "low" } }, "codemetrics": { "failOn": { "severity": "critical" } } }""");
        Assert.Equal(Severity.Critical, CodeMetricsConfig.Load(path, _dir).FailOnSeverity);
    }

    [Fact]
    public void MissingExplicitFileThrows()
        => Assert.Throws<FileNotFoundException>(() => CodeMetricsConfig.Load(Path.Combine(_dir, "nope.json"), _dir));

    [Fact]
    public void MalformedJsonThrowsInvalidData()
    {
        var path = Write(".dependably-check", "{ not json ");
        Assert.Throws<InvalidDataException>(() => CodeMetricsConfig.Load(path, _dir));
    }

    [Fact]
    public void NoFileFoundReturnsEmpty()
    {
        // A fresh temp dir tree with no .dependably-check and no .git above it within the temp root.
        var sub = Path.Combine(_dir, "a", "b");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(_dir, ".git"), ""); // repo boundary at _dir
        var cfg = CodeMetricsConfig.Load(null, sub);
        Assert.Same(CodeMetricsConfig.Empty, cfg);
    }

    [Fact]
    public void DiscoversByWalkingUp()
    {
        Write(".dependably-check", """{ "codemetrics": { "failOn": { "lcom4": 3 } } }""");
        var sub = Path.Combine(_dir, "x", "y");
        Directory.CreateDirectory(sub);
        var cfg = CodeMetricsConfig.Load(null, sub);
        Assert.Equal(3, cfg.FailOn["lcom4"]);
    }
}
