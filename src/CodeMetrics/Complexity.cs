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
                // complexity. This is our deliberate decision: McCabe cyclomatic counts control-flow
                // decision points, and these are null-guard *expression* operators, not decision points.
                // (An IL-based counter such as Visual Studio's does treat `??` as a branch; we don't —
                // there is no VS authority for excluding it.) See the golden in ComplexityTests that
                // pins this exclusion.
                case BinaryExpressionSyntax b
                    when b.IsKind(SyntaxKind.LogicalAndExpression)
                      || b.IsKind(SyntaxKind.LogicalOrExpression):
                    cyclomatic++;
                    // Cognitive: one increment per run of same-kind && / || operators (see StartsLogicalRun).
                    if (StartsLogicalRun(b)) logicalSequences++;
                    break;
                // #22: cognitive — one increment per run of same-kind `and`/`or` pattern combinators,
                // mirroring the `&&`/`||` run logic above (see StartsPatternRun). These are pattern
                // combinators, not cyclomatic decision points, so they add to cognitive only (no
                // cyclomatic++).
                case BinaryPatternSyntax bp
                    when bp.IsKind(SyntaxKind.AndPattern)
                      || bp.IsKind(SyntaxKind.OrPattern):
                    if (StartsPatternRun(bp)) logicalSequences++;
                    break;
            }
        }

        var walker = new CognitiveWalker();
        walker.WalkChildren(body, 0);
        int cognitive = walker.Complexity + logicalSequences;

        return new BodyMetrics(cyclomatic, cognitive, Halstead.Volume(body), walker.MaxNesting);
    }

    // True when this && / || operator begins a fresh run of same-kind operators, so it scores one
    // cognitive increment for the run. SonarSource parity: parenthesized continuations are unwrapped
    // before the same-kind check, so a parenthesised same-operator continuation stays one run (not two)
    // — the inner operator's syntactic parent is a ParenthesizedExpression, but it continues the run.
    private static bool StartsLogicalRun(BinaryExpressionSyntax b)
    {
        var parent = b.Parent;
        while (parent is ParenthesizedExpressionSyntax paren)
            parent = paren.Parent;
        return parent is not BinaryExpressionSyntax p || p.Kind() != b.Kind();
    }

    // #22: True when this `and`/`or` pattern combinator begins a fresh run of same-kind combinators,
    // mirroring StartsLogicalRun and sonar-dotnet's BinaryPatternSyntax handling (IncreaseComplexityByOne
    // once per maximal run). A run such as `x is 1 or 2 or 3` scores +1; a mixed `x is 1 or 2 and 3`
    // scores 2. Parenthesized-pattern continuations are unwrapped before the same-kind parent check so a
    // parenthesised same-combinator continuation stays one run.
    private static bool StartsPatternRun(BinaryPatternSyntax bp)
    {
        var parent = bp.Parent;
        while (parent is ParenthesizedPatternSyntax pp)
            parent = pp.Parent;
        return parent is not BinaryPatternSyntax pbp || pbp.Kind() != bp.Kind();
    }

    public static int Cyclomatic(SyntaxNode? body) => Compute(body).Cyclomatic;

    public static int Cognitive(SyntaxNode? body) => Compute(body).Cognitive;

    // Embedded statement/expression bodies are dispatched with Walk (not WalkChildren) so a body
    // that IS itself a control-flow construct — a nested switch-expression, a chained ternary, a
    // brace-free `while (a) if (b) {}` — is scored. Walk falls through to `default: WalkChildren`
    // for ordinary blocks, so braced code is unchanged. Matching SonarSource, each construct's
    // condition/header is walked as part of the nested scope (at nesting + 1, the same level as the
    // body): sonar-dotnet does IncreaseComplexityByNestingPlusOne and then visits the whole construct
    // subtree — condition INCLUDED — at the raised nesting. So control flow hiding inside a condition
    // (a ternary/lambda in an `if`/loop/`catch when`/`case ... when`/switch test) is both scored and
    // nested exactly like the body.
    //
    // BY DESIGN (a scope choice, not a technical impossibility): recursion carries no cognitive
    // increment here. SonarSource's model adds +1 per method in a recursion cycle, and it detects that
    // PURELY SYNTACTICALLY — a direct self-invocation, matched by identifier name and argument count,
    // needs no call graph or semantic model. We simply choose not to detect direct self-calls, so
    // recursive methods score one below SonarQube. Documented, deliberately not implemented.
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

        // Walks a control-flow construct's condition/header. Callers pass the raised (nesting + 1)
        // level so the header is scored inside the construct's nested scope — matching sonar-dotnet,
        // which visits the whole construct (condition INCLUDED) at nesting + 1. Control flow hiding
        // in a condition is thus both scored and nested exactly like the body.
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
                    WalkFor(f, nesting);
                    return;
                case ForEachStatementSyntax fe:
                    Complexity += 1 + nesting;
                    WalkHeader(fe.Expression, nesting + 1);
                    Walk(fe.Statement, nesting + 1);
                    return;
                case ForEachVariableStatementSyntax fev:
                    Complexity += 1 + nesting;
                    WalkHeader(fev.Expression, nesting + 1);
                    Walk(fev.Statement, nesting + 1);
                    return;
                case WhileStatementSyntax w:
                    Complexity += 1 + nesting;
                    WalkHeader(w.Condition, nesting + 1);
                    Walk(w.Statement, nesting + 1);
                    return;
                case DoStatementSyntax d:
                    Complexity += 1 + nesting;
                    WalkHeader(d.Condition, nesting + 1);
                    Walk(d.Statement, nesting + 1);
                    return;
                case SwitchStatementSyntax sw:
                    WalkSwitchStatement(sw, nesting);
                    return;
                case SwitchExpressionSyntax swe:
                    WalkSwitchExpression(swe, nesting);
                    return;
                case CatchClauseSyntax cc:
                    Complexity += 1 + nesting;
                    WalkHeader(cc.Filter?.FilterExpression, nesting + 1);
                    if (cc.Block is not null) Walk(cc.Block, nesting + 1);
                    return;
                case ConditionalExpressionSyntax cond:
                    Complexity += 1 + nesting;
                    WalkHeader(cond.Condition, nesting + 1);
                    Walk(cond.WhenTrue, nesting + 1);
                    Walk(cond.WhenFalse, nesting + 1);
                    return;
                case GotoStatementSyntax:
                    // #22: match sonar-dotnet (VisitGotoStatement → IncreaseComplexityByNestingPlusOne).
                    // A goto in a nested scope costs 1 + nesting, like every other structural jump
                    // (was a flat +1). We don't walk the goto's children (sonar's base.Visit would):
                    // a goto's only sub-expression is a `goto case <const>` value, and control flow
                    // there is the same pathological constant-ternary edge covered for patterns/labels.
                    Complexity += 1 + nesting;
                    return;
                case SimpleLambdaExpressionSyntax:
                case ParenthesizedLambdaExpressionSyntax:
                    // #22: sonar-dotnet raises nesting only for simple/parenthesized lambdas
                    // (VisitSimpleLambdaExpression / VisitParenthesizedLambdaExpression → VisitWithNesting).
                    WalkChildren(node, nesting + 1);
                    return;
                case AnonymousMethodExpressionSyntax:
                    // #22: sonar-dotnet has NO override for `delegate { }` anonymous methods, so
                    // (unlike lambdas) they do NOT raise nesting — the body is scored at the current
                    // level. Previously grouped with lambdas here, which over-nested delegate bodies.
                    WalkChildren(node, nesting);
                    return;
                case LocalFunctionStatementSyntax:
                    // #22 DOCUMENTED DIVERGENCE (static local functions): sonar-dotnet excludes a
                    // `static` local function from the ENCLOSING method's cognitive score
                    // (VisitLocalFunction(visitStaticLocalFunctions: false) skips its subtree), counting
                    // it only when the local function is measured as its own member. We include it.
                    // Matching sonar would mean excluding a static local function from COGNITIVE only,
                    // while the flat cyclomatic pass — which shares its traversal with the flat
                    // `&&`/`||`/pattern run pass that feeds this cognitive number — must keep counting
                    // it. A cognitive-only exclusion would therefore require threading "inside a static
                    // local function" ancestor state through that separate flat pass: disproportionate
                    // for a pure attribution edge. Nothing is lost — the static local function is still
                    // fully measured as its own separately-enumerated member (see CLAUDE.md), so its
                    // complexity is merely attributed to itself rather than to its parent. Non-static
                    // local functions match sonar exactly (nesting + 1).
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
            WalkHeader(ifs.Condition, nesting + 1);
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

        private void WalkFor(ForStatementSyntax f, int nesting)
        {
            Complexity += 1 + nesting;
            // The whole for-header lives inside the nested scope (sonar visits the entire
            // ForStatement at nesting + 1): declaration, initializers, condition, AND
            // incrementors — so a ternary/lambda in an incrementor is scored and nested.
            WalkHeader(f.Declaration, nesting + 1);
            foreach (var init in f.Initializers) WalkHeader(init, nesting + 1);
            WalkHeader(f.Condition, nesting + 1);
            foreach (var inc in f.Incrementors) WalkHeader(inc, nesting + 1);
            Walk(f.Statement, nesting + 1);
        }

        private void WalkSwitchStatement(SwitchStatementSyntax sw, int nesting)
        {
            Complexity += 1 + nesting;
            WalkHeader(sw.Expression, nesting + 1);
            foreach (var section in sw.Sections)
            {
                foreach (var label in section.Labels)
                    WalkSwitchLabel(label, nesting + 1);
                foreach (var stmt in section.Statements)
                    Walk(stmt, nesting + 1);
            }
        }

        // `case ... when <expr>:` guards live in the nested scope too (sonar visits the whole switch at
        // nesting + 1) — walk each label's `when` condition. #22: also walk the label's pattern / constant
        // value so control flow hiding in a constant-expression ternary (`case (true ? 1 : 2):`) is
        // scored, matching sonar's base.VisitSwitchStatement which visits the whole label subtree. A
        // normal pattern/constant holds no control flow, so this is a no-op there. The passed nesting is
        // already the raised (switch nesting + 1) level.
        private void WalkSwitchLabel(SwitchLabelSyntax label, int nesting)
        {
            switch (label)
            {
                case CasePatternSwitchLabelSyntax cpl:
                    WalkHeader(cpl.Pattern, nesting);
                    WalkHeader(cpl.WhenClause?.Condition, nesting);
                    break;
                case CaseSwitchLabelSyntax csl:
                    WalkHeader(csl.Value, nesting);
                    break;
            }
        }

        private void WalkSwitchExpression(SwitchExpressionSyntax swe, int nesting)
        {
            Complexity += 1 + nesting;
            WalkHeader(swe.GoverningExpression, nesting + 1);
            foreach (var arm in swe.Arms)
            {
                // #22: walk arm.Pattern too (sonar visits the whole arm at nesting + 1), so a
                // constant-expression ternary inside a pattern is scored. No-op for ordinary
                // patterns, which hold no control flow.
                WalkHeader(arm.Pattern, nesting + 1);
                WalkHeader(arm.WhenClause?.Condition, nesting + 1);
                Walk(arm.Expression, nesting + 1);
            }
        }
    }
}
