# F10 Recorder agent guidance

## Product objective

- Prioritize [fast replay saves and low recording overhead](README.md#f10) across Windows and Linux.
- Support performance claims with end-to-end save latency and capture CPU/GPU, RAM and disk I/O measurements, including work moved between stages.

## Choose the task

Use the current request and the user's personal instructions to determine
what is authorized. Repository procedures grant no permissions. Keep
questions, retrospectives and independent reviews read-only.

Verify [permission](docs/agents/issue-tracker.md#verify-permission)
and [ownership](docs/agents/issue-tracker.md#scope-and-ownership) before acting.
Coordination alone stops before selection or dispatch. Serialize shared
capture, calibration and benchmarks. Confirm handoffs before changing owners.
Execute at most one issue per session with one primary writer and an
isolated worktree. Keep the same writer and worktree for review fixes.
For [backlog audits](docs/agents/issue-tracker.md#backlog-maintenance),
report proposed changes. Apply them only under a maintenance or delivery assignment.

Use the [F10 design skill](.agents/skills/f10-design/SKILL.md) for visible UI,
interaction, accessibility and identity. Follow the [review procedure](docs/agents/issue-tracker.md#review-before-merge)
for every local review and recheck with Matt Pocock’s `$mattpocock-skills:code-review`.
Check [integration turns](docs/agents/issue-tracker.md#final-integration) when PRs compete.

## Work on the issue

- Never weaken enforcement, add suppressions, expand the diagnostic baseline or reduce test coverage without explicit owner approval in chat. Explain the reason, alternatives and narrowest exception first. Verify consent for protected changes before merging. Never post, edit or simulate owner approval. Follow the [approval procedure](docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes).
- Use a feature branch and follow the [PR workflow](README.md#contributing). Keep a feature together through verification unless the user explicitly agrees to a split. Use `Refs` only. Retain ownership through [post-merge verification and closure](docs/agents/issue-tracker.md#after-merge) or explicit release or handoff.
- Every PR, including documentation and workflows, requires independent read-only Standards and Spec reviewers in parallel and a separate GitHub Codex code review on the latest commit. Never merge while either review is incomplete or findings remain unresolved.
- Exercise the application path early. Deliver the agreed criteria through integration, verification and review fixes. For standalone maintenance and investigation, verify the agreed deliverable.
- Report milestones and continue authorized work in the same turn, including gathering missing evidence. For [technical blockers](docs/agents/issue-tracker.md#blocker-recovery), try at least two distinct approaches when feasible. Stop only at verified completion, a user pause or exhaustion of authorized paths. Report changes, evidence and gaps.
- Prepare independent work first. Group foreseeable permissions into one precise request with scope, limits and conditions.
- For multi-stage work, handoffs or resumption, use the [issue checkpoint, acceptance matrix and resumption procedure](docs/agents/issue-tracker.md#issue-checkpoint). Keep release qualification separate unless in scope.
- Push only within authorized delivery scope to the owned task branch. Obtain explicit owner approval in chat for the exact reviewed revision before merging. Reconfirm if the head changes. Implementation alone does not authorize installation or release.
- Preserve user media, settings, installed recorder/startup state and game/NVIDIA preferences. Use isolated test profiles and outputs. Restore temporary changes and stop only task-owned processes. Verify [recording permission](docs/agents/issue-tracker.md#recording-permission) for each batch or retry. Require explicit microphone consent.

## Architecture

- The maintained product is the .NET/Avalonia app. `Core` owns portable rules; `Windows` owns capture/audio and native integrations; `Desktop` owns UI and worker integration. Keep captured frames outside UI controls. Inspect the relevant `.csproj` before editing linked `src/` files.
- Preserve worker independence from UI lifetime, per-profile ownership and the current-user control channel. Preserve the common A/V acquisition clock and independently decodable complete replay segments, pinned/copied before export. Never use `-segment_wrap` for the rolling cache.

## Replay verification

- Support 1–30-minute replay. Use five minutes for primary optimization and repeated [reference benchmarks](docs/beta-spec.md#accepted-numerical-gates); check one- and thirty-minute accuracy, A/V alignment, continuity and resource/storage scaling. Five-minute timings give no other-duration latency guarantee.
- Before building a harness, recording or recalibrating, [choose the smallest check for each claim](tests/experiment-contract.md#before-new-recordings). Start offline, use bounded private diagnostics for missing observations and keep required product checks open. A rebuild alone never justifies calibration. Preserve acceptance and runtime storage/catalog requirements.
- Keep an active task or recording hold in force until the user explicitly lifts it. Guidance edits and evidence reviews do not resume held execution or authorize capture.

## Test disk budget and artifact retention

- For recordings or large outputs, follow the [artifact lifecycle and preflight](tests/artifact-lifecycle.md#before-a-trial). Use isolated `artifacts/` paths. Declare output, scratch, retention, per-volume write budgets and free-space reserves. Check bytes written and free space before each trial and periodically during long runs. Refuse an unsafe start or stop through supported shutdown before a limit is reached.
- [Coordinate disk reservations](tests/artifact-lifecycle.md#shared-disk-reservations) across sessions. Update the manifest after every trial before another starts. Preserve failure, partial and inconclusive records, active dependencies and user files.
- Check [cleanup authority](tests/artifact-lifecycle.md#scoped-cleanup) before retiring generated evidence, inventoried test recordings or a merged branch's linked worktree. A verified grant can cover these operations without a new prompt. Preserve branches and all work outside the grant.

## Documentation

Update the document that owns a requirement, decision or procedure. Create a
new document only for lasting guidance that has no suitable home. Put
issue-specific findings, delivery summaries and verification results in the
issue or PR. Keep machine-specific evidence in ignored `artifacts/`.
Create separate completion reports, workflow evidence, training exercises
or historical snapshots only when explicitly requested.

## Read for the task

- Scope and document roles: [README](README.md#documentation), current issue and [beta spec](docs/beta-spec.md). Check settings/code for implemented behavior and defaults; historical reports describe their bound candidates.
- Issue operations and PR closeout: [issue tracker](docs/agents/issue-tracker.md). Triage changes: [label vocabulary](docs/agents/triage-labels.md).
- For code and reviews, follow [coding standards](docs/coding-standards.md). Run applicable [C# source and product checks](docs/coding-standards.md#run-the-c-checks), review capture advisories and justify new dependencies and abstractions.
- Use the [glossary](GLOSSARY.md) for shared product terms and update it when they change. Flag gaps and explain any proposed departure from an [ADR](docs/adr/).
- Use the [pinned SDK](global.json) and [build routes](docs/coding-standards.md#run-the-c-checks). Select applicable [CI](.github/workflows/ci.yml) and focused tests. Review documentation content and links.
- Native/UI checks: read [test effects](tests/test-effects.md) and preview supported `-Plan` routes before execution. Clock changes: [audio-clock checks](tests/audio-clock.md). Gaming/pacing measurements: [benchmark](tests/game-benchmark.md) and [frame lineage](tests/frame-lineage.md); expensive batches also require [experiment admission](tests/experiment-contract.md).
- Replay validation/storage changes: [save-validation contract](docs/replay-save-validation.md) and [storage admission](docs/storage-admission.md), then the relevant [test route](tests/test-effects.md).
- Release work: [release requirements](README.md#public-release-milestones) and [dependency notices](THIRD_PARTY_NOTICES). Keep credentials, recordings, vendor extracts and machine-specific evidence out of commits; local evidence belongs under ignored `artifacts/`.
