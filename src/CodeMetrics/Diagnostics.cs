namespace CodeMetrics;

// S109 (magic numbers): this file IS the interpretation layer - the per-metric severity-band edges
// and rule thresholds ARE the domain model (ARCHITECTURE.md: "Thresholds live here; tune them here").
// Naming each band edge would obscure, not clarify, the tables, so the literals are kept in place.
#pragma warning disable S109

/// <summary>
/// Turns raw metrics into interpreted conclusions: per-metric severity bands, and a small rules
/// engine that emits *named* diagnoses by combining metrics (a single high number is rarely a smell;
/// the intersections are). Thresholds are deliberately conservative published defaults - tune here.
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

    /// <summary>
    /// Depth-of-inheritance band. A shallow hierarchy (object plus a level or two, DIT &lt;= 2) is the
    /// norm and carries no severity; risk climbs with each additional level as base-class changes ripple
    /// further. Used to give the DEPTH OF INHERITANCE table the same HIGH/MED/OK column the method tables
    /// carry, and to let that table suppress itself when the deepest type is still shallow (DIT &lt;= 2 =>
    /// None for every row).
    /// </summary>
    public static Severity Depth(int v) => v switch
    {
        >= 6 => Severity.High,
        >= 4 => Severity.Medium,
        >= 3 => Severity.Low,
        _ => Severity.None,
    };

    /// <summary>The worst per-metric band for a method - drives method ranking and the flagged-method list.</summary>
    public static Severity MethodSeverity(MethodMetric m)
        => Max(Cyclomatic(m.Cyclomatic), Cognitive(m.Cognitive), Maintainability(m.MaintainabilityIndex), Nesting(m.MaxNesting));

    /// <summary>
    /// Severity implied by a method's raw parameter count alone. Returns <see cref="Severity.Medium"/>
    /// for 10+ parameters, <see cref="Severity.Low"/> for 7-9, and <see cref="Severity.None"/> below
    /// that. This is the single authoritative source for the long-parameter-list thresholds; callers
    /// in <see cref="ShouldFlag"/>, <see cref="ForMethod"/>, and
    /// <c>RepositoryAnalyzer.FlaggedBand</c> all delegate here so the >=7 / >=10 edges cannot drift.
    /// </summary>
    public static Severity ParameterBand(int parameters) => parameters switch
    {
        >= 10 => Severity.Medium,
        >= 7 => Severity.Low,
        _ => Severity.None,
    };

    /// <summary>
    /// Cheap admission pre-screen mirroring <see cref="ForMethod"/>'s gate: a method is worth running
    /// the full rules engine on if any per-metric band reaches Medium, OR if it has a long parameter
    /// list. The parameter count is *not* one of <see cref="MethodSeverity"/>'s dimensions, so a
    /// clean-metric method with many parameters would otherwise never be flagged and its
    /// <c>long-parameter-list</c> diagnosis would never be emitted.
    /// Parameter thresholds are owned by <see cref="ParameterBand"/>; update there, not here.
    /// Test-context methods are rejected up front: <see cref="ForMethod"/> already returns null for
    /// them (test classes legitimately have high complexity), so admitting them would only let complex
    /// test methods occupy slots in the bounded flagged heap and evict a real production finding before
    /// it is diagnosed. Gating here is diagnosis-preserving - every method excluded here would have
    /// yielded no diagnosis anyway - while it frees the pool for production offenders.
    /// <c>m.File</c> is repo-relative, matching what <see cref="IsTestContext"/> expects.
    /// </summary>
    public static bool ShouldFlag(MethodMetric m)
        => !IsTestContext(m.File, m.Namespace, m.Type)
           && (MethodSeverity(m) >= Severity.Medium || ParameterBand(m.Parameters) >= Severity.Low);

    public static Severity Max(params Severity[] severities)
    {
        var worst = Severity.None;
        foreach (var s in severities) if (s > worst) worst = s;
        return worst;
    }

    // ---- Threshold annotations for diagnosis detail lines: show which bound a value tripped, so the
    // reader does not have to memorize the bands (e.g. "cyclomatic 48 (>20)"). Empty when within bound. ----

    /// <summary>Appends <c>" (&gt;=t)"</c> when <paramref name="v"/> is at or above the threshold <paramref name="t"/>.</summary>
    private static string Over(int v, int t) => v >= t ? $" (>={t})" : "";

    /// <summary>Appends <c>" (&lt;t)"</c> when <paramref name="v"/> is below the threshold <paramref name="t"/>.</summary>
    private static string Under(double v, double t) => v < t ? $" (<{t:0})" : "";

    // ---- Test-code detection: test classes legitimately have many independent methods (high LCOM4)
    // and broad coupling, so they are excluded from *diagnoses* (their raw metrics still appear). ----

    // NOTE: <paramref name="file"/> must be the path *relative to the analysis root* (as stored in
    // MethodMetric.File / TypeMetric.File). Matching an absolute path let an ancestor segment above the
    // root (a checkout under "/home/runner/test/...") classify the whole repo as test code and silently
    // suppress every diagnosis - see RepositoryAnalyzer.RelativePath.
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
        // raise a HIGH "complex method" / "unmaintainable hotspot" false alarm - the cognitive
        // metric already says it is easy to follow. (MI < 30 still notes it as merely large.)
        // EXCEPT when maintainability is in the *Critical* band (MI < 10): at that point the method
        // is genuinely unmaintainable regardless of its flat shape, so we do NOT absorb it here and
        // let it fall through to complex-hotspot (which will rate it Critical). The >= 10 floor is
        // exactly the Maintainability Critical-band edge, so dispatch-table swallows every
        // non-Critical-MI switch and nothing more.
        if (Cyclomatic(m.Cyclomatic) >= Severity.High
            && Cognitive(m.Cognitive) < Severity.Medium
            && Nesting(m.MaxNesting) < Severity.Medium
            && m.MaintainabilityIndex >= 10)
            return new Diagnosis("dispatch-table", "Large dispatch table",
                m.MaintainabilityIndex < 30 ? Severity.Medium : Severity.Low, subject, loc,
                $"cyclomatic {m.Cyclomatic} but cognitive {m.Cognitive} - flat switch/branch table, not a control-flow hotspot");

        // Unmaintainable hotspot: complex *and* low maintainability - the genuinely risky case.
        if ((m.Cyclomatic >= 21 || m.Cognitive >= 25) && m.MaintainabilityIndex < 30)
            return new Diagnosis("complex-hotspot", "Unmaintainable hotspot",
                Max(Cyclomatic(m.Cyclomatic), Cognitive(m.Cognitive), Maintainability(m.MaintainabilityIndex)),
                subject, loc,
                $"cyclomatic {m.Cyclomatic}{Over(m.Cyclomatic, 21)}, cognitive {m.Cognitive}{Over(m.Cognitive, 25)}, " +
                $"MI {m.MaintainabilityIndex:0.0}{Under(m.MaintainabilityIndex, 30)}");

        // General "complex method" - evaluated BEFORE the deep-nesting / long-parameter-list labels
        // so a High/Critical-band method reports its true severity instead of being masked by a
        // sub-High specific label (deep-nesting on a nesting-4 method scores only Medium; a long
        // parameter list only Low/Medium). Those specific labels remain reachable below for methods
        // whose overall band is < High. The dispatch-table diversion above still wins for a flat
        // high-cyclomatic switch, so this does not re-inflate the case the dispatch-table rule deliberately quieted.
        var band = MethodSeverity(m);
        if (band >= Severity.High)
            return new Diagnosis("complex-method", "Complex method", band, subject, loc,
                $"cyclomatic {m.Cyclomatic}{Over(m.Cyclomatic, 21)}, cognitive {m.Cognitive}{Over(m.Cognitive, 25)}, " +
                $"MI {m.MaintainabilityIndex:0.0}{Under(m.MaintainabilityIndex, 20)}");

        if (m.MaxNesting >= 4)
            return new Diagnosis("deep-nesting", "Deeply nested method",
                Nesting(m.MaxNesting), subject, loc,
                $"max nesting depth {m.MaxNesting}{Over(m.MaxNesting, 4)} (cognitive {m.Cognitive})");

        if (m.Parameters >= 7)
            return new Diagnosis("long-parameter-list", "Long parameter list",
                ParameterBand(m.Parameters), subject, loc,
                $"{m.Parameters} parameters{Over(m.Parameters, 7)} - consider a parameter object");

        return null;
    }

    /// <summary>
    /// Zero or more type-level conclusions (none for test code). Each rule is an independent
    /// dimension (god-class / fragile-base / low-cohesion / hub), so it is delegated to its own
    /// helper below - this keeps <see cref="ForType"/> itself a flat sequence of independent checks
    /// (dogfooded: a single function combining all four inline pushed its own cyclomatic/cognitive
    /// numbers into codemetrics's own "complex method" band). The god-class/low-cohesion booleans
    /// gate the later hub/low-cohesion rules exactly as before - only how they are threaded (return
    /// value instead of a local) changed, not the logic.
    /// </summary>
    public static IEnumerable<Diagnosis> ForType(TypeMetric t)
    {
        if (IsTestContext(t.File, t.Namespace, t.Name)) yield break;
        // file:line locus (line 0 when the caller did not model a source location, e.g. unit tests).
        var loc = t.StartLine > 0
            ? $"{System.IO.Path.GetFileName(t.File)}:{t.StartLine}"
            : System.IO.Path.GetFileName(t.File);

        var godClass = GodClassDiagnosis(t, loc);
        if (godClass is not null) yield return godClass;

        var fragileBase = FragileBaseDiagnosis(t, loc);
        if (fragileBase is not null) yield return fragileBase;

        var lowCohesion = LowCohesionDiagnosis(t, loc, isGodClass: godClass is not null);
        if (lowCohesion is not null) yield return lowCohesion;

        var hub = HubDiagnosis(t, loc, isGodClass: godClass is not null, isLowCohesion: lowCohesion is not null);
        if (hub is not null) yield return hub;
    }

    // God class: depends on much *and* actually does a lot of work - and is EITHER internally
    // incohesive (LCOM4) OR simply enormous. Two structural preconditions gate both arms:
    //
    // * FieldCount >= 1 - LCOM4 and coupling are meaningless for genuinely stateless code (they are
    // high by construction), so a class with no INSTANCE state is never a god class regardless of
    // its numbers. FieldCount counts only instance, non-const/non-static fields plus primary-ctor
    // params (RepositoryAnalyzer), so a stateless facade reports FieldCount 0. Without this guard,
    // pure DI/startup facades tripped the rule in the wild: a DI-registration facade
    // (FieldCount 0, coupling 68, LCOM4 6, WMC 29 - env-var/URL branching in wiring methods pushed
    // WMC past the composition-root floor) and a startup facade (a static class whose only
    // fields are `private const int`, now FieldCount 0). The guard excludes ONLY such genuinely
    // stateless classes: a controller carrying injected DI fields (instance dependency fields)
    // has FieldCount >= 1 and is NOT excluded by it - if it
    // also depends on a lot and does a lot, it is still (acceptably) flagged. This mirrors the
    // identical guard the low-cohesion rule already carries.
    // * InRepoCoupling >= 15 && MethodCount >= 8 - it depends on a lot and has enough surface to
    // split.
    //
    // Arm 1 (incohesive) - the WMC>=20 floor distinguishes a real god class from a trivial
    // composition root (a `*StartupExtensions` with WMC 9 across 9 methods) that would otherwise
    // pass on high coupling + by-construction high LCOM4. Requires LCOM4 >= 3.
    //
    // Arm 2 (oversized) - a single shared field (logger/repo) can union every method into 1-2
    // LCOM4 clusters, welding a genuinely huge multi-responsibility controller below the LCOM4>=3
    // gate. A very large controller (WMC 180, the highest observed, with structurally identical
    // sibling controllers at 150-169) escaped Arm 1 with LCOM4=2 while those siblings were all
    // flagged. So a very high WMC (>= 150) stands in for incohesion: at
    // that size the class is doing too much irrespective of field-sharing. The floor is set high
    // enough to catch only those very large controllers and add no new FPs on
    // mid-size controllers (which stay below the oversized-WMC floor at WMC ~82-95).
    private static Diagnosis? GodClassDiagnosis(TypeMetric t, string loc)
    {
        var isGodClass = t.FieldCount >= 1 && t.InRepoCoupling >= 15 && t.MethodCount >= 8
            && ((t.Lcom4 >= 3 && t.WeightedMethods >= 20) || t.WeightedMethods >= 150);
        if (!isGodClass) return null;

        // HIGH requires the offender to be over threshold on *multiple* independent dimensions
        // (size/WMC, coupling, cohesion) - or to be flatly oversized (WMC >= 150). A pure-coupling
        // offender (high in-repo coupling but modest size and cohesion) is only MODERATE: coupling
        // alone must not outrank a large, incohesive class. Before this, coupling >= 30 *by itself*
        // raised HIGH, so a wide DI/wiring class outranked a 44-method / WMC-115 controller.
        const int SizeHigh = 100, CouplingHigh = 30, CohesionHigh = 6, OversizedWmc = 150;
        int highDimensions = (t.WeightedMethods >= SizeHigh ? 1 : 0)
                           + (t.InRepoCoupling >= CouplingHigh ? 1 : 0)
                           + (t.Lcom4 >= CohesionHigh ? 1 : 0);
        var severity = t.WeightedMethods >= OversizedWmc || highDimensions >= 2
            ? Severity.High : Severity.Medium;
        return new Diagnosis("god-class", "God class", severity, t.Name, loc,
            $"WMC {t.WeightedMethods}{Over(t.WeightedMethods, SizeHigh)}, " +
            $"in-repo coupling {t.InRepoCoupling}{Over(t.InRepoCoupling, CouplingHigh)}, " +
            $"LCOM4 {t.Lcom4}{Over(t.Lcom4, CohesionHigh)}, {t.MethodCount} methods");
    }

    // Fragile base class: complex and widely inherited - changes ripple to subclasses. This
    // measures an ORTHOGONAL axis (inheritance fan-out) from god-class/low-cohesion (cohesion)
    // and carries a distinct remediation, so it co-fires independently - a type can be both a
    // god class and a fragile base and deserves both conclusions.
    private static Diagnosis? FragileBaseDiagnosis(TypeMetric t, string loc)
    {
        if (t.NumberOfChildren < 3 || t.WeightedMethods < 20) return null;
        return new Diagnosis("fragile-base", "Fragile base class",
            t.NumberOfChildren >= 6 ? Severity.High : Severity.Medium,
            t.Name, loc,
            $"{t.NumberOfChildren} subclasses, WMC {t.WeightedMethods}, DIT {t.DepthOfInheritance}");
    }

    // Low cohesion on its own (when not already flagged as a god class - both key off LCOM4, so
    // low-cohesion stays suppressed behind god-class to avoid a redundant conclusion). LCOM4
    // measures methods sharing instance fields, so it is only meaningful for a class that *has*
    // state and does real work: a stateless static helper (FieldCount 0 - e.g. BlobKeys,
    // PurlNormalizer) has an LCOM4 of ~method-count by construction, which is not a cohesion
    // problem. Require instance state and a non-trivial WMC before calling it incohesive.
    //
    // Framework interface-adapter exemption: a type that *directly* implements many
    // interfaces (>= 4) has a by-construction high LCOM4 and "consider splitting" is not actionable -
    // it is mandated to expose one broad, interface-partitioned surface. For example, an ASP.NET Identity
    // `UserStore` might implement 6 store interfaces
    // (IUserPasswordStore + IUserEmailStore + IUserTwoFactorStore + IUserAuthenticatorKeyStore +
    // IUserTwoFactorRecoveryCodeStore + IUserSecurityStampStore); ~20 of its methods are
    // interface-mandated one-liners operating on the `user` PARAMETER (`GetUserIdAsync(user) => user.Id`),
    // not instance state, so each is its own LCOM4 component (LCOM4 24). `UserManager<TUser>` requires a
    // SINGLE store implementing these, so the split the diagnosis recommends is impossible. The floor is
    // 4 - high enough to exempt these multi-contract adapters but to leave a genuinely incohesive class
    // (e.g. `SchemaInitializer`: LCOM4 20 from dozens of independent migrations, few/no interfaces)
    // firing. InterfaceCount counts DIRECTLY-declared interfaces plus a +1 correction for an error-type
    // base under the reference-free compilation (RepositoryAnalyzer: sym.Interfaces + error-type
    // sym.BaseType) - because Roslyn binds the first unresolved base-list entry as the base CLASS, the
    // six-interface stores report InterfaceCount 6 (not 5) and a genuine 4-external-interface adapter
    // reports 4 (not 3), so both are correctly exempted. A deep RESOLVED inheritance chain does not
    // inflate it (a resolved base type is not an error type).
    private static Diagnosis? LowCohesionDiagnosis(TypeMetric t, string loc, bool isGodClass)
    {
        const int InterfaceAdapterFloor = 4;
        var isLowCohesion = !isGodClass && t.Lcom4 >= 8 && t.FieldCount >= 1 && t.WeightedMethods >= 20
            && t.InterfaceCount < InterfaceAdapterFloor;
        if (!isLowCohesion) return null;
        return new Diagnosis("low-cohesion", "Low cohesion",
            Severity.Medium, t.Name, loc,
            $"LCOM4 {t.Lcom4} - {t.Lcom4} unrelated method clusters; consider splitting");
    }

    // Hub / high fan-out: a type with a lot of in-repo fan-out (it depends on many other types) but
    // that is itself SMALL - low weighted-method work. This is the DI/startup facade or composition
    // root: a `ServiceRegistration` (coupling 68, WMC 29), a wiring facade, a `*StartupExtensions`.
    // The god-class rule deliberately does NOT flag these (its FieldCount>=1 guard excludes the
    // stateless ones, and its WMC/LCOM4 floors excuse the trivial composition roots), so before this
    // rule they surfaced only implicitly in the coupling table. Naming them - at LOW/MEDIUM, never
    // "god class" - tells the reader the wide fan-out is a recognised hub shape, not an unclassified
    // smell.
    //
    // "Fan-out" here is efferent in-repo coupling - the same actionable number god-class keys off.
    // codemetrics does not model a per-type afferent count. The discriminators:
    //   * InRepoCoupling >= 20 (Medium band) - genuinely high fan-out, not an ordinary collaborator.
    //   * WeightedMethods < 50 - it is SMALL: it wires rather than works. This is what separates a hub
    //     from a mid-size/large controller (WMC 82-180), which does real work and is NOT relabeled a hub.
    //   * Gated behind !isGodClass && !isLowCohesion so a genuine god class / incohesive type keeps its
    //     stronger label and a type is never double-classified. LCOM4 is intentionally NOT gated: the
    //     stateless facades this targets have a high LCOM4 by construction (every method its own
    //     component - exactly why the god-class FieldCount guard exists), so requiring low cohesion here
    //     would exclude the very shapes the rule is for.
    // Severity is MEDIUM once the fan-out reaches the High coupling band (>= 40) and LOW otherwise - a
    // hub is informational, not a defect.
    private static Diagnosis? HubDiagnosis(TypeMetric t, string loc, bool isGodClass, bool isLowCohesion)
    {
        const int HubCouplingFloor = 20, HubWmcCeiling = 50;
        // An interface wires nothing: its fan-out is the parameter and return types of the contract it
        // declares (a typed HTTP client with one method per endpoint), not a facade to keep thin.
        if (t.Kind.Equals("interface", StringComparison.OrdinalIgnoreCase)) return null;
        if (isGodClass || isLowCohesion
            || t.InRepoCoupling < HubCouplingFloor || t.WeightedMethods >= HubWmcCeiling) return null;
        return new Diagnosis("hub", "Hub / high fan-out",
            InRepoCoupling(t.InRepoCoupling) >= Severity.High ? Severity.Medium : Severity.Low,
            t.Name, loc,
            $"in-repo coupling {t.InRepoCoupling}{Over(t.InRepoCoupling, HubCouplingFloor)}, " +
            $"WMC {t.WeightedMethods}, LCOM4 {t.Lcom4} - wide fan-out but small; a facade/composition root, not a god class");
    }

    // Name suffixes that mark a type as a data holder rather than a behavior/logic type. An
    // options/config/DTO bag is legitimately concrete and widely depended on. Kept here (interpretation
    // layer) so the vocabulary is tunable alongside the other thresholds.
    private static readonly string[] DataTypeSuffixes =
    {
        "Options", "Option", "Config", "Configuration", "Settings", "Setting",
        "Dto", "Dtos", "Request", "Response", "Model", "Models", "Record",
        "Validator", "Args", "Parameters", "Params", "Poco", "Constants",
        // Value vocabularies and error types: enumeration classes (the class-based enum pattern) and
        // exceptions are concrete by nature and exist to be referenced from everywhere.
        "Enum", "Enums", "Enumeration", "Exception",
    };

    /// <summary>
    /// True when a type is shaped like a data holder rather than a logic type: an enum, a type with no
    /// methods besides its constructors (a pure POCO / positional record - a constructor only fills the
    /// data in, it is not behavior), or a type whose name carries a data-bag suffix
    /// (Options/Config/Settings/Dto/Request/Response/Model/Record/Validator/...). Used to recognize an
    /// options/DTO namespace, which is *supposed* to be concrete and depended on - so it must not be
    /// flagged as architectural rigidity ("introduce abstractions to invert dependencies" is anti-advice
    /// for a config-POCO bag). Deliberately narrow: a single logic-bearing type in a namespace makes it
    /// not data-only, so genuine rigid namespaces (services/controllers/infrastructure) are unaffected.
    /// <paramref name="methodCount"/> excludes constructors. <paramref name="baseTypeName"/> is the simple
    /// name of the base class, if any: a type derived from <c>Enumeration</c> or <c>Exception</c> is a
    /// value or an error whatever it is itself called.
    /// </summary>
    public static bool LooksLikeDataType(string name, string kind, int methodCount, string? baseTypeName = null)
    {
        if (kind.Equals("enum", StringComparison.OrdinalIgnoreCase)) return true;
        if (methodCount == 0) return true; // no behavior - a pure data holder
        return HasDataSuffix(name) || (baseTypeName is not null && HasDataSuffix(baseTypeName));
    }

    private static bool HasDataSuffix(string name)
        => DataTypeSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal));

    /// <summary>Namespace-level conclusion, or null. Skips test namespaces and phantom tiny namespaces.</summary>
    public static Diagnosis? ForNamespace(NamespaceMetric n)
    {
        if (IsTestNamespace(n.Name)) return null;
        // Zone of pain: concrete and heavily depended-on, far from the main sequence - hard to change.
        // ConcreteDataOnly exempts an options/DTO-POCO bag (e.g. Dependably.Configuration: OciOptions +
        // OciUpstreamRegistryOptions + OciAuthType enum + OciOptionsValidator): being concrete and widely
        // depended on is the *intended* shape of a config namespace, not rigidity to invert. Ca here is
        // the production-only fan-in (test-namespace referrers are excluded in RepositoryAnalyzer.Afferent),
        // so the threshold measures real production dependence, not test-using inflation.
        if (!n.ConcreteDataOnly
            && n.DistanceFromMainSequence >= 0.6 && n.AfferentCoupling >= 8 && n.Abstractness < 0.3 && n.TypeCount >= 3)
            return new Diagnosis("architectural-rigidity", "Architectural rigidity (zone of pain)",
                n.DistanceFromMainSequence >= 0.8 ? Severity.High : Severity.Medium,
                n.Name, n.Name,
                $"D {n.DistanceFromMainSequence:0.00}, Ca {n.AfferentCoupling}, abstractness {n.Abstractness:0.00} - concrete and widely depended on");

        return null;
    }

    // ---- Shared-schema mapping: the suite-wide severity ladder + finding taxonomy. ----

    /// <summary>
    /// Maps a codemetrics band to the canonical Dependably severity-ladder string
    /// (Low->low, Medium->moderate, High->high, Critical->critical). None collapses to the ladder floor
    /// (<c>info</c>) but is never emitted - diagnoses always carry at least Low.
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
        "fragile-base" or "architectural-rigidity" or "hub" => "architecture",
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
        "hub" => "Often an intentional facade/composition root; keep the fan-out deliberate and thin.",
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
