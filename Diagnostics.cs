namespace CodeMetrics;

// S109 (magic numbers): this file IS the interpretation layer — the per-metric severity-band edges
// and rule thresholds ARE the domain model (CLAUDE.md: "Thresholds live here; tune them here").
// Naming each band edge would obscure, not clarify, the tables, so the literals are kept in place.
#pragma warning disable S109

/// <summary>
/// Turns raw metrics into interpreted conclusions: per-metric severity bands, and a small rules
/// engine that emits *named* diagnoses by combining metrics (a single high number is rarely a smell;
/// the intersections are). Thresholds are deliberately conservative published defaults — tune here.
/// </summary>
public static class Diagnostics
{
    // ---- Per-metric severity bands (one number -> a band). ----

    public static Severity Cyclomatic(int v) => v switch
    {
        >= 50 => Severity.Critical,
        >= 21 => Severity.High,
        >= 11 => Severity.Medium,
        >= 6 => Severity.Low,
        _ => Severity.None,
    };

    public static Severity Cognitive(int v) => v switch
    {
        >= 40 => Severity.Critical,
        >= 25 => Severity.High,
        >= 15 => Severity.Medium,
        >= 8 => Severity.Low,
        _ => Severity.None,
    };

    public static Severity Maintainability(double v) => v switch
    {
        < 10 => Severity.Critical,
        < 20 => Severity.High,
        < 40 => Severity.Medium,
        < 60 => Severity.Low,
        _ => Severity.None,
    };

    public static Severity Nesting(int v) => v switch
    {
        >= 6 => Severity.High,
        >= 4 => Severity.Medium,
        >= 3 => Severity.Low,
        _ => Severity.None,
    };

    public static Severity Lcom4(int v) => v switch
    {
        >= 8 => Severity.High,
        >= 4 => Severity.Medium,
        >= 2 => Severity.Low,
        _ => Severity.None,
    };

    public static Severity InRepoCoupling(int v) => v switch
    {
        >= 40 => Severity.High,
        >= 20 => Severity.Medium,
        >= 12 => Severity.Low,
        _ => Severity.None,
    };

    /// <summary>The worst per-metric band for a method — drives method ranking and the flagged-method list.</summary>
    public static Severity MethodSeverity(MethodMetric m)
        => Max(Cyclomatic(m.Cyclomatic), Cognitive(m.Cognitive), Maintainability(m.MaintainabilityIndex), Nesting(m.MaxNesting));

    public static Severity Max(params Severity[] severities)
    {
        var worst = Severity.None;
        foreach (var s in severities) if (s > worst) worst = s;
        return worst;
    }

    // ---- Test-code detection: test classes legitimately have many independent methods (high LCOM4)
    // and broad coupling, so they are excluded from *diagnoses* (their raw metrics still appear). ----

    public static bool IsTestContext(string file, string ns, string typeName)
    {
        if (IsTestNamespace(ns)
            || typeName.EndsWith("Tests", StringComparison.Ordinal)
            || typeName.EndsWith("Specs", StringComparison.Ordinal)) return true;

        // Prepend a slash so a path that *starts* with a test segment ("tests/Foo.cs") matches too.
        var p = "/" + file.Replace('\\', '/');
        return p.Contains("/tests/", StringComparison.OrdinalIgnoreCase)
            || p.Contains("/test/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTestNamespace(string ns)
    {
        foreach (var seg in ns.Split('.'))
            if (seg.Equals("Tests", StringComparison.OrdinalIgnoreCase)
                || seg.Equals("Test", StringComparison.OrdinalIgnoreCase)
                || seg.Equals("Testing", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // ---- Named diagnoses (combinations -> a labelled conclusion). ----

    /// <summary>Method-level conclusion, or null if the method is unremarkable (or test code).</summary>
    public static Diagnosis? ForMethod(MethodMetric m)
    {
        if (IsTestContext(m.File, m.Namespace, m.Type)) return null;
        var loc = $"{System.IO.Path.GetFileName(m.File)}:{m.StartLine}";
        var subject = $"{m.Type}.{m.Name}";

        // Flat dispatch table: a high cyclomatic count driven by a big switch / switch-expression,
        // but low cognitive complexity (a switch scores cognitively as ~1) and shallow nesting. It
        // reads as a lookup, not a control-flow maze. Divert it here so cyclomatic *alone* can't
        // raise a HIGH "complex method" / "unmaintainable hotspot" false alarm — the cognitive
        // metric already says it is easy to follow. (MI < 30 still notes it as merely large.)
        if (Cyclomatic(m.Cyclomatic) >= Severity.High
            && Cognitive(m.Cognitive) < Severity.Medium
            && Nesting(m.MaxNesting) < Severity.Medium)
            return new Diagnosis("dispatch-table", "Large dispatch table",
                m.MaintainabilityIndex < 30 ? Severity.Medium : Severity.Low, subject, loc,
                $"cyclomatic {m.Cyclomatic} but cognitive {m.Cognitive} — flat switch/branch table, not a control-flow hotspot");

        // Unmaintainable hotspot: complex *and* low maintainability — the genuinely risky case.
        if ((m.Cyclomatic >= 21 || m.Cognitive >= 25) && m.MaintainabilityIndex < 30)
            return new Diagnosis("complex-hotspot", "Unmaintainable hotspot",
                Max(Cyclomatic(m.Cyclomatic), Cognitive(m.Cognitive), Maintainability(m.MaintainabilityIndex)),
                subject, loc,
                $"cyclomatic {m.Cyclomatic}, cognitive {m.Cognitive}, MI {m.MaintainabilityIndex:0.0}");

        if (m.MaxNesting >= 4)
            return new Diagnosis("deep-nesting", "Deeply nested method",
                Nesting(m.MaxNesting), subject, loc,
                $"max nesting depth {m.MaxNesting} (cognitive {m.Cognitive})");

        if (m.Parameters >= 7)
            return new Diagnosis("long-parameter-list", "Long parameter list",
                m.Parameters >= 10 ? Severity.Medium : Severity.Low, subject, loc,
                $"{m.Parameters} parameters — consider a parameter object");

        var band = MethodSeverity(m);
        if (band >= Severity.High)
            return new Diagnosis("complex-method", "Complex method", band, subject, loc,
                $"cyclomatic {m.Cyclomatic}, cognitive {m.Cognitive}, MI {m.MaintainabilityIndex:0.0}");

        return null;
    }

    /// <summary>Zero or more type-level conclusions (none for test code).</summary>
    public static IEnumerable<Diagnosis> ForType(TypeMetric t)
    {
        if (IsTestContext(t.File, t.Namespace, t.Name)) yield break;
        var loc = System.IO.Path.GetFileName(t.File);

        // God class: depends on much *and* is internally incohesive *and* actually does a lot of
        // work. The WMC floor is what distinguishes a god class from a composition root / DI
        // registration façade — those also have high coupling and (by construction) high LCOM4,
        // but their methods are trivial (e.g. a `*StartupExtensions` with WMC 9 across 9 methods).
        if (t.InRepoCoupling >= 15 && t.Lcom4 >= 3 && t.MethodCount >= 8 && t.WeightedMethods >= 20)
            yield return new Diagnosis("god-class", "God class",
                t.InRepoCoupling >= 30 || t.Lcom4 >= 6 ? Severity.High : Severity.Medium,
                t.Name, loc,
                $"in-repo coupling {t.InRepoCoupling}, LCOM4 {t.Lcom4}, {t.MethodCount} methods, WMC {t.WeightedMethods}");

        // Fragile base class: complex and widely inherited — changes ripple to subclasses.
        else if (t.NumberOfChildren >= 3 && t.WeightedMethods >= 20)
            yield return new Diagnosis("fragile-base", "Fragile base class",
                t.NumberOfChildren >= 6 ? Severity.High : Severity.Medium,
                t.Name, loc,
                $"{t.NumberOfChildren} subclasses, WMC {t.WeightedMethods}, DIT {t.DepthOfInheritance}");

        // Low cohesion on its own (when not already flagged as a god class). LCOM4 measures
        // methods sharing instance fields, so it is only meaningful for a class that *has* state
        // and does real work: a stateless static helper (FieldCount 0 — e.g. BlobKeys,
        // PurlNormalizer) has an LCOM4 of ~method-count by construction, which is not a cohesion
        // problem. Require instance state and a non-trivial WMC before calling it incohesive.
        else if (t.Lcom4 >= 8 && t.FieldCount >= 1 && t.WeightedMethods >= 20)
            yield return new Diagnosis("low-cohesion", "Low cohesion",
                Severity.Medium, t.Name, loc,
                $"LCOM4 {t.Lcom4} — {t.Lcom4} unrelated method clusters; consider splitting");
    }

    /// <summary>Namespace-level conclusion, or null. Skips test namespaces and phantom tiny namespaces.</summary>
    public static Diagnosis? ForNamespace(NamespaceMetric n)
    {
        if (IsTestNamespace(n.Name)) return null;
        // Zone of pain: concrete and heavily depended-on, far from the main sequence — hard to change.
        if (n.DistanceFromMainSequence >= 0.6 && n.AfferentCoupling >= 8 && n.Abstractness < 0.3 && n.TypeCount >= 3)
            return new Diagnosis("architectural-rigidity", "Architectural rigidity (zone of pain)",
                n.DistanceFromMainSequence >= 0.8 ? Severity.High : Severity.Medium,
                n.Name, n.Name,
                $"D {n.DistanceFromMainSequence:0.00}, Ca {n.AfferentCoupling}, abstractness {n.Abstractness:0.00} — concrete and widely depended on");

        return null;
    }

    // ---- Shared-schema mapping: the suite-wide severity ladder + finding taxonomy. ----

    /// <summary>
    /// Maps a codemetrics band to the canonical Dependably severity-ladder string
    /// (Low→low, Medium→moderate, High→high, Critical→critical). None collapses to the ladder floor
    /// (<c>info</c>) but is never emitted — diagnoses always carry at least Low.
    /// </summary>
    public static string SeverityLadder(Severity s) => s switch
    {
        Severity.Critical => "critical",
        Severity.High => "high",
        Severity.Medium => "moderate",
        Severity.Low => "low",
        _ => "info",
    };

    /// <summary>Groups a diagnosis Kind into a shared-schema finding category.</summary>
    public static string Category(string kind) => kind switch
    {
        "god-class" or "low-cohesion" => "cohesion",
        "fragile-base" or "architectural-rigidity" => "architecture",
        _ => "complexity",
    };

    /// <summary>A short remediation hint for a diagnosis Kind, or null when none is warranted.</summary>
    public static string? Remediation(string kind) => kind switch
    {
        "god-class" => "Split responsibilities into smaller, focused types.",
        "fragile-base" => "Prefer composition; stabilize or narrow the base class API.",
        "low-cohesion" => "Split the type along its unrelated method clusters.",
        "complex-hotspot" => "Extract methods and reduce branching to lower complexity.",
        "complex-method" => "Extract helper methods to reduce cyclomatic/cognitive load.",
        "deep-nesting" => "Flatten with guard clauses or early returns.",
        "long-parameter-list" => "Introduce a parameter object.",
        "architectural-rigidity" => "Introduce abstractions to invert dependencies on this namespace.",
        _ => null, // dispatch-table reads as a flat lookup; usually benign
    };

    /// <summary>
    /// The per-finding severity banner for the human report, using the shared ladder vocabulary
    /// (critical/high/moderate/low) padded to a fixed width for column alignment. None renders blank.
    /// </summary>
    public static string Mark(Severity s) => (s switch
    {
        Severity.Critical => "critical",
        Severity.High => "high",
        Severity.Medium => "moderate",
        Severity.Low => "low",
        _ => "",
    }).PadRight(8);
}
