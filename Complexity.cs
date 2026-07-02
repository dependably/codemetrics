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
                    cyclomatic++;
                    break;
                // A switch-expression arm is a decision point, but the bare discard arm
                // (`_ => ...`, no `when`) is the fall-through equivalent of a switch statement's
                // `default:` label — which is deliberately not counted — so skip it for parity.
                case SwitchExpressionArmSyntax arm
                    when arm.Pattern is not DiscardPatternSyntax || arm.WhenClause is not null:
                    cyclomatic++;
                    break;
                // NOTE: `??` / `??=` (CoalesceExpression / CoalesceAssignmentExpression) and `?.`
                // (ConditionalAccessExpression) are intentionally NOT counted toward cyclomatic
                // complexity. McCabe cyclomatic counts control-flow decision points; these are
                // null-guard *expression* operators, and the reference implementations we cross-check
                // against (Visual Studio, per CLAUDE.md) exclude them too. See the golden in
                // ComplexityTests that pins this exclusion.
                case BinaryExpressionSyntax b
                    when b.IsKind(SyntaxKind.LogicalAndExpression)
                      || b.IsKind(SyntaxKind.LogicalOrExpression):
                    cyclomatic++;
                    // Cognitive: one increment per run of same-kind && / || operators.
                    // SonarSource parity: unwrap parenthesized continuations before the same-kind
                    // check, so `a && (b && c)` is one run (not two) — the inner `&&`'s syntactic
                    // parent is a ParenthesizedExpression, but semantically it continues the run.
                    var logicalParent = b.Parent;
                    while (logicalParent is ParenthesizedExpressionSyntax paren)
                        logicalParent = paren.Parent;
                    if (logicalParent is not BinaryExpressionSyntax p || p.Kind() != b.Kind())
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

    // Embedded statement/expression bodies are dispatched with Walk (not WalkChildren) so a body
    // that IS itself a control-flow construct — a nested switch-expression, a chained ternary, a
    // brace-free `while (a) if (b) {}` — is scored. Walk falls through to `default: WalkChildren`
    // for ordinary blocks, so braced code is unchanged. Each construct's condition/header is walked
    // too (at the construct's own, un-incremented nesting level) via WalkHeader, so control flow
    // hiding inside a condition (a ternary/lambda in an `if`/loop/`catch when` test) is not invisible.
    //
    // BY DESIGN: recursion carries no cognitive increment here. SonarSource's model adds +1 per
    // method in a recursion cycle, but that needs cross-method call-graph analysis (the semantic
    // tier); this walker is per-body and purely syntactic (the reference-free design in CLAUDE.md),
    // so recursive methods score slightly below SonarQube. Documented, not implemented.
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

        // A control-flow construct's condition/header is evaluated at the construct's own level,
        // so it is walked at the current (un-incremented) nesting — but it IS walked, so nested
        // control flow inside it still scores.
        private void WalkHeader(SyntaxNode? header, int nesting)
        {
            if (header is not null) Walk(header, nesting);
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
                    WalkHeader(f.Condition, nesting);
                    Walk(f.Statement, nesting + 1);
                    return;
                case ForEachStatementSyntax fe:
                    Complexity += 1 + nesting;
                    WalkHeader(fe.Expression, nesting);
                    Walk(fe.Statement, nesting + 1);
                    return;
                case ForEachVariableStatementSyntax fev:
                    Complexity += 1 + nesting;
                    WalkHeader(fev.Expression, nesting);
                    Walk(fev.Statement, nesting + 1);
                    return;
                case WhileStatementSyntax w:
                    Complexity += 1 + nesting;
                    WalkHeader(w.Condition, nesting);
                    Walk(w.Statement, nesting + 1);
                    return;
                case DoStatementSyntax d:
                    Complexity += 1 + nesting;
                    WalkHeader(d.Condition, nesting);
                    Walk(d.Statement, nesting + 1);
                    return;
                case SwitchStatementSyntax sw:
                    Complexity += 1 + nesting;
                    WalkHeader(sw.Expression, nesting);
                    foreach (var section in sw.Sections)
                        foreach (var stmt in section.Statements)
                            Walk(stmt, nesting + 1);
                    return;
                case SwitchExpressionSyntax swe:
                    Complexity += 1 + nesting;
                    WalkHeader(swe.GoverningExpression, nesting);
                    foreach (var arm in swe.Arms)
                    {
                        WalkHeader(arm.WhenClause?.Condition, nesting);
                        Walk(arm.Expression, nesting + 1);
                    }
                    return;
                case CatchClauseSyntax cc:
                    Complexity += 1 + nesting;
                    WalkHeader(cc.Filter?.FilterExpression, nesting);
                    if (cc.Block is not null) Walk(cc.Block, nesting + 1);
                    return;
                case ConditionalExpressionSyntax cond:
                    Complexity += 1 + nesting;
                    WalkHeader(cond.Condition, nesting);
                    Walk(cond.WhenTrue, nesting + 1);
                    Walk(cond.WhenFalse, nesting + 1);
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
            WalkHeader(ifs.Condition, nesting);
            Walk(ifs.Statement, nesting + 1);

            if (ifs.Else is null) return;

            if (ifs.Else.Statement is IfStatementSyntax nested)
            {
                ProcessIf(nested, nesting, true);
            }
            else
            {
                Complexity += 1;
                Walk(ifs.Else.Statement, nesting + 1);
            }
        }
    }
}
