# Staged export after a failed Join

Refs #146

The Windows product at `1412cde` passed both controls from
[the exception audit](exception-handler-audit.md#1-staged-export).
Before this change the suite exercised an explicit abort timeout separately
from a failed Join. The new check combines them. No product or exemption
change was needed.

## Reproduce

With the pinned SDK on Windows, run the existing CI route from the repository root.

```powershell
dotnet restore projects/F10Recorder.WorkerChecks --locked-mode
dotnet run --project projects/F10Recorder.WorkerChecks -c Release --no-restore -- --staged-process-checks
```

[WorkerChecks](../projects/F10Recorder.WorkerChecks/ReplayStagedProcessChecks.cs)
passed twice with the added control.

- **Normal feed.** Two candidate checks preceded the verified 1,024-byte feed.
  Its SHA-256 matched. The simulated child returned a successful exit receipt,
  Stopped and FeedJoined were true and the borrowed stream stayed open.
- **Pending launch.** CheckUnfedJoinDuringLaunch holds the fake launcher behind
  a gate. On the original owner thread, Join threw
  `Unfed or aborted staged process cannot certify a boundary.` After the 30 ms
  test cleanup deadline, Aborted and RetainedForChecks were true. Stopped and
  FeedJoined were false and there was no receipt. The constructor's borrowed
  owner survived collection and stayed open. No stream was submitted to Feed.
- **Late exit.** The finally block opened the gate and drained the operation.
  Stopped and FeedJoined now indicated cleanup. Despite a successful receipt,
  Aborted stayed true, Join still rejected the boundary and Pump rethrew the
  original exception instance. The caller could dispose the borrowed owner
  after staged disposal.

## Disposition

Keep the existing [Join handler](../projects/F10Recorder.Windows/ReplayStagedProcess.cs).
Abort records uncertainty and retains the operation before throwing. Suppressing
that secondary exception preserves the caller's first failure. The static
uncertain list keeps the operation registered even after successful drain and
disposal clears its borrowed list. This check establishes protection through
cleanup, without establishing reclamation of the operation itself.

The launcher simulates exit. These results cover neither native kill failures
nor live capture, export performance or release qualification. The existing
blocked-write case separately covers a submitted source during cancellation.
