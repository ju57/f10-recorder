# Storage controls and editable cache budget

Issue #13 criterion1 is implemented through the current Settings editor and worker.
Separate Recordings, Screenshots and Replay cache fields have inset Phosphor
folder buttons, accessible names and field-specific errors. Budget is editable
in decimal GB; 10 GB is 10,000,000,000 bytes. Existing arbitrary-byte budgets
round-trip without rounding. Invalid, fractional-byte, overflowing and nominally
impossible budgets reject without saving. Reset edits restores applied values;
picker cancellation leaves the draft intact. Apply uses the existing correlated
worker acknowledgement and preserves drafts on rejection.

New profiles retain Videos/F10 Recorder and Pictures/F10 Recorder defaults.
Existing paths, shortcuts, explicit false/zero values, opaque preferences, pause
and media are preserved. The empty internal cache preference keeps the historical
`<profile>/buffer` location. An explicit folder must exist; the worker binds its
canonical directory before saving and uses a deterministic per-profile
`F10-cache-<identity>` child. Profiles do not share or clear each other's cache.

Location changes never move/delete existing media or retained cache. Worker-owned
opaque history keeps old roots charged to the aggregate budget after reopening.
The historical default root is always included, even when an older application
retained the custom folder as an opaque field without location history.
New buffers use the selected location; old history is not adopted as new replay
footage. The cache directory is anchored for the engine lifetime. Existing Apply
busy/pause/ownership restrictions remain; this does not implement manual recording
or the later deferred-Apply workflow. Protocol6 rejects older editors/workers
that cannot preserve the new setting. No Drive space dashboard is added. Usage
requires a timestamped worker measurement, otherwise it displays unavailable.

## Integration checks

After building MigrationTests with the pinned SDK and locked dependencies:

```powershell
dotnet run --project projects/F10Recorder.MigrationTests -c Release --no-build -- artifacts/storage-ui-unique --storage-controls-ui
```

The actual SettingsPanel/WorkerRecorder use a controlled transport with real
RecordingProfile persistence. Checks cover three picker handlers at the OS
dialog boundary, cancel/invalid/reset, exact budgets, rejected/successful
Apply/reopen, opaque/pause/media preservation, profile isolation and retained-root
accounting. CI runs this route. A software-rendered bitmap uses a never-shown
ordinary Avalonia Window to instantiate native control templates; no capture
exclusion is set. The native folder dialog is replaced only at its selection
boundary; manual picker/DPI/accessibility acceptance is not inferred.

The same route includes a short-work-area layout regression on the production
SettingsPanel at 900x520 and 780x520 logical pixels, plus a 900x820 control.
Reset, Close and Apply must fit inside the available height, and the form's
scrolling viewport must fit each full-size Storage input. Navigation retains
the draft. The title and footer stay fixed while status, navigation and form
content scroll together; the ordinary window remains 900x820 and can shrink
vertically for high-DPI work areas. Hidden fixtures do not establish native
window sizing or keyboard scrolling; repeat those checks with the paused app
at the actual Windows scaling settings, restoring the original scale afterward.

For the separate actual-worker route, supply the built WorkerChecks executable
and an existing task-private approved engine root:

```powershell
MigrationTests.exe artifacts/storage-native-unique --storage-controls-ui <WorkerChecks.exe> <retained-engine-root>
```

Effects to review before running: a fresh profile, one paused/activation-held
worker, current-user pipe, isolated hidden Ctrl+Alt+Shift+F4-F6 shortcuts,
status/Apply/Quit and verified owned cleanup. Engine verification is read-only;
no engine/probe, recording, GPU, visible/excluded UI, actual startup write,
installation or provisioning occurs. The worker has a fixture startup callback;
UI codec choices are supplied, not GPU qualification. Media/cache fixtures are
small preservation sentinels. Never use an active profile or installed recorder.
Both routes require fresh evidence and retain failures.

These checks establish Storage controls integration, not output calibration,
low-space/Resume, full-shell migration, native media or release acceptance.
Issue13 remains open for its other criteria; all twelve gates stay unresolved.

## Gameplay notices and overlay controls

Check these separately for each supported [display mode](../docs/beta-spec.md#fullscreen-coverage).
Use a harmless input target for click tests. A window visibility flag or a
successful render alone cannot establish that the player saw a notice.

1. With the overlay closed, verify a readable save confirmation for about five
   seconds. The game must retain focus and receive pointer and keyboard input
   even over the card. The card has no buttons or hover actions. Check the
   separate interactive surfaces for file and folder actions. Hovering over
   their result or focusing an action pauses the timer. Briefly hiding the
   notices for screenshots preserves the remaining time. Other transient
   notices keep their individual durations.
2. Keep a storage warning visible through a transient save result. Open F10's
   overlay intentionally and dismiss the warning there. Check that the control
   responds, the game receives no corresponding action, and the storage hold
   remains in effect. Check the same dismissal from desktop settings.
3. Close the overlay with Escape. Check that input returns to the game without
   minimizing it. If the user switched to another app, respect that choice.
   A later, distinct storage hold must display its own warning.
4. With separately authorized recording evidence, verify that opening and closing
   the overlay during healthy recording preserves continuity. Inspect the saved
   frames for the notice, controls and backdrop on each supported capture path.
   Keep the storage hold test separate because it intentionally stops buffering.

## Launch effects

These route-specific declarations are indexed by [test-effects.md](test-effects.md).
Read the selected route's complete effects and bounds before execution.

### F10Recorder.MigrationTests

`F10Recorder.MigrationTests <fresh-root> --storage-notice-ui` shows only owned
non-activating notifications using software rendering. It verifies persistence
beyond six seconds, individual dismissal from a separate interactive control,
native click-through styles and layer opacity, simultaneous problem/save independence,
screenshot-preparation hiding/restoration, and a later success notice's finite
lifetime. Simulate two independent holds on a result timer from the
interactive panels. The result remains while either hold is active.
After release it must expire, leaving the storage problem intact.
Twice suspend a partly elapsed result during simulated screenshot
preparation and restore it. It must keep the remaining time.
A recycled card showing an export failure must stay until dismissal and
carry no previous file actions. A simulated playback loss and recording
interruption must appear together without overlap. Check the audio card's
native style, hide it for screenshot preparation and clear it on recovery
before restoring the stack. Use no physical input. It writes its own rendered PNGs
and report, then closes the windows within twenty seconds. No recorder/worker,
engine, desktop/audio capture, model activation, preference/startup write or
installation occurs. Malformed notice routes reject before UI creation.

`F10Recorder.MigrationTests <fresh-root> --target-notice-ui` shows two passive
test cards for simulated loss and screenshot failure. It checks foreground,
styles, simultaneous display, expiry, persistent actions and recovery with an
eight-second dispatcher deadline. It simulates a restore during screenshot
preparation. The warning must keep only the time left before the screenshot
and stop asking the user to restore the window.
The check writes JSON only. Use a quiet desktop and keep focus unchanged. No screenshot, recording, game, worker, hotkeys,
trust or settings changes. Window flags cannot prove perceptual visibility.

### MigrationTests

`MigrationTests <fresh-root> --storage-controls-ui` runs the focused Storage
editor checks using controlled transport and real profile persistence. It renders
software-only controls and passive notices through never-shown windows.
It checks that selected-window loss survives a concurrent screenshot result,
respects dismissal and clears on pause or recovery. It does not measure
visible duration or prove fullscreen visibility or exclusion from footage.
One controlled worker batch sends a display outage and successful Save
together while a storage problem is present. The three hidden cards
must remain independent. Check the interruption wording again on recovery
and when the monitor has already recovered in the same batch. The Save
card must still describe the saved interval and the gap after display loss.
Repeat with the source card already dismissed. Start a simulated shortcut
Apply while an interruption is present and deliver a new interruption
before the reply. Verify the first card survives the start of Apply,
the second appears on confirmation and a dismissal survives the next poll.
Deliver an active recording message followed by loss in one reply and
again in two successive replies. In both cases remove only obsolete
readiness. Preserve any Save result and independent storage warning.
An Apply that can preserve paused history must not promise a new buffer
before the worker confirms its effect.
Queue a Save behind an active request. Verify the queued card disappears
when promoted or finished and preserves the active request's result.
Deliver a pending launch through the worker protocol. Verify that the
waiting message clears on the first positive count and stays dismissed
for the same attempt if hidden by the user, including across Apply.
While buffering, repeat a positive encoded frame count from the same
worker and producer as the shared clock advances. Expect a warning after
750 ms of observed delay. Count at most 250 ms of local monotonic time
per distinct reply. Repainting an old status, a single delayed reply
and a batch of queued updates must leave the warning hidden. Adjust only
the test timestamps to check a wall clock rollback. Retain the warning
or its dismissal through a pending Apply on the same producer. Clear
feedback on progress or producer change. The provisional warning must
leave Save eligibility unchanged and give way to a confirmed interruption.
Send a recovery and a second loss with the original reason in one poll.
The second warning must appear once even if the first was dismissed.
Check both recovery and minimization. Pass two distinct recovery warnings
with identical wording through consecutive serialized worker replies.
A change of wording alone must respect dismissal. Returning to an
unlabelled interruption must retire the previous warning identity.
Give two identical gap descriptions
different published paths. Require independent actions on the desktop
and overlay, preserving the file and request ID on a queued result
even when the saved event arrives in a later reply.
No actual shortcut is registered by this control.
It checks native notification styles and opacity before first show, plus separate
overlay and desktop dismissal during simulated screenshot preparation. It also
checks the overlay dismiss icon geometry in an offscreen render. It requests
no exclusion, engine/probe/GPU, recording, startup or installed-app changes. Supplying
the explicit WorkerChecks executable and retained private engine root selects the
separate paused-worker named-pipe integration route, including task-owned hidden
Ctrl+Alt+Shift+F4-F6 shortcuts and read-only engine verification. Review
[Storage controls](storage-controls.md) for parameters, effects and limits before
running either route. Neither route opens the native folder dialog during tests.
