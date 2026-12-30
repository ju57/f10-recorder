# Storage admission and producer commitments

[Issue #83](https://github.com/ju57/f10-recorder/issues/83) is closed.
Its [paused checkpoint](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/agents/issue-83-checkpoint.md) still requires
explicit user direction before resuming execution or recordings.
Preserve the handoff, receipts and failed evidence. The versioned procedures below preserve their original
bounds; documentation maintenance does not resume execution or authorize recording.

## Reuse after rebuilding the recorder

[ADR 0007](adr/0007-replay-storage-compatibility.md) separates the recorded
exporter from the running exporter. The exact-build route remains available.
For ordinary playback, selected-window and mixed reference measurements,
the worker can also verify a rebuild during normal catalog lookup.
No background recalibration runs. The original model and its six paired
observations remain unchanged.

For `F10.ReplayStorage.v1`, the [build](../projects/Directory.Build.targets)
uses the SDK [compiler](../projects/ReplayStorageGenerator.cs) to emit a
second, in-memory version of each product library. It removes only the
Git revision suffix and the isolated presentation classes
`ReplayPresentation` in Core and `WindowStyles` in Windows. It hashes the
result with SHA-256. A new class in either file still participates. A
reference to either class from retained code, an extension method or
extension block in either class, or a failed compilation prevents the
compiler from issuing a compatible identity.

The recorder ships only the normal binaries, their adjacent
`F10Recorder.{Core,Windows}.storage.sha256` files and the usual product
dependencies. The worker verifies the installed bytes against these build
outputs and reads the two compiler identities from assembly metadata.
New receipts bind both identities to the exact measured exporter. A
producer that cannot verify its own build marks the measurement as usable
only by that exact exporter. An archive cannot override this marker.
If a consumer lacks a required build digest, restore the package's original
build verification files and restart the recorder before considering
new measurements. The
receipt hash and protected catalog cover this evidence under the existing
[current-account trust boundary](adr/0001-windows-account-security-boundary.md).
These hashes provide integrity within that boundary. Signed consumers
still need their specified authority.

Equivalent rebuilds, changes confined to the two classes, the English
[notice titles](../projects/F10Recorder.Core/NoticeTitles.en.resx) and
Desktop-only edits can reuse measurements. The English defaults cover
isolated test packages without the language resource. Other changes to
compiled code, including some unrelated edits, may require fresh proof.
The engine and export policy must match. Embedded resources, unavailable
identities and unknown contracts block cross-build reuse. Frozen coverage
targets and training bindings retain their separate requirements.

The loader checks the original receipt hash, measured scope, model revision,
host, recipe and observations before projecting the verified profile onto
the current exporter. The runtime revision binds the original receipt,
revision and exporter. Playback also binds the outer file. Direct mixed
receipts need an explicit endpoint to reconstruct the measured scope.
Current cache and output volumes, allocation units, free space, reservations,
growth, closure and every save recheck still apply. The recorder logs reuse
at admission without displaying a success notice. Performance and release
qualification remain specific to the tested build.

### Assess a proposed calibration

Use the consuming Windows WorkerChecks build. Apply the
[experiment contract](../tests/experiment-contract.md) to one claim at a time.
Specify `existing` for evidence already verified to cover the claim, `offline`
for a reproducible offline observation or `bounded` for a supported isolated
functional check. These inputs describe your evidence assessment. They cannot
waive a required qualification. For qualification, inspect the actual catalog
on the target host before proposing another batch.

```powershell
dotnet $checks --assess-calibration offline
dotnet $checks --assess-calibration qualification $catalog $destination monitor 1 video -
dotnet $checks --assess-calibration qualification $catalog $destination window 5 mixed $endpointId
```

Use the protected catalog directory, intended destination directory, source
(`monitor`, `window` for Full HD or `native900`), direct duration in minutes
(`1`, `5` or `30`), and `video -`, `mixed` or `separate` with the exact
playback endpoint ID for audio. Window receipts require mixed audio. Check the
requested capture recipe against the measured scope. Other settings, frozen
consumers, private pins and intermediate durations still need their own
prescribed checks.

Read the JSON decision and next action. Exit zero means the assessment ran.
It grants no admission or recording permission. The command never activates
evidence or starts a calibration. Caller-visible space can reveal a shortfall.
The worker still has to check all volumes and reservations. A shortfall needs
space, even when valid measurements exist.

For `RepairPackage`, restore original verification files. For `RecoverProof`,
follow the historical procedure below and repeat the assessment. For a
rejection, verify settings, integrity and the original build before replacing
anything. A missing file in one catalog cannot establish absence elsewhere.
Look for retained receipts and compatible builds before measuring the affected
profile. For `ReviewCompatibility`, the catalog cannot establish which
measurement changed. If only export changed and independence from capture
and shutdown is proven, use verified retained inputs for both variants in
every training and held-out pair under
[ADR 0007](adr/0007-replay-storage-compatibility.md). The
[retained comparison](../tests/replay-output-demand.md#comparing-a-retained-one-minute-pair)
is diagnostic and limited to the one-minute mixed reference. Preserve
exact-build restrictions even after successful comparisons. A change of issue,
session, worktree or build alone requires no batch.
The [synthetic rebuild checks](../tests/replay-output-demand.md#storage-rebuild-and-export-checks)
exercise recovery using packaged files without the producer checkout.

### Historical receipts

Keep the original receipt, build identity, measured DLLs and both adjacent
`.storage.sha256` files from the original build. If a valid receipt lacks
build metadata, use the consumer's WorkerChecks
in a private evidence directory with the original exporter string.

```powershell
dotnet $checks --storage-build-proof $measuredDirectory $measuredExporter
```

The command verifies both original DLLs and build digests against the
measured exporter and checks compatibility with the consumer. On success it
prints four archive names as JSON. Under the existing catalog activation
procedure, retain each DLL as `storage-image-<SHA256>.bin` (at most 16 MiB)
and its original digest as `storage-image-<SHA256>.storage.sha256` in the
private catalog. One copy serves all applicable receipts for that image.
The loader rechecks the ACL, build digests, hashes from the original receipt
and embedded identities without executing the files. Never regenerate a
missing digest from an archived image. Never edit or
rehash the historical receipt. A binary predating compiler identities can
still serve its original exact build. It cannot establish compatibility
with a new one. Older strict readers may reject new receipts containing the
additional field. Preserve their original files.

For an archived pair, each catalog reload reopens and verifies both images
and their digests, including during capture supervision. This keeps removal
and replacement visible. The additional read and hashing cost depends on
the image sizes. New receipts with embedded evidence avoid that archive
read. No performance guarantee follows from compatibility.

Retain source segments according to the [artifact lifecycle](../tests/artifact-lifecycle.md).
Missing segments prevent [offline export comparison](../tests/replay-output-demand.md#storage-rebuild-and-export-checks)
but do not invalidate a compatible complete receipt.

## Playback-specific measurements

For mixed audio or video only, the worker looks in the protected account catalog for
`playback-{minutes}m-{profile}-v1.json`. The profile is `video-only` when
system audio is disabled, regardless of the remembered device. For enabled
audio it is the uppercase SHA-256 of the UTF-8 JSON string for the exact
opaque endpoint ID, using `ReplayReferenceModel.Hash`. The display name and
Windows default do not identify a measurement.

Audio settings default to one mixed track. Separate audio fixes system
audio first and microphone second for the session. Muting the microphone
keeps its track silent. Switching system audio off remembers the layout
but selects video only. Protocol 10 rejects older peers before Apply.

The separate layout uses a distinct capture map and lookup name
`playback-{minutes}m-{endpoint-hash}-separate-v3.json`. It cannot
use a mixed, legacy, video-only or selected-window receipt. Earlier v2
proofs lack measurements of unwanted tones and cannot be relabeled or
used to admit separate recording. Both audio tracks use the same bounded
packet pipeline as the mix when eligible. Completed history counts and
copies both sets of AAC metadata. Early boundary preparation supplies only
video. The two audio streams always come from the protected originals.
Exact fallback rereads both tracks and checks cached source hashes before
materializing the protected inputs.

The v1 measurement binds one stereo decode or video only. A v3 separate
measurement binds independent system and microphone decode evidence
to each checked output, including the exact fallback. The same six-source
training and held-out gates, staged packet held-outs, capture growth,
allocation and finalization limits still apply. In particular, a generated
boundary cannot qualify the actual encoder or its storage requirements.
The [generated replay check](../tests/audio-clock.md#generated-audio-track-replays)
uses isolated test demand only.

Each `reference-playback-v1`, `reference-playback-separate-v3` or
`reference-playback-hybrid-v4` envelope
contains one independent direct 1-, 5-
or 30-minute measurement, the display output index, the normalized capture
context and twelve stream inventories. Use the actual capture arguments and
acquisition identity. The loader recomputes the command, scope and model for
the current exporter. Six distinct capture processes must supply the original
three training and three held-out packet/exact pairs, including poll and stop
growth, final allocation, coverage, lineage and full decode evidence.

For each retained output, keep the full unfiltered result of
`ffprobe -v error -show_entries stream=index,codec_type,codec_name -of json <output>`
against the same final object as the independent decode. Keep the command,
tool identity, exit status and file identity for review. Bind the report to
the sample, decode and final object with `PlaybackInventory`. Supply packet
reports first, then exact reports in the same acquisition order. Each report
is limited to 2 KiB and the complete envelope to 128 KiB.

- Named mixed audio requires H.264 and AAC tracks, the v9 stereo 48 kHz reference
  measurement and actual non-silent source evidence.
- Separate audio requires a named endpoint, H.264 and two ordered 48 kHz
  stereo AAC-LC tracks. The dedicated measurement recipe binds the probe
  and reference signal revision. The loader checks twelve paired output
  inventories and proofs, including object and decoder identities, channel
  measurements, sample counts and packet coverage. It verifies the frozen
  model against the three training pairs and checks the held-outs. The
  reviewed input digest identifies the batch for independent audit.
- Video-only uses a separate measured recipe and model revision. It requires
  exactly one H.264 track and zero audio packets on both paths. Rate, channels
  and RMS fields use zero as absence markers. Silence on an audio track fails.

A missing named file permits the original audio path only for a matching
scope. A malformed or inaccessible selected file rejects admission. A private
five-minute receipt conflicts with a direct five-minute playback measurement.
The original unbound audio profile uses its existing preselection route.
Video-only has no fallback. The actual launch must match the measured scope.
Changing or withdrawing a selected receipt invalidates the session's storage
estimate and stops recording under the durable storage hold.

The [offline collector](../tests/replay-output-demand.md#playback-evidence-collection)
can inspect mixed audio or video-only and assemble a reviewed batch in a
private artifact directory. The [separate audio collector](../tests/replay-output-demand.md#separate-audio-collector)
checks generated system and microphone tracks and reviews paired measurements
offline. The optional assembler writes a private v3 or hybrid v4 receipt and verifies it
through the production reader. Neither process activates an account profile.
The loader binds the file hash at admission. Replacement or withdrawal stops
the storage guard and invalidates queued estimates even if a replacement
describes the same measurement. A real, matching acquisition is still required.

The [one-minute separate rehearsal](../tests/replay-output-demand.md#one-minute-separate-audio-rehearsal)
uses a private in-memory training binding. Its matching device, host,
display recipe, destination volume and frozen training bytes are required
for H02, H01 and H03. The controller supplies this binding directly.
It does not survive serialization or enter the ordinary account catalog.
The procedure uses simulated measurements and independently generated media.
Five variable microphone signals are bound to the offline plan. H02 has
no generated signal. The generated minute report is ineligible for receipt
assembly. Passing a decoded marker check alone cannot establish input origin.

The [attended separate audio controller](../tests/replay-output-demand.md#attended-separate-audio-calibration)
binds both device identities, five generated signals and the offline check
to one plan. It requires six independent one-minute native screen and
playback acquisitions and twelve real exports. Only the microphone lane
varies. T01, T02 and T03 use generated samples. The model freezes before
H02, which uses the selected physical microphone. H01 and H03 use two more
generated inputs. All three held-outs must satisfy the original frozen
limits. Failure stops the batch without refitting.

The hybrid v4 envelope shares the separate layout's existing lookup filename
and numerical model. It adds a source digest to each measurement and to
the training pairs. The reader checks the corresponding source on both
decoded outputs, including plan, helper, acquisition, closure, sample
coverage and the generator recipe or selected input identity. A simulated
H02 records the virtual ID separately and cannot qualify the real host.
The controller leaves the account catalog unchanged. A successful storage
measurement cannot establish microphone isolation or mute behavior in an
ordinary worker Save.

The dedicated [named stereo procedure](../tests/replay-output-demand.md#one-minute-named-stereo-calibration)
reserves twelve inventory probes and twelve full inspections. It binds a
single render ID to six new sources. After three training pairs the helper
checks the private freeze at each held-out admission, observation and export.
The older general calibration plans lack the additional probe allowance.
Neither the assembler nor the
[offline checks](../tests/replay-output-demand.md#playback-storage-checks)
activate a model. Intermediate-duration audio coverage remains separate.
The [offline named admission route](../tests/replay-output-demand.md#offline-named-playback-admission)
checks exact render IDs and mix formats, reports account availability and
keeps rehearsal receipts bound to a controlled host. The separate real-host
verification accepts only an independently measured matching receipt.

The [capture-disabled acquisition plan](../tests/replay-output-demand.md#capture-disabled-playback-acquisition-plan)
reserves a complete one-minute video-only batch. The three training pairs
establish a provisional model for the private held-out checks. Its in-memory
binding is excluded from serialization and requires the unchanged private
training file, matching host, build, volume and destination below H02, H01
or H03. The recorder's ordinary catalog still requires all six pairs.

## Private five-minute receipt

A private build may embed a one-use issuer's RSA public key through
`F10PrivateReceiptPublicKey`. The account-private catalog can then read
`reference-private-5m-v1.json` for the five-minute profile. Default builds
contain no issuer key. The signed payload binds the consuming exporter, the
original measured exporter, the parent calibration, the pre-run contract,
both output observations and the digest of the independently reviewed evidence.
Keep the issuer, key material, observations and machine-specific receipts
outside the repository.

The loader verifies the signature, original training model, capture profile,
current host and unchanged storage limits. It derives the consuming profile's
scope from the signed arguments and rechecks the protected receipt and actual
destination when deciding applicability. Removing or changing the receipt
withdraws the cached model. Five-minute direct and private receipts cannot share
a five-minute catalog, and a shared coverage receipt conflicts with the private
receipt. Other durations need their own applicable evidence.

This exception accepts measurements through verified closure of the recording
and both saves. Independent review must bind subsequent experiment-only report
writes and preserve the original controller outcome. Storage admission still
uses the ordinary reservation, capacity and producer-closure checks.

## Proposed independent presentation confirmation method

The qualification helper prepares the separately versioned
`independent-desktop-presentation-interval-v3` reference. It observes actual
barcode presentations and DXGI LastPresentTime QPC on the same selected output,
with complete native update, ownership and trace closure checks. Native intervals
become the primary content-freshness measurement; Refresh/DwmFlush rows remain
diagnostic comparisons. This does not attribute the recorder's native acquire
time or repair the previously rejected C00.

One-frame endpoints, complete source/output identity, unique audio IDs and the
50 ms relative A/V bound retain every applicable shared uncertainty: bridge,
render-clock bracket, CFR, interpolation and the complete audio/grid sampling
term. Native-point mode uses one full QPC tick in place of the unused GDI
midpoint half-width; legacy GDI mode keeps that half-width. GDI diagnostics remain.
This follows the estimator's reference, without fitting an offset or changing
the threshold. Product/engine bytes and coverage union remain unchanged; the helper,
measurement procedure and readset change. The fixture adds one thread, D3D11
device and duplication client, bounded 576×48 BGRA readback and a 20 MiB trace.
Their CPU/GPU/RAM/I/O costs must be reported; fixture-inclusive or unavailable
measurements must be explicit. The retained native method owns exactly 25
reference metadata files within the existing 32 MB reserve; overflow rejects.

This method is not live acceptance or permission to record. It needs exact
implementation, file/native effects and admission review and an explicit extra
acquisition decision before a replacement C00. Failed evidence, clocks and costs
remain preserved; no short pilot or automatic recapture is implied.

The native-bound reference qualifies only after the existing genuine request,
release and visible foreground checks. Audio Ready and a foreground recheck
precede observer construction within the same 10s total Ready deadline. Separate
unqualified pre-admission diagnostics add at most 2 MiB CSV and 16 KiB summary
inside existing run margins; the exact qualification readset stays 25 files.
The policy binds request <= arm <= native Ready <= source epoch and forbids
pre-arm qualified paint/render rows. All qualified 25ms GDI/2ms audio, complete
clock/ID/current-next, one-frame and 50ms requirements remain. Legacy Shown-time
behavior remains. Costs include pre-arm work with explicit measurement coverage.

## Same-acquisition confirmation policy (v10, execution held)

On 14 November 2026 the maintainer selected the future C00 five-minute acquisition
as the retained minute's source. This supersedes the v9 original30mH03 source
choice below. Original v7/v8/v9 bytes, measurements, models and 3T/3H roles remain
historical. No new acquisition or media execution is authorized by this amendment.

The separate `reference-same-C00-coverage-v10` policy freezes the same original
training-only conservative union before C00. Its retained confirmation derives
only the final `[b-60,b]`, where `b` is C00's genuine accepted source end. It binds
the actual C00 confirmation, ordered native selection, completed-input digests,
source clock/reference, independent acceptance and post-disposal controller
closure. Hashes are serialized from the existing protected indexing proof;
the helper keeps the paired input owner through manifest completion. Retained
copying rechecks those digests and native objects with selected-only leases.
The complete preceding head/AAC preroll, 65-input/200MB/64KiB limits and all
normal packet/exact publication/storage/producer guards remain.

Both confirmations use the SAME acquisition and are correlated; the minute is
neither a fresh acquisition nor a heldout. C00 supplies zero ordinary Saved
samples. A v10 receipt requires both concrete independent oracle acceptances;
missing C00, manifest, source/reference evidence or acceptance still rejects.
Conflicting v9/v10 catalogs reject. Issuance/activation is separate future work.

The prospective fixture preserves the existing controlled texture/cut workload,
adds unique visual IDs with actual Refresh/DwmFlush QPC publication brackets and
unique PCM IDs with an independent WASAPI render-clock reference, and logs the
actual common acquisition epoch. The oracle checks every source/output picture,
all eligible absolute audio IDs, one-frame endpoints and a conservative relative
A/V error plus measured reference uncertainty of at most 50ms. It fits no offset
from output data. This is a software render/compositor reference; physical DAC/
panel latency, two-hour drift, games and the wider matrix remain separate.
Generated PCM/timing checks are not empirical A/V acceptance.

The prospective independent presentation method v4 explicitly limits its
protection claim to the fixture marker ROI. It decodes the complementary marker
from the same acquired texture and records the global protected-content mask
flag, including flagged rows. That flag does not establish which pixels were
masked and v4 does not prove a full unmasked frame. The unchanged controlled
texture/cut workload, foreground fixture, full decoding, source/output lineage,
progression, ownership, current/next presentation, one-frame and 50ms checks
remain required; an observed workload/progression failure still rejects.
The new method identity and required protection-scope operand reject v3 or
missing-policy configuration. Native use needs explicit prospective method
acceptance and exact execution review; previous v3 approval is not transferred.

The prospective v5 reference adds an explicit marker-transition scope for the
fixed H03 source-reference fixture only: its frame increments forward, uses no
barcode divisor and cannot wrap within the bounded lifetime. A coalesced native
row with the SAME decoded ID leaves that marker's original birth and next link
unchanged. A changed ID still requires a single observed native update; all
ownership, monotonic-clock, bootstrap/Ready, current/next, every-picture,
one-frame, 50ms, workload and successful-closure requirements remain. All raw
rows and counters are retained. This is neither a general gap allowance nor
permission to reinterpret an unsuccessful v4 recording as accepted evidence.
Native use and any additional recorder acquisition require their own concrete
human authorization and independently reviewed finite package.

The reviewed future order is freeze → one C00 pair and source/reference evidence
→ independent C00 acceptance/actual closure → same-C00 minute pair → independent
acceptance → STOP. The new oracle adds five decoder passes: baseline six plus
five equals eleven. Finite owners admit 16/9 managed roles and 1800/900 seconds,
with an unchanged 60GB free floor and explicit initial whole-plan headroom.
No retry, alternate window, refit, clock reset or recapture follows a first fault.
The exact local approval pack is ignored evidence, not a release qualification.

That first-fault rule records this original plan's execution policy. The later
user instruction permits routine recovery within authorized limits, as recorded
in the [paused checkpoint](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/agents/issue-83-checkpoint.md). Failed results remain
failed; scope limits, permission decisions and the current pause remain binding.

## Versioned retained-evidence coverage (issue 83, local implementation)

The maintainer authorized the reduced qualification implementation on 14 November
2026. Original v7/v8 receipts and models remain historical, with their original
bytes, hashes, scopes, hosts, builds, durations and 3T/3H roles. New measurement
receipts retain the exact canonical host operands and bind their hash. Host/driver
mismatch is a distinct rejection; missing old operands cannot be reconstructed by
substituting a historical host into the loader.

The v9 coverage receipt is separate from a measured model. It embeds the original
parent bytes, validates their original schemas and training-derived coefficients,
and freezes their componentwise conservative union **before** confirmation. An
explicit source-change applicability review binds both parents to the exact target
exporter/recipe/current host and canonical capture/audio context. Historical
process-identity omissions require a retained review pointer; they never become
new process observations. No heldout or C00 observation fits or scales a coefficient.

Only a complete accepted bridge resolves ordinary 1–30-minute profiles. Each
resolved model has the actual profile's scope and capture headroom, while parent
provenance stays separate. Hard selection tiers are 200,000,000 bytes at one
minute, 1,000,000,000 bytes at 2–5 minutes and 5,000,000,000 bytes at 6–30 minutes;
counts are at most `60*minutes+5`, concat text at most 64 KiB through five minutes
and 1 MiB thereafter. Head-inclusive span, complete closed inputs, full-tier
open-tail output/snapshot/scratch commitments, native ownership, fresh shared
capacity, ordinary SafeToResume, ACL/read leases and withdrawal checks remain.

**Historical v9 source selection.** The following paragraph preserves the original
H03-based plan. Its retained-source choice is superseded by the
[v10 same-C00 policy](#same-acquisition-confirmation-policy-v10-execution-held);
H03 is not an alternative source for that policy. Confirmation, independent
acceptance and runtime protections remain required.

For the known changed host, issuance requires one new C00 five-minute paired
packet/exact qualification and one retained one-minute pair selecting exactly
`[b−60,b]` from successful thirty-minute H03. C00 uses the existing unmodelled
collector with explicit full physical promises and private shared reservations;
it tests the frozen union without refitting and supplies zero ordinary Saved
samples. The retained helper verifies the original ordered selection and a
reviewed current-object/content mapping, then reuses the same exporter, normal
gates, paired-input owners and fresh independent decoders. Helper decode/count
and three sampled barcodes alone do **not** establish precise source/clock/A/V
endpoints: both confirmations need independent acceptance explicitly binding
source, shared-clock and one-frame endpoint evidence. Missing confirmation or
acceptance keeps the bridge rejected. No account catalog is activated by issuance.

On 23 November 2026 the maintainer recorded a five-minute C: exception in
[issue 83, criterion 7](https://github.com/ju57/f10-recorder/issues/83).
The [private receipt](#private-five-minute-receipt) preserves the original
measured limits and binds applicability to the independently verified consumer.
Other builds and durations require their own applicable storage evidence.
The [accepted twenty-save cohort](https://github.com/ju57/f10-recorder/issues/83#issuecomment-7084988860)
on `69b5f50` supplies the implementation result.
[Issue 53](https://github.com/ju57/f10-recorder/issues/53) owns the ordinary
one- and thirty-minute endpoint sessions and the integrated five-minute benchmark.
The thirteen sessions/~91 minutes figure and first-fault stop describe the
earlier proposal; subsequent user decisions are recorded in the
[paused checkpoint](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/agents/issue-83-checkpoint.md). That proposal held recording
until separately authorized and required stop/report at a failed confirmation,
without refit, substitution, alternate window or automatic retry. The current
pause remains in force.

Focused offline controls and future helper entry points are described in
[test effects](../tests/test-effects.md#versioned-coverage-controls).

## Current issue 83 capacity-policy candidate

Periodic capacity samples use caller-visible free bytes on each actual target
volume minus **full outstanding commitments**. They take no credit for an
allocated prefix, alias, departed process or guessed cleanup. Admission and
materialization retain comprehensive native identity/allocation validation;
producer absence and observer closure remain separate release requirements.
The account ledger uses version 3 with a new epoch for every actual mutation.
A capacity query releases the ledger lock before native free-space I/O, then
rechecks the exact epoch; an intervening change supplies no fresh evidence.
Legacy ledgers transition without recovering owners or reducing claims.

Capture and accepted exports each own at most one pending capacity query.
The candidate samples at 200 ms and permits a bounded monitoring delay only
within explicit **2,000 ms growth coverage** and conservative remaining cover.
Query start and actual successful completion are retained; callbacks, busy
results and forced checks cannot renew the successful evidence epoch. Old
500 ms growth receipts are ineligible. Matching new receipts must measure
positive capture growth across the entire 2,000 ms horizon plus actual stop
growth; this is a finite qualified envelope, not a universal disk guarantee.
Continued unavailable monitoring or insufficient cover requests controlled stop
and retains uncertain claims. A stop request is distinct from producer absence
and observer closure. Blocked capacity/guard reads do not hold the stop lock.

New acquisition still warns below five decimal GB and stops before the two
decimal GB floor after commitments and its measured growth/stop allowance.
Already accepted exports may continue below that acquisition floor only while
their outstanding commitments remain covered. Write, flush, close, validation
and checked publication failures still fail unpublished outputs truthfully.
Publication remains the save-success point; later temporary cleanup problems
remain diagnostics. File identity, source precision and sticky integrity checks
are independent of the capacity-delay allowance.

Save timing includes capacity query count, completions, pending state and total
and maximum query work, including queued time, policy checking and native I/O.
That work overlaps capture/export stages; it must not be added again to those
elapsed stage durations. Worker CPU/RAM/I/O measurements still include it.

Coalescible global budget work uses its own 100 ms completion cadence, separately
from the genuine capacity-evidence timestamp. A lagging query epoch cannot
trigger a full inventory on every callback. Coalescing does not renew that epoch:
expiry still includes all checking work and rejects after the same 2,000 ms
coverage. Dirty and forced boundaries still run immediately; busy work remains
dirty and supplies no renewal. Work coalescing stops within the final 100 ms of genuine evidence cover, allowing
the observer to consume an available completed query before the old epoch expires.
`ObservationAttempts` counts actual full-work
calls separately from genuine evidence updates in `Observations`. Native local
output checks still run on each callback. Changed binaries need fresh
qualification and ordinary-worker measurements before any performance claim.

Qualification's broad inventory measures allocation, growth and coverage. Its
latency is not a separate product heartbeat. Lightweight capacity monitoring
also charges the complete finite cohort without inventory-derived free-space
credit. Missing inventory evidence outside the declared growth horizon leaves
qualification inconclusive. Acceptance requires focused I/O/export controls,
applicable exact-build qualification, real capture draining and ordinary-worker
Saved measurements. Local receipts apply only to their bound build and profile;
they do not establish later-build or final performance acceptance. Older 500 ms evidence below documents
the previous contract and cannot qualify this candidate.

**Direct measured-model provenance.** The 3T/3H construction requirements below
remain required for direct measured-model qualification. They are not a blanket
instruction to repeat every acquisition after a change. Proposed reuse follows
the [versioned coverage policy](#versioned-retained-evidence-coverage-issue-83-local-implementation),
with claim-specific applicability review, original provenance and required
current-target confirmations. The criterion 7 publication reconciliation above
remains pending; ordinary admission still rejects without an accepted bridge
or applicable qualified model.

Reference admission has three explicit duration cells. Each needs its own
three training and three held-out acquisitions, paired packet/exact outputs,
capture-growth evidence and exact build/engine/host/volume/recipe binding.
No empirical coefficients or account catalog are shipped. Missing, stale or
different-duration evidence remains unmeasured, including other settings in the
1–30-minute preference range.

| Profile | Maximum output | Input files | Selected TS EOF | Concat metadata |
| --- | --- | --- | --- | --- |
| 1 minute | 60 s | 65 | 200 MB | 64 KiB |
| 5 minutes | 300 s | 305 | 1 GB | 64 KiB |
| 30 minutes | 1800 s | 1805 | 5 GB | 1 MiB |

These are checked applicability caps, not bitrate predictions or transferred
empirical fits. Complete protected input bytes include the preceding head.
Warm-up selections still require at least one second and never pad history.
Open-tail admission charges output, scratch and copied-snapshot cover at the
entire cell maximum, including per-file allocation slack and concat metadata.
The actual closed selection must fit again before export. Concat bytes are
bounded before writing. The thirty-minute domain does not impose a save-speed
target; the three-second median/five-second p95 reference remains five minutes.

The existing protected loader selects `reference-1m-v1.json`,
`reference-v1.json` or `reference-30m-v1.json` consistently for capture preflight,
Resume, supervision and every ordinary save recheck. Duration is part of both
capture scope and model revision. A self-consistent five-minute receipt cannot
be renamed or refitted into a different duration. Generated owner/table fixtures
do not establish ordinary 1/30-minute admission or native qualification.

## Reserved boundary preparation candidate

The staged save recipe starts boundary-encoder preparation only after accepting
actual scratch and shared-volume claims under a held request authority session.
The encoder receives no source bytes until the immutable selected inputs are
protected and its bounded input hash is verified. Startup overlaps the existing
tail wait; the five-second tail deadline is unchanged. Materialization waits for
the launch worker's producer seal while pumping guards outside the stop lock.
Unmeasured training and explicit exact-fallback collection remain unstaged.

This recipe requires v6 qualification with genuinely staged packet heldouts,
joined producer/feeder evidence and independent decoding of the checked outputs.
Earlier binary, receipt and scheduling evidence cannot qualify it. The guarded
evidence decorator whose prelaunch witness requires a complete closed snapshot
continues to use its unstaged path.

## Historical storage-admission contract

The sections below describe the preceding candidate and its 500 ms evidence.
They provide provenance for the retained mechanisms; the current capacity
policy above supersedes their polling, freshness and capacity-credit statements.
They do not qualify the current candidate.

The issue83 candidate adds a distinct hybrid export recipe; changed product
hashes and qualification receipt revision invalidate older evidence. It is not
qualified by an offline construction test. A fresh applicable model must cover
the final MP4 and its coexisting assembly/boundary scratch files. Each fixed
scratch path has its own identity-tracked shared `FilePeak` claim so materialized
allocation discharges that claim once. Qualified receipts require combined and
per-work peaks plus every encoder/mux child's normal cleanup evidence. The
installed recorder/catalog is not modified by candidate development or tests.

Capture requires qualified poll/stop headroom for the actual profile and volume.
Missing qualification remains `Unmeasured` and rejects acquisition even above
2 GB. Initial startup, explicit Resume and an active Apply preflight before
engine/audio discovery or preference changes. The prepared capture arguments
must match the scope again before process creation. A storage stop remains
durable; restored capacity alone never clears it.

A rejection before any capture guard or producer exists records positive
never-launched evidence under the same durable hold lock. After worker
replacement, explicit Resume can use that evidence once qualification and
capacity pass again. A missing producer identity in an existing/abandoned guard
never supplies absence proof. Recording-blocking storage problems remain
visible until individually dismissed; dismissal changes neither the hold nor
recording intent.
Newly attached UI clients reconstruct that problem from current hold state and
reason. Status carries the durable hold identity so dismissing one hold does not
suppress a later hold, or resurrect the same hold when another event arrives.
An already accepted save's result has a separate transient notice beneath the
problem. Screenshot preparation hides the problem temporarily and restores it
when screenshot work finishes; it does not dismiss the storage condition.

The current empirical cell is primary 1920x1080, H.264 NVENC, 60 fps, 20 Mbps,
five minutes, actual 48 kHz stereo system audio, and the qualified local NTFS
volume/unit. No model ships with the app. This candidate consequently cannot
start unmeasured profiles; a successful calibration and separately authorized
activation are still required. This is an admission restriction, not proof of
physical exhaustion safety or qualification of other profiles.

### Selected-window evidence

Selected-window capture resolves Native from the verified client area at
session start. Each supported size and duration needs independent storage
evidence in the account-private calibration directory.

| Client and output | File | Required measurement |
| --- | --- | --- |
| 1920 × 1080 | `window-{minutes}m-v1.json` | Complete v9 mixed-audio measurement |
| 1600 × 900 | `window-native-1600x900-{minutes}m-v2.json` | Complete Native v2 mixed-audio measurement |

Each row has separate 1-, 5- and 30-minute cells with capture headroom.
No transfer from monitors, shared coverage, another size or a neighboring
duration is permitted. No measurement or activation is supplied here.

For a [compatible rebuild](#reuse-after-rebuilding-the-recorder), validate
the recorded window scope against the measured exporter first. Only then
derive a scope and capture headroom for the running exporter. Keep the
original measurement identity and the exact window file binding. Save
and Resume must continue to refer to the same size, endpoint and evidence.

An isolated qualification worker may instead be bound to one protected
directory, size, duration and exact SHA-256 of the matching file. This internal
path requires the one-minute window recipe, a named playback device and
one mixed track. It rejects a monitor binding, any other scope and custom
storage callbacks. Admission, Resume, prelaunch, supervision and replay
demand all use the same binding. Failure to load it leaves the capture
unqualified. The account catalog cannot replace a private receipt.

A loaded window model keeps the digest of the bytes read under the
protected-file lease. Check that identity again before launch and while
using the model. A replacement with the same numerical revision invalidates
the earlier session's authority. A writer, malformed file or removal also
blocks use. The [controlled checks](research/capture-presentation.md#isolated-window-admission-on-e648456)
use synthetic evidence and cannot authorize a production capture.

The window receipt wraps the original measurement and two SHA-256 digests
binding the normalized arguments and audio endpoint. The measured scope also
binds the source type, exporter, duration, fixed output canvas and 48 kHz
stereo float input. Only the session path, pipe, clock epoch and selected handle
vary between launches. The live encoder still receives the actual verified
handle. Admission checks settings and volumes, then checks the prepared scope
before launch. Capture monitoring and replay demand recheck that source's
evidence. The [controlled window checks](../tests/window-capture.md) supply
no empirical terms for production.

Both launches check the actual client before and after storage admission.
An active session keeps its output canvas and original receipt across a
resize. A new session rechecks the client. A supported size without its own
evidence cannot launch. While the target is unavailable, an initial storage
check alone grants no permission to start acquisition.

Native v2 also verifies the normalized 1600 × 900 capture command, independent
recipe and model revision. For all six acquisitions and both outputs from
each, the recorded launch size must equal the decoded input size. Each
launch record binds its acquisition identity and raw command hash. See the
[geometry investigation](research/capture-presentation.md#separating-client-size-from-output-size)
for the earlier controlled mismatch.

The loader requires six distinct raw command hashes. These hashes cannot
authenticate source provenance. Before issuing a receipt, independently verify
each original command against its paired outputs, the selected window lifetime
and decoded motion evidence. Recompute the same normalized profile from all
six captures. Renaming or rehashing a monitor measurement is invalid.

### Production reservations

The production replay engine always joins the account-wide reservation ledger.
An accepted save must have numeric output/finalization demand. An unfinished
tail in the reference envelope reserves output at the full 1,000,000,000-byte
input-domain ceiling, plus a complete snapshot envelope: rounded input ceiling,
305 allocation units for per-file rounding, and 64 KiB rounded concat metadata.
This reserves capacity for empirical domain coverage; it does not predict an
arbitrary unfinished segment. Closed inputs must qualify again before copying
or export. If the tail is late, the selection exceeds the domain, or evidence
changes, the original accepted request fails truthfully with protected footage
retained. It is never silently moved, shortened to a later request or retried.

Allocated prefixes already affect caller-visible free space. The ledger charges
only remaining growth, sums same-volume obligations and keeps different volumes
independent. Capture reserves its own poll/stop allowance. The capture policy
excludes that same owner before applying its margin, avoiding a double charge.
Snapshot copies, concat and output/finalization join the same ledger. Native
identity, actual volume and allocation unit remain bound through materialization.
The native inventory reader reuses metadata handles for sealed snapshots and
the exact completed original chunks selected by an accepted save. It opens no
persistent original handles during pre-save capture maintenance. Every scan still
checks current namespace identity and reads actual allocation/EOF from the native
object; it never credits cached sizes. Unselected tails and volatile manifests
keep short leases. Original observers close before publication, followed by a
fresh storage check, and failure cleanup releases them before save completion.
Unknown custom filesystem providers retain their existing observation behavior.

The issue #83 candidate also retains one attribute-access handle for the main
output during an accepted save. Every observation matches fresh native directory
identity, volume, allocation unit and ordinary-file attributes before and after
a fresh handle-backed allocation/EOF query. Directory sizes supply no allocation
credit. Workspace files and other ledger owners retain their own observers.
Before publication, the candidate verifies the actual open validated read owner,
closes its metadata handle and directory pins, and performs fresh post-close
accounting through that existing read owner. It never disposes the borrowed
validation lease. Closure costs remain inside save latency and the unchanged
500 ms freshness limit; uncertain producer or observer closure retains claims.
Shutdown retries claim release only after confirmed closure. Custom providers
need a separate explicit native-output opt-in. This changed candidate still
requires exact-binary storage and actual-save qualification; earlier models and
passing tiny fixtures do not qualify it.

New admission and capture polling return a distinct busy result without waiting
for a competing ledger owner. Once a replay is accepted, snapshot/export claim
updates, producer sealing and release may retry transient lock contention for
up to 200 ms. Capture supervision retries a busy observation after 5 ms within
the same 500 ms freshness window; contention never refreshes its timestamp.
Persistent contention still fails work and retains uncertain claims and media.

A [window motion check](../tests/replay-output-demand.md#--replay-storage-contention)
runs only after the previous producer has closed. Its admission can overlap
a Save of the retained history. If the reservation lock is busy or the
ledger changes during sampling, the worker opens no reader and takes no
capacity credit. The next supervisor poll may check the original target,
profile, calibration and unreserved capacity again. A second consecutive
conflict reaches the storage hold. Other admission errors reach it
immediately. The stored reason identifies the window recovery storage
check and includes the cause. The previous producer has already closed.
A successful check or a newly attached producer resets this single
deferral. No active writer gains observation time and a new producer
still requires full launch admission.

Export checks storage and its model on a 200 ms start cadence through the actual
process adapter, including after capture stops. Scan work counts toward that
cadence instead of adding another 200 ms afterward. More than 500 ms since a successful
observation, lost capacity, withdrawal or peak exceedance fails the export;
the adapter stops only its owned child. No publication occurs before confirmed
producer absence and successful claim release. Unknown cleanup retains claims
and evidence. These checks cannot prevent an arbitrary external writer from
exhausting a disk between observations; native pressure/quota qualification
remains a separate requirement.

The issue #83 planning candidate forces the existing storage guard at entry and
successful exit of AAC expectation planning and source-picture proof assembly.
Within those two operations over immutable in-memory indexes, a 100 ms start
cadence avoids repeating filesystem observations for every source chunk. Skips
renew no storage evidence; the existing 500 ms freshness failure remains active.
The forced boundaries invoke the existing callback; its separate numeric
observation scheduling still applies, including coalescing below 100 ms.
Input I/O, output growth, workspace, producer, validation and publication checks
retain their existing paths. Persistent planning-time faults must fail at a due
or exit check before a writer transition. This does not promise to observe an
external alias that appears and disappears entirely during pure CPU planning.
The candidate requires measured integration and exact-binary qualification;
component controls do not establish ordinary-worker save latency.

Verified executable loading, process creation/job assignment and durable producer
callbacks can block. The adapter owns and joins each such operation while its
caller continues the same real storage checks. A failed check still waits for
an in-flight creation to yield its actual child handle before owned cleanup;
it never releases the executable lease or reports absence for an orphaned launch.
This preserves observation coverage through startup without widening500ms.

Capture retirement contains metadata/diagnostic drain failures at the supervisor
boundary. It pauses acquisition, retains the affected session, records a storage
hold and still joins accepted saves before disposing their shared source/job.
A save's final publication or truthful failure remains its own outcome. Unknown
producer absence never becomes a successful closure merely because retirement
handled an exception. Window-source error cleanup uses the same boundary.

| Producer | Current integration | Outstanding obligation |
| --- | --- | --- |
| Replay acquisition | Qualified poll/stop growth, durable guard, actual job/worker proof | Fresh empirical qualification and active-worker acceptance |
| Accepted replay export | Input/copy/concat and output/finalization before acceptance; serial export; retained original endpoint/destination | Fresh saved-media proof for this exact consumer |
| Other profile workers | Same account-private ledger and actual-volume remaining growth | Native supported-volume/quota matrix |
| Queued replay requests | One active export and up to two FIFO waiters. Each waiter holds its own input and output growth claims and completed input identities. Promotion exchanges the same owner's claims under the writer lock. | [Issue 15](https://github.com/ju57/f10-recorder/issues/15): one active plus two waiting; each waiting request must reserve its worst required inputs/output at acceptance, preserve failed-predecessor coverage and release only its own future growth |
| Manual recording | No manual producer/Start API exists in this worker | [Issue 28](https://github.com/ju57/f10-recorder/issues/28), after strategy issue 27: join before acquisition and extend working/finalization claims before each new growth interval; do not reserve one replay window for an unlimited recording |
| Recovery writer | Retained files are counted; no repair producer is introduced here | [Issue 31](https://github.com/ju57/f10-recorder/issues/31): reserve separate scratch/output before starting, yield to capture/accepted work, preserve originals and release only owned temporary resources |
| Interrupted/legacy owner | A sealed worker/job proof can reconcile future growth only after both are absent | Unknown, unsealed or legacy obligations stay reserved; PID age or model installation cannot clear them |

Live queue qualification, manual recording and recovery still require separate evidence and acceptance. Issue 13 criteria 2–4 and G-STORE
remain open until their complete evidence and acceptance are mapped. The
verification collector may measure training sources without the production
ledger under its separately approved experiment budget; held-out sources join
the production coordinator and a task-private ledger without activating a model.

Focused checks live in [replay ownership](../tests/replay-ownership.md),
[output admission](../tests/replay-output-demand.md) and
[test effects](../tests/test-effects.md). Machine receipts and models stay under
ignored `artifacts/`.

Calibration startup failures retain an immutable engine/audio/progress/segment
health snapshot before shutdown. The controlled source requires the local
unlocked desktop, observes display-on and temporarily requests display/system
availability on its fixture thread, restoring that thread's prior flags on exit.
These verification-only measures do not change installed-worker power behavior,
the acquisition clock, the15second capture guard or the500ms storage gate. A
short acquisition diagnostic can establish startup availability; it cannot
qualify a storage model or replace the complete recording/held-out evidence.
