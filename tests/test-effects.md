# Verification launch effects

Apply [recording permission](experiment-contract.md#recording-permission)
to every route. Verify that current authority covers this batch or retry
before recording screen or system audio. Confirm any outstanding
manual actions, disruptive effects and real microphone opt-in separately.

## Development launcher

Preview [the launcher](../run.ps1) with `./run.ps1 -Plan` and
[its checks](run.ps1) with `./tests/run.ps1 -Plan -Visible`.
The default check copies launcher and SDK selection files into a minimal
fixture for missing output and unprepared offline failures. It needs a
resolvable SDK but no Git copy or compilation. On Windows, `-Visible`
uses two private [test checkouts](../docs/coding-standards.md#disposable-test-environments),
locked builds, intentional compilation and identity
failures, a read-only rejection probe for the installed profile, a paused
ordinary worker on test data, alias and concurrent launches, graceful
restarts, stale shutdown requests, copied busy status fixtures and
simultaneous paused development windows and workers. Busy reports simulate
saves, manual recording and finalization without capture. Allow 4 GiB plus
package cache growth. Account for the disposable checkout and profile
contents under the [retention policy](artifact-lifecycle.md#retention-policy).
Preserve unresolved launch diagnostics and active profile dependencies.
These checks request no capture. They can take focus, enumerate devices,
register global shortcuts and interrupt NVIDIA Instant Replay.
Reserve the desktop and leave controls alone until the checks quit their
own instances. Check the printed profile paths if a launch times out.

### Published Settings

In a disposable Windows checkout, run [the publication launcher checks](run-published.ps1)
before publishing with `./tests/run-published.ps1`. Then run
`./build.ps1 -Publish` with 3 GiB free plus package cache growth.
Preview `./tests/run-published.ps1 -Plan -Visible` and
`./tests/published-smoke.ps1 -Plan`. Apply the same desktop precautions
as above. Run the following separately with recording off.

- `./tests/run-published.ps1 -Visible` needs an unused default development
  profile. It checks paused Settings, worker identity, conflict handling,
  unavailable SDK, installed files and startup. After graceful quit it adds
  a temporary source file, checks stale rejection, opens the older package
  explicitly, then quits and retains the edit under `artifacts/`.
- [`./tests/published-smoke.ps1`](published-smoke.ps1) opens ordinary paused
  Settings in a new directory directly under `artifacts/` with test-only
  shortcuts. It dispatches a paused Save, toggles the overlay twice and
  checks notice placement, preferences and both process exits. Add `-PackagePath`
  for a trusted explicit package. Avoid `-KeepOpen` unless taking manual
  ownership of the probe. Retain the profiles and logs after shutdown.

## Bounded recording

Start with [the open claim](experiment-contract.md#before-new-recordings).
Reuse matching results and offline checks first. For a remaining functional
question, choose the smallest supported observation.

- Use `active-save` for video-only acquisition during a warm-up Save (B2).
  Check decoded frames against available history and distinct new source
  counters between acceptance and publication. Later health alone leaves
  overlap inconclusive. Inspect `frames.json`, `history.json` and `overlap.json`.
- Use [`window-interruption`](window-capture.md#bounded-worker-interruption)
  for minimize, same-title ambiguity, retained Save and resumed recording
  of the original window. It consumes two acquisitions.
- Use `desktop-save` for the private Desktop (B3) rejecting the wrong
  instance, closing while segments advance, reconnecting and invoking Save.
  Use [`desktop-warning`](window-capture.md#desktop-warning-and-recovery)
  for visible interruption and dismissal across the two acquisitions.
  Check Desktop observations and `desktop-isolation.json` separately
  from the worker reply. Neither exercises installed global shortcuts.
- Run `audio-save` alone. It plays audible coded tones for up to 16 seconds
  and captures default system audio, potentially including other apps.
  Check decoded video, AAC and marker timing in `audio.json` for a nine-second interior
  export after shutdown. Concurrent audio Save and endpoint accuracy remain
  separate claims. No scenario uses a microphone.

### Preview and run one step

Start a fresh PowerShell 7 process at the private Windows checkout root with
Python on PATH. Use the [selected SDK](../docs/development.md#sdk-selection)
for all builds and point the app hosts at its runtime in this process.
Close the shell when finished to discard these environment changes.
Use the full path to the verified
[window clock engine](window-capture.md#window-shutdown-build) as `$engine`.
Use only a private, local, unredirected `artifacts/` directory. Create it
if absent. Build only missing or changed inputs. Stop on any command failure.
Choose the steps and reason before building so Desktop scenarios include
the matching private host.

```powershell
$steps = @('active-save')
$why = 'Verify acquisition during publication'
if (!(Test-Path -LiteralPath ./artifacts)) {
    New-Item -ItemType Directory -Path ./artifacts -ErrorAction Stop | Out-Null
}
$parent = Get-Item -LiteralPath ./artifacts -Force -ErrorAction Stop
if (!$parent.PSIsContainer -or ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected an ordinary private artifacts directory.'
}
$sdk = ./resolve-sdk.ps1
$env:F10_DOTNET = $sdk
$env:DOTNET_ROOT = Split-Path $sdk
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
& $sdk restore projects/F10Recorder.WorkerChecks --locked-mode
if ($LASTEXITCODE) { throw 'WorkerChecks restore failed.' }
& $sdk build projects/F10Recorder.WorkerChecks -c Release --no-restore "-p:F10QueueEnginePath=$engine" -m:1
if ($LASTEXITCODE) { throw 'WorkerChecks build failed.' }
. ./tests/bounded-execution.ps1
if ($steps -match '^desktop-') {
    & $sdk restore projects/F10Recorder.Desktop --locked-mode
    if ($LASTEXITCODE) { throw 'Desktop restore failed.' }
    & $sdk restore projects/F10Recorder.AcceptanceUi --locked-mode
    if ($LASTEXITCODE) { throw 'AcceptanceUi restore failed.' }
    Build-BoundedDesktop -QueueEnginePath $engine
}
$batch = [guid]::NewGuid()
$plan = Get-BoundedSequence $batch $steps $why
$plan | ConvertTo-Json -Depth 10
```

The preview calls WorkerChecks `--bounded-recording-plan`. It cannot start
capture. Expect `CanStart=false` pending shared reservation and producer
write limits. Check refusal reasons, hashes, revision, effects, history
and cumulative decision. The preview declares H.264 NVENC as a requirement.
It does not detect encoder availability. Verify host support separately
before requesting a turn. The runner performs
[preflight and reservation](artifact-lifecycle.md#before-a-trial) for the
whole step on one volume. Never issue or activate calibration for this test.
For offline controller regressions use [the sequence checks](bounded-execution-checks.ps1).

Review the whole sequence independently. Combine reviewed steps only within
authorized effects and cumulative allowances (at most three acquisitions,
three failed preflights, 540 seconds and 6 GiB committed). Preserve batch ID,
ordered steps, reason and checkout across retries and handoffs. Justify a
temporary diagnostic by the unanswered observation. Recheck changed effects,
resource bounds and permissions before running. Retain the evidence and keep
only repeatable regression checks with lasting value.

Before **each** live step verify [permission and exclusive turn](experiment-contract.md#recording-permission).
Announce the visible non-activating 1080p60 counter, relevant effects,
sources, duration (30 seconds capture limit, 90 seconds step allowance)
and stop conditions. All five run in the background. For audio also check
`& (Get-BoundedWorker) --bounded-recording-audio-readiness` and defer on
unknown or busy input or playback. Leave volume, mute and other apps alone.
For separate foreground work justify the need, defer unsafe transitions
and leave focus to Windows. Rehearse and group compatible attended checks.

Use the [coordination commands](bounded-coordination.ps1) loaded with the
controller. Run from the executor's checkout with each participant's own
session identity. The checkpoint lives beside the shared ledger in the primary
checkout's ignored `artifacts/bounded-<host>.json`. Keep it and its lock file.
It stores one active turn and prior releases across linked worktrees.
Other scopes still require explicit host coordination.

The coordinator uses the assigned executor's session GUID as `$executor`.
Use `-Assignment Delegated` below for a delegated executor. Only a verified
standalone executor uses `-Assignment Standalone` with its own GUID.
Describe changed permission bounds with `-PermissionScope`. For technical
retries pass the same `-Diagnosis` and `-Correction` at preparation and execution.

```powershell
$draft = New-BoundedTurn $batch $steps $why $executor -Assignment Delegated
$turn = $draft.Turn
Get-BoundedTurn | Select-Object Summary,ReviewedScope,Review,Unresolved
```

Obtain the [independent review](experiment-contract.md#independent-experiment-plan-review)
if approval was not reused. The coordinator records the reviewer's session GUID,
actual decision (`Approved` or `Rejected`) and report reference. A rejection
requires cancellation and release. After fresh checks and notice, the
coordinator confirms the agreed turn, generating a five-minute receipt.

```powershell
# Only for a new review
Set-BoundedReview $turn $decision $reportReference -Reviewer $reviewer
# Only after approval and current human authorization
Confirm-BoundedTurn $turn -Authorized -HoldsChecked -ResourcesChecked -NoticeGiven
```

The executor independently verifies the same turn ID, current permission,
sources, holds, resources and notice. Leave `FFREPORT` unset. Allow at least
90 seconds before expiry. Invoke once. The controller checks hashes and the
[runner](../projects/F10Recorder.WorkerChecks/ScenarioTurn.cs) verifies
the checkpoint, executables and single-use receipt before starting.

```powershell
$current = Get-BoundedTurn
if ($current.Turn -ne $turn) { throw 'Reconfirm with coordinator.' }
Invoke-BoundedStep $batch $steps $why -Turn $current.Receipt -NoticeGiven -Confirmed
Get-BoundedTurn | Select-Object Summary,Observation,Unresolved,ReleaseReady
```

The executor runs `Stop-BoundedTurn $turn -Cancelled` before issue or
`Stop-BoundedTurn $turn -ShutdownConfirmed` after verifying shutdown and
retention. The coordinator checks `ReleaseReady` and explicitly runs
`Close-BoundedTurn $turn -Release`. No outcome automatically releases a turn.

After interruption inspect `Get-BoundedTurn`. Add `-Recover` to shutdown
confirmation for an interrupted preflight, an unclaimed launch with no
output and no running controller, or a verified final manifest
missing its controller result. Recovery charges the full step allowance.
Preserve incomplete evidence and reconcile unresolved resources, including
the turn's own [reservation](artifact-lifecycle.md#shared-disk-reservations).
Never clear other reservations. If the owner explicitly replaces a missing
coordinator, the delegated executor records
`Set-BoundedCoordinator $turn $replacement -Reassignment $evidence`.
Cancel any previously confirmed but unissued turn and prepare a fresh one.
Exercise the [offline coordination checks](bounded-coordination-checks.ps1)
without recording.

An issued turn records `.issued.json` before refreshing the preview and
audio readiness. Failed refreshes count against preflight, time and storage
limits. A preview alone consumes no attempt.
Check stage, expected and actual results, category, acquisition count,
release, timing and bytes against the attempt record and output manifest
when launched. Retain media, witnesses and failures through review.
Confirm producer, Desktop, renderer and reservation release as applicable
before releasing the turn. Stop on missing results, safety violations or
uncertain release. Reconcile before any further work on that host.

Refresh `Get-BoundedSequence` for the same batch. Respect its decision and
stricter [retry limits](experiment-contract.md#trial-interruptions).
Correct configuration, reassess capacity, wait out verified contention or
interference, repair faults or add a diagnostic observation as indicated.
Record `-Correction` for a permitted retry and `-Diagnosis` for a technical
failure before a fresh scenario. Never loop or resubmit a failed Save.
Stop on suspension, exhaustion or completion.

## Generated audio track replays

The [offline replay procedure](audio-clock.md#generated-audio-track-replays)
reads generated media only. WorkerChecks `--audio-tracks-plan` previews
the check. Use isolated roots for eleven TS chunks (8 MB input limit),
the cache, reservation ledger, snapshots, MP4s, logs and scores. Allow
60 MiB per layout with these fixtures, separate from builds. Check capacity
before and after each command. The packet check uses a cooperative 30 s
deadline and needs normal Windows file permissions for local publication.
Separate mode also exercises cached exact fallback under a second private
cache. It tests sharing on its own aliases and stops before encoder launch.
The optional `--audio-tracks-stage` check reads a generated video boundary
of at most 64 KiB, simulates the encoder and publishes one generated MP4.
Allow 30 MiB for that check. The optional FFmpeg and Python steps run
separately. Retain reports and
hashes, failures, and media through independent decoding and review.
No live input, installed catalog, hotkeys or external worker are used.
The offscreen `--playback-ui` route uses simulated playback and worker
responses, a private profile and PNGs including audio warning actions.
Allow 10 MB and 20 seconds.

### Generated recovery markers

The [recovery check](audio-clock.md#same-device-recovery-and-content-alignment)
uses the virtual loopback fixtures described below. Preview
`python -I -B tests/audio_recovery.py --plan`, WorkerChecks
`--audio-tracks-plan` and `--audio-tracks-worker-plan`. Reserve 30 MB
for each Python command, 60 MiB per closed packet publication and
60 MiB per worker run, above 72.5 GB free. Use fresh folders under
`artifacts/` and check capacity, inputs and inventory between steps.
The Python verifier uses software FFmpeg and ffprobe for up to 30 seconds
per child. It holds Windows read leases from hashing to the end of each
decode or encode. A seven-byte fixture verifies that a concurrent writer
is refused and a second reader is allowed. Preserve the calibration and
test files, scores, hashes and all failed or partial evidence.

For each layout `--audio-tracks-worker` reads eleven generated chunks,
their hashes and the scored MP4 digest. It runs one private worker in
the test process for up to 45 seconds plus shutdown. It uses a hidden
message window, the current-user control pipe, foreground metadata,
startup reads, an isolated profile and a private closed-source storage
model. It checks one Save and normal Quit. No device, screen or real
microphone input, registered shortcuts, engine process, installed catalog,
startup writes or changes to the installed recorder. Use the normal user
token for the protected files and pipe.

## Virtual microphone

The [microphone fixture and verifier](audio-clock.md#virtual-microphone-and-one-mixed-track)
use a fresh directory under `artifacts/` per command. Allow 10 MB for isolated
profile documents, offscreen renders and generated PCM, then 10 MB for the
generated MP4 and verification report. Budget builds separately. The optional
Python check runs FFmpeg and ffprobe with a 30-second limit per child.
Preserve the reports, hashes and failed cases. Retain generated media until
the independent mix and transition checks are complete. No recording devices,
playback, desktop acquisition, real shortcuts or worker processes are used.

The [worker variation](audio-clock.md#audio-page-and-worker-pipe) uses a separate
fresh root with the same budget. It runs a paused worker on an STA thread
in the test process for up to 35 seconds. It uses a private profile and
ownership directory, a hidden message window, normal foreground metadata
sampling, startup status reads and the current-user named pipe. It accepts
status, microphone actions, isolated selection changes and quit. No hotkeys
are registered and no recording device or external recorder is started.
The harness requests quit and checks worker exit. A restricted token can
prevent access to the private pipe. Preserve that attempt as inconclusive.
The same check exercises a held legacy profile on a paused synthetic host
and a fresh setup draft with a simulated worker reply. Both use separate
task-owned profile folders. No startup or installed settings are changed.

The [one-minute rehearsal](audio-clock.md#one-minute-microphone-rehearsal)
uses the same paused virtual worker with detached Audio controls, private
receipt checks, host and storage metadata reads and no real endpoints.
Allow 45 seconds plus shutdown, 35 MB for the private profile, receipt copy,
logs and PCM, and 25 MB separately for generated video and decoding evidence.
Use fresh directories. The verifier runs FFmpeg and ffprobe with a 30-second
timeout per child. Keep failures and the generated comparison until the
physical Save review. This route never arms the worker or registers keys.

The [Windows input adapter checks](audio-clock.md#windows-microphone-adapter-with-virtual-endpoints)
run with LoopbackChecks as described below. They use generated buffers and a
virtual permission provider. The concurrent mute and blocked-start checks
use bounded waits. Allow 30 MB for the whole LoopbackChecks trial including
`mix.mka`, `separate.mka`, `recovery-mixed.mka`, `recovery-separate.mka`,
the reports and log. Allow 15 MB in a fresh directory per original
microphone mix verification. See [generated recovery markers](#generated-recovery-markers)
for the additional encode and decode budgets.

The ordinary desktop worker is a different route. It reads microphone
metadata and permission status, including while paused. An admitted session
with system audio and a permitted enabled microphone can open that input.
An activated profile with system audio and an available enabled or muted
microphone may also register Alt+F2, including while paused. Keep this
shortcut in the effects budget of any such worker test. The
[offline shortcut checks](audio-clock.md#microphone-mute-shortcut) substitute
registration and event delivery and use no real key.
Check the isolated profile and the authorized sources before live execution.
Use the virtual checks above for device-free engineering.

The [attended shortcut check](audio-clock.md#attended-windows-shortcut-check)
temporarily registers only Alt+F2 on a hidden Windows message window for
up to 150 seconds. Preview the plan and obtain permission before registration.
Use one fresh folder under `artifacts/` and allow 1 MB for the paused profile,
readiness, events and result. Keep failed attempts. It opens no real audio
device, plays no sound, starts no recorder and injects no keys. Create
`stop.request` inside the trial folder to abort. It stops after two
toggles, a session, power or display change, failure or timeout. Confirm
window disposal and process exit before leaving the trial. No automatic retry.

## Microphone controller

The [997 Hz microphone meter](replay-output-demand.md#microphone-tone-meter)
has a text preview and a generated offscreen check. Its separately
authorized live command reads input metadata and opens only the selected
microphone after Start, with a 20-second deadline. Stop or Escape cancels.
It retains aggregate measurements and private device metadata. No audio
file, desktop capture, PC playback, hotkeys or retry.

The [one-Save controller](audio-clock.md#microphone-controller) has separate
commands. The plan prints text. The check uses a detached panel, generated
states, a temporary profile, startup metadata and simulated transport.
The inputs command reads Windows microphone names, IDs and permission
status without opening a stream. Allow 5 MB each.

Preflight reads the host, display, two endpoint identities, format and
startup metadata, verifies the engine and uses a private profile, catalog,
current-user pipe and hidden worker window. It temporarily registers
Ctrl+Alt+Shift+F4 through F6. The native microphone remains disabled and
Alt+F2 inactive. A veto before process creation blocks capture and audio
startup through worker shutdown. A separate storage guard runs without
a producer. No recording, sound, test screen, account install or change to
user settings. Allow 25 MB, 90 seconds plus shutdown.

Only the separate, explicitly authorized take covers the primary display,
records it and all selected playback, plays stereo tones, opens the selected
microphone in enabled intervals and temporarily registers Alt+F2 while
enabled or muted. Keep private content hidden and other audio quiet.
Click the cover within eight seconds if prompted. Escape or `stop.request`
under the take root aborts. Stop on lost focus, changed devices, uncertain
state, storage risk or failed acquisition. No automatic retry.
Allow one Save, 90 seconds to request it, 60 seconds for publication and
180 seconds overall plus shutdown. Budget 8 GB on the output volume, stop
at 7.5 GB and preserve 100 GB. Allow 100 MB incidental on the system drive
and preserve 150 GB. Keep the isolated recording, source segments, reports,
hashes and partial evidence until decoding and review. Confirm producer
exit, normal Quit and empty reservations before any further trial.

## Static confirmation tooling and pure CI regressions

[Package preparation and verification](replay-confirmation-package.md) builds
prospective C00/retained-minute metadata, dependency hashes and a static HOLD
manifest. It creates no authorization, Ready clock, execution release, recording
or acceptance result. Its complete controller dependency closure is development
tooling and is not included in a product project.

`tests/replay-confirmation-pure-checks.ps1 -Plan -Root <fresh-artifacts-root>`
previews the standalone suite. Omit `-Plan` to run three generated PowerShell
controller/v9-release/v10-release fixtures. At most one owned child runs at a
time, with a40-second cleanup-inclusive limit per route,330seconds for the suite,
256MiB sampled child RAM,8MiB/256files output and1MiB per log stream. These are
sampled budgets, not OS quotas. Failed outputs remain in the fresh root.

`-Scope Integrated -Sdk <pinned-dotnet> -AssemblyPath <matching-WorkerChecks.dll>`
adds four managed presentation/protection/metadata/same-C00 routes; generated
metadata allows512MiB sampled child RAM. Package tests additionally exercise the
strict retained parser when `CONFIRMATION_CHECKS_SDK` is set. CI enables these
five integrations only with their complete owning source/selector set; otherwise
it visibly reports them deferred. An incomplete owning source set fails CI.
The standalone tests still validate the versioned static profile and both
emitted templates through two bounded owner `-Template -Plan` previews.

No suite invokes owner `-Run`, media payload, capture, GPU/device, audio playback,
real profile/catalog or empirical qualification. Passing generated checks changes
no issue, performance, storage, acceptance or release evidence requirement.

## Independent presentation reference: offline preparation only

The prospective v5 method requires the explicit
`ProtectionScope=fixture-marker-roi;global-mask-diagnostic-v1` and
`MarkerTransitionScope=fixed-H03-source-reference;forward-only-no-divisor-no-wrap;coalesced-same-id-only-v1`
operands. It decodes
the same acquired texture's 576x48 complementary marker ROI and retains the
global `ProtectedContentMaskedOut` flag in every trace row. That global flag is
diagnostic rather than a blanket ROI veto; no full-frame unmasked proof follows.
All existing ownership, continuity, current/next ID, native QPC, workload,
one-frame and 50ms gates remain. V3/v4 configurations and missing/other policy
scopes reject. V5 is restricted to the actual H03 source-reference fixture,
divisor one and its finite no-wrap frame domain; arbitrary content cannot use
this policy. After Ready, a coalesced row may repeat the previous marker ID,
retaining its original birth/link. A changed ID must still have Accumulated=1;
backward IDs, clocks, ownership and missing-next failures remain sticky. Every
raw row/counter/flag remains. This is a prospective method amendment: offline
preparation does not authorize v5 native use, another acquisition or relabeling
failed v4 evidence.

The prospective v6 method uses the distinct identity
`independent-desktop-presentation-interval-v6` with
`MarkerTransitionScope=fixed-H03-source-reference;forward-only-no-divisor-no-wrap;coalesced-adjacent-two-interval-v1`.
For a post-Ready adjacent marker change with two accumulated desktop updates,
the previous and current native presentation timestamps bound the transition.
Each source picture must pass the existing one-frame-plus-bridge test for every
time in that interval. The signed A/V calculation includes both residual
endpoints and keeps the existing uncertainty terms and 50 ms threshold. The
same fixture, protection scope, readset, and pre-Ready bootstrap apply. The
method identity and hash bind the live observer, closed reader, and retained
validation.

For a same-source confirmation with independent presentation, the controller
joins the fixture after the primary save and confirmed capture/audio drain.
Normal fixture exit and a complete observer closure precede the paired exact
export. New C00 requests bind picture qualification to the saved frames. The
observer keeps every native row and checks row integrity through fixture closure.
After source decode, the oracle checks transitions through the actual successor
of the last selected picture, including the transition that establishes that
successor. A missing successor fails. Earlier requests keep full-trace scoring.
The 25 ms paint bound includes the final display witness, and audio checks
retain their existing coverage. The
controller checks recording health during the primary save and verifies that
newly completed segments covered the frozen request before stopping capture.

The preserved pre-Ready bootstrap permits a coalesced image before computed Ready to
restart only the unproved bootstrap after all ownership, ordinal, native-clock
and backward-ID guards pass. All raw rows/flags remain. Two clean observed ID
transitions must then prove Ready within the unchanged 10s deadline. Under v5,
changed-ID coalescence after Ready fails. The closed parser replays this logic and
requires every prefix row's After at/before declared Ready and every subsequent
row's Before at/after it. Prefix IDs without births cannot qualify source or
output pictures; no captured frames are trimmed or substituted.

`--replay-presentation-protection-plan` previews the focused generated v5
policy/raster/ledger controls. `--replay-presentation-protection-checks
<fresh-report>` runs one helper for at most 30s, 256MiB/2048 handles, with a report
under 1MiB. It makes no native/device/desktop/UI/audio/codec calls or children.
The metadata checks below also exercise flagged closed traces, explicit method
policy, v3 rejection and malformed/omitted flagged rows. Old control counts keep
their original method/source scope; they are not new v5 executions.

`--replay-presentation-offline-plan` previews generated model, raster, reader and
real lifecycle-wrapper controls. `--replay-presentation-offline-checks <report>`
runs one helper for at most 30 seconds with one generated observer thread at a
time and a fresh report under 1 MiB. Its generated factories/sinks make no
desktop/device/UI/audio/codec acquisition or native file-ownership calls. A
blocked generated reader is explicitly released and joined; this is not live
native termination evidence.

`--replay-presentation-metadata-plan` previews generated JSON/CSV fixtures through
the actual closed-reference parser and early retained-method guard.
`--replay-presentation-metadata-checks <fresh-root>` uses one helper for at most
30 seconds, at most 512 MiB, 64 files and 1 MiB in a fresh ignored root. It reads
only its generated nine-file reference and creates no children, native file
owners, graphics/device/UI/audio/codec activity or capture. Its exact source and
launcher need independent review before invocation. These checks establish
parser rejection and guard behavior, without empirical media acceptance.

`--replay-presentation-method-plan <method-json> <sha256>` reads bounded pinned
nonmedia configuration and prints exact effects/readsets without executing them.
The v3 method retains all shared bridge/render-clock/CFR/interpolation/audio-grid
uncertainties and uses one native QPC tick instead of the unused GDI midpoint
half-width. The existing same-C00 offline checks exercise the actual uncertainty
function over generated values; they establish no real native timing result.
For the native-bound fixture, strict audio/GDI reference construction follows
the genuine validated request/release/foreground; audio Ready and another
foreground check precede the observer. The existing total 10s Ready deadline
includes that startup. Pre-admission GDI diagnostics are separate and unqualified
(2 MiB CSV plus 16 KiB summary); no pre-arm row can enter qualified paint/clock
evidence. All qualified 25ms GDI/2ms audio, one-frame and 50ms gates remain.
Fixture costs report process totals through the final disposal observation and
both phase coverage; the later exit tail and GPU cost remain explicitly unknown.
Generated phase/factory/TextWriter controls make no device or native FILE calls.
The separate fixture `--presentation-reference` route remains a native capture
effect needing an independently reviewed admission and explicit additional
acquisition scope. It adds one thread/device/duplication client, up to 150,000
rows, 110,592 bytes of GPU-to-CPU ROI data per desktop update (16,588,800,000-byte
finite ceiling), a 20 MiB trace and bounded metadata. No vendor/product rebuild,
ordinary Saved sample, preference change or new recording is authorized by the
offline routes. Native file-sink/atomic-poll/ownership controls must receive
their own exact source/effects review before execution; generated sinks do not
establish those Windows behaviors.

## Same-C00 v10 offline controls and held plan

`--replay-same-C00-offline-plan` previews generated metadata/timing/PCM controls;
`--replay-same-C00-offline-checks <fresh-report>` runs the actual marker classifier
and prospective source/selection/acceptance rules over generated memory only.
Bounds: one helper, 30s, 256MiB/2048 handles, 1MiB report. No native/device call,
media payload, codec, capture or empirical A/V acceptance is involved.
`--replay-same-C00-plan-shape <fresh-file>` emits implemented plan shapes and pure
argument/commitment metadata. `--replay-same-C00-freeze-request <metadata-config>
<fresh-file>` reads only the declared original receipt JSON/expected-host/review
metadata and emits a REQUEST, never a freeze or future recording receipt.
`--replay-same-C00-envelope-checks <retained-template> <fresh-report>` roundtrips
the actual v10 helper reader at 1/61/65 inputs and rejects unknown/changed outer
fields, using generated metadata only. The versioned v10 retained envelope allows
128KiB; historical plans retain their 64KiB owner limit.

The existing bounded `tests/replay-confirmation-offline.ps1 -Plan` owner accepts
`--replay-coverage-checks` for private JSON/ACL/NTFS dummy coverage controls,
including v10 loader/missing-parent/manifest/acceptance negatives. Same limits:
45s work/60s outer, 512MiB/4096 handles, 8MiB fresh dummy evidence, 60GB floor.
Its staged Cache control throws before codec creation. Native effects require
independent review; the sandbox may deny the private junction/ACL operations.

`tests/replay-confirmation-owner.ps1 -Plan -Template -PlanFile <template>
-ExpectedPlanSha256 <hash>` supports the actual prospective v10 templates without
inventing future files, hashes or timestamps. It reads pinned nonmedia/runtime
bindings and reports the conditional final path; a template cannot enter `-Run`.
Actual v10 C00/retained owners admit 16/9 managed roles, 1800/900 seconds and
fresh disjoint outputs. Their extra oracle scans add five to the six baseline
decoder passes, for eleven total. Source render work is one fixture thread,
not an extra acquisition/process. All raw/reference/CPU/IO/storage/time costs
belong to the finite plan. Actual source/reference/native closure qualification
and the one recording/four outputs remain ON HOLD until exact human release.

The conditional release adds three bounded metadata helpers (freeze, fixed
outside inventory, final preflight) and two separately invoked named-review
acceptance helpers. `ProcessController.Metadata.ps1` restricts those four
selectors to 50s work/60s whole, 512MiB/4096 handles, 1MiB per diagnostic stream,
held PID/birth and post-disposal closure receipts. Known fixed summaries/bounded
admission errors are checked after drain; this is not an OS pipe/memory quota.
C00 preparation starts within T0+30s and ends within T0+240s; T0 and the
T0+1800/T0+3600 windows never refresh. Future preparation may query actual
host/volume metadata, but starts no source/media process. These helpers remain
unexecuted here and are distinct from the generated offline fixtures.

The old readiness controls below describe their original v9-bound pack; they do
not replace the separate v10 source policy or authorize either media operation.

## Confirmation readiness controls

`--replay-calibration-selected-history-plan` and
`tests/replay-confirmation-offline.ps1 -Plan -Helper <helper> -Root <fresh-root>`
preview the selected-only native dummy-file checks. After independent effects
review, the launcher admits one pinned helper, 45s work/60s outer including
cleanup, 512MiB/4096 handles, 8MiB private dummy output and a 60GB free floor.
It checks exact selected-object inventory, alias-write/unlink/parent-rename
denial, excluded-object availability, duplicate paths and partial-constructor
closure. It never enumerates a retained recording session. The existing
frozen-history selector checks sticky namespace failure and retained owners;
its outer appends one byte to its own dummy file only after actual helper exit
to prove lease release. These are native fixtures, not media/provenance proof.

`tests/replay-confirmation-controller-checks.ps1 -Plan -OutputFile <fresh-file>`
previews pure fabricated process/control/argv checks: no child/native inventory,
30s/1MiB fresh report. `tests/replay-confirmation-release-checks.ps1 -Plan -Root
<fresh-root>` previews pure generated nonempirical authorization/template/order
JSON fixtures under the same30s/1MiB policy, with no child/media/native inventory.
`tests/replay-confirmation-owner.ps1 -Plan -PlanFile
<final-plan> -ExpectedPlanSha256 <hash>` reads bounded NONMEDIA admission/runtime
bindings and previews one of the fixed C00 or retained-pair owner routes.
The historical v9 pair cannot pass the current helper's controller check.
Only the [v10 pair](#same-c00-v10-offline-controls-and-held-plan) has a
maintained owner contract. Its `-Run` route requires the separately approved
invariant template, actual release, [current authorization](replay-calibration-effects.md#paired-confirmation)
and the original helper admission.
It supervises helper/native completion only; it does not supply the precise
independent source/A/V oracle or historical retained-content expectations.
No complete executable two-operation plan is supplied by these offline controls.
Recording and retained-media execution remain ON HOLD.

## Versioned coverage controls

`--replay-coverage-plan` previews the focused v9 route. After independent review,
`--replay-coverage-checks <fresh-ignored-root>` uses controlled private JSON/ACL/
NTFS metadata, 302 one-byte dummy inputs and actual serialized catalog resolution
for every integer 1–30. It checks malformed evidence, original-byte binding,
host/driver/recipe/volume/unit/domain/refit rejection, missing confirmations and
independent source/clock/endpoint acceptance, tier limits, full-tier tail/scratch
reservations and overflow. One actual Cache request with the C00 unmodelled
provider and private shared ledger reaches accepted staging, then deliberately
throws before any codec. An actual coordinator uses the serialized loader and
real destination checks through admission, Resume and a private capture
guard with **no producer launch**; removing only its private fixture bridge must stop that guard. No producer
is attempted and its explicit closure reports that fact.

Bounds: one helper, 45 seconds work/60 seconds outer, 512 MiB/4,096 handles,
8 MiB private logical output and 60 GB free floor. The outer controller samples
these bounds; they are not OS quotas. The fixture temporarily adds World Write
only to its dummy receipt, observes rejection and restores its ACL in `finally`.
It also reuses the existing native junction fixture to reject one catalog alias
inside this new private root, then removes only its reparse tag in `finally`.
Parent evidence is embedded bytes; traversal-like roles or path-reference fields
cannot select another evidence file. Run actual ACL controls outside filesystem
shims that suppress ACL mutations.
No engine, codec, media-payload reading/hashing/decoding, capture, audio, UI,
ordinary worker, account catalog activation, settings/startup or vendor changes.
Controlled positive receipts are nonempirical and never qualify this computer.

`--replay-five-minute-storage-checks` exercises the queue-specific C00 shape,
duration and graph selection, native observation intervals and stop prefix in
memory. This selector opens no device or media and grants no admission.

`--replay-coverage-C00-admission-checks` checks the single-source preparation,
full future commitments, fixed purpose window and rejection of six-source/refit
shapes in memory. Existing duration/model/commitment selectors remain focused
offline controls. `--replay-coverage-parent-checks <fresh-root> <5m-receipt>
<sha256> <30m-receipt> <sha256> <omission-review-hash>` reads only those bounded
original JSON receipts, checks original hashes/schemas/training/heldouts and
reports the rederived union. It creates no measured model or operational bridge;
historical process omissions remain missing. No media payload is opened.

Future operations are separate from these checks. `--replay-coverage-freeze
<request> <sha256> <new-output>` captures current canonical host metadata and
freezes reviewed parent evidence/target context. The historical standalone final
calibration Run uses `issue83-C00-current-context-frozen-union-v9`, one dynamic H03-shaped
pair, five minutes/420-second collector lifetime, 13 total process roles,
1,800-second whole/600-second offline bounds, with bound `coverage-freeze.json`
and its original [manual plan release](replay-calibration-effects.md#recording-authorization),
foreground release and native admission.
Its unmodelled source/two-output/scratch/copy/trace/closure promises remain charged;
normal SafeToResume is not bypassed or fabricated. C00 supplies no benchmark Saved
sample and cannot refit the frozen union. No C00 operation ran in offline checks.

`--replay-coverage-retained-plan` previews one future fixed final-minute pair;
`--replay-coverage-retained-pair <reviewed-plan> <sha256>` requires fresh disjoint
outputs, bound original ordered native selection, protected retained roots and
reviewed original-content/current-path mappings. It copies at most 200 MB/65
complete inputs through held readers, validates expected hashes, and runs the
ordinary packet/exact gates and two independent fresh decoders using the existing
sampler/native ledger/paired-owner paths. Seven total process roles, 600 seconds
whole, 130 seconds per export/60 per independent inspection, explicit retained/
physical commitments, 8,192 files/128 directories maximum and 60 GB free floor.
It makes no acquisition and no thirty-minute reexport. Exact-plan approval is
still required; this media operation is excluded from offline checks. Failures
retain evidence and admit no retry or alternate window.

`--replay-coverage-issue <accepted-confirmation-request> <sha256> <fresh-private-catalog>` creates a new receipt from the frozen union and validates both
genuine confirmations plus independent source/clock/endpoint acceptance, writes
only a fresh ignored private catalog and tests ordinary 1–30 resolution. It never
writes an account catalog or starts capture. Missing genuine evidence is a
rejection, not permission to synthesize confirmation fields.

## Existing focused routes

Choose the route below, read its complete effects and bounds, then preview its
supported `-Plan`/`--...-plan` entry before execution. An index entry or preview
does not authorize a live run. Preserve current recording holds, user state and
owned-process cleanup. New collection also follows
[evidence reuse and experiment admission](experiment-contract.md#before-new-recordings).

The detailed effects formerly on this page now live with the owning tests.
Generated-media, file-only, native and live routes have different effects even
when they share a launcher. Read the selected mode, including its engine/UI,
process, time and storage limits. Exact prospective plans remain authoritative
for their bound execution; historical plan numbers are not generic budgets.

For beta candidate qualification, use the [Windows + NVIDIA qualification
plan](beta-qualification-plan.md) with the focused routes below.

## Route index

| Area / entry point | Effects to distinguish | Procedure and detailed launch effects |
| --- | --- | --- |
| Portable CoreChecks | Managed rules and local fixtures; no device capture or GPU; selected routes can write reports/files | [Profile rules](profile-migration.md), [replay precision](replay-precision.md#launch-effects), [storage rules](replay-output-demand.md#launch-effects) |
| `migration.ps1` | Full suite opens UI, injects input, probes codecs and captures desktop/system audio; `-FocusOnly` is a separate paused UI route | [Application migration](migration.md) |
| `worker.ps1` | Synthetic mode uses NVENC and capture-excluded UI that can stop NVIDIA Replay; live modes capture pixels/audio | [Worker lifecycle and soak](worker.md) |
| `window-capture.ps1` | Default generated/headless NVENC versus real-window pixel capture | [Window capture](window-capture.md) |
| WorkerChecks `--window-retained-plan`, `--window-retained-checks`, `--window-retained-av-checks`, `--display-retained-checks` | Plan prints effects. Execution stages hash-bound samples and the pinned engine, may use NVENC and writes a private MP4. Separate decoder checks video and any AAC. No acquisition or calibration. | [Window from segment zero](window-capture.md#retained-replay-from-closed-samples) and [monitor from segment one](window-capture.md#retained-display-replay) |
| WorkerChecks `--window-privacy-plan` | Preview only. The listed checks use visible owned windows and a paused worker, with optional PNGs or bounded NVENC window video. Only `--window-av-checks` captures system audio. | [Window identity checks](window-capture.md#isolated-window-identity-checks) |
| WorkerChecks `--window-minimize-plan` | Preview only. Separate `--window-minimize-checks` may take focus and records one owned window with NVENC until minimize. No worker, no audio, screenshots or Save. | [Stop on minimize](window-capture.md#stop-on-minimize) |
| WorkerChecks `--window-measure-plan` | Preview only. Execution opens a visible owned window, plays quiet coded audio, records that window and default system audio, samples disk allocation and saves a private replay after loss. | [Selected-window measurements](window-capture.md#selected-window-measurements) |
| WorkerChecks `--window-storage-plan` and `--window-native-storage-plan` | Offline previews for the full-display 1080p fixture and centred 1600 × 900 client, including recipe, duration limits and storage commitments. No capture, audio, fixture or catalog changes. | [Selected-window storage preview](window-capture.md#selected-window-storage-preview) |
| `window-storage-owner.ps1` | `-Plan` verifies metadata only. An authorized `-Run` uses six topmost windows in sequence, repeated chirps before release, foreground handoffs, window-only video, default system audio, NVENC and twelve private exports. | [Window owner and bounds](window-capture.md#selected-window-storage-preview) |
| MigrationTests `--notice-measure-plan` | Preview only. Separate attended `--notice-measure-close` records the controlled window and default system audio, plays quiet tones, shows two cards and saves one replay. | [Selected-window measurements](window-capture.md#selected-window-measurements) |
| [Notification host build](../projects/F10Recorder.NoticeHost/build.ps1) | `-Plan` previews. Builds unsigned x64 images, runs only nonvisual checks with UIAccess off. No signing or installation. | [Host checks](../docs/architecture.md#build-and-packaging) |
| MigrationTests `--notice-fixture` | Offline plan and policy checks (including synthetic files under `artifacts/notice-offline` and cache-only Windows signature verification of the loaded runtime and unsigned test assembly), or an attended D3D11 source plus a passive notice, isolated passive presenter child, simulated loss with a manual click, or intentionally opened overlay. The presenter requests `0x11` capture exclusion, which can interrupt NVIDIA Instant Replay even without recording. No recorder. | [Notice fixture](frame-pacing.md#fullscreen-notice-fixture) |
| `frame-pacing.ps1` | Visible controlled source, desktop/system-audio acquisition, GPU encoding and temporary awake/timer requests | [Controlled pacing](frame-pacing.md) |
| `audio-clock.ps1` | Generated PCM/timestamp checks and declared engine work; live content-sync evidence is separate | [Audio clock](audio-clock.md) |
| Game benchmark / lineage | Actual game/controller, capture and sampling effects; expensive batches require prospective admission | [Benchmark](game-benchmark.md), [frame lineage](frame-lineage.md), [admission](experiment-contract.md) |
| `profile-migration.ps1` | Paused/held workers, hidden shortcut registration or offscreen controls by mode; no capture/GPU | [Profile migration](profile-migration.md#launch-effects) |
| Storage UI / problem notices | Offscreen controls versus explicitly owned visible passive notices | [Storage controls](storage-controls.md#launch-effects) |
| `engine-trust.ps1`, `settings-validation.ps1`, security checks | Isolated trust/repair, generated media or hidden shortcuts as declared; settings validation does not launch an engine | [Engine trust](engine-trust.md#launch-effects), [security](security.md#launch-effects) |
| Replay ownership / retirement | Tiny file/claim fixtures, controlled export outcomes and separately bounded nonmedia process-lifetime controls | [Replay ownership](replay-ownership.md#launch-effects) |
| Development storage | Generated files, NTFS hard links and alternate streams, controlled process exits, no devices or live media | [Artifact lifecycle](artifact-lifecycle.md) |
| Closed replay queue | Two private generated sources, worker pipe, attach-only process, real encoder and validation of five MP4s | [Closed worker checks](replay-ownership.md#closed-worker-checks) |
| Closed Only new footage | Private worker and generated sources, policy changes, injected failure, Pause and Resume, real encoder and validation of nine MP4s | [Closed worker checks](replay-ownership.md#closed-worker-checks) |
| Closed replay cancellation | Private worker and generated sources, queued and active cancellation, native rename races, real encoder and validation of nine surviving MP4s | [Closed worker checks](replay-ownership.md#closed-worker-checks) |
| `capture-status.ps1` | Controlled managed freshness/queue checks; no recorder, native window or encoder | [Capture status](capture-status.md#launch-effects) |
| Replay exact/staged export and desktop actions | Generated-media NVENC/decoder routes versus tiny nonmedia controls, retained-source diagnostics and explicit live qualification | [Replay precision](replay-precision.md#launch-effects) |
| Latency baseline, pilots and operation diagnostics | Retained/generated media and native file operations; explicitly live baseline/worker routes capture desktop/system audio | [Replay latency](replay-latency.md#launch-effects) |
| Acceptance batch, observer and UI attachment checks | Live ten-pair batch versus counter-only, generated GPU, managed-only and paused UI controls | [Acceptance accounting and effects](replay-acceptance-accounting.md#launch-effects), [batch context](replay-latency.md#candidate-and-acceptance-boundary) |
| WorkerChecks `--playback-dual-collector-plan`, `--playback-dual-collector-checks`, `--playback-dual-review`, `--playback-dual-assemble` | Preview prints limits. Generated checks use pinned CPU media tools. Review writes a report. Assembly writes and reads back a private v3 or hybrid v4 receipt. No devices, capture, activation or account catalog. | [Separate audio collector](replay-output-demand.md#separate-audio-collector) |
| Capacity, catalog, storage observation and admission | Tiny native/managed fixtures and paused workers versus explicitly live capture-stop qualification | [Output demand and effects](replay-output-demand.md#launch-effects), [storage policy](../docs/storage-admission.md) |
| Calibration and continuation | Exact-plan capture/fixture/codec/process cohorts, retained-source routes and historical replacement charges | [Calibration effects and plan bounds](replay-calibration-effects.md) |
| Completed-history owner/fallback | Native file ownership/fallback checks without capture | [Completed history](replay-completed-history.md#launch-effects), [file comparison](replay-completed-history-file.md) |
| Owned-history qualification | Separately declared six-acquisition model and conditional four-save comparison | [Owned-history qualification](replay-owned-history-qualification.md) |
| Output metadata / manifest publication | Bounded dummy-file observations; manifest software route uses explicitly declared media children | [Output metadata](replay-output-metadata.md#launch-effects), [manifest](replay-manifest.md#launch-effects) |
| Pilot collector / storage / process | Inert preview versus explicit tiny-file observation or finite nonmedia children; exact reviewed host/helper identity required | [Collector](pilot-collector.md#launch-effects), [storage](pilot-storage.md#launch-effects), [process](pilot-process.md#launch-effects) |

## UI and capture preview

Preview the actual launch plan before building, creating output directories or
starting a process:

```powershell
./tests/window-capture.ps1 -Plan | ConvertTo-Json -Depth 5
./tests/window-capture.ps1 -Mode Window -Plan | ConvertTo-Json -Depth 5
./tests/worker.ps1 -Plan | ConvertTo-Json -Depth 5
./tests/worker.ps1 -LiveDesktop -Plan | ConvertTo-Json -Depth 5
```

| Route | Real UI/focus | Real pixels/audio | GPU encoding | Startup writes | NVIDIA Replay interaction |
| --- | --- | --- | --- | --- | --- |
| Window checks, default Synthetic | No | No | Yes | No | No excluded UI surfaces |
| Window checks, Window | Yes | Controlled application window and default output audio | Yes | No | Treat visible UI as a potential interaction |
| Worker checks, default Synthetic | Yes | No | Yes | Settings apply may write the existing value; preservation is checked | Excluded monitor-mode UI can stop Replay |
| Worker checks, LiveDesktop | Yes | Primary display and default output audio | Yes | Same preservation contract | Excluded monitor-mode UI can stop Replay |

Generated media does not make the worker UI suite headless. UI/live routes keep
their existing desktop ownership and task-specific authorization requirements;
the plan adds no confirmation prompt. Headless checks still use the GPU and
isolated worker shortcuts, so they are not a performance-neutral concurrent task.

`verification-launch.ps1` supplies both the command and its effect declaration.
The scripts preview and launch that same object. A contradictory command,
headless flag or effect declaration is rejected before `Start-Process`.
`verification-launch-checks.ps1` previews the real scripts and exercises these
negative cases without launching UI, GPU work or capture. Windows CI runs it.
This protects known dispatch behavior; it cannot infer every indirect effect
inside arbitrary native code. Review the mapping when changing a test entry point.

## Storage review regressions

Storage regressions are grouped under [output demand](replay-output-demand.md#launch-effects),
[Storage UI](storage-controls.md#launch-effects) and
[calibration plan bounds](replay-calibration-effects.md#launch-effects).
Each retains its specific effects and evidence applicability.

## Replay storage delivery checks

For #22, preview [the single video-only T01 diagnostic](replay-output-demand.md#single-video-only-t01-diagnostic).
Only its explicitly authorized run opens a full-screen pattern and records
the primary monitor. The plan and check modes leave capture disabled.
The [retained T01 review](replay-output-demand.md#reviewing-an-existing-t01-pair)
reads the earlier trial and exercises T02 admission in separate scratch
without opening the recorder or activating a model.
The [five-case continuation](replay-output-demand.md#continuing-after-a-verified-t01)
has separate offline plan, preparation and check modes. Only the explicitly
authorized run records the primary desktop. It retains ten new outputs and
stops on the first failure. No account activation.

Manual T01 requires one focused click and manual continuation requires five.
Both silent routes support [click-free calibration](replay-output-demand.md#click-free-silent-calibration).
In that mode, pointer motion and scrolling are allowed. A click, including
a wheel press, interrupts the test. The optional `--playback-input-check`
observes foreground and input activity for five seconds without opening a
pattern or recording.

The [capture-disabled admission check](replay-output-demand.md#admission-with-a-completed-video-only-measurement)
reads the account's video-only lookup and retained H03 segments. It exercises
the storage guard with a private catalog copy. No worker or media process starts.
The [offline named route](replay-output-demand.md#offline-named-playback-admission)
queries Windows render IDs, names and mix formats without initializing an
audio stream. It separates account lookup from controlled receipt checks
and from verification of an independently measured private receipt.
The [one-minute separate audio rehearsal](replay-output-demand.md#one-minute-separate-audio-rehearsal)
reads a stored endpoint identity and current display, host and capacity
metadata. Its controlled check runs five generated microphone signals in
memory with private virtual inputs, skips H02 for signal generation and
separately simulates six pairs with private storage guards. Its media check
writes generated T01 PCM, a synthetic MP4 and an offline source report
using three pinned CPU tool processes. No playback, stream initialization,
desktop recording, microphone access, live command or account activation.
The [attended separate audio controller](replay-output-demand.md#attended-separate-audio-calibration)
uses saved IDs, five generated inputs, a simulated H02 and offscreen prompts
during preparation and checking. Only its separately authorized live run
records the primary display and selected playback, plays stereo tones and
requires six focused clicks. Only the fourth case (H02) opens the selected
microphone and requires an external 997 Hz source.
Escape stops the batch. No retry or account activation.
The [one-minute named stereo procedure](replay-output-demand.md#one-minute-named-stereo-calibration)
has a separate live command. Only that run starts six full-screen tests with
focused clicks, plays a repeating chirp through the selected endpoint and
records the primary display and all playback on that endpoint. No microphone,
default-device change or catalog activation. Stop on the first failure.
The [offline switching check](replay-output-demand.md#offline-playback-switching-with-two-measured-receipts)
loads private copies of both receipts. It reads endpoint metadata and startup
state and uses a closed-source worker, temporary Ctrl+Alt+Shift+F4–F6
shortcuts and a private control pipe. No capture, playback, media child,
account activation or startup write.

The [named prelaunch variant](replay-output-demand.md#named-worker-prelaunch)
prepares a private audio pipe and the real session arguments, then throws
before the producer or loopback starts. It also exercises reservation and
release in a separate private coordinator with no producer.

The same preview and limits apply to `--playback-switch-recovery-preflight`.
It also checks an independent passive status request and the selected mix.
It reads device and display metadata and startup state, uses the isolated
worker, temporary shortcuts and private storage, and opens no visible
window. It takes no screen samples and plays no sounds.

The [single-device recovery preflight](replay-output-demand.md#recovery-with-one-selected-playback-device)
uses `--playback-switch-recovery-only-preflight` under the same veto and
limits with one named receipt. Preview `--playback-switch-plan` first.
The separate `--playback-switch-recovery-controls` uses synthetic metadata
and private files only, up to 5 MB. It opens no worker, window or device.

The [separate worker admission check](replay-output-demand.md#separate-worker-admission)
uses `--playback-switch-separate-preflight` after `--playback-switch-plan`.
It reads endpoint format, display, engine and startup metadata and uses a
private worker pipe, hidden message window and closed input. No hotkeys,
audio streams, capture, Save or account changes. Allow 25 MB and 90 seconds
plus shutdown.

The [worker layout check](replay-output-demand.md#worker-saves-across-an-audio-layout-change)
uses `--playback-switch-layout-check` after the same preview. Allow 80 MB
and 90 seconds plus shutdown for two closed worker Saves. Apply can register
temporary Ctrl+Alt+Shift+F4–F6. Allow another 32 MiB per independent score
with local ffmpeg and ffprobe. No acquisition, playback or activation.

The [coded playback analysis](audio-clock.md#offline-coded-playback-analysis)
uses Python and local, hash-checked FFmpeg tools. Preview with
`python -I -B tests/playback_isolation.py plan`. Allow a fresh 40 MB under
`artifacts/` above the 64.5 GB reserve. The rehearsal writes three generated
MP4s and a report. Analysis reads one specified artifact and writes a report.
No device, playback, worker or network access. Keep the report, input hashes,
generated controls and failures with the trial manifest.

For [two simulated playback endpoints](audio-clock.md#two-simulated-playback-endpoints),
preview WorkerChecks with `--playback-signals-plan`. Reserve 80 MB for a
fresh simulation folder and 40 MB separately for the Python `pair` check
above the same free-space floor. The first command reads retained ID and
format metadata, creates compressed generated PCM, marker cells and JSON,
and runs simulated observers. The second uses local FFmpeg tools and
writes two synthetic MP4s and a report. Retain the hashes and trial logs.
Neither command opens a device, launches the recorder or changes settings.

The [offline loopback recovery check](audio-clock.md#playback-device-selection)
uses `dotnet run --project projects/F10Recorder.LoopbackChecks -c Release -- <fresh-folder>`
on Windows. It runs playback and microphone adapter cases with generated
samples, including the return of each device at a different rate.
Only the test executable substitutes the
Windows device factory, permission provider, clock and capture waits.
Delayed setup and shutdown checks use real background threads and bounded
waits, including one deliberately blocked write through the disposal deadline.
Use the [shared LoopbackChecks budget](#virtual-microphone) in a fresh folder under `artifacts/`.
It opens no device, display, recorder session or media tool.

Preview [offline recovery](audio-clock.md#offline-recovery) with WorkerChecks
`--playback-recovery-plan`. Reserve 20 MB under a fresh artifact folder for
`--playback-recovery-check` (generated PCM and JSON). The optional
`tests/playback_recovery.py --check` needs a separate fresh folder under
`artifacts/`, 15 MB, and at least 72.5 GB free on the output volume after
that allowance. Keep the fixture, preview, commands, hashes, software MP4,
report and any partial evidence. The software decoder runs locally. Neither
command opens a device, launches a worker or installs a catalog.

The same preview covers `--playback-recovery-monitor-check <fresh-folder>`.
Allow 2 MB under `artifacts/` above the 72.5 GB reserve. Keep the incremental
`polls.jsonl` trace, including failed cases. The elapsed-time test generates
in-memory chirps on short-lived threads with simulated observations. It
opens no audio device, display, worker, catalog or media process.

The same preview covers the [offline operator sequence](audio-clock.md#offline-operator-sequence)
with `--playback-recovery-stimulus-check <fresh-folder> <one-digit-cards> <two-digit-cards>`.
Allow 3 MB under `artifacts/` above the 72.5 GB reserve. Keep the incremental
`sequence.jsonl`, logs and input hashes. The check reads retained status cards,
draws to memory and uses a private timer. It sends no input and starts no
window, audio device, recorder or media process. The monitor check also runs
the simulated focus, instruction and cue rejection cases.

The same preview covers `--playback-recovery-frame-check <fresh-folder>`.
It creates offscreen D3D11 WARP textures with generated images and uses
simulated presentation receipts. It never falls back to hardware. No
window, presentation, capture, audio or worker. Allow 1 MB above the
72.5 GB reserve for `frames.json` and logs. Keep failure evidence.

For the [recovery inputs](audio-clock.md#recovery-inputs-and-closed-media)
preview `--playback-recovery-plan` and the Python segment plan. Reserve
25 MB per synthetic preparation or input check and 1 MB per retained
inventory above the 72.5 GB reserve. The Python commands use local
FFmpeg and ffprobe for file-only processing. WorkerChecks uses retained
renderings and simulated status messages. The retained inventory command
reads an existing closed session without changing it. Keep the inputs,
segment manifest, hashes, reports and partial results. None of these
offline commands starts a recorder, samples the screen or opens a device.

Preview the separate [audio-only startup probe](audio-clock.md#audio-only-startup-probe)
with `--playback-audio-probe-plan`. The `--playback-audio-probe-check` simulation
opens no devices. The [startup check](audio-clock.md#stabilization-before-the-first-cue)
uses `--playback-audio-probe-replay <fresh-folder> [<probe.json> <SHA256>]`.
It reads optional saved timing metadata and writes startup and scheduling
reports, including simulated failures. `deferred.json` covers pending
markers 17 and 21, the last return to black, late and mismatched readings,
and the Save cutoff. [Black frame comparisons](audio-clock.md#black-frames-before-cue-groups)
write `black-probes.json` using virtual time and generated packets only.
They check controller arguments and reject preflight receipts from the
other schedule in memory.
The same 3 MB limit applies. No
devices, media tools or worker session are opened.
The explicitly acknowledged live command plays brief tones
on both named outputs and observes both system mixes, including other apps,
for 3.2 seconds with a six-second deadline. It opens no microphone, desktop
capture, worker session or exporter and makes no volume or default changes.
Allow 3 MB per fresh folder for packet metadata, aggregate levels and logs.
Keep failures. A `stop.request` file in the folder requests shutdown.

Preview the separate display diagnostic with `--playback-switch-cover-plan`.
`--playback-switch-cover-controls <fresh-folder>` checks focus, stop
conditions and [display timing](audio-clock.md#single-save-controller)
without opening a window. It crosses automatic and prompted focus with
matching and missing DXGI statistics and simulates a paint after submission.
Virtual samples exercise fast refresh, polling after the last flush, startup
timeout and the separate timed marker limits. Allow 1 MB for the offline
controls, including `display-polls.json`. These checks distinguish a delayed
flush from repeated stale queries and cover a failed flush and trace overflow.
For timed markers and returns to black, the virtual clock also checks a
delayed statistics update at 96 ms, expiry at 100 ms and persistent stale
readings. Both display-only schedules run against a virtual clock here.
The same controls write `warmup.json` with a simulated startup sequence
and rejections for stale, invalid, interrupted or late presentations.

With the user present,
`--playback-switch-cover-check <fresh-folder>` briefly covers the primary
display in black and measures the first four markers. Allow 12 seconds
and 1 MB per check. Click the focus prompt if shown. Escape stops the
display check. For a separately authorized check of the first long idle
interval, `--playback-switch-cover-gap-check <fresh-folder>` follows the
same four markers, holds black from 2.6 to 29 seconds, then measures marker
21 and its return to black. Allow 40 seconds and 1 MB. The same focus and
stop controls apply.

The separate `--playback-switch-cover-warmup-check <fresh-folder>` briefly
shows four dark gray shades before black and the first four markers.
It uses the single take's marker schedule and single-query polling loop.
Allow 12 seconds and 1 MB. The same focus and stop controls apply.
Inspect `startup.Warmup` in `cover.json` for the setup submissions and
statistics, including partial results on failure. None of the display
checks starts audio, recording or a worker.

### Standalone idle comparison

Preview with `--playback-switch-cover-plan`. The offline
`--playback-switch-cover-controls <fresh-folder>` command also writes
`idle-controls.json` and simulated reports in `idle-original`, `idle-probes`
and `idle-incomplete` within the same 1 MB budget. No window opens.

The separately authorized display-only command is
`--playback-switch-cover-idle-check <fresh-folder> original|probes --display-once`.
Choose one schedule per invocation. Each uses a fresh primary cover, four
dark setup frames, five flashes and their clears. The first flash targets
5.5 seconds after confirmed black. Both [schedules](audio-clock.md#standalone-idle-comparison)
include 26.4 seconds of black before the fifth flash. Only `probes` adds
two black redraws. Allow 45 seconds and 1 MB per schedule. Click if
prompted within eight seconds. Escape, loss of focus after admission or
`stop.request` stops the check. Keep `cover.json`, `dxgi-present.csv`
and `display-polls.json`, including partial results. No event session,
audio, worker, recording, Save, automatic second schedule or retry.

### Display event comparison

The cover controls also exercise the event reader with simulated input.
They never open an event session. Preview with `--playback-switch-cover-plan`.
The separate `--playback-switch-cover-event-check <fresh-folder> <pinned-PresentMon> --observe-display-once`
requires authorization for both the warm-up display check and a real-time
Windows graphics event trace. It starts the pinned PresentMon 2.6.0 x64
without elevation in a unique 16-second session. Providers may observe
system-wide events. Output is filtered to the helper process and piped
in memory. No raw ETL, audio, worker, recording, Save or retry. Allow
2 MB and 23 seconds total, including the 12-second display budget. Escape
or `stop.request` stops the display. The timed observer can finish after
the cover closes. On timeout only the child is terminated. Check the
named session for residual tracing before any further trial if shutdown
fails. Keep [the comparison](audio-clock.md#display-event-comparison)
even on failure.

### Single Save controller

The [single Save controller](audio-clock.md#single-save-controller) preview
is `--playback-switch-controller-plan`. Its two offline modes read endpoint,
display and startup metadata and use a hidden isolated worker, temporary
Ctrl+Alt+Shift+F4–F6 and a private pipe. Allow 600 MB for the closed Save,
25 MB for preflight, 40 MB for Python analysis, 90 seconds per worker check
plus 30 seconds for shutdown. Closed input may use the offline exporter
and decoder. Preflight vetoes launch. Neither mode opens the display
cover, plays sound or captures media.

The [black frame diagnostic](audio-clock.md#black-frames-before-cue-groups)
uses `--playback-switch-black-probe-preflight` with the same launch veto.
Its separately authorized `--playback-switch-black-probe-take` adds three
black redraws 500 ms before the cue groups. Both commands have the same
effects and limits as their ordinary counterparts. Each schedule requires
its own matching preflight.

The separately authorized single take first runs the same four dark
setup frames and black confirmation as the warm-up check above. Failure
stops the take before worker launch and consumes the preflight. On
success the worker captures the primary desktop and the chosen output.
The controller plays short codes on both named endpoints and checks both
system-audio mixes in memory, including unrelated application sound.
No microphone, volume writes, default change or account installation.
Use a private output and 8 GB on the measured volume above the 64.5 GB
reserve, with 150 GB free on the system volume. Keep the worker log,
private cache, final output, observations, manifests and any partial
evidence. The budget is checked during the run. Allow 90 seconds to the
request, 60 seconds to the outcome and 30 seconds for shutdown. Escape
or `stop.request` in the active directory requests a stop. A preflight
is consumed once, including on failure. Never retry automatically.

Use [output demand](replay-output-demand.md#launch-effects) for contention,
preflight, observations and publication; [replay precision](replay-precision.md#launch-effects)
for staging; and [ownership](replay-ownership.md#launch-effects) for producer recovery,
decode leases and retirement. Historical 500 ms contracts remain explicitly
scoped; they do not qualify the [2,000 ms candidate](../docs/storage-admission.md).
