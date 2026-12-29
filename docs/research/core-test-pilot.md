# Portable Core test pilot

[Issue #118](https://github.com/ju57/f10-recorder/issues/118)

**Keep CoreChecks and defer adding xUnit to CI.** Named discovery and failure
isolation helped with a small deterministic rule. Both runners caught the
same regression. Two examples do not justify migrating the integration
fixtures or maintaining another dependency graph yet.

The comparison used a worker Join regression on
`1412cded01a6d57a8087e8941aeda206b63735a3`. Both runners had to keep an
unconfirmed Join uncertain despite a later report of success.
See the [original measurements and reproduction steps](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/core-test-pilot.md).
