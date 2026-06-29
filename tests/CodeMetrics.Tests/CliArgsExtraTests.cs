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

    [Fact]
    public void UnknownTokenBecomesPath()
    {
        var o = CliArgs.Parse(new[] { "--unknown-flag" })!;
        Assert.Equal("--unknown-flag", o.Path);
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
