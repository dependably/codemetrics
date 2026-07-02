using System.Text;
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
        bool inBlockComment = false;
        for (int i = start; i <= end && i < text.Lines.Count; i++)
        {
            var raw = text.ToString(text.Lines[i].Span);
            // Strip line (//) and block (/* */) comments, carrying block state across lines, so
            // comment-only lines - including interior/continuation lines of a multi-line /* */ -
            // are not counted as code.
            var line = StripComments(raw, ref inBlockComment).Trim();
            if (line.Length == 0) continue;
            if (line == "{" || line == "}") continue;
            count++;
        }
        return count == 0 ? 1 : count;
    }

    // Length of a `/*`, `*/`, or `//` comment delimiter, used to step the scanner past one.
    private const int CommentDelimiterLength = 2;

    // Removes comment content from a single line given the running in-block-comment state.
    // String literals are not tracked (a `/*` inside a string is a rare edge that at worst leaves
    // the line counted, never miscounts a real comment line); SLOC is a heuristic.
    private static string StripComments(string line, ref bool inBlockComment)
    {
        var sb = new StringBuilder(line.Length);
        int i = 0;
        while (i < line.Length)
        {
            if (inBlockComment)
            {
                int close = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (close < 0) return sb.ToString();          // rest of line is comment
                inBlockComment = false;
                i = close + CommentDelimiterLength;
            }
            else if (i + 1 < line.Length && line[i] == '/' && line[i + 1] == '/')
            {
                return sb.ToString();                          // rest of line is a line comment
            }
            else if (i + 1 < line.Length && line[i] == '/' && line[i + 1] == '*')
            {
                inBlockComment = true;
                i += CommentDelimiterLength;
            }
            else
            {
                sb.Append(line[i]);
                i++;
            }
        }
        return sb.ToString();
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
