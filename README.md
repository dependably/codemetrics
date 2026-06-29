# codemetrics

A command line tool that points at a C# repository and computes the quantitative code quality metrics: cyclomatic complexity, cognitive complexity, Halstead volume, maintainability index, depth of inheritance, number of children, class coupling, lack of cohesion (LCOM4), and the Robert Martin namespace metrics (abstractness, instability, distance from the main sequence).

It is built on Roslyn and runs as a .NET global tool.

## How it works

The tool parses every `.cs` file under the path and builds a single Roslyn compilation with best effort references to the runtime base class library. This means it runs on any repository with no restore step.

Two tiers of accuracy follow from that choice:

Purely syntactic metrics are always exact regardless of whether the repo restores: cyclomatic, cognitive, Halstead, source lines, and maintainability index.

Metrics that need type resolution are exact for relationships between types that live inside the repo, and best effort for external types that are not restored: class coupling, depth of inheritance, LCOM4, and the namespace instability and abstractness numbers. If a class derives from an external base such as `ControllerBase`, the inheritance chain beyond the repo boundary is not visible. For full cross assembly accuracy, run the tool against a checkout whose dependencies are restored, or extend it with the MSBuildWorkspace loader noted at the bottom.

## Build and install

Once published to nuget.org, install it as a global tool:

```
dotnet tool install --global Dependably.CodeMetrics
```

The package is not yet on nuget.org. Until then, build and install it from source. From the project folder:

```
dotnet pack -c Release
dotnet tool install --global --add-source ./bin/Release Dependably.CodeMetrics
```

Or run it without installing:

```
dotnet run -- /path/to/repo
```

To update or remove the installed tool:

```
dotnet tool update --global --add-source ./bin/Release Dependably.CodeMetrics
dotnet tool uninstall --global Dependably.CodeMetrics
```

## Usage

```
codemetrics <path> [--format human|json] [--json <file>] [--top N] [--no-semantic]
            [--max-degree N] [--no-dedup] [--exclude <glob>] [--fail-on <key>=<value>]
            [--config <file>] [--help] [--version]
```

`--help` prints this usage and `--version` prints the tool version; both exit 0.

The analysis runs in parallel and streams its per method output, so it stays fast and flat on memory as repositories grow. `--max-degree` caps the worker count, which defaults to the number of processors.

The semantic metrics need a single compilation over every file, so that pass keeps all parsed files in memory. For very large repositories `--no-semantic` skips the compilation entirely and emits only the syntactic metrics (cyclomatic, cognitive, Halstead, source lines, maintainability index), which runs in constant memory with no upper bound on repository size. The type and namespace tables are empty in that mode.

Byte-identical files are collapsed by default so that vendored copies and git worktrees do not multiply every finding; pass `--no-dedup` to keep them. Build output, `.git`, `node_modules`, and nested checkouts under `.claude` are skipped automatically, and `--exclude <glob>` skips more (repeatable; a pattern with no wildcard matches as a substring, so `--exclude /test/` drops a whole tree).

`--fail-on <key>=<value>` turns the tool into a CI gate: the process exits 1 when any finding breaches the rule. Repeatable, and the two forms compose (give both and either tripping fails the run). By default — no `--fail-on` — codemetrics never gates.

- **`--fail-on severity=<level>`** — the unified gate shared across the Dependably suite. Trips when any interpreted diagnosis has severity at or above `<level>`, one of `critical`, `high`, `moderate`, `low`, `info` (the canonical severity ladder; `info` trips on any diagnosis). Test code is excluded from diagnoses, so it never trips the gate.
- **`--fail-on <metric>=<value>`** — the per-metric threshold gate. The metric is one of `cyclomatic`, `cognitive`, `nesting`, `lcom4`, `coupling` (fail above the value) or `mi` (fail below it).

### Exit codes

codemetrics follows the Dependably suite-wide exit-code convention:

| Code | Meaning |
| ---- | ------- |
| `0`  | Ran OK, nothing actionable found (clean). Also `--help` and `--version`. |
| `1`  | Ran OK, but a `--fail-on` gate was breached — the CI/hook **BLOCK** signal. |
| `2`  | Usage error (unknown/invalid flag, missing or invalid argument, no path) **or** operational error (bad input path, bad/missing config, or an unexpected internal failure). |

Gate thresholds and excludes can also be set once in a `.dependably-check` file (the config shared across the Dependably suite) instead of repeating flags. codemetrics reads the `codemetrics` section; the file is auto-discovered by walking up from the analyzed path to the repo root, or pointed at with `--config <file>`. Command-line flags win: `--fail-on` overrides a threshold for the same metric, and `--exclude` adds to the configured globs.

```json
{
  "codemetrics": {
    "failOn":  { "cyclomatic": 25, "cognitive": 30, "coupling": 20, "mi": 20 },
    "exclude": ["**/Generated/**", "Migrations"]
  }
}
```

Examples:

```
codemetrics ./src
codemetrics ./src --top 20
codemetrics ./src --json metrics.json
codemetrics ./src --format json > metrics.json
codemetrics ./huge-monorepo --no-semantic --json metrics.json
codemetrics ./src --fail-on cyclomatic=25 --fail-on mi=20
codemetrics ./src --fail-on severity=high
codemetrics ./src --fail-on severity=high --fail-on cyclomatic=15
```

The human view (`--format human`, the default) prints a repository summary, a severity-ranked **diagnoses** section, then worst offender tables (methods by cyclomatic, methods by cognitive, methods by lowest maintainability index, types by class coupling shown as in-repo/total, types by LCOM4, types by depth of inheritance) and a namespace table. Per-finding severity is rendered with the shared ladder vocabulary (`critical` / `high` / `moderate` / `low`).

`--format json` emits the **shared Dependably finding schema v1** envelope on stdout (one JSON object; status lines go to stderr) so any of the suite's tools can be parsed the same way:

```json
{
  "tool": "codemetrics",
  "toolVersion": "0.1.0",
  "schemaVersion": "1.0",
  "target": "./src",
  "extra": { "metrics": { "Methods": [ ... ], "Types": [ ... ], "Namespaces": [ ... ], "Summary": { ... } },
             "Meta": { "SemanticEnabled": true, "FilesAnalyzed": 42, "GateBreaches": 0, ... } },
  "summary": { "scanned": 42, "findings": 3,
               "bySeverity": { "critical": 0, "high": 1, "moderate": 2, "low": 0, "info": 0 },
               "exitCode": 0 },
  "findings": [
    { "severity": "high", "ruleId": "god-class", "category": "cohesion",
      "message": "God class: in-repo coupling 31, LCOM4 6, 14 methods, WMC 88",
      "location": { "file": "OrderService.cs", "line": null, "column": null },
      "remediation": "Split responsibilities into smaller, focused types." }
  ]
}
```

`findings[]` is the interpreted **diagnoses** mapped to the shared Finding shape, and is always **complete** (never truncated like the human offender tables). `summary.findings == findings.length` and `summary.exitCode` is the real process exit code. The full per-method / per-type / per-namespace metric tables and the run `Meta` block are preserved verbatim under `extra` — the raw numbers a metrics tool exists to produce, for piping into a dashboard.

Diagnoses are the tool's interpreted conclusions: rather than only ranking raw numbers, it combines metrics into named findings — *god class* (high in-repo coupling and low cohesion), *fragile base class* (complex and widely inherited), *unmaintainable hotspot*, *deeply nested method*, *low cohesion*, and *architectural rigidity* (a concrete, heavily depended-on namespace far from the main sequence). Each finding carries a severity on the shared ladder (`low` / `moderate` / `high` / `critical`). Test code is detected and excluded from diagnoses so its naturally high LCOM4 and broad coupling do not drown out production findings; its raw metrics still appear in the tables.

## Configuration (`.dependably-check`)

codemetrics reads project-level defaults from a repo-root `.dependably-check` JSON file (shared
across the Dependably suite), discovered by walking up from the analysis target to the repo
boundary, or passed explicitly with `--config <file>`. CLI options merge over the file:
`--fail-on` overrides a config threshold for the same metric, and `--exclude` adds to the
config's globs.

```json
{
  "codemetrics": {
    "failOn":  { "cyclomatic": 25, "cognitive": 30, "nesting": 5, "lcom4": 4, "coupling": 20, "mi": 20 },
    "exclude": ["**/Generated/**", "Migrations"]
  }
}
```

This lets a repo commit its CI gate thresholds instead of repeating `--fail-on` flags.

## What each metric means

Cyclomatic complexity counts independent paths through a method. Start at 1, add 1 for each `if`, loop, `case` label, `catch`, ternary, switch expression arm, and each `&&` or `||`.

Cognitive complexity follows the SonarSource model: it rewards linear code and penalizes nested control flow, so deeply nested branches cost more than flat ones. Else if chains add a flat increment without piling on nesting.

Halstead volume is computed from operator and operand token counts. It is a heuristic in C# and is used mainly to feed the maintainability index.

Maintainability index uses the Visual Studio normalized formula scaled to 0 through 100, from Halstead volume, cyclomatic complexity, and source lines. Source lines here are physical lines with blanks, comment only lines, and lone brace lines removed, which differs slightly from the Visual Studio count based on intermediate language, so expect the same ballpark rather than identical numbers.

Depth of inheritance is the length of the base type chain. Number of children counts subclasses found inside the repo. Class coupling is the count of distinct non primitive types a class references.

LCOM4 measures cohesion by building a graph of methods connected when they share a field or call each other, then counting connected components. A value of 1 means the class hangs together. A value above 1 suggests it is doing several unrelated jobs and may want splitting.

The namespace block reports afferent coupling (who depends on you), efferent coupling (who you depend on), instability I equal to Ce over Ca plus Ce, abstractness A equal to abstract types over total types, and distance from the main sequence D equal to the absolute value of A plus I minus 1. High D flags namespaces that are either rigid and concrete or useless and abstract.

## Validating the numbers

You already run SonarQube and Visual Studio Code Metrics. Point all three at the same small file to sanity check cognitive complexity against SonarQube and depth of inheritance and class coupling against Visual Studio. The cognitive walker aims to match the SonarSource specification, so any drift on a known method is the first thing to inspect.

## Possible next step

For accurate cross assembly metrics on real solutions, add a loader that opens a `.sln` or `.csproj` through `Microsoft.Build.Locator` and `MSBuildWorkspace` and feeds the resulting compilations into the same metric code. That path requires a restored repository and the MSBuild packages, which is why the default here is the reference free file mode that runs anywhere.
