namespace CodeMetrics;

// S109 (magic numbers): the literals here are fixed table column widths / padding for console layout
// presentation constants, not domain logic (ARCHITECTURE.md: "Reporters.cs is presentation-only").
#pragma warning disable S109

public static class ConsoleReporter
{
    public static void Write(AnalysisReport result, int top)
    {
        var s = result.Summary;
        var meta = result.Meta;

        Line('=');
        Console.WriteLine("REPOSITORY SUMMARY");
        Line('=');
        var fileLine = $"  files                  {meta.FilesAnalyzed} analyzed";
        if (meta.DuplicatesSkipped > 0) fileLine += $", {meta.DuplicatesSkipped} duplicates skipped";
        if (meta.ReadFailures > 0) fileLine += $", {meta.ReadFailures} unreadable";
        if (meta.FilesDiscovered != meta.FilesAnalyzed) fileLine += $"  (of {meta.FilesDiscovered} discovered)";
        Console.WriteLine(fileLine);
        if (!meta.SemanticEnabled)
            Console.WriteLine("  mode                   syntactic only (--no-semantic; type/namespace metrics skipped)");
        Console.WriteLine($"  types                  {s.Types}");
        Console.WriteLine($"  methods                {s.Methods}");
        Console.WriteLine($"  source lines           {s.TotalSloc}");
        Console.WriteLine($"  avg cyclomatic         {s.AverageCyclomatic}");
        Console.WriteLine($"  avg cognitive          {s.AverageCognitive}");
        Console.WriteLine($"  avg maintainability    {s.AverageMaintainabilityIndex}");
        Console.WriteLine($"  max cyclomatic         {s.MaxCyclomatic}");
        Console.WriteLine($"  max cognitive          {s.MaxCognitive}");
        Console.WriteLine();

        DiagnosesSection(result.Diagnoses);

        // Offender method tables are bounded to top-N upstream (in OffenderTables); the category total
        // is every method in the repo (s.Methods). Pass both so the table can flag hidden truncation.
        MethodTable(
            "METHODS BY CYCLOMATIC COMPLEXITY",
            result.Offenders.ByCyclomatic, s.Methods, top,
            m => m.Cyclomatic.ToString(),
            m => Diagnostics.Cyclomatic(m.Cyclomatic));

        MethodTable(
            "METHODS BY COGNITIVE COMPLEXITY",
            result.Offenders.ByCognitive, s.Methods, top,
            m => m.Cognitive.ToString(),
            m => Diagnostics.Cognitive(m.Cognitive));

        MethodTable(
            "METHODS BY LOWEST MAINTAINABILITY INDEX",
            result.Offenders.ByLowestMaintainability, s.Methods, top,
            m => m.MaintainabilityIndex.ToString("0.0"),
            m => Diagnostics.Maintainability(m.MaintainabilityIndex));

        Table(
            "TYPES BY CLASS COUPLING  (in-repo / total)",
            result.Types.OrderByDescending(t => t.InRepoCoupling).ThenByDescending(t => t.ClassCoupling)
                .ThenBy(t => t.Namespace, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal), top,
            t => ($"{t.InRepoCoupling}/{t.ClassCoupling}", t.Name, t.Namespace));

        Table(
            "TYPES BY LACK OF COHESION (LCOM4)",
            result.Types.Where(t => t.Lcom4 > 1).OrderByDescending(t => t.Lcom4)
                .ThenBy(t => t.Namespace, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal), top,
            t => (t.Lcom4.ToString(), t.Name, t.Namespace));

        Table(
            "TYPES BY DEPTH OF INHERITANCE",
            result.Types.OrderByDescending(t => t.DepthOfInheritance)
                .ThenBy(t => t.Namespace, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal), top,
            t => (t.DepthOfInheritance.ToString(), t.Name, t.Namespace));

        NamespaceTable(result.Namespaces, top);
    }

    private static void DiagnosesSection(IReadOnlyList<Diagnosis> diagnoses)
    {
        Line('=');
        Console.WriteLine("DIAGNOSES  (interpreted findings; severity-ranked)");
        Line('=');
        if (diagnoses.Count == 0)
        {
            Console.WriteLine("  none");
            Console.WriteLine();
            return;
        }

        int subjW = Math.Min(40, diagnoses.Max(d => d.Subject.Length));
        int titleW = diagnoses.Max(d => d.Title.Length);
        int locW = Math.Min(30, diagnoses.Max(d => d.Location.Length));
        foreach (var d in diagnoses)
            Console.WriteLine(
                $"  {Diagnostics.Mark(d.Severity)}  {Clip(d.Title, titleW).PadRight(titleW)}  " +
                $"{Clip(d.Subject, subjW).PadRight(subjW)}  {Clip(d.Location, locW).PadRight(locW)}  {d.Detail}");
        Console.WriteLine();
    }

    private static void MethodTable(
        string title, IReadOnlyList<MethodMetric> rows, int total, int top,
        Func<MethodMetric, string> value, Func<MethodMetric, Severity> severity)
    {
        Line('=');
        Console.WriteLine(title);
        Line('=');
        if (rows.Count == 0)
        {
            Console.WriteLine("  none");
            Console.WriteLine();
            return;
        }

        int w = rows.Max(m => value(m).Length);
        int nameW = Math.Min(48, rows.Max(m => $"{m.Type}.{m.Name}".Length));
        foreach (var m in rows)
            Console.WriteLine(
                $"  {Diagnostics.Mark(severity(m))} {value(m).PadLeft(w)}  " +
                $"{Clip($"{m.Type}.{m.Name}", nameW).PadRight(nameW)}  {Where(m.File, m.StartLine)}");
        TruncationFooter(rows.Count, total, top);
        Console.WriteLine();
    }

    private static void Table<T>(string title, IEnumerable<T> rows, int top, Func<T, (string, string, string)> select)
    {
        // Materialize the full (untruncated) sequence so we can both cap it and report what was hidden.
        var all = rows.Select(select).ToList();
        var data = all.Take(top).ToList();
        Line('=');
        Console.WriteLine(title);
        Line('=');
        if (data.Count == 0)
        {
            Console.WriteLine("  none");
            Console.WriteLine();
            return;
        }

        int w = data.Max(r => r.Item1.Length);
        int nameW = Math.Min(48, data.Max(r => r.Item2.Length));
        foreach (var (value, name, where) in data)
            Console.WriteLine($"  {value.PadLeft(w)}  {Clip(name, nameW).PadRight(nameW)}  {where}");
        TruncationFooter(data.Count, all.Count, top);
        Console.WriteLine();
    }

    /// <summary>
    /// Emits a visible "... showing top N of M (use --top N)" line whenever a table displays fewer rows
    /// than its category total - so truncation is never silent (the SUMMARY counts the full population).
    /// </summary>
    private static void TruncationFooter(int shown, int total, int top)
    {
        if (shown < total)
            Console.WriteLine($"  ... showing top {top} of {total} (use --top N)");
    }

    private static void NamespaceTable(IReadOnlyList<NamespaceMetric> namespaces, int top)
    {
        Line('=');
        Console.WriteLine("NAMESPACES  (A abstractness, I instability, D distance from main sequence)");
        Line('=');
        if (namespaces.Count == 0)
        {
            Console.WriteLine("  none");
            Console.WriteLine();
            return;
        }

        // Honor --top like every other table: cap the rows and surface a truncation footer so a large
        // monorepo doesn't dump hundreds of namespace rows regardless of --top.
        var shown = namespaces
            .OrderByDescending(n => n.DistanceFromMainSequence)
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .Take(top)
            .ToList();
        Console.WriteLine($"  {"Ca",4} {"Ce",4} {"I",5} {"A",5} {"D",5}  namespace");
        foreach (var n in shown)
            Console.WriteLine(
                $"  {n.AfferentCoupling,4} {n.EfferentCoupling,4} " +
                $"{n.Instability,5:0.00} {n.Abstractness,5:0.00} {n.DistanceFromMainSequence,5:0.00}  {n.Name}");
        TruncationFooter(shown.Count, namespaces.Count, top);
        Console.WriteLine();
    }

    private static string Where(string file, int line) => $"{Path.GetFileName(file)}:{line}";

    private static string Clip(string value, int width)
        => value.Length <= width ? value : string.Concat(value.AsSpan(0, width - 1), "~");

    private static void Line(char c) => Console.WriteLine(new string(c, 64));
}
