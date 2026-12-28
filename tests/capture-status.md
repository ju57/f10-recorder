# Capture status and delayed delivery checks

Preview `./tests/capture-status.ps1 -Plan`, then run the script to build and execute
its dedicated WorkerChecks route. Evidence is written to a unique ignored
`artifacts/capture-status-*` directory as `verification.json`. `-NoBuild` uses the
existing `bin/capture-status` output. The pinned SDK and locked dependencies are
used. Windows CI runs the dedicated `--capture-status` route.

## Contract

The retry checks cover both supervisors' shared delay after repeated failures.
The pause check simulates minimization, a display reset and late output. Only
an explicit resume and a fresh attempt can restore readiness. These checks do
not time a real source return.

The window motion reader distinguishes a complete static sample from a
broken stream. End the input before the first picture, one byte short of
a full picture and after one complete picture. In each case require a
read failure if the stream ended spontaneously. The same end of stream
after a requested stop must stay quiet. A normal twelve-picture static
sample needs no warning. Inspect a spontaneous exit after joining the
reader. A nonzero exit must raise a warning and veto even a complete
movement sample. Exercise both outcomes with memory streams and controlled
process results.

Use the [motion checks](window-capture.md#loss-and-recovery) with the same
287 cells across the entire sample. Six distinct fresh acquisitions must
allow recovery even if bright and dark updates alternate and each bright
frame differs only slightly from earlier bright frames. Repeat with
the same dark background between successive readings. Changing alpha
alone must never make an old picture count again. A short loop, a paced
replay from before launch, duplicate
or decreasing stamps, a truncated or oversized record and a relative
clock alone must all leave the interruption in place. Check both kinds
of motion with old and current absolute times. A correctly framed native
source timeout must latch even before an encoder count. An unrelated
diagnostic or a slow startup alone must leave the ordinary deadline intact.

Point the reader at a missing private engine directory. Pausing must prevent
the attempt. When the approved engine is missing or fails verification,
the [explicit repair action](../docs/adr/0002-managed-recording-engine.md)
must replace a previous read warning. A successful verification clears
that repair advice. An interrupted read cannot clear a read error. A
complete static sample clears it and still requires motion to resume.
Keep the two-second retry interval and the same warning on repeated
failures. Give a read error and an unavailable engine identical wording.
The change in cause must still produce a new warning. Changing only the
wording of the same error must preserve the warning identity. After an
interruption, [repair must preserve the original Save source](replay-output-demand.md#--replay-storage-host-resume).
At an unsupported client size the size warning takes precedence.
Restoring a supported size alone must leave the interrupted generation
waiting for proof of return. The check never starts an encoder or reads
pixels from a window.

The worker observes producer exit and storage before checking the same
session for Save. It reads queue capacity, completed history and eligible
footage from one snapshot after those observations. A paused reply with
missing or empty history, an active producer or a storage hold must
keep Save off. A subsequent consistent reply can expose a stopped
session without granting recording readiness.
The [retirement checks](replay-ownership.md#f10recorderworkerchecks---replay-retirement)
exercise the session and export behind that reply.

Send a recovery warning and a successful Save in one batch. The warning
must use the source notice so the Save result cannot overwrite it. Include a
return to healthy capture in the same batch. Its ready notification must
leave the Save result and any missing interval visible.
The [hidden controls](storage-controls.md) exercise the desktop receiver.

Capture supervision owns the current immutable phase/readiness/message snapshot.
Its status-changed event is a wake-up signal: the owner-thread callback reads the
latest status at delivery, after the engine-generation/disposal guard. Historical
payloads cannot overwrite a newer state. Capture attempts have identities distinct
from replay sessions, including during initialization before replay registration.
Retired attempts cannot publish ready or non-ready observations.

When four earlier sessions are still closing, the supervisor waits between
producers. A different phase with identical text must not suppress the recovery
warning. Repeated polls in the same wait must leave retained Save available
without announcing another loss. A late poll cannot invalidate a new producer
or override Pause.

Only supervisor health/progress evidence can establish readiness. A status read
may reject readiness if the current capture process is unavailable; process
liveness alone can never establish or restore it. This is a point-in-time check,
not proof of advancing pictures or a guarantee about subsequent process lifetime.
Have a status read observe an exited process while the supervisor is
between polls. Repair must wait until the history is safe. Pause must
use the first observation as its cutoff and keep the interruption in
the saved result. Exercise the worker's metrics read with owner events
queued, before and after the first ready publication. A missing PID
before process attachment must leave startup alone. If the first
publication detects exit, the next poll must keep its cutoff.
A positive liveness probe, delayed healthy observation or repeated
frame count cannot by itself clear the cutoff.
Fresh supervisor progress on the same live attempt can. A new attempt
starts with no inherited cutoff. If its launch fails between polls, its
warning must replace the preceding display outage. Log each new cause
once even when the visible phase stays the same.
Pause/restart/shutdown invalidate immediately. Source loss invalidates capture
before acquisition draining, while completed footage can remain available for
saving. Rebinding starts a fresh attempt and independent replay timeline.

During selected-window startup, the prelaunch and audio connection checks
can detect a changed source before the worker attaches a process.
While accepting the audio pipe, the same predicate checks the native
window timeout at each connection poll. Only the same verified generation
can latch a stall. It must still pass the motion check after cleanup. The worker
reports that observation after releasing the producer lock and before waiting
for cleanup. It checks the source again without the generic encoder retry delay.
The controlled checks cover minimization, ambiguity, same-title replacement,
a new generation of the original window and superseding commands. They do
not time process shutdown or visible notification delivery.

After an encoder failure the selected-window supervisor continues to verify the
original window while delaying the next encoder launch. Loss, pause or restart
ends that delay. A healthy window retains the shared two-second then four-second retry schedule.
The offline check exercises those deadlines with a controlled clock.
A failed launch after a positive motion check still waits for the encoder
deadline on the original supported window. Motion proof is never reusable.
An actual minimize must still interrupt this wait.

The worker tags queued target warnings independently of the window marker.
Verify that Pause, explicit restart, engine replacement and window reselection
invalidate that tag, even for the same title or process. A display change
alone must preserve it. Check that the opaque warning scope also retires
advice deferred by Apply or screenshot preparation on the client. A shortcut
edit that keeps the engine must preserve that advice. Changing or losing the
selected display cancels the optional copy on the previous display, even if
the ordinary card stays on the primary screen. Check the first warning on
the new attempt. Other events, including accepted Save results, remain
deliverable. A quick restore updates an open minimize card in place without
restarting its expiry. Even when the queued minimize and a later generic
error arrive after restore, the open card must retain its window heading.
An interruption that ends before delivery retains its window identity
and warning route. It cannot turn a generic recovery into window loss.
Include a minimize observed only by a screenshot check,
followed by restoration before the supervisor verifies an attached or
starting producer. A display reset alone must not suggest window loss. The UI
waits directly on the shared fullscreen host shutdown task before acknowledging
a screenshot. A timeout or unconfirmed exit withholds that acknowledgement.
Check that the worker blocks the read and tells the user to reopen F10 on
the first and subsequent failures. A loss before the first poll cancels
a tagged preparation without hiding the new warning or waiting for the UI.
An untagged request must still settle or time out before another can start.
In either case, report interruption and refuse the read. Ordinary recovery preserves the two-second
screenshot guard. Retiring the warning scope clears that guard.

An automatic storage pause retires a queued warning and its screenshot
guard even if recording has already resumed by the next client poll.

Each distinct window outage gets a warning ID independent of the selected
window ID. An immediate command reply and a later queued event for the
same outage share that ID. Verify that dismissing the first survives the
second, even across intervening command replies and a different recovery
warning. Reconnecting to the same worker must preserve an active warning
and respect a dismissal. Disconnect during Apply after receiving a pending
interruption. On reconnect, deliver it only if the warning scope still matches.
When Apply loses its reply, a poll or reattachment started afterwards must
confirm the current source. Check that deferred target advice stays hidden
even if a screenshot completes first. Restore unrelated results immediately.
Source confirmation alone cannot release screenshot exclusion.
An unrelated failure cannot inherit a dismissed window's cause. Repeating a
probe or discovery failure before retry must not renew an earlier warning.
Different failures and separate waits for history retirement have distinct IDs.
Coalesced display resets must keep an unavailable source and its warning
identity, whether the UI samples the reset or only its outcome. Check both
pending and delivered warnings. Retained Save still waits for acknowledgement
of the latest reset. A genuine return and second minimize must warn again.
A retry can fail again before Buffering is sampled. Verify that the
next failure shows exactly once even with identical text and phase.
If a return probe fails before the original interruption reaches the UI,
preserve the earlier window warning alongside the latest recovery advice.
When both events arrive together after recovery, the window interruption
must remain visible even if the latest phase is Starting or Buffering.
With no prior window loss, an engine failure alone stays generic.
Test a confirmed stall followed by return during a screenshot. Restoring
the deferred card must retain the window attribution and clear stale advice.
When several results wrap into a second column, the optional passive copy
must stay off or retire. The ordinary cards must keep their separate slots.

The status module keeps transition/freshness rules together. The host owns queue
dispatch and presentation, without inspecting PID, pause or restart details to
validate an observation. Monitor and selected-window acquisition remain distinct.
ReplayCache retains accepted-save ownership, first-stop cutoffs and retirement.

Phases are explicit; English display text never determines a phase or recovery
notification. Logs record meaningful capture transitions at their authoritative
transition point, with sequence/attempt identity and reason. Duration-only updates
do not flood the log. Callbacks and logging run outside the status lock.
The owner queue presents current status. An intermediate retry message can
expire before delivery. A confirmed source interruption remains pending
until the owner reads it for presentation. If capture is already restarting
or healthy, report the interruption once alongside the new status. Ordinary
status reads cannot consume it. Pause clears a pending interruption.
Pause confirmations and ordered save results remain separate events.

A display reset can invalidate the capture attempt before the selected
window producer stops. Check both an available window and one minimized
at that moment. In both cases the interruption must reach a delayed
reader exactly once. A late observation must leave an explicit restart
or Pause in control. Repeat with a producer failure followed by a
new attempt before the next owner read. A process exit observed by a
status read must also block live Save while the supervisor establishes
the cutoff. Repeat with the previous warning still visible and the new
attempt's ready callback pending. The reply must identify the new loss
and refuse Save without reading the queue again. Begin a display drain
inside the worker's exit callback on the same session. With one list
read the reply must show zero eligible seconds until the supervisor
confirms the cutoff. The following reply must show the two confirmed
seconds and allow Save. When sampled metrics report a storage hold,
the reply must not offer Save or report readiness, even before Pause
is observed.

A selected-window loss that ends before owner dispatch leaves one pending
interruption. Only presentation consumes it. If the target is still missing,
the current warning covers it. A new minimize after an unobserved return can
show another warning even when the previous card expired. Repeated polls of
one uninterrupted loss leave dismissal intact. If capture is starting or buffering again, the
owner reports the interruption once alongside the latest status. A pause,
explicit restart, shutdown or engine replacement discards pending history.
A display change alone does not. This checks delivery to the notification
callback. It cannot establish fullscreen visibility.

## Coverage and effects

The suite exercises the production CaptureLifecycle and RecorderDispatch modules
with a controlled process-liveness query and owner queue. It covers delayed
notifications across pause/resume, restart, engine replacement/disposal, source
loss/rebind and shutdown; late initialization/publication/cleanup; reset completion
versus newer commands; process exit before delivery and supervisor-only recovery;
transition history without progress spam; typed notifications and separate ordered
save results.

The route exits before recorder initialization. It constructs no RecorderHost or
CaptureSession, registers no shortcuts, opens no windows, launches no recording
engine and uses no GPU, pixels, system audio, startup writes or installation.
Only local verification reports are written. These deterministic checks do not
exercise native worker integration, acquisition, process draining, source discovery,
playable output, A/V alignment, hardware performance or installed-state acceptance.
Those suites retain their separate authorization and acceptance requirements.

## Launch effects

These route-specific declarations are indexed by [test-effects.md](test-effects.md).
Read the selected route's complete effects and bounds before execution.

### ./tests/capture-status.ps1 -Plan

`./tests/capture-status.ps1 -Plan` previews deterministic capture-status checks.
The dedicated `--capture-status` route exits before recorder initialization and
uses the production status/owner-dispatch modules with controlled process liveness
and delayed queue delivery. It creates no windows, shortcuts, recorder or encoder;
it captures no pixels/audio, uses no GPU, changes no startup setting and installs
nothing. Its only runtime output is a local verification report. See
[capture status checks](capture-status.md) for coverage and limits.
