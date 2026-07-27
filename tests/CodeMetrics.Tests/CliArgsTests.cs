using System.Globalization;
using Xunit;

namespace CodeMetrics.Tests;

public class CliArgsTests
{
    // Suite exit-code convention: a missing path is a usage error (App maps CliStatus.UsageError -> exit 2).
    [Fact]
    public void NoArgsIsUsageError()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(Array.Empty<string>()).Status);

    // --help/-h is a success short-circuit (App routes CliStatus.Help -> exit 0), not an error.
    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void HelpIsHelpStatus(string flag)
        => Assert.Equal(CliStatus.Help, CliArgs.Parse(new[] { flag }).Status);

    // --version is a success short-circuit (App routes CliStatus.Version -> exit 0).
    [Fact]
    public void VersionIsVersionStatus()
        => Assert.Equal(CliStatus.Version, CliArgs.Parse(new[] { "--version" }).Status);

    [Fact]
    public void PathAndDefaults()
    {
        var p = CliArgs.Parse(new[] { "./src" });
        Assert.Equal(CliStatus.Ok, p.Status);
        var o = p.Options!;
        Assert.Equal("./src", o.Path);
        Assert.Equal(OutputFormat.Human, o.Format);
        Assert.False(o.NoSemantic);
        Assert.False(o.NoDedup);
        Assert.Empty(o.Exclude);
        Assert.Empty(o.FailOn);
        Assert.Null(o.ConfigPath);
    }

    [Fact]
    public void FlagsParse()
    {
        var o = CliArgs.Parse(new[] { "--no-semantic", "--no-dedup", "--max-degree", "3",
            "--top", "5", "--exclude", "x", "--exclude", "y", "--config", "c.json", "p" }).Options!;
        Assert.True(o.NoSemantic);
        Assert.True(o.NoDedup);
        Assert.Equal(3, o.MaxDegree);
        Assert.Equal(5, o.Top);
        Assert.Equal(new[] { "x", "y" }, o.Exclude);
        Assert.Equal("c.json", o.ConfigPath);
        Assert.Equal("p", o.Path);
    }

    [Fact]
    public void FailOnParsesMetrics()
    {
        var o = CliArgs.Parse(new[] { "--fail-on", "cyclomatic=20", "--fail-on", "mi=15", "p" }).Options!;
        Assert.Equal(20, o.FailOn["cyclomatic"]);
        Assert.Equal(15, o.FailOn["mi"]);
    }

    // The unified gate: --fail-on severity=<level> sets the diagnosis-severity threshold, mapping the
    // canonical ladder (P2a) back to the internal band. It composes with the metric form (same flag).
    // Spec §4.2 also requires the aliases error -> high and warning/warn -> moderate.
    [Theory]
    [InlineData("critical", Severity.Critical)]
    [InlineData("high", Severity.High)]
    [InlineData("error", Severity.High)]
    [InlineData("moderate", Severity.Medium)]
    [InlineData("warning", Severity.Medium)]
    [InlineData("warn", Severity.Medium)]
    [InlineData("low", Severity.Low)]
    [InlineData("info", Severity.None)]
    public void FailOnParsesSeverityLevels(string level, Severity expected)
    {
        var o = CliArgs.Parse(new[] { "--fail-on", $"severity={level}", "p" }).Options!;
        Assert.Equal(expected, o.FailOnSeverity);
    }

    [Fact]
    public void FailOnSeverityComposesWithMetric()
    {
        var o = CliArgs.Parse(new[] { "--fail-on", "cyclomatic=15", "--fail-on", "severity=high", "p" }).Options!;
        Assert.Equal(15, o.FailOn["cyclomatic"]);
        Assert.Equal(Severity.High, o.FailOnSeverity);
    }

    [Fact]
    public void FailOnSeverityDefaultsToNull()
        => Assert.Null(CliArgs.Parse(new[] { "p" }).Options!.FailOnSeverity);

    // --fail-on with a decimal threshold must parse correctly under invariant culture.
    // The assertion runs under de-DE (decimal separator ',', thousands separator '.') so that the
    // OLD culture-sensitive double.TryParse would interpret "20.5" as 205.0, causing this assertion
    // to fail on unfixed code. The fixed invariant-culture parse must still yield 20.5.
    [Fact]
    public void FailOnFloatThresholdParsesInvariantCulture()
    {
        var saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var o = CliArgs.Parse(new[] { "--fail-on", "mi=20.5", "p" }).Options!;
            Assert.Equal(20.5, o.FailOn["mi"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    // A bad --fail-on spec is a usage error -> exit 2.
    // NaN and Infinity are included: a gate of NaN always evaluates false so the gate can never
    // trip - a dirty repo would silently exit 0.
    [Theory]
    [InlineData("bogus=5")]   // unknown metric
    [InlineData("cyclomatic")] // no '='
    [InlineData("cyclomatic=abc")] // non-numeric
    [InlineData("severity=bogus")] // unknown severity level
    [InlineData("severity=")]      // empty level
    [InlineData("cyclomatic=NaN")]   // NaN gate can never trip -> usage error
    [InlineData("cyclomatic=Infinity")] // Infinity is non-finite -> usage error
    public void FailOnRejectsBadSpecs(string spec)
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "--fail-on", spec, "p" }).Status);

    // A bogus flag must signal a usage error (-> exit 2), not be ignored. Previously an unrecognized flag
    // was swallowed as the path, which silently disabled a typo'd --fail-on gate.
    [Fact]
    public void BogusFlagSignalsUsageError()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "p", "--bogus" }).Status);

    // A bad numeric value for a valued flag is a usage error -> exit 2.
    // --top 0 and --top -1 are included: TopN clamps to 0 so the offender table silently renders
    // empty with no diagnostic - a usage error is cleaner.
    [Theory]
    [InlineData("--max-degree", "0")]
    [InlineData("--max-degree", "x")]
    [InlineData("--top", "x")]
    [InlineData("--top", "0")]   // 0 rows is not a useful table size
    [InlineData("--top", "-1")]  // negative is obviously invalid
    public void RejectsBadNumerics(string flag, string value)
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { flag, value, "p" }).Status);

    // A valued flag with no following token is a usage error -> exit 2.
    [Fact]
    public void MissingValueForFlagIsUsageError()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "p", "--top" }).Status);
}
