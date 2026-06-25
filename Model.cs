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

public sealed record AnalysisResult(
    RepoSummary Summary,
    IReadOnlyList<MethodMetric> Methods,
    IReadOnlyList<TypeMetric> Types,
    IReadOnlyList<NamespaceMetric> Namespaces);
