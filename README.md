# codemetrics

Quantitative C# code-quality metrics from one command: cyclomatic and cognitive complexity,
Halstead volume, maintainability index, depth of inheritance, class coupling, LCOM4 cohesion,
and the Robert Martin namespace metrics. Built on Roslyn, so it runs on any repository with no
`dotnet restore` step. On top of the raw numbers it emits interpreted **diagnoses** (god class,
fragile base class, unmaintainable hotspot, low cohesion, ...) with a severity you can gate on.

## Install

Requires the .NET SDK 8.0 or later.

```bash
dotnet tool install --global Dependably.CodeMetrics
```

This puts the `codemetrics` command on your PATH.

## Usage

```bash
codemetrics <path>                            # human report
codemetrics <path> --format json              # JSON on stdout
codemetrics <path> --fail-on severity=high    # CI gate: exit 1 if any finding is >= high
```

Run `codemetrics --help` for all options (`--json`, `--top`, `--no-semantic`, `--exclude`,
`--config`, and the full `--fail-on` gate).

## License

Apache-2.0. Part of the Dependably tool suite.
