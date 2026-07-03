# Changelog

All notable changes to codemetrics are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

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

### Deprecated

- The `.dependably-check` filename is now a **deprecated alias** for `.dependably` (still read for
  the migration window, with a stderr warning; `.dependably` wins when both are present).
- The legacy `failOn.<metric>: N` config form is a deprecated alias for
  `rules: { "<metric>": ["error", { "max": N }] }` (canonical `rules` wins; emits a warning).
