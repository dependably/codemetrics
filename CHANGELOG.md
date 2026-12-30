# Changelog

All notable changes to codemetrics are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Changed

- The `TYPES BY LACK OF COHESION` table leaves out types with no instance state. Their LCOM4 equals
  their method count by construction (a controller whose actions only forward to a base-class
  helper, a static utility class), which the god-class and low-cohesion diagnoses already
  acknowledged; the table ranked them first regardless.
- The zone-of-pain exemption for data-holder namespaces recognizes three more shapes: a type whose
  only methods are constructors, a type named `*Exception`, `*Enumeration` or `*Enum(s)`, and a type
  derived from a base class so named (the class-based enumeration pattern). Namespaces of
  exceptions and enumeration classes were reported as architectural rigidity with the advice to
  "introduce abstractions".
- An interface is no longer diagnosed as a hub. Its fan-out is the parameter and return types of
  the contract it declares, not wiring to keep thin.
- Roslyn (`Microsoft.CodeAnalysis.CSharp`) moves from 4.11.0 to 4.14.0, the last 4.x release, which
  brings the finished C# 13 parser and its fixes. No metric definition or golden value changed.

## [0.1.2] - 2026-08-13

### Added

- **Unified `.dependably` configuration** (suite spec v1). codemetrics now reads the shared
  repo-root `.dependably` JSON (`common` + `codemetrics` sections), discovered by walking up to the
  repo boundary or pointed at with `--config`.
  - `rules` map for the per-metric threshold gate: `"<metric>": ["error"|"warn"|"off", { "max": N }]`
    (every metric fails-above via `max` except `mi`, which fails-below via `min`).
  - `exceptions` (spec §6) grandfather specific metric violations so they no longer gate, matched by
    `path` (file glob), `symbol` (`Type`/`Type.Member`), and `id` (metric) selectors. Suppressed,
    unused, and expired exceptions are reported to stderr.
  - Config validation with stable error codes (`CONFIG_SHAPE`, `CONFIG_VERSION`, `INVALID_SEVERITY`,
    `INVALID_RULE_OPTIONS`, `INVALID_FAIL_ON`, `EXCEPTION_*`, `UNKNOWN_RULE`) and warnings
    (`DEPRECATED_FILENAME`, `BOTH_FILES_PRESENT`, `DEPRECATED_KEY`, `UNKNOWN_KEY`).
  - Cross-language conformance fixtures replayed by `ConformanceTests`.
- Debug symbols now ship as a separate `.snupkg` alongside the tool package, so a stack trace from
  an installed `codemetrics` resolves to file and line. The sources are embedded in the PDB rather
  than SourceLink'd, which makes the symbols self-contained — no symbol server or checkout needed
  to read a trace. The private feed is published with `--no-symbols` (it does not accept symbol
  packages); the `.snupkg` is kept as a build artifact for a symbol server.

### Changed

- The conformance corpus is vendored from the Dependably spec repository rather than carried over
  from a peer tool. `tests/CodeMetrics.Tests/conformance/VENDOR.md` records the commit it was taken
  from, so the contract version codemetrics is tested against is readable rather than inferred.
- The conformance suite drives `CodeMetricsConfig.Load` instead of the exception primitives beneath
  it, and replays the corpus's vocabulary-bound cases by binding their placeholders to codemetrics'
  own section key and rule ids (spec §12). Every vendored case is now accounted for by name —
  replayed, waived as another tool's vocabulary, skipped for a capability codemetrics lacks, or
  recorded as a divergence — no divergences remain.
- An unknown key in the `common` section is ignored instead of warning `UNKNOWN_KEY`. `common` is
  shared with every tool in the suite, so a key codemetrics does not read is routinely a key another
  tool does. An unknown key in the `codemetrics` section still warns.
- Every JSON finding carries `suppressed` and `suppressedBy`, so a consumer reads the suppression
  state without branching on whether the keys exist.
- Internal cleanup with no behavioural change: the `expires` shape check is now a source-generated
  regex with a match timeout (an unbounded regex over config-supplied input is a denial-of-service
  surface, even when — as here — the pattern is anchored and fixed-length), and the rule-entry
  parser is split into a shape reader (`ReadRuleEntry`) and a threshold reader, which drops
  `ReadRuleThreshold`'s cognitive complexity below the gate. Pinned by the existing tests.

### Fixed

- `--fail-on severity=` and `.dependably` `failOn.severity` now accept the aliases `error` (→
  `high`) and `warning`/`warn` (→ `moderate`) required by spec §4.2. `error`/`warning`/`warn` were
  previously rejected as `INVALID_FAIL_ON`, breaking any config produced by cslint's own §7.1
  `strict: true` rewrite.
- An unknown rule id in the `codemetrics` section's `rules` map (a typo'd or foreign metric name) now
  raises `UNKNOWN_RULE` instead of loading silently, matching spec §8. The identical id in the shared
  `common` section is still tolerated, since `common` is shared with sibling tools.

### Deprecated

- The `.dependably-check` filename is now a **deprecated alias** for `.dependably` (still read for
  the migration window, with a stderr warning; `.dependably` wins when both are present).
- The legacy `failOn.<metric>: N` config form is a deprecated alias for
  `rules: { "<metric>": ["error", { "max": N }] }` (canonical `rules` wins; emits a warning).
