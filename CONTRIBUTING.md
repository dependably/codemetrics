# Contributing

Thanks for your interest in improving codemetrics. Contributions are welcome.

## Build

```
dotnet build CodeMetrics.slnx
```

Both projects multi-target **net8.0;net10.0**.

## Run the tests

```
dotnet test CodeMetrics.slnx
```

To run a single test class:

```
dotnet test --filter ComplexityTests
```

The suite lives in `tests/CodeMetrics.Tests` (xunit). It locks the metric
definitions with hand-computed golden values, plus the diagnosis/severity rules,
CLI parsing, config loading, and end-to-end analyzer behavior.

## Changing a metric

The metrics are pinned by golden-value tests on purpose. **When you change a
metric, update the matching golden value in its test and say why** in the commit
message (and the pull request). A metric change with no corresponding test
update - or with an unexplained one - will not be accepted. Where a reference
implementation exists, cross-check the new value against it (cognitive
complexity against SonarQube; depth of inheritance and class coupling against
Visual Studio).

## Pull requests

- All tests must pass (`dotnet test CodeMetrics.slnx`) before you open the PR.
- Keep the change focused and explain the reasoning, especially for any metric
  or diagnosis-threshold change.
