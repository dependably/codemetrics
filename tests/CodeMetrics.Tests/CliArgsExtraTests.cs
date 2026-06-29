using Xunit;

namespace CodeMetrics.Tests;

/// <summary>Covers CLI parsing branches not exercised by CliArgsTests (--format, --json, usage).</summary>
public class CliArgsExtraTests
{
    [Fact]
    public void FormatJsonAndJsonFileParse()
    {
        var o = CliArgs.Parse(new[] { "--format", "json", "--json", "out.json", "p" }).Options!;
        Assert.Equal(OutputFormat.Json, o.Format);
        Assert.Equal("out.json", o.JsonPath);
        Assert.Equal("p", o.Path);
    }

    [Theory]
    [InlineData("human")]   // the standard human token
    [InlineData("xml")]     // any unknown value falls back to the human default
    public void FormatHumanIsDefault(string value)
    {
        var o = CliArgs.Parse(new[] { "--format", value, "p" }).Options!;
        Assert.Equal(OutputFormat.Human, o.Format);
    }

    // An unrecognized flag-looking token is rejected as a usage error (-> exit 2) instead of being
    // swallowed as the path. Swallowing a typo'd flag (e.g. `--fail-no` for `--fail-on`) silently
    // dropped the CI gate, letting a dirty repo exit 0.
    [Fact]
    public void UnknownFlagIsRejected()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "--unknown-flag", "p" }).Status);

    [Fact]
    public void TypoedValuedFlagIsRejected() // e.g. `--fail-no` instead of `--fail-on`
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "p", "--fail-no", "cyclomatic=1" }).Status);

    [Fact]
    public void NonFlagTokenIsStillAcceptedAsPath()
    {
        var o = CliArgs.Parse(new[] { "some-path" }).Options!;
        Assert.Equal("some-path", o.Path);
    }

    [Fact]
    public void ValuedOptionWithoutValueIsUsageError()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "p", "--json" }).Status);

    [Fact]
    public void FirstNonFlagWinsAsPath()
    {
        var o = CliArgs.Parse(new[] { "first", "second" }).Options!;
        Assert.Equal("first", o.Path);
    }

    [Fact]
    public void PrintUsageWritesToConsole()
    {
        var old = Console.Out;
        var sw = new StringWriter();
        try
        {
            Console.SetOut(sw);
            CliArgs.PrintUsage();
        }
        finally { Console.SetOut(old); }
        Assert.Contains("--fail-on", sw.ToString());
    }
}
