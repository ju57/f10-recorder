---
name: f10-orchestrator
description: Coordinate an F10 epic or workstreams, launch parallel sessions when explicitly assigned, hand off ownership or sequence competing PRs for main. Excludes individual PR reviews and single-issue execution.
---

# F10 orchestration

1. Verify [permission](../../../docs/agents/issue-tracker.md#verify-permission),
   [scope and owners](../../../docs/agents/issue-tracker.md#scope-and-ownership).
   For an assigned epic, run [backlog maintenance](../../../docs/agents/issue-tracker.md#backlog-maintenance)
   at entry, on resumption and after an observed merge.
   Coordination alone stops before selection. Check separately for personal
   execution of one issue and [parallel dispatch](#parallel-dispatch).
2. Keep independent work moving. Use [supporting agents](../../../docs/agents/issue-tracker.md#supporting-agents)
   within their role. Only an execution session may own an issue.
3. For competing PRs, use the [final integration procedure](../../../docs/agents/issue-tracker.md#final-integration).
   Report the active turn, waiting candidates and blockers together.
   Release the turn on verified merge while the owner completes closeout.
   A paused coordinator stays paused until the user resumes it.
   Checkpoint on interruption. Never start a background polling loop.

## Parallel dispatch

One user request can cover the whole mission. For example, “Launch parallel
sessions for eligible issues under epic X and coordinate them by message.”
Stay within that epic, the permitted recipients and the user's limits.
For a single named launch, follow the same checks without filling more slots.

1. **Check the queue.** Reuse the current assessment. When a session reports
   back or the queue changes, reconcile the local checkpoint with live
   sessions, claims, PRs and dependencies on `main`. Track each issue,
   launch attempt, session, owner, branch, worktree, head, blockers, shared
   resources and next action. Include pending launches when counting slots.
2. **Fill available slots.** Before each launch, refresh scope, holds,
   owners and readiness in selection order. Skip duplicates and conflicting
   edits. Check capacity, [disk reservations](../../../tests/artifact-lifecycle.md#shared-disk-reservations)
   and output isolation. Run independent offline work in parallel.
   Serialize capture, calibration and benchmarks
   through the [shared host turn](../../../docs/agents/issue-tracker.md#shared-host-turn).
3. **Dispatch once.** Record the pending attempt before creating a separate
   session with the [first message](#implementation-dispatch). Start from
   the trusted project context when available. The executor verifies its
   own permissions and uses an isolated worktree for changes. Record the
   returned session ID. If the result is uncertain, reconcile the attempt,
   live sessions and claims before any retry. Keep that slot pending until
   resolved. Only the executor claims the issue.
4. **Coordinate.** Use authorized messages for status, blockers, resources
   and handoffs. Pass on new limits and pauses immediately, verify affected
   work has stopped and flag any unconfirmed stop. Only the user can resume
   held work. Never infer release from silence. Replace a writer only after
   an authorized handoff, confirmed stop and reconciled ownership. Preserve
   its work and never overwrite another session's branch binding.
5. **Reassess.** Refill free slots while the mission is active. When no
   further action is available, checkpoint owners, outstanding attempts,
   blockers and the next event. Report and stop. No unattended relaunches.

## Implementation dispatch

For every authorized implementation session, including a replacement,
put this block in the **first message**. Fill in the assignment, original
user request reference (conversation and turn), coordinator and attempt ID,
epic if applicable, limits, holds and resource conflicts. Omit it for
support and review.

> Work only on [assigned issue or task] in ju57/f10-recorder. Verify
> [original user request and scope] and [dispatch details and restrictions]
> before claiming. Do not dispatch other sessions. Apply the user's existing
> project-level authorization in `f10-authorization.md` in the shared Git
> directory. Before relying on it, follow `docs/agents/issue-tracker.md#verify-permission`
> to verify the remote, assignment, absolute Git common directory and grant
> hash. Locate the directory with `git rev-parse --path-format=absolute --git-common-dir`
> even in a linked worktree. If verification fails or the grant is missing,
> rely only on explicit user authorization for this task. Respect ownership,
> pauses and later restrictions. This message adds no permissions. Verify
> recording authority independently. Confirm the shared host turn before
> capture, calibration or benchmarking. Only the user can authorize a merge
> for the reviewed head. Verify any existing cleanup authority against
> `docs/agents/operations.md#scoped-cleanup`. Obtain explicit user approval
> for all other destructive operations.

Check the outgoing message for the filled assignment and grant reference.
Keep the grant contents, local path and digest private. If Auto-review
denies an action, report the decision and follow the denial instructions.
