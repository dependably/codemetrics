# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

`codemetrics` is a .NET 8 global tool that points at a C# repository and computes quantitative code-quality metrics (cyclomatic/cognitive complexity, Halstead volume, maintainability index, depth of inheritance, class coupling, LCOM4, and the Robert Martin namespace metrics). It is a single-project console app built on Roslyn (`Microsoft.CodeAnalysis.CSharp`). Package id `MoonLitLabs.CodeMetrics`, command name `codemetrics`.

## Commands

```bash
dotnet build                          # build
dotnet run -- /path/to/repo           # run without installing (note the -- before args)
dotnet run -- ./src --top 20 --format json

dotnet pack -c Release                # produce the nupkg under bin/Release
dotnet tool install --global --add-source ./bin/Release MoonLitLabs.CodeMetrics
```

There is **no test project** and no lint config — the tool is validated by running it against a known file and comparing against SonarQube (cognitive complexity) and Visual Studio Code Metrics (DIT, class coupling). When changing a metric walker, re-run the tool on a small representative `.cs` file and check the number against those references before assuming it is correct.

CLI surface: `codemetrics <path> [--format console|json] [--json <file>] [--top N]`. Arg parsing is hand-rolled in `Cli.cs` (no library); the first non-flag token is the path.

## Architecture

The pipeline is linear and lives in five cooperating pieces:

1. **`Program.cs`** — entry point. Parses args (`CliArgs`), runs `RepositoryAnalyzer.Analyze(path)`, then emits JSON and/or the console report. JSON goes to stdout only with `--format json`; `--json <file>` always writes to disk (status line to stderr).
2. **`RepositoryAnalyzer.cs`** — the core. Owns the whole analysis and is where almost all real logic lives.
3. **`Complexity.cs` / `Halstead.cs` / `SourceLines.cs`** — pure, stateless metric functions over Roslyn syntax nodes. Each takes a node and returns a number; they hold no state and don't touch the filesystem.
4. **`Model.cs`** — the immutable record graph (`MethodMetric`, `TypeMetric`, `NamespaceMetric`, `RepoSummary`, `AnalysisResult`) that is both the in-memory result and the JSON schema. Adding a metric means adding a field here.
5. **`Reporters.cs`** — `ConsoleReporter` renders `AnalysisResult` into the summary + worst-offender tables. Presentation only; do not compute metrics here.

### The reference-free compilation (the central design choice)

`RepositoryAnalyzer.Analyze` parses every `.cs` file under the path into syntax trees, then builds **one** `CSharpCompilation` over all of them. References come from `LoadReferences()`, which harvests the tool's own runtime assemblies via the `TRUSTED_PLATFORM_ASSEMBLIES` AppContext data — so it runs on any repo **with no `dotnet restore` step**. This is deliberate and has a direct accuracy consequence you must keep in mind when touching type-resolution logic:

- **Purely syntactic metrics are always exact**: cyclomatic, cognitive, Halstead, SLOC, maintainability index. These only walk the syntax tree.
- **Type-resolution metrics are exact only for relationships between types defined inside the repo**, and best-effort otherwise: class coupling, depth of inheritance, LCOM4, namespace instability/abstractness. A class deriving from an unrestored external base (e.g. `ControllerBase`) has an inheritance chain that is invisible past the repo boundary.

The README's "Possible next step" documents the alternative (MSBuildWorkspace over a restored solution) and why it isn't the default. Don't "fix" the reference-free mode into requiring restore without understanding that trade-off.

### Conventions inside `RepositoryAnalyzer`

- **Type identity is a string key**: `Key(symbol)` = `symbol.OriginalDefinition.ToDisplayString()`. Partial types declared across multiple files collapse into one `TypeInfo` keyed this way, accumulating all their declarations. "Is this type in the repo?" is `inRepo.Contains(key)` against the set of declared keys — that membership test is what draws the repo boundary for every cross-type metric.
- **"Methods" are broader than C# methods**: the method list includes methods, constructors (`.ctor` suffix), and local functions. Per-type `WeightedMethods`/MI averaging counts methods + constructors only (see `MemberMethods`).
- **Coupling vs. namespace edges are two different graphs**: `ClassCoupling` counts distinct non-primitive referenced types (incl. external, `SpecialType.None`); the namespace afferent/efferent graph (`edgesFrom`) only contains in-repo edges. Keep them distinct.
- **LCOM4** is union-find over methods connected when they share a field/property or call each other; result is the connected-component count (1 = cohesive).
- **File filtering** (`IsExcluded`) skips `bin/`, `obj/`, `.git/`, and generated files (`*.g.cs`, `*.g.i.cs`, `*.Designer.cs`, `*.AssemblyInfo.cs`).

### Cognitive complexity

`Complexity.Cognitive` follows the SonarSource model and is the metric most likely to drift from a reference. It uses a `CognitiveWalker` that tracks a `nesting` depth: control-flow structures add `1 + nesting` and recurse with `nesting + 1`, `else if` chains add a flat `+1` (handled by `ProcessIf`'s `isElseIf` path), and lambdas/local functions increase nesting without scoring themselves. Logical-operator sequences are scored separately in `LogicalSequences` (one increment per run of same-kind `&&`/`||`). If a known method's cognitive number looks wrong, this walker is the first place to inspect.
