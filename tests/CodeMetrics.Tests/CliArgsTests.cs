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
        Assert.Equal(OutputFormat.Console, o.Format);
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

    // A bad --fail-on spec is a usage error -> exit 2.
    [Theory]
    [InlineData("bogus=5")]   // unknown metric
    [InlineData("cyclomatic")] // no '='
    [InlineData("cyclomatic=abc")] // non-numeric
    public void FailOnRejectsBadSpecs(string spec)
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "--fail-on", spec, "p" }).Status);

    // A bogus flag must signal a usage error (-> exit 2), not be ignored. Previously an unrecognized flag
    // was swallowed as the path, which silently disabled a typo'd --fail-on gate.
    [Fact]
    public void BogusFlagSignalsUsageError()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "p", "--bogus" }).Status);

    // A bad numeric value for a valued flag is a usage error -> exit 2.
    [Theory]
    [InlineData("--max-degree", "0")]
    [InlineData("--max-degree", "x")]
    [InlineData("--top", "x")]
    public void RejectsBadNumerics(string flag, string value)
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { flag, value, "p" }).Status);

    // A valued flag with no following token is a usage error -> exit 2.
    [Fact]
    public void MissingValueForFlagIsUsageError()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "p", "--top" }).Status);
}
