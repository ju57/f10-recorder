# Profile entry integration checks

Refs #165

The [portable pilot](core-test-pilot.md) covered one rule. The maintained
[profile entry runner](../../projects/F10Recorder.MigrationTests/ProfileEntryChecks.cs)
needs a single Avalonia dispatcher and ordered checks. Each named check owns
its recorder and any bitmap it creates. Each admission case gets fresh worker
state. An unrecognized fixture name now throws instead of exercising the
ordinary existing profile. No framework, dependency or CI changes.

## Reproduce the comparison

Compare `87d14c3` with ProfileEntryChecks.cs blob
`924c072dbe8540384215ffab78aac9f6de1bc036` on Windows with SDK 10.0.401.
In each checkout use the [desktop-calibration commands](../../.github/workflows/ci.yml)
for locked MigrationTests restore, Release build and the two profile runs.
Pass a fresh output directory before `--profile-entry-ui` each time. Append
`--sensitivity-control` only for the second run. Keep both roots even on failure.
Pass each exit code and verification.json to the
[report verifier](../../tests/verify-profile-entry-report.ps1) in Normal or
Sensitivity mode.

Discovery is explicit. Read the first three registrations, expand the 19
fixture names in loop order with the `-integrated-entry-admission` suffix,
then append the six remaining registrations. Compare that list against the
ordered check names in all four reports. The verifier alone checks the count
and failure pattern without checking every name.

| Mode | Before | After |
| --- | --- | --- |
| Normal | 28 distinct passes, exit 0 | Same names and order, 28 passes, exit 0 |
| New profile supplied to the existing profile assertion | 27 passes, one failure, exit 1 | Same names, order and failure, exit 1 |

Only `existing-context-fixture-sensitivity` failed in each control.
Both reported `System.InvalidOperationException: The literal existing-profile presentation assertion disagreed with the fixture.`
Reports matched after excluding stack frames. The four PNGs and both shortcut
profile files matched byte for byte across revisions for each mode.

## Coverage against the parent criteria

- The [entry point inventory](profile-migration-coverage.md) covers CoreChecks
  and specialized runners. The [worker comparison](apply-acknowledgements.md)
  records 13 registrations and the matching-ID negative control. Those
  comparisons remain tied to their own revisions. The default CoreChecks
  suite passed again locally. No assertions, gates or baselines were removed.
- [MigrationTests](../../projects/F10Recorder.MigrationTests/Program.cs)
  keeps the same dispatch and report lifecycle. The profile pair exercises
  offscreen controls, blocked commands, draft recovery and real shortcut
  correction. It cannot establish native geometry, focus or interaction
  with a live worker. Other storage, notice, playback, microphone and replay
  routes remain separate.
- [LoopbackChecks](../../projects/F10Recorder.LoopbackChecks/LoopbackChecks.cs)
  takes a fresh root in the Windows worker-storage-audio suite. The local
  virtual endpoint run passed, including teardown and microphone transport.
  Physical devices and live audio remain unverified.
- [AcceptanceUi](../../projects/F10Recorder.AcceptanceUi/Program.cs) is a
  separate frozen app host. WorkerChecks owns the
  [plan, prepare and run routes](../../projects/F10Recorder.WorkerChecks/Program.cs)
  for a paused worker with private authority and bounded receipts. This
  native path was outside the offscreen comparison. No capture, replay
  qualification or Linux UI behavior was tested.
