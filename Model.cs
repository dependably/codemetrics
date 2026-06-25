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
    double MaintainabilityIndex);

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
    double DistanceFromMainSequence);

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

/// <summary>
/// What the analyzer returns for in-memory consumption (the console report). It holds bounded data
/// only: the summary, the top-N method tables, and the per-type / per-namespace records (O(types)).
/// The exhaustive per-method records go out through the JSON sink, not this object.
/// </summary>
public sealed record AnalysisReport(
    RepoSummary Summary,
    OffenderTables Offenders,
    IReadOnlyList<TypeMetric> Types,
    IReadOnlyList<NamespaceMetric> Namespaces);
