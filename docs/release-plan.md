# Windows + NVIDIA public beta release plan

The [beta specification](beta-spec.md) owns accepted requirements. Use
[issue #10](https://github.com/ju57/f10-recorder/issues/10) and the
[published ticket graph](beta-implementation-tickets.md) to find owners and
current work. The maintainer approves scope and the exact release artifacts.

## Milestones and dependencies

The October 2026 plan separates design approval, implementation and
qualification. Q158 closed planning on 25 October. It established no
shipping date and supplied no binary acceptance.

| Milestone | Work and dependencies | Exit criteria |
| --- | --- | --- |
| M0 — Freeze beta behavior: **planning complete 25 October** | Accepted scope/UI/states, replay/queue/storage rules, capture policy, coverage, installer direction and numeric budgets consolidated in spec v1.0 / issue #10. | Q158 planning exit met: versioned spec, owned mandatory gate register and scoped work packages. Unproven mechanics remain explicit work; M1–M5 acceptance is not implied. |
| M1 — Secure the foundation | SEC and CAP; identify exact shipping FFmpeg capabilities and packaging obligations. Depends on M0 decisions. | Integrated remediations and screenshot-binding fix retain focused regression evidence; genuine different-account verification and final-candidate delta review are complete; capture policy is qualified for supported configurations. |
| M2 — Complete recording capabilities | REP, SAVE, REC and AV. Design exploration may start earlier; engine changes depend on relevant M0/M1 contracts. | Both replay modes, rapid saves, manual recording, video controls and essential audio satisfy their criteria and regression checks. Save-speed results meet frozen targets. |
| M3 — Rebuild the experience | UX on top of the shared command/state model. Visual work can overlap M1/M2; final integration depends on their working behavior. | All required flows operate consistently across desktop, overlay, tray and shortcuts, including error/recovery states. First-run and existing-profile paths pass. |
| M4 — Qualify a release candidate | PKG and QA on a frozen build after M1–M3. | Exact binaries, dependencies and configuration recorded; security delta reviewed; installers and supported-matrix acceptance pass; notices/source arrangements complete; rollback/support information prepared. |
| M5 — Validate externally and release beta | LAUNCH after M4. Recruit a small group covering different supported configurations, then expand. | Required user tasks succeed; blocking feedback addressed; remaining limitations published; maintainer explicitly approves the exact public beta artifacts and announcement. |

## Decision history

The [20–25 October planning record](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/release-plan.md) contains the Q1–Q158
interviews, original rationale and work package assignments. Use the
[accepted layouts](m0-review/README.md) for UI decisions and the
[brand guide](brand-guidelines.md) for visual identity. The
[16 December amendment to Q37](beta-spec.md#fullscreen-coverage)
supersedes the original exclusive fullscreen release requirement.
[ADR 0006](adr/0006-match-displayed-presentation.md) explains the
presentation requirement. Linux follows in a separate release.

The following section numbers match the original planning record.

## 7. Faster replay saving

The initial report of about 42 seconds and separate 16–17 second trials
motivated a fixed five-minute benchmark. Neither measured a future build.
Use the [accepted numerical gates](beta-spec.md#accepted-numerical-gates)
and [qualification plan](../tests/beta-qualification-plan.md). Time the
entire path from request to playable, closed MP4. Report queue delay,
intermediate work, recording overhead and feedback separately. Moving work
into continuous recording can improve export time while increasing resource
use. Measurements at five minutes support no other duration guarantee.

## 11. Verification and retrospective follow-through

Q59 and Q60 called for exact supported 64-bit Windows 11 builds and
Windows 10 22H2 with ESU, at least two NVIDIA hardware generations including
an AV1-capable configuration, and a hybrid-graphics laptop. Check lifecycle
status and record the actual OS builds, drivers, devices and sources.
Publish only the qualified combinations. The [qualification plan](../tests/beta-qualification-plan.md)
defines the platform rows and separates functional observations from
release evidence.

Keep source integration, distribution and performance claims separate.
Before native work, check [effects](../tests/test-effects.md),
[admission](../tests/experiment-contract.md), [recording permission](agents/issue-tracker.md#recording-permission)
and [artifact limits](../tests/artifact-lifecycle.md). Retain failed and
inconclusive evidence. No roadmap entry authorizes a live trial or release.
