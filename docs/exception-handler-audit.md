# Empty exception handlers in the Windows recorder and shared sources

[Issue #115](https://github.com/ju57/f10-recorder/issues/115) audits the
[guard inventory](../tests/Guards/baseline.txt) at `f1ee0f0`. Start with the
three ownership checks below. They test what a caller can conclude after a
second failure. An empty handler alone does not establish a defect.

## Reconcile the baseline

[PR #111](https://github.com/ju57/f10-recorder/pull/111) left 20 entries.
Run `git diff f2c608c f1ee0f0 -- tests/Guards/baseline.txt` to see the only
two removals, both in [ReplayExportProcess](../projects/F10Recorder.Windows/ReplayExportProcess.cs)
under [#114](https://github.com/ju57/f10-recorder/pull/132). Neither needs
another implementation in #128.

| Removed operation | Earlier outcome and ownership | Current disposition and evidence |
| --- | --- | --- |
| RetainUntilExit, 9D356659 | Event registration could throw InvalidOperationException and silently strand the process and protected leases even after exit. | Recheck that handle immediately. On uncertainty retry up to 20 times at 250 ms intervals, then report and retain. ReplayDecodeLeaseChecks injects registration failure and checks protection through GC and release after exit. |
| ReleaseIfExited, D2C69F35 | After confirmed exit, a filtered process disposal error such as InvalidOperationException was silent. Lease closure still ran. | TryRelease reports disposal failure and continues lease closure. ReplayDecodeLeaseChecks checks concurrent notifications and exactly one release, without injecting process disposal failure. |

The 18 remaining rows below identify operations by source and method.
[Rules.cs](../tests/Guards/Rules.cs) hashes the enclosing try statement's
tokens. Hash prefixes distinguish the two FieldIssue blocks. The two
identical diagnostic calls have distinct owners. Tests are mapped by
source inspection. “Adjacent” means the test exercises related behavior
without establishing this exception path. Test names refer to files in
[WorkerChecks](../projects/F10Recorder.WorkerChecks/) unless qualified.
No runtime fault injection or live capture was performed for this audit.

## First checks for [#128](https://github.com/ju57/f10-recorder/issues/128)

Use bounded offline doubles. Preserve the first failure and check resource
ownership separately. Only change behavior in a follow-up with a failing
control. Keep the existing guard entries until the corresponding operations
change.

### 1. Staged export

| Operation and expected failure | Caller and owner | Existing evidence and decision |
| --- | --- | --- |
| [ReplayStagedProcess.Join](../projects/F10Recorder.Windows/ReplayStagedProcess.cs), IOException from AbortAndJoin on timeout or missing producer proof | Join rethrows the original error. Fail keeps the first error. Abort marks the operation aborted and explicitly retains it on those two paths. Inputs remain borrowed. | ReplayStagedProcessChecks covers failed Join and separately a blocked launch during explicit abort. Check both failures together before deciding whether secondary closure status needs to surface. |

- **Control.** Feed a verified input, join the feeder and observe a successful
  child exit. Require Stopped, FeedJoined and a successful receipt.
- **Fault.** Hold launch behind a gate and call Join before feeding on the
  owner thread. Let abort reach its short test deadline. Require the original
  unfed error, Aborted, no FeedJoined, no Stopped and RetainedForChecks.
  Release the gate in a finally block and drain the child. A later exit must
  never certify the rejected boundary. If the owner can release inputs early,
  fix retention first. Keep secondary diagnostics separate from the primary error.

### 2. Capacity shutdown

| Operation and expected failure | Caller and owner | Existing evidence and decision |
| --- | --- | --- |
| [ReplayStorageCoordinator.CompleteCapture](../projects/F10Recorder.Windows/ReplayStorageCoordinator.cs), late capacity query fault such as IOException | TryComplete clears the completed task before rethrowing. The closer ignores the result and fault. Once the producer is absent and supervisor and query have closed with no seal pending, it can release growth. An existing stop stays held. A previously healthy close can still reach CompleteNormally. | ReplayCapacityMonitoringChecks covers a blocked observer, delayed release and competing closers. CoreChecks/ReplayCapacityObservationChecks verifies that TryComplete propagates an IOException. Distinguish an obsolete fault from one that should have stopped active capture. |

- **Control.** Complete a healthy query during normal shutdown. Require the
  exact generation's claim to release once after both closure proofs and no
  spurious stop. Repeat without producer proof and require retention.
- **Fault.** Park a query, begin completion, then throw IOException inside
  the drain window. Compare an already stopped generation with a normal
  shutdown. Require no freshness credit, no release while running and no
  clearing of a prior hold. Also fault before the active supervisor polls
  and let it consume the fault before shutdown. Require a stop in that case.
  If closing can erase an active safety failure, preserve its cause and hold.
  Do not treat a discarded post-stop result as fresh capacity or infer a leak
  from a closed task's exception. See [storage admission](storage-admission.md).

### 3. Audio teardown

All three operations are in [LoopbackAudio](../src/LoopbackAudio.cs).
[ReopenChecks](../projects/F10Recorder.LoopbackChecks/ReopenChecks.cs)
exercises blocked writes, bounded disposal, endpoint stop counts and
transport failure. Those checks do not inject the three cleanup faults.

| Operation and expected failure | Caller and owner | Decision and paired checks |
| --- | --- | --- |
| Dispose, IOException closing the owned destination | Disposal is marked before stream disposal. A thrown close error is lost and another Dispose returns immediately. The outer worker join waits up to 1500 ms off-worker. ProducerAbsent tests worker liveness, not stream closure. | Compare a close that wakes a blocked writer with one that throws before waking it. Require bounded return and false ProducerAbsent while blocked. Release the writer independently and check eventual absence and actual stream closure. If still open, preserve a cleanup failure and an owner for recovery. |
| CaptureEndpoint, thrown interop error such as InvalidComObjectException during Stop | Finally continues freeing the format and releasing interfaces. The original capture outcome survives. PreserveSig also allows a failing HRESULT with no exception, currently ignored. | Compare successful Stop against a negative HRESULT and a thrown stop error after Start. Verify one stop attempt, remaining releases and preservation of an injected transport error. Distinguish expected device loss from an unexplained stop failure before reporting either. |
| Release, invalid wrapper or ArgumentException from ReleaseComObject | A thrown release error is invisible and later releases can proceed. Successful release of that reference is unproven. IsComObject is outside the catch. | Compare normal release with a throwing first release. Count attempts on remaining interfaces, preserve the original failure and check teardown across a reopen. Report uncertain cleanup once if needed. Avoid blind repeated releases of shared wrappers. |

#### Teardown controls after the audit

[TeardownChecks](../projects/F10Recorder.LoopbackChecks/TeardownChecks.cs)
runs the linked recorder loop with virtual endpoints. A failed close leaves
the writer live until independently released. The test models the final
pipe disposal by [CaptureSession](../src/ReplayEngine.cs). Worker absence
alone cannot certify closure. The join budget excludes time inside the
stream and synchronous log I/O.

For each started client the controls count one Stop and four interface
release attempts. The virtual endpoint shares one object across interfaces.
These counts cannot establish native reference counts or successful release
after an exception. Cleanup continues without retrying a shared wrapper.
A transport failure retains its identity. The recovery control checks the
reopened PCM timeline byte for byte.

Unexpected close, Stop and release failures now log the first HRESULT per
operation per process, subject to log availability. Known device loss at
Stop follows the existing recovery policy without a cleanup warning.
Cleanup diagnostics leave capture and save outcomes unchanged.

## Other operational paths

| Operation and expected failure | Caller and ownership effect | Evidence and disposition |
| --- | --- | --- |
| ReplayExportProcess.Run, filtered Win32Exception or InvalidOperationException on final wait or exit-code read | First cleanup failure remains recorded. A successful wait can prove absence even if reading the code fails. Without proof the process and leases go to RetainUntilExit. | ReplayDecodeLeaseChecks is adjacent. Retain the filter. Compare a confirmed wait with two failed observations and verify transfer only for uncertainty. |
| [CaptureSession.Dispose](../src/ReplayEngine.cs), InvalidOperationException or Win32Exception on final wait or exit-code read | Process wrapper disposal proceeds. A failed wait cannot prove absence. A completed wait can survive a failed code read. CaptureProducerAbsent also requires audio absence. | PlaybackControllerChecks is adjacent. Keep the conservative flag. Contrast successful exit with a throwing wait and require storage retention on uncertainty. |
| [ReplayCompletedHistory.Work](../projects/F10Recorder.Windows/ReplayCompletedHistory.cs), filtered read, access, unsupported format, cancellation, deadline or overflow failure | No failed parse supplies a prepared index. Requests can parse afresh. An opened ticket can remain in history without metadata until eviction or retirement. | ReplayCompletedHistoryChecks covers a cancelled builder and metadata misses. Keep fallback. Check good input against a parse timeout with no false hit and balanced ticket release. |
| [WorkerProtocol.EnsureWorker](../projects/F10Recorder.Windows/WorkerProtocol.cs), IOException, cancellation or timeout except protocol mismatch | A failed probe falls through to launch and another call under the profile launch lock. Mismatch propagates. The child wrapper is disposed independently of worker lifetime. | ProfileWorkerChecks checks reconnect. SecurityChecks rejects an old reply at CallAsync. Keep the filter and compare missing worker with incompatible reply at EnsureWorker, requiring no launch on mismatch. |

## Diagnostics and optional metadata

| Operation and expected failure | Caller and ownership effect | Evidence and disposition |
| --- | --- | --- |
| [CaptureLifecycle.Report](../projects/F10Recorder.Windows/CaptureLifecycle.cs), arbitrary diagnostic callback error | A broken sink cannot interrupt status fan-out or own capture lifetime. | CaptureStatusChecks is adjacent. Keep isolation and test a throwing sink with a later healthy observer. |
| [RecorderWorker.Snapshot](../projects/F10Recorder.Windows/RecorderWorker.cs), InvalidOperationException or Win32Exception sampling a disappearing UI | Status still returns, possibly with partial UI metrics. The worker keeps its attachment lifecycle. | No direct sampling fault check identified. Keep status available. Compare live and exiting UI samples so missing CPU cannot look like a fresh measurement. |
| [ReplayCache.Maintain](../projects/F10Recorder.Windows/ReplayCache.cs), timing callback throws while timing.Error is set | Original maintenance failure propagates. The callback has no storage authority. Its own exception can propagate on a healthy pass. | ReplayMaintenanceInventoryChecks collects timings. Keep the filter and test a throwing callback on both healthy and failed inventory. |
| ReplayCache.Report, diagnostic delegate throws | Save or cleanup outcome stands. The sink cannot change publication or release inputs. | ReplayOwnershipChecks covers adjacent trace isolation. Keep isolation and compare normal and throwing sinks after publication. |
| [ReplaySaveNotifications.Report](../projects/F10Recorder.Windows/ReplaySaveNotifications.cs), exception formatting or reporting fails | Other observers can still run. Reporting cannot reverse a save or take ownership of it. | ReplayOwnershipChecks covers throwing notification observers. Keep isolation and add an exception whose ToString throws alongside a normal one. |
| [Log.Write](../src/Settings.cs), IOException or UnauthorizedAccessException during directory enumeration, rotation, deletion or append | The caller continues without a durable diagnostic. Old files may remain. No replay ownership changes. | No direct sink fault check identified. Keep best effort and compare writable and denied isolated log paths. Never report recursively to the same sink. |
| [ApplicationFolders.WindowApplication](../src/ApplicationFolders.cs), process exit or access race such as ArgumentException or Win32Exception | The temporary process wrapper is scoped. DisplayName can use executable metadata, its stem or Unknown application. Folder naming cannot change capture target. | No direct lookup race check identified. Compare live and vanished PID, then narrow to observed lookup failures if fallback remains intact. |

## Filtered path validation

Both [Settings.FieldIssue](../src/Settings.cs) handlers convert
ArgumentException, NotSupportedException or PathTooLongException to a field
message. Neither opens a file or reserves storage. Keep both filters.

| Operation | Caller outcome | Existing evidence and proposed check |
| --- | --- | --- |
| EB4FBA01, replay cache | Empty selects the default. Invalid path returns “Choose an absolute replay-cache folder.” | CoreChecks/StorageBudgetChecks covers custom and null settings. Compare a valid absolute path with an absolute path containing an embedded NUL. |
| 0204EE26, output or screenshots | Invalid path returns “Choose a valid save folder.” | CoreChecks/Program covers normalization and blank screenshots. Compare valid and embedded-NUL paths for each field. |

Limit the first remediation pass to the three numbered groups. Keep
diagnostics off the per-frame path and preserve the [coding standards](coding-standards.md).
This inventory changes no catch, suppression, guard baseline or release gate.

## Reconciliation for [#149](https://github.com/ju57/f10-recorder/issues/149)

The tables above preserve the original findings and proposed experiments.
At `87d14c3`, six of the original 20 entries have left the baseline.
The other 14 still protect specific outcomes or have the constraints below.
The controls exercise the unchanged product. No new exemption is needed.

### Ownership and recovery

| Original operation | Disposition and offline evidence |
| --- | --- |
| 1. ReplayExportProcess.RetainUntilExit | Removed by [#132](https://github.com/ju57/f10-recorder/pull/132). ReplayDecodeLeaseChecks forces registration failure. Protected bytes survive GC until the exact benign child exits. |
| 2. ReplayExportProcess.ReleaseIfExited | Removed by #132. Concurrent exit callbacks release once. Disposal errors are reported separately. The test does not force Process.Dispose to throw. |
| 3. ReplayStagedProcess.Join | Retain. [#153](https://github.com/ju57/f10-recorder/pull/153) and ReplayStagedProcessChecks compare successful feeding with an unfed Join and timed-out abort. The original rejection survives, the borrowed input stays live and late exit cannot certify the boundary. See [retention limits](staged-export-retention.md). |
| 4. ReplayStorageCoordinator.CompleteCapture | Retain. [#169](https://github.com/ju57/f10-recorder/pull/169) and ReplayCapacityMonitoringChecks distinguish healthy, missing-proof, late-fault, prior-stop and active-fault shutdown. A discarded drain fault grants no freshness. Active faults stop capture, prior holds survive and missing producer proof prevents release. |
| 5. LoopbackAudio.Dispose | Removed by [#202](https://github.com/ju57/f10-recorder/pull/202). TeardownChecks compares successful close with failure before wake. The blocked writer still needs independent release. |
| 6. LoopbackAudio.CaptureEndpoint | Removed by #202. A negative Stop HRESULT or thrown error leaves the transport failure intact and remaining releases attempted. Expected loss is handled separately. |
| 7. LoopbackAudio.Release | Removed by #202. A failed release does not skip later attempts. Virtual reopen checks preserve PCM. The three process-wide diagnostic flags limit reporting to the first unexpected failure per operation outside packet processing. Native COM release remains unproven. |
| 8. ReplayExportProcess.Run | Retain the filtered second observation. The first wait error remains on the receipt. A successful wait proves absence even if reading the code fails. ReplayDecodeLeaseChecks covers retention downstream. The concrete process handle has no deterministic double for two failed observations. |
| 9. CaptureSession.Dispose | Retain. A failed final wait cannot supply producer proof. A successful wait still needs audio absence. Capacity checks exercise the missing-proof consequence. No live engine termination or exit-code race was induced. |
| 10. ReplayCompletedHistory.Work | Removed by [#158](https://github.com/ju57/f10-recorder/pull/158). ReplayCompletedHistoryChecks contrasts prepared hits with injected I/O failure. The failure count advances, no index or metadata bytes appear, and the protected input yields 60 pictures on fresh parse. |
| 11. WorkerProtocol.EnsureWorker | Retain recovery under the launch lock. The filter excludes protocol mismatch even though it derives from IOException. SecurityChecks covers mismatch at CallAsync. Launch and reconnect require a profile and child process, outside these isolated controls. |

### Diagnostics and validation

| Original operation | Disposition and offline evidence |
| --- | --- |
| 12. CaptureLifecycle.Report | Retain. The transition check compares working and throwing sinks. Both deliver the Starting transition once. |
| 13. RecorderWorker.Snapshot | Retain status availability. A UI exit between Refresh and CPU sampling can leave partial metrics. There is no injected process sampler. Treat those metrics as optional and do not infer fresh CPU data or attachment loss. |
| 14. ReplayCache.Maintain | Retain the error filter. ReplayMaintenanceInventoryChecks sees the observer exception on a healthy pass and the exact inventory exception when both throw. |
| 15. ReplayCache.Report | Retain. The publication check compares normal and throwing Saved diagnostics. Both leave one report, published output and cleared busy state. |
| 16. ReplaySaveNotifications.Report | Retain. Ordinary and unprintable exceptions precede a healthy finish observer. It receives success once and another save succeeds. |
| 17. Log.Write | Retain best effort. A file in place of the log directory prevents a write without altering the first entry. Restoring the directory allows the next write. This does not guarantee durable logging. |
| 18. ApplicationFolders.WindowApplication | Retain optional naming. Missing executable metadata falls back to process name, stem or Unknown application. A disappearing PID between window lookup and process access requires a native timing race. Only the fallback was exercised. |
| 19. Settings.FieldIssue EB4FBA01 | Retain filtered cache validation. An absolute path passes and an embedded NUL yields the cache-specific message. |
| 20. Settings.FieldIssue 0204EE26 | Retain filtered save validation. Both output and screenshot folders pass with valid paths and reject embedded NUL with the save-folder message. |

Rows 12 and 15–20 run in the Windows CI `--replay-output-validation` route
via [ExceptionHandlerChecks](../projects/F10Recorder.WorkerChecks/ExceptionHandlerChecks.cs).
These fixtures use synthetic files and controlled export outcomes. They cannot
establish playable output, native termination reliability or live A/V quality.
