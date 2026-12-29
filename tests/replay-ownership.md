# Replay ownership checks

The supplied output-demand integration and its separate independent cases are
described in [output demand checks](replay-output-demand.md). Production demand
remains unmeasured pending reference calibration; this is no storage-safety
acceptance claim. Production capture/output admission now requires qualification. The known-input-only fixtures below remain measurement controls without the production account ledger; see [producer commitments](../docs/storage-admission.md).

Run `./tests/replay-ownership.ps1 -Plan` to preview effects, then
`./tests/replay-ownership.ps1` to build and run the file-only checks. The pinned
SDK and locked dependencies are used. Evidence is written to a unique ignored
`artifacts/replay-ownership-*` directory, including `verification.json`.
The hard-link check needs ordinary filesystem access; a restricted sandbox can
deny links with Win32 error 5 even when the copy fallback works.

### Monitor interruption

The monitor cases use synthetic frame counts, display identities and files.
With a moving media clock, the same count at 10 and 11.25 seconds must
signal a stall at 11.5 seconds. A Save during drain must wait. After closure,
a Save at 6 seconds following loss at 3.25 seconds ends at 3 seconds and
reports the gap. A replacement with 0.99 seconds cannot displace the
retained history. At one second the new session owns subsequent requests.
These cases do not launch a producer or time the visible warning.

A paused screenshot can use a primary output before any replay has
selected one. It cannot bind the replay itself. A replay selection that
appears during the request must agree with the requested monitor.
Reject missing, substituted or re-enumerated monitors before publishing
an image. These checks use synthetic monitor identities. The [closed
host](replay-output-demand.md#--replay-storage-host-resume) also changes
the primary while the client prepares to hide its controls.

A producer failure alone does not establish that the monitor or window
disappeared. The stopped session still reports a gap on Save. Exercise
an audio error, a video stall and two topology changes before drain. Keep
the first cutoff through a synchronous Save callback and a later Pause.
Also check the old Save through an empty replacement and recovery. The
desktop must remove stale readiness and shortcut instructions while storage
blocks new saves, without hiding an accepted result or changing Pause intent.
Check the reason across the worker reply and the Save shortcut. A storage
hold must still explain a refusal when a paused session has no footage.
Keep the first interruption time through Pause. A system change alone does
not prove display or window loss. Exercise a stalled display and a minimized
or closed target separately. Deliver a completed Save and a Resume together
and check that dismissing either notice leaves the other one visible.
Repeat with an accepted Save followed by Skipped in the same worker
reply. The first result must keep its gap and duration. The second keeps
the requested time. Check individual dismissal through the hidden controls,
the three simultaneous results and reuse of a free slot in delivery order.
The desktop bounds the waiting notices to another worker event history.
An overflow warning is local to presentation and does not change admission.
Separately, check the at-rest profile before there is an engine. An existing
hold, a failed first admission, an empty voluntary pause and a profile
awaiting activation must give the correct shortcut and control replies.

### Cache budget

The storage slice uses `ReplayCacheBudgetBytes`, a positive decimal-byte
preference defaulting to 10,000,000,000 bytes. Portable Settings validation
rejects a budget below the nominal video-only history requirement; that is an
impossibility check, not a calibrated sufficient audio/container/burst estimate.
Run CoreChecks with `<output> --storage-budget-only` for the focused preference
cases. The full CoreChecks route also runs these cases and creates larger clock
fixtures; include those outputs in the experiment's artifact budget.
The Settings editor preserves the loaded custom budget when submitting
an unrelated edit. Its offscreen correction/Apply check submits a literal 30 GB
budget while correcting FPS and verifies the acknowledged value, without adding
storage controls or activating capture in that historical test. The separate
[Storage controls](storage-controls.md) route now verifies the editable budget,
three inset pickers and cache-location persistence. See the existing Desktop-only route in
[profile migration checks](profile-migration.md); retained worker snapshots are
historical inputs, not a new actual-worker persistence trial.

Production ReplayEngine supplies the configured budget and complete profile
cache root to ReplayCache. Startup retains old session directories. Cache
inventory includes retained/retiring sessions and snapshots; volume/file
identities prevent hard-link names or lifetime pins charging the same allocation
twice. Independent copied files count separately. Pending snapshot copy/concat
allocations reserve only their unmaterialized remainder. Save admission assumes
copy fallback and rechecks before fallback growth. Each accepted request retains
its own claims. Failed cleanup does not establish reclaimed capacity.
Acquisition maintenance checks aggregate pressure even before completed footage
is available. Native file observations require identifiable local volumes and
reject reparse entries, unknown identity/allocation and permission errors.

Owned snapshot and retired-session directory removal now share the inventory
gate; successful cleanup cannot remove paths from an in-progress maintenance
scan. Retired-session registration is released in the same critical section.
Export, slow copies, task waits and source disposal remain outside that gate.
Two event-controlled regression schedules pause a real inventory observation,
request successful save cleanup or retirement, then release the observation and
await maintenance plus cleanup. They check deletion did not complete during the
held observation, successful publication stayed successful, and unrelated
footage stayed available. Bounded event timeouts guard the schedule; they are
not storage/performance measurements. Unknown, permission and inconsistent
observations still fail admission rather than being treated as reclaimed space.

The storage fixtures use tiny files and literal controlled allocation metadata
through ReplayFiles. They cover shared versus distinct identities/volumes,
retained old inputs, blocked retiring exports, copy growth, partial allocation
reconciliation, cleanup failure, invalid observations and overflow. The existing
retention-limit fixture now represents its large length as metadata rather than
creating a large file. Existing save/pin/publication regressions continue to use
ordinary local files and controlled export results. The module reports unknown
inventory as nullable usage plus a reason; ReplayEngine's existing numeric cache
metric uses -1 for unknown, rather than reporting an empty cache.

Known-input capacity admission additionally checks the snapshot's actual local
volume using caller-available bytes from `GetDiskFreeSpaceEx`. Copy lengths and
the exact UTF-8 concat text round up using the target allocation unit. All
snapshot targets share one volume/capacity pool; source-volume free space cannot
fund a different target. This is an in-memory commitment for the current profile,
not an operating-system allocation, quota or cross-process disk lease.

Admission installs the finite plan under the replay gate only after budget and
capacity checks. A later completed segment may enlarge it; the replacement plan
must fit before copying, or the accepted request reports failure. The initial
request does not have a proven unfinished-tail bound. Copy fallback and concat
growth recheck capacity. Inventory precedes the fresh capacity sample; only
`max(0, planned bytes - observed target allocation)` remains to be charged.
Already allocated cache/snapshot bytes reduce measured free space and are not
subtracted again. Hard-link success discharges its copy claim. Volume and
allocation unit must still match the accepted target before a materialized
extent can reduce that claim; changed/unknown/denied/invalid/overflow observations
fail. Each waiting request reserves its own growth so another submission cannot replace those claims.
P05 budget preflight and acquisition maintenance retain their separate budget
checks without adding this save-capacity observation as a new stop condition.

Ten additional file/export cases cover target-unit rounding, literal equality
and one-byte shortages, same-volume aggregate demand, materialized remainders,
sampling order, hard-link/fallback, target volume/unit changes, observation
errors, late plan extension and concurrent retirement. They retain the original
41 replay regressions. A read-only production observer check compares an ordinary
task directory, its `.` alias and absent descendants without creating those
descendants, and rejects a regular-file ancestor. Other volume/capacity values
are controlled metadata, not physical second-volume or quota qualification.

This is partial issue #13 work. Output/finalization and unfinished-tail
commitments, below-5-GB warnings, stop-before-below-2-GB acquisition, persistent
explicit Resume, manual storage, Recovery UI, folder controls and reference
margin calibration remain pending. [The P05 worker route](profile-migration.md#budget-reduction-preflight-p05)
checks actual Apply reductions; module checks separately cover its read-only
proposed ceiling, finite equality and pending copy demand. Physical block sharing beyond
hard links, compressed/sparse/ReFS/dedup/quotas, supported path/race behavior,
actual stop timing and media integrity need separate qualification. The existing
automatic capture recovery does not satisfy low-space Resume requirements.

The dedicated WorkerChecks entry point runs before recorder initialization.
It constructs the production `ReplayCache` with controlled capture state and
export outcomes. Manifests, snapshot files, pruning, partial-output cleanup and
publication use real local files. Completion signals control copy/export/wait
ordering; the segment-timeout check advances a modeled clock. Fixture files
are not playable media. No UI, shortcut registration, recording engine, GPU,
desktop/audio capture, startup writes or installation is involved.

The checks cover admission versus retirement, pinning during pruning and
copying, hard links and copy fallback, failed copies and subsequent saves,
export/start/timeout/output/publication failures, separate cleanup diagnostics,
stop and retirement during each save phase, profile-wide busy rejection,
orderly close, stale triggers and first-stop cutoffs, monitor application
sequences, completed manifests and audio pre-roll, fractional concat durations,
keyframe selection, retention limits, codec export arguments and throwing
notification observers. Regression checks also cover missing-cache status and
ordered notices for consecutive saves: an older completion must precede the
next save's start notice without holding save admission busy. Previously saved
files must survive every scenario.

An accepted save retains its original source, cutoff and destination. Closing a
selected window stops acquisition but preserves completed footage. Retirement
rejects new requests and waits for an accepted save before releasing the old
session's process job and files. Monitor capture remains one timeline across
application changes. A final MP4 rename establishes publication; cleanup and
notification failures do not reverse that outcome.

Orderly engine shutdown waits for retirement to finish rather than abandoning
it after a fixed join timeout and releasing protected profile ownership. The
existing segment wait and export timeout remain in effect; filesystem I/O can
still delay orderly shutdown. Forced process termination is not crash recovery.

Portable CoreChecks continue to exercise selection and clock rules. Windows CI
runs this suite without capture. The worker, window, audio-clock and migration
suites remain separate native/hardware acceptance checks; this suite does not
establish playable output, perceptual A/V alignment or gaming performance.

## Launch effects

These route-specific declarations are indexed by [test-effects.md](test-effects.md).
Read the selected route's complete effects and bounds before execution.

### F10Recorder.WorkerChecks --replay-retirement

`F10Recorder.WorkerChecks --replay-retirement <fresh-root>` exercises the real
supervisor retirement method with tiny nonmedia files and an isolated account
authority. A paused supervisor must finish an environment reset without
consulting a window provider that throws on every query. It must remain
paused and unready. Read the supervisor request just before Resume.
That poll must stay paused. The next poll must use the Resume request
when reporting discovery failure, even if the earlier poll finishes late.
A separate supervisor resumes against a provider that
fails once and then reports a minimized window. The pending resume must
allow the normal retry delay and the target must remain unready.
Repeat with a new explicit restart after the failure. It must interrupt
the pending Resume delay and discover the minimized window before the
original retry is due.

Three closed, two-second nonmedia sources cover a voluntary Pause, Pause
after display loss with a pending topology change and Pause after window
loss. Hold the supervisor before detaching the source and reject Save
until the drain completes. Check the original cutoff, session identity,
loss reason and actual publication of a controlled 2 KiB sentinel.
Resume must wait for an accepted export. While that export runs, check
that a second press is rejected and the worker still reports the original
request. After publication, expect two seconds buffered and zero eligible
with Only new footage enabled. Switching to full replay must restore Save.
Check a later storage stop and a fresh, empty replacement on Resume.
Test a durable stop separately from the in-memory stop. Check that Save,
availability, metrics and Resume consult the storage hold outside the
engine admission lock. A transient failure at closure permits one retry.
A later failed status poll cannot retire a verified timeline. A persistent
read failure must keep the original files, block Save and stop capture.
No sentinel is a playable file. The worker and real MP4 evidence is
described in the [capture investigation](../docs/research/capture-presentation.md#saving-confirmed-history-while-paused).

Also inject a topology change during the display drain and compare it with
an explicit restart. Validate two-picture synthetic transport tails with
complete, shorter, missing and shifted audio tracks. A bad last row may
use only the immediately preceding verified boundary. When both readings
fail, confirm that repeated requests leave the timeline unavailable.
During a controlled window return, hold the old export across an empty replacement and a
usable replacement. Both must open before releasing the export. Verify
separate publications, session identities and the first Save's disclosure.
Repeat with a topology notification during the return. In each pause case
verify that the status observer runs outside the replay admission lock.

Stop for storage while the replacement is still empty. Check the in-memory
stop and an independent durable hold separately. Keep the same hold, the
empty replacement's manifest and the last confirmed recording's manifest
and segment through shutdown. The already accepted export must complete.
Reject a new Save. Test availability and submission immediately after
the durable stop, before setting Pause. The hold read must stay outside
the replay admission lock.

With a controlled display source, request Save from the interruption
callback itself. The cutoff must already be frozen, with neither an
offer nor an accepted request during the drain. After confirmation,
check that the result discloses the gap. Send two topology changes before
drain and require the first cutoff. Repeat with Pause between the changes
and the supervisor's next observation on both source types.

For the failure case hold the old export until the replacement opens.
Fail disposal of the old source and block the engine's failure callback
while shutting down. The supervisor must finish, but shutdown must wait
for the callback. Require a storage hold, the original inputs and the
accepted output after release. Record failures in the same report as the
other retirement cases, including discovery and reset errors.

Hold four old session cleanups pending, including a control without a
Save. Before starting another producer the supervisor must report recovery,
keep confirmed history available and wait for an earlier cleanup to finish.
A reset or shutdown can still retire the current session. Verify admission
with the first released slot, shutdown while blocked and completion of
accepted Saves.

The paused retirement cases use a controlled export thread that waits while
source metadata/diagnostic closure fails, then verifies accepted
work drains, failed inputs remain and a hold is reported. A healthy control
still retires its inputs. No capture-session constructor, engine child, audio,
GPU, account model, user profile/startup write or installation runs.
The native notice check also starts from current held state without a preceding
notification event; it covers initial attachment, dismissal and later holds.

### WorkerChecks --replay-producer-recovery

`WorkerChecks --replay-producer-recovery <fresh-root>` uses four bounded nonmedia
fixture children (two leaders and two waiting children), current-user protected
tiny files and native named process jobs. It terminates only its exact owned
leaders, deliberately retains a job handle to keep a child alive for the negative
control, then closes it and observes that exact child exit. Each child self-bounds
at 15 seconds; startup/exit waits are bounded. Reports and failure files remain.
There is no recorder/engine/probe, GPU, capture/audio, visible UI, shortcut,
startup, installed-recorder or vendor action. Native job and hard-link routes
need an ordinary Windows token when a restricted sandbox denies those operations.

### --replay-construction-closure-checks

`--replay-construction-closure-checks` uses controlled disposable owners and
in-memory request/receipt state. It checks that diagnostic presence or erasure
cannot create or release producer ownership, failed closes stay uncertain, and
guard-only failures do not conceal confirmed closure. It creates no files,
profiles, devices, UI or child processes. `--replay-worker-pilot-manifest-checks`
parses bounded synthetic byte arrays through the actual pilot manifest reader;
it checks same-buffer hash binding, complete member sets, case-insensitive
duplicate rejection and size limits. It opens no runtime files or devices and
does not qualify the real runtime or a recording candidate.

### --replay-decode-lease-retention

WorkerChecks `--replay-decode-lease-retention <fresh-root>` is a separate bounded
nonmedia process-lifetime control. It launches one private-event child with a
ten-second self deadline and checks real immutable/no-delete file leases across
GC and exact child exit. Parent limits are25seconds,512MiB and1024handles; child
limits are256MiB and256handles, with a2MB output cap and60GB free floor. Use a
fresh reviewed hash-bound plan and30second outer controller. It opens no media,
capture, playback, device, UI, worker, catalog, startup or vendor-preference route.
This exercises retained ownership, without manufacturing an unkillable decoder
or claiming coverage of an actual failed native kill.

### FIFO and new footage

See also [closed worker checks](#closed-worker-checks) for the actual pipe and exports.

Preview `WorkerChecks --replay-queue-plan` and run `WorkerChecks --replay-queue-checks <fresh-root>` for the queue subset of the ownership suite. The checks use tiny nonmedia files, native NTFS hard links, a private reservation ledger and a controlled exporter. The worker-death check starts one task-owned helper with a 15-second deadline and verifies its process identity and exit. No capture, codec or visible window runs.

#### Closed worker checks

Build WorkerChecks with the pinned `F10QueueEnginePath`. Use a fresh private root under ignored
artifacts on NTFS for each run. Preview the corresponding plan before running a case.

| Preview | Run | Coverage |
|---|---|---|
| `--closed-queue-plan` | `--closed-queue-checks <fresh-root> <fixture>` | Five exports with a 30-second history, a fourth press, one attach-only client, pruning and retirement |
| `--closed-new-footage-plan` | `--closed-new-footage-checks <fresh-root> <fixture>` | Nine exports with a 10-second history, policy changes, a failed predecessor, two waiters, expiry, Pause and Resume |
| `--closed-cancellation-plan` | `--closed-cancellation-checks <fresh-root> <fixture>` | Nine published exports with a 10-second history, five targeted cancellations, late rejection, checkpoint recovery and retirement |

The read-only fixture consists of 62 generated one-second H.264/AAC transport segments numbered
from zero and their CSV. The aggregate SHA-256 in `ClosedQueueChecks` binds the exact input.
An unavailable fixture leaves this check outstanding. Never substitute personal media.

The worker uses a private profile and real current-user pipes. It reads foreground application
metadata for folder routing. No capture, global
hotkey registration, device setup or installation occurs. The closed supervisor supplies
two independent sessions, controlled cutoffs, a shortened history window and a
test-only storage model. Real volume claims, protection, retirement, export and publication run.
Each saved clip gets a further audio decode to a null sink. Each must start at zero and contain the expected
number of 48 kHz stereo samples without a gap.
This does not qualify capture headroom, live source switching, continuous A/V or performance.

The queue case counts segment reads between consecutive worker replies.
Each sampled reply must read the list once, including after window loss.
Check the same 9.75 seconds of retained history with Only new footage on
and off. The previous Save covered the full interval, so only full replay
can save it again. See the [integration results](../docs/research/capture-presentation.md#replay-availability-after-integration).

The Only new footage case fails a save while a staged encoder is waiting for input. Its two
successors must recover from the last publication. Only the failed snapshot may remain in
that session. The case checks both an immediate rejection and a queued skip below one second,
the original press time, duration and history notices, and a fresh timeline after Resume.
For frame verification, compare each MP4 against the generated frames from the reported
start inclusive to end exclusive at 60 fps. Keep the comparison and output hashes.

The cancellation case sends an unknown ID before admission, cancels a waiting request by ID,
then fills its slot again. The worker cancels an active staged export after input authorization.
Both surviving waiters must start from actual published coverage. Additional controlled calls
target the managed MP4 writer, its final observation and the last native pre-rename check.
A cancellation immediately after rename must leave Saved intact. Compare each terminal ID and
timestamp with the original press. Verify that only the published files exist, no claims remain
and both sessions retire. File-only queue checks also inject late cancellation during cleanup
and notification, including a disconnected observer.

Allow 2 GB per case for private copies, scratch and exports and at least 64.5 GB free on the output
volume and 150 GB free on the Windows system drive for this route. The test checks its limits
during the wait for results and requests worker shutdown on exit. Keep logs, clips, reports and
any failed trials. The rolling cache retires under normal ownership rules. Only the staged engine
duplicate is eligible for verified retirement by `TrialCopies` after success and worker shutdown.

The controls cover the fourth press, exact-fit and one-byte-short storage, pruning and session retirement after a predecessor fails, native snapshot deletion, publication-based new footage, skipped requests, promotion under a competing writer and recovery of waiting claims after worker death.

The `fifo-new-footage-after-predecessor-export-failure` case queues a second request, runs maintenance and fails the first export before publication. With no successful prior save, the waiting request must keep its identity and export both original fixture pictures from the start of the session. Actual replay contents, A/V timing and resource scaling require separate qualification on the frozen build.

### ./tests/replay-ownership.ps1 -Plan

`./tests/replay-ownership.ps1 -Plan` previews the dedicated replay ownership
route without building or writing evidence. Running it exercises the same replay
module interface used by capture supervision, with local manifest/file fixtures
and controlled export outcomes. It opens no windows, registers no shortcuts,
launches no recording engine, uses no GPU, captures no pixels/audio, changes no
startup setting and installs nothing. Fixture output is not playable media and
does not establish live capture, A/V alignment or performance acceptance.

The same replay route checks known input-copy/concat capacity through controlled
volume/allocation/free-byte observations and tiny ordinary file/export fixtures.
Its production observer smoke reads actual local volume identity, allocation
unit and caller-available bytes for a task-owned directory, a lexical `.` alias
and absent child paths; observation does not create those children. It also
rejects a task-owned regular-file ancestor. No mount, reparse or ACL mutation,
physical second-volume test, real disk exhaustion, recorder/engine process or
startup action is added. Capacity is a point-in-time necessary input condition;
it is not output/finalization/tail sufficiency or protection against later
capture/external growth. See [known-input capacity checks](replay-ownership.md).
