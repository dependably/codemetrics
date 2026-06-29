using Xunit;

namespace CodeMetrics.Tests;

/// <summary>Covers CLI parsing branches not exercised by CliArgsTests (--format, --json, usage).</summary>
public class CliArgsExtraTests
{
    [Fact]
    public void FormatJsonAndJsonFileParse()
    {
        var o = CliArgs.Parse(new[] { "--format", "json", "--json", "out.json", "p" })!;
        Assert.Equal(OutputFormat.Json, o.Format);
        Assert.Equal("out.json", o.JsonPath);
        Assert.Equal("p", o.Path);
    }

    [Fact]
    public void FormatConsoleIsDefaultForUnknownValue()
    {
        var o = CliArgs.Parse(new[] { "--format", "xml", "p" })!;
        Assert.Equal(OutputFormat.Console, o.Format);
    }

    // P0: an unrecognized flag-looking token is now rejected (returns null -> usage error, non-zero
    // exit) instead of being swallowed as the path. Swallowing a typo'd flag (e.g. `--fail-no` for
    // `--fail-on`) silently dropped the CI gate, letting a dirty repo exit 0.
    [Fact]
    public void UnknownFlagIsRejected()
        => Assert.Null(CliArgs.Parse(new[] { "--unknown-flag", "p" }));

    [Fact]
    public void TypoedValuedFlagIsRejected() // e.g. `--fail-no` instead of `--fail-on`
        => Assert.Null(CliArgs.Parse(new[] { "p", "--fail-no", "cyclomatic=1" }));

    [Fact]
    public void NonFlagTokenIsStillAcceptedAsPath()
    {
        var o = CliArgs.Parse(new[] { "some-path" })!;
        Assert.Equal("some-path", o.Path);
    }

    [Fact]
    public void ValuedOptionWithoutValueIsNull()
        => Assert.Null(CliArgs.Parse(new[] { "p", "--json" }));

    [Fact]
    public void FirstNonFlagWinsAsPath()
    {
        var o = CliArgs.Parse(new[] { "first", "second" })!;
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
