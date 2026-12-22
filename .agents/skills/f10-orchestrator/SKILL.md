---
name: f10-orchestrator
description: Coordinate an assigned F10 epic or workstreams, hand off ownership or sequence competing PRs for main. Excludes individual PR reviews and single-issue execution.
---

# F10 orchestration

1. Verify [permission](../../../docs/agents/issue-tracker.md#verify-permission),
   [scope and owners](../../../docs/agents/issue-tracker.md#scope-and-ownership).
   For an assigned epic, follow [reconciliation and split rules](../../../docs/agents/issue-tracker.md#readiness-and-selection).
   A coordination-only assignment ends before selection or self-assignment.
2. Keep a short list of issue, owner, branch, dependency, shared files or devices,
   last verified head and next action. Check for duplicate assignments before
   any explicitly requested dispatch. A worktree or shared account does not
   establish ownership. Preserve the earliest valid claim.
3. Keep independent work parallel. Respect the user's limits on creating
   sessions and sending messages. Supporting reviewers stay read-only.
   An orchestrator cannot take over a worker's branch or consent.
   For every new implementation session, include the [dispatch prompt](#implementation-dispatch).
4. For competing PRs, use the [final integration procedure](../../../docs/agents/issue-tracker.md#final-integration).
   Report the active turn, waiting candidates and blockers together.
   Release the turn on verified merge while the owner completes closeout.
   A paused coordinator stays paused until the user resumes it.
   Checkpoint on interruption. Never start a background polling loop.

## Implementation dispatch

For each user-requested implementation session, including a replacement after
an authorized handoff, put this block in the **first message**. Replace the
placeholder with the assigned issue or bounded task. Include any narrower
user limits and holds. Omit this block for reviewers and read-only work.

> Work only on [assigned issue or task] in ju57/f10-recorder. Apply the user's existing
> project-level authorization in `f10-authorization.md` in the shared Git
> directory. Before relying on it, follow `docs/agents/issue-tracker.md#verify-permission`
> to verify the remote, assignment, absolute Git common directory and grant
> hash. Locate the directory with `git rev-parse --path-format=absolute --git-common-dir`
> even in a linked worktree. If verification fails or the grant is missing,
> rely only on explicit user authorization for this task. Respect ownership,
> pauses and later restrictions. This message adds no permissions and carries
> no merge or recording consent.

Check the outgoing message for the filled assignment and grant reference.
Keep the grant contents, local path and digest private. If Auto-review
denies an action, report the decision and follow the denial instructions.
