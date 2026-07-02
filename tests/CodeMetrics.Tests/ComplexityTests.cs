using Xunit;

namespace CodeMetrics.Tests;

public class ComplexityTests
{
    [Theory]
    [InlineData("void M() { }", 1)]                                  // base
    [InlineData("void M(int x) { if (x > 0) { } }", 2)]             // one if
    [InlineData("void M(int x) { if (x > 0 && x < 9) { } }", 3)]    // if + &&
    [InlineData("void M() { for (;;) { } while (true) { } }", 3)]   // two loops
    [InlineData("int M(int x) => x > 0 ? 1 : 2;", 2)]               // ternary
    [InlineData("int M(int x) { switch (x) { case 1: return 1; case 2: return 2; default: return 0; } }", 3)] // 2 case labels (default not counted)
    // Was 4; now 3. The bare discard arm `_ => 0` is the switch-expression equivalent of a switch
    // statement's `default:` (which is not counted), so it is skipped: 1 (base) + 2 real arms = 3.
    // This makes the switch-expression and switch-statement goldens above consistent (both 3).
    [InlineData("int M(int x) => x switch { 1 => 1, 2 => 2, _ => 0 };", 3)]
    // ?? / ??= / ?. are intentionally NOT cyclomatic decision points — our deliberate decision that
    // null-guard operators are not McCabe decision points (VS's IL-based counter actually DOES treat
    // ?? as a branch, so there is no VS authority for this exclusion): still 1.
    [InlineData("int M(int? a, int? b, int c) => a ?? b ?? c;", 1)]
    [InlineData("int M(string? s) => s?.Length ?? 0;", 1)]
    public void Cyclomatic(string member, int expected)
        => Assert.Equal(expected, TestSupport.Compute(member).Cyclomatic);

    [Theory]
    [InlineData("void M() { }", 0)]
    [InlineData("void M(bool a, bool b) { if (a) { } if (b) { } }", 2)]            // two flat ifs
    [InlineData("void M(bool a, bool b) { if (a) { if (b) { } } }", 3)]           // nested: 1 + (1+1)
    [InlineData("void M(bool a, bool b) { if (a) { } else if (b) { } else { } }", 3)] // if + else-if (flat) + else
    [InlineData("void M(bool a, bool b, bool c) { if (a && b && c) { } }", 2)]    // if + one &&-run
    [InlineData("void M(bool a, bool b, bool c) { if (a && b || c) { } }", 3)]    // if + && run + || run
    [InlineData("void M(bool a) { for (;;) { if (a) { } } }", 3)]                 // for(1) + if at nesting 1 (2)
    // #1: nested switch-expression in an arm body. Outer swe: 1+0=1; inner swe at nesting 1: 1+1=2 => 3.
    // (Before the Walk-vs-WalkChildren fix the inner switch-expression was never dispatched and scored 1.)
    [InlineData("int M(int x) => x switch { 1 => x switch { 0 => 1, _ => 2 }, _ => 3 };", 3)]
    // #1: chained ternary a ? b : c ? d : e = a ? b : (c ? d : e). Outer: 1+0=1; inner (in WhenFalse)
    // at nesting 1: 1+1=2 => 3. (Before the fix the inner ternary in the arm was never scored -> 1.)
    [InlineData("int M(bool a, int b, bool c, int d, int e) => a ? b : c ? d : e;", 3)]
    // #1: control flow hiding in an `if` condition. Sonar visits the whole `if` (condition INCLUDED)
    // at nesting + 1, so the ternary in the condition is nested. if: 1+0=1; ternary in the condition
    // at nesting 1: 1+1=2 => 3. (Was 2 when the condition was mistakenly walked at the if's own
    // un-incremented nesting 0; the sonar reference scores the condition subtree at nesting + 1.)
    [InlineData("void M(bool a, bool b, bool c) { if (a ? b : c) { } }", 3)]
    // #1: chained ternary nested inside another ternary's CONDITION. Outer ternary: 1+0=1; the inner
    // ternary `a>0?1:-1` lives in the outer condition, walked at nesting 1: 1+1=2 => 3. Confirms the
    // condition subtree is scored at nesting + 1 (matches sonar's IncreaseComplexityByNestingPlusOne
    // + visit-whole-node-at-raised-nesting).
    [InlineData("int M(int a, int x, int y) => (a > 0 ? 1 : -1) > 0 ? x : y;", 3)]
    // #1: brace-free nested body. while: 1+0=1; the braceless `if` body at nesting 1: 1+1=2 => 3.
    // (Before the fix WalkChildren iterated the if's children but never dispatched the if -> 1.)
    [InlineData("void M(bool a, bool b) { while (a) if (b) { } }", 3)]
    // #2: control flow in a `for` incrementor. Sonar visits the whole ForStatement at nesting + 1, so
    // the ternary in the incrementor is nested. for: 1+0=1; ternary `b?1:2` in the incrementor at
    // nesting 1: 1+1=2 => 3. (Previously only f.Condition was walked, so the incrementor's ternary
    // was invisible -> 1.)
    [InlineData("void M(bool b, int i) { for (int x = 0; ; i += b ? 1 : 2) { } }", 3)]
    // #3: control flow in a switch `case ... when` guard. Sonar visits the whole switch at nesting + 1,
    // so the ternary in the `when` clause is nested. switch: 1+0=1; ternary `a?b:false` in the guard at
    // nesting 1: 1+1=2 => 3. (Previously only section.Statements were walked, so the label guard's
    // ternary was invisible -> 1.)
    [InlineData("int M(int x, bool a, bool b) { switch (x) { case 1 when a ? b : false: return 1; default: return 0; } }", 3)]
    // #19a: parenthesized same-operator run counts once. if: 1; one && run: 1 => 2.
    // (Before the paren-unwrap fix the inner `(b && c)` counted as a separate run -> 3.)
    [InlineData("void M(bool a, bool b, bool c) { if (a && (b && c)) { } }", 2)]
    // #22 item 1 (goto → 1 + nesting, matching sonar's IncreaseComplexityByNestingPlusOne).
    // Flat goto at method level: 1 + 0 = 1.
    [InlineData("void M() { goto End; End: return; }", 1)]
    // goto nested inside an `if` body. if: 1 + 0 = 1; goto at nesting 1: 1 + 1 = 2 => 3.
    // (Was 2 under the old flat `goto` +1: 1 + 1.)
    [InlineData("void M(bool a) { if (a) { goto End; } End: return; }", 3)]
    // #22 item 2 (binary-pattern runs — one increment per maximal same-kind and/or run, like &&/||).
    // `1 or 2 or 3` = (1 or 2) or 3: one or-run => +1. No if/loop, so total 1. (Was 0: patterns unscored.)
    [InlineData("bool M(int x) => x is 1 or 2 or 3;", 1)]
    // `>0 and <10`: one and-run => 1.
    [InlineData("bool M(int x) => x is > 0 and < 10;", 1)]
    // mixed `1 or 2 and 3` = 1 or (2 and 3) (and binds tighter): one or-run + one and-run => 2.
    [InlineData("bool M(int x) => x is 1 or 2 and 3;", 2)]
    // parenthesized continuation of the same kind is still one run: `1 or (2 or 3)` => 1.
    [InlineData("bool M(int x) => x is 1 or (2 or 3);", 1)]
    // #22 item 3a (anonymous methods do NOT raise nesting; lambdas do — sonar parity).
    // Lambda: body `if` scored inside the lambda's raised scope, nesting 1: 1 + 1 = 2.
    [InlineData("void M() { System.Action<bool> f = a => { if (a) { } }; }", 2)]
    // delegate{} anonymous method: sonar has no override, so no nesting raise; the `if` is scored at
    // the method's nesting 0: 1 + 0 = 1. (Was 2 when anon methods were grouped with lambdas.)
    [InlineData("void M() { System.Action<bool> f = delegate (bool a) { if (a) { } }; }", 1)]
    // #22 item 4 (walk arm.Pattern / case value so a constant-expression ternary in a pattern/label is
    // scored — sonar visits the whole arm/label at nesting + 1). switch-expr: 1 + 0 = 1; ternary in the
    // constant pattern `(true ? 1 : 2)` at nesting 1: 1 + 1 = 2 => 3. (Was 1: arm.Pattern unwalked.)
    [InlineData("int M(int x) => x switch { (true ? 1 : 2) => 10, _ => 0 };", 3)]
    // switch-statement label value ternary, same reasoning: switch 1 + ternary at nesting 1 (2) => 3.
    [InlineData("int M(int x) { switch (x) { case (true ? 1 : 2): return 1; default: return 0; } }", 3)]
    public void Cognitive(string member, int expected)
        => Assert.Equal(expected, TestSupport.Compute(member).Cognitive);

    [Theory]
    [InlineData("void M() { }", 0)]
    [InlineData("void M(bool a) { if (a) { } }", 1)]
    [InlineData("void M(bool a, bool b) { if (a) { if (b) { } } }", 2)]
    [InlineData("void M(bool a) { for (;;) { while (a) { if (a) { } } } }", 3)]
    public void MaxNesting(string member, int expected)
        => Assert.Equal(expected, TestSupport.Compute(member).MaxNesting);

    [Fact]
    public void NullBodyIsBaseline()
    {
        var bm = Complexity.Compute(null);
        Assert.Equal(1, bm.Cyclomatic);
        Assert.Equal(0, bm.Cognitive);
        Assert.Equal(0, bm.MaxNesting);
        Assert.Equal(0, bm.HalsteadVolume);
    }

    [Fact]
    public void PublicWrappersMatchCompute()
    {
        var body = TestSupport.MethodBody("void M(int x) { if (x > 0 && x < 9) { } }");
        Assert.Equal(Complexity.Compute(body).Cyclomatic, Complexity.Cyclomatic(body));
        Assert.Equal(Complexity.Compute(body).Cognitive, Complexity.Cognitive(body));
    }
}
