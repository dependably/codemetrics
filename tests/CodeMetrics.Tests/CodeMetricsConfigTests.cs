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
    public void InvalidFailOnSeverityThrows()
    {
        // The `severity` key is a KNOWN key: a non-ladder value ("bogus") is a loud error (routed to
        // `config error:` / exit 2 by App.cs), not a silent no-op that disables the gate. This is the
        // former IgnoresUnknownFailOnSeverity test, whose silent-ignore expectation is intentionally
        // reversed by to match the CLI's `--fail-on severity=bogus` exit 2.
        var path = Write(".dependably-check", """{ "codemetrics": { "failOn": { "severity": "bogus" } } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("INVALID_FAIL_ON", ex.Code);
    }

    [Fact]
    public void FailOnSeverityMediumThrows()
    {
        // "medium" is a plausible misspelling: the ladder band is spelled "moderate", so "medium"
        // used to silently disable the severity gate. It is now a loud InvalidDataException.
        var path = Write(".dependably-check", """{ "codemetrics": { "failOn": { "severity": "medium" } } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Contains("severity", ex.Message);
        Assert.Equal("INVALID_FAIL_ON", ex.Code);
    }

    [Fact]
    public void ValidFailOnSeverityModerateLoads()
    {
        // The correctly-spelled ladder band loads fine (Severity.Medium is the "moderate" rung).
        var path = Write(".dependably-check", """{ "codemetrics": { "failOn": { "severity": "moderate", "cyclomatic": 25 } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(Severity.Medium, cfg.FailOnSeverity);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]);
    }

    [Fact]
    public void StringMetricThresholdThrows()
    {
        // A KNOWN metric key whose value is a JSON string ("25") instead of a number used to be
        // silently dropped, disabling the threshold. It is now a loud InvalidDataException.
        var path = Write(".dependably-check", """{ "codemetrics": { "failOn": { "cyclomatic": "25" } } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Contains("cyclomatic", ex.Message);
        Assert.Equal("INVALID_FAIL_ON", ex.Code);
    }

    [Fact]
    public void UnknownFailOnKeyWithBadValueStillIgnored()
    {
        // Tolerance preserved: an UNRECOGNISED failOn key stays silently ignored even with a
        // non-numeric value - only KNOWN keys with invalid values become errors.
        var path = Write(".dependably-check",
            """{ "codemetrics": { "failOn": { "bogus": "not-a-number", "cognitive": 30 } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.False(cfg.FailOn.ContainsKey("bogus"));
        Assert.Equal(30, cfg.FailOn["cognitive"]);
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
        // A fresh temp dir tree with no.dependably-check and no.git above it within the temp root.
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
