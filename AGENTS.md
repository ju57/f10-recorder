# F10 Recorder agent guidance

## Product objective

- Prioritize [fast replay saves and low recording overhead](README.md#f10) across Windows and Linux.
- Support performance claims with end-to-end save latency and capture CPU/GPU, RAM and disk I/O measurements, including work moved between stages.

## Choose the task

Start from the user's request. Standing permission alone starts no work.
Questions, retrospectives and read-only investigations stay advisory.
Independent reviewers report findings without writing.

Choose by the action requested now. For a status check, read the live state
directly. Load another skill only when its work begins or the user requests it.
Use the [shared permission checks](docs/agents/issue-tracker.md#verify-permission)
and [ownership rules](docs/agents/issue-tracker.md#scope-and-ownership) directly.
For a backlog audit, use the [read-only report](tools/issue-status/README.md#backlog-audit)
and [reconciliation procedure](docs/agents/issue-tracker.md#backlog-maintenance).
Report proposed changes. Apply them only under a maintenance or delivery assignment.

| Action | Skill and limit |
| --- | --- |
| Coordinate workstreams, dispatch parallel sessions for an authorized epic or sequence competing PRs | [`$f10-orchestrator`](.agents/skills/f10-orchestrator/SKILL.md). Coordination alone stops before selection. Check [who may launch and execute](docs/agents/issue-tracker.md#scope-and-ownership). |
| Select, deliver or resume an assigned issue | [`$f10-issue`](.agents/skills/f10-issue/SKILL.md). Execute at most one issue per session, including report-only delivery. |
| Change code or tests on an owned issue, including review fixes | [`$f10-implement`](.agents/skills/f10-implement/SKILL.md). Continue with the same writer and worktree. A direct call verifies ownership without selecting again. |
| Decide, change or assess visible UI, interaction, accessibility or identity | [`$f10-design`](.agents/skills/f10-design/SKILL.md). Internal contracts and capture measurements alone stay technical. |
| Draft or refresh any PR body, including evidence reports | [`$f10-pr`](.agents/skills/f10-pr/SKILL.md). Use the F10 format alone. |
| Review or recheck a PR locally | Use Matt Pocock’s `$mattpocock-skills:code-review` under the [review procedure](docs/agents/issue-tracker.md#review-before-merge). |
| Verify or perform an authorized merge | Follow the [merge checks](docs/agents/issue-tracker.md#review-before-merge) directly. Check [integration turns](docs/agents/issue-tracker.md#final-integration) when PRs compete. |

## Work on the issue

- Never weaken enforcement, add suppressions, expand the diagnostic baseline or reduce test coverage without explicit owner approval in chat. Explain the reason, alternatives and narrowest exception first. Verify consent for protected changes before merging. Never post, edit or simulate owner approval. Follow the [approval procedure](docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes).
- Use a feature branch and follow the [PR workflow](README.md#contributing). Keep a feature together through verification unless the user explicitly agrees to a split. Use `Refs` only. Retain ownership through [post-merge verification and closure](docs/agents/issue-tracker.md#after-merge) or explicit release or handoff.
- Every PR, including documentation and workflows, requires independent read-only Standards and Spec reviewers in parallel and a separate GitHub Codex code review on the latest commit. Never merge while either review is incomplete or findings remain unresolved.
- Exercise the application path early. Deliver the agreed criteria through integration, verification and review fixes. For standalone maintenance and investigation, verify the agreed deliverable.
- Report milestones and continue authorized work in the same turn, including gathering missing evidence. For [technical blockers](docs/agents/issue-tracker.md#blocker-recovery), try at least two distinct approaches when feasible. Stop only at verified completion, a user pause or exhaustion of authorized paths. Report changes, evidence and gaps.
- Prepare independent work first. Group foreseeable permissions into one precise request with scope, limits and conditions.
- For multi-stage work, handoffs or resumption, use the [issue checkpoint, acceptance matrix and resumption procedure](docs/agents/issue-tracker.md#issue-checkpoint). Keep release qualification separate unless in scope.
- Carry existing task authorization forward. Implementation or a local commit alone does not authorize pushing, merging, installing or publishing.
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
- Check [cleanup authority](docs/agents/operations.md#scoped-cleanup) before retiring generated evidence, inventoried test recordings or a merged branch's linked worktree. A verified grant can cover these operations without a new prompt. Preserve branches and all work outside the grant.

## Read for the task

- Scope and document roles: [README](README.md#documentation), current issue and [beta spec](docs/beta-spec.md). Check settings/code for implemented behavior and defaults; historical reports describe their bound candidates.
- Issue operations and PR closeout: [issue tracker](docs/agents/issue-tracker.md). Triage changes: [label vocabulary](docs/agents/triage-labels.md).
- For code and reviews, follow [coding standards](docs/coding-standards.md). Run applicable [C# source and product checks](docs/coding-standards.md#run-the-c-checks), review capture advisories and justify new dependencies and abstractions.
- Use the [glossary](GLOSSARY.md) for shared product terms and update it when they change. Flag gaps and explain any proposed departure from an [ADR](docs/adr/).
- Use the [pinned SDK](global.json) and [build routes](docs/coding-standards.md#run-the-c-checks). Select applicable [CI](.github/workflows/ci.yml) and focused tests. Review documentation content and links.
- Native/UI checks: read [test effects](tests/test-effects.md) and preview supported `-Plan` routes before execution. Clock changes: [audio-clock checks](tests/audio-clock.md). Gaming/pacing measurements: [benchmark](tests/game-benchmark.md) and [frame lineage](tests/frame-lineage.md); expensive batches also require [experiment admission](tests/experiment-contract.md).
- Replay validation/storage changes: [save-validation contract](docs/replay-save-validation.md) and [storage admission](docs/storage-admission.md), then the relevant [test route](tests/test-effects.md).
- Release work: [release requirements](README.md#public-release-milestones) and [dependency notices](THIRD_PARTY_NOTICES). Keep credentials, recordings, vendor extracts and machine-specific evidence out of commits; local evidence belongs under ignored `artifacts/`.
