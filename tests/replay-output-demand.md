# Supplied replay output demand checks

## Storage rebuild and export checks

On Windows, preview `./tests/storage-rebuild-checks.ps1 -Plan` and run the
same script without the switch. It builds seven isolated Release candidates
using private synthetic metadata on NTFS. The consumer changes the Git
revision, an actual notice title, the paused state heading in Core and
the passive window flags in Windows. It exercises mixed, silent and separate
playback, direct measurements, window admission and Resume. For both
1920 × 1080 and Native 1600 × 900 the consumer must keep the original
window receipt, project the scope and headroom together, and refuse a
different endpoint, canvas or replacement file with the same model.
The replacement check changes only a private copy. The remaining
builds change a storage guard, the free-space floor, add an unknown class
inside a presentation file, redirect a storage calculation through a C#
extension block and introduce a direct dependency on presentation.
The test also tries an altered producer and consumer, substituted historical
images and digests, changed contracts, engine and policy, missing proof,
missing package files before and after a rebuild, another host, an
incompatible volume and allocation unit, and insufficient space. It uses
no media or account activation. Keep the trial and scratch directories,
the manifest with the verdict and the sibling inventory for review.
See the [runtime contract](../docs/storage-admission.md#reuse-after-rebuilding-the-recorder).

### Comparing a retained one-minute pair

`dotnet $checks --storage-revalidate-export-plan` is an inert preview.
Run `--storage-revalidate-export-check <plan> <sha256>` to verify the plan,
metadata, applicable host, volume, engine and space before opening the TS
objects or starting any export. The separate
`--storage-revalidate-export <plan> <sha256>` operation
requires a reviewed, hash-bound [ExportReview](../projects/F10Recorder.WorkerChecks/ReplayCoverageRetained.cs)
plan. It exercises only the original one-minute 1920×1080 mixed reference
case, one training or held-out label at a time. Use the original label and
both uppercase MP4 hashes. In `Pair`, bind the original v9 measurement bytes
or the complete mixed playback envelope, including its stream inventories,
as `FreezePath` and `FreezeSha256`, the complete ordered selection JSONL,
native input objects, hashes and independent mapping review. Use the existing
retained v9 resource limits with `FreshCandidateAdmission` set to
`storage-export-review-v1`, a single matching label, fresh private root,
explicit UTC expiry,
history budget, at least 60 decimal GB free reserve and all workspace reserves.
Never use a coverage confirmation as the measurement.

Set `MappingReviewPath` to an independent Markdown or JSON review. Its
SHA-256 must match `Pair.MappingReviewHash` and differ from the other
documents. In `Pair.Resources.Files`, pin exactly eight canonical absolute
paths and their uppercase SHA-256 digests. Include the running host, WorkerChecks,
Windows and Core assemblies, the approved FFmpeg executable, the original
receipt, selection and review. Keep TS paths in the input map and selected
input list. Preflight rejects extra or substituted file pins, aliases and
TS hashes. Use ordinary local files with one link each. The check pins the
objects and their parents and bounds their size before hashing. The limits
are 128 KiB for the plan, receipt and review, 2 MiB for the selection,
16 MiB per runtime or library and 256 MiB for the engine.

The diagnostic can read the original v6 policy with v2 exact re-encoding
or the current policy with its current exact recipe. Runtime admission and
coverage issuance continue to require their own authorized formats. The
diagnostic always runs the current exporter. A hash mismatch on either MP4
ends the comparison, including changes to timing tables alone.

Follow [trial admission](experiment-contract.md) and [disk preflight](artifact-lifecycle.md)
before running. Stop on any mismatch. The report binds the plan, original
receipt, running exporter, selection, storage trace, both output hashes
and observed allocation. Preserve all failures. Review the report and raw
evidence independently. A passing pair verifies only that selection. It
cannot refit a model, authorize a new consumer, replace live growth or
shutdown evidence, or qualify another profile. No receipt is issued.

## Supplied demand

This is a partial implementation of issue #13 criterion 2. Ordinary capture
sessions now read the account-private reference calibration catalog. No qualified
empirical model is shipped: missing, stale, malformed or inapplicable evidence
remains **Unmeasured**, with a bounded reason in worker status and Storage.
Production admission rejects unmeasured output; collectors without the account ledger retain necessary-only measurement routes. A
numeric output estimate is scoped to its actual closed replay selection, engine/
assemblies, source/audio/environment, destination volume and allocation unit.
It does not establish complete storage sufficiency or release acceptance.

The internal IReplaySessionSource seam can supply ReplayOutputDemand bound to a
ReplayOutputSelection: closed input identities/lengths/boundaries, source/profile,
original destination, cutoff and exporter identity. Numeric evidence also names
its kind/revision, actual volume/unit, total peak output/finalization allocation
and whether it covers the unfinished tail. It includes all coexisting output
and finalization allocation on that volume; it is not another full MP4 for
faststart or rename. A real provider must qualify scratch and filesystem
applicability, including dimensions/audio/configuration and exporter identity.
Neither native identity/EOF alone nor an enum value authenticates calibration.

ReplayCache checks supplied evidence before acceptance, after tail closure and
against the actual copied/linked snapshot before Export. A late extension must
fit before corresponding writes; failure retains original request semantics.
Reference unfinished-tail admission reserves the entire calibrated input-domain snapshot and output envelope, then rebinds closed inputs before copying/export. See [producer commitments](../docs/storage-admission.md).
Finite claims cannot later become unmeasured or change revision/exporter/volume.
Actual allocation observations precede fresh caller-free sampling. Remaining
copy/concat and output growth combine when their actual volumes match; spare
space on another volume cannot cover a shortage. Materialized allocation is
already reflected in caller-free and is not deducted twice.

Qualified claims are checked through Maintain and every 200 ms through the actual export adapter, even after acquisition stops. Lost freshness, capacity or qualification rejects before publication.
Polling and estimates do not enforce a kernel quota or arbitrary future writes.
An observed peak above its estimate invalidates the save before publication,
retaining partial output and snapshot. This detects a measured overrun; it does
not establish that a disk floor could never have been crossed before observation.

Numeric providers must report OutputProducerStopped from owned process evidence,
including exceptions. Unknown absence retains files/claims and blocks another
save, even during retirement. Explicitly confirmed later absence permits a new
request; retained files remain real allocated storage. Once export/finalization
has ended, rename creates no second payload. Successful publication stays Saved
when diagnostics or ordinary cleanup fail. The shared authority below persists
finite obligations across workers; reconciling abandoned owners and complete
crash recovery remain separate requirements.

## Nonmedia verification

Build WorkerChecks with the pinned SDK, locked audited restore and a dedicated
artifact path, using the existing package cache. Then run its exact built DLL:

```powershell
& $sdk <build>/F10Recorder.WorkerChecks.dll --replay-ownership <fresh-output>
& $sdk <build>/F10Recorder.WorkerChecks.dll --replay-output-validation <fresh-output>
```

The ownership route includes supplied-demand, loaded-model, shared-authority,
producer-absence and publication/release cases alongside earlier ownership checks.
The separate validation route has independently designed cases, with explicit
attribution in its report. Both use tiny real
files, controlled extent/capacity observations and synchronous file exporters.
They start no recorder/worker/engine/probe, GPU, native windows, shortcuts,
capture/audio, startup writes or installed-recorder changes. Malformed variants
of the new route reject before general WorkerChecks initialization. Retain
each fresh output, failed attempt and source/binary identity.

Future qualification must connect real source/profile evidence and conservative
calibration to this same exporter path. Queued/manual/recovery joins, complete
cross-profile acquisition accounting, actual mixed-volume/filesystem/quota/
exhaustion tests and ordinary low-space/Resume acceptance remain required work.
Criterion 2 and all release gates remain incomplete.

## Volatile segment manifests

Inventory reads `segments.csv` and `segments.csv.tmp` allocation, EOF and file ID
from Windows directory metadata without opening those leaves. A retained entry
still contributes its observed allocation if the producer renames it during the
scan. Only the exact manifest names use this route; ordinary growing media keeps
direct handle observations. Metadata can lag a writer, and a directory scan is
not an atomic whole-volume snapshot or a physical peak bound. The calibration
controller retains its growth/closure reserves, bounded traversal and polling
gap rejection. Unknown metadata and all nonterminal enumeration errors fail.

`--replay-storage-races <fresh-output>` is an early nonmedia WorkerChecks route.
It uses tiny files to replace a temporary manifest after metadata observation,
requires its allocation to remain charged, and includes native replacement
controls with a target reader, source reader, directory handle and no reader.
The target-reader cases deliberately demonstrate the rejected observation shape.
No engine, pixels/audio, window, GPU, profile or startup action occurs.

## Calibration sampler timing

`--replay-calibration-timing-checks <fresh-output>` checks the actual sampler's
wait and gap functions with supplied monotonic timing, including the observed
418ms scan. The wait uses only the remainder of100ms since the current scan
started; a long scan has no added100ms sleep or accumulated catch-up schedule.
High-resolution start/finish/stop coverage rejects any observed gap over500ms,
including fractional milliseconds and the final observation before shutdown.
The sampler stops and checks coverage before writing a successful batch result.

`--replay-calibration-sampler-check <fresh-output> <retained-root1> <retained-root2>`
runs20 real native inventory observations through the same sampler, retaining
4096file/48directory bounds,21GB cap,19.5GB stop,60GB caller-free floor and
1.256GB closure/poll reserve. It reads both retained failed attempts and writes
only its fresh trace/report root. It starts no child, engine, window, capture,
playback, GPU or recorder profile. Timing controls do not establish live load
coverage; the exact reviewed media run must retain the same gap rejection.

## Observation cost and evidence retention

Inventory queries an anchored directory's actual volume/allocation unit once,
then opens each ordinary leaf for metadata only. Every leaf still receives a
fresh native EOF/allocation observation and actual-volume/identity comparison
with the enumerated entry. A stale or retargeted entry fails; no closed-file
extent cache, data read or per-file free-space query is needed. Volatile manifest
names retain their directory-metadata path. Fresh caller-available capacity is
still queried separately after allocation observations.

Sampler traces separate lock wait, inventory, leaf total/count/maximum and total
coverage. `--replay-calibration-pause-check <fresh-root> <retained1> <retained2>
<retained3>` constructs exactly4096paths including the retained domain and its
trace, uses a bounded32MiB dummy writer and20 real sampler observations, and
retains any >500ms rejection. It starts no engine/media/UI/audio/GPU child.

The fresh calibration keeps all historical failed roots unchanged. After a new
source's producers/inspections have exited successfully, full new snapshot bytes
and original path/native identity/EOF/allocation/hash/mtime provenance are copied
to a bounded PAX TAR. Full readback and original equivalence precede retirement
of only those new duplicate loose entries. Archive copies remain real allocated
bytes and are admitted/charged with sources, outputs and any fallback copies;
retiring hard-link names does not credit their source payload a second time.

Heavy archive verification stays outside the sampler gate. Read-only leases pin
verified bytes; membership/native identity is rechecked inside the gate. Only
known members are retired and directory removal is nonrecursive, preserving any
unexpected addition. On failure original files and partial/full archives remain.
`--replay-calibration-archive-checks <fresh-root>` supplies tiny roundtrip, budget,
tamper, changed-original and owned-path controls. Archives preserve evidence;
they do not alter the exported video or establish calibration acceptance.

## Click-free silent calibration

For assigned, supervised video-only T01 and continuation runs, prefer
`--start-when-focused`. Append it as the last argument to **both** the
prepare and run commands below. Keep the recording acknowledgement on run.
Preview and check commands stay unchanged. Review the resulting plan hash
and effects. A mismatched run refuses before spending the trial directory.
Omit the option from both commands for the original click workflow.
Each continuation has its own choice for all five cases.

Before committing a trial, WorkerChecks `--playback-input-check` can test
readiness on the local Windows desktop. It runs the five-second observation
and shuts down without showing a pattern, launching a child or recording.
This cannot establish that Windows will give the pattern foreground.

- Before each pattern the controller requires five seconds of stable
  foreground without keyboard or mouse button activity. Its temporary
  Windows Raw Input listener classifies mouse flags and keyboard headers.
  It stores no keys or coordinates. Pointer movement and scrolling
  are allowed before launch and during capture while focus stays valid.
  Pressing the wheel counts as a middle click.
- The pattern must come to the front naturally and remain visible, owned
  and focused for five seconds. The controller and pattern then verify
  the handoff and clear the instructions before recording. No operator
  click, simulated input, forced focus or repeated attempts to gain focus.
- Leave the pattern in front. Escape or the documented stop file cancels.
  A click, keystroke, unavailable observer or loss of focus ends
  the attempt. Preserve the failure and check the reported input category,
  window ownership and foreground before planning any further work.
  Never retry automatically. Keep other automation off the desktop.
- Keep the [experiment limits](experiment-contract.md), recording scope,
  review and existing holds. Audio, microphone and physical interaction
  procedures retain their own handoffs.

## Single video-only T01 diagnostic

Use WorkerChecks `--playback-t01-plan` first. The diagnostic exercises the
recorder's capture and paired export path once. It cannot fit a model,
activate a catalog entry, qualify a release or launch T02.

1. Prepare and validate the [capture-disabled schedule](#capture-disabled-playback-acquisition-plan).
   Use `--playback-t01-prepare <plan.json> <SHA256>` to write the separate
   `t01.json` beside it. Both hashes are uppercase SHA-256. Changes to
   the helper, engine, host, volume or schedule invalidate the binding.
2. Use `--playback-t01-check <t01.json> <SHA256> <fresh-folder>` under
   private artifacts. This checks creator identity, controller bounds,
   argument normalization, the native sampler and stop controls. It renders
   the waiting screen to a private 1920×1080 PNG offline and checks that
   a focused click clears the manual instructions before release. Allow
   50 MB. Neither preparation nor checking launches a child or captures media.
3. After verifying the exact desktop test under the [recording policy](../docs/agents/issue-tracker.md#recording-permission), use
   `--playback-t01-run <t01.json> <SHA256> --record-primary-video-once`.
   The silent, topmost 1920×1080 test keeps the display awake. Unless using
   [automatic start](#click-free-silent-calibration), click anywhere
   on the F10 replay test screen within three minutes. The instructions
   clear before capture. Leave the pattern in front until it closes. The primary desktop can
   include notifications and the cursor. No system audio is opened.
   Escape requests shutdown while the pattern is visible. An operator can
   also create `stop.request` inside the new sibling `diagnostic-t01/`.
   Keep failed evidence and never retry automatically.

The handoff and acquisition each allow 180 s. The fixture expires at 375 s.
Capture continues through the primary save. The controller checks producer
exit and closes the fixture before exporting the exact fallback from the
same protected selection. Training disables early boundary preparation.
Both outputs retain their original publication leases through inventory and
decode. Each export allows 130 s and each inspection allows 80 s. The
controller allows 900 s overall, including 200 s offline and 12 processes
including itself. Shutdown and evidence preservation take priority on failure.

Use the fresh diagnostic root for buffer, scratch and evidence. Stop at
5 GB and allow 6 GB including closure. Preserve 64.5 GB on the output drive
and 150 GB on the system drive, using the higher reserve when shared.
Admission also revalidates the full schedule's initial free-space checks.
Retain logs, hashes, summaries, exports and surviving source material for
review. The six-pair `acquisition/` directory remains unused.

## Reviewing an existing T01 pair

Preview `WorkerChecks --playback-t01-reuse-plan`. Run
`--playback-t01-reuse-check <t01.json> <trial-manifest> <manifest-SHA256> <fresh-folder>`
with the **original** contract and an independently reviewed uppercase SHA-256
of its successful trial manifest. The bounded JSON reader accepts manifests
up to 512 KiB. Keep the original plans, process receipts, trace, source
objects and both inspected files in place. Allow 6 GB of diagnostic input
and 10 MB in separate private scratch under `artifacts/`. The command reads
display and volume metadata and verifies the managed executables. It starts
no media children, opens no window and leaves the original files untouched.

The review binds the original and reviewing helpers separately. The Windows
and Core assembly hashes, encoder, probe, profile, host, volume, capture
arguments, fixture and full schedule must still match. The sequence accepts
the inspected packet and exact receipts once through its usual pair checks.
The review creates an empty T02 directory **only in scratch** to exercise
admission with the prior time, bytes, file counts and processes charged.
The original publication and decode evidence stays authoritative.

The resulting `review.json` is an eligibility report. A live continuation
must reverify the original manifest and current bindings, account for the
new controller and preflight, supervise retained storage and preserve both
admission and observation histories. Carry forward the original maximum
gaps and add elapsed and offline usage once. Keep the full order T01, T02,
T03, H02, H01, H03. Freeze only after T03. The report grants no capture,
training model or ordinary storage admission. Controlled acquisition checks
exercise the resumed sequence through final receipt validation separately
from genuine recordings.

## Continuing after a verified T01

Use the same measured Core, Windows and media binaries. The new WorkerChecks
helper may differ from the original T01 helper. Keep both identities and the
original trial manifest with its independently reviewed SHA-256. Use absolute
paths and uppercase digests. All three offline modes leave capture disabled.

1. Preview effects and limits with `--playback-continuation-plan`.
2. Run `--playback-continuation-prepare <t01.json> <trial-manifest> <manifest-sha256> <fresh-folder>`.
   This pins and verifies the retained pair and its plans and writes a private
   `continuation.json` under `artifacts/`. Review its digest, history, target,
   host, helper, exporter, display, profile and [limits](#prospective-limits-for-a-single-video-only-cell).
3. Run `--playback-continuation-check <continuation.json> <sha256> <fresh-scratch>`
   outside both plan directories. Allow 25 MB in scratch and up to 6 GB of
   retained input. The check admits the real pair through T02 scheduling
   with the real sampler. A separate controlled host uses six synthetic pairs
   to check the remaining sequence, private training freeze, storage guards,
   process accounting and final loader. Simulated admissions start no tools.
   The reserved `continuation/` directory must remain absent.

After verifying primary monitor scope under the [recording policy](../docs/agents/issue-tracker.md#recording-permission), use
`--playback-continuation-run <continuation.json> <sha256> --record-five-primary-video-cases`.
It verifies both plans and the retained inputs again, charges the original
time, storage and child counts once, and creates the reserved directory
exclusively. A spent root, changed binding or failed case ends the attempt.
There is no retry or automatic resume.

Unless using [automatic start](#click-free-silent-calibration), click the
silent, full-screen pattern once per case within 180 seconds.
Keep it in front until it closes. Notifications and other visible desktop
content can appear in the recording. Escape in the pattern or a
`continuation/stop.request` file requests shutdown. T02 and T03 finish
training. H02, H01 and H03 use the private frozen model and must exercise
staged boundary encoding. The video-only H01 press targets a half-second
offset to keep the first segment partial. Each case produces one packet
save and one exact fallback from the same protected minute, two independent
inventories and two full decodes. Reserve up to 60 offline seconds per case
for indexing and another 60 for finalization within the overall limits.

Keep the original T01 evidence, five case manifests, sources, outputs,
process logs, admission and storage traces and any partial or failed runs.
Only a successful terminal report with private readback counts as a
completed measurement. The launcher never installs the resulting receipt
in the account catalog or qualifies the ordinary recorder.

## Capture-disabled playback acquisition plan

The first #22 plan covers **one minute, primary 1920×1080 at 60 fps, H.264
NVENC at 20 Mbps, system audio off**. This isolates the previously missing
video-only storage measurement. The stereo collector and ordinary worker
remain separate. No plan in this section launches desktop acquisition.

Run these WorkerChecks modes in order, using fresh private directories below
`artifacts/` and the SDK pinned by the repository.

1. `--playback-acquisition-plan` prints the effects and ceilings without
   checking the host or starting a child.
2. `--playback-acquisition-checks <fresh-folder>` exercises the schedule
   with controlled metadata and 60 small placeholder files per acquisition.
   It also checks the exact delayed timing message and rejects extra or
   malformed lines. The pinned window-stop queue build requires one such
   line for the one-minute video-only primary display recipe, after the
   diagnostic reader drains and the capture producer exits normally.
   The standard build rejects this message. The tests use simulated
   closure evidence and cannot qualify an actual capture.
   The existing literal receipt fixture needs 4096-byte NTFS allocation units.
   Real private guards, claims, file reads and capacity checks apply.
   The supplied child counts, input identities and output records are simulated.
3. `--playback-acquisition-prepare <fresh-folder> <approved-engine-root>`
   verifies the managed executables and records the actual helper, exporter,
   host, primary output, volume, recipe and budgets in `plan.json`.
4. `--playback-acquisition-validate <plan.json> <uppercase-sha256>` checks
   reviewed bytes and recomputes those facts. The reserved `acquisition/`
   directory must remain absent. A rebuild or changed host needs fresh review.
5. Optional `--playback-acquisition-rehearse <plan.json> <plan-sha256> <generated-mp4> <source-sha256> <fresh-folder>`
   takes the one-second T01 video-only fixture from the
   [collector check](#playback-evidence-collection). Use uppercase hashes.
   It repeats the encoded stream 60 times with the approved engine, holds the
   checked object through publication, inventories every track and checks all
   3,600 frame times plus three source markers. Allow three serial children,
   15 seconds for stream copy plus closure, 80 seconds for inspection and
   10 MB in a separate directory. Keep all evidence, including failures.

Planning and controlled checks use at most 4 MB of file contents each.
Allow extra NTFS allocation for placeholder files. Preparation and validation
read host and display metadata. No route opens a playback device, changes a
preference, installs a tool, activates a model or grants recording permission.

### Prospective limits for a single video-only cell

| Item | Bound |
|---|---|
| Independent acquisitions | T01, T02, T03, H02, H01, H03 in order |
| Paired outputs | One packet export and one exact fallback per acquisition |
| Controller and offline work | 7,440 s overall, including at most 2,040 s offline |
| Per case | 180 s foreground handoff, 180 s acquisition, 375 s fixture, 130 s per export |
| Per output | 80 s including a 10 s inventory, 50 s decode and closure allowance |
| Process budget | 73 total including the controller, 30 validation children including 12 probes |
| Storage | 18 GB stop, 19 GB ceiling, 49,152 files and 4,096 directories |
| Minimum free before entry | 83.5 GB on output, 152 GB on separate system volume, 169 GB if shared |

The limits cover all six cases, including any reused T01.
Keep 64.5 GB free on the output volume and 150 GB on the system volume.
The [ordinary admission rules](../docs/storage-admission.md#playback-specific-measurements)
still apply. The private training file is frozen after T03. Only the three
held-out directories can use it with the matching in-memory binding. It
cannot be deserialized into an ordinary admission. A missing, changed or
write-open freeze invalidates the estimate. A failed stage ends the sequence.

Before any recording, a separate reviewed launch route must enforce these
bounds using real process and sampling observations and the retained packet
and exact output handoffs. Keep the fixture silent and check the actual
capture context before launch. The rehearsal grants no live qualification.
Named-device routing needs separate evidence with distinguishable signals.

## Playback evidence collection

Preview the generated-media check with `WorkerChecks --playback-collector-plan`.
Run `WorkerChecks --playback-collector-checks <fresh-artifacts-root> <approved-engine-root>`
on Windows with the pinned managed FFmpeg and FFprobe already available.
The check generates three one-second, 1080p60 H.264 files containing synthetic
source markers. One has a stereo tone, one has no audio and one has a silent
stereo track. The check holds the original file across publication, rejects
a different file before launching a child, and tests both silent-track
rejections. It verifies all 60 frame timestamps and three source markers.
No live input, playback, hardware encoding, installation or activation occurs.

Allow 10 serial tool children, at most 15 seconds per child plus cleanup,
60 seconds of work and 50 MB under a fresh directory in `artifacts/`.
Keep 64.5 GB free on the output volume and 150 GB on a separate system volume.
Retain all generated files, receipts and failures. The generated examples
establish inspection behavior only.

For a future acquisition, pass the normally checked publication owner and
its expected identity to `CollectPlaybackOutput`. Both children borrow the
same immutable reader and pinned pathname. The unfiltered inventory must
match the profile before full decode. Keep each `.playback.json` sidecar,
arguments, raw streams, child exits and source evidence. Pass the inspection
to `QualificationSource` to bind the inventory to the original sample, final
object and decoder. This yields a `playback-output.json` for each variant.
Do not reopen previously released files to establish continuous ownership.

The offline assembler takes one reviewed `ReplayCalibrationRun.PlaybackEvidence`
JSON file, limited to 512 KiB. Include the playback key, display output, actual
context, host facts, T03 model, six `Packet` and six `Exact` output records
in T01/T02/T03/H02/H01/H03 order, maximum active gap in milliseconds,
observation hash and admission hash. Record the frozen model before H02.
Review the original sidecars, probe and decoder logs and the timing of the
freeze independently. A digest identifies the supplied bytes and cannot
establish their provenance or when the model was frozen.

`WorkerChecks --playback-assemble <evidence.json> <uppercase-sha256> <fresh-artifacts-root>`
checks the supplied data against host metadata and the current build,
recomputes the training model, checks the held-outs without refitting and
reads the new receipt back through the protected loader. It writes one
receipt and `assembly.json` in the fresh folder, under 256 KiB combined.
It opens no media and never modifies the account catalog. Existing live
plans exclude the additional probes. Review child, time and storage bounds
and verify the [recording policy](../docs/agents/issue-tracker.md#recording-permission) before acquisition.

### Separate audio collector

Preview with `WorkerChecks --playback-dual-collector-plan`. Run
`WorkerChecks --playback-dual-collector-checks <fresh-artifacts-root> <approved-engine-root>`
with the same pinned CPU tools and volume reserves as the mixed collector.
Allow 49 serial children for seventeen generated one-second 1080p60 clips,
15 seconds per child plus cleanup, 60 seconds total work, no new child
after 45 seconds. Budget 50 MB and stop by 40 MB. Keep the clips, arguments,
logs, rejection reasons and sidecars. No devices, capture, playback, worker,
account changes or activation.

The expected MP4 contains H.264, stereo 48 kHz AAC-LC system audio and
stereo 48 kHz AAC-LC microphone audio in that order. Both decoded sample
cursors must start at zero and advance without gaps to the same endpoint.
The logical duration permits less than one AAC frame of trailing padding.
The positive examples include an edit starting inside an AAC frame.
Negative cases swap or duplicate tracks, omit one, add a third, supply a
silent or mono microphone, drop or damage a packet, or delay the microphone.

The v3 reference measures 440, 660 and 997 Hz on **every channel** over
the same 0.1–0.9 seconds. For each frequency, retain the mean sine and
cosine projections. Twice the sum of their squares estimates marker power.
Divide by that channel's mean square to obtain the marker share.

- System audio must have 440 Hz on the left and 660 Hz on the right.
  Keep the −60 dBFS window floor and 98–102% share for each digital tone.
- Both microphone channels must contain a 997 Hz marker at or above
  −60 dBFS and within 10 dB of total channel power (10–102% share).
  This allows acoustic variation and small clock offsets. The floor
  applies to the marker itself so loud unrelated sound cannot qualify
  a faint marker. The finite window can yield slightly over 100%.
- For each unwanted marker, require power at least 20 dB below **both**
  its intended source and the destination's own marker, with an absolute
  ceiling of −50 dBFS. Use the quieter microphone marker as the source
  when checking 997 Hz in either system channel. Also check for a swap
  or bleed between the two system channels. Missing measurements fail.

The generated pure-tone cases still require 98–102% microphone share.
A 997.5 Hz tone with a harmonic exercises acoustic tolerance. Additional
negative cases cover one-sided leakage in each direction, unrelated
sound, a quiet marker and a trace of 997 Hz under a much louder tone.
These are calibration criteria. Full-stream statistics and timestamps
cover both tracks, while the marker test establishes separation only
in its measured window. It cannot distinguish acoustic pickup from
digital mixing. Ordinary replay can carry valid microphone silence.

Keep the `.separate.json` measurements with each original inspection.
Use the batch format above with a separate layout and named render endpoint.
`WorkerChecks --playback-dual-review <evidence.json> <uppercase-sha256> <fresh-artifacts-root>`
checks all twelve outputs, their inventories, paired acquisition identities,
the training freeze and held-outs. It reads at most 512 KiB of reviewed
metadata and writes only `review.json` (allow 16 KiB). Independently compare
the digests with retained originals before review. This command opens no
media or log paths from JSON and cannot establish provenance on its own.
It produces no storage receipt. The v1 assembler rejects this layout.

After review, use
`WorkerChecks --playback-dual-assemble <evidence.json> <uppercase-sha256> <fresh-artifacts-root>`
with the same independently verified batch hash. This rechecks the supplied
bytes, host and frozen model, then writes a separate v3 or hybrid v4 receipt and
`assembly.json` in a fresh private directory. Allow 512 KiB input and
256 KiB output including the 128 KiB receipt cap. The command verifies the
receipt through the production loader. It never writes to the account
catalog or opens a recording device. The simulated host used below cannot
qualify this computer. A generated clip cannot replace a measured batch.

### One-minute separate audio rehearsal

This procedure has **no live mode**. Use the same Windows and Core binaries
as the desktop build. Keep all identifiers, plan files and evidence in private
directories under `artifacts/`. Use fresh sibling directories for each step
and uppercase SHA-256 digests.

1. Preview `WorkerChecks --playback-dual-minute-plan`. Reserve 25 MB each
   for preparation and the controlled check. The printed batch limits
   describe the proposed six acquisitions. Plan validation requires their
   full storage headroom, including 83.5 GB free on the output drive and
   152 GB on a separate system drive (169 GB when shared).
2. Run `--playback-dual-minute-prepare <named.json> <inventory-sha256> <render-id-hash> <engine-root> <fresh-folder>`.
   A [private inventory](#offline-named-playback-admission) supplies only a
   previously eligible render ID and its recorded format. The helper
   rebuilds the two-track recipe, checks current primary display, host and
   volume metadata and verifies the pinned tools. The v2 offline plan
   `dual.json` binds a generated signal revision, seed, frame count and
   SHA-256 of mono 48 kHz float samples for T01, T02, T03, H01 and H03.
   The signal combines a continuous 997 Hz marker with a varying harmonic
   and deterministic noise. H02 has no generated source.
   It does not check the current presence of the headset or open a device.
3. Run `--playback-dual-minute-check <dual.json> <plan-sha256> <fresh-scratch>`.
   The helper recomputes the plan. It checks all five signals in memory
   through the microphone mixer and two-track transport, with a private
   disabled preference and a temporary virtual input for each case. Allow
   30 seconds for the signal checks. Inspect `signals/signals.json` and the
   per-case `dual-input.json` files. A separate clock control tests a gap,
   overlapping blocks and different packet sizes.
   Independently the helper simulates T01, T02, T03, H02, H01, H03 on
   a controlled host. Each pair uses sixty tiny placeholder segments,
   distinct packet and exact evidence, separate inventories and both audio
   proofs. Private NTFS guards, claims, the T03 freeze and v3 readback are
   real. Process admissions are simulated. The provisional model must fail
   outside its three held-out directories and with changed or write-open
   evidence. Verify rejection of the synthetic receipt on the actual host.
4. Run `--playback-dual-minute-media <dual.json> <plan-sha256> <ordered.mp4> <source-sha256> <fresh-scratch>`.
   Use the reviewed one-second ordered clip from the [separate collector](#separate-audio-collector).
   Only its video is repeated. The recorder's packet buffer and timestamped
   transport generate new 48 kHz stereo system and microphone streams from
   440/660 Hz and the variable T01 signal. The pinned CPU encoder writes one MP4.
   The inventory and independent decode check the ordered tracks, 3,600
   frames, source markers, sample timing and the reference tone window.
   The helper hashes the PCM transport under exclusive ownership and compares
   the protected input with that hash before encoding.
   Keep `generated-minute.json` with the plan. It binds the offline source,
   helper, plan, video input, PCM transport, final file and decoder proof.
   This report cannot be submitted as a measured playback batch.
   Allow 64 MB including private profile, generated PCM and MP4, three serial children,
   30 seconds for encoding and 80 seconds for inspection plus cleanup.

Leave `dual-acquisition/` absent. Keep the hashes, logs, manifests, private
readback, generated inputs and failures through review. No worker, audible
playback, desktop acquisition, microphone access or activation occurs.
The generated minute is independent of the simulated measurements.
It cannot establish acoustic isolation, NVENC storage growth or real device
availability. The attended controller requires a physical microphone for H02.
The named stereo live command and its no-microphone consent
do not apply to separate audio.

### Microphone tone meter

Use the meter to check the phone position and microphone response before
committing to a [six-source calibration](#attended-separate-audio-calibration).
It shares the calibration guard's 48 kHz, 38,400-frame calculation. A loud
signal can still contain too much energy outside 997 Hz.

1. Preview `WorkerChecks --playback-dual-meter-plan`. Reserve 8 MiB each
   for the offline check and any authorized measurement. Use the same
   Windows and Core binaries as the desktop build.
2. Run `--playback-dual-meter-check <input-id-hash> <fresh-folder>` under
   `artifacts/` with the full uppercase SHA-256 of the selected input ID.
   The helper uses generated samples, a simulated microphone and offscreen
   previews. Review `controls.json`, the previews, `meter-check.json` and
   its printed hash. The stored ID hash does not establish availability.
3. **Only after separate permission to open the microphone once**, run
   `--playback-dual-meter-run <meter-check.json> <check-sha256> --open-selected-microphone-once-for-20s`.
   This consumes the check and verifies the selected input. Play 997 Hz
   from a separate phone at a comfortable volume. Confirm the displayed
   device, then select Start within 30 seconds. Escape, Stop or closing
   the window cancels. No automatic retry.

Start sets a 20-second deadline including setup and shutdown. The input
thread polls shared-mode WASAPI and measures the microphone alone with
100 ms of delivery allowance. It targets 23 readings of 0.8 seconds each.
The first bar shows the 997 Hz marker level. The second shows its share
of microphone power and turns amber if 440 or 660 Hz interferes. Apply
the [v3 marker limits](#separate-audio-collector) using the microphone
as the only available reference. Only the paired decode can check the
actual system levels and leakage in both directions. Adjust placement
while amber. Hold still when both bars turn green.

The diagnostic reports readiness when the **last five** readings pass
and the input closes in time. This four-second indication helps position
the phone. Calibration still requires sustained input and both independent
export checks. Review `measurement/meter.json` for aggregate readings and
closure status. Retain the private disabled profile with device metadata,
binding, logs, reports and failures through review. No audio files,
desktop capture, PC playback, hotkeys or account changes.

### Attended separate audio calibration

Use this controller only for the one-minute 1080p60 separate layout. Each
source supplies a packet save and an exact fallback. Each MP4 carries
system playback first and the microphone second. The ordinary mixed
layout stays the default.

| Case | Microphone track | Phone |
| --- | --- | --- |
| T01, T02, T03 | Three generated inputs for training | Off |
| H02 (fourth) | Selected physical microphone, first check against the frozen model | Start 997 Hz before clicking and keep the phone steady until the pattern closes |
| H01, H03 | Two additional generated inputs against the same model | Off |

1. Preview `WorkerChecks --playback-dual-live-plan`. Use the desktop build's
   Windows and Core assemblies, the [private inventory](#offline-named-playback-admission)
   and a previously identified microphone. Use full uppercase SHA-256
   hashes of the device IDs. Keep all data in fresh private sibling
   directories under `artifacts/`. Allow 25 MB per offline step.
2. Run `--playback-dual-live-prepare <named.json> <inventory-sha256> <render-id-hash> <input-id-hash> <engine-root> <fresh-folder>`.
   Save the printed hash of `attended.json`. Preparation checks the host,
   display, storage and binaries. Saved IDs cannot establish current
   device availability.
3. Run `--playback-dual-live-check <attended.json> <plan-sha256> <fresh-scratch>`.
   Inspect both offscreen prompts, rejection cases, six simulated pairs,
   private readback and `controller-check.json`. Retain its printed hash.
   H02 uses a virtual endpoint in rehearsal. Neither step starts a device
   stream, playback or capture. Leave `attended-acquisition/` and
   `attended.spent` absent.
4. **Verify recording scope for six captures and obtain explicit H02 microphone
   and playback permission.** Prepare the independent checks before requesting
   participation. Coordinate the phone tone, foreground clicks and stop signal, then use
   `--playback-dual-live-run <attended.json> <plan-sha256> <controller-check.json> <check-sha256> --record-six-primary-playback-with-stereo-tones-and-microphone-only-H02`.
   The controller rechecks the plan, rehearsal and selected devices, then
   consumes the plan once. Hide private content and mute other apps.
   Each case records the primary screen and all playback on the selected
   endpoint. During H02 only, play 997 Hz from a separate phone near the
   unmuted microphone at a comfortable volume. Click the focused
   pattern once per case and keep it in front. The test plays 440 Hz on
   the left and 660 Hz on the right. Escape in the window or create
   `attended-acquisition/stop.request` to stop. No automatic retry.

The private microphone preference stays disabled on disk. A temporary
grant covers one case. The monitor checks 0.8-second windows using the
same [microphone marker and interference checks](#microphone-tone-meter).
It allows six seconds for startup and stops on a three-second packet
stall or sustained loss of the reference. The three extra seconds before
Save preserve the fractional trigger offsets. Both exports still require
independent track inventory, timing and signal checks.

Before recording, declare the artifact plan and verify the printed limits.
Allow 19 GB with an 18 GB stop, preserving 64.5 GB on the output volume
and 150 GB on the system volume. Entry requires 83.5 GB and 152 GB free
respectively, or 169 GB if shared. The batch allows 7,440 seconds overall
including up to 2,040 offline, 180 per handoff, 180 per acquisition,
375 per fixture, 130 per export and 80 per inspection. The 73 child
limit includes 30 validation children and 12 probes. Preserve the case
manifests, private profile, reports, media and failures through review.
The six pairs yield a private hybrid v4 readback without account activation.
The generator follows the acquisition clock through shutdown, including
the warmup and time spent saving. Its one-minute reference digest and
actual delivered sample digest have different purposes. Preserve both
with the final cursor, observed frame count and closure report. Both saves
must carry the same source, and coverage must reach the end of the cut.
Any missing or substituted source, lost microphone, or storage overrun
stops qualification. No source substitution or refitting is permitted.

### Separate worker admission

Preview with `--playback-switch-plan`. Run WorkerChecks against the measured
desktop assemblies using
`--playback-switch-separate-preflight <attended.json> <plan-SHA256> <separate-receipt-SHA256> <fresh-folder>`.
Use uppercase file hashes of the spent plan and its private hybrid v4 receipt.
Keep the named inventory and managed engine in place. Allow 25 MB under
`artifacts/` on the measured volume, 90 seconds plus shutdown.

The worker reads a private catalog through its keyed storage coordinator
and registers a closed source with five nonmedia placeholders. It checks
the applied and persisted layout. A separate coordinator exercises storage
admission, Resume and guard arm/release without a producer. Retain
`admission.json` and the private profile. Live launch, account activation
and an ordinary worker Save remain outside this check.

### Worker Saves across an audio layout change

Preview `--playback-switch-plan`. Run
`--playback-switch-layout-check <attended.json> <plan-SHA256> <separate-receipt-SHA256> <fresh-folder> <fixture-root>`
with the [same receipt](#separate-worker-admission) and the two
[generated audio histories](audio-clock.md) in `ts-separate` and `ts-mixed`.
Verify the fixture hashes first. Each folder supplies eleven one-second TS
chunks numbered from `000000.ts`, at most 8 MB total per folder.

The private worker must reject a change to mixed during a pending separate
Save, publish that request unchanged, then accept the change and retire
the old session before a second Save. Keep `layouts.json` and both MP4s.
Check their hashes against the trace. Independently run
`python -I -B tests/microphone_mix.py <file> <fresh-score> --replay <layout>`
for `separate` then `mixed`. Expect 600 pictures and 480,000 stereo frames
per track, including the scheduled silent intervals.

Separate startup uses the private measured receipt. Mixed admission uses a
controlled host. Both closed sources use a 12 MiB synthetic output allowance.
This tests session replacement and publication. Native capture change checks,
live output demand and account activation remain outside the test.

## Playback storage checks

Run `F10Recorder.WorkerChecks --playback-storage <fresh-root>` on a fixed
local NTFS volume with a 4096-byte allocation unit. Optionally append two
existing stream inventory JSON paths in stereo then video-only order to test
real probe reports against both expected layouts. See the
[measurement format](../docs/storage-admission.md#playback-specific-measurements).

This Windows check writes controlled receipts, a one-byte placeholder,
private reservation and hold state and a case report beneath the fresh root.
It exercises the production reader, capacity queries, admission, explicit
Resume, prelaunch replacement, monitoring and output demand. Each of the two
observer waits is capped at five seconds. No engine, device, capture, account catalog,
installation or startup changes are involved. Keep the tree for review.
Separate audio uses simulated 1-, 5- and 30-minute batches. Preserve the
private readbacks. The five-minute checks use a second catalog for mutations,
including an atomic replacement with valid bytes that change the file hash.
When the Windows system directory is on a different volume, use its capacity
metadata for a read-only destination mismatch check.
Verify a durable stop and withdrawal of the queued Save estimate.
The synthetic host, process and allocation records cannot qualify hardware.

### Admission with a completed video-only measurement

Use the measured Windows and Core assemblies. Preview the effects with
`--playback-admission-plan`. Run
`--playback-admission-check <completed-continuation> <receipt-sha256> <H03-manifest-sha256> <fresh-scratch>`
after a successful [continuation](#continuing-after-a-verified-t01).
Use the root containing `private-readback/` and `H03/`. Supply the reviewed
uppercase **file** digests for `private-readback/playback-1m-video-only-v1.json`
and `H03-manifest.json`. The receipt's internal hash identifies a different
serialization. Keep the original H03 inputs, native identities and paths.

Use a separate fresh directory under `artifacts/` on the measured volume.
Allow 10 MB in scratch and up to 200 MB of retained segment reads. The
check reads the primary display, host, volume and account video-only lookup.
It records the account admission result separately. A temporary copy of
the measurement then supplies the production catalog reader. All cache,
output, guard, reservation and hold state stays under scratch. No recorder,
media child, endpoint access, capture, account installation or startup change.

The check reconstructs the H03 press and closed selection and compares both
storage estimates. Binding the reviewed bytes to the playback key gives the
runtime model its own revision and readiness identity. The measured limits
must remain unchanged. The check arms the storage guard without a producer,
withdraws only the test copy, waits up to five seconds for the expected hold,
restores the copy and tests explicit Resume. Retain the full scratch directory
and `admission.json`. Passing this check does not activate the receipt or
verify an audio device.

### Offline named playback admission

Run `--playback-named-plan` first. Use the same Windows and Core assemblies
for all steps. Keep the metadata and device IDs private. Allow 25 MB per
check on the measured NTFS volume under `artifacts/`. The controlled fixture
requires 4096-byte allocation units. Use fresh sibling directories.

1. `--playback-named-prepare <fresh-folder>` inventories up to 16 active
   Windows render devices and writes `named.json`. The one-minute reference
   uses the primary 1920×1080 display, 60 fps, H.264 NVENC at 20 Mbps and
   stereo 48 kHz float32 with 8-byte block alignment. The helper queries
   the mix format for each exact ID without initializing or starting streams.
   The silence fallback cannot establish device availability. The plan
   records unsupported formats and fails if there is no eligible device.
2. `--playback-named-check <named.json> <plan-sha256> <fresh-scratch>`
   rechecks the helper, exporter, host, display, volume and eligible device
   formats. For each device, inspect `account.json` for the read-only account
   baseline and `checks.json` for isolated test results. A missing account
   measurement is a reported outcome. Controlled receipts must be rejected
   by the real host. The private checks cover the recorder's storage
   admission, Apply preflight, Resume, wrong endpoint, wrong filename,
   video-only and duration isolation, placeholder demand, receipt withdrawal,
   durable stop and explicit recovery. The observer wait is bounded to five
   seconds per endpoint. No coded signal is generated.
3. After an independent measurement exists, use
   `--playback-named-verify <named.json> <plan-sha256> <id-hash> <private-receipt> <file-sha256> <fresh-scratch>`.
   Use the full `IdHash` and corresponding `FileName` in the reviewed plan.
   Supply uppercase SHA-256 digests of the actual files. This route requires
   a valid [named measurement](../docs/storage-admission.md#playback-specific-measurements)
   for that exact ID under the real host. It checks a private copy and never
   installs it. A synthetic receipt cannot complete this step.

All modes leave the Windows default, device volumes, user settings and account
catalog unchanged. No mode opens a meter, plays sound, starts a worker or
records audio or video. Keep the reports, hashes and failed attempts. A
successful rehearsal does not prove signal routing or qualify a measurement.

### One-minute named stereo calibration

This procedure measures storage for **one exact render ID**. The loader
needs three training sources and three independent held-out sources. Each
source supplies a packet save and an exact fallback from the same protected
minute. Video-only captures, recordings from another device and repeated
exports from a single source cannot fill a missing source.

Use WorkerChecks from the repository root with the measured Core and
Windows assemblies. Keep the helper and all paths, hashes and endpoint
metadata private. Start with the [reviewed endpoint plan](#offline-named-playback-admission).

1. Preview with `--playback-stereo-plan`. Reserve fresh sibling folders under
   `artifacts/` on the measured NTFS volume. Allow 25 MB per offline check.
2. Use `--playback-stereo-prepare <named.json> <SHA256> <ID-hash> <engine-root> <fresh-folder>`.
   Select the exact eligible device by full ID hash. Keep the printed SHA-256
   of `stereo.json`. This binds the source plan, controller, engine, probe,
   host, primary output, volume, recipe and future `named-acquisition/` root.
3. Use `--playback-stereo-check <stereo.json> <SHA256> <fresh-scratch>`.
   The helper checks metadata, generates samples in memory, paints the
   prompt offscreen and simulates all six pairs through a private loader.
   There is no live window, sound, recording, native media child or account
   write. Leave the reserved acquisition directory absent.
4. **Verify screen and system audio scope and obtain playback permission**, then use
   `--playback-stereo-run <stereo.json> <SHA256> --record-six-primary-and-play-selected-audio`.
   Review the endpoint, silence unrelated apps and hide private content.
   The fixture keeps the display awake. Click once in each focused test
   window within 180 seconds. Keep the pattern in front until it closes.
   Escape in the window or `named-acquisition/stop.request` requests shutdown.
   A failed or spent run cannot be retried in that root.

After each click, the fixture plays a quiet repeating 220–440 Hz chirp
using [Windows shared-mode rendering](https://learn.microsoft.com/en-us/windows/win32/coreaudio/rendering-a-stream)
on the selected ID. The recorder captures the primary 1080p60 display
(20 Mbps H.264 NVENC) and **all** playback on that ID, including any
notifications. It uses no microphone and changes no defaults or volume.
The tone record includes submitted frames, remaining padding and underruns.
Storage evidence requires non-silent stereo AAC at 48 kHz and full decode
of each output. This does not establish uninterrupted playback or isolation
from a competing endpoint.

Run T01, T02 and T03, freeze training once, then use that same model for
H02, H01 and H03. Allow 180 seconds per acquisition, 375 seconds per fixture
including handoff, 130 seconds per export and 80 per inspection. Allow 60
seconds per case index and 60 for finalization. The batch ceiling is 7,440
seconds including 2,040 offline, 73 processes including the controller and
30 validation children including 12 inventory probes.

Keep buffers, scratch, manifests, traces, retained media and failures
under the owned root. Stop at 18 GB within 19 GB total. With separate
drives require 83.5 GB free on the output drive and 152 GB on the system
drive at entry. Preserve 64.5 GB and 150 GB respectively. On a shared
drive require 169 GB at entry. Preserve all partial evidence. No retries.
After a successful run, use the original metadata helper and its
`--playback-named-verify` command with the endpoint's exact file under
`named-acquisition/private-readback/`. No command installs the receipt.

### Offline playback switching with two measured receipts

Use this after [named stereo calibration](#one-minute-named-stereo-calibration)
and the [video-only continuation](#continuing-after-a-verified-t01). Run
WorkerChecks against the measured Core and Windows binaries on the reference
host. Compare both SHA-256 values with the target Desktop output first.
The check uses the worker implementation from the Windows assembly in
the helper process. It never launches the Desktop executable.

1. Preview with `--playback-switch-plan`. Reserve 25 MB for a fresh private
   check directory under `artifacts/` on the measured volume. Allow 90 seconds
   plus shutdown. Use a separate directory from all original evidence.
2. Run `--playback-switch-check <stereo.json> <plan-SHA256> <named-receipt-SHA256> <video-receipt> <video-receipt-SHA256> <fresh-folder>`.
   The named file comes from the original stereo plan's private readback.
   Supply uppercase SHA-256 values from the reviewed manifests. The selected
   render device must match its original ID and format. The inventory must
   also contain a different eligible ID for the rejection control.
3. Check `switch.json`, the worker log and reservation ledger. Expect two
   normal exits, three retired sessions and no outstanding claims. Preserve
   all logs and trial manifests, including failures.

Both real-host receipts must load in one private catalog. The coordinator
checks the proposed playback change in each direction using endpoint metadata.
The closed-source worker checks admission separately because closed sessions
skip the live metadata preflight. It handles real Apply requests, rejects a
change during a pending Save, cancels that nonmedia request and rejects an
unmeasured ID with the same display label. Disabling audio must retain the
selected ID. Re-enabling it must restore the named profile. A fresh worker
must respect the persisted stop and report that selection.

No live source is opened. The worker starts no encoder, and the placeholder
inputs contain only text. The check uses a current-user pipe, a hidden message
window and temporary Ctrl+Alt+Shift+F4 through F6 shortcuts. It reads startup
state and uses a test callback in place of startup writes. The ordinary
worker still uses its own account catalog. A pass establishes offline
admission and persistence. Hardware routing and live readiness after Apply
require separate evidence.

### Named worker prelaunch

Use the [same preview, inputs and limits](#offline-playback-switching-with-two-measured-receipts)
with `--playback-switch-prelaunch` and a new folder. The same worker code now
constructs the ordinary monitor capture session inside WorkerChecks. A
process-local test callback supplies one named audio receipt from the private
copy and rechecks its digest and revision on each lookup. The coordinator
must reject a different ID and an unavailable duration. The callback cannot
supply video-only admission for a live off/on transition.

The worker prepares arguments and a private audio pipe. Its mandatory
`StartingForChecks` exception stops the constructor before the launch guard,
producer and loopback start. Expect one attempt, recovery and a normal Quit.
Inspect `prelaunch.json` for the worker identity, endpoint hash, scope, revision, receipt
hash and account availability. A separate storage check arms and releases a
reservation without a producer and checks the ledger, output and worker cache.
Neither check establishes live supervision, readiness, or access from a
standalone Desktop installation. No account catalog is changed.

The recovery variant `--playback-switch-recovery-preflight` takes the same
arguments, private inputs and bounds. It binds the recovery adapter to the
prepared directory GUID, common clock, measured scope, original selected ID
and storage revision. It requests session retention before registration,
reads a fresh status over the current-user pipe without attaching another
UI, and checks the named 48 kHz stereo float mix. The same mandatory launch
veto applies. Expect one start, zero capture PID, normal Quit and no remaining
claims. `prelaunch.json` is diagnostic evidence only. It cannot authorize or
launch the interruption test. See [offline media checks](audio-clock.md#recovery-inputs-and-closed-media).

### Recovery with one selected playback device

Disconnecting a receiver leaves the same playback ID selected. The recorder
supplies silence until that device returns. A switch to Off changes the
recording profile and still requires its own measurements.

Preview `--playback-switch-plan`. Run `--playback-switch-recovery-controls <fresh-folder>`
under `artifacts/` for the [offline checks](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryCatalogChecks.cs).
Allow 5 MB. They generate controlled private receipts and synthetic preflight
reports without a worker, display, audio device or recording.

For a separately authorized capture-disabled worker check, use
`--playback-switch-recovery-only-preflight <stereo.json> <plan-SHA256> <named-receipt-SHA256> <fresh-folder>`.
The [catalog](../projects/F10Recorder.WorkerChecks/ReplayPlaybackCatalog.cs)
copies only the selected one-minute measurement. It checks the original
host, display, build, volume, allocation unit, recipe and both destinations.
Other IDs, durations and Off cannot use this private measurement. The
worker, temporary hotkeys, launch veto, 25 MB and 90 seconds plus shutdown
are the same as for the named prelaunch above. No switch, Save or attended
recording is available through this command.

Only a separate recovery owner can bind a successful single-device preflight
to its original report directory, helper, Desktop, status view, templates,
plan, endpoint, scope and receipt revision. The [proof](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryProof.cs)
is consumed once before dispatch. A failed attempt requires a fresh
preflight and authorization. A full switching check still needs both receipts.

For the saved-content check, first rehearse the
[coded playback analysis](audio-clock.md#offline-coded-playback-analysis).

## Ordinary model catalog and shared volume claims

The read-only catalog uses the current user's protected
`F10Recorder.Security/storage-calibration/reference-v1.json` location. Recording
preferences cannot supply a provider, executable or arbitrary catalog path.
A valid data receipt binds the canonical recipe, current engine/Windows/Core
bytes, host/driver identity, three training and three independent held-out sources,
normal producer exits, all-track decode/source/audio evidence and active coverage.
The loader recomputes the training residual, finalization excess and held-out
coverage. Profile, endpoint, exporter, filesystem, volume/unit or environment
changes invalidate applicability. A rebuild invalidates assembly-bound receipts.
A pass flag or enum alone is insufficient; controlled test receipts are not
empirical qualification.

After T03 the collector freezes the catalog's canonical model revision. Only a
complete successful six-source batch can emit `qualified-reference.json`.
It does not copy that file into the ordinary catalog or activate it. Evidence
review and explicit operational registration remain separate; no model exists
from the four historical failed runs.

The ordinary ReplayEngine supplies a shared, current-user reservation authority
through protected file leases, independent of Windows session. It combines all
registered finite snapshot-copy/concat/output commitments on each actual volume.
It refreshes allocated prefixes before caller-free samples and installs an
update atomically. It does not expire orphan promises on PID absence alone.
Unknown file/anchor identity or failed persistence blocks admission without
erasing accepted obligations. Confirmed exporter absence ends growth; a failed
release before publication retains inspectable partial output/snapshot and reports
failure. Durable growth is released before rename or snapshot cleanup can remove
its bound paths. Publication remains Saved if later diagnostics or cleanup fail.

This authority covers implemented finite replay terms and, when qualified, the
active capture poll/stop allowance. Unmeasured output or acquisition/drain,
screenshots, manual, queued and recovery commitments
are not silently assigned zero or claimed complete. Orphan reconciliation and
those feature joins remain required before full global storage safety. The
5 GB warning / before-2 GB stop / durable explicit Resume policy and original
volume/quota/permission/exhaustion matrix remain incomplete.

## Active and offline calibration phases

New calibration code brackets fixture/capture/export work with active baseline
and terminal observations, through confirmed producer absence. Its 100 ms nominal
observation cadence retains the maximum 500 ms active gap, including waits and
native observation time. An excessive active gap rejects the batch.

Closed-media inspection and archival require separate capacity admission and
phase deadlines. Each full inspection admits32MB/180seconds; each short control
inspection admits4MB/150seconds. The cumulative offline analysis allowance is
1800seconds, charging all retained wall time when its phase split is unknown.
Each child must fit its complete deadline before starting. Archive admission
counts original sources, fallback copies and
new archive coexisting; retirement cannot fund the write in advance. Offline
delays are judged against those prospective phase bounds. Historical v6-v9 runs
remain failures under their original global rule. Historical evidence is still
inventoried; no growing-file extent cache was introduced.

Focused nonmedia commands, using fresh output directories:

```powershell
dotnet <WorkerChecks.dll> --replay-calibration-catalog-checks <fresh-output>
dotnet <WorkerChecks.dll> --replay-volume-reservations <fresh-output>
dotnet <WorkerChecks.dll> --replay-calibration-phase-checks <fresh-output>
./tests/storage-admission.ps1 -Plan -DataDirectory <fresh-output> -WorkerExecutable <WorkerChecks.exe> -EngineRoot <existing-private-engine>
```

The first three use controlled data/tiny files and native metadata. Volume checks
include bounded nonmedia children and actual cross-process lock serialization.
Phase controls include one 1 MiB dummy write and intentional active/offline
650 ms delays; they are not a full-size workflow rehearsal. The actual-worker
wrapper launches one isolated paused/activation-held worker, hidden F4-F6 test
shortcuts and the real client/pipe, with read-only engine hashing and no encoder,
capture, GPU workload, playback, visible UI, startup write or install. Preview
before execution. Reports, failures and source/runtime identities stay local.

A full realistic workflow rehearsal and new calibration execution need a fresh
reviewed capacity/effects/identity plan and resource decision. The previous
21 GB/38-child contract does not authorize a fresh 42-child batch or larger cap.

## Capture headroom data and durable safety component

A receipt may additionally carry independently measured capture poll and stop
terms for its actual scope/cache volume/allocation unit. The controller sums
positive native allocation deltas without credit for pruning, samples rolling
500ms growth and measures drain after its last completed pre-stop prefix.
That prefix is conservative when the observer is busy; requesting stop does not
wait behind observer I/O. Each term uses its training maximum plus the larger of
16MiB or five percent, rounded to the allocation unit. The held-out samples must
fit the frozen terms; they cannot refit them. The receipt revision binds both
terms. An output-only model keeps capture headroom unmeasured.

These are empirical sampled allowances, not bounds on unseen transients or an
OS quota. Full-size rehearsal, fresh authorized collection and ordinary runtime
acceptance are still required. No numerical capture allowance is shipped.

`--replay-storage-safety <fresh-output>` checks policy and private durable hold
records using controlled capacity/headroom and tiny files. Below five decimal
GB warns. With valid qualified terms, at or below two decimal GB plus poll and
stop growth stops, and explicit Resume needs fresh space above that boundary.
Without terms, acquisition rejects at any capacity, remains explicitly unmeasured and cannot clear an existing storage stop. No zero-growth or invented margin is substituted for missing qualification.

Ordinary capture arms a durable capture guard before acquisition. Normal completion needs
confirmed producer absence and the same guard token; a storage stop or abandoned
guard cannot be cleared by normal completion. Malformed, inaccessible or pending
state remains held. Explicit qualified Resume atomically replaces the old hold
with a new capture guard; failed publication retains the old stop. Capacity or
device return does not clear it. Typed cache-budget exhaustion also pauses and
preserves footage, requiring an explicit budget/settings or retained-media
change and safe Resume rather than automatic capture retries.

The ordinary Host and monitor/window paths use this coordinator. Actual
CaptureSession callback controls reject before any process/audio Start, and a
paused-worker/client tracer exercises missing-model Resume rejection before
Commit or engine discovery, including replacement of the worker. These are
nonmedia integration checks. A capture guard additionally records the exact
worker PID/start time and a random named, non-breakaway producer job. Evidence
is initially unsealed and becomes sealed only after process assignment and
audio startup. Each export durably unseals its reservation before creation and
reseals it only after assignment to the same job. A crash in that interval keeps
the claim unknown. A replacement worker requires both the original worker's
absence and an empty or destroyed native job before recovering sealed claims.
An exited worker alone is insufficient. Materialized files remain in place;
only future growth is discharged. Ledger version 2 prevents older writers from
discarding that proof. A clean confirmed stop also persists closure evidence.
Neither recovery nor returning capacity clears the stop: explicit Resume still
needs current qualified headroom, identity and capacity checks. Incomplete,
inaccessible or legacy evidence retains its hold and needs explicit repair.

`--replay-producer-recovery <fresh-root>` checks actual nonmedia worker/job
lifetimes, a live child after its leader exits, the last-job-handle boundary,
unsealed launch rejection, preserved footage and explicit qualified Resume.
Its controlled model is fixture data and establishes no empirical margin.
See [test effects](test-effects.md) before execution. Complete native
stop/drain, Apply/recovery, volume/quota/exhaustion acceptance remains open.

## Launch effects

These route-specific declarations are indexed by [test-effects.md](test-effects.md).
Read the selected route's complete effects and bounds before execution.

### --replay-qualification-commitment-checks

`--replay-qualification-commitment-checks` checks remaining future-write promises
for initial, sealed and duplicate-sealed cases without files or native calls.

### --replay-capacity-drain-plan

`--replay-capacity-drain-plan` previews a separate actual capture-stop control.
Preparation reads display/default-audio metadata and pins a fresh plan; it records
no media. `tests/replay-capacity-drain.ps1 -PlanFile <plan> -Plan` previews it.
Run needs verified [recording scope](../docs/agents/issue-tracker.md#recording-permission) and independent exact-plan review.
It uses a 15-second primary-desktop/default-system-audio acquisition deadline,
plus 25 seconds reserved for owned stopping/cleanup, with one owned moving
fixture/quiet chirp, using unchanged qualified binaries and a real
private catalog. One real capacity query is delayed for at most eight seconds.
It observes the actual engine pause fence, retained FFmpeg exit, audio producer
absence and exact retained growth claim, then releases the query and explicitly
retries closure with genuine producer absence if needed. The durable safety hold
remains. These sampled deadlines are controller policy, not an OS quota or a
universal producer-absence guarantee. Bounds: 300 seconds whole, 235-second fixture including a 180-second
handoff, 256 MiB output/192 MiB stop, 60 GB free floor, 1,024 files/128 directories,
eight helper/media processes plus one console, preparation and outer controller
(11 total). It preserves private media; it makes no save, normal-profile,
startup, installation, vendor or account-catalog change. It cannot establish
save latency, output accuracy or universal stop latency. The separate
`--replay-capacity-drain-claim-checks` route exercises 20 exact growth/expiry
witness acceptance/rejection cases in memory, without native/process/media effects.

### --replay-capacity-sampling-plan

`--replay-capacity-sampling-plan` previews three tiny native ledger/identity
cases. `--replay-capacity-sampling-checks <fresh-root>` checks capacity without
holder metadata or allocation credit, shared/separate volumes, negative cover,
and a concurrent identical-claims ledger round trip. It uses at most 256 KiB
under a fresh private root and a 30-second external single-helper deadline.
No child process, capture, audio, UI, normal profile or catalog action occurs.

### --replay-capacity-monitoring-plan

`--replay-capacity-monitoring-plan` previews fourteen private guard/ledger cases.
Three overlap a status read with startup, cold Resume or Resume on the
same worker. A delayed poll must never attribute a real stop to a fresh
capture guard. The original stop remains durable until explicit Resume.
Five compare healthy shutdown, missing producer proof, late query faults with
and without a prior stop, and an active poll consuming the fault.
`--replay-capacity-monitoring-checks <fresh-root>` uses controlled 2,000 ms
headroom, one 609 ms successful delay and released delays of at most five
seconds (capacity, actual held latch-read lease and producer sealing). It checks
stop delivery, retained claims, observer closure, low space before/after
acceptance and concurrent capture-generation closure. It
owns only helper threads/tasks and tiny private native files/locks; 20 seconds,
256 KiB, no child/capture/audio/UI/catalog/normal-profile effects. Controlled
fixtures do not establish actual capture drain or worker Saved latency.

### --replay-capacity-export-plan

`--replay-capacity-export-plan` previews six tiny synthetic actual-Cache saves.
`--replay-capacity-export-checks <fresh-root>` checks the 609 ms delay, blocked
capacity/producer sealing, and controlled write/finalization/postpublication
cleanup failures. It owns private ledger/guard files and one empty job, within
1 MiB and 25 seconds. It creates no child process, playable media, capture,
audio, UI, catalog or normal-profile changes.

### --replay-reservation-anchor-plan

`--replay-reservation-anchor-plan` previews eight direct native ancestor cases
and three actual-Cache publication cases. The check route uses tiny private
files/locks, at most 1 MiB, 10 seconds, 256 MiB and 2,048 handles, without a child,
media, capture, audio, UI, catalog or normal-profile changes. Restoring an
ancestor or peer fault must not permit publication; healthy checked publication
must remain possible.

### --capacity-observation-only

CoreChecks `--capacity-observation-only` exercises the single pending query,
single-use completion, actual start/completion ticks, genuine evidence expiry
and rejection of old 500 ms headroom. It also checks a lagging external epoch
against a 1,000-callback burst: full-work cadence remains separate from expiry,
with dirty/forced boundaries and busy retries preserved. The
`--capacity-cadence-only` selector isolates that deterministic clock control.
It uses only bounded managed events/tasks,
without files, native APIs, children, devices, UI, capture or audio.

These selectors target the unqualified issue 83 capacity-policy candidate in
[storage admission](../docs/storage-admission.md). Historical routes below
that explicitly assert the former 500 ms policy need affected-case refresh;
their previous passing reports do not qualify the replacement policy.

### --replay-qualification-commitment-checks

`--replay-qualification-commitment-checks` and
`--replay-capacity-admission-checks` exercise the shared initial peak calculation,
sequential materialization before confirmed case sealing, runtime shortfalls,
closure reserves and checked overflow using managed values only. They create no
file, process, device, UI, recording or catalog effects.

### --replay-calibration-preflight

`--replay-calibration-preflight <final-plan> <sha256>` invokes the owning final
admission through the real calibration Run entry, writes a receipt for that
exact plan/helper, and returns before current-device/source initialization.
`--replay-calibration-check-launch <final-plan> <sha256>` repeats those same
checks and verifies the prior receipt, stopping at the same boundary. Static
engine-file verification, host and fresh filesystem capacity queries occur;
no engine process, UI, capture or audio Start occurs. Actual calibration launch
requires the receipt, repeats admission, then checks current device metadata.
Failures produce bounded structured startup phase/cause reports.

### --replay-calibration-admission-checks

`--replay-calibration-admission-checks <fresh-root> <template-plan>` exercises
those real command routes and rejected actual-capture entries with file-only
fixtures, including the former duplicated-basename package, explicit role
failures, aliases/duplicate JSON, expiry/hash changes and stale validation.
It starts no child/source/window/audio/engine/capture/catalog operation and does
not qualify media. Run under its recorded finite milestone and reviewed bounds.

### --replay-observer-delivery-checks

`--replay-observer-delivery-checks <fresh-artifacts-root>` runs the existing
eight-case full observer comparison after focused successful/failed writer
post-disposal receipt checks. It reuses, hashes and validates the prior scoped
blocked-observer evidence rather than injecting another block. Native stopped
fixtures, own-process counters, trace/report/closure costs and existing bounds
match the follow-up route below; no capture, audio Start, worker, engine, UI,
catalog activation or child process runs. No performance-driven repeat is
permitted by this route's milestone admission.

### --replay-observer-followup-plan

`--replay-observer-followup-plan` previews a nonmedia follow-up without effects.
`--replay-observer-followup-checks <fresh-artifacts-root>` runs eight four-scan
native sampler cases with detailed diagnostics alternately disabled/enabled,
including trace persistence, reporting and closure. It queries its own process
CPU, allocations and I/O counters. A separate actual inventory call is held at
an open native handle for at most three seconds while a bounded in-process
dummy producer tests shutdown signaling and separate absence/observer closure.
A real task-private reservation and file lease remain until closure is proved.
It writes at most 2 MiB of dummy payload and bounded reports under artifacts;
starts no child, capture, engine, audio, UI or catalog action; and changes no
installed state. Run once under a reviewed60active/70whole-second,512MiB root,
100MB phase/free60GB controller. It retains failed evidence, does not qualify
live contention or Saved latency, and leaves the500ms policy unchanged.

### --replay-observer-mitigation-plan

`--replay-observer-mitigation-plan` prints the plan for the finite observer checks
without touching files, devices or processes. `--replay-observer-mitigation-checks
<fresh-artifacts-root>` verifies inventory-accounting equivalence, injected
freshness/capacity failures and bounded TS operation diagnostics. It runs 32
paired in-memory bookkeeping measurements with a 20-second measurement guard,
creates and deletes two sequential task-owned 4 KiB dummy TS files, and writes a small JSON
report. It opens native metadata handles and queries its own thread times. It
starts no children, capture, codec, audio, UI or catalog action. It does not
qualify a recording, reproduce an OS hang or measure worker Saved latency.

### --calibration-validation-work-checks

`--calibration-validation-work-checks` exercises the actual storage freshness
gate with bounded observer delays and in-memory failure/guard-context controls.
It creates no files, native observer, child process, UI, audio or capture.
`--replay-validation-handoff-probe <plan> <sha256>` is a separately admitted
file-only diagnostic: three retained outputs, four declared natural/injected
modes each, actual output lease/pin/gate and shared qualification observer.
It records native substages and reads the gate's actual timestamp for attribution.
Injected 150 ms prior work and 400 ms observer contention are explicit controls,
not a claim about the original filesystem cause. All observer tasks join before
return. The 45-second helper/60-second controller, 256 MiB/1024-handle and
256 KiB report limits bind one helper plus possible OS console support. It reads
no media payload, launches no codec and changes no media/catalog/profile; it
cannot establish ordinary Saved latency or qualification.

### --calibration-producer-absence-checks

`--calibration-producer-absence-checks` runs thirteen pure receipt controls.
It distinguishes a confirmed launched-child exit from the explicit joined,
never-launched failure shape. Missing or uncertain producer identities remain
blocked. It starts no process and performs no filesystem, device or catalog
action. This reporting check cannot turn a failed save into a passed save.

### --replay-maintenance-inventory-checks

`--replay-maintenance-inventory-checks <fresh-root>` runs finite native metadata
controls and a 300-file, 20-observation maintenance/status comparison fixture. It writes
at most32MiB of private nonmedia bodies, starts no capture, worker, codec, audio
or UI and changes no catalog or settings. Each invocation requires a fresh root;
results establish maintenance behavior/cost only, not save latency or candidate
storage qualification. Use a bounded reviewed plan before native execution.

### --replay-calibration-report-checks

`--replay-calibration-report-checks <fresh-root> <completed-plan>` reads at most
six 128 KiB per-case JSON samples and a 64 KiB plan. It checks bounded terminal
report serialization and original-error preservation, writing small synthetic
reports. It starts no process, capture, decoder, audio, UI or catalog action and
does not recover or qualify a recording batch.

### --replay-composite-report-recovery

`--replay-composite-report-recovery <fresh-root> <plan> <sha256>` is a separately
admitted file-only verifier for a completed four-case continuation whose terminal
report exceeded its limit. It reads up to 64 MiB of bound metadata, the managed
engine identity, and final-file native identities without reading media payloads.
It reconstructs the original twelve typed source receipts and validates the
frozen model, observation hashes, closure and original resource limits. A new
verification receipt keeps the original collector's failed exit explicit. It
does not launch a process, capture, decoder, UI or audio, refit a model, activate
the account catalog, or establish Saved latency. Use a fresh bounded plan and
independent review before execution.

`--replay-private-reference-catalog <fresh-directory> <receipt> <sha256>
<engine-root>` makes a protected, isolated copy of an exact completed receipt and
checks it with the ordinary catalog loader and actual destination. It reads the
account catalog only to verify preservation. It starts no capture, decoder or UI,
and never activates or writes the account catalog. Use a separately bounded,
reviewed preparation plan; this action is not an ordinary-save timing result.

### --replay-composite-budget-checks

`--replay-composite-budget-checks <fresh-root> <reference-plan>` runs tiny managed
admission-shape and original-clock-evidence controls. It reads at most64KiB of
reference JSON, writes a small report and synthetic log lines, and starts no
engine, capture, audio, UI, worker or catalog action. It does not qualify any
recording or replace the exact bound prior-evidence continuation preflight.

### --replay-admission-readiness-checks

`--replay-admission-readiness-checks <fresh-root> <managed-engine-root>` uses
  three tiny NONMEDIA files per case, private ledger authorities and explicitly
  simulated model coefficients to exercise actual Cache admission. Fourteen finite
  cases cover immediate/delayed readiness, timeout/late progress, changed model,
  exporter/input/history, stopped/unhealthy capture, invalid scope/absent calibration/
  empty input, and concurrent retirement/second save. A single frozen request must
  keep its original cutoff. Deliberate managed exporter failures prevent publication.
This is not a real-source calibration or permission to use simulated numeric
evidence for recordings. No capture/audio/codec/UI/catalog or shared state is
started or changed. Native execution requires a fresh reviewed bounded plan;
the initial red regression is retained with its expected failure clearly marked.

### --replay-calibration-snapshot-inventory-checks

`--replay-calibration-snapshot-inventory-checks <fresh-root>` also runs tiny
native main-output observer controls: fresh growth/truncation/allocation,
same-name replacement and disappearance rejection, open versus wrong/closed
validated-owner transitions, borrowed-owner disposal/write protection, custom
provider delegation and actual Cache/ledger publication, overlap and retirement.
Additional controls reject an opted-in protected-input alias, retain an actual
unconfirmed writer and observer against a subsequent save, distinguish native
handle closure before/after injected errors, preserve an export failure across
observer cleanup failure and release real parent-directory pins before removal.
The outputs use explicit simulated NONMEDIA validation. No codec, capture,
audio, GPU, UI, catalog or qualified empirical model is used. The retained
observer has attribute access only; each allocation query matches fresh native
namespace identity before and after. Its owned handle and directory pins close
before publication, followed by fresh accounting through the already validated
read owner. Native fixture execution needs a fresh reviewed bounded admission.

### --replay-outside-partition-checks

WorkerChecks `--replay-outside-partition-checks` performs pure arithmetic controls
for a prospective partition of the same fixed10GB outside charge. The separate
`--replay-outside-metadata-checks <fresh-artifact-root>` writes tiny synthetic JSON
fixtures and tests the real metadata consumer: exact exclusion sets, bound native
proof/forecast identities, deduplicated alias charges, failed proofs and invalid
reserves. These controls invoke no native allocation API, capture, media process,
worker, audio, UI, catalog or model; synthetic receipts are not measured evidence.

### --replay-export-cadence

WorkerChecks `--replay-export-cadence <fresh-root>` drives the real replay cache
with tiny nonmedia inputs, a controlled output estimate and synthetic read delays.
It checks six cooperative 110 ms reads, six covered 650 ms reads and one read
250 ms beyond the current 2,000 ms capacity horizon. Covered reads must make real
capacity progress and publish; the over-horizon read must reject before
publication. The ordinary ownership suite also runs these three cases. The
runtime contract and other guard deadlines remain unchanged. Stage/guard counters are written after each
case; the suite launches no child, recorder, media engine, GPU, capture/audio,
window/shortcut, startup or installation action. It writes only task-owned tiny
files/links and reports and requires ordinary Windows filesystem access.

The existing `--replay-storage-runtime` route also checks never-launched
admission holds across coordinator replacement, explicit safe Resume, and
retention of unknown-producer holds. `--replay-output-validation` checks that
stopping before an accepted endpoint fails without copying/export/publication
and preserves original inputs through retirement. These use tiny nonmedia
files and controlled sources/capacity, with no actual recording. The existing
paused-host Resume route also verifies a zero-expiry storage problem event.
Portable Core checks exercise the warning/stop policy's numeric boundaries,
overflow rejection, unmeasured rejection and volume binding without Windows.

### --replay-storage-host-resume

`--replay-storage-host-resume <fresh-root>` supplies supervisor observations to
an isolated paused host and checks explicit Resume intent while the previous
durable guard is still present, later healthy buffering, an effective subsequent
Pause command and a new storage stop. Delay notification delivery until a
new attempt starts. The host must present the current phase and report
the earlier display interruption once. Present a failed probe on the worker
before its queued callback. The callback must skip the same loss after a retry
and report a subsequent failure with its own ID. A second private host supplies
two seconds of closed nonmedia history and an in-memory storage fixture.
While paused, repair and restart-required Apply must be refused before retirement.
A shortcut change and a simulated commit failure must retain paused history.
With no interrupted or paused history, let repair retire the engine and
withdraw the model. Check the shortcut
and Save command report the hold. A failed final Resume check must preserve
the pause. Restore the model and require explicit Resume.

With acquisition stopped and history confirmed after window loss, display
loss or another interruption, fail repair before the first Save. Verify the
same session, both seconds and the original loss reason on that Save. A
queue-engine build also retries the repair using a private copy of its
bundled executable (allow 16 MiB extra). Only the verified file lease runs.
No engine process starts and no network request or installation occurs.
Delay another Save outcome across an explicit restart and engine replacement.
Check that its interval and gap arrive once.

Also start a paused host with a private window binding and a supplied
dummy playback ID. Missing, invalid and withdrawn receipts must all refuse
Resume without starting a producer or saving a running preference.
An additional isolated host uses a closed source and a rejecting image
reader. Delay the UI acknowledgement, then deliver a new loss or a
coalesced interruption. Neither late reply can start a read. Interrupt
a tagged preparation before the first UI poll. Require an interruption
notice without a reply, timeout guidance or reader access. Hold a
controlled read through a loss and require screenshot exclusion until
the reader finishes. Reverse the order and request an image immediately
after a source warning, including one coalesced with recovery. Neither
the local nor remote UI may be asked to hide. Repeat the status after
two seconds and verify preparation is available. Age only the reminder
timestamp and require a periodic reminder without renewing the screenshot
block. Start a preparation and repeat the same recovery warning.
Only a different warning ID in that phase should cancel it and protect
the following two seconds from another request. Keep the image reader
closed. Pause explicitly after a fresh warning and verify independent
screenshot preparation. Simulate healthy Resume, then two consecutive
failures to confirm UI exclusion. Both should reach preparation with no
obsolete warning veto. Require actionable feedback and no additional
image reads. No image or screen content is read.
On a second paused profile, replace the simulated primary during the UI
acknowledgement. Keep the output number and change its identity, then
keep the identity and change the output number. Neither request may
reach the reader. A stable request passes the verified output number to
the rejecting test reader. No request may launch a replay producer.
These hosts use hidden shortcut windows, small private files and startup
stubs. Temporary Ctrl+Alt+Shift shortcuts use F4 to F10. No producer,
child, media, audio, account registration, visible UI or startup write runs.
Native acquisition and producer shutdown require separate verification.

### --replay-calibration-snapshot-inventory-checks

`--replay-calibration-snapshot-inventory-checks <fresh-root>` uses tiny private native files,
with no child/capture/audio/model action. It checks that acquisition files keep
short metadata leases, sealed snapshot handles refresh real allocation/EOF,
replacement revalidates identity, atomic metadata remains unheld and namespace
retirement closes its handles. It also checks vanished-input release, default
custom-provider observation dispatch and an explicit native-retention opt-in
through successful/failing Cache saves. Native allocation/EOF growth stays
fresh, and captured actual SafeHandles must be closed before external fixture
retirement. These are controlled nonmedia files, with no storage model.
The native cache bounds retained handles at 4096;
its 500 ms guard remains unchanged. A changed product DLL still needs its own exact
calibration identity and runtime verification.

### --replay-calibration-export-slow-checks

`--replay-calibration-export-slow-checks <fresh-root> <engine-root>` runs one
CPU-only16x16/null-output child for4.5seconds with330msactual observation work,
250msunseal/600msseal callbacks and a12second adapter deadline. It requires at
least four post-seal observations,successful exit and every measured evidence gap
at most500ms. The old completion-based200mswait fails this control. The corrected
start cadence includes scan work. The existing600msobservation sensitivity still
must reject and confirm owned-child absence. No desktop/audio/GPU/model action.

### --replay-storage-initial-worker

`--replay-storage-initial-worker <fresh-root> <WorkerChecks.exe>` is the initial
admission variant of the Resume tracer. It starts two serial task-owned paused,
activation-held workers using an absent private engine root, current-user pipes
and hidden Ctrl+Alt+Shift F4-F6 shortcuts. It verifies rejection before Commit or
engine discovery without an existing storage hold. No engine/probe/capture,
playback/GPU/visible UI, startup write or catalog activation occurs. Ordinary
settings, retained sentinels and startup state are checked unchanged.

### --replay-calibration-publication-checks

`--replay-calibration-publication-checks <fresh-root>` runs the actual native
sampler alongside production storage supervision, durable guards and 40 scalar
ledger updates/normal closure, under a 30-second deadline. It writes under 2 MiB
of private tiny files and uses controlled 12 KiB capture headroom. Atomically
replaced claim metadata uses fresh anchored native directory-entry allocation,
EOF and identity, without opening conflicting leaf handles; no bytes are omitted.
The 500 ms active gate remains. It starts no child, engine, capture/audio, GPU,
window/shortcut, startup or account-catalog action. It does not qualify media.

### --replay-calibration-audit-receipt

`--replay-calibration-audit-receipt <fresh-root> <historical-receipt> <sha256>`
reads a hash-bound historical qualification and copies it into a private fixture
catalog solely to confirm loader rejection after a binary change. It reads live
host metadata, verifies the default catalog is unchanged and starts no worker,
engine, GPU, capture/audio or UI. It does not activate the historical model.

### --replay-storage-contention

`--replay-storage-contention <fresh-root>` exercises actual native reservations,
capture supervision and accepted snapshot/export ownership using 300 tiny text
segments and a 2 KiB stand-in output. An 80 ms supervisor-held lock must recover;
persistent accepted-work contention must fail boundedly before export, preserving
inputs; persistent capture contention must stop under the unchanged 500 ms
freshness rule. It uses private fixture profiles/ledgers, native hardlinks/copy
fallback and background threads, under 16 MiB and a 30-second save deadline.
Two empty named native-job fixtures check accepted producer sealing and claim
release under transient contention; no process is assigned or started.
New admission/polling remain nonblocking; accepted mutations may retry for at
most 200 ms. A busy capture poll retries after 5 ms without refreshing evidence.
A controlled Native window profile also exercises storage admission before a
motion check. While the producer is absent, a held reservation lock or a
commitment changed during sampling must prevent the reader from starting.
A later poll needs fresh capacity and the current model. Verify the
persistent conflict, low space, withdrawn model and producer-change cases.
The test exercises the admission decision without starting a reader.
No child, engine, playable media, recording/audio, GPU, window/shortcut, startup,
installed-profile, vendor or account-catalog action occurs. All reports/failures
remain; ordinary successful fixture cleanup removes only its own tiny inputs.

`tests/storage-admission.ps1 -Plan -DataDirectory <fresh-root>
-WorkerExecutable <built-WorkerChecks.exe> -EngineRoot <existing-private-engine>`
previews the exact isolated paused-worker command/effects without building,
creating profiles or launching processes. Omit `-Plan` only for the admitted
status/client tracer: one held worker, current-user pipe, hidden Ctrl+Alt+Shift
F4-F6 shortcuts, tiny preservation sentinels and read-only engine hashing.
No engine/probe/capture/GPU workload/audio/visible UI/startup write/install occurs.

### --replay-calibration-catalog-checks

`--replay-calibration-catalog-checks` uses bounded controlled receipts and private
ACL/file fixtures with controlled host metadata and read-only native volume observation. This does not qualify hardware or media.
The [client size experiment](../docs/research/capture-presentation.md#separating-client-size-from-output-size)
checks six synthetic acquisition and command bindings, rejection by the v1
window reader and a storage stop after withdrawal through a test callback.
It does not install a receipt or enable another client size.

`--replay-staging-evidence-costs-plan` previews a smaller follow-up component.
`--replay-staging-evidence-costs <fresh-artifact-root>` executes four fixed
301-call local/full/full/local loops on an idle private Cache's unchanged native
output-evidence method, after a separate untimed 301-throw shape check. Reflection
supplies only synthetic method context; the first-chance counter is detached
before every timed arm. No accepted save, producer or guard is intercepted. It includes reflection overhead and
excludes global policy, linking and worker/media behavior: 1 MiB, 10 seconds
internally, 40 seconds externally, no children/media/devices/UI/profile/catalog.

### --replay-calibration-publication-checks

`--replay-calibration-publication-checks` uses two joined managed threads and
fabricated extent records, without files, devices, profiles or child processes.
It tests observation progress during slow publication preparation, the protected
publication action, failure rejection and checked-output identity attribution.
The separately admitted composite storage rehearsal may explicitly select
`retain-files-validated-owner-v1` in both plans. It writes full-size non-playable
dummy files and three extra4KiB controls, exercises actual qualification
publication with simulated validation ownership, and checks native identity,
sharing denial and release without writing through the permission probe. These
native operations and handle closes retain the active500ms limit. No capture,
audio, encoder, actual validator or empirical model is involved.

### --replay-calibration-inventory-checks

`--replay-calibration-inventory-checks` writes under4MiB of dummy payload and
1000 empty files. It checks fresh allocation through reused native metadata
handles, replacement, removal, volatile lists, disposal and root admission,
then compares ten paired metadata scans. It launches no engine or child and
does not establish full-workflow timing reliability. Only explicitly declared
retained roots may reuse handles. A hash-bound plan can also enable current-tree
metadata handles with read/write/delete sharing. Every scan enumerates names and
matches their identities to the same established open native handles; allocation
and EOF are queried afresh. Volatile segment lists never retain handles. Verified
directory retirement releases observer handles while holding the inventory
mutation gate before deletion. Capacity and500ms checks remain in force.
Current `chunk-*` capture files and MP4s deliberately use short-lived handles:
retaining the observer through producer close can delay allocation trimming.
Only fully closed cases may retain those payload handles. A focused native
last-close experiment records allocation before/after releasing its own handle;
the policy checks preserve fresh EOF/allocation reads and producer-close behavior.


`--replay-storage-safety <fresh-root>` uses controlled byte/headroom data and
bounded private hold/guard files, with task-owned ACL/failure/junction fixtures.
`--replay-storage-runtime <fresh-root>` uses the actual coordinator and controlled
capacity, catalog and stop callbacks; it includes intentional late observations
and a shared-lock Busy sensitivity. Both start no engine, capture or audio.

### --replay-storage-prelaunch

`--replay-storage-prelaunch <fresh-root> <existing-private-engine>` reads and
verifies an existing approved engine. The first two capture checks use synthetic
inputs and a test storage scope. The final stereo check prepares a real monitor
session. It queries the default Windows playback device and its WASAPI mix
format, reads display metadata and prepares a private audio pipe before the
callback cancels launch. Skip this command if device access is on hold.
The [prelaunch checks](../projects/F10Recorder.WorkerChecks/ReplayStorageRuntimeChecks.cs)
create native process-job handles and small task-owned profiles and guards,
hash the engine before and after the checks, and start no media producer or
loopback stream.

### --replay-storage-resume-worker

`--replay-storage-resume-worker <fresh-root> <WorkerChecks.exe>` uses two serial
isolated paused/held worker incarnations, hidden Ctrl+Alt+Shift F4-F6 shortcuts
and the current-user pipe/client. It sends status, Resume, environment restart
and Quit using a nonexistent engine root; missing-model Resume must reject before
Commit/discovery/probe/acquisition. It compares profile/media sentinels, hold ID,
startup value and normal owned exits. Preview its exact argv/profile/effects in
the task's prospective plan before running. It opens no visible or excluded UI,
captures no pixels/audio, changes no startup setting and installs nothing.

### --replay-output-validation

WorkerChecks `--replay-output-validation <fresh-root>` runs tiny file/source
fixtures through ReplayCache with controlled allocation/capacity and export
outcomes. It starts no recorder/worker, engine/probe, GPU, window/shortcut,
capture/audio, startup or installation route. Reports and failed fixtures are
retained locally. Unknown owned-producer outcomes are controlled observations,
not actual leaked processes. See [supplied output demand](replay-output-demand.md).

### <output> --storage-budget-only

CoreChecks `<output> --storage-budget-only` runs only the portable budget/profile
cases and writes tiny local settings/original-backup fixtures. It starts no
recorder, native window, engine, GPU, capture or startup action. Full CoreChecks
also runs it, alongside the existing larger clock fixtures; budget their retained
output separately. Replay ownership storage cases control allocation/identity
metadata through the existing filesystem seam while retaining tiny real file,
snapshot, cleanup and publication operations. Ordinary Windows file-information
and hard-link APIs are used; no native UI or recording initialization is reached.
