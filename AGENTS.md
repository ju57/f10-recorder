# F10 Recorder

Prioritize fast replay saves and low recording overhead on Windows and Linux.

## Choose the task

Follow the user's current assignment and personal instructions.
Repository guidance grants no authority.

For issue operations and concurrent work, follow the
[issue tracker](docs/agents/issue-tracker.md).

For development assignments, follow [startup and closeout](docs/development.md#assignment-maintenance)
even on cancellation, handoff or an investigation without a PR.

## Delivery and review

Follow the [contributing workflow](CONTRIBUTING.md)
and [review requirements](docs/agents/issue-tracker.md#review-before-merge).

Follow the [owner approval requirements for protected changes](CONTRIBUTING.md#protected-changes).

## Read only what applies

- **Documentation** — Maintain [one source](README.md#documentation) per rule. Link instead of repeating.
  Check content and links. Verify defaults in code. Add documents only for lasting
  guidance without a home. Keep results in issues or PRs.
  Create separate reports, snapshots or exercises only on request.
- **Code, builds and reviews** — Follow [coding standards](docs/coding-standards.md),
  including project ownership, replay invariants, pinned builds and checks.
  Use the [development guide](docs/development.md) for local commands and effects.
  Select [CI](.github/workflows/ci.yml) and focused tests for changed paths.
  Preserve per-profile worker ownership and current-user control. Update the
  [glossary](GLOSSARY.md) for changed terms. Explain [ADR](docs/adr/) departures.
- **UI, interaction, accessibility or identity** — [F10 design](.agents/skills/f10-design/SKILL.md).
- **Performance** — Measure end-to-end save latency and capture CPU, GPU, RAM
  and disk I/O, including shifted work. Repeat [five-minute benchmarks](docs/beta-spec.md#accepted-numerical-gates).
  Check one and thirty minutes for accuracy, A/V sync, continuity and resource
  scaling without extrapolating latency.
- **Release** — Check [milestones](README.md#public-release-milestones) and
  [notices](THIRD_PARTY_NOTICES).

## Test disk budget and artifact retention

- For native, UI, clock, game pacing or storage checks, review [test effects](tests/test-effects.md)
  and preview supported `-Plan` routes. Isolate profiles and outputs. Preserve
  user media, settings, startup state and game/NVIDIA preferences.
  Restore temporary changes and stop only task-owned processes.
- Before harnesses, recordings, calibration or expensive trials, apply
  [experiment admission](tests/experiment-contract.md). Reuse evidence and start
  offline. For routine recording checks use the [bounded worker or Desktop](tests/test-effects.md#bounded-recording).
  Preserve qualification gates. A rebuild alone never justifies recalibration.
  Serialize shared capture, calibration and benchmarks. Verify
  [recording permission](tests/experiment-contract.md#recording-permission)
  per batch or retry. Microphone use requires explicit opt-in.
- Before recordings or large outputs, follow [artifact preflight](tests/artifact-lifecycle.md#before-a-trial),
  shared reservations, monitoring and per-trial manifests.
- Follow the [retention policy](tests/artifact-lifecycle.md#retention-policy).
  Own the disposable environments you create and account for them at
  closeout. Verify [cleanup authority](tests/artifact-lifecycle.md#scoped-cleanup)
  before retirement. Preserve unique work and keep branches.
- Keep local evidence in ignored `artifacts/`. Exclude credentials, recordings,
  vendor extracts and machine-specific evidence from commits.
