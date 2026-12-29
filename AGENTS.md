# F10 Recorder

Prioritize fast replay saves and low recording overhead on Windows and Linux.

## Choose the task

The user's assignment and personal instructions determine authority. Repository
procedures grant none. Keep questions, retrospectives and independent reviews
read-only. Report audit findings. Apply them only within assigned maintenance
or delivery. Only the user can lift holds.

Before acting, verify [permission](docs/agents/issue-tracker.md#verify-permission)
and [ownership](docs/agents/issue-tracker.md#scope-and-ownership). Coordination
alone stops before selection or dispatch. Execute one issue per session at most.
Keep one writer and isolated worktree through review fixes and closeout unless
released or handed off.

## Delivery and review

- Follow the [issue workflow](docs/agents/issue-tracker.md) for the assigned
  stage, including checkpoints, resumption, blockers, integration and closure.
  Keep features together unless the user approves a split. Exercise the app
  early for product work. Verify the agreed deliverable. Keep release
  qualification separate unless assigned. Report milestones and continue authorized work through verification
  and fixes. Prepare independent work before grouping permission requests.
  Report changes, evidence and gaps.
- Follow the [PR workflow](README.md#contributing) on the owned feature branch.
  Use `Refs` only. Every [local review and recheck](docs/agents/issue-tracker.md#review-before-merge)
  requires `$mattpocock-skills:code-review`. Every PR needs parallel
  independent read-only Standards and Spec reviews and GitHub Codex review
  on the latest commit. Resolve findings before merge.
- Obtain [explicit owner consent](docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes)
  in chat before weakening enforcement, adding suppressions, expanding baselines
  or reducing coverage. Never post, edit or simulate approval. Verify consent for
  protected changes. Require explicit chat approval to merge the exact
  reviewed head. Reconfirm if it changes.

## Read only what applies

- **Documentation** — Update the [owning source](README.md#documentation).
  Check content and links. Verify defaults in code. Add documents only for lasting
  guidance without a home. Keep results in issues or PRs.
  Create separate reports, snapshots or exercises only on request.
- **Code, builds and reviews** — Follow [coding standards](docs/coding-standards.md),
  including project ownership, replay invariants, pinned builds and checks.
  Select [CI](.github/workflows/ci.yml) and focused tests for changed paths.
  Preserve per-profile worker ownership and current-user control. Update the
  [glossary](GLOSSARY.md) for changed terms. Explain [ADR](docs/adr/) departures.
- **UI, interaction, accessibility or identity** — Use [F10 design](.agents/skills/f10-design/SKILL.md).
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
  [experiment admission](tests/experiment-contract.md). Start offline. A rebuild alone
  never justifies recalibration.
  Serialize shared capture, calibration and benchmarks. Verify
  [recording permission](docs/agents/issue-tracker.md#recording-permission)
  per batch or retry. Microphone use requires explicit opt-in.
- Before recordings or large outputs, follow [artifact preflight](tests/artifact-lifecycle.md#before-a-trial),
  shared reservations, monitoring and per-trial manifests. Preserve failed,
  partial and inconclusive evidence. Verify [cleanup authority](tests/artifact-lifecycle.md#scoped-cleanup)
  before retiring outputs or worktrees. Keep branches.
- Keep local evidence in ignored `artifacts/`. Exclude credentials, recordings,
  vendor extracts and machine-specific evidence from commits.
