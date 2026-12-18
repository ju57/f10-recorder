# Capture status and delayed delivery checks

Preview `./tests/capture-status.ps1 -Plan`, then run the script to build and execute
its dedicated WorkerChecks route. Evidence is written to a unique ignored
`artifacts/capture-status-*` directory as `verification.json`. `-NoBuild` uses the
existing `bin/capture-status` output. The pinned SDK and locked dependencies are
used. Windows CI runs the dedicated `--capture-status` route.

## Contract

Capture supervision owns the current immutable phase/readiness/message snapshot.
Its status-changed event is a wake-up signal: the owner-thread callback reads the
latest status at delivery, after the engine-generation/disposal guard. Historical
payloads cannot overwrite a newer state. Capture attempts have identities distinct
from replay sessions, including during initialization before replay registration.
Retired attempts cannot publish ready or non-ready observations.

Only supervisor health/progress evidence can establish readiness. A status read
may reject readiness if the current capture process is unavailable; process
liveness alone can never establish or restore it. This is a point-in-time check,
not proof of advancing pictures or a guarantee about subsequent process lifetime.
Pause/restart/shutdown invalidate immediately. Source loss invalidates capture
before acquisition draining, while completed footage can remain available for
saving. Rebinding starts a fresh attempt and independent replay timeline.

During selected-window startup, the prelaunch and audio connection checks
can detect a changed source before the worker attaches a process. The worker
reports that observation after releasing the producer lock and before waiting
for cleanup. It checks the source again without the generic encoder retry delay.
The controlled checks cover minimization, ambiguity, same-title replacement,
a new generation of the original window and superseding commands. They do
not time process shutdown or visible notification delivery.

After an encoder failure the selected-window supervisor continues to verify the
original window while delaying the next encoder launch. Loss, pause or restart
ends that delay. A healthy window retains the two-to-thirty-second retry schedule.
The offline check exercises those deadlines with a controlled clock.

The worker tags queued target warnings with the current selection. Explicit
replacement invalidates that tag, even for the same title or process. Other
events, including accepted Save results, remain deliverable. A quick restore
updates an open minimize card in place without restarting its expiry. The UI
waits directly on the shared fullscreen host shutdown task before acknowledging
a screenshot. A timeout or unconfirmed exit withholds that acknowledgement.

The status module keeps transition/freshness rules together. The host owns queue
dispatch and presentation, without inspecting PID, pause or restart details to
validate an observation. Monitor and selected-window acquisition remain distinct.
ReplayCache retains accepted-save ownership, first-stop cutoffs and retirement.

Phases are explicit; English display text never determines a phase or recovery
notification. Logs record meaningful capture transitions at their authoritative
transition point, with sequence/attempt identity and reason. Duration-only updates
do not flood the log. Callbacks and logging run outside the status lock. Latest
capture status wins when the owner queue catches up: ended recovery notices may
be skipped, while diagnostic history remains. Pause confirmations and ordered
save results remain separate events.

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
