using Xunit;

namespace CodeMetrics.Tests;

public class CliArgsTests
{
    [Fact]
    public void NoArgsIsNull() => Assert.Null(CliArgs.Parse(Array.Empty<string>()));

    [Fact]
    public void HelpIsNull() => Assert.Null(CliArgs.Parse(new[] { "--help" }));

    [Fact]
    public void PathAndDefaults()
    {
        var o = CliArgs.Parse(new[] { "./src" });
        Assert.NotNull(o);
        Assert.Equal("./src", o!.Path);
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
            "--top", "5", "--exclude", "x", "--exclude", "y", "--config", "c.json", "p" })!;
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
        var o = CliArgs.Parse(new[] { "--fail-on", "cyclomatic=20", "--fail-on", "mi=15", "p" })!;
        Assert.Equal(20, o.FailOn["cyclomatic"]);
        Assert.Equal(15, o.FailOn["mi"]);
    }

    [Theory]
    [InlineData("bogus=5")]   // unknown metric
    [InlineData("cyclomatic")] // no '='
    [InlineData("cyclomatic=abc")] // non-numeric
    public void FailOnRejectsBadSpecs(string spec)
        => Assert.Null(CliArgs.Parse(new[] { "--fail-on", spec, "p" }));

    // P0: a bogus flag must signal a usage error (null -> non-zero exit), not be ignored. Previously an
    // unrecognized flag was swallowed as the path, which silently disabled a typo'd --fail-on gate.
    [Fact]
    public void BogusFlagSignalsUsageError()
        => Assert.Null(CliArgs.Parse(new[] { "p", "--bogus" }));

    [Theory]
    [InlineData("--max-degree", "0")]
    [InlineData("--max-degree", "x")]
    [InlineData("--top", "x")]
    public void RejectsBadNumerics(string flag, string value)
        => Assert.Null(CliArgs.Parse(new[] { flag, value, "p" }));
}
