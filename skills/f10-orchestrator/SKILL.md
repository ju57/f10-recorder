---
name: f10-orchestrator
description: Coordinate explicitly assigned F10 workstreams or sequence competing PRs for main. Use for orchestration, including resumption and handoff.
---

# F10 orchestration

1. Confirm the user's assignment, current permission, pauses and existing owners.
   For an assigned epic, use the reconciliation steps in $f10-issue and the
   [tracker](../../docs/agents/issue-tracker.md#scope-and-ownership).
   A coordination-only assignment ends before selection or self-assignment.
2. Keep a short list of issue, owner, branch, dependency, shared files or devices,
   last verified head and next action. Check for duplicate assignments before
   any explicitly requested dispatch. A worktree or shared account does not
   establish ownership. Preserve the earliest valid claim.
3. Keep independent work parallel. Respect the user's limits on creating
   sessions and sending messages. Supporting reviewers stay read-only.
   An orchestrator cannot take over a worker's branch or consent.
4. For competing PRs, use the [final integration procedure](../../docs/agents/issue-tracker.md#final-integration).
   Report the active turn, waiting candidates and blockers together.
   A paused coordinator stays paused until the user resumes it.
   Checkpoint on interruption. Never start a background polling loop.
