# codemetrics

Compute C# code-quality metrics from one command. Built on Roslyn, it runs on any
repository with no `dotnet restore` step.

## What it measures

- Cyclomatic and cognitive complexity, Halstead volume, maintainability index (per method)
- Depth of inheritance, class coupling, LCOM4 cohesion (per type)
- The Robert Martin namespace metrics: abstractness, instability, distance

On top of the raw numbers it emits **diagnoses**: interpreted findings that combine several
metrics into named problems (god class, fragile base class, unmaintainable hotspot, deep
nesting, low cohesion, architectural rigidity), each carrying a severity you can rank and gate on.

## Install

```
dotnet tool install --global Dependably.CodeMetrics
```

Or build from source:

```
dotnet pack src/CodeMetrics/CodeMetrics.csproj -c Release
dotnet tool install --global --add-source ./src/CodeMetrics/bin/Release Dependably.CodeMetrics
```

## Usage

```
codemetrics <path> [--format human|json] [--json <file>] [--top N] [--no-semantic]
            [--max-degree N] [--no-dedup] [--exclude <glob>] [--fail-on <key>=<value>]
            [--config <file>] [--help] [--version]

codemetrics ./src
codemetrics ./src --format json
codemetrics ./src --fail-on severity=high
```

To run from source without installing: `dotnet run --project src/CodeMetrics -f net10.0 -- ./src`.

## Options

| Flag | Effect |
| ---- | ------ |
| `--format human\|json` | Output format; `human` (default) or the shared JSON envelope. |
| `--json <file>` | Also write the JSON envelope to a file (status line to stderr). |
| `--top N` | Rows to show per offender table in the human report. |
| `--no-semantic` | Skip the compilation; emit only syntactic metrics in constant memory. |
| `--max-degree N` | Cap worker parallelism (defaults to processor count). |
| `--no-dedup` | Keep byte-identical files instead of collapsing them (on by default). |
| `--exclude <glob>` | Skip more paths (repeatable, additive to the built-in excludes). |
| `--fail-on <key>=<value>` | CI gate: exit 1 when a rule trips (see below). |
| `--config <file>` | Point at a `.dependably-check` file (else auto-discovered). |

## CI gating and exit codes

`--fail-on` turns codemetrics into a CI gate. It is repeatable and the two forms compose:
`--fail-on severity=<level>` trips when any diagnosis is at or above `<level>` (`critical`,
`high`, `moderate`, `low`, `info`); `--fail-on <metric>=<value>` trips on a raw threshold
(`cyclomatic`, `cognitive`, `nesting`, `lcom4`, `coupling` fail above; `mi` fails below).

| Code | Meaning |
| ---- | ------- |
| `0` | Ran OK, nothing actionable (clean). Also `--help` and `--version`. |
| `1` | Ran OK, but a `--fail-on` gate was breached (the CI BLOCK signal). |
| `2` | Usage error (bad flag/argument, no path) or operational error (bad path/config). |

Gate thresholds and excludes can live in a `.dependably-check` file (auto-discovered by
walking up to the repo root, or passed with `--config`) instead of repeating flags. CLI flags
win; `--exclude` is additive.

```json
{
  "codemetrics": {
    "failOn":  { "severity": "high", "cyclomatic": 25, "coupling": 20, "mi": 20 },
    "exclude": ["**/Generated/**", "Migrations"]
  }
}
```

## Output

The human report (default) prints a repository summary, a severity-ranked diagnoses section,
then worst-offender tables for methods, types, and namespaces. `--format json` emits a single
JSON object on stdout:

```json
{
  "tool": "codemetrics", "toolVersion": "0.1.0", "schemaVersion": "1.0", "target": "./src",
  "summary": { "scanned": 42, "findings": 3,
               "bySeverity": { "critical": 0, "high": 1, "moderate": 2, "low": 0, "info": 0 },
               "exitCode": 0 },
  "findings": [ { "severity": "high", "ruleId": "god-class", "category": "cohesion",
    "message": "God class: coupling 31, LCOM4 6, 14 methods",
    "location": { "file": "OrderService.cs", "line": null } } ],
  "extra": { "metrics": { "Methods": [], "Types": [] }, "Meta": {} }
}
```

`findings` is complete (never truncated); the full raw metric tables live under `extra`.

## Accuracy

codemetrics parses every `.cs` file and builds one Roslyn compilation with best-effort
references to the runtime base class library, so it needs no restore. Syntactic metrics
(cyclomatic, cognitive, Halstead, source lines, maintainability index) are always exact.
Type-resolution metrics (class coupling, depth of inheritance, LCOM4, namespace numbers) are
exact for types inside the repo and best-effort otherwise: a class deriving from an external
base such as `ControllerBase` is invisible past the repo boundary. Use `--no-semantic` to skip
the compilation on very large repos. Cognitive complexity follows the SonarSource model; DIT
and class coupling match Visual Studio Code Metrics.

## License

Apache-2.0. Part of the Dependably tool suite.
