# F10 Recorder agent guidance

## Product objective

- Prioritize [fast replay saves and low recording overhead](README.md#f10) across Windows and Linux.
- Support performance claims with end-to-end save latency and capture CPU/GPU, RAM and disk I/O measurements, including work moved between stages.

## Choose the task

Start from the user's request. Standing permission alone starts no work.
Questions, retrospectives and read-only investigations stay advisory.
Independent reviewers report findings without writing.

- For explicit orchestration, use [`$f10-orchestrator`](.agents/skills/f10-orchestrator/SKILL.md).
  Coordination alone excludes selecting, claiming and executing work.
- For assigned issue selection, delivery or resumption, use [`$f10-issue`](.agents/skills/f10-issue/SKILL.md)
  and verify the current user grant and [scope](docs/agents/issue-tracker.md#scope-and-ownership).
  Execute at most one issue per session. Use [`$f10-implement`](.agents/skills/f10-implement/SKILL.md)
  for assigned code, tests and review fixes. Keep a feature together through
  verification unless the user explicitly agrees to a split.

## Work on the issue

- Never weaken enforcement, add suppressions, expand the diagnostic baseline or reduce test coverage without explicit owner approval in chat. Explain the reason, alternatives and narrowest exception first. Verify consent for protected changes before merging. Never post, edit or simulate owner approval. Follow the [approval procedure](docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes).
- Use a feature branch and [`$f10-pr`](.agents/skills/f10-pr/SKILL.md) for every [PR](README.md#contributing), including evidence reports. Use `Refs` only. Retain ownership through [post-merge verification and closure](docs/agents/issue-tracker.md#after-merge) or explicit release or handoff.
- Use Matt Pocock’s `$mattpocock-skills:code-review` for every local PR review and recheck, including documentation and workflow changes. Run independent read-only Standards and Spec reviewers in parallel. Every PR also requires GitHub Codex code review. Follow the [merge checks](docs/agents/issue-tracker.md#review-before-merge) on the latest commit. Never merge while either review is incomplete or findings remain unresolved.
- Exercise the application path early. Deliver the agreed criteria through integration, verification and review fixes. For standalone maintenance and investigation, verify the agreed deliverable.
- Report milestones and continue authorized work in the same turn, including gathering missing evidence. For [technical blockers](docs/agents/issue-tracker.md#blocker-recovery), try at least two distinct approaches when feasible. Stop only at verified completion, a user pause or exhaustion of authorized paths. Report changes, evidence and gaps.
- Prepare independent work first. Group foreseeable permissions into one precise request with scope, limits and conditions.
- For multi-stage work, handoffs or resumption, use the [issue checkpoint, acceptance matrix and resumption procedure](docs/agents/issue-tracker.md#issue-checkpoint). Keep release qualification separate unless in scope.
- Carry existing task authorization forward. Implementation or a local commit alone does not authorize pushing, merging, installing or publishing.
- Preserve user media, settings, installed recorder/startup state and game/NVIDIA preferences. Use isolated test profiles and outputs; restore temporary changes and stop only task-owned processes. Follow the [recording policy](docs/agents/issue-tracker.md#recording-permission) for autonomous screen and system audio tests. Require explicit microphone consent.

## Architecture

- The maintained product is the .NET/Avalonia app. `Core` owns portable rules; `Windows` owns capture/audio and native integrations; `Desktop` owns UI and worker integration. Keep captured frames outside UI controls. Inspect the relevant `.csproj` before editing linked `src/` files.
- Preserve worker independence from UI lifetime, per-profile ownership and the current-user control channel. Preserve the common A/V acquisition clock and independently decodable complete replay segments, pinned/copied before export. Never use `-segment_wrap` for the rolling cache.

## Replay verification

- Support 1–30-minute replay. Use five minutes for primary optimization and repeated [reference benchmarks](docs/beta-spec.md#accepted-numerical-gates); check one- and thirty-minute accuracy, A/V alignment, continuity and resource/storage scaling. Five-minute timings give no other-duration latency guarantee.
- Before building a diagnostic harness or proposing new recording, reuse applicable evidence and justify the smallest missing check with finite bounds. Follow [evidence reuse and calibration review](tests/experiment-contract.md#before-new-recordings); acceptance and runtime storage/catalog requirements remain in force.
- Keep an active task or recording hold in force until the user explicitly lifts it. Guidance edits and evidence reviews do not resume held execution or authorize capture.

## Test disk budget and artifact retention

- For recordings or large outputs, follow the [artifact lifecycle and preflight](tests/artifact-lifecycle.md#before-a-trial). Use isolated `artifacts/` paths. Declare output, scratch, retention, per-volume write budgets and free-space reserves. Check bytes written and free space before each trial and periodically during long runs. Refuse an unsafe start or stop through supported shutdown before a limit is reached.
- Update the manifest after every trial before another starts. Preserve failed, partial and inconclusive evidence. Only retire explicitly disposable task-owned media after readers and writers close. Preserve user files, other runs and uncertain evidence.

## Read for the task

- Scope and document roles: [README](README.md#documentation), current issue and [beta spec](docs/beta-spec.md). Check settings/code for implemented behavior and defaults; historical reports describe their bound candidates.
- Issue operations and PR closeout: [issue tracker](docs/agents/issue-tracker.md). Triage changes: [label vocabulary](docs/agents/triage-labels.md).
- For code and reviews, follow [coding standards](docs/coding-standards.md). Run applicable [C# source and product checks](docs/coding-standards.md#run-the-c-checks), review capture advisories and justify new dependencies and abstractions.
- Use the [glossary](GLOSSARY.md) for shared product terms and update it when they change. Flag gaps and explain any proposed departure from an [ADR](docs/adr/). For UI and identity use [`$f10-design`](.agents/skills/f10-design/SKILL.md).
- Use the [pinned SDK](global.json) and [build routes](docs/coding-standards.md#run-the-c-checks). Select applicable [CI](.github/workflows/ci.yml) and focused tests. Review documentation content and links.
- Native/UI checks: read [test effects](tests/test-effects.md) and preview supported `-Plan` routes before execution. Clock changes: [audio-clock checks](tests/audio-clock.md). Gaming/pacing measurements: [benchmark](tests/game-benchmark.md) and [frame lineage](tests/frame-lineage.md); expensive batches also require [experiment admission](tests/experiment-contract.md).
- Replay validation/storage changes: [save-validation contract](docs/replay-save-validation.md) and [storage admission](docs/storage-admission.md), then the relevant [test route](tests/test-effects.md).
- Release work: [release requirements](README.md#public-release-milestones) and [dependency notices](THIRD_PARTY_NOTICES). Keep credentials, recordings, vendor extracts and machine-specific evidence out of commits; local evidence belongs under ignored `artifacts/`.
