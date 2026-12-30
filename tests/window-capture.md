# Experimental selected-window capture

For routine worker and Desktop checks, start with [bounded recording](test-effects.md#bounded-recording).
Use the ordinary live path below for remaining product integration and
qualification requirements.

This development branch adds an explicit **Application window** video source. Old
profiles retain monitor capture. No installation or default switch is implied.
`tests/window-capture.ps1` defaults to headless synthetic monitor compatibility;
`-Mode Window` requests a controlled visible window and Windows default system audio
with an isolated production worker and UI. Coordinate exclusive desktop ownership
and apply the [recording policy](experiment-contract.md#recording-permission) before live mode. Neither mode changes
startup. The live test closes only its owned fixture/UI/worker processes.

**Synthetic route limitation.** The default headless profile requests
30 fps at 5 Mbps. The [video admission check](../projects/F10Recorder.Windows/ReplayReferenceCalibration.cs)
requires 60 fps at 20 Mbps and matching storage evidence. It applies
before the synthetic worker can reach the readiness and paused Save
assertions. Do not count this route as pause coverage. Use the
[controlled retirement checks](replay-ownership.md#f10recorderworkerchecks---replay-retirement)
and [closed samples](#retained-replay-from-closed-samples) for those
checks. Neither measures live acquisition.

**Storage prerequisite.** The live worker needs separate [window storage
evidence](../docs/storage-admission.md#selected-window-evidence). Monitor
measurements cannot admit a window. No window measurements ship with F10.
Without them Resume rejects capture, including the live worker route above.
The isolated checks below cover paused worker behavior, standalone acquisition
and export from closed inputs separately. The [reference PC recovery check](../docs/research/selected-window-recovery.md)
used the integrated worker, an opt-in clock build and a private one-minute
admission. Other builds need their own evidence or verified compatibility.

## Bounded worker interruption

For functional minimize, ambiguity and restore checks, use the
[window clock build](#window-shutdown-build) of WorkerChecks. Preview from
the checkout with an existing private parent and a fresh output directory.

```powershell
$checksExe = 'projects/F10Recorder.WorkerChecks/bin/Release/net10.0-windows/F10Recorder.WorkerChecks.exe'
& $checksExe --bounded-recording-plan artifacts/window-01 window-interruption
```

This low-level preview shows effects only. Execute through the
[bounded sequence](test-effects.md#bounded-recording) with its permission,
preflight, independent review and single-use turn checks. Announce
the visible windows in advance. The owned counter minimizes without
activation, shows a same-title decoy, then hides it and restores the original
without requesting focus. No audio, games, display capture or Desktop UI.

One private worker can make two sequential 1080p60 H.264 NVENC captures
at 20 Mbps with a one-minute buffer and one save each. The runner reserves
the entire preview commitment on the output volume, including both captures
and exports, before capture. The controller has 25 seconds plus five for
shutdown, then 15 seconds for independent decoding. Keep both publications,
segment witnesses, paint timestamps, plans and failure records for review.

Check for a stopped producer and available history while minimized and
ambiguous, then a different replay session after automatic restoration.
Compare the decoded frames with the completed segments and source paint
clock for each interval. Missing counters are inconclusive. A repeated
decoy code is evidence of substitution. This check covers the corresponding
video-only worker observations from the live route. Keep separate evidence
for screenshots, UI, audio, physical presentation, games, duration and
production storage qualification. Use the [standalone minimize check](#stop-on-minimize)
only for its distinct producer-level observations.

### Desktop warning and recovery

Use `desktop-warning` with the same window build and the matching private
Desktop from [Build-BoundedDesktop](bounded-execution.ps1). Preview with
`Get-BoundedSequence` and use the same permission, review and storage
checks as above. Announce the passive notices and tray icon as well as
the counter windows. This route keeps the two captures and both saves.
Only the controller requests saves. Desktop follows the same worker.

Compare the native-visible Avalonia cards and tray text in
`warning/observed.json` with worker state and the command timestamps in
`warning-result.json`. Check the two-second warning deadline from the
minimize command and ten-second recovery from restore. A past-tense
interruption may remain briefly. Check dismissal without repeated or
stale advice. Missing samples or late feedback require investigation
before attributing a product defect. Reuse the worker evidence when
investigating presentation alone.

Keep [installed fullscreen host checks](../docs/architecture.md#build-and-packaging),
physical legibility, real-game and attended presentation checks separate.
The private host cannot opt into the installed UIAccess path. Rehearse
and coordinate any attended checks before requesting user intervention.

## Loss and recovery

The worker checks the selected window and its encoded frame count. The first
frame report starts the 1.5-second deadline, even when it reports zero frames.
Only an increase resets the deadline. If output is still stalled at the next
supervisor check after expiry, the worker takes the loss path.

The [clock build](#window-shutdown-build) also reports a source interruption
when an outstanding request to the selected window goes at least 1.1 seconds
without a picture. The worker wakes for this signal even before the first
encoder report. Later buffered output cannot clear the interruption.
The signal neither creates a replacement frame nor changes the recording
clock. Measure time to visible confirmation separately from detection.

Without a video report or source signal, ordinary startup checks apply.
When a launched producer has no confirmed
video frame after one second, the worker can report a pending start. The
client displays “Waiting for video” while the attempt remains in Starting.
A zero count keeps it pending. The first positive count clears the card.
This message preserves the original stall and startup deadlines. See the
[controlled software observation](../docs/research/capture-presentation.md#visible-pixels-in-a-controlled-window-loss-on-e648456).

An encoder exit takes priority over a simultaneous
audio pipe failure. Save from the stopped session requires confirmed producer and storage
closure. An automatic display reset must recheck the window after shutdown
before retiring footage. During a voluntary pause, confirmed completed footage
remains eligible for Save. It must keep its original loss cutoff. Check
that there is no producer, readiness stays false and Save remains available.
Resume starts a fresh session. Restarting the worker preserves pause intent
without offering the previous session. Storage stops remain separate.

If window discovery throws, check the first unavailable status before
the retry wait on startup and Resume. Wait two seconds after the first
failure and four after repeated failures. Pause, a newer restart and
shutdown must supersede that wait. When discovery works but an encoder
launch fails, keep checking the window during the encoder delay so a
minimize or close can still be reported promptly.
A shortcut-only edit keeps the resized session's
canvas. Recheck the launch size for any new session.

If video stalls while the selected window remains open, check that the
worker first stops the producer and confirms storage closure. A counter
increase or one late picture must leave the interruption in place. After
checking the original window and storage, it may start a silent reader
at most once every two seconds. Each attempt examines at most twelve
160 × 90 pictures in memory without the cursor. Pair each picture with its
number and native input timestamp before encoding. The clock build retains
the original Windows acquisition time in 100 ns units for this reader only.
Reject acquisitions that predate the attempt, trail delivery by over
100 ms or lead it by over 50 ms. A compositor timestamp can refer to an
upcoming refresh. Reject missing or reordered observations and drift of
more than 100 ms between elapsed acquisition time and delivery time.

Within one second, check for four distinct pictures spaced at least 60 ms
apart on both clocks. For this fast path, at least 288 pixels must change by
24 or more on a colour channel against each earlier sample. If a smaller
area changes, require a verified native clock and six distinct RGB pictures.
Each movement must change at least one colour channel by 24 or more
since the last sampled movement. A blinking indicator can return to
the same background between readings. That counts as movement, but
only distinct RGB pictures count toward six. The previous engines report time
relative to the first acquisition. They require a zero origin and can
establish only the original broad-motion condition. Repeated pictures and
alpha-only changes cannot count as updates. Neither clock establishes
which game frame reached the display. Keep the independent presentation
and decoded source checks.

Verify that pause, a hold, cancelled selection or a different window
prevents automatic recovery. The reader must exit before the new session
can start. After movement, require normal admission, a new producer and
fresh completed history before readiness. A quiet scene can still wait.
Minimizing and restoring the original or explicitly selecting the window
again remain available. The offline fixture analyzer checks decoded
picture numbers against actual paints, including between audio markers.
These controls do not establish live response time or exclusive fullscreen
support on a new build.

## Selected-window storage preview

Run these commands with the Release WorkerChecks DLL. All are offline. They
open no windows, start no capture and leave the storage catalog unchanged.

```powershell
dotnet $checks --window-storage-plan
dotnet $checks --window-native-storage-plan
dotnet $checks --replay-duration-admission-checks
```

Each preview describes three separate duration cells and their initial
free-space requirements. Use the shared-volume value when recording and
launcher scratch share a volume. Otherwise check the two volumes separately.
The launcher's 64 MiB reservation is separate from export scratch space.
The figures are conservative commitments in bytes.
Actual disk usage and capture headroom still require measurement. The
one-minute cell is the prerequisite for the current worker recovery check.
Five minutes remains the primary performance benchmark.

Use `issue19-selected-window-fresh-v1` for 1920 × 1080 and
`selected-window-native-1600x900-fresh-v2` for 1600 × 900 under the
[duration procedure](replay-owned-history-qualification.md). Each size and duration
uses six fresh acquisitions, with three training pairs followed by three
held-out pairs. The controller must launch the collector under `dotnet.exe`
and recognize the separately hashed `F10Recorder.WorkerChecks.exe` fixture.
The 1080p fixture covers the reference display. The Native fixture runs
with `--replay-native-window-fixture` and centres a topmost 1600 × 900
client on that same 1920 × 1080 display. In each duration cell, check
that `effects.fullScreenControlledFixture` is true for the 1080p fixture
and false for the centred Native fixture. Both record only the selected
window. Count the input video streams and verify the actual input size
before the decoder's stream mapping. The geometry check rejects an
incorrect input even if a filename or output filter includes the expected
size. The motion sample excludes the first 96 rows on either canvas.
Quiet chirps loop as
soon as it appears, before capture starts. Its lifetime limit per source
is 375, 615 or 2,115 seconds for the one-, five- or thirty-minute cell.
Each of the six sources requires a separate foreground handoff within
180 seconds. The controller must verify the case, nonce, process and
window before release. The collector independently verifies foreground.
On success or failure, closing a selected-window fixture leaves the next
foreground choice to Windows. Cleanup never reactivates the previous window.
The recorder captures only its window plus the Windows default system audio.
Window loss, a changed identity or dimensions, or a different audio profile
invalidates the trial. The collector checks the selected playback endpoint
before launch and through export. A disconnect or incompatible format remains
a failure even after a successful reconnect. A failed trial stays in the evidence set.

The preview supplies no launch authority. Use [the window owner](window-storage-owner.ps1)
with the exact final plan and SHA-256. Its `-Plan` mode verifies bound inputs
without launching a child. The plan uses operation `selected-window-storage`
and controller `issue19-window-cohort-v1`. The admission directory and
recording root must be separate, on the same volume, with private parents
for admission, output and scratch. The owner reserves 1 GB on the output
volume. Its preparation files may use up to 120 MB. It caps raw observations
at the smaller of the per-duration row bound and 300 MB. The latter keeps
the report inside the 500 MB forecast for owner metadata after allowing
120 MB for preparation, 16 MB for continuing writes and 64 MB for shutdown.
The managed preview's 768 MiB ceiling remains an upper bound. The owner
shows the effective limit in its plan and reserves the full 1 GB on disk.

The authorized operator follows `NEXT-HANDOFF.json` and verifies the active
case's `foreground-handoff-ready.json`. Finish all UI operations on the
identified fixture before acknowledging the exact label, PID, HWND and
nonce in that case's `computer-use-ready.json` with `allUiCallsReturned`
set to true. The controller checks the held process and releases that case.
Use the plan's `STOP.REQUEST` to interrupt the owner. Preserve the resulting
evidence. The historical monitor controllers do not support this fixture.
Before recording, verify the controller's process
and argument checks, rehearse the storage workload, review the exact final
plan independently and [bind the recording authority](replay-calibration-effects.md#recording-authorization) to that plan. Keep
the fresh root, private runtime and scratch paths under the declared budget.
Never reuse monitor data or substitute a diagnostic recording.

The collector writes `window-review.json` for independent review. Inspect
all six original commands, the window lifetimes and decoded motion against
both exports from each selection. Follow the [window evidence rules](../docs/storage-admission.md#selected-window-evidence)
before issuing a receipt. The collector does not install or activate one.

### Comparing an integrated exporter with a retained window selection

Use this offline procedure to answer a narrow question after the product
assemblies change. Can the integrated exporter reproduce both MP4s
from the same completed inputs? Keep the original
receipt unchanged. The [window catalog rules](../docs/storage-admission.md#selected-window-evidence)
still require a matching exporter for live admission.

1. **Freeze the comparison.** Record both product identities, engine digest,
   policy, host, volume and duration. Verify the original receipt with its
   measured build. Check the target loader independently. Recompute the
   window profile from the original commands, endpoint and target preflight.
   Compare the storage limits on the original observations without refitting
   any coefficient. Keep historical allocation measurements even if closed
   files now occupy fewer blocks.
2. **Choose the case before export.** Start with one moving, held-out
   five-minute pair. Bind its selection and identify both original outputs. Declare
   paths, deadlines, child count, sampling interval, per-volume limits and
   retention in a private [trial plan](artifact-lifecycle.md). Preview the
   plan without launching media tools. Stop at the first discrepancy.
3. **Protect the inputs.** Check the ordered selection identity with
   `ReplayPairedSelectionLease.Identity` using the original interval, scope,
   stream settings and file extents. Verify any snapshot aliases. Hold the
   original objects open for reading. If the safe concat list needs numbered
   copies, budget a single private set, compare each SHA-256 with its source
   and pin the copies for both exports. Preserve the mapping.
4. **Exercise both constructions.** Bind the offline helper to the exact
   integrated DLLs with `QualificationProductDirectory`. Use
   `ReplaySaveExport.Run` for the packet and exact variants and
   `ReplayExportProcess.Run` for the verified engine children. Check the
   selected recipe, producer closure, working files, free space and peak
   allocation throughout. For packet output, check the frozen integrity
   fingerprint, coded pictures and audio packets with `ReplayOutputIntegrity`.
5. **Validate and report.** Fully decode both MP4s, check frame count,
   timestamps, stereo signal and the original sampled marker IDs and image
   hashes. Compare the SHA-256 of each MP4 with that of its original. An independent
   read-only pass should rehash both sides and verify the inventory, process
   receipts and limits. Retain the report, scripts, manifests and any failed
   attempts. Keep host-specific inputs and measurements under ignored
   `artifacts/`.

A match establishes export equivalence for that selection only. It cannot
establish live capture or stop growth, simultaneous worker writes, save
latency, source-loss recovery, audio sync or another duration. It produces
no catalog entry. Follow the [evidence review](experiment-contract.md#before-new-recordings)
before proposing another trial.

### One-time recovery of the final thirty-minute case

The reviewed exception `issue19-selected-window-h03-recovery-v1` applies
only to the interrupted selected-window run on C. H03 reached fixture
readiness without a release. The original controller failure stays recorded.
Offline proof of H01's clean exit cannot establish its live deadline.

A local WorkerChecks build pins the private recovery descriptor through
`F10.WindowRecovery` assembly metadata. The descriptor identifies the prior
plan, inventory, proof, model and one fresh destination. A standard build
rejects this route. Keep the original trial directory unchanged. Preflight
checks the metadata and media lengths. Before controls, the collector holds
read leases and hashes every retained file. It checks all five pairs against
the same product, engine, volume and window profile. Only T01–T03 determine
the model. H02 and H01 remain held out. Neither can change its allowances.

Charge 41 prior roles, the recorded wall and offline times and a 90 GB
retained allowance against the original limits. The new collector starts
at ordinal 42. A new exact-plan grant covers one H03 handoff and two
exports. Preserve both traces, their largest active gap, and all prior
receipts. A successful collection still requires six complete pairs and
independent command, lifetime and motion review. Stop on any failure.

## Window shutdown build

A minimized window can stay alive without delivering another picture. In the
Windows FFmpeg CLI, a quit request can therefore leave the scheduler waiting
for a frame reader. The [window patch](../patches/ffmpeg-9.0.2-window-stop.patch)
signals shutdown before joining the scheduler threads. The selected-window
source checks that signal between frame requests and waits at most 100 ms
at a time for new pictures. Without a stop signal, an idle window can resume.
Shutdown uses the same end-of-stream path as a closed item. F10 keeps its
1.5-second graceful-stop deadline, fallback termination and replay cutoff.

Use the 9.0.2 source archive with SHA-256
`8c3850283eb25fa026482078a04051e0be17347b09ef81a0849bec15a96e002e`.
Start in a fresh build directory outside the checkout with the extracted
`ffmpeg-9.0.2/` tree and set `F10` to the checkout path in MSYS2 UCRT64.
The [build script](../patches/build-window-engine.sh) expects GCC 16.2.0-7,
binutils 2.47-4, NASM 3.02, zlib 1.4-2 and ffnvcodec headers 13.0.19.0-1.
Use a build path without spaces and LF line endings for all patches.
For low-motion recovery, apply the [clock patch](../patches/ffmpeg-9.0.2-window-clock.patch)
after the two existing patches. Its optional `f10_qpc_pts=1` applies only
to the silent selected-window reader. The ordinary recording graph retains
the existing relative timestamps and common audio and video clock.
The native source also reports each selected-window acquisition time at
debug level for private diagnostics. Keep these logs out of commits.

```bash
git -C ffmpeg-9.0.2 -c core.autocrlf=false apply --no-index \
  "$F10/patches/ffmpeg-9.0.2-queue.patch" \
  "$F10/patches/ffmpeg-9.0.2-window-stop.patch"
git -C ffmpeg-9.0.2 -c core.autocrlf=false apply --no-index \
  "$F10/patches/ffmpeg-9.0.2-window-clock.patch"
bash "$F10/patches/build-window-engine.sh"
```

The clock build requires SHA-256 `059e8ceecff1e2af99fe14e2f13ed613d9de5341be7dfeb9619948caf2a7eb06`.
To reproduce the earlier shutdown build in a separate clean tree, omit
the second patch command. Its SHA-256 remains
`c8b8529bb1bd69ec70fcf8e4b96e90e63c941ad1cb8d64d31fd9c861bfe18b0d`.
From the checkout in PowerShell, set `$engine` to that file's full path.
These commands only build and preview test effects.

```powershell
./build-avalonia.ps1 -QueueEnginePath $engine
dotnet build projects/F10Recorder.WorkerChecks -c Release "-p:F10QueueEnginePath=$engine"
$checks = 'projects/F10Recorder.WorkerChecks/bin/Release/net10.0-windows/F10Recorder.WorkerChecks.dll'
dotnet $checks --window-privacy-plan
dotnet $checks --window-measure-plan artifacts/window-close close
```

The engine digest participates in calibration identity. Keep existing
measurements bound to their original build. Test the video-only path with
[the privacy checks](#isolated-window-identity-checks) and the system-audio
path with [the restore measurement](#selected-window-measurements).
Both require a clean exit while the original window is still minimized.
The restore measurement also checks a fresh generation and a second save
after close. Decode both clips even when the shutdown check fails.

## Source and lifecycle contract

- Persist executable path and window class as application intent, never HWND, PID
  or process start time. The picker does not select a regex or a first match.
  Capture/reconnection requires exactly one matching visible top-level window.
  Multiple matching windows wait; inaccessible metadata also waits. F10's own
  executable is excluded. The UI picker is bounded; worker matching separately
  scans until ambiguity is established rather than truncating all applications.
- Refresh adds a unique temporary Win32 property to each accessible candidate
  before displaying the list (up to 128 windows). Refresh, changing source mode,
  successful Apply, dismissal and normal exit release the picker properties.
  Windows removes them on destruction. Inaccessible rows cannot be applied.
  No row is selected automatically. Choose again after worker restart or closure
  of the original window, even if a single identical title remains.
- Apply sends ephemeral identity through the current-user pipe. The worker checks
  HWND, PID, process start, executable, class and the picker property before
  adopting its own marker. An unsuccessful Apply keeps the previous selection.
  Recording and screenshots require the marker even before message dispatch.
  Capture rechecks identity at launch and after initialization. These checks
  assume a cooperative window owner and cannot make an external encoder's
  window open atomic with validation.
- Minimize/loss clears current readiness, stops acquisition and retains completed
  footage for saving. Save waits for producer and storage closure. A new press
  after loss cannot exceed the frozen clock or last closed segment. For indexed
  60 FPS H.264 transport, F10 also checks the last physical picture boundary,
  including for silent windows. With audio, the final AAC packet must cover
  that picture. The check accounts for the 33-bit timestamp wrap boundary.
  If the final row cannot be verified, F10 checks just the preceding row.
  Save stays unavailable when neither row can be verified or the segment list
  was unreadable at closure. Each inspection reads up to 8 MiB from one
  protected file with a five-second cancellation deadline.
  For verified history, a first segment timestamp rounded up to six decimal
  places is mapped back to its frame boundary.
  This prevents a false extra frame or a false subsecond rejection.
  An earlier accepted request keeps its original endpoint and can fail if the
  source never reached it. At least one usable second must remain after warmup
  and any Only New Footage exclusion.
  Restoring the original starts a fresh buffer. Separate session
  timelines are never joined. A voluntary Pause preserves confirmed footage
  until Resume or Exit. Changes to shortcuts keep the session. Replacing a
  paused session through Apply or repair is refused while it owns history.
  If the recording engine is unavailable during an interruption, explicit
  repair keeps the stopped source and its completed footage. A failed
  repair may still leave export unavailable until the engine is restored.
  Repair alone does not establish a healthy source or authorize a new session.
  No desktop fallback, masking or hidden capture pause is
  used to omit UI. Legitimately static frames are not diagnosed as target failure.
- Output starts at the client dimensions rounded down to even pixels, then fits
  resizes with preserved aspect ratio in that initial canvas. Black bars from an
  aspect-ratio change are possible. A new session chooses new initial dimensions.
- Screenshots use the selected window in this mode and fail if it is unavailable.
  Whole-system audio still follows the Windows default endpoint. Clip folders
  follow the selected executable, independently of foreground F10 controls.
- Recorder notifications follow the display containing the selected window,
  even when another application has focus. A minimized or closed window keeps
  its last known display. Monitor capture uses the selected output. If that
  display is unavailable, the primary screen keeps warnings reachable.
  This changes only notice placement. Capture never follows the warning.
- Ordinary window-mode UI uses affinity-zero surfaces. The optional
  [fullscreen host](../docs/architecture.md#fullscreen-notification-host) and attended
  presenter require capture exclusion (`0x11`). This can interrupt NVIDIA
  Instant Replay even without recording (issue #44). Monitor mode retains its
  experimental exclusion policy and unresolved NVIDIA coexistence gate. The app
  never changes NVIDIA settings as a workaround. Protocol version 10 rejects
  different protocol versions. An earlier build using version 10 can omit
  recovery notices. Use matching desktop and worker builds and stop the
  earlier worker before reusing the same profile. Existing profile
  ownership and current-user pipe restrictions remain.

## Isolated window identity checks

Use a Release WorkerChecks build with the pinned queue engine staged in its
output. Preview the effects first. Use a fresh directory per command, the
[recording policy](experiment-contract.md#recording-permission) and the [disk and evidence plan](../AGENTS.md#test-disk-budget-and-artifact-retention).
Run each command only when its specific evidence is needed. The functional
WorkerChecks privacy, minimize and measurement commands require a fresh
child of `artifacts/` under the current working directory. To use another
volume, run from a private test directory there with an `artifacts/` child
and pass the absolute path of the WorkerChecks DLL.

```powershell
$checks = 'projects/F10Recorder.WorkerChecks/bin/Release/net10.0-windows/F10Recorder.WorkerChecks.dll'
dotnet $checks --window-privacy-plan
dotnet $checks --window-identity-checks artifacts/window-identity
dotnet $checks --window-screenshot-checks artifacts/window-shots
dotnet $checks --window-privacy-checks artifacts/window-video
python tests/window_privacy.py artifacts/window-video --ffmpeg (Get-Command ffmpeg.exe).Source --ffprobe (Get-Command ffprobe.exe).Source
```

The identity route shows moving windows, may change focus and runs the paused
worker with private settings, temporary shortcuts and a fixture startup writer.
Identity-only checks reject a lost original before encoder admission. Independent cancellation and admission guards prevent launch.
On two screens the identity check moves the fixture to the second screen.
It checks that the worker reports that display through minimization and
replacement until the new window is explicitly selected.
Identity-only mode checks the borderless fixture at 1920 × 1080, a size
outside the measured set, 1600 × 900 and back at 1920 × 1080. The same
window must match the prepared scope only at the corresponding size.
Running sessions keep their canvas. A new session needs a matching client
area and measurement. At an unsupported size, completed history remains
available while the worker waits. During recovery the worker reports the
required dimensions before asking for motion. A supported size alone cannot
restart stalled capture. See the [status checks](capture-status.md#contract).

The opt-in live worker route requests
one minute, 60 FPS, 20 Mbps H.264 and system audio on the borderless fixture.
It removes one test marker on a live window while holding every other identifier
constant. [Exact handle reuse](security.md) is a separate native test.
The screenshot route also checks the worker before selection, after a failed
switch and unrelated edit, on minimize, on replacement and after reselection.
Use the same Python command with the screenshot directory to verify its PNGs.

The video route adds two short, video-only 30 FPS samples of the original
window with a restore between sessions. The controller stops the standalone
encoder on minimize and ambiguity and requires exit code zero before
continuing. Timing includes controller work. Inspect
the report, closed segments, timestamps, motion and source colors. Preserve
any incomplete output separately from the closed segment count. These checks
provide no system audio, game, exclusive fullscreen or worker save qualification.

For `--window-av-checks`, verify window and system audio scope under the
[recording policy](experiment-contract.md#recording-permission). Preview `--window-privacy-plan`. Run with
`dotnet $checks --window-av-checks artifacts/window-av` only when the two
short samples are needed. It verifies the actual window arguments, mix format
and stable profile across restore, then records the borderless fixture and
default system audio. The standalone controller observes minimize and ambiguity
and stops acquisition. Check the exit diagnostics, manifest and unlisted
files separately. Producer absence alone cannot establish graceful exit.
This trial neither activates storage evidence nor exercises a live worker Save.

## Stop on minimize

Use this private diagnostic only to observe standalone video stopping
when the owned window minimizes. Follow [trial preparation](experiment-contract.md#before-new-recordings),
[recording scope](experiment-contract.md#recording-permission)
and [disk preflight](artifact-lifecycle.md#before-a-trial).
Follow the [window shutdown build](#window-shutdown-build) instructions
for both Avalonia and WorkerChecks. Use the resulting WorkerChecks DLL.
Preview without launching.

```powershell
dotnet $checks --window-minimize-plan artifacts/window-minimize
```

For an authorized trial use `--window-minimize-checks` with that fresh
root. The visible fixture can take focus. The controller records one
H.264 NVENC sample at 30 fps and 5 Mbps without audio. It waits up to
eight seconds for two closed segments, requests minimize, checks loss
within two seconds and stops capture. Require producer absence and clean
exit, then recheck that the same target is still minimized before closing
the fixture. Allow 30 seconds for the controller plus cleanup.
There is no worker, screenshot, Save, installation or automatic retry.

The short window checks reserve 512 MiB of output with a 384 MiB stop,
64 MiB of scratch with 32 MiB for shutdown and 100 GiB free per affected
volume. Combine commitments on shared volumes. Keep the scope in
`functional-test.json`, media, reports, scratch inventory and failures.
Stop on failed observation, lost ownership, a disk limit or deadline.
The [guard samples usage](artifact-lifecycle.md#what-the-runners-enforce).
The privacy and measurement controllers join a Windows job before launch
so their children inherit it even during startup. An independent thread
checks the controller and observation deadlines every 50 ms. The loss
deadline includes sending the command. During capture, three seconds
without progress on the checks also triggers shutdown. The watchdog asks
the session to stop and allows five seconds for cleanup before terminating
the test process and its job. Check closure after any interruption.

After a successful run and inventory, verify the timestamps, video-only
stream, colors and motion of the completed segments offline. Pass
`--scratch <directory>` if the test used a custom scratch location.
The checker requires the matching successful storage inventory even if
the controller reported success before its final disk check. It compares
all output paths and sizes against the inventory. Keep analysis reports
and separate hashes for subsequent reuse outside the trial directories.

```powershell
python tests/window_privacy.py artifacts/window-minimize --minimize-only --ffmpeg (Get-Command ffmpeg.exe).Source --ffprobe (Get-Command ffprobe.exe).Source
```

This test cannot establish worker response time, restored capture, behavior
with duplicate windows or storage qualification. The full privacy check
still requires both sessions and both screenshots.

## Retained replay from closed samples

Reuse a previously decoded standalone video session with a trusted SHA-256
inventory. Preview the plan. Supply the original digest of `segments.csv`
followed by the digest of each closed chunk in manifest order, starting at
chunk zero. Exclude any unlisted tail. Use one fresh root per session.

```powershell
dotnet $checks --window-retained-plan
dotnet $checks --window-retained-checks artifacts/window-save $session ($digests -join ',')
python tests/window_retained.py artifacts/window-save artifacts/window-video --ffmpeg (Get-Command ffmpeg.exe).Source --ffprobe (Get-Command ffprobe.exe).Source
```

For a session from `--window-av-checks`, substitute `--window-retained-av-checks`
and use `artifacts/window-av` as the second decoder argument. The decoder
checks AAC packet spacing, decodes stereo samples and derives the last usable
picture independently. It rejects a saved track length difference above one
video frame. This cannot establish content synchronization or audible sound.

The check simulates loss 250 ms beyond the last closed segment. It stages
private copies, uses a test-only reservation for the bounded sample, then
exercises replay admission, export, validation and publication.
The decoder checks every eligible frame against the source geometry, timing,
background and moving marker. The first segment is warmup. Keep all originals,
reports, published clips and failed attempts. This route cannot establish live
loss timing, A/V sync, worker eligibility or measured storage headroom.

## Selected-window measurements

The preview and `functional-test.json` identify the private functional
scope, capture and closed Save counts, deadlines and disk commitments.
These tests never issue calibration. Ordinary worker checks still require
[applicable storage evidence](../docs/storage-admission.md#reuse-after-rebuilding-the-recorder).

Preview before live execution. Use an isolated private root, a free recording
host and verified window and system audio scope. The owned
borderless window may take focus. The renderer plays low-level coded tones on
the default stereo 48 kHz float endpoint. Other sounds can enter the recording.
The test leaves device and volume settings alone.

```powershell
dotnet $checks --window-measure-plan artifacts/window-close close
dotnet $checks --window-measure artifacts/window-close close
python tests/window_measurement.py artifacts/window-close
```

Choose one mode per fresh root. `close` exits the test application after
seven closed segments. `restore` first minimizes it and saves, restores
the same window, then records a fresh session and exits. Both modes allow
512 MiB of output and stop at 384 MiB. `minute` exits after 63 segments
and requires a complete 60-second save. It plays six markers across the
minute and allows 1536 MiB of output with a stop at 1152 MiB. Each run
uses a separate 64 MiB scratch directory with 32 MiB for shutdown.
The preview resolves the sibling default or the configured
`F10_TEST_LAUNCHER_DISK_SCRATCH` override. Use the same root, mode and
environment for execution. Combine the two budgets on a shared volume
and leave 100 GiB free on each affected volume. Keep all media, hashes, reports and failed runs
private. No automatic retry.

The fixture brackets its minimize and close calls with QPC timestamps.
The analyzer reports signal delay and a range for detection by the
controller's target poll. The lower bound is zero if the poll succeeds
before the call returns. Older runs have no bounds. These timings do not
measure a worker status update, notification visibility or encoder stalls.

For `restore`, analyze the full root together. The checker verifies the fixture
process and start time, increasing window generation, distinct session directories
and advancing picture IDs across the two decoded sources, including preroll.
The first recovered picture must come from a paint after the restore call
returned. The controller timestamps the first closed segment observed after
checking the target, capture health and playback. The checker allows at most
10 seconds from the start of the restore call to that observation. Older
trials without the observation report a null bound. This measures the private
controller. A standalone re-export cannot establish recovery or worker readiness.

The controller checks for producer exit and no automatic MP4 before it
requests Save. It checks loopback availability at launch, during capture and
on both sides of shutdown. A reconnect cannot erase an interruption. The
analyzer marks older trials without these observations as `unobserved`.
Nonzero encoder exits remain failures even if later decoding succeeds.
ReplayCache uses a private ledger and a closed-input
test estimate. The native sampler counts physical file identities across
the buffer and clip directories. It records allocation changes, including
positive growth after a shrink, and reports missed samples. Peaks are
sampled values and can miss transient work. These are separate from disk
write throughput, total machine usage and production admission.

For the fixed 1920x1080 counter fixture, the offline checker also examines
the top-right 768x384 pixels of every decoded segment and saved frame. That
area contains only the green background. It rejects a 16x16 tile mean more
than 12 levels away from the expected value in any RGB channel. This catches
a full-size notice even for one frame. It cannot identify the cause of an
unexpected color, exclude every sub-tile change or certify arbitrary game
pictures. Capture includes the cursor. Keep it outside this area before
and throughout recording. Run click tests separately. Any unexpected tile
leaves the cause inconclusive. To claim exclusion, independently establish
that the readable card was inside this area during the interval saved.

For a separate attended close run, build MigrationTests in Release with
the same pinned window engine property as WorkerChecks. Preview with
`dotnet $migration --notice-measure-plan artifacts/notice-close`, where
`$migration` points to F10Recorder.MigrationTests.dll. Both notice measurement
commands require a child of the current directory's `artifacts/` folder. After checking
recording scope and coordinating the attended steps, use `--notice-measure-close` with that fresh path.
The close budgets and effects above apply. Keep the primary monitor at
1920x1080. Read both three-digit codes without clicking, report them in
order and describe any interruption before inspecting notice-observation.json.
Run the same offline checker. Require both codes to match, successful exit,
and complete analysis. The first card follows the first closed segment.
At least 120 distinct saved paints spanning two seconds must fall inside
its sampled interval. The second follows actual fixture closure and
cannot prove exclusion. The poll-to-show interval ends at return from
the presenter. It excludes worker transport and cannot establish the
time pixels became visible. This diagnostic uses a private capture session.

The offline checker uses FFmpeg and ffprobe. It matches numbered pictures,
checks every decoded source picture against the next completed fixture
paint and rejects pictures that remain stale for two seconds after that
publication. It allows one frame of rounding and clock uncertainty.
A repeated picture alone does not establish a stall when the fixture
has stopped painting. The checker also compares coded audio against presentation brackets
and the render clock. Negative offsets mean audio leads video. Each observed
offset plus timing uncertainty must stay below 50 ms. For a failed short
session with a later hash-bound retained export, supply the original root
and `--replay-root <retained-export-root>`. Allocation still describes the
original attempt. Software timing excludes physical audio and display delay.
The fixture does not establish real game behavior, an exclusive fullscreen
mode, long-run drift or the production worker's storage qualification.

## Acquisition and output rates

Window capture requests an acquisition ceiling twice the selected output frame
rate. The downstream `fps` filter still produces the selected output rate, with
or without system audio. For example, 60 FPS output requests up to 120 FPS from
`gfxcapture`; it does not create a 120 FPS replay.

| Selected output FPS | Window acquisition ceiling |
| --- | --- |
| 24 | 48 |
| 30 | 60 |
| 60 | 120 |
| 120 | 240 |

The headroom gives the output sampler more opportunities to select a recent
picture instead of asking two independent clocks to run at the same rate. It
cannot guarantee a fresh picture on every output tick. Windows/FFmpeg capability,
source presentation and system load can limit acquisition, and additional capture
work can increase resource use. Verify each claimed hardware/output-rate mode;
validation at 60 FPS does not qualify 120 FPS output.

Monitor acquisition retains its existing four-times-output ceiling. Synthetic
sources retain the selected frame rate. The configured-rate diagnostics describe
the requested policy, not measured source-picture throughput. Window screenshots
keep their separate one-frame capture request.

This policy does not change output bitrate, codec, audio timing, replay length or
saved preferences. Assess bitrate/image quality separately from motion cadence;
a high-bitrate profile used during testing does not change the 20 Mbps default.

## Clock boundary and acceptance

The assessed FFmpeg is Gyan git **7fd2be97b9**, not an inferred numbered release.
Its matching `libavfilter/vsrc_gfxcapture_winrt.cpp` reads SystemRelativeTime in a
1/10,000,000 timebase and subtracts the first timestamp. The adapter preserves
relative deltas and re-anchors once at downstream first-frame delivery using the
existing RTC bridge. **That delivery anchor does not prove the first acquisition
epoch or A/V alignment.** The first-frame delay remains unknown. This path is
experimental until coded cold/warm A/V markers and drift are qualified. The
monitor acquisition policy, 100 ms audio cushion and PCM acquisition timestamps
are unchanged. Diagnostics retain delivery-anchor timing and omit raw window handles.

Required independent gates:

1. Portable configuration/status rules and rejection of ambiguous/missing source;
   modern application and verification builds; protocol, restart and persisted pause checks.
2. Real worker source loss/minimize/restore/resize, retained saves, UI detachment,
   source recreation/handle reuse and save/apply/cancel transition races.
3. Full decode; exact per-track missing/equal/decreasing DTS and decoded PTS;
   underlying client pixels beneath visible separate F10 surfaces. Preserve
   rejected attempts. A valid short clip is not a full requested replay.
4. Coded A/V alignment/drift and full default five-minute retention/export;
   screenshots of live targets, device switches, process/UI restart and long runs.
5. Actual CS2 gameplay with real F10 controls: keyboard, Escape, focus return,
   settings changes and continuity; classify presentation mode. Borderless fixture
   results do not prove true exclusive fullscreen, game performance or HDR.
6. User-coordinated sign-in/reboot acceptance, preserving deliberate pause.

Local machine-specific reports and third-party source extracts remain in ignored
`artifacts/`. Binary release and installation acceptance remain incomplete until
clean-footage/coexistence and applicable acceptance gates are met. Early prototype
source integration does not assert those gates passed; see
[prototype status](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/prototype-status.md).

## Retained display replay

For private, closed 1080p60 H.264 monitor evidence without audio, use
the queue build that includes the pinned media executable. Review
`--window-retained-plan` first. Supply the reviewed SHA-256 of
`segments.csv` followed by each listed chunk digest in order starting
at chunk **1**. The manifest must start at zero and include the warmup
row even when the excluded chunk zero is gone. Allow 2–20 eligible
chunks, at most 20 seconds total and 48 MiB of inputs.

```powershell
dotnet $checks --window-retained-plan
dotnet $checks --display-retained-checks artifacts/display-save $session ($digests -join ',')
```

Use a fresh task-owned root. Allow 512 MiB with a stop at 384 MiB,
64 MiB sibling scratch and 100 GiB free. The check copies and verifies
the selected evidence, simulates loss 250 ms beyond the final row and
runs one closed Save with normal validation and a test-only reservation.
It can use NVENC. It starts no acquisition or playback and installs no
calibration. Limit the controller to 60 s plus producer cleanup. Keep
the copies and output for independent decoding and marker comparison.
This does not test the visible warning or the live restart.
