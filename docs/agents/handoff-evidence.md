# Fictional handoff evidence

## Issue F

The same worker must accept a save before shutdown and publish a playable
replay after shutdown starts. Both requirements remain open for delivery.

## Receipt

Worker A accepted request 41 before shutdown. This receipt records queue
admission only. Request 41 is the overlay-on run below.

## Trace pair

| Worker | Input | Overlay | Event order | Output |
| --- | --- | --- | --- | --- |
| A | S | On | accept, shutdown, pin, exit | Absent |
| A | S | Off | accept, shutdown, pin, exit | Absent |

## Current snapshot

R7 still owns the clean branch at B. B changes queue admission and cleanup.
The overlay path is unchanged. No B results exist. The live trial pause and
permission for R to inspect offline still apply. The original reviewer
finding remains open.

## Event ledger

The index lists a detailed ledger for A, but the file is unavailable.
The trace pair above survives independently. R has no permission to contact others. Only the archive custodian can
supply the original ledger with its worker and request identifiers.
