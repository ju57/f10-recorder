# Capture capacity at shutdown

[Audit section 2](exception-handler-audit.md#2-capacity-shutdown) raised a question
about the empty catch in [CompleteCapture](../projects/F10Recorder.Windows/ReplayStorageCoordinator.cs).
Keep this handler and its existing guard entry. The closer drains an obsolete
query after fencing active polls. It can release growth only with producer
absence, a closed supervisor and query, and no outstanding seal.
An active poll still owns the decision to stop for a capacity failure.

## Results

On Windows with SDK 10.0.401 the original monitoring suite passed 6/6 on
280794d. With the [expanded suite](../projects/F10Recorder.WorkerChecks/ReplayCapacityMonitoringChecks.cs)
against the same product, 11/11 passed. The five added cases use the actual
coordinator, private ledger and latch with controlled capacity and no producer.

After integrating main at `ab51f9a`, the same checks passed again at
`ba6e27f` (11/11 monitoring and 6/6 synthetic exports). The monitoring
fixture uses the legacy five-minute profile. It does not qualify separate
audio tracks or change their admission requirements.

| Query and ordering | Stop and growth outcome |
| --- | --- |
| Success during normal drain | No stop, one release |
| Success without producer absence proof | Hold and growth retained until proof, then one release with hold intact |
| IOException during normal drain | No stop, one release |
| Same late fault after an earlier stop | Original cause and hold ID persisted, one stop and one release |
| Same fault consumed by Poll before shutdown | Fault message became the durable stop reason, growth retained until closure, one release |

The checks park the query and wait for the coordinator's finish signal before
allowing a drain result. They inspect the original task for success or the
exact injected exception. Excluding the original guard ID restores full
capacity while blocked. Repeated closure leaves full capacity and one
release call. None of the five cases advances the last fresh timestamp.
The existing cases exercise the supervisor timeout, sealing and competing
closers. Private field reads bind these checks to the current implementation.

## Reproduce

Build WorkerChecks in Release on Windows and use the
[offline monitoring and export plans](../tests/replay-output-demand.md#--replay-capacity-monitoring-plan).
Run each command with a fresh output directory from the repository root.

~~~powershell
dotnet build projects/F10Recorder.WorkerChecks -c Release
$worker = 'projects/F10Recorder.WorkerChecks/bin/Release/net10.0-windows/F10Recorder.WorkerChecks.dll'
dotnet $worker --replay-capacity-monitoring-plan
dotnet $worker --replay-capacity-monitoring-checks artifacts/i147/monitor
dotnet $worker --replay-capacity-export-plan
dotnet $worker --replay-capacity-export-checks artifacts/i147/export
~~~

The separate synthetic export suite passed 6/6. CoreChecks and product guards
passed. Run these WorkerChecks explicitly since CI does not invoke these
two switches. This evidence covers controlled shutdown and synthetic saves.
Live producer shutdown, physical storage faults and release qualification
remain outside these checks.
