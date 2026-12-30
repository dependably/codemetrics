# Architecture

This document describes how `codemetrics` is put together, for contributors working on the code.

## What this is

`codemetrics` is a .NET global tool that points at a C# repository and computes quantitative
code-quality metrics (cyclomatic/cognitive complexity, Halstead volume, maintainability index,
depth of inheritance, class coupling, LCOM4, and the Robert Martin namespace metrics). It is a
console app built on Roslyn (`Microsoft.CodeAnalysis.CSharp`), with its source under
`src/CodeMetrics/`. Package id `Dependably.CodeMetrics`, command name `codemetrics`.

## Commands

```bash
dotnet build CodeMetrics.slnx                          # build
dotnet run --project src/CodeMetrics -f net10.0 -- /path/to/repo  # run without installing (note the -- before args)
dotnet run --project src/CodeMetrics -f net10.0 -- ./src --top 20 --format json

dotnet test CodeMetrics.slnx                           # run the xunit suite (tests/CodeMetrics.Tests)
dotnet test --filter ComplexityTests                   # run a single test class

dotnet pack src/CodeMetrics/CodeMetrics.csproj -c Release   # produce the nupkg under bin/Release
dotnet tool install --global --add-source ./src/CodeMetrics/bin/Release Dependably.CodeMetrics
```

Both projects multi-target **net8.0;net10.0**.

**Tests** live in `tests/CodeMetrics.Tests` (xunit). They lock metric definitions with
hand-computed golden values (`ComplexityTests`, `MetricsTests`), the diagnoses/severity rules
(`DiagnosticsTests`), CLI parsing (`CliArgsTests`), config loading (`CodeMetricsConfigTests`),
and end-to-end analyzer behavior incl. LCOM4 / coupling / dedup / gate (`AnalyzerTests`).
`TestSupport` parses snippets (`Compute`) and runs the analyzer over throwaway temp dirs
(`Analyze`). When changing a metric, update the golden value in the matching test and say why.
Source globbing is scoped to `src/CodeMetrics/`, so the tests are compiled only by their own
project (`tests/CodeMetrics.Tests`) and never pulled into the tool build. Still worth
cross-checking cognitive complexity against SonarQube and DIT/coupling against Visual Studio on a
known file.

CLI surface: `codemetrics <path> [--format human|json] [--json <file>] [--top N] [--no-semantic]
[--max-degree N] [--no-dedup] [--exclude <glob>] [--fail-on <key>=<value>] [--config <file>]
[--help] [--version]`. Arg parsing is hand-rolled in `Cli.cs` (no library); the first non-flag
token is the path. `--format` is `human` (default, `OutputFormat.Human`) or `json`; any unknown
`--format` value falls back to `human`. `--no-semantic` skips the compilation (syntactic only,
constant memory); `--max-degree` caps parallelism; `--no-dedup` disables byte-identical-file
collapsing (on by default); `--exclude` adds skip globs; `--config` points at a
`.dependably` file (`.dependably-check` is the deprecated alias filename; else it is auto-discovered
up to the repo root); `--help`/`--version` print and exit 0.

**`--fail-on` (the unified gate)** is repeatable `key=value` and makes the process exit 1 (the CI
gate BLOCK signal) when any rule trips. Two forms parse through the same `CliArgs.TryParseFailOn`:
**`severity=<critical|high|moderate|low|info>`** (gate on interpreted diagnosis severity - trips
when any `Diagnosis.Severity` maps at-or-above the level via the canonical ladder, `info` = floor;
counted in `RepositoryAnalyzer.CountSeverityGateBreaches`, parked on `CliOptions.FailOnSeverity`
as a `Severity?`) and **`<metric>=<number>`** (the existing per-metric threshold:
`cyclomatic|cognitive|nesting|lcom4|coupling` fail-above, `mi` fail-below; into
`CliOptions.FailOn`). The forms compose (give both; either tripping fails). A bad severity level
or unknown metric is a usage error (exit 2). No `--fail-on` = no gating.

**Exit codes:** `0` = ran OK, nothing actionable (clean) - also `--help`/`--version`; `1` = ran OK
but a `--fail-on` gate was breached (the CI/hook BLOCK signal); `2` = usage error (unknown/invalid
flag, missing/invalid arg value, missing path argument) **or** operational error (bad input path,
bad/missing config, or an unexpected exception caught by the top-level guard in `App.Run`).
`CliArgs.Parse` returns a `CliParse` (`CliStatus` Ok/Help/Version/UsageError); `App.RunCore` maps
each status and the gate/path/config outcomes to these codes.

**Config (`CodeMetricsConfig`)**: the shared, suite-wide `.dependably` JSON (spec v1;
`docs/dependably-config-spec.md` in the [Dependably spec
repository](https://gitlab.northwardlabs.ca/moonlitlabs/dependably-spec)) is loaded in `App.ApplyConfig` *before*
analysis, discovered by walking up from the target to the repo boundary (`--config` bypasses
discovery). `.dependably-check` is the **deprecated alias filename** (still read, emits a
`DEPRECATED_FILENAME` warning; `.dependably` wins when both are present -> `BOTH_FILES_PRESENT`).
codemetrics reads the `common` then `codemetrics` sections (no ecosystem alias):

- **`rules`** (metric -> `["error"|"warn"|"off", { "max"|"min": N }]`): the per-metric threshold
  gate. Every metric uses `max` (fail-above) except `mi` (`min`, fail-below); `off` clears an
  inherited gate. common is applied first, then codemetrics overrides per metric id.
- **legacy `failOn.<metric>: N`** is a deprecated alias for the equivalent `rules` entry
  (`DEPRECATED_KEY`; canonical `rules` wins for the same metric).
- **`failOn.severity`** mirrors the CLI `--fail-on severity=` (shared `CliArgs.ParseFailOnSeverity`,
  surfaced as `CodeMetricsConfig.FailOnSeverity`).
- **`exclude`** (globs, unioned with the CLI `--exclude`).
- **`exceptions`** (spec §6): grandfather specific metric violations. Applicable selectors are
  `path`/`symbol`/`id` (**not** `package`); parsed strict in the own section, tolerant in `common`.
  Parsed via `DependablyExceptions` (a reference-parity port), applied in the diagnosis pipeline by
  `ExceptionApplier`.

**CLI wins**: `--fail-on` overrides a config threshold/severity (`App.ApplyConfig`:
`options.FailOnSeverity ?? config.FailOnSeverity`); `--exclude` is additive. Validation errors carry
a stable `DependablyConfigException.Code` (`CONFIG_SHAPE`, `CONFIG_VERSION`, `INVALID_SEVERITY`,
`INVALID_RULE_OPTIONS`, `INVALID_FAIL_ON`, `EXCEPTION_*`, `UNKNOWN_RULE`); an unknown key inside the
`codemetrics` section warns (`UNKNOWN_KEY`), while one inside `common` is ignored because it may
belong to a sibling tool, as an unknown rule id in `common` already is. An unknown top-level section
is ignored. All warnings/notices go
to stderr (never gating). Load/validation failures print `config error:` and exit 2 (operational).
Keep `CodeMetricsConfig.MetricRules` in sync with `CliArgs.FailOnMetrics` (the severity ladder is
shared, not duplicated) and the gate metrics in `RepositoryAnalyzer`/`Diagnostics`.

## Pipeline

The pipeline is parallel and streaming, across six cooperating pieces:

1. **`Program.cs` / `App.cs`** - entry point. Parses args (`CliArgs`), runs
   `RepositoryAnalyzer.Analyze(options, methodSink)`, resolves the exit code (gate breach -> 1),
   then finishes JSON and/or renders the human report. JSON is the shared finding schema v1
   envelope (`tool`/`toolVersion`/`schemaVersion` `"1.0"`/`target`/`summary{scanned,findings,
   bySeverity,exitCode}`/`findings[]` + a tool-specific `extra`), written through
   `JsonResultStream` (a `Utf8JsonWriter` per target). The per-method records are **streamed** so
   the full list is never materialized: each `MethodMetric` is written via the `methodSink`
   callback into `extra.metrics.Methods` as it is produced; the bounded sections, the `summary`,
   and the `findings` (= the interpreted diagnoses, mapped to the Finding shape - `severity` on the
   ladder, `ruleId`=Kind, `category` via `Diagnostics.Category`, `message`=Title+Detail,
   `location`, `remediation`, plus a constant `suppressed`/`suppressedBy` pair - exceptions apply to
   metric threshold violations, which are gate inputs rather than emitted findings, so the
   suppressible unit and the reported unit are different objects and `suppressed` is always `false`;
   this is a recorded divergence from §6 of the shared schema, in the §8 divergence table of
   `docs/finding-schema.md` in the spec repository) are written on
   `Finish(report, exitCode)`. `findings` is **complete**
   (never top-N truncated). The full raw metric tables + the run `Meta` stay under `extra`
   (`extra.metrics.{Methods,Types,Namespaces,Summary}` + `extra.Meta`). The exit code is resolved
   **before** `Finish` so `summary.exitCode` is the real process code. JSON goes to stdout only
   with `--format json`; `--json <file>` always writes to disk (status line to stderr); both can be
   active at once (the sink fans out under a lock). `Begin(toolVersion, target)` opens the envelope
   through `extra.metrics.Methods`.
2. **`RepositoryAnalyzer.cs`** - the core. Owns the whole analysis and is where almost all real
   logic lives.
3. **`Complexity.cs` / `Halstead.cs` / `SourceLines.cs`** - pure, stateless metric functions over
   Roslyn syntax nodes. `Complexity.Compute` returns cyclomatic + cognitive + Halstead in one
   traversal (`BodyMetrics`); the older `Cyclomatic`/`Cognitive` entry points are thin wrappers
   over it. They hold no state and don't touch the filesystem.
4. **`Model.cs`** - the immutable record graph. `MethodMetric` / `TypeMetric` / `NamespaceMetric` /
   `RepoSummary` are the JSON element shapes (adding a metric means adding a field here - append,
   don't reorder, to keep JSON consumers stable). `AnalysisReport` (`Meta` + summary +
   `OffenderTables` top-N + types + namespaces + `Diagnoses`) is the **bounded** in-memory result
   for the console - it deliberately does **not** hold the full method list.
   **`MethodMetric.File`/`TypeMetric.File` are stored repo-relative to the analysis root** (via
   `RepositoryAnalyzer.RelativePath`), so `extra.metrics.*[].File` in the JSON is portable across
   checkouts; the Finding `location` was already `Path.GetFileName`-reduced and is unchanged. This
   is also why `IsExcluded`/`IsTestContext` match the **repo-relative** path - a `/test/` or
   `/packages/` segment in an ancestor directory above the root no longer suppresses the whole repo.
5. **`Diagnostics.cs`** - the interpretation layer. Pure functions: per-metric severity bands
   (`Cyclomatic`/`Cognitive`/`Maintainability`/`Nesting`/`Lcom4`/`InRepoCoupling`/`Depth`) and a
   small rules engine (`ForMethod`/`ForType`/`ForNamespace`) that combines metrics into **named**
   `Diagnosis` records (god-class, hub, fragile-base, complex-hotspot, deep-nesting,
   long-parameter-list, complex-method, low-cohesion, architectural-rigidity, dispatch-table). `hub`
   (Hub / high fan-out) is the lower-severity companion to `god-class`: a type with high in-repo
   fan-out but small weighted-method work (a DI/startup facade or composition root), named so it is
   not left implicit or mislabeled a god class.
   `IsTestContext` excludes test code from diagnoses (test classes legitimately have high LCOM4 /
   broad coupling) - raw metrics still include it. Thresholds live here; tune them here. The
   shared-schema mappers also live here: `SeverityLadder` (band ->
   `critical`/`high`/`moderate`/`low`/`info`), `Category` (Kind ->
   `complexity`/`cohesion`/`architecture`), `Remediation` (Kind -> hint or null), and `Mark` (the
   human banner, the ladder vocabulary padded for alignment).
6. **`Reporters.cs`** - `ConsoleReporter` renders `AnalysisReport` for `--format human`: summary
   (with dedup/mode info from `Meta`), a severity-ranked `DIAGNOSES` section, then
   severity-annotated method tables and type/namespace tables. Per-finding severity banners use the
   shared ladder vocabulary (`Diagnostics.Mark` -> `critical`/`high`/`moderate`/`low`), on the
   type-metric tables (coupling / cohesion / depth-of-inheritance) as well as the method tables. A
   worst-offenders table whose top (worst) row is still below its metric's flag threshold is
   suppressed to a single `max <metric> <value> - <note>` line instead of a noisy all-clean list
   (e.g. an all-`2` depth-of-inheritance table collapses to `max DIT 2 - no inheritance-depth
   findings`). The method tables come pre-sorted in `OffenderTables`; type/namespace tables are sorted here. Presentation
   only; do not compute metrics or thresholds here.

## Two tiers, and the reference-free compilation (the central design choice)

The analyzer splits two tiers that scale very differently - keep this split in mind when touching
it:

- **Syntactic tier** (cyclomatic, cognitive, Halstead, SLOC, MI) needs only one file's syntax
  tree. `AnalyzeSyntactic` (the `--no-semantic` path) parses each file in a `Parallel.ForEach`,
  measures it, and discards the tree - constant memory, no compilation, scales to effectively
  unbounded repos.
- **Semantic tier** (class coupling, DIT, LCOM4, namespace numbers) needs cross-file type
  resolution, so `AnalyzeSemantic` builds **one** `CSharpCompilation` over every tree. References
  come from `LoadReferences()`, which harvests the tool's own runtime assemblies via
  `TRUSTED_PLATFORM_ASSEMBLIES` - so it runs on any repo **with no `dotnet restore` step**.

Accuracy consequence (unchanged): syntactic metrics are always exact; type-resolution metrics are
exact only for relationships between types defined **inside** the repo and best-effort otherwise (a
class deriving from an unrestored `ControllerBase` is invisible past the repo boundary).

**Memory discipline in the semantic tier (do not regress this):** each tree's `SemanticModel` is
created inside the parallel body, used to extract compact string/symbol facts into a `TypeData`,
and then **released** - models are never stored. The compilation keeps every tree resident
(required for cross-file precision; this is the accepted ceiling), but bound-node caches are not
pinned. The earlier design stored `SemanticModel`s on every type and held them all to the end,
which made the semantic pass OOM/hang on large repos. If you need to surpass the trees-resident
ceiling, the deferred path is the partitioned-compilation / name-based symbol-index design (or an
`MSBuildWorkspace` loader over a restored solution); `--no-semantic` is the escape hatch available
today.

## Conventions inside `RepositoryAnalyzer`

- **Type identity is a string key**: `Key(symbol)` = `symbol.OriginalDefinition.ToDisplayString()`.
  Partial types declared across multiple files collapse into one `TypeData` keyed this way;
  per-thread `TypeData` are merged (set-once facts adopted, accumulating facts summed/unioned). "Is
  this type in the repo?" is `inRepo.Contains(key)` - that membership test draws the repo boundary
  for every cross-type metric.
- **Class coupling's `SpecialType` filter is on the *original definition*** (`named.
  OriginalDefinition.SpecialType`), so a constructed `IEnumerable<SyntaxToken>` is excluded because
  its open form `IEnumerable<T>` is a special type. Filtering on the constructed type instead
  silently over-counts coupling.
- **"Methods" are broader than C# methods**: the method list (and the offender tables/summary)
  includes methods, constructors (`.ctor` suffix), and local functions. The per-type
  `WeightedMethods`/MI rollup counts direct member methods + constructors only - driven by
  `Rollup`, which reuses each method's already-computed metrics (no recompute) and skips local
  functions.
- **Coupling vs. namespace edges are two different graphs**: `ClassCoupling` counts distinct
  non-primitive referenced types (incl. external, `SpecialType.None`); `InRepoCoupling` and the
  namespace afferent/efferent graph (`edgesFrom`) are the in-repo subset (`ReferencedKeys`
  intersected with `inRepo`). The in-repo number is the actionable one; diagnoses key off it.
- **LCOM4** is union-find over methods connected when they share a field/property (their own, or an
  instance field/property inherited from a base class the compilation resolves) or call each
  other; result is the connected-component count (1 = cohesive).
- **File filtering** (`IsExcluded`) skips `bin/`, `obj/`, `.git/`, generated files, and the
  `DefaultExcludes` dir list (`.claude/` worktrees, `node_modules`, `packages`, ...) plus any
  `--exclude` globs. **Dedup** (default on) collapses byte-identical files by SHA-256 - done with a
  shared concurrent seen-set in the syntactic path (constant memory) and sequentially in
  `ParseTrees` for the semantic path. This is what stops a repo of N git-worktree copies from
  inflating every count N times.
- **Diagnoses are collected mid-stream**: method-level findings come from a bounded severity-ranked
  heap (`_flagged` in `ThreadState`, filled during the parallel pass); type/namespace findings are
  computed in `Reduce` from the full (O(types)) lists. The `--fail-on` gate is counted the same way
  (`GateBreaches`) and surfaced via `Meta.GateBreaches` -> exit code 1 in `App.cs`.

## Cognitive complexity

`Complexity.Cognitive` follows the SonarSource model and is the metric most likely to drift from a
reference. It uses a `CognitiveWalker` that tracks a `nesting` depth: control-flow structures add
`1 + nesting` and recurse with `nesting + 1`, `else if` chains add a flat `+1` (handled by
`ProcessIf`'s `isElseIf` path), and lambdas/local functions increase nesting without scoring
themselves. Logical-operator sequences are scored separately in `LogicalSequences` (one increment
per run of same-kind `&&`/`||`). If a known method's cognitive number looks wrong, this walker is
the first place to inspect.
