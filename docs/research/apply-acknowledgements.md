# Worker apply acknowledgement checks

Refs #164. The [route inventory](profile-migration-coverage.md) and
[Core pilot](core-test-pilot.md) identify a direct Windows harness.
[Program](../../projects/F10Recorder.WorkerChecks/Program.cs) still dispatches
to the [same runner](../../projects/F10Recorder.WorkerChecks/ApplyAcknowledgementChecks.cs).
Each scenario owns and disposes its client. The three poll races each own
their deferred reply. A fresh paused status keeps mutable settings local.

## Reproduce

Compare fd92457 with the revised runner (Git blob 6d368665187f456215ff0843da14b805a70fa51a).
Use SDK 10.0.401 on Windows in separate clean checkouts with cached packages.
Choose a fresh output directory for each revision.

```powershell
$project = 'projects/F10Recorder.WorkerChecks'
$root = 'artifacts/apply-comparison'
dotnet restore $project --locked-mode
dotnet build $project -c Release --no-restore -p:ContinuousIntegrationBuild=true
dotnet run --project $project -c Release --no-build -- --apply-acknowledgements "$root/good"
dotnet run --project $project -c Release --no-build -- --apply-acknowledgements "$root/bad" --sensitivity-control
```

Discovery is explicit. Eight individual registrations and five rejection
variants run sequentially. Compare the ordered names and results under
`checks` in each `verification.json`. All four reports contained these
13 distinct names in order.

- `unmatched-operation-cannot-report-correction-success`
- `fresh-matching-correction-preserves-explicit-pause-and-hold`
- `matching-completion-allows-legitimate-engine-context-change`
- `missing-status-cannot-report-correction-success`
- `still-applying-cannot-report-correction-success`
- `same-revision-cannot-report-correction-success`
- `stale-revision-cannot-report-correction-success`
- `replacement-worker-cannot-report-correction-success`
- `error-with-matching-completion-remains-a-rejection`
- `replacement-poll-retires-old-success-reply`
- `newer-matching-poll-accepts-older-matching-completion-reply`
- `same-worker-newer-unrelated-poll-rejects-stale-completion`
- `repair-uses-the-same-matching-completion-contract`

| Fixture | Before | After |
| --- | --- | --- |
| Ordinary | 13 passed, exit 0 | 13 passed, exit 0 |
| Matching ID substituted for the unrelated ID | 12 passed, first failed, exit 1 | 12 passed, first failed, exit 1 |

Both controls reported `System.InvalidOperationException: An unrelated completion was reported as a successful correction.`
The stack now names `RejectUnmatchedAsync`. Only stack frames were excluded
from report comparison. The sensitivity flag, effects and overall results matched.

## Limits

The full portable CoreChecks run passed independently. This comparison
covers injected worker replies only. It leaves native worker lifetime,
pipe transport, UI, capture, audio and replay qualification to their
existing routes. Other WorkerChecks groups still need separate review.
