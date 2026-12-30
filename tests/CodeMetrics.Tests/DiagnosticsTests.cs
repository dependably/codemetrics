using Xunit;

namespace CodeMetrics.Tests;

public class DiagnosticsTests
{
    private static MethodMetric Method(string name = "M", string type = "C", string ns = "App",
        string file = "C.cs", int cyclomatic = 1, int cognitive = 0, double mi = 100, int nesting = 0, int parameters = 0)
        => new(name, type, ns, file, 1, 1, parameters, cyclomatic, cognitive, 0, mi, nesting);

    private static TypeMetric Type(string name = "C", string ns = "App", string file = "C.cs",
        int methodCount = 1, int wmc = 1, int children = 0, int dit = 1, int coupling = 1, int inRepo = 1, int lcom = 1,
        int fieldCount = 0, int interfaceCount = 0)
        => new(name, ns, file, "class", false, 10, methodCount, fieldCount, wmc, dit, children, coupling, inRepo, lcom, 100, interfaceCount);

    // A zone-of-pain-shaped namespace by default (D 1.00, Ca 20, abstractness 0.00, 5 types); flip
    // concreteDataOnly to model an options/DTO bag.
    private static NamespaceMetric Namespace(string name = "App.Infra", int typeCount = 5, int abstractCount = 0,
        double abstractness = 0.0, int ca = 20, int ce = 0, double instability = 0.0, double distance = 1.0,
        bool concreteDataOnly = false)
        => new(name, typeCount, abstractCount, abstractness, ca, ce, instability, distance, concreteDataOnly);

    [Theory]
    [InlineData(5, Severity.None)]
    [InlineData(6, Severity.Low)]
    [InlineData(11, Severity.Medium)]
    [InlineData(21, Severity.High)]
    [InlineData(50, Severity.Critical)]
    public void CyclomaticBands(int v, Severity expected) => Assert.Equal(expected, Diagnostics.Cyclomatic(v));

    [Theory]
    [InlineData(60.0, Severity.None)]
    [InlineData(59.0, Severity.Low)]
    [InlineData(39.0, Severity.Medium)]
    [InlineData(19.0, Severity.High)]
    [InlineData(9.0, Severity.Critical)]
    public void MaintainabilityBands(double v, Severity expected) => Assert.Equal(expected, Diagnostics.Maintainability(v));

    [Fact]
    public void GodClassRequiresCouplingCohesionAndSize()
    {
        // Genuine god class (CargoController/RpmController shape): instance state + high coupling +
        // incohesion + real work. fieldCount >= 1 is now required.
        Assert.Contains(Diagnostics.ForType(Type(inRepo: 20, lcom: 4, methodCount: 10, wmc: 30, fieldCount: 3)), d => d.Kind == "god-class");
        // Below any one threshold -> not a god class (fieldCount held at 1 so the *named* threshold
        // is the only thing failing).
        Assert.DoesNotContain(Diagnostics.ForType(Type(inRepo: 20, lcom: 1, methodCount: 10, wmc: 30, fieldCount: 3)), d => d.Kind == "god-class");
        Assert.DoesNotContain(Diagnostics.ForType(Type(inRepo: 5, lcom: 4, methodCount: 10, wmc: 30, fieldCount: 3)), d => d.Kind == "god-class");
    }

    [Fact]
    public void GodClassRequiresInstanceState()
    {
        // FALSE POSITIVE guard. A genuinely stateless class (FieldCount 0) with high coupling,
        // high LCOM4 and past the WMC>=20 floor is NOT a god class - LCOM4/coupling are meaningless
        // for stateless code. Models a stateless facade shape (`ServiceRegistration` coupling 68,
        // LCOM4 6, 8 methods, WMC 29; `StartupExtensions`, a static class whose only fields are
        // `private const int` -> FieldCount 0). A class that DOES carry instance state (e.g. a controller
        // with injected DI fields such as `TrustAnchorController`) has FieldCount >= 1 and is NOT excluded
        // by the guard - the fieldCount:2 case below shows it firing again. Also must not be relabeled
        // low-cohesion.
        var svc = Diagnostics.ForType(Type(name: "ServiceRegistration", inRepo: 68, lcom: 6, methodCount: 8, wmc: 29, fieldCount: 0)).ToList();
        Assert.DoesNotContain(svc, d => d.Kind == "god-class");
        Assert.DoesNotContain(svc, d => d.Kind == "low-cohesion");
        var startup = Diagnostics.ForType(Type(name: "StartupExtensions", inRepo: 15, lcom: 8, methodCount: 13, wmc: 31, fieldCount: 0)).ToList();
        Assert.DoesNotContain(startup, d => d.Kind == "god-class");
        Assert.DoesNotContain(startup, d => d.Kind == "low-cohesion");
        // A class WITH instance state (DI fields) is a genuine god class again - the guard does not exclude it.
        Assert.Contains(Diagnostics.ForType(Type(name: "TrustAnchorController", inRepo: 15, lcom: 8, methodCount: 13, wmc: 31, fieldCount: 2)), d => d.Kind == "god-class");
    }

    [Fact]
    public void GodClassFlaggedForOversizedControllerDespiteLowLcom4()
    {
        // FALSE NEGATIVE. `MavenController` shape - WMC 180 (highest in the repo), 28 methods,
        // in-repo coupling 46, but LCOM4=2 because a shared logger/repo field welds every method into
        // 2 clusters. The LCOM4>=3 arm misses it; the WMC>=150 oversized arm catches it. High severity.
        var ds = Diagnostics.ForType(Type(name: "MavenController", inRepo: 46, lcom: 2, methodCount: 28, wmc: 180, fieldCount: 4)).ToList();
        var god = Assert.Single(ds, d => d.Kind == "god-class");
        Assert.Equal(Severity.High, god.Severity);
        // Only ONE god-class diagnosis even though a class could satisfy both arms (no double-fire).
        Assert.Single(Diagnostics.ForType(Type(name: "OciController", inRepo: 46, lcom: 8, methodCount: 28, wmc: 169, fieldCount: 4)), d => d.Kind == "god-class");
    }

    [Fact]
    public void MidSizeControllerBelowOversizedFloorNotFlaggedByWmcArm()
    {
        // calibration: a mid-size controller welded to LCOM4 2 by a shared field but with WMC
        // below the 150 oversized floor (Org WMC 95 / Auth WMC 82 shape) is deliberately NOT caught
        // by the WMC arm - chosen conservatively to add no new FPs. (It still fails the LCOM4 arm.)
        Assert.DoesNotContain(Diagnostics.ForType(Type(name: "OrgController", inRepo: 30, lcom: 2, methodCount: 20, wmc: 95, fieldCount: 4)), d => d.Kind == "god-class");
    }

    [Fact]
    public void GodClassNotFlaggedForTrivialCompositionRoot()
    {
        // High coupling + high LCOM4 but trivial WMC = a DI registration / composition facade,
        // not a god class. It must not be relabeled as low-cohesion either. WMC 9 is below both the
        // Arm-1 (>=20) and Arm-2 (>=150) floors.
        var ds = Diagnostics.ForType(Type(inRepo: 62, lcom: 9, methodCount: 9, wmc: 9, fieldCount: 2)).ToList();
        Assert.DoesNotContain(ds, d => d.Kind == "god-class");
        Assert.DoesNotContain(ds, d => d.Kind == "low-cohesion");
    }

    [Fact]
    public void GodClassHighRequiresMultipleDimensions() // regression: coupling alone must not reach HIGH
    {
        // Pure-coupling offender (a wide DI/wiring class): in-repo coupling over the HIGH bar but modest
        // size and cohesion -> only MODERATE. On the OLD ranking (coupling >= 30 raised HIGH by itself)
        // this outranked larger, incohesive classes; the fix requires multiple tripped dimensions.
        var coupling = Diagnostics.ForType(Type(inRepo: 35, lcom: 3, methodCount: 10, wmc: 30, fieldCount: 2))
            .First(d => d.Kind == "god-class");
        Assert.Equal(Severity.Medium, coupling.Severity);

        // Over two independent dimensions (size WMC + cohesion) -> HIGH, and the detail annotates the
        // tripped thresholds so the reader sees WHY (WMC 115 (>=100)).
        var multi = Diagnostics.ForType(Type(inRepo: 20, lcom: 6, methodCount: 20, wmc: 115, fieldCount: 3))
            .First(d => d.Kind == "god-class");
        Assert.Equal(Severity.High, multi.Severity);
        Assert.Contains("WMC 115 (>=100)", multi.Detail);
    }

    [Fact]
    public void FragileBaseClassNeedsChildrenAndComplexity()
        => Assert.Contains(Diagnostics.ForType(Type(children: 4, wmc: 25)), d => d.Kind == "fragile-base");

    [Fact]
    public void ComplexHotspotMethod()
    {
        // Genuinely hard *and* unmaintainable: high cognitive complexity, not just branch count.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 30, cognitive: 26, mi: 25));
        Assert.NotNull(d);
        Assert.Equal("complex-hotspot", d!.Kind);
    }

    [Fact]
    public void FlatDispatchTableIsNotAHotspot()
    {
        // High cyclomatic but cognitively trivial (a big switch) and shallow - a dispatch table,
        // not a complex method. Cyclomatic alone must not raise a HIGH false alarm.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 32, cognitive: 1, mi: 50));
        Assert.NotNull(d);
        Assert.Equal("dispatch-table", d!.Kind);
        Assert.Equal(Severity.Low, d.Severity);
    }

    [Fact]
    public void DeeplyNestedMethod()
        => Assert.Equal("deep-nesting", Diagnostics.ForMethod(Method(nesting: 4))!.Kind);

    // ---- Precedence: the general complex-method band must not be masked by the sub-High
    // specific labels, and must not re-inflate a flat dispatch table. ----

    [Fact]
    public void CleanMetricManyParamMethodIsLongParameterList()
    {
        // 8 params but otherwise unremarkable metrics (band None): no complexity label applies,
        // so the long-parameter-list conclusion is the one that fires.
        var d = Diagnostics.ForMethod(Method(parameters: 8));
        Assert.NotNull(d);
        Assert.Equal("long-parameter-list", d!.Kind);
    }

    [Fact]
    public void ShouldFlagAdmitsCleanMetricManyParamMethod()
    {
        // The _flagged pre-screen (RepositoryAnalyzer) must admit a param-heavy clean-metric method
        // even though MethodSeverity ignores parameter count - else ForMethod never runs on it.
        Assert.True(Diagnostics.ShouldFlag(Method(parameters: 7)));
        Assert.False(Diagnostics.ShouldFlag(Method(parameters: 6, cyclomatic: 3, cognitive: 2, mi: 90)));
        Assert.True(Diagnostics.ShouldFlag(Method(cyclomatic: 15))); // Medium band still admitted
    }

    [Fact]
    public void HighComplexityManyParamMethodIsComplexMethodNotLongParameterList()
    {
        // cyclomatic High (25) + cognitive High (25) so it is NOT a flat dispatch table, plus 7
        // params. The general complex-method (band High) must win over the long-parameter-list label.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 25, cognitive: 25, mi: 100, parameters: 7));
        Assert.NotNull(d);
        Assert.Equal("complex-method", d!.Kind);
        Assert.Equal(Severity.High, d.Severity);
    }

    [Fact]
    public void CriticalBandDeeplyNestedMethodIsComplexMethodNotDeepNesting()
    {
        // Enrichment case: cyclomatic 55 (Critical), cognitive 20 (Medium - so no
        // dispatch-table diversion), MI 45 (so no complex-hotspot), nesting 4. Its true band is
        // Critical; it must report complex-method at Critical, not deep-nesting at Medium.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 55, cognitive: 20, mi: 45, nesting: 4));
        Assert.NotNull(d);
        Assert.Equal("complex-method", d!.Kind);
        Assert.Equal(Severity.Critical, d.Severity);
    }

    // ---- dispatch-table must not absorb a Critical-MI method. ----

    [Fact]
    public void LowMiLargeSwitchReachesComplexHotspotNotDispatchTable()
    {
        // cyclomatic 100 driven by a flat switch (cognitive 5, nesting 0), but Critical-band MI (5).
        // The MI < 10 floor stops dispatch-table from absorbing it; it falls through to
        // complex-hotspot and is rated Critical.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 100, cognitive: 5, mi: 5, nesting: 0));
        Assert.NotNull(d);
        Assert.Equal("complex-hotspot", d!.Kind);
        Assert.Equal(Severity.Critical, d.Severity);
    }

    [Fact]
    public void NormalMiLargeSwitchStillDivertsToDispatchTable()
    {
        // Same flat shape but healthy MI (50): still a benign dispatch table, not a hotspot.
        var d = Diagnostics.ForMethod(Method(cyclomatic: 100, cognitive: 5, mi: 50, nesting: 0));
        Assert.NotNull(d);
        Assert.Equal("dispatch-table", d!.Kind);
    }

    // ---- fragile-base co-fires with god-class (orthogonal axes). ----

    [Fact]
    public void GodClassAndFragileBaseCoFire()
    {
        // A type that is BOTH a god class (coupling 20, LCOM4 5, methods 10, WMC 30, instance state)
        // AND a fragile base (6 children, WMC 30) must yield both diagnoses - different risks.
        var ds = Diagnostics.ForType(Type(inRepo: 20, lcom: 5, methodCount: 10, wmc: 30, children: 6, fieldCount: 2)).ToList();
        Assert.Contains(ds, d => d.Kind == "god-class");
        Assert.Contains(ds, d => d.Kind == "fragile-base");
    }

    // ---- Low cohesion, and the framework interface-adapter exemption. ----

    [Fact]
    public void LowCohesionFiresForGenuineIncohesiveClass()
    {
        // SchemaInitializer shape: LCOM4 20 from dozens of independent migration methods, few/no
        // interfaces, has instance state and does real work. A genuine low-cohesion smell -> flagged.
        var ds = Diagnostics.ForType(Type(name: "SchemaInitializer",
            lcom: 20, fieldCount: 2, wmc: 24, methodCount: 24, inRepo: 5, interfaceCount: 0)).ToList();
        Assert.Contains(ds, d => d.Kind == "low-cohesion");
    }

    [Fact]
    public void LowCohesionExemptsManyInterfaceFrameworkAdapter()
    {
        // FALSE POSITIVE guard. `AppUserStore` / `AdminUserStore` shape: LCOM4
        // 24 inflated by ~20 interface-mandated one-liners on the `user` parameter, but the type
        // *directly* implements 6 ASP.NET Identity store interfaces. `UserManager<TUser>` requires ONE
        // store implementing them all, so "consider splitting" is not actionable -> not flagged.
        var ds = Diagnostics.ForType(Type(name: "AppUserStore",
            lcom: 24, fieldCount: 1, wmc: 24, methodCount: 24, inRepo: 8, interfaceCount: 6)).ToList();
        Assert.DoesNotContain(ds, d => d.Kind == "low-cohesion");
    }

    [Fact]
    public void LowCohesionInterfaceFloorIsCalibratedAtFour()
    {
        // Calibration: the exemption floor is 4 directly-declared interfaces. A class implementing 3
        // interfaces is NOT exempt (still a genuine cohesion concern); 4 crosses into adapter territory.
        Assert.Contains(
            Diagnostics.ForType(Type(name: "ThreeIface", lcom: 12, fieldCount: 1, wmc: 24, methodCount: 20, interfaceCount: 3)),
            d => d.Kind == "low-cohesion");
        Assert.DoesNotContain(
            Diagnostics.ForType(Type(name: "FourIface", lcom: 12, fieldCount: 1, wmc: 24, methodCount: 20, interfaceCount: 4)),
            d => d.Kind == "low-cohesion");
    }

    // ---- Hub / high fan-out: names DI/startup facades without mislabeling them "god class". ----

    [Fact]
    public void HubFlaggedForHighFanOutStatelessFacade()
    {
        // ServiceRegistration shape: high in-repo fan-out (coupling 68) but small work (WMC 29) and
        // stateless (FieldCount 0). The god-class rule excludes it; the hub rule names it instead - MEDIUM,
        // since the fan-out reaches the High coupling band (>= 40). Fails on old code: "hub" did not exist.
        var ds = Diagnostics.ForType(Type(name: "ServiceRegistration", inRepo: 68, lcom: 6, methodCount: 8, wmc: 29, fieldCount: 0)).ToList();
        var hub = Assert.Single(ds, d => d.Kind == "hub");
        Assert.Equal(Severity.Medium, hub.Severity);
        Assert.DoesNotContain(ds, d => d.Kind == "god-class");
    }

    [Fact]
    public void HubIsLowForModerateFanOut()
    {
        // Fan-out in the Medium coupling band (20-39) is a hub but only LOW severity - informational.
        var hub = Diagnostics.ForType(Type(name: "WiringFacade", inRepo: 22, lcom: 2, methodCount: 8, wmc: 18, fieldCount: 2))
            .First(d => d.Kind == "hub");
        Assert.Equal(Severity.Low, hub.Severity);
    }

    [Fact]
    public void HubNotFlaggedForGodClassOrIncohesiveType()
    {
        // A genuine god class keeps its stronger label - no double-classification as a hub.
        Assert.DoesNotContain(
            Diagnostics.ForType(Type(name: "MavenController", inRepo: 46, lcom: 2, methodCount: 28, wmc: 180, fieldCount: 4)),
            d => d.Kind == "hub");
        // A low-cohesion type is likewise not also a hub.
        Assert.DoesNotContain(
            Diagnostics.ForType(Type(name: "SchemaInitializer", inRepo: 20, lcom: 20, methodCount: 24, wmc: 24, fieldCount: 2)),
            d => d.Kind == "hub");
    }

    [Fact]
    public void HubNotFlaggedForMidSizeControllerThatDoesRealWork()
    {
        // High fan-out but WMC 95 (>= the small-work ceiling of 50): it does real work, so it is a
        // (possibly large) worker, NOT a hub facade. Must not be relabeled a hub.
        Assert.DoesNotContain(
            Diagnostics.ForType(Type(name: "OrgController", inRepo: 30, lcom: 2, methodCount: 20, wmc: 95, fieldCount: 4)),
            d => d.Kind == "hub");
    }

    [Fact]
    public void HubNotFlaggedForOrdinaryLowFanOutType()
    {
        // Fan-out below the hub floor (< 20) is an ordinary collaborator, not a hub.
        Assert.DoesNotContain(
            Diagnostics.ForType(Type(name: "Plain", inRepo: 10, lcom: 2, methodCount: 5, wmc: 10, fieldCount: 1)),
            d => d.Kind == "hub");
    }

    [Theory]
    [InlineData("App", "Foo", "src/Foo.cs", false)]
    [InlineData("App", "FooTests", "src/FooTests.cs", true)]
    [InlineData("App.Tests", "Foo", "src/Foo.cs", true)]
    [InlineData("App", "Foo", "tests/Foo.cs", true)]
    public void TestContextDetection(string ns, string type, string file, bool isTest)
        => Assert.Equal(isTest, Diagnostics.IsTestContext(file, ns, type));

    [Fact]
    public void TestCodeIsExcludedFromDiagnoses()
    {
        Assert.Empty(Diagnostics.ForType(Type(name: "FooTests", inRepo: 20, lcom: 4, methodCount: 10)));
        Assert.Null(Diagnostics.ForMethod(Method(type: "FooTests", cyclomatic: 30, mi: 25)));
    }

    // ---- Zone-of-pain (architectural-rigidity). ----

    [Fact]
    public void ZoneOfPainFiresForLargeConcreteWidelyDependedNamespace()
    {
        // A genuine logic namespace (Infrastructure/Security shape): concrete, far from the main
        // sequence, widely depended-on, many types, and NOT a data bag -> still flagged.
        var d = Diagnostics.ForNamespace(Namespace(name: "Dependably.Infrastructure",
            typeCount: 12, ca: 30, abstractness: 0.0, distance: 1.0, concreteDataOnly: false));
        Assert.NotNull(d);
        Assert.Equal("architectural-rigidity", d!.Kind);
    }

    [Fact]
    public void ZoneOfPainExemptsOptionsDtoBagNamespace()
    {
        // Dependably.Configuration shape: same rigid metrics (D 1.00, Ca 13, abstractness 0.00) but all
        // types are options/DTO/enum/validator -> concreteDataOnly -> exempt (anti-advice suppressed).
        var d = Diagnostics.ForNamespace(Namespace(name: "Dependably.Configuration",
            typeCount: 4, ca: 13, abstractness: 0.0, distance: 1.0, concreteDataOnly: true));
        Assert.Null(d);
    }

    [Theory]
    [InlineData("OciOptions", "class", 1, true)]            // Options suffix
    [InlineData("OciUpstreamRegistryOptions", "class", 2, true)]
    [InlineData("OciAuthType", "enum", 0, true)]            // enum
    [InlineData("OciOptionsValidator", "class", 3, true)]   // Validator suffix
    [InlineData("RegistryEntry", "class", 0, true)]         // method-less POCO
    [InlineData("RegistryService", "class", 6, false)]      // logic type -> not data
    [InlineData("BlobStore", "class", 4, false)]
    public void LooksLikeDataTypeClassifies(string name, string kind, int methods, bool expected)
        => Assert.Equal(expected, Diagnostics.LooksLikeDataType(name, kind, methods));

    // ---- hub: an interface is a contract, not a facade ----

    [Fact]
    public void HubNotRaisedForInterface()
    {
        var wide = Type(name: "IOrdersClient", methodCount: 30, wmc: 30, inRepo: 60, lcom: 0);
        Assert.Contains(Diagnostics.ForType(wide), d => d.Kind == "hub"); // precondition: a class this wide is a hub
        Assert.DoesNotContain(Diagnostics.ForType(wide with { Kind = "interface" }), d => d.Kind == "hub");
    }

    // ---- data holders: value vocabularies and error types ----

    [Theory]
    [InlineData("OrderStateEnumeration", "class", 2, true)]
    [InlineData("CurrencyEnums", "class", 1, true)]
    [InlineData("NotFoundException", "class", 1, true)]
    [InlineData("OrderService", "class", 1, false)]
    public void LooksLikeDataTypeRecognizesEnumerationAndExceptionTypes(string name, string kind, int methods, bool expected)
        => Assert.Equal(expected, Diagnostics.LooksLikeDataType(name, kind, methods));

    [Theory]
    [InlineData("Colors", "Enumeration", true)]        // the class-based enum pattern, whatever the subclass is called
    [InlineData("OrderRejected", "DomainException", true)]
    [InlineData("OrderService", "ServiceBase", false)]
    [InlineData("OrderService", null, false)]
    public void LooksLikeDataTypeConsidersTheBaseClassName(string name, string? baseTypeName, bool expected)
        => Assert.Equal(expected, Diagnostics.LooksLikeDataType(name, "class", methodCount: 2, baseTypeName));
}
