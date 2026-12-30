using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeMetrics;

// S109 (magic numbers): the residual literals here are rounding precision (Math.Round(x, 2)), the
// diagnoses candidate-pool floor (Math.Max(50, top)) and similar - accepted in place rather than
// risk an edit to this dense, memory-tuned file (ARCHITECTURE.md), mirroring the existing OP004 exemption.
#pragma warning disable S109

/// <summary>
/// Analyzes a repository or a single file. The design splits two tiers that scale very differently:
//
/// Syntactic metrics (cyclomatic, cognitive, Halstead, SLOC, MI) need only a single file's syntax
/// tree. They are computed in a parallel pass and streamed straight out, so they scale to
/// effectively unbounded repositories with bounded memory.
/// Semantic metrics (coupling, inheritance depth, LCOM4, namespace numbers) need cross-file type
/// resolution, so they require one <see cref="CSharpCompilation"/> over every tree. To keep Roslyn's
/// exact precision we keep that compilation, but we never pin <see cref="SemanticModel"/>s: each
/// tree's model is used to extract compact string/symbol facts and then released, so memory is
/// dominated by the parsed trees alone rather than by every model's bound-node cache.
//
/// <c>--no-semantic</c> skips the compilation entirely and runs only the syntactic tier - constant
/// memory, no trees-resident ceiling - for repositories too large for the semantic pass.
/// </summary>
public static class RepositoryAnalyzer
{
    /// <summary>
    /// Streams every <see cref="MethodMetric"/> as it is produced (used by the JSON writer). May be
    /// invoked concurrently from worker threads, so an implementation must be thread-safe.
    /// </summary>
    private const int SchemaVersion = 1;

    /// <summary>
    /// File-count above which the semantic tier is expensive enough that <c>--no-semantic</c> is worth
    /// suggesting. The semantic pass keeps one compilation over every tree resident (heavy on huge
    /// repos); <c>--no-semantic</c> is constant-memory. Hint only - it never changes which tier runs.
    /// </summary>
    private const int NoSemanticHintFileThreshold = 5000;

    /// <summary>
    /// Pure decision for whether to nudge the user toward <c>--no-semantic</c>: only when the semantic
    /// tier is in use (<paramref name="noSemantic"/> false) and the analyzed file set is large. Factored
    /// out so it is unit-testable and free of any I/O.
    /// </summary>
    public static bool ShouldSuggestNoSemantic(int fileCount, bool noSemantic)
        => !noSemantic && fileCount > NoSemanticHintFileThreshold;

    public static AnalysisReport Analyze(CliOptions options, Action<MethodMetric>? methodSink = null)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MaxDegree) };

        // A shared, thread-safe applier: metric violations (per-metric threshold breaches) matching a
        // .dependably exception are grandfathered so they do not gate (spec §6). Suppressed/unused/
        // expired notices are surfaced on the report for the caller to print to stderr.
        var exceptions = new ExceptionApplier(options.Exceptions, DateOnly.FromDateTime(DateTime.UtcNow));

        return options.NoSemantic
            ? AnalyzeSyntactic(options, methodSink, parallel, exceptions)
            : AnalyzeSemantic(options, methodSink, parallel, exceptions);
    }

    // ---- Syntactic-only tier: parse, measure, discard. Constant memory, no compilation. ----

    private static AnalysisReport AnalyzeSyntactic(
        CliOptions options, Action<MethodMetric>? methodSink, ParallelOptions parallel, ExceptionApplier exceptions)
    {
        var global = new ThreadState(options.Top, options.FailOn, exceptions);
        var merge = new object();
        var counters = new Counters();
        var seen = options.NoDedup ? null : new System.Collections.Concurrent.ConcurrentDictionary<string, byte>();

        Parallel.ForEach(
            EnumerateFiles(options.Path, options.Exclude),
            parallel,
            () => new ThreadState(options.Top, options.FailOn, exceptions),
            (file, _, local) =>
            {
                Interlocked.Increment(ref counters.Discovered);
                string source;
                try { source = File.ReadAllText(file); }
                catch { Interlocked.Increment(ref counters.ReadFailures); return local; }

                if (seen is not null && !seen.TryAdd(ContentHash(source), 0))
                {
                    Interlocked.Increment(ref counters.Duplicates);
                    return local;
                }

                var tree = CSharpSyntaxTree.ParseText(source, path: RelativePath(options.Path, file));
                ProcessMethods(tree.GetRoot(), tree.FilePath, model: null, local, types: null, methodSink);
                local.TotalSloc += SourceLines.Sloc(tree.GetRoot());
                local.FileCount++;
                return local;
            },
            local => { lock (merge) global.Merge(local); });

        var summary = global.BuildSummary(typeCount: 0);
        var diagnoses = BuildDiagnoses(global.Flagged(), Array.Empty<TypeMetric>(), Array.Empty<NamespaceMetric>());
        var severityBreaches = CountSeverityGateBreaches(diagnoses, options.FailOnSeverity);
        var meta = BuildMeta(options, counters, global.FileCount, global.GateBreaches + severityBreaches);
        return new AnalysisReport(meta, summary, global.Offenders(),
            Array.Empty<TypeMetric>(), Array.Empty<NamespaceMetric>(), diagnoses, exceptions.Notices());
    }

    // ---- Semantic tier: one compilation, models extracted-and-released, parallel over trees. ----

    private static AnalysisReport AnalyzeSemantic(
        CliOptions options, Action<MethodMetric>? methodSink, ParallelOptions parallel, ExceptionApplier exceptions)
    {
        var (trees, counters) = ParseTrees(options);

        // UX hint (stderr only - stdout must stay clean for JSON): on a large repo the semantic tier is
        // heavy (one compilation over every tree); point the user at the constant-memory escape hatch.
        // Hint only: it does not change the tier, the result, or the exit code.
        if (ShouldSuggestNoSemantic(trees.Count, options.NoSemantic))
            Console.Error.WriteLine(
                $"codemetrics: analyzing {trees.Count} files with the semantic tier; " +
                "pass --no-semantic for faster, lower-memory analysis on large repositories.");

        var compilation = CSharpCompilation.Create(
            "repo",
            trees,
            LoadReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var global = new ThreadState(options.Top, options.FailOn, exceptions);
        var types = new Dictionary<string, TypeData>();
        var merge = new object();

        Parallel.ForEach(
            trees,
            parallel,
            () => (state: new ThreadState(options.Top, options.FailOn, exceptions), types: new Dictionary<string, TypeData>()),
            (tree, _, local) =>
            {
                var model = compilation.GetSemanticModel(tree);
                var root = tree.GetRoot();

                ProcessMethods(root, tree.FilePath, model, local.state, local.types, methodSink);
                ProcessTypes(root, tree.FilePath, model, local.types);

                local.state.TotalSloc += SourceLines.Sloc(root);
                local.state.FileCount++;
                return local; // model goes out of scope here and becomes GC-eligible
            },
            local =>
            {
                lock (merge)
                {
                    global.Merge(local.state);
                    foreach (var (key, data) in local.types)
                    {
                        if (types.TryGetValue(key, out var existing)) existing.Merge(data);
                        else types[key] = data;
                    }
                }
            });

        var (typeMetrics, namespaceMetrics) = Reduce(types);
        var summary = global.BuildSummary(typeMetrics.Count);
        int typeGateBreaches = CountTypeGateBreaches(typeMetrics, options.FailOn, exceptions);
        var diagnoses = BuildDiagnoses(global.Flagged(), typeMetrics, namespaceMetrics);
        int severityBreaches = CountSeverityGateBreaches(diagnoses, options.FailOnSeverity);
        var meta = BuildMeta(options, counters, global.FileCount,
            global.GateBreaches + typeGateBreaches + severityBreaches);
        return new AnalysisReport(meta, summary, global.Offenders(), typeMetrics, namespaceMetrics, diagnoses, exceptions.Notices());
    }

    private static Meta BuildMeta(CliOptions options, Counters counters, int analyzed, int gateBreaches)
        => new(
            "codemetrics",
            typeof(RepositoryAnalyzer).Assembly.GetName().Version?.ToString() ?? "0.0.0",
            SchemaVersion,
            options.Path,
            !options.NoSemantic,
            options.MaxDegree,
            counters.Discovered,
            analyzed,
            counters.Duplicates,
            counters.ReadFailures,
            gateBreaches);

    /// <summary>Method diagnoses come from the flagged set; type/namespace from the full (O(types)) lists.</summary>
    private static List<Diagnosis> BuildDiagnoses(
        IReadOnlyList<MethodMetric> flagged,
        IReadOnlyList<TypeMetric> types,
        IReadOnlyList<NamespaceMetric> namespaces)
    {
        var list = new List<Diagnosis>();
        foreach (var m in flagged)
            if (Diagnostics.ForMethod(m) is { } d) list.Add(d);
        foreach (var t in types)
            list.AddRange(Diagnostics.ForType(t));
        foreach (var n in namespaces)
            if (Diagnostics.ForNamespace(n) is { } d) list.Add(d);

        return list
            .OrderByDescending(d => d.Severity)
            .ThenBy(d => d.Kind, StringComparer.Ordinal)
            .ThenBy(d => d.Subject, StringComparer.Ordinal)
            .ToList();
    }

    private static int CountTypeGateBreaches(
        IReadOnlyList<TypeMetric> types, IReadOnlyDictionary<string, double> failOn, ExceptionApplier exceptions)
    {
        if (failOn.Count == 0) return 0;
        int breaches = 0;
        foreach (var t in types)
        {
            // A type-level metric violation carries the type name as its symbol (spec §6 Type/Type.Member).
            if (failOn.TryGetValue("lcom4", out var lc) && t.Lcom4 > lc
                && !exceptions.IsSuppressed("lcom4", t.File, t.Name)) breaches++;
            if (failOn.TryGetValue("coupling", out var cp) && t.InRepoCoupling > cp
                && !exceptions.IsSuppressed("coupling", t.File, t.Name)) breaches++;
        }
        return breaches;
    }

    /// <summary>
    /// The unified-gate severity arm: counts interpreted diagnoses whose severity is at-or-above the
    /// <c>--fail-on severity=&lt;level&gt;</c> threshold. Returns 0 when no severity gate is configured.
    /// Diagnoses are already test-context-filtered (see <see cref="Diagnostics"/>), so test code never trips it.
    /// </summary>
    private static int CountSeverityGateBreaches(IReadOnlyList<Diagnosis> diagnoses, Severity? threshold)
    {
        if (threshold is not { } level) return 0;
        int breaches = 0;
        foreach (var d in diagnoses)
            if (d.Severity >= level) breaches++;
        return breaches;
    }

    private sealed class Counters
    {
        public int Discovered;
        public int Duplicates;
        public int ReadFailures;
    }

    // ---- Per-method syntactic extraction (identical in both tiers; rollup only when a model exists). ----

    private static void ProcessMethods(
        SyntaxNode root, string filePath, SemanticModel? model, ThreadState state,
        Dictionary<string, TypeData>? types, Action<MethodMetric>? sink)
    {
        foreach (var m in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var metric = BuildMethod(m, m.Identifier.Text, Body(m.Body, m.ExpressionBody),
                m.ParameterList.Parameters.Count, filePath);
            Emit(metric, state, sink);
            Rollup(m, metric, model, types);
        }

        foreach (var c in root.DescendantNodes().OfType<ConstructorDeclarationSyntax>())
        {
            var metric = BuildMethod(c, c.Identifier.Text + ".ctor", Body(c.Body, c.ExpressionBody),
                c.ParameterList.Parameters.Count, filePath);
            Emit(metric, state, sink);
            Rollup(c, metric, model, types);
        }

        // Local functions count toward the method tables but not toward a type's weighted-methods rollup.
        foreach (var lf in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
        {
            var metric = BuildMethod(lf, lf.Identifier.Text, Body(lf.Body, lf.ExpressionBody),
                lf.ParameterList.Parameters.Count, filePath);
            Emit(metric, state, sink);
        }
    }

    private static MethodMetric BuildMethod(
        SyntaxNode decl, string name, SyntaxNode? body, int parameters, string filePath)
    {
        var bm = Complexity.Compute(body);
        int sloc = SourceLines.Sloc(decl);
        double mi = SourceLines.MaintainabilityIndex(bm.HalsteadVolume, bm.Cyclomatic, sloc);

        var typeName = decl.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text
                       ?? "<global>";
        // Walk every enclosing namespace declaration and join outermost-first so nested-block namespaces
        // (`namespace A { namespace B { ... } }`) yield "A.B" - matching the semantic side's
        // ContainingNamespace.ToDisplayString; FirstOrDefault would drop the outer "A" and record "B".
        var nsSegments = decl.Ancestors().OfType<BaseNamespaceDeclarationSyntax>()
            .Select(n => n.Name.ToString()).Reverse().ToList();
        var ns = nsSegments.Count > 0 ? string.Join(".", nsSegments) : "<global>";
        int line = decl.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

        return new MethodMetric(name, typeName, ns, filePath, line, sloc, parameters,
            bm.Cyclomatic, bm.Cognitive, Math.Round(bm.HalsteadVolume, 1), mi, bm.MaxNesting);
    }

    private static void Emit(MethodMetric metric, ThreadState state, Action<MethodMetric>? sink)
    {
        state.Add(metric);
        sink?.Invoke(metric);
    }

    /// <summary>Feeds a direct member method/ctor's already-computed metrics into its type's rollup.</summary>
    private static void Rollup(SyntaxNode memberDecl, MethodMetric metric, SemanticModel? model, Dictionary<string, TypeData>? types)
    {
        if (model is null || types is null) return;
        if (memberDecl.Parent is not TypeDeclarationSyntax typeDecl) return;
        if (model.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol sym) return;

        var key = Key(sym);
        if (!types.TryGetValue(key, out var data))
        {
            data = new TypeData { TypeKey = key };
            types[key] = data;
        }
        data.WeightedMethods += metric.Cyclomatic;
        data.Maintainabilities.Add(metric.MaintainabilityIndex);
        data.MethodCount++;
    }

    // ---- Per-type semantic extraction: compact facts only, model released after the tree. ----

    private static void ProcessTypes(
        SyntaxNode root, string filePath, SemanticModel model, Dictionary<string, TypeData> types)
    {
        foreach (var typeNode in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(typeNode) is not INamedTypeSymbol sym) continue;

            var key = Key(sym);
            if (!types.TryGetValue(key, out var data))
            {
                data = new TypeData { TypeKey = key };
                types[key] = data;
            }

            PopulateDeclFacts(data, sym, typeNode, filePath);
            CollectReferencedKeys(data, typeNode, model, sym);
            CollectLcom(data, typeNode, model, sym);
        }

        // Register in-repo enum/delegate declarations into the type table. These are not
        // TypeDeclarationSyntax, so the loop above skipped them and the repo boundary (inRepo = the type
        // keys) never saw them: a class referencing a repo enum counted it in ClassCoupling (it passes the
        // SpecialType.None filter) but NOT in InRepoCoupling - the actionable number per ARCHITECTURE.md - and
        // the namespace Ca/Ce graph and typeCount undercounted. We register a lightweight TypeData
        // carrying only identity/namespace/kind/SLOC. LCOM4/DIT/coupling are meaningless for these kinds,
        // so they stay at their zero defaults (no LcomMethods, no ReferencedKeys, no base chain walked).
        foreach (var node in root.DescendantNodes().Where(n => n is EnumDeclarationSyntax or DelegateDeclarationSyntax))
            RegisterLightweightType(node, model, filePath, types);
    }

    /// <summary>
    /// Registers an enum/delegate (or any declaration whose symbol is an <see cref="INamedTypeSymbol"/>)
    /// into the type table for the repo-boundary/coupling/namespace graph only. Deliberately omits
    /// LCOM4 members, coupling references, and the inheritance walk - those are meaningless for enums and
    /// delegates.
    /// </summary>
    private static void RegisterLightweightType(
        SyntaxNode node, SemanticModel model, string filePath, Dictionary<string, TypeData> types)
    {
        if (model.GetDeclaredSymbol(node) is not INamedTypeSymbol sym) return;

        var key = Key(sym);
        if (!types.TryGetValue(key, out var data))
        {
            data = new TypeData { TypeKey = key };
            types[key] = data;
        }

        data.Name = sym.Name;
        data.Namespace = NamespaceOf(sym);
        data.Kind = sym.TypeKind.ToString().ToLowerInvariant();
        if (data.File.Length == 0 || string.CompareOrdinal(filePath, data.File) < 0)
        {
            data.File = filePath;
            data.StartLine = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        }
        // Own-lines SLOC (already excluded from any enclosing type's SLOC by PopulateDeclFacts).
        data.Sloc += SourceLines.Sloc(node);
    }

    private static void PopulateDeclFacts(TypeData data, INamedTypeSymbol sym, TypeDeclarationSyntax node, string filePath)
    {
        // Set-once facts (same across every partial declaration); Sloc accumulates across declarations.
        data.Name = sym.Name;
        data.Namespace = NamespaceOf(sym);
        data.Kind = sym.TypeKind.ToString().ToLowerInvariant();
        data.IsAbstract = sym.IsAbstract || sym.TypeKind == TypeKind.Interface;
        // Explicit INSTANCE, NON-CONST fields only. A const or static field is not per-instance state and
        // creates no shared state between instance methods, so it can neither raise LCOM4 nor make a class a
        // god class - counting it defeats the `FieldCount >= 1` stateless guard:
        // a startup-extensions class (an `internal static class` whose only fields are 4 `private const int`)
        // would otherwise report FieldCount 4 and stay flagged, exactly the stateless startup-facade
        // category the guard exists to exclude.
        int fieldCount = sym.GetMembers().OfType<IFieldSymbol>()
            .Count(f => !f.IsImplicitlyDeclared && !f.IsStatic && !f.IsConst);
        // ... plus C# 12 primary-constructor parameters, which are captured instance state (synthesized
        // backing fields) but surface only as IsImplicitlyDeclared symbols the field count above filters
        // out. A DI-injection primary ctor (`class Handler(IDep dep, ...)`) is exactly the stateful shape
        // the god-class guard must NOT exclude as "stateless" - real DI-handler classes written with
        // primary constructors were dropped
        // because they carry their injected deps as primary-ctor params rather than `private readonly`
        // fields. Positional RECORDS are deliberately excluded: `record Foo(int A, int B)` exposes its
        // primary-ctor params as PUBLIC properties (public API surface, not injected private state), and
        // records aren't god-class candidates - so only class/struct primary ctors count as captured state.
        if (node is ClassDeclarationSyntax or StructDeclarationSyntax && node.ParameterList is { } primaryCtor)
            fieldCount += primaryCtor.Parameters.Count;
        // Max-merge (NOT last-write-wins): a primary ctor can be declared on only one partial declaration,
        // and when two partials of one type land on the SAME thread (always true for partials in ONE file)
        // PopulateDeclFacts runs twice on this same TypeData - a plain assignment would let the non-primary-
        // ctor partial's lower count clobber the primary-ctor count. The cross-thread max-merge in
        // TypeData.Merge handles the multi-file case; this handles the same-thread case.
        data.FieldCount = Math.Max(data.FieldCount, fieldCount);

        // Directly-declared interfaces only (sym.Interfaces, this type's own base list) - NOT the transitive
        // sym.AllInterfaces, which would fold in every base-interface a listed interface extends and every
        // interface a base class implements, over-counting the "adapter shape". Error-type interfaces
        // (unresolved framework contracts under the reference-free compilation) are counted on purpose: the
        // whole point is a type mandated to implement many *external* framework interfaces.
        //
        // +1 for an error-type BaseType: under the reference-free compilation Roslyn binds the FIRST
        // unresolved entry in a class's base list as the base CLASS (an error-type sym.BaseType), NOT an
        // interface - so a class implementing N unresolved external interfaces reports sym.Interfaces.Length
        // == N-1, undercounting by one. A class `: IUserStore, IUserPasswordStore, ... (6 unresolved)` would
        // report InterfaceCount 5, and a genuine 4-external-interface adapter would report 3 - below the
        // InterfaceAdapterFloor (4), defeating the exemption. A class deriving from an unresolved base
        // class is indistinguishable from one implementing an unresolved interface here, and erring toward
        // exemption (many external framework contracts) matches the rule's intent, so count the error-type
        // base toward the interface count.
        data.InterfaceCount = sym.Interfaces.Length + (sym.BaseType is { TypeKind: TypeKind.Error } ? 1 : 0);

        int dit = 0;
        for (var bt = sym.BaseType; bt is not null; bt = bt.BaseType) dit++;
        data.DepthOfInheritance = dit;

        data.BaseTypeKey = sym.BaseType?.OriginalDefinition is INamedTypeSymbol b ? Key(b) : null;

        // Pick a stable file deterministically (matters only for partial types spanning files).
        if (data.File.Length == 0 || string.CompareOrdinal(filePath, data.File) < 0)
        {
            data.File = filePath;
            data.StartLine = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        }

        // Count this type's own lines only: subtract every directly-nested type-like declaration's span
        // so a nested type's lines are attributed to the nested type alone, not double-counted here too
        //. Deeper nesting is handled transitively - each level subtracts its direct children.
        int sloc = SourceLines.Sloc(node)
            - node.Members.Where(m => m is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
                          .Sum(m => SourceLines.Sloc(m));
        data.Sloc += Math.Max(0, sloc);
    }

    private static void CollectReferencedKeys(
        TypeData data, TypeDeclarationSyntax node, SemanticModel model, INamedTypeSymbol self)
    {
        var selfKey = Key(self);

        void Consider(ITypeSymbol? type)
        {
            if (type is not INamedTypeSymbol named) return;
            if (named.TypeKind == TypeKind.Error) return;
            var original = named.OriginalDefinition;
            // Coupling counts non-primitive types: the filter is on the original definition, so a
            // constructed IEnumerable<T> / Nullable<T> (whose open form is a special type) is excluded.
            if (original.SpecialType != SpecialType.None) return;
            var key = Key(original);
            if (key != selfKey) data.ReferencedKeys.Add(key);
        }

        // Descend through this type's own members but STOP at any nested type-like declaration
        // (class/struct/interface/record/enum/delegate). A nested type is its own coupling entry -
        // walking its whole subtree attributed its references to the enclosing type too, inflating the
        // outer type's ClassCoupling/InRepoCoupling. This mirrors the direct-member scoping
        // that CollectLcom and Rollup already use, and Visual Studio's nested-type coupling convention.
        foreach (var child in node.DescendantNodes(
            n => n == node || (n is not BaseTypeDeclarationSyntax and not DelegateDeclarationSyntax)))
        {
            Consider(model.GetTypeInfo(child).Type);

            switch (model.GetSymbolInfo(child).Symbol)
            {
                case INamedTypeSymbol t: Consider(t); break;
                case IMethodSymbol method: Consider(method.ContainingType); break;
                case IFieldSymbol field: Consider(field.ContainingType); break;
                case IPropertySymbol prop: Consider(prop.ContainingType); break;
            }
        }
    }

    private static void CollectLcom(
        TypeData data, TypeDeclarationSyntax node, SemanticModel model, INamedTypeSymbol self)
    {
        var inherited = ResolvedBaseTypes(self);

        foreach (var member in node.Members)
        {
            SyntaxNode? body;
            ISymbol? symbol;
            switch (member)
            {
                case MethodDeclarationSyntax m:
                    body = Body(m.Body, m.ExpressionBody);
                    symbol = model.GetDeclaredSymbol(m);
                    break;
                case ConstructorDeclarationSyntax c:
                    body = Body(c.Body, c.ExpressionBody);
                    symbol = model.GetDeclaredSymbol(c);
                    break;
                default:
                    continue;
            }
            if (body is null || symbol is null) continue;

            var entry = new LcomMethod(symbol);
            foreach (var n in body.DescendantNodes())
            {
                if (model.GetSymbolInfo(n).Symbol is { } target) RecordLcomTarget(entry, target, self, inherited);
            }
            data.LcomMethods.Add(entry);
        }
    }

    /// <summary>
    /// Records what one referenced symbol means for a method's cohesion: a member of the type itself is a
    /// shared member (field/property) or a call edge (method), and an inherited instance field or
    /// property is shared state as well.
    /// </summary>
    private static void RecordLcomTarget(
        LcomMethod entry, ISymbol target, INamedTypeSymbol self, HashSet<ISymbol> inherited)
    {
        if (target.ContainingType?.OriginalDefinition is not { } owner) return;

        // Normalize every accessed member/callee to its OriginalDefinition before comparing the
        // containing type and before recording the edge. Inside a generic class C<T> a member
        // access or self-call surfaces as a *constructed* symbol (member of C<int>, or the
        // constructed method Helper<int>), which is not Default-equal to the declared C<T> /
        // Helper<T>. Without this, member-sharing and self-call edges through generics were
        // silently dropped, inflating LCOM4. The declared symbols indexed in Lcom4
        // are original definitions, so we key edges the same way.
        if (SymbolEqualityComparer.Default.Equals(owner, self))
        {
            if (target is IFieldSymbol or IPropertySymbol) entry.Members.Add(target.OriginalDefinition);
            else if (target is IMethodSymbol) entry.Calls.Add(target.OriginalDefinition);
            // A primary-constructor parameter used in a method is captured instance state - the same
            // injected dependency a `private readonly` field would hold, and already counted as a field
            // by PopulateDeclFacts. Two methods that use the same one share it.
            else if (IsPrimaryConstructorParameter(target)) entry.Members.Add(target);
            return;
        }

        // Inherited state is state too: two methods that both use a protected field or property of a
        // base class are related by it exactly as they would be by a field of their own. Inherited
        // methods are deliberately not counted - calling the same base helper (a controller's Ok())
        // says nothing about whether two methods belong together.
        if (target is IFieldSymbol or IPropertySymbol && !target.IsStatic && inherited.Contains(owner))
            entry.Members.Add(target.OriginalDefinition);
    }

    /// <summary>True for a parameter of a C# 12 primary constructor (one declared on the type itself).</summary>
    private static bool IsPrimaryConstructorParameter(ISymbol symbol)
        => symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } ctor }
           && ctor.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is TypeDeclarationSyntax);

    /// <summary>
    /// The base classes of <paramref name="type"/> the compilation can see, nearest first. An unresolved
    /// base (a type from a package that is not referenced) exposes no members, so it is left out.
    /// </summary>
    private static HashSet<ISymbol> ResolvedBaseTypes(INamedTypeSymbol type)
    {
        var bases = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        for (var bt = type.BaseType; bt is not null; bt = bt.BaseType)
            if (bt.TypeKind != TypeKind.Error)
                bases.Add(bt.OriginalDefinition);
        return bases;
    }

    // ---- Reduce: cross-type relationships computed once from the accumulated compact facts. ----

    private static (IReadOnlyList<TypeMetric>, IReadOnlyList<NamespaceMetric>) Reduce(Dictionary<string, TypeData> types)
    {
        var inRepo = new HashSet<string>(types.Keys);

        var childCount = new Dictionary<string, int>();
        foreach (var data in types.Values)
            if (data.BaseTypeKey is { } bk && inRepo.Contains(bk))
                childCount[bk] = childCount.GetValueOrDefault(bk) + 1;

        var edgesFrom = new Dictionary<string, HashSet<string>>();
        var typeMetrics = new List<TypeMetric>(types.Count);

        foreach (var data in types.Values)
        {
            var edges = new HashSet<string>(data.ReferencedKeys.Where(inRepo.Contains));
            edgesFrom[data.TypeKey] = edges;

            double avgMi = data.Maintainabilities.Count > 0
                ? Math.Round(data.Maintainabilities.Average(), 1)
                : 100.0;

            typeMetrics.Add(new TypeMetric(
                data.Name,
                data.Namespace,
                data.File,
                data.Kind,
                data.IsAbstract,
                data.Sloc,
                data.MethodCount,
                data.FieldCount,
                data.WeightedMethods,
                data.DepthOfInheritance,
                childCount.GetValueOrDefault(data.TypeKey),
                data.ReferencedKeys.Count, // total class coupling (incl. external types)
                edges.Count,                // in-repo coupling (the actionable subset)
                Lcom4(data.LcomMethods),
                avgMi,
                data.InterfaceCount,
                data.StartLine));
        }

        var namespaceMetrics = BuildNamespaceMetrics(types.Values, edgesFrom);
        return (typeMetrics, namespaceMetrics);
    }

    private static int Lcom4(List<LcomMethod> methods)
    {
        int n = methods.Count;
        if (n <= 1) return n;

        var indexBySymbol = new Dictionary<ISymbol, int>(SymbolEqualityComparer.Default);
        for (int i = 0; i < n; i++) indexBySymbol[methods[i].Symbol] = i;

        var uf = new UnionFind(n);

        for (int i = 0; i < n; i++)
            foreach (var callee in methods[i].Calls)
                if (indexBySymbol.TryGetValue(callee, out int j))
                    uf.Union(i, j);

        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (methods[i].Members.Overlaps(methods[j].Members))
                    uf.Union(i, j);

        return uf.ComponentCount();
    }

    /// <summary>Path-compressing union-find over method indices; the component count is the LCOM4.</summary>
    private sealed class UnionFind
    {
        private readonly int[] _parent;

        public UnionFind(int n)
        {
            _parent = new int[n];
            for (int i = 0; i < n; i++) _parent[i] = i;
        }

        public int Find(int x)
        {
            while (_parent[x] != x) { _parent[x] = _parent[_parent[x]]; x = _parent[x]; }
            return x;
        }

        public void Union(int a, int b) => _parent[Find(a)] = Find(b);

        public int ComponentCount()
        {
            var roots = new HashSet<int>();
            for (int i = 0; i < _parent.Length; i++) roots.Add(Find(i));
            return roots.Count;
        }
    }

    private static List<NamespaceMetric> BuildNamespaceMetrics(
        IEnumerable<TypeData> types,
        Dictionary<string, HashSet<string>> edgesFrom)
    {
        var nsByKey = new Dictionary<string, string>();
        var members = new Dictionary<string, HashSet<string>>();
        var counts = new Dictionary<string, int>();
        var abstractCounts = new Dictionary<string, int>();
        // Per-namespace "every member is a data holder" flag (options/DTO bag -> exempt from zone-of-pain).
        var dataOnly = new Dictionary<string, bool>();
        // Source types that live in test code. They referrers are excluded from *production* afferent
        // coupling (Ca): the tool already treats test code as non-actionable for diagnoses, and test
        // `using` sites outnumber src ~3:1, so counting them overstated production fan-in several-fold.
        var testKeys = new HashSet<string>();

        foreach (var data in types)
        {
            nsByKey[data.TypeKey] = data.Namespace;
            if (Diagnostics.IsTestContext(data.File, data.Namespace, data.Name))
                testKeys.Add(data.TypeKey);
            if (!members.TryGetValue(data.Namespace, out var set))
            {
                set = new HashSet<string>();
                members[data.Namespace] = set;
                counts[data.Namespace] = 0;
                abstractCounts[data.Namespace] = 0;
                dataOnly[data.Namespace] = true;
            }
            set.Add(data.TypeKey);
            counts[data.Namespace]++;
            if (data.IsAbstract) abstractCounts[data.Namespace]++;
            if (!Diagnostics.LooksLikeDataType(data.Name, data.Kind, data.MethodCount))
                dataOnly[data.Namespace] = false;
        }

        var result = new List<NamespaceMetric>();

        foreach (var ns in members.Keys)
        {
            int ce = Efferent(members[ns], ns, edgesFrom, nsByKey).Count;
            int ca = Afferent(members[ns], ns, edgesFrom, nsByKey, testKeys).Count;
            result.Add(NamespaceMetricOf(ns, counts[ns], abstractCounts[ns], ca, ce, dataOnly[ns]));
        }

        return result.OrderBy(n => n.Name).ToList();
    }

    /// <summary>In-repo types outside <paramref name="ns"/> that types in <paramref name="ns"/> depend on (Ce).</summary>
    private static HashSet<string> Efferent(
        HashSet<string> inside, string ns,
        Dictionary<string, HashSet<string>> edgesFrom, Dictionary<string, string> nsByKey)
    {
        var efferent = new HashSet<string>();
        foreach (var typeKey in inside)
        {
            if (!edgesFrom.TryGetValue(typeKey, out var targets)) continue;
            foreach (var target in targets)
                if (nsByKey.TryGetValue(target, out var targetNs) && targetNs != ns)
                    efferent.Add(target);
        }
        return efferent;
    }

    /// <summary>
    /// In-repo *production* types outside <paramref name="ns"/> that depend on a type in
    /// <paramref name="ns"/> (Ca). Test-code referrers (<paramref name="testKeys"/>) are excluded so Ca
    /// measures production fan-in only - consistent with the diagnosis layer, which treats test code as
    /// non-actionable. This changes the raw <see cref="NamespaceMetric.AfferentCoupling"/> (and the
    /// derived Instability / DistanceFromMainSequence) to a production-only number.
    /// </summary>
    private static HashSet<string> Afferent(
        HashSet<string> inside, string ns,
        Dictionary<string, HashSet<string>> edgesFrom, Dictionary<string, string> nsByKey,
        HashSet<string> testKeys)
    {
        var afferent = new HashSet<string>();
        foreach (var (source, targets) in edgesFrom)
        {
            if (testKeys.Contains(source)) continue; // test referrers are not production fan-in
            if (!nsByKey.TryGetValue(source, out var sourceNs) || sourceNs == ns) continue;
            if (targets.Any(inside.Contains)) afferent.Add(source);
        }
        return afferent;
    }

    /// <summary>Robert Martin's abstractness/instability/distance from afferent + efferent counts.</summary>
    private static NamespaceMetric NamespaceMetricOf(
        string ns, int typeCount, int abstractCount, int ca, int ce, bool concreteDataOnly)
    {
        double instability = (ca + ce) == 0 ? 0.0 : (double)ce / (ca + ce);
        double abstractness = typeCount == 0 ? 0.0 : (double)abstractCount / typeCount;
        double distance = Math.Abs(abstractness + instability - 1.0);

        return new NamespaceMetric(
            ns, typeCount, abstractCount,
            Math.Round(abstractness, 2), ca, ce,
            Math.Round(instability, 2), Math.Round(distance, 2), concreteDataOnly);
    }

    // ---- File discovery / references. ----

    private static (List<SyntaxTree> Trees, Counters Counts) ParseTrees(CliOptions options)
    {
        var trees = new List<SyntaxTree>();
        var counts = new Counters();
        var seen = options.NoDedup ? null : new HashSet<string>();

        foreach (var file in EnumerateFiles(options.Path, options.Exclude))
        {
            counts.Discovered++;
            string source;
            try { source = File.ReadAllText(file); }
            catch { counts.ReadFailures++; continue; }

            if (seen is not null && !seen.Add(ContentHash(source)))
            {
                counts.Duplicates++;
                continue;
            }

            trees.Add(CSharpSyntaxTree.ParseText(source, path: RelativePath(options.Path, file)));
        }
        return (trees, counts);
    }

    // Directories that are never source-of-record (build output, caches, vendored / nested checkouts).
    // The nested-worktree case (`/.claude/`) is what makes a repo look 50x bigger than it is.
    private static readonly string[] DefaultExcludes =
    {
        "/bin/", "/obj/", "/.git/", "/.claude/", "/node_modules/",
        "/packages/", "/.vs/", "/.idea/", "/TestResults/", "/artifacts/",
    };

    private static IEnumerable<string> EnumerateFiles(string path, IReadOnlyList<string> excludes)
    {
        if (File.Exists(path) && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return new[] { path };
        if (!Directory.Exists(path))
            return Array.Empty<string>();

        // IgnoreInaccessible=true so a single unreadable subdirectory is skipped rather than throwing
        // mid-iteration and aborting the whole run - consistent with the per-file read-failure resilience.
        // AttributesToSkip=0 (the constructor default is Hidden|System) so that on Unix, `.cs` sources
        // living under a dot-prefixed directory (which is Hidden there) are still analyzed rather than
        // silently vanishing; genuine build/vcs dirs are dropped by IsExcluded, not by the OS hidden bit.
        // MatchType=Win32 preserves the old SearchOption overload's glob semantics for "*.cs".
        return Directory.EnumerateFiles(path, "*.cs",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                    MatchType = MatchType.Win32,
                })
            .Where(f => !IsExcluded(f, path, excludes));
    }

    /// <summary>
    /// Repo-relative, forward-slashed form of a discovered file, for portable JSON <c>File</c>/location
    /// and - crucially - for exclusion and test-context matching that must not reach *above* the analysis
    /// root. Matching the raw absolute path let an ancestor segment (a checkout under <c>/.../packages/</c>
    /// or <c>/.../test/</c>) exclude or test-suppress the entire repo. When <paramref name="root"/> is a
    /// single <c>.cs</c> file the base is its directory, so the result is the bare file name.
    /// </summary>
    private static string RelativePath(string root, string file)
    {
        var baseDir = Directory.Exists(root) ? root : Path.GetDirectoryName(root) ?? root;
        return Path.GetRelativePath(baseDir, file).Replace('\\', '/');
    }

    private static bool IsExcluded(string file, string root, IReadOnlyList<string> excludes)
    {
        // Match on the path relative to the analysis root (with a leading slash so a top-level `bin/`
        // still matches the `/bin/` markers) - never the absolute path, whose ancestors are not the repo.
        var p = "/" + RelativePath(root, file);
        if (DefaultExcludes.Any(p.Contains)) return true;

        var name = Path.GetFileName(file);
        if (name.EndsWith(".g.cs") || name.EndsWith(".g.i.cs")
            || name.EndsWith(".Designer.cs") || name.EndsWith(".AssemblyInfo.cs")) return true;

        return excludes.Any(pattern => MatchesGlob(p, pattern));
    }

    /// <summary>Minimal glob: no wildcard = substring match (handy for dir names); else `*`/`**` globbing.</summary>
    private static bool MatchesGlob(string normalizedPath, string pattern)
    {
        pattern = pattern.Replace('\\', '/');
        if (!pattern.Contains('*'))
            return normalizedPath.Contains(pattern, StringComparison.OrdinalIgnoreCase);

        var regex = "^.*" + System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace("\\*\\*", ".*").Replace("\\*", "[^/]*") + ".*$";
        // Bound the match: a pathological glob/path must not let the regex engine run unbounded.
        return System.Text.RegularExpressions.Regex.IsMatch(
            normalizedPath, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(1));
    }

    /// <summary>Stable content fingerprint for duplicate collapsing (worktrees, vendored copies).</summary>
    private static string ContentHash(string source)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(source)));

    private static List<MetadataReference> LoadReferences()
    {
        var refs = new List<MetadataReference>();
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string tpa) return refs;

        foreach (var p in tpa.Split(Path.PathSeparator))
        {
            if (p.Length == 0) continue;
            try { refs.Add(MetadataReference.CreateFromFile(p)); }
            catch (Exception ex)
            {
                // Best-effort: a TPA entry that is not a loadable managed assembly is skipped,
                // but the failure is surfaced on stderr rather than silently swallowed.
                Console.Error.WriteLine($"codemetrics: skipped reference '{p}': {ex.Message}");
            }
        }
        return refs;
    }

    private static SyntaxNode? Body(BlockSyntax? block, ArrowExpressionClauseSyntax? arrow)
        => block ?? (SyntaxNode?)arrow;

    private static string Key(ISymbol symbol) => symbol.OriginalDefinition.ToDisplayString();

    private static string NamespaceOf(INamedTypeSymbol symbol)
        => symbol.ContainingNamespace is { IsGlobalNamespace: false } ns
            ? ns.ToDisplayString()
            : "<global>";

    // ---- Accumulators ----

    /// <summary>Compact per-type facts; holds no <see cref="SemanticModel"/>, only strings and symbols.</summary>
    private sealed class TypeData
    {
        public string TypeKey = "";
        public string Name = "";
        public string Namespace = "";
        public string File = "";
        public int StartLine;
        public string Kind = "";
        public bool IsAbstract;
        public int Sloc;
        public int FieldCount;
        public int InterfaceCount;
        public int DepthOfInheritance;
        public string? BaseTypeKey;
        public readonly HashSet<string> ReferencedKeys = new();
        public int WeightedMethods;
        public int MethodCount;
        public readonly List<double> Maintainabilities = new();
        public readonly List<LcomMethod> LcomMethods = new();

        /// <summary>Merges another partial-declaration accumulator for the same type key.</summary>
        public void Merge(TypeData other)
        {
            // Set-once facts: adopt whichever is populated (identical across partials).
            if (Name.Length == 0) Name = other.Name;
            if (Namespace.Length == 0) Namespace = other.Namespace;
            if (Kind.Length == 0) Kind = other.Kind;
            IsAbstract |= other.IsAbstract;
            if (other.FieldCount > FieldCount) FieldCount = other.FieldCount;
            // Set-once symbol fact: sym.Interfaces is identical across partial declarations (Roslyn merges
            // the base list into one symbol), so max adopts it from whichever partial populated it.
            if (other.InterfaceCount > InterfaceCount) InterfaceCount = other.InterfaceCount;
            if (other.DepthOfInheritance > DepthOfInheritance) DepthOfInheritance = other.DepthOfInheritance;
            BaseTypeKey ??= other.BaseTypeKey;
            if (File.Length == 0 || (other.File.Length != 0 && string.CompareOrdinal(other.File, File) < 0))
            {
                File = other.File;
                StartLine = other.StartLine; // keep the line consistent with the chosen declaration file
            }

            // Accumulating facts.
            Sloc += other.Sloc;
            WeightedMethods += other.WeightedMethods;
            MethodCount += other.MethodCount;
            ReferencedKeys.UnionWith(other.ReferencedKeys);
            Maintainabilities.AddRange(other.Maintainabilities);
            LcomMethods.AddRange(other.LcomMethods);
        }
    }

    private sealed class LcomMethod
    {
        public readonly ISymbol Symbol;
        public readonly HashSet<ISymbol> Members = new(SymbolEqualityComparer.Default);
        public readonly List<ISymbol> Calls = new();
        public LcomMethod(ISymbol symbol) => Symbol = symbol;
    }

    /// <summary>Per-thread method-level accumulator: running summary + bounded top-N offender heaps.</summary>
    private sealed class ThreadState
    {
        public long Methods;
        public long SumCyclomatic;
        public long SumCognitive;
        public double SumMaintainability;
        public int MaxCyclomatic;
        public int MaxCognitive;
        public int FileCount;
        public int TotalSloc;
        public int GateBreaches;

        private readonly TopN _byCyclomatic;
        private readonly TopN _byCognitive;
        private readonly TopN _byLowestMi;
        private readonly TopNComposite<(int Severity, int Magnitude, string File, int Line)> _flagged;
        private readonly IReadOnlyDictionary<string, double> _failOn;
        private readonly ExceptionApplier _exceptions;

        // Fully-ordered priority for the flagged-diagnoses heap: severity band, then a metric magnitude,
        // then a file/line tiebreak - so which methods survive the eviction boundary is input-determined,
        // not a product of Parallel.ForEach scheduling. The heap evicts its minimum, so lower severity /
        // lower magnitude sort "smaller" (evicted first); the file/line comparison is reversed so the
        // *higher* file/line is evicted first, keeping the lower one - mirroring Flagged's ascending
        // File/StartLine display tiebreak.
        private static readonly IComparer<(int Severity, int Magnitude, string File, int Line)> FlaggedOrder =
            Comparer<(int Severity, int Magnitude, string File, int Line)>.Create((a, b) =>
            {
                int c = a.Severity.CompareTo(b.Severity);
                if (c != 0) return c;
                c = a.Magnitude.CompareTo(b.Magnitude);
                if (c != 0) return c;
                c = string.CompareOrdinal(b.File, a.File);
                if (c != 0) return c;
                return b.Line.CompareTo(a.Line);
            });

        private static (int, int, string, int) FlaggedKey(MethodMetric m)
            => ((int)FlaggedBand(m), m.Cyclomatic + m.Cognitive, m.File, m.StartLine);

        // The severity component of the retention key must mirror the *flagging power* of
        // Diagnostics.ShouldFlag / Diagnostics.ForMethod, not just Diagnostics.MethodSeverity -
        // otherwise a clean-metric but param-heavy method (which ShouldFlag admits via
        // `ParameterBand >= Low`, and for which ForMethod yields a `long-parameter-list` diagnosis)
        // scores band None here and is evicted before BuildDiagnoses in any repo with >= max(50,top)
        // Medium+ methods, silently dropping its finding. Fold in the parameter-implied band so the
        // method is retained at the band it will actually be diagnosed at. Parameter thresholds are
        // owned by Diagnostics.ParameterBand - update there and all callers stay in sync automatically.
        private static Severity FlaggedBand(MethodMetric m)
            => Diagnostics.Max(Diagnostics.MethodSeverity(m), Diagnostics.ParameterBand(m.Parameters));

        public ThreadState(int top, IReadOnlyDictionary<string, double> failOn, ExceptionApplier exceptions)
        {
            _byCyclomatic = new TopN(top, m => m.Cyclomatic, largest: true);
            _byCognitive = new TopN(top, m => m.Cognitive, largest: true);
            _byLowestMi = new TopN(top, m => m.MaintainabilityIndex, largest: false);
            // Candidate pool for method-level diagnoses - keep the worst few dozen by composite priority.
            _flagged = new TopNComposite<(int, int, string, int)>(Math.Max(50, top), FlaggedKey, FlaggedOrder);
            _failOn = failOn;
            _exceptions = exceptions;
        }

        public void Add(MethodMetric m)
        {
            Methods++;
            SumCyclomatic += m.Cyclomatic;
            SumCognitive += m.Cognitive;
            SumMaintainability += m.MaintainabilityIndex;
            if (m.Cyclomatic > MaxCyclomatic) MaxCyclomatic = m.Cyclomatic;
            if (m.Cognitive > MaxCognitive) MaxCognitive = m.Cognitive;
            _byCyclomatic.Add(m);
            _byCognitive.Add(m);
            _byLowestMi.Add(m);
            if (Diagnostics.ShouldFlag(m)) _flagged.Add(m);
            EvalGate(m);
        }

        private void EvalGate(MethodMetric m)
        {
            if (_failOn.Count == 0) return;
            // A method-level metric violation carries "Type.Name" as its symbol so a .dependably
            // exception with a `symbol` selector (spec §6) can grandfather it. `mi` fails BELOW its
            // threshold; every other metric fails ABOVE.
            var symbol = $"{m.Type}.{m.Name}";
            if (_failOn.TryGetValue("cyclomatic", out var cy) && m.Cyclomatic > cy
                && !_exceptions.IsSuppressed("cyclomatic", m.File, symbol)) GateBreaches++;
            if (_failOn.TryGetValue("cognitive", out var co) && m.Cognitive > co
                && !_exceptions.IsSuppressed("cognitive", m.File, symbol)) GateBreaches++;
            if (_failOn.TryGetValue("nesting", out var ne) && m.MaxNesting > ne
                && !_exceptions.IsSuppressed("nesting", m.File, symbol)) GateBreaches++;
            if (_failOn.TryGetValue("mi", out var mi) && m.MaintainabilityIndex < mi
                && !_exceptions.IsSuppressed("mi", m.File, symbol)) GateBreaches++;
        }

        public void Merge(ThreadState other)
        {
            Methods += other.Methods;
            SumCyclomatic += other.SumCyclomatic;
            SumCognitive += other.SumCognitive;
            SumMaintainability += other.SumMaintainability;
            if (other.MaxCyclomatic > MaxCyclomatic) MaxCyclomatic = other.MaxCyclomatic;
            if (other.MaxCognitive > MaxCognitive) MaxCognitive = other.MaxCognitive;
            FileCount += other.FileCount;
            TotalSloc += other.TotalSloc;
            GateBreaches += other.GateBreaches;
            foreach (var m in other._byCyclomatic.Items) _byCyclomatic.Add(m);
            foreach (var m in other._byCognitive.Items) _byCognitive.Add(m);
            foreach (var m in other._byLowestMi.Items) _byLowestMi.Add(m);
            foreach (var m in other._flagged.Items) _flagged.Add(m);
        }

        public List<MethodMetric> Flagged() => _flagged.Items
            .OrderByDescending(m => Diagnostics.MethodSeverity(m))
            .ThenBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.StartLine)
            .ToList();

        public OffenderTables Offenders() => new(
            _byCyclomatic.Items
                .OrderByDescending(m => m.Cyclomatic).ThenBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.StartLine)
                .ToList(),
            _byCognitive.Items
                .OrderByDescending(m => m.Cognitive).ThenBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.StartLine)
                .ToList(),
            _byLowestMi.Items
                .OrderBy(m => m.MaintainabilityIndex).ThenBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.StartLine)
                .ToList());

        public RepoSummary BuildSummary(int typeCount)
        {
            double avgCyclomatic = Methods > 0 ? (double)SumCyclomatic / Methods : 0;
            double avgCognitive = Methods > 0 ? (double)SumCognitive / Methods : 0;
            double avgMi = Methods > 0 ? SumMaintainability / Methods : 100;

            return new RepoSummary(
                FileCount,
                typeCount,
                (int)Methods,
                TotalSloc,
                Math.Round(avgCyclomatic, 2),
                Math.Round(avgCognitive, 2),
                Math.Round(avgMi, 1),
                MaxCyclomatic,
                MaxCognitive);
        }
    }

    /// <summary>Bounded top-N selection over a metric, backed by a fixed-size heap.</summary>
    private sealed class TopN
    {
        private readonly int _cap;
        private readonly Func<MethodMetric, double> _key;
        private readonly bool _largest;
        private readonly PriorityQueue<MethodMetric, double> _pq = new();

        public TopN(int cap, Func<MethodMetric, double> key, bool largest)
        {
            _cap = Math.Max(0, cap);
            _key = key;
            _largest = largest;
        }

        public void Add(MethodMetric m)
        {
            if (_cap == 0) return;
            // Min-heap on a signed priority: for "largest" we evict the smallest; for "smallest" we
            // negate so the heap's minimum is the largest value, and evict that.
            _pq.Enqueue(m, _largest ? _key(m) : -_key(m));
            if (_pq.Count > _cap) _pq.Dequeue();
        }

        public IEnumerable<MethodMetric> Items => _pq.UnorderedItems.Select(x => x.Element);
    }

    /// <summary>
    /// Bounded top-N heap keyed on a fully-ordered composite priority. Unlike <see cref="TopN"/> (a single
    /// <see cref="double"/> band), the composite comparer breaks ties so the *kept set* is input-determined,
    /// not dependent on <c>Parallel.ForEach</c> insertion/merge order at the eviction boundary.
    /// </summary>
    private sealed class TopNComposite<TKey>
    {
        private readonly int _cap;
        private readonly Func<MethodMetric, TKey> _key;
        private readonly PriorityQueue<MethodMetric, TKey> _pq;

        /// <param name="comparer">Orders priorities so the heap's minimum is the element evicted first.</param>
        public TopNComposite(int cap, Func<MethodMetric, TKey> key, IComparer<TKey> comparer)
        {
            _cap = Math.Max(0, cap);
            _key = key;
            _pq = new PriorityQueue<MethodMetric, TKey>(comparer);
        }

        public void Add(MethodMetric m)
        {
            if (_cap == 0) return;
            _pq.Enqueue(m, _key(m));
            if (_pq.Count > _cap) _pq.Dequeue();
        }

        public IEnumerable<MethodMetric> Items => _pq.UnorderedItems.Select(x => x.Element);
    }
}
