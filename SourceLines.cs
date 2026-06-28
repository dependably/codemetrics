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

    // Coefficients of the original (Welker/SEI) Maintainability Index formula,
    // then linearly rescaled from its open-ended range onto a 0..100 percentage
    // (the Visual Studio convention). These are fixed definitional constants.
    private const double MiIntercept = 171.0;
    private const double MiVolumeWeight = 5.2;
    private const double MiCyclomaticWeight = 0.23;
    private const double MiLocWeight = 16.2;
    private const double MiPercentScale = 100.0;
    private const double MinVolume = 1.0;
    private const double MinNormalized = 0.0;

    public static double MaintainabilityIndex(double halsteadVolume, int cyclomatic, int sloc)
    {
        double volume = Math.Max(MinVolume, halsteadVolume);
        int loc = Math.Max(1, sloc);

        double raw = MiIntercept
            - MiVolumeWeight * Math.Log(volume)
            - MiCyclomaticWeight * cyclomatic
            - MiLocWeight * Math.Log(loc);

        double normalized = Math.Max(MinNormalized, raw * MiPercentScale / MiIntercept);
        return Math.Round(Math.Min(MiPercentScale, normalized), 1);
    }
}
