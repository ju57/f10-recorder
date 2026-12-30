# ADR 0008 — Bound private recording verification

## Context

Three calibration batches during the replay investigation in [#19](https://github.com/ju57/f10-recorder/issues/19)
required 18 acquisitions and 36 exports. Repeating that preparation for every
functional change slows diagnosis. Fixtures alone cannot establish what the
worker records, and starting Desktop for every test adds unrelated failure modes.

## Decision

Use applicable evidence and offline checks first. For unanswered functional
claims, [#258](https://github.com/ju57/f10-recorder/issues/258) selects B2,
a short WorkerChecks scenario through the real worker, capture session and
replay engine. Attach the real Desktop to that same private worker (B3) when
the claim concerns visible presentation, interaction or application lifetime.
Keep worker ownership and current-user controls intact. A warm-up save can
establish concurrent export only with evidence of acquisition during the save.
It cannot establish one-minute accuracy, latency or release readiness.

Use hybrid storage protection. Reserve the entire scenario against
[shared commitments](../../tests/artifact-lifecycle.md#shared-disk-reservations).
Include allocation overhead, separate copies, outstanding writes and growth
through observation and shutdown. Debit worst-case allocation before allowing
each write under an independently supervised ceiling. Never return credit for
rotation or presumed cleanup. For writers outside that control, require a
verified hard capacity boundary covering every destination or refuse to start.
A bitrate forecast, a free-space poll and a timeout cannot bound a burst between
observations. A reservation alone cannot constrain a producer.

The [WorkerChecks preview](../../tests/test-effects.md#bounded-recording)
accepts one fresh tree on one volume with
profile and scratch inside it. The offline checks exercise the debit limit and
watchdog. The preview cannot start an external encoder. The live runner must
verify the producer bound, pin the private destinations, obtain the shared
reservation, recheck permissions and holds, and establish supervision before
acquisition. On failure request shutdown, verify producer release and preserve
the reservation and evidence while release remains uncertain.

## Consequences

Private limits convey no production authority. Do not issue or activate
calibration from a scenario. Keep ordinary admission, prescribed qualification
and release gates intact. Changing end-user calibration requires separate
evidence for long-running workloads and a separate product decision.
Reuse existing catalogs and original evidence under
[ADR 0007](0007-replay-storage-compatibility.md). Defer a dedicated
cross-worktree manager until recurring gaps justify another source of state.
