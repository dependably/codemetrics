namespace CodeMetrics;

public sealed record MethodMetric(
    string Name,
    string Type,
    string Namespace,
    string File,
    int StartLine,
    int Sloc,
    int Parameters,
    int Cyclomatic,
    int Cognitive,
    double HalsteadVolume,
    double MaintainabilityIndex,
    int MaxNesting);

public sealed record TypeMetric(
    string Name,
    string Namespace,
    string File,
    string Kind,
    bool IsAbstract,
    int Sloc,
    int MethodCount,
    int FieldCount,
    int WeightedMethods,
    int DepthOfInheritance,
    int NumberOfChildren,
    int ClassCoupling,
    int InRepoCoupling,
    int Lcom4,
    double AverageMaintainabilityIndex,
    // Appended (JSON-stable): the number of interfaces this type *directly* declares in its base list
    // (from INamedTypeSymbol.Interfaces - not the transitive AllInterfaces, so inherited/base-interface
    // interfaces are not double-counted). A type mandated to implement many framework interfaces (e.g. an
    // ASP.NET Identity store implementing IUserPasswordStore + IUserEmailStore +...) has a by-construction
    // high LCOM4: each interface-mandated one-liner that operates on a parameter rather than instance state
    // is its own union-find component. The low-cohesion diagnosis uses this to down-rate that adapter shape.
    // Error-type interfaces (unresolved framework contracts under the reference-free
    // compilation) are intentionally counted - the adapter shape is exactly "implements many external
    // interfaces". Defaults to 0 so existing positional constructions stay valid.
    int InterfaceCount = 0,
    // Appended (JSON-stable): 1-based line of the type's (deterministically-picked) declaration, so a
    // type-level diagnosis can carry a `file:line` locus like the method rows do. Chosen alongside File
    // in RepositoryAnalyzer (min-ordinal path for partial types). Defaults to 0 for positional
    // constructions in tests that do not model a source location.
    int StartLine = 0);

public sealed record NamespaceMetric(
    string Name,
    int TypeCount,
    int AbstractCount,
    double Abstractness,
    int AfferentCoupling,
    int EfferentCoupling,
    double Instability,
    double DistanceFromMainSequence,
    // Appended (JSON-stable): true when every type in the namespace is a data holder (enum / method-less
    // POCO / options|config|dto|validator-suffixed) rather than a logic type. An options/DTO bag is
    // *supposed* to be concrete and depended on, so it is exempt from the zone-of-pain diagnosis.
    bool ConcreteDataOnly = false);

public sealed record RepoSummary(
    int Files,
    int Types,
    int Methods,
    int TotalSloc,
    double AverageCyclomatic,
    double AverageCognitive,
    double AverageMaintainabilityIndex,
    int MaxCyclomatic,
    int MaxCognitive);

/// <summary>
/// Pre-sorted "worst offender" method tables for the console report. The full per-method list is
/// never materialized in memory - it is streamed straight to JSON output as it is computed - so the
/// console path keeps only these bounded top-N slices.
/// </summary>
public sealed record OffenderTables(
    IReadOnlyList<MethodMetric> ByCyclomatic,
    IReadOnlyList<MethodMetric> ByCognitive,
    IReadOnlyList<MethodMetric> ByLowestMaintainability);

/// <summary>Five-level severity used for both per-metric bands and named diagnoses.</summary>
public enum Severity { None, Low, Medium, High, Critical }

/// <summary>
/// A named, interpreted finding produced by combining metrics (e.g. "god class" = high in-repo
/// coupling + low cohesion). This is the tool's *conclusion*, distinct from the raw numbers.
/// </summary>
public sealed record Diagnosis(
    string Kind,
    string Title,
    Severity Severity,
    string Subject,
    string Location,
    string Detail);

/// <summary>Run metadata: lets a JSON consumer interpret the document (mode, options, file counts).</summary>
public sealed record Meta(
    string Tool,
    string ToolVersion,
    int SchemaVersion,
    string Path,
    bool SemanticEnabled,
    int MaxDegree,
    int FilesDiscovered,
    int FilesAnalyzed,
    int DuplicatesSkipped,
    int ReadFailures,
    int GateBreaches,
    // Appended (JSON-stable): method-level diagnoses left out because the analyzer keeps only the worst
    // max(50, --top) methods as diagnosis candidates. Non-zero means `findings` and the per-severity
    // counts are a floor for method-level problems, not the total.
    int MethodDiagnosesOmitted = 0);

/// <summary>
/// What the analyzer returns for in-memory consumption (the console report). It holds bounded data
/// only: meta, the summary, the top-N method tables, the per-type / per-namespace records (O(types)),
/// and the interpreted diagnoses. The exhaustive per-method records go out through the JSON sink.
/// </summary>
public sealed record AnalysisReport(
    Meta Meta,
    RepoSummary Summary,
    OffenderTables Offenders,
    IReadOnlyList<TypeMetric> Types,
    IReadOnlyList<NamespaceMetric> Namespaces,
    IReadOnlyList<Diagnosis> Diagnoses,
    // Stderr-only notices from applying .dependably exceptions (suppressed-count, unused, expired).
    // Not part of the JSON envelope (JsonResultStream serializes named fields only), so it never
    // leaks into --format json output.
    IReadOnlyList<string>? ExceptionNotices = null);
