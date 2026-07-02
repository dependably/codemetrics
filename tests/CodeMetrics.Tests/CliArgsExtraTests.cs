using Xunit;

namespace CodeMetrics.Tests;

/// <summary>Covers CLI parsing branches not exercised by CliArgsTests (--format, --json, usage).</summary>
[Collection("ConsoleRedirect")]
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

    // With issue #10a the parser no longer silently discards extra positional tokens.
    // A de-dashed gate flag (`codemetrics /repo fail-on severity=high`) dropped the gate and
    // exited 0 — now it is a usage error so the operator is told what went wrong.
    [Fact]
    public void SecondPositionalIsUnexpectedArgument()
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "first", "second" }).Status);

    // First positional is still the path when it is the only positional token.
    [Fact]
    public void FirstAndOnlyPositionalIsPath()
        => Assert.Equal("first", CliArgs.Parse(new[] { "first" }).Options!.Path);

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

    // Issue #10a: extra positional tokens after the path are a usage error. A de-dashed gate flag
    // (`codemetrics /repo fail-on severity=high`) silently dropped the gate and exited 0 because
    // `fail-on` and `severity=high` were swallowed as second positionals. Now they are usage
    // errors so the operator is told what went wrong.
    [Fact]
    public void DeDashedGateFlag_WholeGate_IsUsageError()
        => Assert.Equal(CliStatus.UsageError,
            CliArgs.Parse(new[] { "/repo", "fail-on", "severity=high" }).Status);

    [Fact]
    public void DeDashedGateFlag_PartialDeDash_IsUsageError()
        => Assert.Equal(CliStatus.UsageError,
            CliArgs.Parse(new[] { "/repo", "severity=high" }).Status);

    // Issue #10b: a valued flag consuming another known flag as its value silently dropped the
    // CI gate — e.g. `--exclude --fail-on cyclomatic=1` made `--fail-on` the glob, then
    // `cyclomatic=1` became a dropped positional, so the gate was never armed.
    [Fact]
    public void ExcludeConsumingFailOn_IsUsageError()
        => Assert.Equal(CliStatus.UsageError,
            CliArgs.Parse(new[] { "/repo", "--exclude", "--fail-on", "cyclomatic=1" }).Status);

    [Fact]
    public void JsonConsumingFailOn_IsUsageError()
        => Assert.Equal(CliStatus.UsageError,
            CliArgs.Parse(new[] { "/repo", "--json", "--fail-on", "severity=high" }).Status);

    [Fact]
    public void ExcludeConsumingConfig_IsUsageError()
        => Assert.Equal(CliStatus.UsageError,
            CliArgs.Parse(new[] { "/repo", "--exclude", "--config", "c.json" }).Status);

    [Fact]
    public void ExcludeConsumingBooleanFlag_IsUsageError()
        => Assert.Equal(CliStatus.UsageError,
            CliArgs.Parse(new[] { "/repo", "--exclude", "--no-semantic" }).Status);

    // Issue #12b: `--exclude ""` matches every path (Contains("") is always true), so zero files
    // are analyzed and the run exits 0 "clean". An empty or whitespace-only glob is a usage error.
    [Theory]
    [InlineData("")]   // empty string
    [InlineData("  ")] // whitespace only
    public void ExcludeEmptyGlobIsUsageError(string value)
        => Assert.Equal(CliStatus.UsageError, CliArgs.Parse(new[] { "/repo", "--exclude", value }).Status);
}
