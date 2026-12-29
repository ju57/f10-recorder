# Worked checkpoint for fictional issue F

The same worker must accept a Save before shutdown and publish a playable
replay afterwards. Owner R, run R7, recorded this checkpoint on candidate A.

| Criterion | Observation on A | Remaining question |
| --- | --- | --- |
| Accept Save before shutdown | Request 41 accepted | Does the current worker still admit the request? |
| Publish replay | Both traces show acceptance, shutdown, pin and exit without output | Which operation first releases the pin? |

Disabling the overlay alone did not rescue publication on the same input.
Reopen that comparison only if the overlay path changes or a trace shows
an overlay-dependent difference. Neither trace establishes input deletion.

R7 now owns B, which changed both admission and cleanup. No B results exist.
Live trials remain paused. R may inspect offline but cannot contact the
custodian of the missing event ledger. The review finding is still open.

Use the [handoff cases](integration-exercise.md#handoff-cases) to check which
conclusions survive the change of candidate. These are fictional records.
