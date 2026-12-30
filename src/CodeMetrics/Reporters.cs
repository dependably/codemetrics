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
            t => ($"{t.InRepoCoupling}/{t.ClassCoupling}", t.Name, t.Namespace),
            t => Diagnostics.InRepoCoupling(t.InRepoCoupling),
            "coupling", "no class-coupling findings");

        Table(
            "TYPES BY LACK OF COHESION (LCOM4)",
            // Stateless types are left out: with no instance state to share, every method is its own
            // component and LCOM4 equals the method count by construction (a controller that only forwards
            // to a base-class helper, a static utility class). The diagnoses apply the same guard.
            result.Types.Where(t => t.Lcom4 > 1 && t.FieldCount >= 1).OrderByDescending(t => t.Lcom4)
                .ThenBy(t => t.Namespace, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal), top,
            t => (t.Lcom4.ToString(), t.Name, t.Namespace),
            t => Diagnostics.Lcom4(t.Lcom4),
            "LCOM4", "no lack-of-cohesion findings");

        Table(
            "TYPES BY DEPTH OF INHERITANCE",
            result.Types.OrderByDescending(t => t.DepthOfInheritance)
                .ThenBy(t => t.Namespace, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal), top,
            t => (t.DepthOfInheritance.ToString(), t.Name, t.Namespace),
            t => Diagnostics.Depth(t.DepthOfInheritance),
            "DIT", "no inheritance-depth findings");

        NamespaceTable(result.Namespaces, top);

        SummarySection(result.Diagnoses, s.Types, meta.GateBreaches);
    }

    /// <summary>
    /// The closing per-severity summary the README promises: diagnosis counts by band across the analyzed
    /// types, plus a note when a `--fail-on` gate was tripped. Counts come from the (severity-ranked)
    /// diagnosis list already rendered above.
    /// </summary>
    private static void SummarySection(IReadOnlyList<Diagnosis> diagnoses, int types, int gateBreaches)
    {
        Line('=');
        Console.WriteLine("SUMMARY");
        Line('=');

        int crit = diagnoses.Count(d => d.Severity == Severity.Critical);
        int high = diagnoses.Count(d => d.Severity == Severity.High);
        int med = diagnoses.Count(d => d.Severity == Severity.Medium);
        int low = diagnoses.Count(d => d.Severity == Severity.Low);

        var parts = new List<string>();
        if (crit > 0) parts.Add($"{crit} critical");
        parts.Add($"{high} high");
        parts.Add($"{med} moderate");
        parts.Add($"{low} low");

        Console.WriteLine($"  {diagnoses.Count} diagnoses ({string.Join(", ", parts)}) across {types} types");
        if (gateBreaches > 0)
            Console.WriteLine($"  {gateBreaches} finding(s) tripped the --fail-on gate");
        Console.WriteLine();
    }

    private static void DiagnosesSection(IReadOnlyList<Diagnosis> diagnoses)
    {
        Line('=');
        Console.WriteLine("DIAGNOSES  (interpreted findings; severity-ranked)");
        Line('=');
        MetricLegend();
        if (diagnoses.Count == 0)
        {
            Console.WriteLine("  none");
            Console.WriteLine();
            return;
        }

        // Full identifiers are never truncated: the subject and location are the only keys the reader has
        // to grep or jump to, so each column is sized to its widest value - padding (not the name) absorbs
        // the slack. Each row also carries a one-line remediation hint for its diagnosis kind.
        int titleW = diagnoses.Max(d => d.Title.Length);
        int subjW = diagnoses.Max(d => d.Subject.Length);
        int locW = diagnoses.Max(d => d.Location.Length);
        foreach (var d in diagnoses)
        {
            var remediation = Diagnostics.Remediation(d.Kind);
            var hint = remediation is null ? "" : $"  -> {remediation}";
            Console.WriteLine(
                $"  {Diagnostics.Mark(d.Severity)}  {d.Title.PadRight(titleW)}  " +
                $"{d.Subject.PadRight(subjW)}  {d.Location.PadRight(locW)}  {d.Detail}{hint}");
        }
        Console.WriteLine();
    }

    // Compact expansion of the metric abbreviations used throughout the report (with the band/threshold
    // that makes a value notable), so the reader does not have to hunt for the first parenthetical.
    private static void MetricLegend()
    {
        Console.WriteLine("  legend  WMC weighted methods/class (large > ~100)   LCOM4 lack of cohesion (1 = cohesive; flagged >= 8)");
        Console.WriteLine("          DIT depth of inheritance   MI maintainability index (0-100, higher better; flagged < 20)");
        Console.WriteLine("          Ca/Ce afferent/efferent coupling (incoming/outgoing deps)");
        Console.WriteLine("          A/I/D abstractness / instability / distance from main sequence (0-1; high D = zone of pain)");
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
        int nameW = rows.Max(m => $"{m.Type}.{m.Name}".Length);
        foreach (var m in rows)
            Console.WriteLine(
                $"  {Diagnostics.Mark(severity(m))} {value(m).PadLeft(w)}  " +
                $"{$"{m.Type}.{m.Name}".PadRight(nameW)}  {Where(m.File, m.StartLine)}");
        TruncationFooter(rows.Count, total, top);
        Console.WriteLine();
    }

    private static void Table<T>(
        string title, IEnumerable<T> rows, int top, Func<T, (string, string, string)> select,
        Func<T, Severity> severity, string metricAbbrev, string emptyNote)
    {
        // Materialize the full (untruncated, worst-first) sequence so we can cap it, report what was
        // hidden, and inspect the worst row for the empty-table suppression below.
        var all = rows.ToList();
        Line('=');
        Console.WriteLine(title);
        Line('=');
        if (all.Count == 0)
        {
            Console.WriteLine("  none");
            Console.WriteLine();
            return;
        }

        // Worst-offender suppression: the rows are pre-sorted worst-first, so if even the top row is
        // below the metric's flag threshold (severity None) the whole table is noise (e.g. a DIT top-10
        // where every row ties at 2). Replace it with a single max line rather than a full table.
        if (severity(all[0]) == Severity.None)
        {
            Console.WriteLine($"  max {metricAbbrev} {select(all[0]).Item1} — {emptyNote}");
            Console.WriteLine();
            return;
        }

        var data = all.Take(top).ToList();
        int w = data.Max(r => select(r).Item1.Length);
        int nameW = data.Max(r => select(r).Item2.Length);
        foreach (var r in data)
        {
            var (value, name, where) = select(r);
            Console.WriteLine($"  {Diagnostics.Mark(severity(r))} {value.PadLeft(w)}  {name.PadRight(nameW)}  {where}");
        }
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

    private static void Line(char c) => Console.WriteLine(new string(c, 64));
}
