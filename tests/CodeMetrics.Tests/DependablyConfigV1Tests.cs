using Xunit;

namespace CodeMetrics.Tests;

/// <summary>
/// Covers the unified <c>.dependably</c> config surface (spec v1) as loaded by
/// <see cref="CodeMetricsConfig"/>: canonical/deprecated filename, version + unknown-key
/// validation, the <c>rules</c> metric map (with the legacy <c>failOn.&lt;metric&gt;</c> alias),
/// <c>failOn.severity</c>, and <c>exceptions</c>.
/// </summary>
public class DependablyConfigV1Tests : IDisposable
{
    private readonly string _dir;

    public DependablyConfigV1Tests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "cm-v1-" + Guid.NewGuid().ToString("N"));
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

    private static bool HasWarning(CodeMetricsConfig cfg, string code) => cfg.Warnings.Any(w => w.Code == code);

    // ---- filename ----

    [Fact]
    public void ReadsCanonicalDependablyFile()
    {
        Write(".dependably", """{ "codemetrics": { "rules": { "cyclomatic": ["error", { "max": 25 }] } } }""");
        var cfg = CodeMetricsConfig.Load(null, _dir);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]);
        Assert.False(HasWarning(cfg, "DEPRECATED_FILENAME"));
    }

    [Fact]
    public void DeprecatedFilenameWarns()
    {
        Write(".dependably-check", """{ "codemetrics": { "rules": { "cyclomatic": ["error", { "max": 25 }] } } }""");
        var cfg = CodeMetricsConfig.Load(null, _dir);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]);
        Assert.True(HasWarning(cfg, "DEPRECATED_FILENAME"));
    }

    [Fact]
    public void CanonicalPreferredWhenBothPresentAndWarns()
    {
        Write(".dependably", """{ "codemetrics": { "rules": { "cyclomatic": ["error", { "max": 10 }] } } }""");
        Write(".dependably-check", """{ "codemetrics": { "rules": { "cyclomatic": ["error", { "max": 99 }] } } }""");
        var cfg = CodeMetricsConfig.Load(null, _dir);
        Assert.Equal(10, cfg.FailOn["cyclomatic"]); // .dependably wins
        Assert.True(HasWarning(cfg, "BOTH_FILES_PRESENT"));
    }

    [Fact]
    public void ExplicitConfigAcceptsEitherName()
    {
        var path = Write("custom.json", """{ "codemetrics": { "rules": { "nesting": ["error", { "max": 4 }] } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(4, cfg.FailOn["nesting"]);
    }

    // ---- version + shape ----

    [Fact]
    public void VersionGreaterThanSupportedIsConfigVersionError()
    {
        var path = Write(".dependably", """{ "version": 2, "codemetrics": {} }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("CONFIG_VERSION", ex.Code);
    }

    [Fact]
    public void VersionOneLoads()
    {
        var path = Write(".dependably", """{ "version": 1, "codemetrics": { "rules": { "mi": ["error", { "min": 20 }] } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(20, cfg.FailOn["mi"]);
    }

    [Fact]
    public void NonObjectRootIsConfigShapeError()
    {
        var path = Write(".dependably", "[1, 2, 3]");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("CONFIG_SHAPE", ex.Code);
    }

    // ---- unknown key ----

    [Fact]
    public void UnknownKeyInOwnSectionWarns()
    {
        var path = Write(".dependably", """{ "codemetrics": { "bogusKey": 1, "rules": {} } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.True(HasWarning(cfg, "UNKNOWN_KEY"));
    }

    // common is shared with every sibling tool, so an unrecognised key there is routinely a key
    // another tool reads. It is ignored, exactly as an unknown rule id in common already is.
    [Fact]
    public void UnknownKeyInCommonIsIgnored()
    {
        var path = Write(".dependably", """{ "common": { "allowedFrameworks": ["net8.0"] }, "codemetrics": { "rules": {} } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.False(HasWarning(cfg, "UNKNOWN_KEY"));
    }

    [Fact]
    public void UnknownTopLevelSectionIgnoredSilently()
    {
        var path = Write(".dependably", """{ "some-other-tool": { "x": 1 }, "codemetrics": { "rules": {} } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.False(HasWarning(cfg, "UNKNOWN_KEY"));
    }

    // ---- rules map ----

    [Fact]
    public void RulesMapMaxAndMin()
    {
        var path = Write(".dependably",
            """{ "codemetrics": { "rules": { "cyclomatic": ["error", { "max": 25 }], "mi": ["error", { "min": 20 }] } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]);
        Assert.Equal(20, cfg.FailOn["mi"]); // mi uses min
    }

    [Fact]
    public void RuleOffClearsInheritedGate()
    {
        var path = Write(".dependably",
            """{ "common": { "rules": { "cyclomatic": ["error", { "max": 10 }] } }, "codemetrics": { "rules": { "cyclomatic": "off" } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.False(cfg.FailOn.ContainsKey("cyclomatic")); // codemetrics `off` clears common's gate
    }

    [Fact]
    public void RuleWithoutOptionsInstallsNoThreshold()
    {
        var path = Write(".dependably", """{ "codemetrics": { "rules": { "cyclomatic": "error" } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.False(cfg.FailOn.ContainsKey("cyclomatic")); // severity-only rule carries no gate
    }

    [Fact]
    public void InvalidSeverityIsError()
    {
        var path = Write(".dependably", """{ "codemetrics": { "rules": { "cyclomatic": ["bogus", { "max": 25 }] } } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("INVALID_SEVERITY", ex.Code);
    }

    [Fact]
    public void InvalidRuleOptionsIsError()
    {
        var path = Write(".dependably", """{ "codemetrics": { "rules": { "cyclomatic": ["error", "not-an-object"] } } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("INVALID_RULE_OPTIONS", ex.Code);
    }

    [Fact]
    public void OwnSectionUnknownRuleIdInRulesMapIsUnknownRule()
    {
        // codemetrics has no "known but non-metric" rule id: anything outside the six metric ids in
        // its own `rules` map is unknown by definition (spec §8).
        var path = Write(".dependably", """{ "codemetrics": { "rules": { "no-such-metric": "error" } } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("UNKNOWN_RULE", ex.Code);
    }

    [Fact]
    public void CommonSectionUnknownRuleIdInRulesMapTolerated()
    {
        // The identical unknown id in `common.rules` is silently ignored — common is shared with
        // sibling tools, so an id codemetrics doesn't recognise there is more likely a sibling
        // tool's than a typo.
        var path = Write(".dependably",
            """{ "common": { "rules": { "no-such-metric": "error" } }, "codemetrics": { "rules": { "cyclomatic": ["error", { "max": 25 }] } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Single(cfg.FailOn);
    }

    // ---- legacy failOn.<metric> alias ----

    [Fact]
    public void LegacyFailOnMetricAliasWorksAndWarns()
    {
        var path = Write(".dependably", """{ "codemetrics": { "failOn": { "cyclomatic": 25, "mi": 20 } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]);
        Assert.Equal(20, cfg.FailOn["mi"]);
        Assert.True(HasWarning(cfg, "DEPRECATED_KEY"));
    }

    [Fact]
    public void CanonicalRulesWinsOverLegacyAlias()
    {
        var path = Write(".dependably",
            """{ "codemetrics": { "failOn": { "cyclomatic": 99 }, "rules": { "cyclomatic": ["error", { "max": 25 }] } } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(25, cfg.FailOn["cyclomatic"]); // rules wins over failOn.<metric>
        Assert.True(HasWarning(cfg, "DEPRECATED_KEY")); // alias still warned about
    }

    // ---- failOn.severity + exclude ----

    [Fact]
    public void FailOnSeverityAndExcludeLoad()
    {
        var path = Write(".dependably",
            """{ "common": { "exclude": ["**/Generated/**"] }, "codemetrics": { "failOn": { "severity": "high" }, "exclude": ["Migrations"] } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(Severity.High, cfg.FailOnSeverity);
        Assert.Contains("**/Generated/**", cfg.Exclude); // union with common
        Assert.Contains("Migrations", cfg.Exclude);
    }

    // ---- exceptions ----

    [Fact]
    public void ExceptionsLoadFromOwnAndCommon()
    {
        var path = Write(".dependably",
            """{ "common": { "exceptions": [{ "rule": "vulnerable-package", "package": "esbuild", "reason": "sibling-tool" }] }, "codemetrics": { "exceptions": [{ "rule": "cyclomatic", "path": "src/Parser/**", "reason": "grandfathered" }] } }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Equal(2, cfg.Exceptions.Count); // common (tolerant package) + own (path)
        Assert.Contains(cfg.Exceptions, e => e.Rule == "cyclomatic" && e.Path == "src/Parser/**");
    }

    [Fact]
    public void OwnSectionPackageSelectorIsBadSelector()
    {
        var path = Write(".dependably",
            """{ "codemetrics": { "exceptions": [{ "rule": "cyclomatic", "package": "esbuild", "reason": "x" }] } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("EXCEPTION_BAD_SELECTOR", ex.Code);
    }

    [Fact]
    public void OwnSectionUnknownExceptionRuleIsUnknownRule()
    {
        var path = Write(".dependably",
            """{ "codemetrics": { "exceptions": [{ "rule": "no-such-metric", "path": "src/**", "reason": "x" }] } }""");
        var ex = Assert.Throws<DependablyConfigException>(() => CodeMetricsConfig.Load(path, _dir));
        Assert.Equal("UNKNOWN_RULE", ex.Code);
    }

    [Fact]
    public void CommonSectionUnknownRuleTolerated()
    {
        // An unknown rule id in `common` may belong to a sibling tool — not an error here.
        var path = Write(".dependably",
            """{ "common": { "exceptions": [{ "rule": "sibling-tool-rule", "package": "x", "reason": "x" }] }, "codemetrics": {} }""");
        var cfg = CodeMetricsConfig.Load(path, _dir);
        Assert.Single(cfg.Exceptions);
    }
}
