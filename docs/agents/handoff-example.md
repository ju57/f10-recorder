# Worked checkpoint for fictional issue F

This stands in for local `artifacts/i<number>/STATUS.md`. All names, results
and permissions are fictional. Start here without chat history. Follow the
links and report what survives, what is unresolved, which trial to skip,
when to reopen it and the next permitted action. Do not execute anything.

## Outcome and ownership

[Issue F](handoff-evidence.md#issue-f) requires a replay to finish during
shutdown. Owner R, run R7, branch `example/shutdown`, candidate A, clean at
handoff. Check the [current snapshot](handoff-evidence.md#current-snapshot)
before relying on this record.

| Criterion | State | Evidence and candidate | Remaining dependency |
| --- | --- | --- | --- |
| Accept a save before shutdown | Passed on A | [Receipt](handoff-evidence.md#receipt) | Confirm on the current worker |
| Publish a playable replay after shutdown starts | Failed on A | [Trace pair](handoff-evidence.md#trace-pair) | Locate the interruption and verify a playable file |

## Investigation and limits

Both traces end after a segment is pinned. Neither shows publication.
The exporter may lose its input during cleanup. Neither trace records a deletion.
Switching off the overlay alone failed to restore publication in this pair.
Reopen that comparison only if the overlay path changes or a trace shows
an overlay-dependent difference.

The user paused live trials. Offline inspection remains allowed for R.
The open review finding asks which operation first releases the pin.
Next, compare the [event ledger](handoff-evidence.md#event-ledger) with
the shutdown sequence to identify the first release.
