namespace CodeMetrics;

public static class ConsoleReporter
{
    public static void Write(AnalysisResult result, int top)
    {
        var s = result.Summary;

        Line('=');
        Console.WriteLine("REPOSITORY SUMMARY");
        Line('=');
        Console.WriteLine($"  files                  {s.Files}");
        Console.WriteLine($"  types                  {s.Types}");
        Console.WriteLine($"  methods                {s.Methods}");
        Console.WriteLine($"  source lines           {s.TotalSloc}");
        Console.WriteLine($"  avg cyclomatic         {s.AverageCyclomatic}");
        Console.WriteLine($"  avg cognitive          {s.AverageCognitive}");
        Console.WriteLine($"  avg maintainability    {s.AverageMaintainabilityIndex}");
        Console.WriteLine($"  max cyclomatic         {s.MaxCyclomatic}");
        Console.WriteLine($"  max cognitive          {s.MaxCognitive}");
        Console.WriteLine();

        Table(
            "METHODS BY CYCLOMATIC COMPLEXITY",
            result.Methods.OrderByDescending(m => m.Cyclomatic).Take(top),
            m => (m.Cyclomatic.ToString(), $"{m.Type}.{m.Name}", Where(m.File, m.StartLine)));

        Table(
            "METHODS BY COGNITIVE COMPLEXITY",
            result.Methods.OrderByDescending(m => m.Cognitive).Take(top),
            m => (m.Cognitive.ToString(), $"{m.Type}.{m.Name}", Where(m.File, m.StartLine)));

        Table(
            "METHODS BY LOWEST MAINTAINABILITY INDEX",
            result.Methods.OrderBy(m => m.MaintainabilityIndex).Take(top),
            m => (m.MaintainabilityIndex.ToString("0.0"), $"{m.Type}.{m.Name}", Where(m.File, m.StartLine)));

        Table(
            "TYPES BY CLASS COUPLING",
            result.Types.OrderByDescending(t => t.ClassCoupling).Take(top),
            t => (t.ClassCoupling.ToString(), t.Name, t.Namespace));

        Table(
            "TYPES BY LACK OF COHESION (LCOM4)",
            result.Types.Where(t => t.Lcom4 > 1).OrderByDescending(t => t.Lcom4).Take(top),
            t => (t.Lcom4.ToString(), t.Name, t.Namespace));

        Table(
            "TYPES BY DEPTH OF INHERITANCE",
            result.Types.OrderByDescending(t => t.DepthOfInheritance).Take(top),
            t => (t.DepthOfInheritance.ToString(), t.Name, t.Namespace));

        NamespaceTable(result.Namespaces);
    }

    private static void Table<T>(string title, IEnumerable<T> rows, Func<T, (string, string, string)> select)
    {
        var data = rows.Select(select).ToList();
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
        Console.WriteLine();
    }

    private static void NamespaceTable(IReadOnlyList<NamespaceMetric> namespaces)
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

        Console.WriteLine($"  {"Ca",4} {"Ce",4} {"I",5} {"A",5} {"D",5}  namespace");
        foreach (var n in namespaces.OrderByDescending(n => n.DistanceFromMainSequence))
            Console.WriteLine(
                $"  {n.AfferentCoupling,4} {n.EfferentCoupling,4} " +
                $"{n.Instability,5:0.00} {n.Abstractness,5:0.00} {n.DistanceFromMainSequence,5:0.00}  {n.Name}");
        Console.WriteLine();
    }

    private static string Where(string file, int line) => $"{Path.GetFileName(file)}:{line}";

    private static string Clip(string value, int width)
        => value.Length <= width ? value : value.Substring(0, width - 1) + "~";

    private static void Line(char c) => Console.WriteLine(new string(c, 64));
}
