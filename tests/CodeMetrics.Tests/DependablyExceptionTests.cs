using System.Text.Json;
using Xunit;

namespace CodeMetrics.Tests;

public class DependablyExceptionTests
{
    // codemetrics findings carry path/symbol/id (never package): its own-section applicable selectors.
    private static readonly string[] CmSelectors = ["path", "symbol", "id"];

    private static IReadOnlyList<DependablyException> Parse(string json, string source = "own",
        IReadOnlyCollection<string>? applicable = null, IReadOnlyCollection<string>? knownRules = null)
    {
        using var doc = JsonDocument.Parse(json);
        return DependablyExceptions.Parse(doc.RootElement, source, applicable ?? DependablyExceptions.CodeMetricsSelectors, knownRules);
    }

    private static DependablyException One(string entryJson, string source = "common",
        IReadOnlyCollection<string>? applicable = null)
        => Parse($"[{entryJson}]", source, applicable ?? DependablyExceptions.Selectors)[0];

    // ---- glob ----

    [Theory]
    [InlineData("src/**", "src/a/b.cs", true)]
    [InlineData("src/**", "src", true)]
    [InlineData("src/**", "lib/a.cs", false)]
    [InlineData("src/*.cs", "src/a.cs", true)]
    [InlineData("src/*.cs", "src/a/b.cs", false)]
    [InlineData("a?.cs", "ab.cs", true)]
    [InlineData("a?.cs", "abc.cs", false)]
    public void MatchGlob_portable_subset(string glob, string value, bool expected)
        => Assert.Equal(expected, DependablyExceptions.MatchGlob(glob, value));

    [Fact]
    public void MatchGlob_normalizes_backslashes()
        => Assert.True(DependablyExceptions.MatchGlob("src/**", "src\\a\\b.cs"));

    // ---- parse validation ----

    [Fact]
    public void Parse_accepts_wellformed_entry()
    {
        var ex = Parse("""[{ "rule": "cyclomatic", "path": "src/Parser/**", "reason": "grandfathered #142" }]""");
        Assert.Single(ex);
        Assert.Equal("cyclomatic", ex[0].Rule);
        Assert.Equal("src/Parser/**", ex[0].Path);
    }

    [Fact]
    public void Parse_undefined_is_empty()
    {
        using var doc = JsonDocument.Parse("null");
        Assert.Empty(DependablyExceptions.Parse(doc.RootElement, "own", CmSelectors, null));
    }

    [Theory]
    [InlineData("""[{ "path": "x", "reason": "y" }]""", "EXCEPTION_MISSING_RULE")]
    [InlineData("""[{ "rule": "cyclomatic", "path": "x" }]""", "EXCEPTION_MISSING_REASON")]
    [InlineData("""[{ "rule": "cyclomatic", "reason": "y" }]""", "EXCEPTION_NO_SELECTOR")]
    [InlineData("""[{ "rule": "cyclomatic", "path": "x", "reason": "y", "expires": "31-12-2026" }]""", "EXCEPTION_BAD_EXPIRES")]
    [InlineData("""[{ "rule": "cyclomatic", "package": "esbuild", "reason": "y" }]""", "EXCEPTION_BAD_SELECTOR")]
    public void Parse_own_section_rejects(string json, string expectedCode)
    {
        var ex = Assert.Throws<DependablyConfigException>(() => Parse(json, "own", CmSelectors));
        Assert.Equal(expectedCode, ex.Code);
    }

    [Fact]
    public void Parse_own_section_rejects_package_selector_but_common_tolerates()
    {
        // `package` is not applicable to codemetrics findings, so it is a hard error in the own section
        // but tolerated in `common` (it may belong to a sibling tool).
        var own = Assert.Throws<DependablyConfigException>(
            () => Parse("""[{ "rule": "cyclomatic", "package": "esbuild", "reason": "y" }]""", "own", CmSelectors));
        Assert.Equal("EXCEPTION_BAD_SELECTOR", own.Code);

        var common = Parse("""[{ "rule": "vulnerable-package", "package": "esbuild", "reason": "y" }]""", "common", CmSelectors);
        Assert.Single(common);
    }

    [Fact]
    public void Parse_own_rejects_unknown_rule_when_known_given()
    {
        var ex = Assert.Throws<DependablyConfigException>(
            () => Parse("""[{ "rule": "no-such", "path": "x", "reason": "y" }]""", "own", CmSelectors, DependablyExceptions.KnownRules));
        Assert.Equal("UNKNOWN_RULE", ex.Code);
    }

    [Fact]
    public void Parse_own_accepts_every_metric_rule()
    {
        foreach (var metric in DependablyExceptions.KnownRules)
        {
            var ex = Parse($$"""[{ "rule": "{{metric}}", "path": "src/**", "reason": "y" }]""", "own", CmSelectors, DependablyExceptions.KnownRules);
            Assert.Single(ex);
        }
    }

    // ---- matching ----

    [Fact]
    public void Matches_path_glob()
    {
        var ex = One("""{ "rule": "cyclomatic", "path": "src/Parser/**", "reason": "x" }""");
        Assert.True(DependablyExceptions.Matches(ex, new ExceptionTarget("cyclomatic", Path: "src/Parser/P.cs")));
        Assert.False(DependablyExceptions.Matches(ex, new ExceptionTarget("cyclomatic", Path: "src/Lexer/L.cs")));
    }

    [Fact]
    public void Matches_selectors_are_and()
    {
        var ex = One("""{ "rule": "cyclomatic", "path": "src/Parser/**", "symbol": "Parser.Parse", "reason": "x" }""");
        Assert.True(DependablyExceptions.Matches(ex, new ExceptionTarget("cyclomatic", Path: "src/Parser/P.cs", Symbol: "Parser.Parse")));
        Assert.False(DependablyExceptions.Matches(ex, new ExceptionTarget("cyclomatic", Path: "src/Parser/P.cs", Symbol: "Parser.Other")));
    }

    [Fact]
    public void Matches_symbol_type_matches_member()
    {
        var ex = One("""{ "rule": "lcom4", "symbol": "Parser", "reason": "x" }""");
        Assert.True(DependablyExceptions.Matches(ex, new ExceptionTarget("lcom4", Symbol: "Parser.Parse")));
        Assert.True(DependablyExceptions.Matches(ex, new ExceptionTarget("lcom4", Symbol: "Parser")));
        Assert.False(DependablyExceptions.Matches(ex, new ExceptionTarget("lcom4", Symbol: "Other.Parse")));
    }

    [Fact]
    public void Matches_id_exact()
    {
        var ex = One("""{ "rule": "cyclomatic", "id": "cyclomatic", "reason": "x" }""");
        Assert.True(DependablyExceptions.Matches(ex, new ExceptionTarget("cyclomatic", Id: "cyclomatic")));
        Assert.False(DependablyExceptions.Matches(ex, new ExceptionTarget("cyclomatic", Id: "cognitive")));
    }

    [Fact]
    public void Matches_rule_must_match()
    {
        var ex = One("""{ "rule": "cyclomatic", "path": "src/**", "reason": "x" }""");
        Assert.False(DependablyExceptions.Matches(ex, new ExceptionTarget("cognitive", Path: "src/a.cs")));
    }

    // ---- expiry ----

    [Fact]
    public void IsExpired_respects_date()
    {
        var ex = One("""{ "rule": "cyclomatic", "path": "src/**", "reason": "x", "expires": "2026-01-01" }""");
        Assert.True(DependablyExceptions.IsExpired(ex, new DateOnly(2026, 7, 3)));
        Assert.False(DependablyExceptions.IsExpired(ex, new DateOnly(2025, 12, 1)));
    }

    [Fact]
    public void IsExpired_false_without_expires()
    {
        var ex = One("""{ "rule": "cyclomatic", "path": "src/**", "reason": "x" }""");
        Assert.False(DependablyExceptions.IsExpired(ex, new DateOnly(2999, 1, 1)));
    }
}
