# Windows + NVIDIA beta qualification plan

This plan specifies the prospective trial designs for G-MATRIX. ju57 approved a single test target
for this qualification cycle on 2 December 2026. Use the reference desktop with its current x64
Windows 11 Pro 25H2 installation. ju57 is its sole live-session controller. Defer laptops, other
hosts and other Windows versions or editions to a later cycle. The deferred beta coverage stays
open in G-MATRIX. Observer calibration, candidate identity and exact run admissions are pending.
Collection requires authorization for the declared effects.
[Issue #52](https://github.com/ju57/f10-recorder/issues/52) ·
[Accepted gates](../docs/beta-spec.md#accepted-numerical-gates) ·
[Published ticket context](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/beta-implementation-tickets.md#published-ticket-graph)

## Platform and ownership

The proposed image targets use November 2026 security servicing, including the later November
out-of-band update for Windows 10. The reference route uses x64. Record the installed full build
and UBR, edition, servicing channel, KB, architecture and any ESU entitlement. Review lifecycle,
servicing and patch availability again before sealing the candidate. A different servicing revision
needs a plan amendment and an applicability review before measurement.
[Windows 11 lifecycle and builds](https://learn.microsoft.com/en-us/windows/release-health/windows11-release-information)
· [Windows 10 builds](https://learn.microsoft.com/en-us/windows/release-health/release-information)
· [Windows 10 organizational ESU](https://learn.microsoft.com/en-us/windows/whats-new/extended-security-updates)
· [Windows 10 consumer ESU](https://www.microsoft.com/windows/extended-security-updates)

| Platform ID | Proposed build | Editions and channel | Disposition |
| --- | --- | --- | --- |
| W11-26H2 | 26300.9974 / KB5132061 | General Availability, Home, Pro, Pro Education, Pro for Workstations, Enterprise and Education | Planned separately. Hosts pending. |
| W11-25H2 | 26200.9974 / KB5132061 | General Availability: Home, Pro, Pro Education, Pro for Workstations, Enterprise, Education | The Pro row is the proposed reference desktop target. Remaining editions, candidate admission and exact session are pending. |
| W11-24H2 | 26100.9974 / KB5132061 | General Availability, Enterprise and Education | Planned separately. Hosts pending. Home, Pro, Pro Education and Pro for Workstations reached end of servicing. |
| W11-26H2-IOT, W11-25H2-IOT, W11-24H2-IOT | Corresponding General Availability build above | IoT Enterprise per version | Open pending available images, licensed devices and a supported native capture topology. |
| W11-26H2-MS, W11-25H2-MS, W11-24H2-MS | Corresponding General Availability build above | Enterprise multi-session per version | Open pending an eligible deployment and a supported native capture topology. |
| W11-24H2-LTSC, W11-24H2-IOT-LTSC | 26100.9974 / KB5132061 | Enterprise LTSC 2024, IoT Enterprise LTSC 2024 | Separate planned rows. Eligible hosts and images pending. |
| W11-26H1 | 28000.3501 / KB5132059 | General Availability, Home, Pro, Pro Education, Pro for Workstations, Enterprise, Education and Enterprise multi-session | Applicability pending for each offered edition on supported OEM hardware. Confirm architecture, candidate and NVIDIA capture path. Microsoft excludes IoT Enterprise for this version. |
| W11-23H2 | — | General Availability, all editions | Outside current servicing. |
| W10-22H2-ESU-C | 19045.7850 / KB5136493 | Consumer ESU for Home, Pro, Pro Education and Pro for Workstations | Separate planned editions. Hosts, individual entitlement and image availability pending. |
| W10-22H2-ESU-O | 19045.7850 / KB5136493 | Organizational ESU for Pro, Pro Education, Pro for Workstations, Enterprise and Education | Separate planned editions where entitlement applies. Hosts and active entitlements pending. |
| W10-22H2-ESU-IOT, W10-22H2-ESU-MS | 19045.7850 / KB5136493 | IoT Enterprise and Enterprise multi-session | Open pending edition-specific ESU eligibility, entitlement and supported native capture topology. |
| W10-22H2 without ESU, W10-LTSC/LTSB | — | General Availability without active ESU, or earlier LTSC/LTSB versions | Outside the Q59 Windows 10 22H2 ESU target. |

Microsoft supplies 26H1 only as an OEM preload on select devices. Its published supported processor
list currently contains only Snapdragon X2 models. Leave 26H1 open while ju57 reviews applicability
under Q59. The reference x64 desktop is assigned to the 25H2 route.
[26H1 release scope](https://learn.microsoft.com/en-us/windows/whats-new/windows-11-version-26h1)
· [26H1 supported processors](https://learn.microsoft.com/en-us/windows-hardware/design/minimum/supported/windows-11-26h1-supported-processors)

Append an edition identifier to a platform ID with multiple planned editions. Any use of one
edition's evidence for another needs an independently reviewed applicability decision. Unavailable
required devices, images, accounts and entitlements leave open cells. ju57 owns changes to Q59.
Publish exact tested combinations and open cells in the compatibility matrix.
[Platform policy](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/release-plan.md#11-verification-and-retrospective-follow-through)

| Hardware role | Minimum inventory to fill it | Available host, controller and validation |
| --- | --- | --- |
| Reference NVIDIA desktop | Dedicated GeForce RTX with NVENC, primary 1920×1080 display at ≥120 Hz for the reference marker source, local NTFS SSD, system audio and a test microphone. | Allocated to sole controller ju57. Exact admission, candidate, session and independent reviewer are pending. |
| AV1-capable desktop | RTX 40-series Ada or newer, exact GPU PCI identity and verified AV1 NVENC encode plus playable product output. Can coincide with the reference desktop if it meets both roles. | Exact hardware applicability, engine, codec run and evidence pending. |
| Second NVIDIA generation | A distinct architecture, preferably RTX 30-series Ampere paired with Ada. Qualify H.264 and HEVC with the exact engine. Exercise truthful unavailable behavior for an unsupported codec. | Pending |
| Hybrid laptop | NVIDIA NVENC dGPU with a different iGPU, built-in iGPU-routed panel and a routed external-display case. Record MUX/routing state, both drivers, renderer and capture adapter, AC power and power policy. May cover the second generation if both roles are evidenced. | Pending |

ju57 confirmed participation on the reference desktop as the only live-session controller and owns
acceptance. Codex prepares plans and performs technical validation. ju57 approved a separate Codex
reviewer for independent technical review. Record the assigned reviewer before the affected change
or trial. The reviewer checks identities, admission, measurement, media and disposition and must be
independent of implementation and collection. Use one live-session controller per run with exclusive
control of the game, source, F10 and any authorized NVIDIA or test changes. ju57 confirms the private
host ID and session availability for each further assignment. Every additional host owner, account and
external tester requires affirmative confirmation. Host allocation carries no capture authorization.
[NVIDIA codec capability inventory](https://developer.nvidia.com/video-encode-and-decode-gpu-support-matrix-new)

In the private run manifest record host and account alias, Windows image above, CPU and logical
processor count, RAM, exact GPU models/adapter LUIDs, NVIDIA/iGPU driver and NVIDIA App versions,
monitor identities/sizes/refresh/layout/DPI/HDR state, routing, AC/power/thermal state, device
identities/formats, and volume/filesystem/allocation unit and caller-free bytes. Bind apphost,
Desktop/Core/Windows assemblies, worker, authorized managed engine/runtime, applied profile,
application paths, binary and config SHA-256, game executable/build/replay, and all fixture,
collector, observer and analyzer versions/hashes. Bind observer processes by PID and creation time,
executable hash, adapter/clock, sampling frequency and enabled probes. Keep direct machine
identifiers and raw manifests under ignored test evidence.

## Required matrix

All beta rows below are open for the shipping candidate. The reference desktop uses the W11-25H2-Pro
target. The current-cycle profile is 1920×1080 at 60 FPS, NVENC H.264 at 20 Mbps, and local NTFS SSD.
Use system audio for the 1-, 5-, and 30-minute replay checks and the gaming comparisons. Use the same
video and storage profile for the two-hour soak with 30-minute replay and two audio tracks, system
first and microphone second. Run the separate recovery cases on the same desktop within the selected
profile, changing the device or source only as required by the fault under test. Keep HEVC, AV1,
other resolutions, other frame rates and the remaining hardware and OS rows open for later cycles.

Each row's private manifest binds exact inputs, owners, issue dependencies, intended gate, run
references and pass/fail/inconclusive/not-run status. A run can supply evidence for several IDs when
it includes every required witness.
[Native capture contract](window-capture.md) ·
[Beta scenarios](../docs/beta-spec.md#required-scenario-coverage) ·
[Release decisions](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/release-plan.md)

### Source and presentation rows

Run the following checksummed D3D11 fixture rows on each listed route. Extend the ID with its
platform/edition and hardware route for each claimed combination, including all six beta source/mode
rows for each required Windows target. Record the chosen monitor or window identity, native
acquisition identity, independent display observation, actual PresentMon presentation path and
fresh decoded source IDs through a mode transition. For the two optimized Fullscreen rows, verify the game setting and actual nonexclusive
presentation independently. Use a game for settings the fixture cannot exercise. For both
sources also verify representative popular games under standard configurations. Publish the
tested matrix and limitations. Revisit scope before release if common configurations fail.

The [Q37 amendment](../docs/beta-spec.md#fullscreen-coverage) reserves both EXC rows and their
variants for [post-beta #106](https://github.com/ju57/f10-recorder/issues/106). Beta still
requires visible failure within 2 seconds of loss, retained footage, privacy and healthy
capture within 10 seconds of supported return, respecting pause and manual restart.
For post-beta exclusive rows, also require the
fixture's observed DXGI fullscreen state and independent evidence of the current output path.

| Intended source and observed mode | Reference desktop | Hybrid internal panel | Hybrid external display | Expected source witness |
| --- | --- | --- | --- | --- |
| Whole display, windowed | SRC-D-WIN | SRC-D-WIN-INT | SRC-D-WIN-EXT | Chosen monitor marker and window borders. |
| Whole display, borderless | SRC-D-BFL | SRC-D-BFL-INT | SRC-D-BFL-EXT | Chosen monitor marker and borderless output filling the display. |
| Whole display, optimized Fullscreen | SRC-D-OPT | SRC-D-OPT-INT | SRC-D-OPT-EXT | Selected monitor marker during optimized fullscreen play. |
| Whole display, exclusive (post-beta) | SRC-D-EXC | SRC-D-EXC-INT | SRC-D-EXC-EXT | Chosen monitor marker and fresh output before, during and after genuine DXGI exclusivity. |
| Selected window, windowed | SRC-W-WIN | SRC-W-WIN-INT | SRC-W-WIN-EXT | Target window marker and different background marker excluded. |
| Selected window, borderless | SRC-W-BFL | SRC-W-BFL-INT | SRC-W-BFL-EXT | Same selected window through its transition, with a different desktop marker excluded. |
| Selected window, optimized Fullscreen | SRC-W-OPT | SRC-W-OPT-INT | SRC-W-OPT-EXT | Original window marker with unrelated content excluded during optimized fullscreen play. |
| Selected window, exclusive (post-beta) | SRC-W-EXC | SRC-W-EXC-INT | SRC-W-EXC-EXT | Selected window marker through exclusive entry/exit, including continued exclusion of an unrelated source. |

#### G-CAP checks after the capture investigation

**G-CAP remains open.** [#9 closed on 21 December 2026](https://github.com/ju57/f10-recorder/issues/9#issuecomment-7917032844)
after six game recordings demonstrated feasibility on the reference PC.
No beta row passed on that evidence alone. Bind each result below to the
integrated candidate and its exact binaries. Earlier timings apply only
to the builds tested.

For each required mode, pair the game setting with independent presentation
evidence. Join source IDs and native acquisition times to packet PTS/DTS
and decoded pictures through each switch. Check timestamp order and decode
through EOF. The [game clips](../docs/research/capture-presentation.md#evidence-by-source)
lacked per-picture source IDs and native desktop acquisition times.
[Monitor IDs 615 and 879 and window IDs 614 and 878](../docs/research/capture-presentation.md#freshness-at-the-four-disputed-switches)
were fresh submissions. Verify physical presentation independently at the
corresponding switches. Keep uncorroborated pictures inconclusive.

- **[Monitor #18](https://github.com/ju57/f10-recorder/issues/18).** The
  [4.025 s blackout result](../docs/research/capture-presentation.md#physical-warning-on-4e753a2)
  missed the visible deadline. With a remaining display continuously usable,
  measure actual capture loss to a legible failure notice within 2 s.
  Record blackouts separately. Keep the original loss time even if a panel
  goes dark. Worker dispatch alone cannot establish visibility. Verify healthy
  advancing capture on the same physical monitor within 10 s of supported
  return in a fresh session. Respect Pause and storage holds.
- **[Selected window #19](https://github.com/ju57/f10-recorder/issues/19).**
  Stall submissions without hiding the window. Verify legible confirmed loss
  on the correct display within 2 s. Distinguish the [provisional delay notice](../docs/research/capture-presentation.md#worker-interruptions-and-visible-feedback)
  from confirmed failure. Resume fresh submissions with changes confined to
  the same 287 pixels of the 160 × 90 sample, below the [original motion threshold](../docs/research/capture-presentation.md#recovery-on-the-original-window).
  With replay enabled and storage admitted, require healthy automatic recovery
  on the original window in a fresh session within 10 s of supported return,
  without minimizing, restoring or reselecting it. Use independent acquisition
  evidence to distinguish new submissions from stale repeats. Verify that
  replaying old frames cannot trigger recovery.

For both sources, decode retained and fresh Saves. Verify the retained Save
discloses the missing tail, the fresh session inherits no gap and neither
file contains another display's or an outside-window marker, as applicable.

### Reference product rows

| Row ID | Route and planned inputs | Required witness |
| --- | --- | --- |
| REF-SAVE-05 | [Physical replay scorer](#exact-live-replay-and-reference-latency), ten advancing first/repeat pairs on the ordinary worker, five physical hotkey pairs and five physical button pairs | Truthful visible notice, clock-joined request, final-object readability/closure and full decode, source endpoints, A/V markers and continuing capture. |
| REF-SAVE-01 | [Duration-aware replay route](#exact-live-replay-and-reference-latency), one-minute history, two overlapping saves | Real-loader admission, advancing decoded source endpoints, A/V markers, continuity and resource/storage receipts. |
| REF-SAVE-30 | Same duration-aware route, thirty-minute history, two overlapping saves | Same witnesses as REF-SAVE-01, bound to the thirty-minute model and outputs. |
| REF-GAME-CAP-H, REF-GAME-CAP-O | [Paired gaming route](#gaming-and-combined-recorder-resources), CS2 D3D11 whole-display borderless seed, capture-only, Settings hidden/open in separate blocks | Game PID and primary swapchain, phase-matched presents, lineage, recorder resources and receipt showing no in-window save. |
| REF-GAME-SAVE-H, REF-GAME-SAVE-O | Same paired CS2 route with a qualified scheduled save, Settings hidden/open in separate blocks | Same game/lineage evidence, plus accepted request and same-file closure inside the scored window, continued capture and concurrent resource coverage. |
| REF-CODEC-H264, GEN2-CODEC-H264 | [Ordinary replay and media validation](#exact-live-replay-and-reference-latency), reference H.264 profile on each NVIDIA generation | Actual NVENC adapter/codec, fresh decoded source video and playable system audio. |
| REF-CODEC-HEVC, GEN2-CODEC-HEVC | Same route, HEVC on each generation, each with a candidate-admitted storage model | Same codec/content proof bound to HEVC on each adapter. |
| AV1-CODEC, CODEC-UNAVAILABLE | Same route on admitted AV1-capable hardware. Separately request an unsupported codec on a known unsupported configuration. | Actual AV1 NVENC and decoded output. Truthful unavailability with no silent fallback for the separate unsupported case. |
| REF-SOAK-30 | [Uninterrupted soak](#uninterrupted-manual-and-replay-soak), reference desktop, thirty-minute replay and simultaneous two-track manual recording | Complete manual file, four fully decoded replay outputs, continuous source and audio markers, resource bounds and clean owned shutdown. |
| REF-REC-SRC, REF-REC-AUD | [Separate recovery trials](#separate-recovery-trials), selected-source loss/return and named-audio-device loss/return in independent sessions | Independently timed visible failure and healthy return; correct source/track identity and preserved accepted outputs. |

### Additional coverage to instantiate

Instantiate a row per supported platform/edition, NVIDIA/driver, routed display, workload/API,
capture intent, presentation mode, codec/profile, track layout and storage combination that release
coverage claims. Keep remaining combinations open until suitable reviewed evidence is available.

| Cell | Required planned combinations and evidence | Current qualification status |
| --- | --- | --- |
| Workload/API | Repeat source/mode and overhead checks per claimed CS2 route with a pinned local D3D11 demo. For each claimed D3D12 or Vulkan route, bind the exact game, build, renderer and repeatable scene, then run the same checks with a qualified collector for that workload. A fixture result covers its own source. | Open. Exact game builds, demo and API proof are pending. |
| Presentation, source identity and coexistence | Include 1280×960 visibly stretched to 1920×1080, visible borders, fixed Native canvas across resize, rotation/DPI changes and different manual/replay start canvases. Whole display follows the chosen monitor across focus/close/minimize and preserves identity across primary change. Selected window never falls back to the desktop on loss, minimize or reused handle. Verify clean F10 UI/indicator/notices/screenshots, overlay focus and actual fresh NVIDIA Instant Replay with restoration for each claimed native route. | Open. See [G-CAP checks](#g-cap-checks-after-the-capture-investigation), [#20](https://github.com/ju57/f10-recorder/issues/20) and [#44](https://github.com/ju57/f10-recorder/issues/44). |
| Codec, quality and range | Cover Native and explicit 720p/1080p/1440p/2160p, 24/30/60/120 FPS, 5/20/100 Mbps and all replay-duration selections in focused configuration checks. Use 720p/24/5, 1080p/30/20, 1440p/60/40, 1080p/120/20 and 2160p/120/100 as boundary profiles where exposed. A failed high-demand combination stays open. | Open. |
| Audio | No inputs, system only, mic only, both mixed, both with system first/mic second on separate tracks, and expected silent mic track when disabled/muted/unavailable. Test named playback/mic endpoints, physical return versus changed device/default, format/clock change, access denied and restored, levels and hold-to-talk focus/lock/suspend. Use at least one real USB playback/mic route and one different onboard or HDMI playback route, with actual identity and format recorded. | Open. Synthetic clock tests provide mechanism evidence. |
| Storage | Local SSD/NTFS, same-volume protected original/hardlink, different supported local volumes and full-copy fallback. Check the default cache and explicit high-demand allowance, file/volume allocation, permission/path errors, bounded quota/pressure, retired inputs, destination ownership and manual recovery. | Open. |
| Product behavior | Warm-up, minimum and expired history, Full and New-footage, queue/cancel/retirement, manual/replay/screenshot overlap, source/device/worker loss, two-hour manual plus replay, paused replay, deferred apply, migration, library, recovery and Exit. Map each [required beta scenario](../docs/beta-spec.md#required-scenario-coverage) to a run ID and the owning [focused route](test-effects.md#route-index). Aggregate candidate, package/account/support and acceptance evidence under #56 and its prerequisites. | Open. Focused historical controls and native partial results retain their original scope. |

## Planning and execution responsibilities

Issue #52 defines the prospective measurement contract for the reference desktop. The approved scope,
sample order, scoring rules, observer roles and uncertainty limits, and CPU, RAM, save-time and storage
budgets for the selected profiles are recorded below. The execution issues own runner changes,
rehearsals, instrument calibration and measurements. Record outstanding route preparation or equipment
in the owning execution issue. The individual run plan binds the actual candidate, observer, storage
volume and independent reviewer before collection.

| Work | What #52 specifies | Who carries it out |
| --- | --- | --- |
| Physical replay save | Measure from the physical hotkey or button action to visible feedback and to an independently verified, closed and playable MP4. Define the clock join, file identity, sample order, percentile rules and evidence to retain. | #53 prepares and rehearses the measurement route, calibrates the actual observer, and measures the ordinary recorder. |
| Gaming overhead | Set the matched recording-off and recording-on trial order, the fixed scoring window, the in-window save, and the separate capture-only and concurrent-save resource windows. | #55 prepares and rehearses the timed-save route and scorer, then measures gaming and recorder resources. |
| Profile budgets | Apply the accepted reference gates and the approved two-track soak allowance. Set separate save-time and resource budgets when selecting an additional profile for a future cycle. | #53 owns replay save evidence. #54 measures soak resources. #55 checks the resource budgets on the measured gaming profiles. |
| Soak and recovery | Specify the uninterrupted soak and separate fault trials, marker positions, timing limits and evidence retention. | #54 runs and validates the soak and recovery trials. |

[Issue #52](https://github.com/ju57/f10-recorder/issues/52) ·
[Replay qualification #53](https://github.com/ju57/f10-recorder/issues/53) ·
[Soak and recovery #54](https://github.com/ju57/f10-recorder/issues/54) ·
[Gaming and resources #55](https://github.com/ju57/f10-recorder/issues/55)

## Collection gates

The [accepted numerical gates](../docs/beta-spec.md#accepted-numerical-gates) govern decisions.

| Claim | Threshold and collection route |
| --- | --- |
| Physical request feedback | Truthful accepted, queued or rejected notice within 200 ms on both [physical input routes](#independent-input-display-and-av-observations). |
| Five-minute reference save | At least 20 matched unqueued exports during capture, median ≤3 s and nearest-rank p95 ≤5 s to [valid closed MP4](#exact-live-replay-and-reference-latency). |
| Replay source | Boundaries and duration within one configured output frame, with [source IDs and full decode](#exact-live-replay-and-reference-latency). |
| A/V | Per enabled track ≤50 ms offset and ≤20 ms added drift over two hours, with [calibrated content markers](#independent-input-display-and-av-observations). |
| Gaming | ≤2% application FPS loss and ≤10% p99 present interval increase over at least five [matched counterbalanced pairs](#gaming-and-combined-recorder-resources). |
| Reference resources | Combined total-machine CPU ≤5% in each condition, RAM ≤1 GB Settings hidden and ≤1.5 GB open, with [GPU and I/O accounting](#gaming-and-combined-recorder-resources). |
| Recovery and Exit | Visible failure ≤2 s and healthy capture ≤10 s after applicable return. Stalled Exit offers choices after 30 s. Use [separate recovery trials](#separate-recovery-trials). |
| Soak | Two uninterrupted hours of [manual plus replay](#uninterrupted-manual-and-replay-soak) with thirty-minute retention and repeated saves. |

### Independent input, display and A/V observations

Before any scored run, freeze the exact optical/physical input witness, hardware timebase, firmware,
acquisition rate, sensors, display positions, audio loopback/injection route, calibration and
offline readers. On one independently recorded timebase register switch closure and the first
visible frame of the truthful notice. Use a ≥1 kHz switch/photodiode logger or ≥1,000 FPS external
video with a switch-triggered LED visible in-frame. If using a photodiode, synchronize a timecoded
view that identifies the displayed message. Map the independent observer to source and worker QPC
using shared hardware events at beginning/end and at least every ten minutes in a long run. Preserve
raw timestamp pairs, fitted clock mapping, sensor/scanout/sampling brackets, maximum error and any
discontinuity. A logger attached only to a UI event or software request supplies diagnostic stage
timing.

Run 20 bench pulses per input/optical path across the screen positions and formats being used. For
each sound path use distinct coded chirp sequences for playback and mic and a simultaneous
checksummed flash with independent presentation and render/capture reference. Measure path delay
before and after the run. Place coded bursts near beginning, middle and end of each scheduled saved
interval, with the earliest/latest usable marker within 1 s of each edge, and before and after
deliberate audio recovery. Include a regular marker at least every ten seconds through the full
acquisition. For request schedules with uncertain cutoffs, arm denser markers around the possible
edges and require coverage at the actual cutoffs. The display source runs at ≥1.5× encoded rate,
target 2×, with observed source IDs, actual presentation times and an independently visible active
region. Reject ambiguous identity/timing joins. Verify deliberate wrong-ID, dropped-clock,
false-feedback, silent-track, offset and drift controls offline before collection.

Calibration targets are ≤5 ms total physical-input/feedback or closure uncertainty, and ≤5 ms per
A/V marker and ≤10 ms for the drift difference, including sampling, scanout, alignment and clock
fit. Retain the measured bounds and compare the conservative worst case with each gate. Use the same
rule for one-frame boundary uncertainty and for a 200 ms limit crossed by the measurement interval.
Mark indeterminate bounds inconclusive. Measure deliberate device loss/return by the same
independent witness, from the actual physical change to visible failure or healthy progressing
capture. Derive offset as audio marker time minus matching displayed video marker time against the
calibrated source. Over the soak compare end relative to start per track and report midpoint and
worst adjacent observations, preserving offset sign and uncertainty. Use
[frame lineage](frame-lineage.md) and [audio-clock checks](audio-clock.md) for supporting source and
common-epoch evidence.

### Exact live replay and reference latency

The [stock software-only batch](replay-acceptance-accounting.md#launch-effects) measures client
request through client-observed Saved. Its `./tests/replay-acceptance-batch.ps1 -PlanFile <plan.json> -Plan`
preview describes that route. REF-SAVE-05 requires a separate, pending physical scorer and a reviewed
ordinary-worker collection route. Software timestamps remain useful as stage measurements.

Codex owns design, tool pinning and technical qualification of the physical scorer. Before scoring,
the independent reviewer must accept a capture-disabled rehearsal joining calibrated physical input
and visible notice, worker readiness and request/session/sequence IDs, source-to-worker clock
mapping, final-path publication and independent last-writer closure. Rehearse a known write/close
lifecycle using owned fixture files. Record exact observer access and sharing flags, polling
frequency and uncertainty, clock joins, path alias resolution, volume/object ID, length and
ordinary read access under the test account. Use shared, bounded read-only observation and a
validated writer-lifetime witness tied to the same object. Prove from positive and negative
controls that publication or successful read during an open writer cannot score closure. Include
rename/publication order, delayed close, replacement/alias, denied or incomplete read, and a
deliberately broken identity/clock join. Measure observer cost and compare outcomes with the
observer disabled to check it does not perturb publishing, closure or reading. Keep raw event
brackets, the expected and actual decisions and the independent review receipt. Real-world
calibration and exact-run admission are still required.

1. Apply the [evidence reuse review](experiment-contract.md#before-new-recordings) first. Use the
   admitted ordinary worker with a fresh isolated profile, actual hotkey/button, independent
   feedback observer and independently observed final-file path.
2. Freeze ten fresh worker pairs, with first use cold and same-worker repeat warm. Startup,
   engine/driver and OS file-cache behavior remain normal. Never flush caches or reboot to
   manufacture an OS-cold label. Use a single capture session throughout each pair. Require full
   healthy rolling history and zero prior active/waiting work at each request. Request first at
   capture media time 306 s plus phase and repeat at 316 s plus phase, or the same phase at the
   first whole second at least 250 ms after prior Saved if later. Record target and actual
   physical/worker QPC. Require the second request to advance while still overlapping the first and
   both to complete while the same capture advances. Use the ordered phases 0.10, 0.60, 0.30, 0.80,
   0.50, 0.00, 0.70, 0.20, 0.90, 0.40 seconds. Use hotkey for first and repeat in odd pairs, button
   for both in even pairs. Keep source framing, Settings state and command route constant within
   each pair. Use actual reference 1920×1080, 60 FPS, H.264/20 Mbps/system audio on a qualified
   local SSD in all pairs.
3. Join each request to the truthful visible notice and final file using request/session/sequence
   and destination identity. Independently bracket final path visibility, writer closure and read
   access without changing the race or holding the product's writer. Bind the volume/object ID and
   verified final length to the post-run hash and full decode of that MP4. Time physical request
   through the later of final publication and proven closure, including tail availability, input
   protection, export, runtime validation and publication. Record worker receipt/acknowledgment,
   queue, stage and software Saved times separately. Keep supplemental playback, stream decode,
   hashing and analysis after the timed window, and bind their evidence to that final file. Report
   conservative upper timing bounds for gate decisions and both measured bounds for audit.
4. Require all ten valid closed pairs. The median is the mean of sorted observations 10 and 11.
   Nearest-rank p95 is observation 19. Report first-use and repeat medians (positions 5/6), p95
   (position 10) and paired repeat-minus-first deltas. Also report per-input-route observations and
   Settings state so their costs remain visible. Keep slow valid samples. Record a failed product
   observation as failure and a broken witness as inconclusive. Apply the
   [first-invalid-pair stop and retention rule](#per-run-admission-storage-and-retention).
5. On the exact candidate check applicable product storage admission and private model through the
   real loader for 1, 5 and 30 minutes. Use a qualified duration-aware runner, after reviewing
   retained inputs and whether the endpoint needs a new model. At 1 and 30 minutes issue two
   advancing, overlapping full-history saves in one fresh continuous session per duration at history
   length +6 s and +16 s, or the next whole second at least 250 ms after prior Saved if later.
   Require overlap, zero queue, and observed source endpoints and capture progress during both
   saves. Record resident and peak bytes by cache, protected originals/copies, working output and
   final, CPU/RAM/GPU/I/O, and compare the observed scaling. Five-minute pairs already exercise the
   advancing overlap on that duration. The latency percentiles apply to five minutes.
6. Compare actual content with the independently observed source sequence and requested common-clock
   cutoff. Verify strict per-track DTS, increasing actual decoded PTS, rational frame cadence,
   count/continuity, beginning/middle/end A/V markers, stream content/order/silence and full decode
   from first through last playable samples. Validate the
   [normal and exact fallback publication contract](../docs/replay-save-validation.md) and retain
   original source-selection, ownership and endpoint receipts. Ensure each decoder and hash refers
   to the same output identified by the closure witness.
7. Use separate short sessions for warm-up (<1 s rejection, then valid partial), successive Full and
   New-footage, no new footage/expired history, one active plus two queued and immediate
   overflow/budget rejection, changing source/policy/destination, failed or canceled predecessor,
   retirement/reconnect and late cancel after successful publication. Record accepted request
   time/policy/source/session/destination and the last *successful* endpoint before and after each
   action. Verify final media or retained recovery and exact terminal outcomes. Apply calibrated
   feedback observations to accepted, queued and rejected actions with both controls. Reuse
   admissible targeted fault fixtures before attempting live failure cases. Integrated #53 remains
   gated by #17, #20, #26, #28 and #52. The closed #83 dependency supplies earlier evidence within
   its own scope. [Issue #53](https://github.com/ju57/f10-recorder/issues/53) ·
   [Issue #83](https://github.com/ju57/f10-recorder/issues/83)

For other five-minute codec, rate, track or storage profiles, choose a separate request-to-closed-file
budget before qualification in a future cycle. Derive the budget from bounded, unscored preflight
and independent review. The current cycle uses the accepted reference percentiles and sample count.

In the separate reference queue scenario, allow 5 s of queue wait for each earlier accepted save
still active or waiting when the request is accepted. Measure queue wait from acceptance to entry
into the active slot and record export and total request-to-file times separately. Apply the physical
feedback gate independently. Use the 3 s median and 5 s p95 for the unqueued five-minute cohort.
For the one- and thirty-minute endpoints, set an operation watchdog within the declared session
limit and leave time for safe shutdown. Record closure and queue stages for scaling analysis.
[Save budget decision](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/release-plan.md#7-faster-replay-saving)

### Gaming and combined recorder resources

Qualify each claimed workload and output mode on the physical host. Load the frozen CS2 demo
independently twice, confirm its POV, three observed tick/landmark anchors and phase-equivalent
motion, and record actual presentation mode, renderer, application process and relevant display. Use
the [experiment plan schema and collection sequence](experiment-contract.md#collection-sequence) and
[stock game harness effects](game-benchmark.md). The stock schema check is
`./tests/game-benchmark.ps1 -ExperimentPlan <plan.json> -ValidatePlan`. Its runner requires CS2,
creates a one-minute 120 FPS H.264 profile, attempts its first in-trace save at +65 s with
`-WaitForResume` and traces under 120 s, and saves after every successful On trace. On the proposed
40 s trace it cannot exercise the in-window save. Use that route as a qualification aid for its
bound inputs and effects.

Codex owns the pending timed-save route and scorer prerequisites. Before scoring, pin and
independently rehearse the actual admitted runner against the ordinary worker, exact applied
profile, CS2 scene and each selected save command. Use an equivalent qualified collector for
other games. In an unscored qualification per condition, prove that capture-only stays save-free
in the window, and that concurrent-save starts with a full, healthy replay history and an empty
queue. Plan a bounded pre-roll sufficient to fill the exact configured history ahead of the trace.
Keep the game phase anchors independent of that pre-roll. In concurrent-save On, schedule the
request 12 s after the start of the scored window and witness its actual request, acceptance,
progress and final closure inside that window while capture continues. Confirm on the rehearsed
route that save polling and closure do not break trace coverage. Retain the timing/readiness
receipts, qualified storage and process bounds, and the independent review before sealing a block.

For each claimed output mode and control state, collect 40 s traces with a fixed inner [10,35) s
window, if readiness and phase qualification support it. The prospective five-pair order is Off/On,
On/Off, Off/On, On/Off, Off/On, with the mirrored order for the next condition. Collect recorder-off
drift controls before pair 1 and after pair 5, with distinct frozen labels. Drift observations stay
outside the scored pairs. Separate capture-only, concurrent-save, Settings hidden/open and optional
application-FPS/HUD disabled/enabled in the applicable blocks. Report the full window and the
in-flight save subwindow. Keep conditions, HUD baseline and recorder UI state
explicit in Off and On. Qualify any probes by same-binary observer-Off/On comparisons with five
matched brackets, with prospective observer limits of ≤2% FPS loss and ≤5% p99 increase. Record
external controller, sampling and observer cost. Remove heavier diagnostics from scored intervals
and account for any probe used by the product itself.

The [stock analyzer](analyze-game-benchmark.py) mixes trace series, uses reciprocal mean intervals
for FPS and interpolates its quantiles. Before collection, freeze the selected scorer, PresentMon
build, schema, clock mapping, swapchain selection rule and hashes. Bind the game executable and
PID/birth to the independently identified primary gameplay swapchain for each trial, recording the
output and trace interval. Require one unambiguous series across the fixed window, with a valid
same-series predecessor for its first interval and trace coverage on both sides. Retain other
swapchains and display events for diagnosis. An unresolved replacement, malformed or missing
primary row, or event loss affecting the selected window leaves the trial inconclusive.

Count valid application-present intervals ending in the half-open window and divide by its elapsed
seconds. For p99 use position `ceil(0.99 × n)` in those sorted interval values. Include a recorded
application Present marked dropped before display in the application timing series and report those
drops and displayed cadence separately. No display-only events enter application FPS or frame
intervals. Freeze a test trace with known PID/swapchain, boundary events, dropped-before-display
rows, lost events and known quantile and pair results. Independently reproduce the scores and
expected rejections offline before admitting scored pairs. Compute each pair's
relative FPS loss as `100 × (Off FPS - On FPS) / Off FPS` and relative p99 increase as
`100 × (On p99 - Off p99) / Off p99`. Report pair values, equally weighted pair means, and one-sided
95% upper bounds using Student's t over pair deltas, with the statistical assumptions and measured
baseline drift. For five valid pairs the upper bound is mean + 2.132 × sample SD / √5. Require both
observed means and upper bounds within their gates. An unresolved baseline drift, incomplete trace,
observer/control failure or bound crossing keeps the cell open. Preserve invalid pairs and determine
what changed before creating another admitted batch. Decode and inspect outputs outside the timed
interval. PresentMon identifies presentation timing. The checksummed fixture and native lineage path
establish saved picture identity. [Issue #55](https://github.com/ju57/f10-recorder/issues/55) owns
the integrated result.

Apply the [resource accounting contract](replay-acceptance-accounting.md) using
physical-request-to-final-closure endpoints for the integrated five-minute result. For CPU, sum
user+kernel deltas for worker (including in-process work), retained UI, capture/audio/engine,
staging and every export/runtime validator child. Total-machine CPU percentage is
`100 × summed CPU time / (elapsed wall time × frozen logical-processor count)`, with matching
units for both times. Bracket long-lived cumulative counters on the
same held process birth, accounting for query duration and ≤5 s boundary brackets. Include each
exact short-child lifetime once when entirely in-window. Use conservative bounds across start/end.
Report duration-weighted capture-only/concurrent-save averages, first ten seconds of startup
separately, and all post-publication work separately. Include unassigned costs as coverage gaps.
Report external sampler/controller/fixture overhead independently, without subtracting it from
measured recorder cost.

Use simultaneous summed process working sets and report private bytes separately. Use complete
lifetime peaks as a conservative upper bound when simultaneous peaks cannot be established. Include
short-lived children and both Settings states. Require conservative upper bounds to meet the RAM/CPU
budget. Record physical-disk read/write rates, file/volume allocation and process-I/O separately,
along with per-process/adapter GPU engines and dedicated/shared memory. Preserve valid/missing
coverage for short processes. Missing brackets, counters or necessary lifetime coverage leave the
relevant resource decision open. Report the work and I/O performed during capture, request handling,
export/validation, and post-publication cleanup so a move between stages is visible.

| Approved profile budget | Combined total-machine CPU | Simultaneous recorder RAM, Settings hidden/open |
| --- | --- | --- |
| Reference profile, including 1/5/30-minute endpoint resource observations | [Reference CPU gate](#collection-gates) | [Reference RAM gate](#collection-gates) |
| Two-track soak, combined manual recording and replay | ≤12% average total-machine CPU | ≤2.0 / 2.5 GB |

RAM uses decimal GB. Apply the reference CPU gate separately to capture-only and concurrent-save
windows. For the soak, apply its engineering limits to the combined workload and report save windows
separately. Report adapter utilization, GPU memory and disk I/O. Before adding another profile in a
future cycle, freeze its resource budgets using exact host limits and bounded, unscored preflight.

### Uninterrupted manual and replay soak

Use the ordinary application on an admitted local test account. Run the approved two-track soak
profile with thirty-minute replay on the reference desktop. Verify the calibrated volume and recipe,
manual working output and repeated-save commitments before starting. Start replay, then manual
recording. Start the two-hour observation when both are confirmed acquiring and the capture clock,
process ownership and source are known. Allow up to 60 s for setup after starting the worker and
keep the total session to 7,500 s
including supported stop and closure. Poll for unchanged session/source, both producer lifetimes,
progress, readable track expectations, storage and resources. Use the same regular source marker
throughout, with explicit cold-start, midpoint and end markers on both tracks. Never inject a fault,
change profile or restart within this run.

Issue full-history saves at 1,806, 3,606, 5,406 and 7,180 seconds after observation start. Leave
both capture paths running through 7,200 s and until the last accepted save resolves, within the
declared deadline. Stop manual through the application while replay continues, observe finalization
and decode-readiness, then stop replay and verify owned producers are gone. Verify the complete
manual file exceeds the thirty-minute replay cap, full decode and source continuity across the
two-hour observation, all enabled tracks, content alignment and drift, and all four requested replay
outputs. Record sampled working-set/CPU/GPU/I/O and per-volume committed and used bytes throughout,
including after finalization. Check that the rolling cache plateaus under its admitted envelope and
neither output silently degrades. Collector gaps, unexplained stops/recovery or insufficient valid
intervals keep the soak open. Qualify per claimed mode at least the thirty-minute durability run
required by [frame lineage](frame-lineage.md#acceptance-remains-separate) where the two-hour run
supplies no applicable evidence.

Preview `./tests/worker.ps1 -LiveDesktop -Plan` only for the existing
[worker route and its effects](worker.md#live-desktop-route). It uses a shorter replay configuration
and injects lifecycle interruptions. Use the soak schedule above through the actual manual/replay
controls with an independently reviewed recorder/sampler route. Until the manual and storage
prerequisites and that route are ready, the uninterrupted acceptance is pending.
[Issue #54](https://github.com/ju57/f10-recorder/issues/54)

### Separate recovery trials

Use a fresh isolated session per row and one deliberate fault per attempt. Allow at most 5 min of
acquisition per row and 15 min elapsed including manual checks, fault, restoration and supported
shutdown. Predeclare state before the fault, whether and when automatic replay recovery is expected,
old-session accepted work and the intended fixture or physical action. Add longer full-history rows
only when the acceptance claim needs them, with a separate admission. Capture a marker before the
fault and a coded first healthy sequence after return. Record return and reacquisition separately
from full history refill. Use [worker lifecycle](worker.md), [window capture](window-capture.md),
[audio clock](audio-clock.md), and the [test effects index](test-effects.md#route-index) to rehearse
owned controls and safe fault injection before any live case.

| Separate row | Fault and user-observable assertions |
| --- | --- |
| Cold start and ownership | Start from an isolated profile with only the declared session account. Verify requested capture/device, expected earliest markers, readiness, no stale takeover, and truthful failure and retry if declared start fails. |
| Device | Remove and return the selected playback or mic device in separate runs. Require timely warning, continued healthy video/other track, expected verified silence, same-identity resumption where enabled and aligned markers. Repeat the denied-permission, different endpoint/default, and lock/suspend/hold-to-talk cases under the applicable individual controls. |
| Source | Minimize/close the selected window and remove/return the selected display in distinct runs. Verify timely unavailability, retained footage, no fallback, correct source identity, a fresh replay session on applicable automatic recovery and explicit manual Start. Change primary or present an unrelated/reused window identity independently. |
| Crash and session interruption | Interrupt only the isolated worker, engine or UI process as predeclared, or use a separately controlled lock/suspend case. Review process/recovery/retirement receipts and accepted requests, no unauthorized replacement, new session where appropriate, manual recovery and preservation of candidate files. Exercise UI disconnect with an accepted save and worker/engine loss as distinct trials. |
| Low space and destination failure | Use a task-owned quota or isolated supported test volume with a managed pressure fixture. Stay above the test host reserve. Ensure runtime warning/stop, protected outputs, safe finalization, no automatic restart, and explicit Resume replay/Start manual after pressure clears. Exercise changed/denied destination and fallback separately. |
| Recovery data and resource priority | Use bounded, inventoried complete, partial, disjoint and canceled cases. Confirm Recovery state, ownership, explicit resolution, valid available media, untouched originals, accepted-work priority and no silent deletion. Exercise idle/pending/stalled/failure/return/force Exit using controlled faults and recoverable fixtures. |

Apply the [recovery timing gates](#collection-gates) to independently witnessed source/device loss
and return where applicable. When capture is deliberately paused or waiting for the
required manual Start or low-space Resume, verify it stays stopped until the user action. Verify
failure/cancel/media retention and absence of task-owned writers before review. Keep timings,
incomplete clips and recovery state in the original run evidence.

## Per-run admission, storage and retention

Use an ignored, isolated `artifacts/beta-qualification/<run-id>/` root for plan, profile, logs and
final output, with named cache and scratch subroots. For a different-volume cell use an explicitly
designated task-owned root on each additional volume, mapped in the same manifest. Record canonical
paths, alias/volume checks, expected and maximum bytes per root, duration and process limits,
storage poll intervals, caller-free floor and all in-flight commitments. Inspect active/final writer
identity and available/free bytes immediately before every trial and poll at least every second
while writing. Bound growth through the longest admitted blocked call and orderly shutdown, and
reserve it before arming.

Use decimal GB. Keep at least 60 GB of caller-free space on each affected volume after reserving the
run's recordings, retained and failed outputs, observer files, scratch and safe shutdown growth.
Confirm the allocations against actual volume headroom, calibrated write rates and the
[product storage policy](../docs/storage-admission.md). If a run will not fit, stop before capture.
Review budget changes before admission and keep the previous plan and results.

| Admission | Finite live execution | Write budget and admission |
| --- | --- | --- |
| Reference latency | Ten workers at up to 580 s of capture each and 9,060 s elapsed per cohort as an initial ceiling | Use the applicable [stock software batch](replay-acceptance-accounting.md#--replay-acceptance-batch-prepare) baseline of 92 GB at entry (31 GB batch, 1 GB preparation, 60 GB caller-free floor), with one 12 GB active/failed-pair envelope within the batch cap and 2 GB per sealed pair. Admit the physical route after recalculating and charging observer traces/media, scratch, extra owned commitments and finalization on their actual volumes. |
| 1- and 30-minute ordinary endpoints | One worker per duration, two saves. At most 300 s and 2,200 s capture respectively and 600 s and 2,700 s elapsed | Approved whole-run caps of 4 GB and 25 GB, respectively, including retained output. Calibrate and admit any new endpoint model separately. [Qualification route](replay-owned-history-qualification.md) |
| Gaming block | One qualification, two drift controls and ten scored trials per condition. For five-minute history, allow up to 360 s of pre-roll and 480 s total per recording-on trial, 120 s total per recording-off trial, and 75 min per block including setup, stops and receipt review. | Approved 12 GB whole-block cap. Charge bounded warm-up growth, all retained outputs, stopped and failed trial envelopes, observer files, finalization and poll growth. [Required gaming byte fields](experiment-contract.md#required-plan-inputs) |
| Two-hour soak | One uninterrupted run, four scheduled saves, 7,500 s maximum elapsed | Approved 60 GB whole-run cap. The expected media alone is about 18 GB manual and 18 GB replay finals. Charge the live cache, copies, scratch and growth through finalization. |
| Recovery/brief matrix row | One admitted attempt per predefined fault, at most 5 min acquisition and 15 min elapsed; longer/full-history routes are separately planned | Start at 8 GB per attempt for reference rate with 60 GB caller-free floor plus exact finalization reserves; higher-rate and deliberately retained cases need separately calculated limits. Exhaustion fixtures use quota/test volumes, with their own finite bounds. |

Compute each producer's encoded forecast from validated maximum bytes/time, including audio, headers
and segment allocation, plus descriptors, temporary files, diagnostics and reserved copies. Count
one physical allocation plus the applicable logical pin where hardlinks refer to the same native
object. Charge whole copies, simultaneous writers and overlapping/retired histories separately. Use
the runtime per-volume unreserved space and cache estimator, including the 5 GB warning and stop
before less than 2 GB unreserved remains. Trial limits and the higher test floor protect the host
independently. The quota fixture must demonstrate the product thresholds without consuming the test
reserve on the host. Enter only if real space fits the full remaining commitment, finalization,
blocking-call growth and floor on every target volume. Check lifetime, growth and budget before each
trial and after every write-intensive action. If at risk, stop the test through the supported path
while reserves cover accepted work and finish; preserve evidence and stop admitting trials. Protect
saved and recovery media and never use prospective deletion as space credit. For the reference save
cohort, the first invalid pair or a closed pair over its allowed allocation stops and seals the
cohort. Retain the current failed slot and all completed or partial evidence, including usable
outputs. Do not substitute a pair. A corrected cohort needs a new reviewed plan and finite allocation.

Before the next trial, record attempted outcome, failure or inconclusive reason, start/stop clocks,
identity and restoration checks, and update the artifact inventory with hashes, sizes and
availability. Keep frozen plans, tool/build hashes, receipts and logs, observer/source traces,
decoder and review reports, and any media or original/copy inputs needed to recheck accepted, slow,
failed or inconclusive runs. Inventory and hash outside timing windows. Use
[experiment closure](experiment-contract.md#evidence-closure) for the applicable staged collector
and its sealed order. Dispose only of explicitly designated task-owned derivatives after
writer/reader release, with a dated record of the file, reason and updated availability. Restore and
verify installed recorder/startup state, media/settings, game/NVIDIA state and acquired resources.
Use only task-owned stop, cleanup and restoration actions.

## Evidence reuse and candidate closeout

| Reviewed evidence | Current scope and remaining decision |
| --- | --- |
| Earlier software-only save cohort | Review applicability of the software timings and full-file decode before requesting fresh collection. Physical feedback, independent same-file closure timing and source-clock evidence remain open. |
| Earlier resource review | CPU bounds and GPU attribution left resource acceptance open. Exact-candidate capture-only and concurrent-save measurements still need complete accounting for both Settings states. |
| Endpoint and observer rehearsals | Offline clock/source joins, file controls and duration checks inform preparation. Verify current model applicability in the real loader and perform ordinary overlapping saves for each endpoint. |
| Integrated candidate and dependencies | Focused ownership, storage and pause controls inform fault coverage. Bind the candidate and check the dependency and model state before choosing the smallest missing collection. |

Keep observed host inventories, exact driver comparisons, source report and candidate identities,
raw measurements and artifacts in the ignored evidence index.
Each candidate claim links the exact applicable evidence and its independent review. Keep
diagnostic, retained-input, generated, instrumented and ordinary product observations attributed to
their own run and build. Candidate changes require reviewed applicability and scoped revalidation.
G-MATRIX remains open until any required missing, failed or inconclusive cell is resolved.
[Candidate qualification #56](https://github.com/ju57/f10-recorder/issues/56)
