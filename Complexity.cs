using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeMetrics;

/// <summary>The body-level syntactic complexity numbers, computed together in one walk.</summary>
public readonly record struct BodyMetrics(int Cyclomatic, int Cognitive, double HalsteadVolume, int MaxNesting);

public static class Complexity
{
    /// <summary>
    /// Computes cyclomatic, cognitive, and Halstead volume for a method/ctor/local-function body
    /// in a single traversal of the syntax nodes (plus one token pass for Halstead). The cyclomatic
    /// count and the cognitive "logical sequence" increments share one node walk; the nesting-aware
    /// cognitive structure uses <see cref="CognitiveWalker"/>. Values are identical to calling the
    /// individual <see cref="Cyclomatic"/> / <see cref="Cognitive"/> / <see cref="Halstead.Volume"/>.
    /// </summary>
    public static BodyMetrics Compute(SyntaxNode? body)
    {
        if (body is null) return new BodyMetrics(1, 0, 0, 0);

        int cyclomatic = 1;
        int logicalSequences = 0;

        foreach (var node in body.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case IfStatementSyntax:
                case WhileStatementSyntax:
                case ForStatementSyntax:
                case ForEachStatementSyntax:
                case ForEachVariableStatementSyntax:
                case DoStatementSyntax:
                case CatchClauseSyntax:
                case ConditionalExpressionSyntax:
                case CaseSwitchLabelSyntax:
                case CasePatternSwitchLabelSyntax:
                case SwitchExpressionArmSyntax:
                    cyclomatic++;
                    break;
                case BinaryExpressionSyntax b
                    when b.IsKind(SyntaxKind.LogicalAndExpression)
                      || b.IsKind(SyntaxKind.LogicalOrExpression):
                    cyclomatic++;
                    // Cognitive: one increment per run of same-kind && / || operators.
                    if (b.Parent is not BinaryExpressionSyntax p || p.Kind() != b.Kind())
                        logicalSequences++;
                    break;
            }
        }

        var walker = new CognitiveWalker();
        walker.WalkChildren(body, 0);
        int cognitive = walker.Complexity + logicalSequences;

        return new BodyMetrics(cyclomatic, cognitive, Halstead.Volume(body), walker.MaxNesting);
    }

    public static int Cyclomatic(SyntaxNode? body) => Compute(body).Cyclomatic;

    public static int Cognitive(SyntaxNode? body) => Compute(body).Cognitive;

    private sealed class CognitiveWalker
    {
        public int Complexity;
        public int MaxNesting;

        public void WalkChildren(SyntaxNode node, int nesting)
        {
            if (nesting > MaxNesting) MaxNesting = nesting;
            foreach (var child in node.ChildNodes())
                Walk(child, nesting);
        }

        private void Walk(SyntaxNode node, int nesting)
        {
            switch (node)
            {
                case IfStatementSyntax ifs:
                    ProcessIf(ifs, nesting, false);
                    return;
                case ForStatementSyntax f:
                    Complexity += 1 + nesting;
                    WalkChildren(f.Statement, nesting + 1);
                    return;
                case ForEachStatementSyntax fe:
                    Complexity += 1 + nesting;
                    WalkChildren(fe.Statement, nesting + 1);
                    return;
                case ForEachVariableStatementSyntax fev:
                    Complexity += 1 + nesting;
                    WalkChildren(fev.Statement, nesting + 1);
                    return;
                case WhileStatementSyntax w:
                    Complexity += 1 + nesting;
                    WalkChildren(w.Statement, nesting + 1);
                    return;
                case DoStatementSyntax d:
                    Complexity += 1 + nesting;
                    WalkChildren(d.Statement, nesting + 1);
                    return;
                case SwitchStatementSyntax sw:
                    Complexity += 1 + nesting;
                    foreach (var section in sw.Sections)
                        foreach (var stmt in section.Statements)
                            Walk(stmt, nesting + 1);
                    return;
                case SwitchExpressionSyntax swe:
                    Complexity += 1 + nesting;
                    foreach (var arm in swe.Arms)
                        WalkChildren(arm.Expression, nesting + 1);
                    return;
                case CatchClauseSyntax cc:
                    Complexity += 1 + nesting;
                    if (cc.Block is not null) WalkChildren(cc.Block, nesting + 1);
                    return;
                case ConditionalExpressionSyntax cond:
                    Complexity += 1 + nesting;
                    WalkChildren(cond.WhenTrue, nesting + 1);
                    WalkChildren(cond.WhenFalse, nesting + 1);
                    return;
                case GotoStatementSyntax:
                    Complexity += 1;
                    return;
                case SimpleLambdaExpressionSyntax:
                case ParenthesizedLambdaExpressionSyntax:
                case AnonymousMethodExpressionSyntax:
                case LocalFunctionStatementSyntax:
                    WalkChildren(node, nesting + 1);
                    return;
                default:
                    WalkChildren(node, nesting);
                    return;
            }
        }

        private void ProcessIf(IfStatementSyntax ifs, int nesting, bool isElseIf)
        {
            Complexity += isElseIf ? 1 : 1 + nesting;
            WalkChildren(ifs.Statement, nesting + 1);

            if (ifs.Else is null) return;

            if (ifs.Else.Statement is IfStatementSyntax nested)
            {
                ProcessIf(nested, nesting, true);
            }
            else
            {
                Complexity += 1;
                WalkChildren(ifs.Else.Statement, nesting + 1);
            }
        }
    }
}
