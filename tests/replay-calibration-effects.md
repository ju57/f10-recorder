# Replay calibration launch effects and plan bounds

This page owns detailed calibration/continuation effects formerly listed in
[test-effects.md](test-effects.md). It preserves the declared routes and their
plan-specific cohorts, including failed/replacement attempts. These are not
interchangeable default budgets or new execution authorization. A route runs only
within its applicable reviewed plan and current-task authorization.

Use [storage admission](../docs/storage-admission.md) for the capacity-policy
candidate and duration-specific calibration rules, and
[experiment admission](experiment-contract.md#before-new-recordings) to assess
retained evidence before new collection. Explicit historical 500 ms observation
contracts below do not qualify the candidate's 2,000 ms coverage horizon.
The prospective/replacement bounds retain their original failed-attempt charges;
choose the exact applicable plan rather than combining numbers from different
cohorts. Current completion state belongs to the owning issue.


## Recording authorization

Follow [recording permission](../docs/agents/issue-tracker.md#recording-permission)
before each live batch or retry. Check source permissions, restrictions, independent plan review,
resource authority and the user's availability for disruptive steps first.
The [verification planner](../tools/verification-plan/README.md), preparation
and `PREFLIGHT.json` cannot establish those facts.

For final calibration, including the selected-window owner, keep a private
`current-authorization.json` beside the reviewed plan (UTF-8, at most 8 KiB).
Preserve the record and review evidence with the attempt. Use one authority.

- **Manual.** Keep the actual nonblank `questionItemId` and approval time.
  Leave `executor` and the process pin absent.
- **Assigned executor.** Use only when [current authority](../docs/agents/issue-tracker.md#verify-permission)
  covers this plan under the assignment. If batch approval is required,
  use the manual route above. Otherwise omit `questionItemId` and verify
  [ownership](../docs/agents/issue-tracker.md#scope-and-ownership) and holds.
  Record the following seven fields in an `executor` object.

| Field | Verified value |
| --- | --- |
| `role` | `executor` |
| `assignmentRef` | Reference to the actual execution assignment in the private task record |
| `runId` | Current owner's unique run |
| `reviewRef` | Reference to the independent review of this exact plan |
| `sources` | `selected-window+system-audio` for window cohorts, otherwise `primary-monitor+system-audio` |
| `holdsClear` | Boolean true only after checking current restrictions and holds |
| `verifiedUtc` | UTC time of this check, at or after `approvedUtc` and within 15 minutes of launch |

Both routes bind the same top-level fields. Set `approvedPlanSha256` to the
uppercase SHA-256 of the final plan bytes and `approvedCaptures` to its
`plan.Order` length. Use `approvedUtc` for the actual release time (UTC
with a trailing `Z`, at most 15 minutes old for five-minute storage C00).
Use the same UTC format for `verifiedUtc`. Preserve the original
`originalPurposeDeadlineUtc` string. Bind `aggregatePromisesBytes`,
`approvedAggregateEarlyBytes` and `approvedAggregateHardBytes` to the plan's
`aggregatePromiseBytes`, `proposedAggregateEarlyBytes` and
`proposedAggregateHardBytes` respectively. Keep `minimumFreeBytes` at
60,000,000,000 and all stricter plan limits in force.

For an executor launch, compute the uppercase SHA-256 of the verified record
bytes **before** handing them to the controller. Write those exact bytes once
and pass that digest as `F10_TEST_EXECUTOR_AUTHORIZATION_SHA256` only in the
launch process environment. Never derive it automatically from an existing
file, persist it in a profile or include private grant material. The digest
binds the controller and helper to the operator's reviewed bytes. Only the
operator can verify the assignment and current chat restrictions. Stop on
any change, expiry or unknown scope. Preserve the original deadlines.

### Paired confirmation

The [v10 two-operation owner](test-effects.md#same-c00-v10-offline-controls-and-held-plan)
requires the separately approved invariant manifest and the actual
`approval-release.json`. For **both** C00 routes, copy the release's
`invariantManifestSha256` and `approvedUtc` (including the trailing `Z`)
into the authorization record. Use its real `questionItemId` as follows.

- For manual C00, keep that value in `questionItemId`.
- For executor C00, set `invariantApprovalId` to that value and omit
  `questionItemId`. The executor record covers only the recording.

Use the owner for this pair. After validating the conditional template it
passes the exact release digest to its C00 child as
`F10_TEST_CONFIRMATION_RELEASE_SHA256`. The helper checks the file, digest,
approval identity, plan, manifest and clock before device access.
Retained media needs a separate manual release with zero captures,
its own plan hash, approval ID, UTC time and invariant manifest hash.
Neither route grants microphone input, lifts a hold, restarts a failed
operation or replaces foreground handoffs.

The historical v9 pair cannot run. Its v1 owner and the managed preflight
require incompatible controllers. Do not retry it with a new approval.
Standalone v9 keeps its original manual route. The separate five-minute
storage owner keeps its own contract.

Offline checks use `--replay-duration-admission-checks` for in-memory
authorization controls. Both six-run window cohorts, including Native
1600 × 900, and the single recovery case must accept the selected-window
scope and reject the monitor scope. Use the [pure confirmation checks](test-effects.md#static-confirmation-tooling-and-pure-ci-regressions)
for controller bindings. These check record validation in isolation.
They do not establish that a complete plan can launch or exercise live sources.

## Launch effects

Fresh composite qualification/rehearsal can explicitly bind a collector handle
budget of49,152 in its hashed `resources.json`; absent declarations retain32,768
and other values reject. This bounds the experiment helper's readonly historical
leases, not the recorder worker. Both controllers and the full-size rehearsal
use that declaration. The768MiB RAM ceiling, file/directory limits,500ms storage
freshness and old-run recovery validator remain unchanged. Fresh accounting,
rehearsal and independent admission review are still required before capture.

The composite `controller-release` preparation option uses the existing bounded
pre-capture foreground handoff and additionally waits for a response matching a
fresh nonce, fixture process, window and case. Finish Computer Use permission and
activation calls before atomically writing `foreground-handoff-release.json` from
the challenge in `foreground-handoff-ready.json`. Foreground alone cannot start
capture in this mode. The same owner/visibility/foreground, health and 60-second
handoff limits apply; the 330-second acquisition clock starts afterward, within
the whole experiment deadline. Do not call Computer Use during capture or saving.
This qualification-only gate changes no product capture or publication behavior.

The explicit composite training-continuation route reuses only two completed,
independently inspected pairs for unchanged recorder/engine bytes. Its reviewed
fresh four-recording admission charges the prior failed attempt, processes,
elapsed/offline time and native retained allocation. The metadata-only
`--replay-composite-continuation-checks` route reads bound reports, existing raw
source samples and final-file native metadata; it launches no media process,
captures nothing and changes no normal profile, catalog or startup state.
All subsequent recordings still require the owned pattern foreground. The
composite collector keeps capture active through primary completion and fails
at its acquisition deadline; its qualification-only extra output reader is not
used in ordinary-worker latency measurements.

### --replay-calibration-production-prepare

`--replay-calibration-production-prepare <plan> <engine-root> <fresh-root> <phase>`
freezes a coherent self-contained production package and its exact Windows/Core
libraries. Preparation reads display/audio endpoint metadata and runs tiny
archive/alias/profile controls; it acquires no media and launches no child.
The separate reviewed `tests/replay-calibration.ps1` plan runs six new sources
in T01/T02/T03/H02/H01/H03 order, with primary-display pixels, default-system-audio
loopback, quiet chirp playback and the owned fullscreen fixture. It freezes a new
model after T03 and never refits held-out observations or imports the old model.
Qualification storage must match the unchanged production cache/output volume.

This production phase retains18 acquisitions/160 media-helper charges, including
the wrong-working-directory launch and a fixture-argument rejection before
capture. It charges preparer161 and plans31 further children (collector and
five per source), to192 within a210 ceiling and24 acquisitions. Four completed
engine controls from the failed attempt are hash-bound and reused against the
same frozen product/engine. The actual fixture parser is checked for all six
labels, both handoff forms and malformed inputs before capture.
All old D: evidence and the isolated C: evidence are charged under60GB cap/58GB
stop,60GB caller-free floors on both volumes,36GB retained evidence,40960 files,
4096 directories and1GiB outside-build allowance. It retains16200 prior wall
seconds and1200 offline seconds; one new7200-second phase has an absolute
deadline and4200-second full-schedule reserve, with2700 cumulative offline
seconds. There are no short warm-up exports in this six-main-source calibration.
All500ms active guards remain through encoding/full runtime decode. Raw inputs
and MP4 aliases use native snapshots/hardlinks; source-growth observations are
persisted before inspection and final allocation is measured after metadata
release. Failed attempts remain failed and retained. The capture plan performs
no account catalog activation, installation, startup or preferences changes.

A production partial-training continuation may retain only the unchanged complete
T01/T02 samples from that same package and C: volume, then acquire T03/H02/H01/H03.
It checks the original sample/process/lineage/audio/growth receipts and binds both
observation traces; no prior model or held-out observation is imported. The first
new model freezes after T03 using all three original training hashes. This route
carries20 acquisitions/173 helpers plus preparer174 and21 planned children
(195 within210;24 acquisitions),1240 prior offline seconds and a2820-second
whole-schedule reserve within the unchanged23:26–01:26 phase. It makes one normal
ShowWindow/SetForegroundWindow request on each verified owned fixture before
acquisition, records the request result separately, and still requires actual
foreground/ownership/visibility. No injected input or foreground-policy bypass
is used. A refused request blocks capture; no failed source is repaired into a
passing sample.

The issue14 native continuation can reuse the three independently completed
training samples and their unchanged frozen model, then acquire only H02/H01/H03.
Its separate reviewed admission retains all prior failures, acquisition/process
charges and elapsed phase time; an explicit user pause is recorded separately
from one new bounded phase. The prospective plan binds original/pause receipts,
consumer/engine hashes, current environment and an absolute launch/deadline.
Preparation runs tiny completed-file/archive/snapshot-identity/alias controls and
resource/time rejection checks, with no media children or acquisition. Execution
still needs current-task approval for the complete cumulative bounds.

The continuation uses the ordinary native snapshot reader and keeps the500ms
active observation rule through full runtime validation. Completed raw inputs
are archived by hardlink before pruning. A copied snapshot aborts before encoding
and prevents the next acquisition. MP4 aliases are charged by physical identity
and all output metadata handles close before final allocation is measured. The
ordinary worker's validation hook preserves a failed validation partial; an
encoder failure before that hook can still remove its temporary partial during
ordinary cleanup. This limitation must be disclosed in its reviewed plan and
approval; sources, receipts and prior evidence remain retained. No account model
activation or installed-state change occurs.

A final-worker continuation may retain the three training and two complete
held-out sources, then acquire only H03. Its preparer also reproduces an exclusive
storage-latch read conflict with tiny private files and checks ordinary
coordinator status observations and normal claim retirement. During live work
the observer uses worker protocol metrics; an independent durable-latch read is
deferred until the worker and host have joined. The final guard must be clear
before qualification. The failed attempts remain failed and retained.

The shutdown/notice correction's prospective qualification retains774reserved
children plus32fresh(806),51historical roots/16GBretained,80GBaggregatecap/
78.5GBstop/60GBcallerfloor,36864files/768directories and5GBoutside allowance.
Cumulative wall/offline ceilings are115000/85000seconds; all prior failed costs
remain charged.500msactive observation and no held-out refit remain mandatory.
This support does not start a recording or activate a model. Exact fresh plan,
geometry/allocation controls, source review and unchanged consumer bindings
must pass before execution; no automatic batch retry is introduced.

The reviewed correction's prospective replacement carries674reserved children
plus32fresh (706); a separately admitted14-child ordinary-worker ceiling reaches
720. Its exact resource case uses80GBaggregate cap/78.5GBstop,60GBcaller floor,
100000cumulative wall/74000offline seconds,46retained roots/16GBretained,
36864files/640directories and3.2GBoutside allowance. Retired C: media stays
retired; retained D: rehearsal files and small historical evidence still count.
Old ceilings/receipts are unchanged. The500msactive observation/no-refit
requirements are unchanged; this route does not authorize automatic batch retries.
The user-authorized foreground-loss replacement conservatively carries706prior
children plus32fresh (738), retains the failed source as a47th root, and keeps
the same byte/time/observation limits. Later native14/physical8 reach760.

The host Resume correction's exact replacement boundary carries622reserved
children plus32fresh (654), including the independent8-child physical disk
fixture, and allows43retained roots/160GBretained. Cumulative bounds are192GBcap/
190.5GBstop,60GBcaller floor,86400wall/61200offline seconds,36864files/640dirs
and2.2GBoutside. Immutable historical leases, full pre/post hashes, unchanged
500msactive observations, six-source/no-refit requirements and finite native/
closure reserves remain mandatory. This admission support does not start media.

### --replay-calibration-frozen-history-checks

`--replay-calibration-frozen-history-checks <fresh-root>` uses tiny native files,
data-read/share-read leases and synchronous kernel change notifications. It
checks historical/current hardlink deduplication, denied historical writes and
deletion, fresh mutable-current allocation, detected namespace changes, existing
writer rejection and handle cleanup. No process, capture, audio, UI or model
action runs. Eight native/protection/integration controls run; they do not make a
media attempt eligible or qualified.

Archive admission also records at most32 detailed subtree notifications across
at most35 declared retained roots (16KiB per watcher), using the same0x11f
filter as the native guard. These supplemental observers close before the
fixture/capture boundary. Events, watcher errors and overflow reject admission;
the existing native leases and sticky invalidation remain in force. Reports are
bounded under128KiB and stay in the fresh experiment root. An empty report cannot
explain or clear an earlier failed snapshot.

A fresh exact 577-child boundary carries all 545 previous reserved children,
39 retained roots and the same 168 GB / 166.5 GB stop, 60 GB floor, 72,000 wall /
50,400 offline seconds, 32,768 files / 576 directories and 2.2 GB outside bounds.
This full replacement freezes historical data with native read leases and sticky
subtree change notifications, charges its fresh native allocation baseline on
every live scan and checks actual caller-free space per volume. Current writes
are still observed natively under the unchanged 500 ms rule. Pre/post full hashes
remain required; historical mutation or monitor failure aborts qualification.

Composite qualification explicitly opts its known-native retention provider into
that same sealed-snapshot handle reader; fresh allocation/EOF and namespace
checks remain active. Custom fault providers keep their own observation methods
unless explicitly opted in. The qualification caller uses completion-plus-250 ms
maintenance, with separate 100 ms source/foreground deadlines, a fresh source
check immediately before the save press, bounded success/failure interval traces
and unchanged 500 ms storage checks. `--replay-maintenance-cadence-checks` uses a
fake monotonic clock only; it opens no device, starts no child and writes no file.

Fresh complete composite cohorts require the same measured outside baseline as
continuations: at most 9 GB native baseline plus 1 GB forward growth, and at most
30 GB retained history, within the unchanged 64 GB hard/62.5 GB stop/60 GB free
limits. The earlier 24 GB/1 GB complete-cohort shape is rejected; its expired
admissions cannot be reused. Freeze a newly reviewed plan and qualify the exact
candidate before any catalog or ordinary-save claim.

The sealed-snapshot correction's full replacement boundary carries 481 previous
children plus 32 new (513), 168 GB cap / 166.5 GB stop, 60 GB caller-free floor,
64,800 cumulative wall seconds / 46,800 offline seconds, at most 37 retained
roots / 144 GB, 32,768 files / 576 directories, and 2.2 GB outside builds.
This is a finite six-source run with unchanged 500 ms observation and no-refit
requirements. The outer admission also reserves preflight, closure and subsequent
native verification; these limits do not themselves start a recording.

After the pre-T02 operator coordination timeout, an exact replacement may carry
513 previous reserved children plus 32 new (545), at most 38 retained roots,
72,000 cumulative wall seconds and 50,400 offline seconds. Other storage,
geometry, foreground and numerical limits above remain unchanged. The full
previous one-shot ceiling stays charged even though only T01 was acquired.
The prospective admission binds the external coordinator and its nonmedia
controls; it waits for ready events and completes normal fixture activation
before bootstrap, with no UI calls during capture and no automatic batch retry.

An explicitly admitted continuation may retain four independently completed
T01/T02/T03/H02 sources from a foreground-only failed attempt, then acquire H01
and H03 against the exact unchanged frozen model and consumer. The original
attempt stays failed. Qualification binds both raw observation traces and all
six original source receipts; the final audit checks eight exports, decodes and
archives across their actual roots. No sample is rewritten or refitted.
This continuation carries423prior children plus8new (431),144GB/142.5GBstop,
780wall/480offline minutes,29retained roots/124GBretained and unchanged24576file,
448directory,2GBoutside and60GBcaller-floor limits. Whole controller1800seconds,
preflight360/closure360 and240offline plus720verification are reserved.
`--replay-calibration-continuation-checks <plan>` starts no child or media;
it rejects changed budgets, missing source provenance and nested output roots.
Operator launch markers coordinate normal activation of the owned fixture;
the existing10second foreground admission and500msactive limit remain.
An activation-complete marker must arrive before capture bootstrap, within a
separate10second operator handoff. No activation is performed during capture.
One preservation-audited stopped continuation may be carried with its full8child
charge:431prior+8new=439,30retained roots,810wall/510offline minutes. All byte,
file,foreground,500ms,no-refit and normal-exit constraints remain unchanged.

Export lifecycle work (verified lease, process creation/job assignment and
producer callbacks) now runs as an owned, joined operation while the caller
continues real storage observations. No timestamp is refreshed without the
existing storage check; the500ms freshness gate stays unchanged. Guard failure
joins an in-flight launch before cleanup so its child handle cannot be orphaned.
The CPU startup control holds a seal callback600ms while observations continue;
the negative blocks an actual observation600ms after launch and requires failure
with confirmed owned-child absence. Each still starts one tiny CPU/null-output
child, no desktop/audio/GPU/model or user-state action.

The bounded lifecycle correction replacement carries310conservative children
plus32fresh (342full-batch ceiling),112GB/110.5GBstop,600wall/360offline minutes,
24retained roots/92GBretained,20480files/320directories and2GBoutside allowance.
The fresh wrapper additionally budgets its actual240second preflight and300second
closure. All finite-source,500msactive,60GBcaller floor, no-refit and normal-exit
requirements remain. Later ordinary-worker/physical checks have their own exact
admissions; neither a prior qualified model nor a software numeric control is
qualification for changed consumer DLLs.

The foreground-loss replacement preserves the failed batch and charges all342
prior children plus32fresh (374ceiling),128GB/126.5GBstop,660wall/420offline
minutes,25retained roots/106GBretained,21504files/352directories and2GBoutside
allowance. Actual wrapper preflight/closure reserves are300/300seconds.
It still requires six new independent sources and three held-out cases without
refitting. A foreground interruption invalidates its source; the collector now
records the actual foreground owner/window identity before normal owned shutdown.
These are collector/resource changes only. Exact already-frozen product DLLs may
be referenced without rebuilding them, with every helper/source/consumer binding
declared in the fresh admission. No failed source becomes a passing sample.
The observer normalizes each leaf path once before retained-root matching and
caches its current-root prefix; every live-handle allocation/EOF refresh remains.

The export-cadence correction preserves391prior children plus32fresh (423ceiling),
144GB/142.5GBstop,780wall/480offline minutes,28retained roots/124GBretained,
24576files/448directories and2GBoutside allowance. Its wrapper reserves360seconds
each for preflight and closure. Six new sources,three heldout,no refit,500msactive
observations and the60GBcaller floor remain mandatory.

### --replay-calibration-capture-evidence-checks

`--replay-calibration-capture-evidence-checks <fresh-root>` reproduces duplicate
legacy success-only exit hashes and checks six distinct capture PID/start/session
receipts plus rejection of missing/non-UTC/relative identity. Controlled values
and tiny JSON only; no process, engine, capture/audio/GPU, UI, model or user state.
The collector binds actual owned PID/start/session before acquisition checks,
persists each per-source qualification (including measured poll/stop growth),
and writes the complete source/observation inputs before final validation.

The288-child closure-evidence replacement carries256spent plus32fresh,
112GB/110.5GBstop,480wall/270offline minutes,17retained roots/72GBretained,
16,384files/224directories and1.4GBoutside allowance. All source,500ms active,
60GBcaller floor, no-refit and normal-closure requirements remain unchanged.
The failed prior full batch is retained and supplies no qualified model.

### --replay-calibration-engine-lease-checks

`--replay-calibration-engine-lease-checks <fresh-root> <approved-engine-root>`
verifies the existing private engine read-only, including denial of a competing
write handle without writing bytes, path mismatch and disposed-lease rejection.
It starts no child or media. `--replay-calibration-export-startup-checks` and
`--replay-calibration-export-stale-checks` take those same arguments and each
start one bounded1.5second16x16 CPU color/null-output engine child. Controlled
producer callbacks exercise the actual export adapter: ordinary lifecycle work
must retain500ms storage continuity and a600ms delay must fail with confirmed
owned-child absence. Neither route captures desktop/audio or uses a GPU/window.
`--replay-calibration-export-snapshot-checks` adds300tiny nonmedia input fixtures
and two bounded CPU children through the actual native snapshot, ledger, cache
and guarded export. Its2KiB published stand-in is not playable or qualified media.
`--replay-calibration-export-context-checks <fresh-root> <approved-engine-root>
<context-plan> <sha256>` adds hash-bound retained-root storage observation,
initializing metadata before producers, as the full calibration route does.
These checks never provision an engine or activate a model, change preferences,
write startup state or establish empirical recording qualification.

### --replay-calibration-fixture-publication-checks

`--replay-calibration-fixture-publication-checks <fresh-root>` reproduces the
native legacy file-exists-before-writer-close failure, then verifies40complete
flush/close/rename readiness publications while the actual native sampler runs.
Pending/final readiness names use fresh anchored directory metadata without leaf
handles that conflict with publication or rename. Complete JSON is bounded to4KiB;
malformed/oversized data fails. Tiny JSON only, no child, window, wake request,
engine, capture/audio, GPU, settings/startup or catalog action. The fixture's UI
exceptions propagate to its bounded failure receipt rather than a modal dialog.

### --replay-calibration-startup-checks

`--replay-calibration-startup-checks <fresh-root>` checks immutable capture-health
snapshots, the unchanged15second progress/segment guards, local unlocked desktop
admission, injected wake-request acquisition/restoration and actual native
sampler enforcement of private-source and retained-data byte caps for native and
mixed Windows separators, plus canonical buffer-escape rejection. It writes256KiB of ordinary
dummy data and starts no child, engine, audio, GPU, visible/hidden window or
actual wake request. This is not evidence of live source availability.

### --replay-calibration-startup-sampler

`--replay-calibration-startup-sampler <fresh-root> <plan> <sha256>` uses the
prospective nonmedia sampler control below with the separately reviewed two-child
startup resource boundary. It validates the original111spent/12root/90offline-minute
contract or the proposed113spent/13root/100offline-minute correction, then uses
the same tiny metadata fixtures and actual native sampler. It starts no media,
child, audio, GPU, wake request or UI and grants no recording authority.

### --replay-calibration-desktop-observe

`--replay-calibration-desktop-observe <fresh-root>` receives display-state
notifications for one second through one hidden message window and reads the
current console/input desktop and idle metadata. It does not inject input, wake
the display, acquire audio/video, start a child or change any preferences.

### --replay-calibration-startup

`--replay-calibration-startup <plan.json> <sha256>` is a separately admitted,
hash-bound two-child diagnostic: one controlled motion fixture and one actual
primary-monitor/system-audio/NVENC capture, no microphone. It plays the quiet
calibration chirp. The fixture temporarily requests display/system availability
on its owning thread and restores prior execution flags on exit; it changes no
power scheme or display/audio/vendor preference. It requires the local unlocked
Default desktop and an observed display-on notification before source admission.
The75second total ceiling includes cleanup; acquisition is admitted only while
the source remains foreground, within the existing15second health guard. Success
requires8seconds of progress,120encoded frames,5completed segments, normal owned
exits and empty capture diagnostics. Fresh native storage sampling retains the
100ms nominal/500ms active gate,128MiB source cap with120MiB early stop,60GB caller
floor plus reserves and carried-forward cumulative limits. Failures preserve
health/audio/exit/progress ages before cleanup. No export, decoder, model fit,
qualification, account-catalog activation or automatic retry occurs. Preview the
task-specific launcher before authorized execution; this route is not calibration.

### --replay-calibration-prospective-sampler

`--replay-calibration-prospective-sampler <fresh-root> <plan> <sha256>` verifies
the exact prospective plan's retained roots and expanded metadata envelope.
It creates tiny files and enough empty directories to reach the prospective
plan's file/directory envelope, including 350 mutable chunk names. The proposed
137-child replacement covers 10,240 files and 160 directories. Initial
dummy bytes stay below 4 MiB; subsequent writes stay below 2 MiB. It uses the
real native inventory/sampler, preserves fixtures and retained roots, and starts
no child, engine, capture, audio, GPU, UI or catalog action. Its 500 ms gate is
metadata observer evidence, not full-size workflow or hardware qualification.
Media compression/sparse checks consume the fresh attributes from that same
anchored native directory enumeration; payload allocation/EOF is still queried
through native leaf handles. No allocation or attribute values are cached.

Fresh calibration admission also supports the256-child export-lifecycle
correction under standing authorization:224conservatively charged plus32fresh,
96GB/94.5GBstop,390wall/210offline minutes,16retained roots/56GBretained,
12,288files/192directories and1.2GBoutside allowance. All source,500ms active,
60GBcaller-floor and full preflight/closure bounds remain enforced. Each failed
batch is retained; corrections require a fresh prospective one-shot plan.

Fresh calibration admission supports the historical 108-child contract and a
179-child readiness-publication correction under the user's standing issue13
authorization:147conservatively charged plus32fresh,84GB/82.5GBstop,300wall/
150offline minutes,15retained roots,44GBretained and1.2GBoutside allowance;
10,240files/160directories and all active/source thresholds stay unchanged.
Each replacement still needs a fresh frozen plan and verified bounds; standing
authorization does not replay or erase a failed batch. Earlier profiles include a
proposed147-child full replacement after the successful startup diagnostic:
115conservatively spent plus32fresh,84GB/82.5GBstop,300wall minutes and140offline
minutes,14retained roots,10,240files/160directories,44GBretained and1.1GBoutside.
Its fresh150second preflight/240second closure reserve is checked with the full
900second offline-stage ceiling and4200second wall envelope. Resource controls
do not grant execution permission; execution needs task authorization. Other
historical supported admission boundaries include a
proposed replacement of 115 cumulative children, 72 GB, 195 minutes, 8,192 files,
128 directories, 4,500 offline seconds and a 34 GB retained evidence envelope.
The replacement reserves 900 seconds for all offline stages plus 180 seconds
for preflight and retained-output/preservation verification before capture.
Its outside-root build/control allowance is 1.1 GB, charged in the observer's
aggregate on every scan; prior contracts retain their original 1 GB allowance.
After the failed115-child batch, a proposed137-child contract carries105spent
children plus32fresh,84GB total/82.5GB stop,240wall/90offline minutes,44GB retained,
and the same1.1GB outside allowance. Its900offline stage seconds plus210seconds
for90second preflight/120second closeout must fit before capture. Numerical
safety thresholds and reference recipes are unchanged. Preparation/controls
grant no recording authorization or automatic retry.
Preparation, resource controls and preview grant no execution authorization.
The three held-out sources use the production coordinator/export guard and a
task-private shared ledger; two must exercise unfinished-tail envelope admission.
Training remains explicitly unqualified measurement under experiment limits.

### tests/replay-rehearsal.ps1

`tests/replay-rehearsal.ps1` previews its caller-named hashed plan by default.
Explicit `-Run` launches one hidden bounded nonmedia controller, with no nested
child or engine/GPU/capture/audio/UI/profile/startup/vendor route. It writes six
310-file930MB ordinary dummy sources, full real fallback copies, eight growing
dummy outputs and verified TAR snapshots. It uses the collection sampler with
the approved64GB/46-child/9000-second contract (no new media child),60GB caller
floor,100ms nominal/500ms active gate and1800-second offline allowance. It
performs full-size capacity, offline650ms acceptance and active650ms rejection
controls, then archives/readbacks new dummy data before retiring only verified
dummy duplicates. Outer controller deadline1805seconds, diagnostics128KiB.
Historical data is read-only; failures remain retained. Preview before running.

### --replay-calibration-foreground-checks

`--replay-calibration-foreground-checks` uses injected readiness/clock/health
delegates and tiny metadata directories. It checks bounded focus admission,
fixture exit, clock/health rejection and historical/proposed resource exact-fit
boundaries, including 115 children, full wall/offline/verification time and the
outside allocation allowance. One-byte/time/count overruns and integer overflow
reject before execution.
It opens no window, injects no input and starts no child, sound, engine or capture.
Actual capture still requires the task-owned visible window to be foreground.
Its10-second wait permits a user click and remains within source setup's330seconds.
The separate composite `manual-handoff` preparation explicitly adds up to180seconds
of operator wait before each acquisition, then applies the unchanged10-second
foreground proof. Its fixture has a525-second lifetime from creation, covering
the180-second handoff,330-second acquisition and15seconds of startup;
the moving barcode divides animation ticks by a lifetime-derived integer so
the complete fixture remains within the unchanged25,000-ID lineage range.
The timer also enforces the derived finite animation-frame ceiling; texture
motion/cuts, seed/complement checks and sampled ID progression remain required.
acquisition remains330seconds after handoff and the whole5400-second limit
includes all waits. Its pure controls cover late handoff, timeout, owner loss
and rejection of this new mode by historical/non-composite admissions.
The51-child replacement and later57-child/56-directory replacement are proposals
requiring separate resource approval. The latter retains the new failed media
root, caps old retained data at24GB and provisions2GB per-case output allocation
inside the same64GB aggregate. Source remains1GB and active sampling remains500ms.
The previously approved46-child plan/runtime is preserved unchanged.

### --replay-calibration-inspect-existing

`--replay-calibration-inspect-existing <plan> <sha256>` is a separate offline
correction check of exactly two hash-bound retained T02 short MP4s. It creates
fresh owned raw/JSON evidence, never overwrites the original failed evidence,
and runs at most two20-second CPU decode children inside60seconds. It checks
three ascending frame positions within the actual rounded duration, full decode,
barcodes/complements, pictures and non-silent stereo audio. It plays no audio,
shows no window, captures nothing and activates no model. The original failed
batch stays failed. Preview exact engine/input/runtime/root hashes before launch;
the route requires the remaining57-child/9000wall/1800offline allowance to fit.

Positive tiny dummy payloads explicitly reserve an ordinary data cluster,
avoiding NTFS resident-file allocation without weakening allocation checks.
The final nonmedia archive uses lossless Brotli-compressed TAR, full decompressed
member/hash/native-identity readback and the same duplicate-retirement checks.
Raw dummy source/copy/output byte sizes remain unchanged. Compression occurs
only after producers stop, inside the admitted offline phase; failed attempts
stay failed and are retained. Small controls cover the tiny allocation and a
repeated1MiB block's compressed full readback before originals are retired.

### --replay-calibration-close-dummy-checks

`--replay-calibration-close-dummy-checks` uses tiny owned dummy archives to check
readback, historical-media rejection, charged-root admission and collision-safe
appending to existing owned evidence. The separate hash-bound closure route
archives only one or two explicitly named stopped nonmedia roots, verifies full
readback/native identities before retiring their duplicates, and preserves prior
receipts. It cannot accept historical media receipts. It has no recording path.
An explicit compressed-closure plan uses the same full decompressed member and
native-identity checks and retains the original failed receipts byte-for-byte.
