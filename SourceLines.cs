using Microsoft.CodeAnalysis;

namespace CodeMetrics;

public static class SourceLines
{
    public static int Sloc(SyntaxNode node)
    {
        var text = node.SyntaxTree.GetText();
        var span = node.GetLocation().GetLineSpan();
        int start = span.StartLinePosition.Line;
        int end = span.EndLinePosition.Line;

        int count = 0;
        for (int i = start; i <= end && i < text.Lines.Count; i++)
        {
            var line = text.ToString(text.Lines[i].Span).Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("//")) continue;
            if (line == "{" || line == "}") continue;
            count++;
        }
        return count == 0 ? 1 : count;
    }

    public static double MaintainabilityIndex(double halsteadVolume, int cyclomatic, int sloc)
    {
        double volume = Math.Max(1.0, halsteadVolume);
        int loc = Math.Max(1, sloc);

        double raw = 171.0
            - 5.2 * Math.Log(volume)
            - 0.23 * cyclomatic
            - 16.2 * Math.Log(loc);

        double normalized = Math.Max(0.0, raw * 100.0 / 171.0);
        return Math.Round(Math.Min(100.0, normalized), 1);
    }
}
