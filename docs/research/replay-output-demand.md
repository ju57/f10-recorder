# Replay output demand and finalization

> **Historical research baseline, 26 October 2026.** Recommendations, implementation status and open-work statements below apply to the named baseline. Follow the [current storage contract](../storage-admission.md) for implemented/candidate admission policy and the [owning issue](https://github.com/ju57/f10-recorder/issues/13) for live acceptance state. This research does not override later approved requirements or qualify a different build/profile.

## Why input sizes alone were insufficient

A Save can hold pinned input, a growing MP4 and other allocations at the
same time. Container size, coded packet bytes, peak disk occupancy and
finalization RAM answer different questions. The four small software
fixtures at `ecdedc69f390cc5f63cfcbeb8a96974232c58a1a` illustrated those
mechanisms. They could not calibrate a production profile.

Keep a source-derived bound, a calibrated estimate and an unknown demand
distinct. Check the closed selection and unfinished tail separately.
The [original analysis](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/replay-output-demand.md) records the fixtures and limits.
Use the [current measurement route](../../tests/replay-output-demand.md)
for later candidates.
