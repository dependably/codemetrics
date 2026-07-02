using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CodeMetrics;

public static class Halstead
{
    public static double Volume(SyntaxNode? body)
    {
        if (body is null) return 0;

        var operators = new HashSet<string>();
        var operands = new HashSet<string>();
        int totalOperators = 0;
        int totalOperands = 0;

        foreach (var token in body.DescendantTokens())
        {
            if (IsOperand(token))
            {
                // Key the distinct-operand set by kind-qualified value: token.ValueText strips
                // literal decoration, so the string "x" and the identifier x, or 1 / '1' / "1",
                // would otherwise collapse to one operand and shrink the vocabulary. RawKind keeps
                // operands of different token kinds distinct while still deduping true repeats.
                operands.Add($"{token.RawKind}:{token.ValueText}");
                totalOperands++;
            }
            else if (IsOperator(token))
            {
                operators.Add(token.Text);
                totalOperators++;
            }
        }

        int vocabulary = operators.Count + operands.Count;
        int length = totalOperators + totalOperands;
        if (vocabulary == 0 || length == 0) return 0;

        return length * Math.Log2(vocabulary);
    }

    private static bool IsOperand(SyntaxToken token) =>
        token.IsKind(SyntaxKind.IdentifierToken) ||
        token.IsKind(SyntaxKind.NumericLiteralToken) ||
        token.IsKind(SyntaxKind.StringLiteralToken) ||
        token.IsKind(SyntaxKind.CharacterLiteralToken) ||
        token.IsKind(SyntaxKind.TrueKeyword) ||
        token.IsKind(SyntaxKind.FalseKeyword) ||
        token.IsKind(SyntaxKind.NullKeyword);

    private static bool IsOperator(SyntaxToken token)
    {
        if (token.IsKind(SyntaxKind.SemicolonToken) ||
            token.IsKind(SyntaxKind.OpenBraceToken) ||
            token.IsKind(SyntaxKind.CloseBraceToken) ||
            token.IsKind(SyntaxKind.EndOfFileToken))
            return false;

        var kind = token.Kind();
        return SyntaxFacts.IsPunctuation(kind) || SyntaxFacts.IsKeywordKind(kind);
    }
}
