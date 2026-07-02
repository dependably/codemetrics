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
    double AverageMaintainabilityIndex);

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
/// never materialized in memory — it is streamed straight to JSON output as it is computed — so the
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
    int GateBreaches);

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
    IReadOnlyList<Diagnosis> Diagnoses);
