using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeMetrics;

public sealed class RepositoryAnalyzer
{
    private sealed record TypeInfo(
        INamedTypeSymbol Symbol,
        string Key,
        string Namespace,
        bool IsAbstract,
        List<(TypeDeclarationSyntax Node, SemanticModel Model)> Declarations);

    public AnalysisResult Analyze(string path)
    {
        var trees = ParseTrees(path);
        var compilation = CSharpCompilation.Create(
            "repo",
            trees,
            LoadReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var methods = new List<MethodMetric>();
        var typesByKey = new Dictionary<string, TypeInfo>();

        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();

            foreach (var typeNode in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(typeNode) is not INamedTypeSymbol sym) continue;
                var key = Key(sym);
                if (!typesByKey.TryGetValue(key, out var info))
                {
                    info = new TypeInfo(
                        sym,
                        key,
                        NamespaceOf(sym),
                        sym.IsAbstract || sym.TypeKind == TypeKind.Interface,
                        new List<(TypeDeclarationSyntax, SemanticModel)>());
                    typesByKey[key] = info;
                }
                info.Declarations.Add((typeNode, model));
            }

            foreach (var m in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                methods.Add(MethodOf(m, m.Identifier.Text, Body(m.Body, m.ExpressionBody),
                    m.ParameterList.Parameters.Count, model, tree));

            foreach (var c in root.DescendantNodes().OfType<ConstructorDeclarationSyntax>())
                methods.Add(MethodOf(c, c.Identifier.Text + ".ctor", Body(c.Body, c.ExpressionBody),
                    c.ParameterList.Parameters.Count, model, tree));

            foreach (var lf in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
                methods.Add(MethodOf(lf, lf.Identifier.Text, Body(lf.Body, lf.ExpressionBody),
                    lf.ParameterList.Parameters.Count, model, tree));
        }

        var inRepo = new HashSet<string>(typesByKey.Keys);

        var childCount = new Dictionary<string, int>();
        foreach (var info in typesByKey.Values)
        {
            if (info.Symbol.BaseType?.OriginalDefinition is INamedTypeSymbol bt)
            {
                var bk = Key(bt);
                if (inRepo.Contains(bk))
                    childCount[bk] = childCount.GetValueOrDefault(bk) + 1;
            }
        }

        var edgesFrom = new Dictionary<string, HashSet<string>>();
        var typeMetrics = new List<TypeMetric>();

        foreach (var info in typesByKey.Values)
        {
            var referenced = ReferencedTypes(info);
            var edges = new HashSet<string>();
            foreach (var r in referenced)
            {
                var rk = Key(r);
                if (rk != info.Key && inRepo.Contains(rk))
                    edges.Add(rk);
            }
            edgesFrom[info.Key] = edges;

            int coupling = referenced.Count(r =>
                Key(r) != info.Key && r.SpecialType == SpecialType.None);

            typeMetrics.Add(BuildTypeMetric(info, coupling, childCount.GetValueOrDefault(info.Key)));
        }

        var namespaceMetrics = BuildNamespaceMetrics(typesByKey.Values, edgesFrom);
        var summary = BuildSummary(trees, typeMetrics.Count, methods);

        return new AnalysisResult(summary, methods, typeMetrics, namespaceMetrics);
    }

    private MethodMetric MethodOf(SyntaxNode decl, string name, SyntaxNode? body,
        int parameters, SemanticModel model, SyntaxTree tree)
    {
        int cyclomatic = Complexity.Cyclomatic(body);
        int cognitive = Complexity.Cognitive(body);
        double volume = Halstead.Volume(body);
        int sloc = SourceLines.Sloc(decl);
        double mi = SourceLines.MaintainabilityIndex(volume, cyclomatic, sloc);

        var typeName = decl.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text
                       ?? "<global>";
        var nsDecl = decl.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
        var ns = nsDecl?.Name.ToString() ?? "<global>";
        int line = decl.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

        return new MethodMetric(name, typeName, ns, tree.FilePath, line, sloc, parameters,
            cyclomatic, cognitive, Math.Round(volume, 1), mi);
    }

    private TypeMetric BuildTypeMetric(TypeInfo info, int coupling, int children)
    {
        int sloc = 0;
        int wmc = 0;
        int methodCount = 0;
        var mis = new List<double>();

        foreach (var (node, _) in info.Declarations)
        {
            sloc += SourceLines.Sloc(node);
            foreach (var (decl, body) in MemberMethods(node))
            {
                methodCount++;
                int cyclomatic = Complexity.Cyclomatic(body);
                wmc += cyclomatic;
                double volume = Halstead.Volume(body);
                mis.Add(SourceLines.MaintainabilityIndex(volume, cyclomatic, SourceLines.Sloc(decl)));
            }
        }

        int fields = info.Symbol.GetMembers().OfType<IFieldSymbol>()
            .Count(f => !f.IsImplicitlyDeclared);

        int dit = 0;
        var baseType = info.Symbol.BaseType;
        while (baseType is not null)
        {
            dit++;
            baseType = baseType.BaseType;
        }

        int lcom = Lcom4(info);
        double avgMi = mis.Count > 0 ? Math.Round(mis.Average(), 1) : 100.0;

        return new TypeMetric(
            info.Symbol.Name,
            info.Namespace,
            info.Declarations[0].Node.SyntaxTree.FilePath,
            info.Symbol.TypeKind.ToString().ToLowerInvariant(),
            info.IsAbstract,
            sloc,
            methodCount,
            fields,
            wmc,
            dit,
            children,
            coupling,
            lcom,
            avgMi);
    }

    private static IEnumerable<(SyntaxNode Decl, SyntaxNode? Body)> MemberMethods(TypeDeclarationSyntax type)
    {
        foreach (var member in type.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax m:
                    yield return (m, Body(m.Body, m.ExpressionBody));
                    break;
                case ConstructorDeclarationSyntax c:
                    yield return (c, Body(c.Body, c.ExpressionBody));
                    break;
            }
        }
    }

    private static IReadOnlyList<INamedTypeSymbol> ReferencedTypes(TypeInfo info)
    {
        var found = new Dictionary<string, INamedTypeSymbol>();

        void Add(ITypeSymbol? type)
        {
            if (type is not INamedTypeSymbol named) return;
            if (named.TypeKind == TypeKind.Error) return;
            var original = (INamedTypeSymbol)named.OriginalDefinition;
            found[Key(original)] = original;
        }

        foreach (var (node, model) in info.Declarations)
        {
            foreach (var child in node.DescendantNodes())
            {
                Add(model.GetTypeInfo(child).Type);

                var symbol = model.GetSymbolInfo(child).Symbol;
                switch (symbol)
                {
                    case INamedTypeSymbol t:
                        Add(t);
                        break;
                    case IMethodSymbol method:
                        Add(method.ContainingType);
                        break;
                    case IFieldSymbol field:
                        Add(field.ContainingType);
                        break;
                    case IPropertySymbol prop:
                        Add(prop.ContainingType);
                        break;
                }
            }
        }

        return found.Values.ToList();
    }

    private static int Lcom4(TypeInfo info)
    {
        var methods = new List<(ISymbol Symbol, SyntaxNode Body, SemanticModel Model)>();

        foreach (var (node, model) in info.Declarations)
        {
            foreach (var member in node.Members)
            {
                SyntaxNode? body = null;
                ISymbol? symbol = null;
                if (member is MethodDeclarationSyntax m)
                {
                    body = Body(m.Body, m.ExpressionBody);
                    symbol = model.GetDeclaredSymbol(m);
                }
                else if (member is ConstructorDeclarationSyntax c)
                {
                    body = Body(c.Body, c.ExpressionBody);
                    symbol = model.GetDeclaredSymbol(c);
                }
                if (body is not null && symbol is not null)
                    methods.Add((symbol, body, model));
            }
        }

        int n = methods.Count;
        if (n <= 1) return n;

        var indexBySymbol = new Dictionary<ISymbol, int>(SymbolEqualityComparer.Default);
        for (int i = 0; i < n; i++) indexBySymbol[methods[i].Symbol] = i;

        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        void Union(int a, int b) => parent[Find(a)] = Find(b);

        var accessed = new List<HashSet<ISymbol>>(n);

        for (int i = 0; i < n; i++)
        {
            var members = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            var model = methods[i].Model;

            foreach (var node in methods[i].Body.DescendantNodes())
            {
                var target = model.GetSymbolInfo(node).Symbol;
                if (target is null) continue;

                if (target is IFieldSymbol f &&
                    SymbolEqualityComparer.Default.Equals(f.ContainingType, info.Symbol))
                    members.Add(f);
                else if (target is IPropertySymbol p &&
                    SymbolEqualityComparer.Default.Equals(p.ContainingType, info.Symbol))
                    members.Add(p);
                else if (target is IMethodSymbol callee && indexBySymbol.TryGetValue(callee, out int j))
                    Union(i, j);
            }
            accessed.Add(members);
        }

        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (accessed[i].Overlaps(accessed[j]))
                    Union(i, j);

        var roots = new HashSet<int>();
        for (int i = 0; i < n; i++) roots.Add(Find(i));
        return roots.Count;
    }

    private static IReadOnlyList<NamespaceMetric> BuildNamespaceMetrics(
        IEnumerable<TypeInfo> types,
        Dictionary<string, HashSet<string>> edgesFrom)
    {
        var nsByKey = new Dictionary<string, string>();
        var members = new Dictionary<string, HashSet<string>>();
        var counts = new Dictionary<string, int>();
        var abstractCounts = new Dictionary<string, int>();

        foreach (var info in types)
        {
            nsByKey[info.Key] = info.Namespace;
            if (!members.TryGetValue(info.Namespace, out var set))
            {
                set = new HashSet<string>();
                members[info.Namespace] = set;
                counts[info.Namespace] = 0;
                abstractCounts[info.Namespace] = 0;
            }
            set.Add(info.Key);
            counts[info.Namespace]++;
            if (info.IsAbstract) abstractCounts[info.Namespace]++;
        }

        var result = new List<NamespaceMetric>();

        foreach (var ns in members.Keys)
        {
            var inside = members[ns];

            var efferent = new HashSet<string>();
            foreach (var typeKey in inside)
            {
                if (!edgesFrom.TryGetValue(typeKey, out var targets)) continue;
                foreach (var target in targets)
                    if (nsByKey.TryGetValue(target, out var targetNs) && targetNs != ns)
                        efferent.Add(target);
            }

            var afferent = new HashSet<string>();
            foreach (var (source, targets) in edgesFrom)
            {
                if (!nsByKey.TryGetValue(source, out var sourceNs) || sourceNs == ns) continue;
                foreach (var target in targets)
                {
                    if (inside.Contains(target))
                    {
                        afferent.Add(source);
                        break;
                    }
                }
            }

            int ce = efferent.Count;
            int ca = afferent.Count;
            double instability = (ca + ce) == 0 ? 0.0 : (double)ce / (ca + ce);
            double abstractness = counts[ns] == 0 ? 0.0 : (double)abstractCounts[ns] / counts[ns];
            double distance = Math.Abs(abstractness + instability - 1.0);

            result.Add(new NamespaceMetric(
                ns,
                counts[ns],
                abstractCounts[ns],
                Math.Round(abstractness, 2),
                ca,
                ce,
                Math.Round(instability, 2),
                Math.Round(distance, 2)));
        }

        return result.OrderBy(n => n.Name).ToList();
    }

    private static RepoSummary BuildSummary(
        IReadOnlyList<SyntaxTree> trees, int typeCount, IReadOnlyList<MethodMetric> methods)
    {
        int totalSloc = trees.Sum(t => SourceLines.Sloc(t.GetRoot()));

        double avgCyclomatic = methods.Count > 0 ? methods.Average(m => m.Cyclomatic) : 0;
        double avgCognitive = methods.Count > 0 ? methods.Average(m => m.Cognitive) : 0;
        double avgMi = methods.Count > 0 ? methods.Average(m => m.MaintainabilityIndex) : 100;

        return new RepoSummary(
            trees.Count,
            typeCount,
            methods.Count,
            totalSloc,
            Math.Round(avgCyclomatic, 2),
            Math.Round(avgCognitive, 2),
            Math.Round(avgMi, 1),
            methods.Count > 0 ? methods.Max(m => m.Cyclomatic) : 0,
            methods.Count > 0 ? methods.Max(m => m.Cognitive) : 0);
    }

    private List<SyntaxTree> ParseTrees(string path)
    {
        var trees = new List<SyntaxTree>();
        foreach (var file in EnumerateFiles(path))
        {
            string source;
            try { source = File.ReadAllText(file); }
            catch { continue; }
            trees.Add(CSharpSyntaxTree.ParseText(source, path: file));
        }
        return trees;
    }

    private static IEnumerable<string> EnumerateFiles(string path)
    {
        if (File.Exists(path) && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return new[] { path };
        if (!Directory.Exists(path))
            return Array.Empty<string>();

        return Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories)
            .Where(f => !IsExcluded(f));
    }

    private static bool IsExcluded(string file)
    {
        var p = file.Replace('\\', '/');
        if (p.Contains("/bin/") || p.Contains("/obj/") || p.Contains("/.git/")) return true;

        var name = Path.GetFileName(file);
        return name.EndsWith(".g.cs") || name.EndsWith(".g.i.cs")
            || name.EndsWith(".Designer.cs") || name.EndsWith(".AssemblyInfo.cs");
    }

    private static IReadOnlyList<MetadataReference> LoadReferences()
    {
        var refs = new List<MetadataReference>();
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string tpa) return refs;

        foreach (var p in tpa.Split(Path.PathSeparator))
        {
            if (p.Length == 0) continue;
            try { refs.Add(MetadataReference.CreateFromFile(p)); }
            catch { }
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
}
