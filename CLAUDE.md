# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

`codemetrics` is a .NET 10 global tool that points at a C# repository and computes quantitative code-quality metrics (cyclomatic/cognitive complexity, Halstead volume, maintainability index, depth of inheritance, class coupling, LCOM4, and the Robert Martin namespace metrics). It is a single-project console app built on Roslyn (`Microsoft.CodeAnalysis.CSharp`). Package id `Dependably.CodeMetrics`, command name `codemetrics`. Part of the Dependably suite.

## Commands

```bash
dotnet build                          # build
dotnet run -- /path/to/repo           # run without installing (note the -- before args)
dotnet run -- ./src --top 20 --format json

dotnet test CodeMetrics.slnx          # run the xunit suite (tests/CodeMetrics.Tests)
dotnet test --filter ComplexityTests  # run a single test class

dotnet pack -c Release                # produce the nupkg under bin/Release
dotnet tool install --global --add-source ./bin/Release Dependably.CodeMetrics
```

**Restore note:** packages come from the private `dependably` NuGet feed. Fresh shells use the credential stored in the global NuGet config; CI must set `NuGetPackageSourceCredentials_dependably="Username=token;Password=<token>"`. Both projects target **net10.0**.

**Tests** live in `tests/CodeMetrics.Tests` (xunit). They lock metric definitions with hand-computed golden values (`ComplexityTests`, `MetricsTests`), the diagnoses/severity rules (`DiagnosticsTests`), CLI parsing (`CliArgsTests`), config loading (`CodeMetricsConfigTests`), and end-to-end analyzer behavior incl. LCOM4 / coupling / dedup / gate (`AnalyzerTests`). `TestSupport` parses snippets (`Compute`) and runs the analyzer over throwaway temp dirs (`Analyze`). When changing a metric, update the golden value in the matching test and say why. The main project globs `**/*.cs` from the repo root, so `tests/` is excluded via `<Compile Remove="tests/**/*.cs" />` in `CodeMetrics.csproj`. Still worth cross-checking cognitive complexity against SonarQube and DIT/coupling against Visual Studio on a known file.

CLI surface: `codemetrics <path> [--format human|json] [--json <file>] [--top N] [--no-semantic] [--max-degree N] [--no-dedup] [--exclude <glob>] [--fail-on <metric>=<value>] [--config <file>] [--help] [--version]`. Arg parsing is hand-rolled in `Cli.cs` (no library); the first non-flag token is the path. `--format` is `human` (default, `OutputFormat.Human`) or `json`; any unknown `--format` value falls back to `human`. `--no-semantic` skips the compilation (syntactic only, constant memory); `--max-degree` caps parallelism; `--no-dedup` disables byte-identical-file collapsing (on by default); `--exclude` adds skip globs; `--fail-on` makes the process exit 1 (the CI gate BLOCK signal) when a finding breaches a threshold; `--config` points at a `.dependably-check` file (else it is auto-discovered up to the repo root); `--help`/`--version` print and exit 0.

**Exit codes (suite-wide convention):** `0` = ran OK, nothing actionable (clean) — also `--help`/`--version`; `1` = ran OK but a `--fail-on` gate was breached (the CI/hook BLOCK signal); `2` = usage error (unknown/invalid flag, missing/invalid arg value, missing path argument) **or** operational error (bad input path, bad/missing config, or an unexpected exception caught by the top-level guard in `App.Run`). `CliArgs.Parse` returns a `CliParse` (`CliStatus` Ok/Help/Version/UsageError); `App.RunCore` maps each status and the gate/path/config outcomes to these codes.

**Config (`CodeMetricsConfig`)**: the suite-wide `.dependably-check` JSON is loaded in `Program.cs` *before* analysis. codemetrics reads the `common` then `codemetrics` sections for `failOn` (metric→threshold) and `exclude` (globs). **CLI wins**: `--fail-on` overrides a config threshold for the same metric; `--exclude` is additive. Load failures (missing explicit file, malformed JSON) print `config error:` and exit 2 (operational error). Keep `CodeMetricsConfig.FailOnMetrics` in sync with `CliArgs.FailOnMetrics` and the gate metrics in `RepositoryAnalyzer`/`Diagnostics`.

## Architecture

The pipeline is parallel and streaming, across five cooperating pieces:

1. **`Program.cs` / `App.cs`** — entry point. Parses args (`CliArgs`), runs `RepositoryAnalyzer.Analyze(options, methodSink)`, resolves the exit code (gate breach → 1), then finishes JSON and/or renders the human report. JSON is the **shared Dependably finding schema v1** envelope (`tool`/`toolVersion`/`schemaVersion` `"1.0"`/`target`/`summary{scanned,findings,bySeverity,exitCode}`/`findings[]` + a tool-specific `extra`), written through `JsonResultStream` (a `Utf8JsonWriter` per target). The per-method records are **streamed** so the full list is never materialized: each `MethodMetric` is written via the `methodSink` callback into `extra.metrics.Methods` as it is produced; the bounded sections, the `summary`, and the `findings` (= the interpreted diagnoses, mapped to the Finding shape — `severity` on the ladder, `ruleId`=Kind, `category` via `Diagnostics.Category`, `message`=Title+Detail, `location`, `remediation`) are written on `Finish(report, exitCode)`. `findings` is **complete** (never top-N truncated). The full raw metric tables + the run `Meta` stay under `extra` (`extra.metrics.{Methods,Types,Namespaces,Summary}` + `extra.Meta`). The exit code is resolved **before** `Finish` so `summary.exitCode` is the real process code. JSON goes to stdout only with `--format json`; `--json <file>` always writes to disk (status line to stderr); both can be active at once (the sink fans out under a lock). `Begin(toolVersion, target)` opens the envelope through `extra.metrics.Methods`.
2. **`RepositoryAnalyzer.cs`** — the core. Owns the whole analysis and is where almost all real logic lives.
3. **`Complexity.cs` / `Halstead.cs` / `SourceLines.cs`** — pure, stateless metric functions over Roslyn syntax nodes. `Complexity.Compute` returns cyclomatic + cognitive + Halstead in one traversal (`BodyMetrics`); the older `Cyclomatic`/`Cognitive` entry points are thin wrappers over it. They hold no state and don't touch the filesystem.
4. **`Model.cs`** — the immutable record graph. `MethodMetric` / `TypeMetric` / `NamespaceMetric` / `RepoSummary` are the JSON element shapes (adding a metric means adding a field here — append, don't reorder, to keep JSON consumers stable). `AnalysisReport` (`Meta` + summary + `OffenderTables` top-N + types + namespaces + `Diagnoses`) is the **bounded** in-memory result for the console — it deliberately does **not** hold the full method list.
5. **`Diagnostics.cs`** — the interpretation layer. Pure functions: per-metric severity bands (`Cyclomatic`/`Cognitive`/`Maintainability`/`Nesting`/`Lcom4`/`InRepoCoupling`) and a small rules engine (`ForMethod`/`ForType`/`ForNamespace`) that combines metrics into **named** `Diagnosis` records (god-class, fragile-base, complex-hotspot, deep-nesting, long-parameter-list, complex-method, low-cohesion, architectural-rigidity, dispatch-table). `IsTestContext` excludes test code from diagnoses (test classes legitimately have high LCOM4 / broad coupling) — raw metrics still include it. Thresholds live here; tune them here. The shared-schema mappers also live here: `SeverityLadder` (band → `critical`/`high`/`moderate`/`low`/`info`), `Category` (Kind → `complexity`/`cohesion`/`architecture`), `Remediation` (Kind → hint or null), and `Mark` (the human banner, now the ladder vocabulary padded for alignment).
6. **`Reporters.cs`** — `ConsoleReporter` renders `AnalysisReport` for `--format human`: summary (with dedup/mode info from `Meta`), a severity-ranked `DIAGNOSES` section, then severity-annotated method tables and type/namespace tables. Per-finding severity banners use the shared ladder vocabulary (`Diagnostics.Mark` → `critical`/`high`/`moderate`/`low`). The method tables come pre-sorted in `OffenderTables`; type/namespace tables are sorted here. Presentation only; do not compute metrics or thresholds here.

### Two tiers, and the reference-free compilation (the central design choice)

The analyzer splits two tiers that scale very differently — keep this split in mind when touching it:

- **Syntactic tier** (cyclomatic, cognitive, Halstead, SLOC, MI) needs only one file's syntax tree. `AnalyzeSyntactic` (the `--no-semantic` path) parses each file in a `Parallel.ForEach`, measures it, and discards the tree — constant memory, no compilation, scales to effectively unbounded repos.
- **Semantic tier** (class coupling, DIT, LCOM4, namespace numbers) needs cross-file type resolution, so `AnalyzeSemantic` builds **one** `CSharpCompilation` over every tree. References come from `LoadReferences()`, which harvests the tool's own runtime assemblies via `TRUSTED_PLATFORM_ASSEMBLIES` — so it runs on any repo **with no `dotnet restore` step**.

Accuracy consequence (unchanged): syntactic metrics are always exact; type-resolution metrics are exact only for relationships between types defined **inside** the repo and best-effort otherwise (a class deriving from an unrestored `ControllerBase` is invisible past the repo boundary).

**Memory discipline in the semantic tier (do not regress this):** each tree's `SemanticModel` is created inside the parallel body, used to extract compact string/symbol facts into a `TypeData`, and then **released** — models are never stored. The compilation keeps every tree resident (required for cross-file precision; this is the accepted ceiling), but bound-node caches are not pinned. The earlier design stored `SemanticModel`s on every type and held them all to the end, which made the semantic pass OOM/hang on large repos. If you need to surpass the trees-resident ceiling, the deferred path is the partitioned-compilation / name-based symbol-index design (see the README's MSBuildWorkspace note); `--no-semantic` is the escape hatch available today.

### Conventions inside `RepositoryAnalyzer`

- **Type identity is a string key**: `Key(symbol)` = `symbol.OriginalDefinition.ToDisplayString()`. Partial types declared across multiple files collapse into one `TypeData` keyed this way; per-thread `TypeData` are merged (set-once facts adopted, accumulating facts summed/unioned). "Is this type in the repo?" is `inRepo.Contains(key)` — that membership test draws the repo boundary for every cross-type metric.
- **Class coupling's `SpecialType` filter is on the *original definition*** (`named.OriginalDefinition.SpecialType`), so a constructed `IEnumerable<SyntaxToken>` is excluded because its open form `IEnumerable<T>` is a special type. Filtering on the constructed type instead silently over-counts coupling.
- **"Methods" are broader than C# methods**: the method list (and the offender tables/summary) includes methods, constructors (`.ctor` suffix), and local functions. The per-type `WeightedMethods`/MI rollup counts direct member methods + constructors only — driven by `Rollup`, which reuses each method's already-computed metrics (no recompute) and skips local functions.
- **Coupling vs. namespace edges are two different graphs**: `ClassCoupling` counts distinct non-primitive referenced types (incl. external, `SpecialType.None`); `InRepoCoupling` and the namespace afferent/efferent graph (`edgesFrom`) are the in-repo subset (`ReferencedKeys ∩ inRepo`). The in-repo number is the actionable one; diagnoses key off it.
- **LCOM4** is union-find over methods connected when they share a field/property or call each other; result is the connected-component count (1 = cohesive).
- **File filtering** (`IsExcluded`) skips `bin/`, `obj/`, `.git/`, generated files, and the `DefaultExcludes` dir list (`.claude/` worktrees, `node_modules`, `packages`, …) plus any `--exclude` globs. **Dedup** (default on) collapses byte-identical files by SHA-256 — done with a shared concurrent seen-set in the syntactic path (constant memory) and sequentially in `ParseTrees` for the semantic path. This is what stops a repo of N git-worktree copies from inflating every count N×.
- **Diagnoses are collected mid-stream**: method-level findings come from a bounded severity-ranked heap (`_flagged` in `ThreadState`, filled during the parallel pass); type/namespace findings are computed in `Reduce` from the full (O(types)) lists. The `--fail-on` gate is counted the same way (`GateBreaches`) and surfaced via `Meta.GateBreaches` → exit code 1 in `App.cs`.

### Cognitive complexity

`Complexity.Cognitive` follows the SonarSource model and is the metric most likely to drift from a reference. It uses a `CognitiveWalker` that tracks a `nesting` depth: control-flow structures add `1 + nesting` and recurse with `nesting + 1`, `else if` chains add a flat `+1` (handled by `ProcessIf`'s `isElseIf` path), and lambdas/local functions increase nesting without scoring themselves. Logical-operator sequences are scored separately in `LogicalSequences` (one increment per run of same-kind `&&`/`||`). If a known method's cognitive number looks wrong, this walker is the first place to inspect.
