# Windows capture investigation for [#9](https://github.com/ju57/f10-recorder/issues/9)

21 December 2026 · **Functional feasibility demonstrated for both capture
sources in all three modes on the reference PC.** Continue with
[monitor capture](https://github.com/ju57/f10-recorder/issues/18) and
[selected-window capture](https://github.com/ju57/f10-recorder/issues/19)
using the existing backends. No beta row has been qualified.

The investigation asks whether ordinary game configurations can deliver
progressing pictures and whether replay can fail visibly, keep completed
footage and recover on its original source. The game videos, numbered
transitions and worker interruptions answer different parts of that
question. Each result below belongs to the stated files and interval.
[Q37 and G-CAP](../beta-spec.md#fullscreen-coverage) still require
[integrated evidence for release](../../tests/beta-qualification-plan.md#source-and-presentation-rows).

See [selected-window recovery](selected-window-recovery.md) for the later
integrated worker, including a stall followed by small updates. The
results here retain their original evidence and scope.

**If fullscreen stalls**, CS2 Fullscreen Windowed delivered advancing
video on this PC. Try borderless where the game supports it. Reassess
before release if ordinary configurations fail. The [Legacy Flip
stall](#what-stopped-advancing) is still reproducible from archived
traces. Sustained genuine exclusive capture belongs to
[#106](https://github.com/ju57/f10-recorder/issues/106). The display
affinity and NVIDIA Replay conflict remains open in
[#44](https://github.com/ju57/f10-recorder/issues/44).

## Evidence by source

The setting identifies the requested mode. PresentMon observed **Hardware: Independent Flip** on one game process and one swap chain per recording.
No event inside the measured engine intervals was marked dropped. This
presentation label alone cannot distinguish the three game settings or
prove genuine exclusive presentation.

| Source | Game and setting | Present events during recording | Decoded pictures | Increasing raw window times | Additional control |
| --- | --- | ---: | ---: | ---: | --- |
| SRC-D-WIN | [CS2 Windowed, 1600 × 900](#cs2-windowed-in-practice) | 1,440 | 360 | — | [Framed window and exterior marker](#numbered-window-on-the-primary-desktop) |
| SRC-D-BFL | [CS2 Fullscreen Windowed](#cs2-fullscreen-windowed-in-practice) | 1,507 | 360 | — | [Desktop Duplication through two switches](#complete-desktop-recording-with-a-fixed-render-surface) |
| SRC-D-OPT | [League of Legends Fullscreen](#league-of-legends-primary-monitor-diagnostic) | 1,452 | 360 | — | [Monitor interruption and return](#physical-warning-on-4e753a2) |
| SRC-W-WIN | [CS2 Windowed, 1600 × 900](#cs2-windowed-in-practice) | 1,723 | 360 | 660 | [Live Save and automatic return](#automatic-return-on-the-captured-display) |
| SRC-W-BFL | [CS2 Fullscreen Windowed](#cs2-fullscreen-windowed-in-practice) | 1,705 | 360 | 644 | [Window capture through two switches](#selected-window-transition-and-marker-exclusion) |
| SRC-W-OPT | [League of Legends Fullscreen](#league-of-legends-selected-window-diagnostic) | 1,524 | 360 | 680 | [Selected-window acquisition and clock](#clock-and-picture-cross-checks) |

For the 21 December recheck, match each retained manifest, game process,
video and trace by hash. Restrict events to the recorded interval. Use
`ffprobe` to join decoded PTS to packet PTS and check packet PTS and DTS
in order. All six video-only H.264 recordings decoded through EOF with
`ffmpeg -xerror`. Packet intervals were 16,665–16,668 µs. Reduce the central
960 × 540 region to 96 × 54 grayscale. Every aligned group of 60 pictures
contained variation. Five recordings had 360 distinct reduced images.
The remaining one, League of Legends on the monitor, had 359.

Compression can change pixels even where the scene barely moves. In the
order shown above, 2, 59, 12, 2, 4 and 5 adjacent pairs changed by less
than eight levels at every sampled pixel. Raw window times had maximum
gaps of 45.8829, 58.3991 and 29.2315 ms respectively. Rate conversion
can repeat an input. Game recordings do not identify every displayed
picture or provide raw desktop acquisition timestamps. Only the numbered
controls identify individual source submissions.

### Freshness at the four disputed switches

Recheck the [render intervals](#checking-each-render-interval) in the two
six-second numbered recordings. Join all 720 decoded pictures to the
source ID, target, visible digit, client geometry, actual Present return,
native acquisition stamp, read time and media time. In 716 cases, the
same ID also had a non-dropped PresentMon event and DXGI statistics.
The other four were the first recorded pictures of the new phase.

| Source and switch | Decoded ID | Presentation record | Native acquisition after geometry ready | Next ID with both records | Its acquisition from start of switch |
| --- | ---: | --- | ---: | ---: | ---: |
| Monitor to borderless | 615 | Absent, no statistics | 21.1555 ms | 617 | 37.6127 ms |
| Monitor to framed | 879 | Dropped, statistics present | 6.9592 ms | 882 | 37.5235 ms |
| Window to borderless | 614 | Dropped, no statistics | 25.5915 ms | 617 | 46.8365 ms |
| Window to framed | 878 | Dropped, no statistics | 6.1999 ms | 880 | 40.3512 ms |

All four submissions began after the geometry was ready. Their decoded
IDs and digits belong to the new phase. The very next output had both
presentation records. **Fresh source content is established. Physical
display of those four pictures remains unresolved.** The original strict
comparison still rejects both traces. All measurements retain their original times, rows and disputed pictures.

Two other monitor pictures, outputs 107 and 239, required the earlier
layout to read their markers. Their acquisition was within one output
period of the start of the respective switch. The monitor recording
contained 359 distinct IDs and one adjacent repeat. The selected window
contained 360 distinct IDs. The outside marker appeared in 155 monitor
pictures and zero selected-window pictures.

| Clock comparison in ms | Monitor | Selected window |
| --- | ---: | ---: |
| Largest adjacent acquisition gap | 33.1131 | 25.0267 |
| Native stamp minus source Present return | 4.3650 to 14.2970 | 3.8050 to 20.4639 |
| Read minus native stamp | 0.0516 to 3.7389 | −3.6773 to 20.9134 |
| Output time minus native stamp on the recorded timeline | −8.0668 to 10.3566 | −8.9891 to 2.9303 |

In 306 window observations the read clock led the native timestamp.
Preserve the sign. The data cannot establish absolute end-to-end delay.
The offline recheck rejected all 34 altered inputs covering old content,
wrong digits, stale acquisition, delayed delivery, retiming, wrong target,
missing or inconsistent presentation and external window markers. These
are sensitivity controls for the analysis. They do not detect a stalled
game at runtime.

## Worker interruptions and visible feedback

The following measurements exercise the real replay worker with isolated
profiles. They include actual files saved during loss and after return.
For the latest test the controlled client uses the product status polling
and notice stack. No installed account was activated. The interruption
and the physical screen blackout use different time origins.

| Interruption | Visible evidence | Retention and supported return |
| --- | --- | --- |
| [Monitor removed and restored](#physical-warning-on-4e753a2) on 4e753a2 | First warning seen at 4.025 s, immediately on recovery of the remaining display. **Physical deadline missed.** | 14.867 s retained. New recording of the original display, healthy within 8.859 s. No secondary display markers. |
| [Window minimized](#automatic-return-on-the-captured-display) on 4cda41b | Warning on the capture display within 288 ms | 3.183 s retained. New session healthy within 3.078 s of restore. 383 decoded pictures across both files. |
| [Pause during loss](#save-during-voluntary-pause) on 4cda41b | Warning within 549 ms | Saved 3.217 s while paused. No producer on restore until explicit Resume. Healthy within 4.241 s of Resume. |
| [Submissions stopped](#interruption-without-a-window-change) on 4cda41b | Warning within 1.902 s | **Failed.** Temporary reservation contention during Save was treated as retirement failure. The partial result remains excluded. |
| No change of window or visibility on 928e744 | Worker event by 1.826 s, first verified pixels at **2.018642 s**. **Missed.** | Retained and fresh Saves succeeded. Healthy by 3.896 s after drawing resumed. |
| Same experiment with the 314c49e desktop | Delay warning within **1.064 s**, confirmed loss within **1.843 s** on the active capture display | Retained and fresh Saves succeeded. Healthy by **4.719 s** after drawing resumed. |

The power cycle passed the functional check for a disconnected monitor.
Its blackout cannot establish the two-second visible target on a working
panel. The earlier [wrong-display notice](#selected-window-minimization-with-live-notifications)
and the slow reading on 928e744 also remain failures. In the latter
run a client flag at 1.997 s could not establish legible pixels.

### How to check a stopped surface

Keep the original visible window, renderer and geometry. Hold submissions
after positive frame progress, without minimizing or selecting a new
target. Check both the status and the visible warning region on the
recording display. Time from the last successful Present return through
the end of each legible read. Save while interrupted. Resume drawing only
after that Save, then verify the original window, a new session and a new
Save. Decode both outputs, check packet timing and compare every picture
with submitted IDs and a marker outside the target.

The [desktop stack](../../projects/F10Recorder.Desktop/StorageNoticeStack.cs)
now warns when the same positive encoded count persists for at least
750 ms of observed time on the same worker and producer. A distinct
status sample contributes up to 250 ms on the local monotonic clock.
The sample tag only distinguishes observations. A late reply or a redraw
alone cannot trigger the card. The [controlled checks](../../tests/storage-controls.md)
cover delayed replies, redraws, Apply, dismissal and resumed progress.
The worker still decides when recording has been interrupted. The early
card never grants permission to reopen a source.

In the last run, the encoded count held at 311 for 1,481.9641 ms
while the shared media clock advanced 109.5 ms. Four observations over
826.5958 ms supplied 750 ms of evidence. On the captured monitor,
**Video updates delayed** was legible by 1,063.0305 ms. The worker
reported loss at 1,636.6371 ms. **Waiting for a window** was legible
by 1,842.2977 ms. Both readings include the complete read of the native
pixel region on a continuously available display.

Drawing stopped at ID 1734. There was no premature restart. Drawing
resumed at ID 1735. The source submitted the first picture later saved in the new
session within 3,201.6329 ms of return. The new
producer was healthy by 4,718.7321 ms. This times submission and worker
health separately. It does not measure optical display latency.

| 1600 × 900 WGC, 60 fps, H.264 and system AAC | Held Save | New session |
| --- | ---: | ---: |
| Available history requested from a one-minute profile | 3.2166663 s | 3.2363575 s |
| Decoded pictures / distinct source IDs | 193 / 192 | 195 / 195 |
| First and last source IDs | 1347–1733 | 2120–2508 |
| Last submission before the applicable cutoff | 16.4650 ms | 16.1046 ms |
| Difference between video length and available request | +0.0003 ms | +13.6425 ms |
| Outside marker pixels | 0 | 0 |

Both files passed full error-fatal audio and video decoding and ordered
timestamp checks. The retained Save disclosed the missing tail. Both
results reported limited history. The second session inherited no gap
from the first. The longest repeated run in the held video was two
pictures. No timestamp was rewritten to pass the check.

### What the investigation establishes

1. The selected source, [common clock](#clock-and-picture-cross-checks)
   and [accepted Save](#paused-publication-and-notifications-on-04e7565)
   remain protected. A lost window never authorizes desktop capture.
   [Replay Pause](#retry-and-pause-controls) prevents automatic restart.
   Manual recording retains its explicit Start requirement under
   [#28](https://github.com/ju57/f10-recorder/issues/28).
2. The [offline replay](#what-stopped-advancing) separated absent input
   from stalls later in the pipeline. Each further experiment added an
   observation or tested a changed condition. The last run added a
   separately observable provisional notice and a check for replacement.
3. [The six game observations](#evidence-by-source) establish a viable
   route in the three required configurations. The numbered controls
   supply the independent source IDs missing from ordinary games.
4. [Switches](#freshness-at-the-four-disputed-switches) and
   [interruptions](#worker-interruptions-and-visible-feedback) demonstrate
   progressing input, retention, privacy, disclosure, visible warning on
   an available panel and recovery within ten seconds in the tested cases.
   [Motion recovery](#recovery-on-the-original-window) still needs visible
   change. A nearly static surface can remain waiting.
5. The existing Desktop Duplication and selected-window WGC routes remain.
   The [historical comparisons](#historical-controls-and-comparisons)
   establish no general exclusive fix. No vendor intervention is required
   for the reported ordinary modes.
6. [Release verification](#recheck-and-acceptance) still requires the
   integrated worker, hardware, live encoding, clock, game, resource and
   performance evidence. No throughput or overhead claim follows here.
7. [NVIDIA coexistence](https://github.com/ju57/f10-recorder/issues/44)
   remains a separate requirement. No settings change is recommended.

### Evidence identities for 21 December

The private Native profile passed all six storage measurements and 18
reader and admission checks on the measured 928e744 assemblies. A fresh
build produced different dependency hashes, so its outputs were excluded
from that evidence. The 314c49e desktop and tests were compiled against
the original measured references, with locked dependencies. Both live
sessions used the verified original Windows and Core files and the normal
private catalog checks. The receipt confers no credit on another build,
installation, path or profile.

| Retained input or result | SHA-256 |
| --- | --- |
| Six game rechecks | `fc2a64136cb4872ccced8174d7ff701d72b44b4a417c5a3a8c6d91dcb3832505` |
| Numbered switch recheck | `3f696533611196192a6896e96bfc4db9b0ed7197199a69953dcf506e5f69d870` |
| Late warning trial | `3bac77b07bd8e5abf4264c3b64225f71d65ee782758bf4f827e72ed19e6c9980` |
| Windows assembly | `ef6cd90e1a65523b4721aa4a2bf3974232ca5b63398983dfe1751e360810de87` |
| Core assembly | `9d2e4af6d6d7ce5c3980f2b3770af9a81faf374d8dd7de07ec54a680caccdb15` |
| Updated Desktop assembly | `7cd91b93aab1446b06ea00e6b45705e63f4b4f83abe31d8d9a3e13fafaa71915` |
| Updated trial manifest | `d0ca198a960d5de83b6b2dd542ba0b0f605ec7c957ed7f0413f68f6deb6e62eb` |
| Updated trial verification | `3c4650e4838350617536089c1dfc27b132a81b20f82f3d2956df94abdd73e25f` |
| Early notice pixels | `59fe800312a9d111abbe65d88a9fab276f00453a81f80059cd9a1eb6d5cbfec3` |
| Interruption notice pixels | `c5ee322028a9a9221ddcf1fab5c506f7b030e2b64774ee730fc8d562fb6666e1` |

### Review fixes on 5c099fc

Two failure paths were found after the functional recordings. The following
checks use generated data only. They belong to the product sources in
`5c099fce87ced2b62a016f8d8d766cdce6802cfe`. The verification build changed
the Windows and Core hashes. The measured private receipt names the
earlier hashes. No recording, admission credit or new calibration is
attributed to this revision.

- A monitor screenshot requested while paused could follow a newly
  designated primary, even when the replay still required the original
  display. A controlled host reproduced the request reaching the reader
  at the old index with a replacement identity. The [binding](../../projects/F10Recorder.Windows/MonitorReplayBinding.cs)
  now checks the output, monitor handle and active device identity against
  the request and any replay selection. The [image reader](../../src/ScreenshotCapture.cs)
  rechecks before launch, during the wait and immediately before publication.
  An initial paused screenshot cannot bind replay to that monitor. An
  output change during the request requires a new request.
- An empty pipe, an incomplete picture and a stream ending after one
  picture each passed as a quiet sample before the fix. The [motion
  reader](../../projects/F10Recorder.Windows/WindowReturnProbe.cs) now
  distinguishes early end of stream and an observed spontaneous nonzero
  exit from an intentional stop. A complete static sample still waits for
  movement. No failure can establish a healthy return.

[Capture status](../../tests/capture-status.md) passed 39 cases, up from
36 of those 39 before the fix. The [closed host](../../tests/replay-output-demand.md#--replay-storage-host-resume)
passed 31 checks and [replay ownership](../../tests/replay-ownership.md)
passed 107. A 64 × 64 generated blue source exercised a monitor change
during a blocked read and after PNG bytes appeared. Neither test published
an image or left a partial. The stable control produced a 175-byte PNG,
and a prior file survived. This tests the publication guard. A physical monitor swap and
[full screenshot qualification](https://github.com/ju57/f10-recorder/issues/21) remain separate.

The supervisors now share the decision to make a fresh replay available.
Receipt creation and validation share their choice of recipe and revision.
The original admission checks, historical identities and independent
expected values remain in force. The 146 catalog, 33 retirement, 12 manifest
and six contention cases passed. Both hidden UI suites and the Full HD and
Native plans passed. Planning opens no media source.

| Check | SHA-256 of private manifest |
| --- | --- |
| Changed monitor reaching the reader | `3b23dad60bfe3b53b3589cfcc7c85e3065765f6f8be03a6770c519cbfb8bab2e` |
| Three premature endings before correction | `51f7ce6ac80af99aa1187e618fcac45b4a34fa3a0b83f94aa328dd868284187e` |
| Verified Release build with the queued engine | `11eb5ee1394de295b5d2a4f2dfb7f904adeeb2495fef551c643ec0b738e7b055` |
| Closed host after correction | `7516c72bfe2d196a8c679fc53e16f03a907962ff669ab66cf36ba565604c6241` |
| Status after correction | `3ae90122fb847cbda16cb1ca9969273f0ba3949943d6215a387c316b1dead7db` |
| Generated screenshot controls | `1b89452bcf4077c06d308ea476e57e06b2de8ade73ae2c3e238fe43b17aa9b3d` |
| Ownership including unbound and bound primary | `482e709ae7986e52587f0410e823dc64e1b89d6cecb993f1b0e0a56e00b63f41` |
| Catalog controls | `3bcda2100d14750326a584256c68f64eed8c42d9b24a8619ae132bc583870968` |

### Recovery diagnostics on 575cabe

A second review found that an error starting the motion reader could
leave the user waiting for movement. A missing engine reproduced this
failure in one of 40 [capture status checks](../../tests/capture-status.md#contract).
The reader now reports the failure for the interrupted window and delays
the next attempt. An unsupported client size takes priority over motion
and read warnings. Returning to a supported size still requires evidence
of recovery and a new storage check.

The [reader](../../projects/F10Recorder.Windows/WindowReturnProbe.cs)
also used to decide before its last check for process exit. Six controlled
children were alive when the parent received a simulated still or moving
sample. For each sample the child either exited with code 3, exited
normally before shutdown or waited for the parent's stop request. The
actual stop and join path refused both failed reads, warned in those
two cases and accepted movement only in the two clean cases. The children
exchanged text only. This isolates process ordering from acquisition.

On `575cabeb1a2a55f964fbad9ec627245bdc4b1b3e`, all 42 status checks,
31 host controls, 107 ownership checks, 146 catalog checks, 33 retirement
checks, 12 manifest checks and six contention cases passed. The two hidden
UI suites passed. The warm-up and startup fixtures now use the desktop
notice handler. A saved interval retains its success mark and history
disclosure when the starting card appears.

| Check | SHA-256 of private manifest |
| --- | --- |
| Missing engine before correction | `bcc7237ab5f916be3fa761638c378360f5bda54ada735dc198eb8a0b864616b1` |
| Integrated verification build | `c67fcb24bb7d0a4b9fd1f5358df32dd1f29abb355b7b2046371fe5d9749bd644` |
| Status after correction | `e93a92f043b514139527f21a08a01fa0167e2dad903b9ff2212a4a9dd5d00102` |
| Six process decisions on that build | `330bd5139bf847bda9aa5262d6714536ebbc9ca471c72bf1d5054f32170b77b4` |
| Hidden notice checks | `df568e026585ebf85a3b15ae53bd53c84dca9c3d3d198fe7e57bada00ee8b8c3` |

These are offline results. The [live timings](#worker-interruptions-and-visible-feedback)
remain bound to their measured files. The new Windows and Core assemblies
do not match the previous private receipt.

### Repair and retry on 9f3f487

A read error could hide an unavailable recording engine. Conversely, an
old read error could persist after a successful retry. Both cases failed
before the correction. On `9f3f487097c98d45b62928cb33c15bebf2f03043`
all 43 [status checks](../../tests/capture-status.md#contract) passed.
The user now sees **Repair recording engine** if the verified engine is
unavailable. The checks rejected a four-byte placeholder twice without
replacing the file or repeating the warning. A verified file cleared the
advice. The target check then prevented startup. A complete static retry
cleared a read error but left the interruption in place. The six controlled
process outcomes above also passed on this build. No live recording was
made with it.

The [ownership suite](../../tests/replay-ownership.md) passed 107 of 107
cases in a short private directory. Two runs in deeper directories passed
106 of 107. Both timed out waiting 60 s for a simulated Save before testing
catalog withdrawal. Neither counts as a pass. The same binaries completed
the 300-copy case in 42.339 s at the shorter path, with 412,660 inventory
observations and the original deadline. Withdrawal then refused the next
Save. This is a path-sensitive test result. It does not isolate a single
cause or measure live Save latency.

| Private manifest | SHA-256 |
| --- | --- |
| Both diagnostics before correction | `76d6218cdf41e7ca70d81e84aefef789feafc9a4b91af2631a09eface5f2fe9f` |
| Status after correction | `82be399370f93c6d593b66661cbf476a218024bcde397f785b19a0cf0ec7c216` |
| Untrusted input, verification and process exits | `e486b0ff5b25411e55bdd89236e63e8994d61f0a624f62c66f50b939dc86ca76` |
| First timeout | `7379128636ade88bccf6611bf9c5f1b369bb6f75bdafeffa8ae6e3e30aacc406` |
| Isolated timeout | `04bb137e111ab66b58813348aa4afeb3c5651088cca62af6e10f0414b656cbbc` |
| Same suite in shorter directory | `07d9f483c17e69c1a7b1fba286f334b8e550ad70ec67fe1bbcf022faf4ef7e58` |

The test-only name and diagnostic changes in `1292b21` cover closed
monitor and window samples. All 43 status checks and both window
measurement previews passed after the rename. The [live results](#evidence-identities-for-21-december)
and their storage admission remain limited to the measured files.

### Integration with storage compatibility on eb9f817

At `eb9f8172c86d0a509bcd27144d20a35a21f94ad0` the
[rebuild checks](../../tests/replay-output-demand.md#storage-rebuild-and-export-checks)
passed 20 checks across seven isolated Release builds. The synthetic
window receipts cover both 1920 × 1080 and Native 1600 × 900. With
compatible presentation changes the worker kept the original measurement
and verified the running scope and headroom. It refused a different
canvas or audio endpoint, a replaced file with identical model terms,
and changes to storage code. Worker refusal messages remain inside
the [storage identity](../storage-admission.md#reuse-after-rebuilding-the-recorder).

The integrated build passed 43 status, 146 catalog, 107 ownership,
six contention, 33 retirement and 12 manifest checks. The host, replay
and storage UI checks also passed. All 494 build inputs matched the
verified source. The [live profile](#evidence-identities-for-21-december)
predates the compiler identities. These offline checks neither upgrade
that receipt nor transfer timing evidence to a later build.

| Private manifest | SHA-256 |
| --- | --- |
| Integrated build | `52da0f858b892368ce56440a99efb0f23f7c3d159868332023d69cc8091ca093` |
| Seven build variants | `3d0885d5aea3b0dc35d8afc930593442693817d4f8328c6d9c179fc3cbd1815b` |
| Ownership in the shorter directory | `ae69c2e68ff62ce52edae7c0e220dc84ddc44cb8109f8eb3e49dd4907fd1bed9` |

### Interrupted replay during engine repair on 79eb240

Two [host](../../tests/replay-output-demand.md#--replay-storage-host-resume)
and [warning](../../tests/capture-status.md#contract) regressions reproduced
on `283107a`. Repair before the first Save discarded two confirmed
seconds of interrupted replay. A reader error with the same wording as
an engine error also failed to replace the earlier warning.

On `79eb24083075398614502380d43261a362b6bdff`, failed repair and
a successful retry kept the session, both seconds and the gap for
window, display and interruption cases. The retry verified the pinned
executable in a temporary directory without launching it. Synthetic
closed segments exercise retention and Save admission. They do not
demonstrate export with an unavailable engine. The delayed publication
case still exercises full session replacement after a successful Save.

The offline checks passed all 35 host, 43 status and 107 ownership
cases. The probe used failure kind and generation even when messages
matched or their wording changed. This check ended at the probe.

| Private manifest | SHA-256 |
| --- | --- |
| Host before correction | `071719a5a0a3f23ed713bf2cf20d161028ae51c92f08fe839a72b9e1666f8fc1` |
| Warning before correction | `2618526190c5b180cfd62b7c6426fd77cb710ae6df3148a00726c24e4f55d7fc` |
| Host after correction | `ba8578902c60deabd27c1d1d6a9fb1d980e0ff8c1c6e5cc81680f332db4c9dec` |
| Status after correction | `943bc17859ed2b5b3fcd5c92b6e669a415dbae9ac92f9dd5c6fe174a940450c9` |
| Ownership after correction | `538a66d1ae4957ed923c23c112493a467da995957b9bcce1518d4ee32c214a35` |

### Process exit before the supervisor polls

On `d015287`, the status reader could observe a dead capture process
before the supervisor froze the replay. Holding the supervisor at that
boundary exposed two failures in 35 [retirement checks](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement).
Pause moved the last eligible instant forward. Repair could retire the
session before its history had been confirmed.

With the first observation retained, both new controls passed. Pause
preserved the original session, two seconds and an interruption in the
Save result. Repair was refused until the supervisor could confirm the
cutoff. A new attempt cleared the previous observation. All 35 retirement,
43 status and 35 host checks passed with simulated process state.

The [hidden desktop controls](../../tests/storage-controls.md#gameplay-notices-and-overlay-controls)
also passed. Two serialized worker replies can carry distinct warnings
with the same wording. A new opaque ID makes the second warning visible
in the controls. Changing the text alone keeps the first one dismissed.
The test exercised presentation state during screenshot suppression.
It provides no measurement of physical visibility.

| Offline evidence | SHA-256 |
| --- | --- |
| Retirement manifest before | `9b60f4b5eca8f4dc5b5db5baa792ca9e73f28b670a9de092b20b1397d6546acb` |
| Corrected build manifest, 494 inputs | `6b52764dc11b402b851aa84a276fe5646555f1bcc7eeeb47d7ab631a7a32e806` |
| Windows assembly | `041dd17bd19d9b63718d8ea0233796727b44c52957d858c76f7026c9561a2d94` |
| Retirement manifest after | `0301031148adf0a64b2497284452fcfd8f210b730b758636895046ab1f0d14ae` |
| Desktop controls manifest | `0ab62d34fcb5a29592902e2f2a58bbe815b3edfa14136b9f81647565dfcdfc9f` |

### Worker status before Pause or Repair

The previous exit tests called the lifecycle reader directly. In the
worker, the metrics query could instead see a missing process before
the supervisor recorded the exit. On the `2ba512b` path that query
failed the new host check. Three additional status controls also failed.
The cutoff could survive fresh progress, a failed monitor restart could
inherit a dismissed warning, and a change of cause could go unlogged.

Exercise the [worker query](../../tests/replay-output-demand.md#--replay-storage-host-resume)
while its owner callbacks are queued. Use a closed two-second source,
report progress, simulate exit, request status, try Repair, then Pause
and Save. On the corrected worker the poll rechecked the active
attempt, blocked live Save and kept the warning pending for delivery.
Repair waited. The paused Save included both seconds and the gap.
The [status controls](../../tests/capture-status.md#contract) also
verify a new failure between polls and fresh progress after a transient
liveness failure. All 36 host and 44 status checks passed. These cases
used synthetic process state and the actual worker metrics method.

| Offline evidence | SHA-256 |
| --- | --- |
| Host manifest before | `fee2641323650869fab61533db43491eb3086846f964bf80fc21ad9d9049f6c3` |
| Status manifest before | `ffbdde6c49f5a65d48a845930e31bed007b904a6a38b87c37a1f1de2c1372647` |
| Corrected Windows assembly | `36e848b8045b1eb2a892116dc4cbe144b1292b06f30ebdc21baee01ae88ea654` |
| Host manifest after | `fb404794ea507571b1993fdeb57691c0dfc74cab6c0e90d0cafacef7b07684ef` |
| Status manifest after | `653160b90f5af5750d6bd326da853a220b0d84000453375713a844c28a098c68` |

### Exit during startup

The worker test above originally published a ready state first. Run the
same test with an attached process, two completed seconds and no ready
publication. A PID of zero before attachment leaves startup alone.
After attachment, a failed process check records the first cutoff even
if the supervisor itself detects it while trying to publish readiness.
The poll protected both seconds and the gap through Repair refusal
and a paused Save, before and after the first ready report.

A delayed healthy sample or unchanged encoded frame count cannot clear
the observation. The current attempt needs a live producer and a video
count increase observed after the cutoff. This monotonic timestamp
orders progress reports only. It never replaces a capture timestamp.

All 37 host and 44 status cases passed offline. The Windows assembly
SHA-256 was `0c6b30823468f5d4137e63658fb9c30923051f858bfdabd125721563c878d60a`.
The corresponding host and status manifest hashes are
`856b2dd491c6b2d228764c509019f9a91ade08a78b990770e098bc73854022d1`
and `d30ac187350044322516211b5de98bc94014773ee1232caffeeb58cd204894e0`.

### Replay availability after integration

The [closed worker checks](../../tests/replay-ownership.md#closed-worker-checks)
used generated H.264 and stereo AAC segments. The worker read the segment
list once per sampled reply at zero, one and 30 buffered seconds. After
window loss it still reported 9.75 seconds. With Only new footage enabled,
all 9.75 seconds had already been saved. Disabling that option made the
same interval available again.

With confirmed paused history, the first Save kept its session and cutoff.
A second press during export was refused. After publication the
[retirement checks](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement)
found two seconds buffered and zero eligible under Only new footage.
Full replay made both seconds available. A storage stop still blocked Save.

| Closed case | Accepted | Saved | Skipped | Canceled | Injected failure |
| --- | ---: | ---: | ---: | ---: | ---: |
| Queue and retirement | 6 | 5 | 1 | 0 | 0 |
| Only new footage | 11 | 9 | 1 | 0 | 1 |
| Cancellation | 15 | 9 | 1 | 5 | 0 |

All 32 requests had exactly one terminal result with the original ID and
press timestamp. All 23 MP4 files matched the corresponding earlier
generated clips by SHA-256 and interval. The earlier picture comparisons
cover 8,250 frames. Fresh audio decodes verified 6,600,000 samples per
channel with consecutive timestamps. These are offline checks of replay
and source retention. The live timing results above remain specific to
the builds that produced them.

The queue cases above used `59b7c5e` with Windows SHA-256
`808a481ebc9d7c1d4691053deb2c5f6f9d13da6dd8089c8407946c0b5a69c995`.

During review of `59b7c5e`, two further offline checks failed. The
qualification tool rejected a selected-window grant for Native 1600 × 900
because it expected monitor access. In a separate case a producer exited
during a retry while the previous warning was still visible. The worker
offered Save after the host had closed admission.

All three window checks now require the same selected-window scope. The
worker observes exit and storage state before rechecking the same replay
session against its cutoff. It keeps the original queue snapshot and
identifies the new warning even when the previous one is still visible.

Both regressions passed on `651fb7d`. In all, 263 in-memory admission
controls, 38 host cases, 44 capture status cases and 35 retirement checks
passed. The corrected WorkerChecks build used Windows SHA-256
`8242c753aaf006e663943e9f57058e16cab8402ea5eaaf77cb268c727e3ef213`.
These checks did not start a live recording or qualify another package.

Two additional checks exercised the order of events within one reply.
When the supervisor stopped the same session during the exit callback,
the worker still offered two seconds before the cutoff was confirmed.
It now samples the queue once after observing exit and storage. The
reply showed zero eligible seconds during the drain and two seconds
after confirmation.

In the other case a second recovery warning arrived while a screenshot
was waiting for the UI. With the same phase and a new warning ID, the
first build admitted both preparations and issued only one warning.
The corrected host canceled the first preparation, presented both
warnings and refused the immediate second request. Repeating the same
warning after two seconds still allowed a screenshot. The controlled
test used a rejecting reader and read no screen content.

The WorkerChecks build on `60abdec` passed 36 retirement, 39 host, 44
status and 108 ownership cases, plus the 263 admission controls.
Its Windows SHA-256 was
`4666e6fd27a6fac95ab91cad0f335fb0d79cf078570e40b86541803b428c2433`.

The host can also repeat a reminder after two minutes without changing
the identity of the interruption. Advancing only the reminder clock
reproduced a second screenshot block for the same warning. With the
warning ID bound to the original deadline, the host still delivered
the reminder and allowed preparation. A new ID canceled the pending
preparation and protected the new warning. All 39 host cases passed
with WorkerChecks Windows SHA-256
`ca2ad2966c46fbdf00aa479c3c81a83b0ca811690a062a11e12bf6d57545f455`.

### Earlier results by candidate

The following sections preserve the scope and limitations observed at
each step. For the current verdict use the [matrix](#evidence-by-source)
and the [worker results](#worker-interruptions-and-visible-feedback).

## What stopped advancing

Four prior selected-window production starts in Legacy Flip produced no history. Recovery began 14.402–14.471 seconds after first video logging. In the traced case two video inputs reached the rate filter, the worker saw zero buffered seconds and the segmenter saw two video packets only during shutdown. The original decision snapshot is unavailable.

Replaying the two independent observer traces at their recorded polling times reproduced a two-second handoff stall in each. Both two-slot and four-slot Windows Graphics Capture pools yielded two handoffs then 19 empty dequeues. Between the last handoff and the watchdog decision the source produced 240 and 242 non-dropped Legacy Flip events respectively. These counts use the watchdog interval only. Positive demand and completed dispatch, render and reference scopes narrow the first observed break to frame availability. Neither increasing capacity nor a later encoder timeout restored acquisition. Local release does not prove resource reclamation. The underlying Windows or driver mechanism remains unknown.

The [#108 change](https://github.com/ju57/f10-recorder/pull/108) arms the selected-window deadline on a zero report. Feeding the current Windows assembly 54 archived zero counts with FFmpeg elapsed times flagged the first stall at a sampled 1.81 s. A simulated constant count of one did the same. Increasing counts never flagged. Before the first report the general health check still allows startup at 14.99 s and fails at 15 s without setting the window interruption flag. These are modeled observations. The live worker uses arrival time and polls separately. No visible warning time can be inferred.

### Monitor failure detection after startup

The [progress handler](../../src/ReplayEngine.cs) updates the shared media
clock on increasing `out_time_us`. At 9fa668d only window capture fed frame counts
to the [video watchdog](../../projects/F10Recorder.Windows/CaptureHealthSnapshot.cs).
The monitor supervisor checked general health every 500 ms plus loop work.

To isolate that distinction, start at elapsed 10 s with a completed
segment ending at 10 s and 600 encoded frames. Every 250 ms for 15 s,
advance the media clock, leave the last segment unchanged and construct
a health snapshot with a live process, no audio error and zero progress
age. Feed frame counts to the watchdog only for the window cases, as in
the handler. Set the snapshot's video stall flag from that watchdog.

| Simulated input | First unhealthy snapshot at 9fa668d | After sharing the video watchdog |
| --- | --- | --- |
| Monitor, fixed count | 15 s, still healthy at 14.75 s | 1.5 s |
| Window, fixed count | 1.5 s | 1.5 s |
| Window, 15 more frames per sample | 15 s from segment age | 15 s from segment age |

This tests the compiled health predicate and models the input routing.
It does not show that a game produced this sequence or time the UI.
The monitor supervisor now samples health between cache maintenance passes.
The two 250 ms waits preserve the previous half-second maintenance interval
plus work. Delivery of the first frame report, scheduling, drain time and
visible warning latency remain unbounded by this measurement. A controlled
notification test reproduced suppression of a second outage within two
minutes. Reaching readiness now rearms the warning for a new interruption.

On video stall or producer exit the monitor supervisor reports recovery,
freezes the cutoff and waits for producer and storage closure before making
completed history available. A display change may invalidate the attempt
before the next poll. Pause, explicit restart and storage holds take
precedence. The [controlled handover](../../tests/replay-ownership.md#monitor-interruption)
kept Save on the old history while the replacement was below one second.
The first request ended at the last complete segment and disclosed display
loss. A request on the replacement used its own session and no loss notice.

For the primary monitor recipe, the [launch binding](../../projects/F10Recorder.Windows/MonitorReplayBinding.cs)
compares the DXGI output index and monitor interface path before and after
storage admission. A native metadata query accepted the current index,
rejected a different index and accepted the original again. The same index
with a different identity failed a simulated retry. The original guard
lasted for the engine lifetime. On ca5f559 the host keeps the binding
through engine replacement while the same primary selection is applied.
Switching away and explicitly choosing primary again starts a new binding.
It cannot establish identity after a worker process restart, prove
physical continuity across reconnection,
prevent a change after the last sample or follow a display that is no
longer primary. [#18](https://github.com/ju57/f10-recorder/issues/18)
still needs the full display lifecycle. The next live check must distinguish
a silent video stream from repeated old pictures with advancing counts.
Only independent acquisition and display observations can distinguish the
latter from a static scene.

### Primary display calibration attempt on 27c57db

The [one-minute video-only diagnostic](../../tests/replay-output-demand.md#single-video-only-t01-diagnostic)
used the queue engine, a static 1920 × 1080 pattern and 60 fps H.264
NVENC output. The operator released the focused fixture. The command
required the delayed surface. Capture exited with code zero, producer
absence was confirmed and the fixture closed normally. The monitor
measurement failed before the second export.

The [pinned filter](../../patches/ffmpeg-9.0.2-queue.patch) writes
`F10 desktop timing: delayed` at warning level when it selects the
supported surface. That line was the entire nonblank capture diagnostic.
The [collector](../../projects/F10Recorder.WorkerChecks/ReplayCalibrationRun.cs)
required empty diagnostics. Repeating the same command would encounter
the same incompatibility on that build. Preserve the failed trial and its original exit
record. No calibration receipt or account activation resulted.

Independent offline decode of the sole MP4 returned all 3,600 frames,
one video stream and no audio. PTS and DTS matched on every packet,
starting at 324 and increasing by 800 ticks at 48,000 ticks per second.
All barcode and complement pairs decoded to the expected static ID
3,476,224. A static pattern cannot demonstrate motion freshness. This
inspection cannot replace the missing paired export or qualify recovery.
Peak sampled allocation was 534,502,064 bytes against a 5 GB stop.

The revised [one-minute collector](../../projects/F10Recorder.WorkerChecks/ReplayPlaybackT01.cs)
requires exactly one delayed timing confirmation for this pinned video-only
monitor recipe. The reader counts lines before timestamp parsing and tail
truncation and must reach EOF. The raw confirmation stays in the closure
record. A second line, an incomplete drain, an unexpected surface or an
unsuccessful exit rejects the sample. Other recipes still require empty
diagnostics. Storage limits and receipt validation are unchanged.

The recorded line passed the new parser in isolation and failed with
incomplete line evidence. The earlier capture predates the line counter
and lacks the second export.

### First verified monitor pair on 81bb43b

A fresh attended T01 run completed in 92.85 seconds. The capture process
exited normally with the required delayed timing line, and the controller
confirmed producer absence. The packet export and exact fallback each
decoded through 3,600 frames of silent 1080p60 video from the same
protected minute. Both outputs carried static ID 3,476,224 at all three
sample positions. This checks source lineage at those positions only.

Peak sampled allocation was 674,210,040 bytes. Maximum active and capacity
sampling gaps were 114.07 and 253.96 ms respectively, rounded up. The
writer persisted all 854 entries. The [retained pair review](../../tests/replay-output-demand.md#reviewing-an-existing-t01-pair)
verified the original evidence and admitted it to an offline T02 rehearsal.
The [continuation rehearsal](../../tests/replay-output-demand.md#continuing-after-a-verified-t01)
also passed with simulated data. Neither moving content nor interruption
and return were exercised by this static case.

### Completed private monitor calibration on 81bb43b

The attended continuation used the same binaries and the original T01
pair. T02 and T03 completed training. H02, H01 and H03 passed against
the frozen model. The six independent acquisitions produced twelve
one-minute outputs, each decoded through 3,600 frames. Packet and exact
exports agreed on the source IDs at frames 15, 1,800 and 3,585.

| Case | Sampled IDs in both exports | Poll growth (bytes) | Stop growth (bytes) |
| --- | --- | ---: | ---: |
| T01 | 3476224, 3476224, 3476224 | 14,622,720 | 4,096 |
| T02 | 3476293, 3477388, 3478477 | 14,032,896 | 4,096 |
| T03 | 3476317, 3477401, 3478489 | 14,884,864 | 364,544 |
| H02 | 6318172, 6319253, 6320341 | 13,172,928 | 1,064,960 |
| H01 | 6318080, 6318080, 6318080 | 15,212,544 | 659,456 |
| H03 | 6318153, 6319239, 6320330 | 12,059,416 | 1,052,672 |

The model allows 31,662,080 bytes during polling and 17,141,760 bytes
during shutdown. The controller reported 554.45 seconds including T01,
5,217,905,664 bytes peak usage and a maximum capacity sampling gap of
261.60 ms rounded up. The private readback succeeded. All five continuation
manifests matched the retained files.

The [admission check](../../projects/F10Recorder.WorkerChecks/ReplayPlaybackAdmissionChecks.cs)
passed 24 checks with 61 retained H03 inputs. Removing only the private
copy triggered one safety stop. Restoring it required explicit Resume.
The account lookup still refused launch without a matching measurement.
The original receipt remained intact and was never installed.

This evidence covers one minute of primary monitor video at 1080p60,
20 Mbps H.264 NVENC, without audio, on the measured host and volume.
It cannot admit other durations, audio or selected windows. The patterns
do not establish continuous game freshness, actual warning visibility or
worker recovery after a display interruption.

### Private worker rehearsal without acquisition

The receipt, continuation plan, final trial manifest, H03 index, checks
helper, Core, Windows, FFmpeg and FFprobe matched the recorded file hashes.
Repeating the 24 checks succeeded. A separate local test driver linked the
unchanged measured Core and Windows assemblies. It used the existing
[closed worker fixture](../../projects/F10Recorder.WorkerChecks/ReplayPlaybackSwitchWorker.cs)
with an isolated profile, authority, catalog copy and five nonmedia files.
The worker read the private model during admission, registered the closed
source, answered on its control channel and quit normally. Capture PID was
zero and Ready was false. A closed source skips native acquisition.

A separate monitor session with the same settings reached the prelaunch
veto with a reference context, **no output model and a different scope**.
No producer started. Both ordinary playback and demand lookups returned
no model. [Playback selection](../../projects/F10Recorder.Windows/ReplayPlaybackCalibration.cs)
uses the account catalog for silent video. The profile, ownership and
engine directories do not redirect it. [CaptureSession](../../src/ReplayEngine.cs)
uses this lookup to choose the required delayed surface and output model,
then checks qualification again for Save. Injecting only the coordinator
cannot support this experiment.

### Isolated monitor worker on 9acc895

The in-process worker can now pin a private receipt by directory, complete
file hash, revision and playback key. Its only supported private profile is
one minute of silent monitor video. There is no profile or IPC selector.
The [source lookup](../../projects/F10Recorder.Windows/ReplayCalibrationCatalog.cs)
revalidates the file without account fallback at admission, source creation,
retry, storage supervision, Resume and Save demand refresh. Launch also
rechecks destination applicability after storage admission. The ordinary
worker continues to use the account catalog.

The Release Desktop and WorkerChecks builds used identical Core and Windows
files. Against the previous receipt the reference argument list still
matched, but the recomputed scope differed. The pinned encoder and export
policy stayed the same. Windows changed to carry the binding. Core source
was unchanged, but both builds embed the source revision and both assembly
hashes changed. The previous receipt failed the actual qualification check.

With acquisition vetoed, an isolated driver tested the previous receipt,
a missing copy and a malformed copy separately. Each direct monitor
prelaunch refused the source. In each real worker run the control channel
reported a storage safety hold with the corresponding reason, paused,
not ready and capture PID zero. Each worker quit normally. The original
receipt and startup fingerprint remained unchanged. Offline checks passed
for acquisition (106), capture status (21), ownership (106), retirement
(7) and catalog fixtures (137).

### Private qualification and positive prelaunch on 9acc895

On 19 December 2026 the operator attended six new silent primary display
acquisitions on the pinned candidate. Each provided two one-minute exports
from the same protected history. Both paths decoded 3,600 frames per file.
The sampled source IDs at frames 15, 1,800 and 3,585 agreed across paths.

| Case | Source IDs in both exports |
| --- | --- |
| T01 | 3476224, 3476224, 3476224 |
| T02 | 3476330, 3477415, 3478488 |
| T03 | 3476309, 3477384, 3478462 |
| H02 | 6318211, 6319299, 6320377 |
| H01 | 6318080, 6318080, 6318080 |
| H03 | 6318157, 6319245, 6320334 |

T01 passed independent inspection before continuation. After T03 the
model stayed fixed for the three held-out cases. The controller reported
561.88 s cumulative time and 5,221,350,272 bytes peak against an 18 GB
stop threshold. All producers exited, both trace writers closed and all
1,332 manifest entries rehashed successfully. The private readback passed
27 admission checks with 61 retained H03 segments, including withdrawal,
one safety stop and explicit Resume. No account receipt was activated.

With acquisition vetoed, the real worker reached prelaunch with the same
scope and runtime model revision as admission. The first local driver
incorrectly expected demand for files outside its session. The estimator
rejected those inputs. The second driver confirmed that rejection, copied
and rehashed the inputs in the isolated session and obtained a calibrated
estimate. Withdrawing the private copy invalidated demand. A separate
launch check replaced the copy after source preparation and refused it
before process creation. The original receipt remained intact.

This closes the private catalog prelaunch gap for this exact silent profile.
The six acquisitions used the calibration controller. The worker check
ended before capture, with PID zero. Live worker Save, visible warning,
recovery timing, privacy and interruption handling remain open. Preserve
the measured binaries and recheck identity before any new trial.

### Single display interruption rehearsal

The private controller started the measured worker paused and attached
the [isolated UI](../../projects/F10Recorder.AcceptanceUi/Program.cs).
Both rehearsals completed 40 status and display observations with capture
PID zero and clean shutdown. The final rehearsal rendered only in memory
and tested simulated deadlines, missing disconnection, stale producer,
flat frame counter, return loss and the two Save decisions. No physical
display change, captured frame or visible warning was tested.

With fresh consent run one diagnostic
[source recovery trial](../../tests/beta-qualification-plan.md#separate-recovery-trials).
Keep both displays free of private content. Use a silent numbered pattern
on the primary and a different marker on the surviving screen. The clocks
are paint timestamps. They cannot establish actual presentation alone.

1. Automatically check the display binding, storage, binaries and catalog.
   Click pattern A within 60 s. Allow 30 s for at least 10 s of history.
2. At DESLIGA press the primary monitor power button once. Leave the other
   screen on. The controller waits up to 15 s for Windows to remove the
   selected display. Five seconds after removal it prompts VOLTA A LIGAR.
   Turn the same monitor back on, including after an abort. Do not touch
   cables, change settings or restart the recorder. Require automatic
   return of the original display and output. A dark panel alone is
   insufficient.
3. Log topology and worker events against QPC. Silent external video at
   60 fps or better can document both screens, the visible warning and
   the physical action for diagnosis. Formal scoring still needs the
   independent calibrated witness in the
   [collection gates](../../tests/beta-qualification-plan.md#collection-gates).
   Bound loss and return
   independently of worker detection. Use the earliest plausible loss and
   supported return and the latest visible warning and healthy acquisition,
   including clock and frame uncertainty. Require at most 2 s and 10 s
   respectively. A worker event alone cannot establish visibility.
4. Request one retained Save during loss and one after automatic return
   and at least five seconds of fresh history. Check session identities,
   acquisition times, complete decode, fresh IDs, interruption disclosure
   and absence of the other display. Missing evidence is inconclusive.
   Pause and explicit restart require separate trials.

End the observation at 80 s with a separate pause watchdog at 82 s.
Allow 90 s for acquisition including shutdown and five minutes overall. Stop on
wrong source, unsafe storage, unexpected input, missing witness, operator
abort, missed deadline or completion. Use supported shutdown and verify
writer exit. Keep all evidence, including partial outputs. Allow 3 GB
on C for the private profile, cache, exports, traces and scratch, stop
at 2.5 GB or 201 GiB free, start above 204 GiB and retain 200 GiB.
Check every 100 ms and before each stage. D is read-only with a 101 GiB
reserve. Allow 500 MB separately for a local optical witness of up to
90 s at 25 Mbps with at least 1 GB free afterward. No audio or microphone.

### Primary power-button interruption on 9acc895

One attended run used two 1920 × 1080 displays, the measured silent
monitor receipt and the real worker and UI. The primary power button
removed that display from Windows. The operator saw “Recording is
recovering” on the remaining display. The worker created that event
within 0.769 s of the last positive topology sample. Creation does
not measure visible latency. The external observations follow below.

The original primary returned automatically. The new capture process
used a different session directory. The controller observed Ready,
one second buffered and encoded progress from 185 to 201 frames within
6.257 s of the last single-display sample. These times use software
observations and a 10 MHz QPC. The physical return and the first fresh
decoded image still need independent timing. No second replay survived
for post-return picture inspection.

The retained request was accepted during loss and failed during export.
The controller waited for success before requesting the new replay.
It reached its 15 s deadline and reported “fresh capture lost”. The
last observation still showed Ready, 1,097 frames and 16 s buffered.
This was a controller timeout, not evidence of a second outage. The
worker paused and stopped, the UI closed normally and both capture
processes exited. Keep the failed run. No automatic repeat.

### Phone evidence for the power-button trial

The local 3840 × 2160 video has 3,989 distinct presentation timestamps.
The analysis used the video stream alone. All 1,410 successive decoded
samples in the transition review matched the ordered packet timestamps.
Their spacing varied between 10 and 11 ticks on a 600 Hz time base.
Five visible pattern clocks matched the worker trial log. Paint-to-video
offsets varied by about 0.16 s, so the clocks identify the trial and
sequence but cannot provide a calibrated physical latency measurement.

| Phone time (s) | Observation |
| --- | --- |
| 29.085 | The primary panel went dark. The secondary still showed B. |
| 31.040–33.160 | The sampled area of B went dark and returned. Both panels were dark during the overlap. |
| 34.012–34.58 | The camera panned far enough to show the amber edge, icon and part of the recording warning. The right edge of the notice was cropped. |
| 34.75 and 35.65 | Saving appeared, followed by the failure notice. |
| 46.853 | Pattern A appeared on the physical right panel, where B had been. |
| 48.373 | The left panel showed the desktop. A remained on the right. |
| 49.042–49.075 | A green notification appeared on the right, consistent with the logged recovery event. |

**The two-second visible-warning gate remains open.** Roughly 4.08 s
elapsed between the primary going dark and the secondary showing its
pattern again. The camera did not cover the notification corner at onset.
The first partial view is not the appearance time. Physical panel power,
loss of the Windows output and loss of usable capture are distinct events.
This video cannot establish the exact delay from source loss to legibility.

**The return is also unqualified.** The recording shows that Windows moved
the test pattern. The screen position of A no longer identified the capture
source. Neither a source switch nor capture of the desktop can be inferred
from the phone video. Without a post-return replay, the advancing worker
counter does not establish image identity, freshness or privacy.

The revised local controller checks both pattern positions and representative
unobscured points before producer launch, rechecks placement during capture
and distinguishes a failed retained Save from loss of the new producer.
Replaying the incident observations offline issued one simulated retained
request and one simulated fresh request. The later live run below exercised
both requests after a successful retained Save.
Keep both screens clear of private material and the entire notification
corner in view for any separately authorized repeat. Retain the independent
[physical timing requirements](../../tests/beta-qualification-plan.md#collection-gates).

### Frozen display interval correction

The retained CSV listed 2.366667 through 16.716667 s. The 15 protected
segments contained consecutive 60 fps pictures 142 through 1002. Rounding
the CSV endpoints up to picture indices selected [143, 1004), losing
picture 142 and requesting a nonexistent picture 1003. The measured
planner reproduced the failure. Fixing only the end left 860 pictures.

For new post-loss requests on owned silent display history, the cache
now verifies the physical end after producer closure and restores the
frame-aligned CSV start. The earlier loss cutoff still wins. Existing
requests keep their frozen endpoints, and audio sessions still require
AAC coverage. No fabricated or duplicated picture is needed.

The [closed display check](../../tests/window-capture.md#retained-display-replay)
replayed the incident through Save using private copies and a bounded
test reservation. The first staging attempt reached the disposable-copy
journal limit. The display check now keeps the verified input copies for
comparison. The resulting silent H.264 MP4 ran 14.35 s. Its 861 decoded
marker strips matched the retained input strips byte for byte. All 861
timestamps matched the primary pattern, none matched the secondary, and
229 values were distinct. This checks only the retained interval.

The build from 4e753a2 reproduced the 861 matching decoded marker strips
and passed 106 offline acquisition controls. Desktop, worker checks and
the controller used matching Core and Windows binaries. The new one-minute
silent primary plan and its first-case rehearsal passed offline.

### Primary power-button interruption on 4e753a2

The corrected candidate rejected the earlier calibration. Six new silent
primary-monitor cases produced a private one-minute calibration for this
build only. All twelve exports decoded to 3,600 pictures each. Paired
source samples agreed. The private receipt passed 27 admission checks
using 61 retained inputs. The isolated UI and worker stayed paused for
40 polls before the separate live trial. No account activation occurred.

One attended power cycle interrupted the primary monitor. The worker
reported display loss, saved the retained history during the outage and
automatically started a different producer and session on return. The
placement guard refused two start attempts while the boards moved.
Both Saves succeeded. The first notice disclosed the missing footage
after loss and both Saves reported shorter than requested history.

| Silent H.264 replay at 1080p60 | Duration | Decoded pictures | Distinct A timestamps | B matches |
|---|---:|---:|---:|---:|
| Before loss, saved during interruption | 14.867 s | 892 | 237 | 0 |
| Fresh session after return | 6.767 s | 406 | 110 | 0 |

Every decoded timestamp marker matched a logged paint of A. Markers
never went backwards and repeated for at most five consecutive pictures.
The first fresh marker followed the last retained one by 18.1545 s.
The two files preserve that separation. A 96 × 54 area-average grid
found at least 89.6% primary background in every picture and no cells
matching the secondary background. This checks for a wrong display in
these exports. It cannot exclude small overlays or establish privacy
outside the saved intervals.

At 10 MHz the warning event followed the start of the last positive
display poll by 0.364 s at most. From the start of the last single-display
poll, the first decoded fresh paint was 7.118 s later and the poll
confirming readiness with advancing frames ended within 8.859 s.
These are software observations. The physical warning deadline and
independently timed acquisition remain unqualified. The controller
paused and stopped the worker and verified UI shutdown and unchanged
startup state. This trial does not qualify game modes or manual restart.

| Artifact | SHA-256 |
|---|---|
| Private calibration receipt | 4046f3cad75b8b38e8b9c9b4977a64a5a10379e565838ff24c754e9827a74366 |
| Retained replay | b7ec1af3f137965195af51b6c6ff789c3e083a264ca00e1cb78f93fc84a043d8 |
| Fresh replay | bda2c610c46b80606758e0f5e0699de4ce75537ba8f75738342c9c00fb0fec40 |

### Physical warning on 4e753a2

**Functional pass for the power cycle.** The maintainer accepted retained
history, automatic return to the selected display, a fresh replay and a
warning visible in the first image after the secondary display recovered.
The physical display interruption limits what this run can establish
about UI latency. The two-second visual target was missed in the phone
diagnostic and remains open for qualification.
The first observed warning came 4.025 s after the primary went dark.
This measures the physical power-button experience. The exact instant
when Windows stopped supplying usable capture frames remains unknown.

The original video has 3,502 distinct presentation timestamps on a
600 Hz time base. All 660 consecutive decoded samples around the loss
matched the ordered video packet timestamps. Seven displayed B clock
values matched the controller log, including the last B paint before
the blackout. Only the video stream was analysed.

| Phone time (s) | Observation |
|---:|---|
| 29.835–29.852 | A disappeared from the primary panel. The far corner of B was still cropped. |
| 31.672 | B showed the last paint from the final positive topology poll. |
| 31.757–31.790 | The secondary faded to a dark screen with a pointer. Its notification corner was in view. |
| 33.860 | The secondary still had no visible warning. |
| 33.877 | The secondary image returned with the amber “Recording is recovering” notice already present. |
| About 48 | A was back on the left and B on the right, consistent with the fresh replay. |

Even allowing one adjacent sample at each primary-off and notice edge
gives about 4.008–4.042 s between those visible changes. The secondary
alone showed 125 consecutive dark samples from 31.790 to 33.860 s.
The early crop prevents continuous inspection of that corner, but
the last pre-blackout B paint preceded the worker warning event.
The recording cannot tell when the UI first rendered behind the blackout.
Earlier event dispatch alone cannot guarantee a visible warning while
both panels lack usable output.

Keep the [physical timing gate](../../tests/beta-qualification-plan.md#collection-gates)
open. The phone is an uncalibrated diagnostic witness. Do not start the
deadline at display restoration or use the worker event as visible proof.

### Window closure with continuous display output

Use the [attended close measurement](../../tests/window-capture.md#selected-window-measurements)
once with a fixed external camera. The earlier attended run verified
code recognition and focus. It lacked an optical interval. Closing the
owned window leaves both displays connected and avoids a topology change.
This tests the target-closed card through the private session and real
presenter. It does not time worker transport or the monitor recovery card.

1. Keep both displays on. At 60 fps or faster, frame the numbered
   primary window and both notification corners continuously. Keep the
   pointer away from the top right. Read the two codes without clicking.
2. Verify uninterrupted output, the actual window close, matching codes,
   focus, retained replay and producer shutdown. Use original video PTS.
   Bracket loss between the last visible window and the first absent
   frame. Bracket notice onset between the last frame without the loss
   card and the first legible loss card. Keep software timestamps separate.
3. Use latest notice minus earliest loss as the upper bound and earliest
   notice minus latest loss as the lower bound. Include clock uncertainty.
   Upper bound at most 2 s passes the diagnostic. Lower bound above 2 s
   fails. A straddling interval, obscured corner, unobserved close or
   display blackout is inconclusive. Record missing notices as failures
   when continuous observation establishes the deadline was missed.
4. Keep production timing open until the worker and independent witness
   meet the [collection gates](../../tests/beta-qualification-plan.md#collection-gates).
   Do not substitute this result for the separate display-loss trial.

#### Attended result on 4e753a2

The private controller used the measured Core, Windows and Desktop
assemblies. The operator reported 895 then 589 with uncertainty before
the challenge was inspected. The recorded challenges were 885 then 589.
The loss code matched. The active code differed by one digit, so the
two-code recognition check did not pass. The phone recording below
separately establishes placement and timing during the transition.

The controller detected closure within 20.728 ms of the start of the
close call. The presenter returned 11.885 ms after detection, or
32.6123 ms after the start of the call. Neither interval measures visible
pixels.

The producer exited successfully and was absent before Save. The private
replay decoded all 373 pictures over 6.217 s. The active card interval
covered 210 saved pictures with 168 distinct paints. Playback continued
through shutdown and the larger of the two coded A/V bounds was 37.316 ms.
The offline checker passed. Replay SHA-256 was
`0a2dc82343b4a31d2470a22ca107003906adf7eebf4860896bdcd53ad93f06f0`.

#### Optical review of the window closure

**The visible warning passed the two-second diagnostic.** The active
card was on the left display and the loss card on the right. Both
displays kept showing content. The small digits in the active card are
soft in the phone image. Preserve the original code report separately
from the timing result.

The original video contained 2,443 distinct timestamps at 600 ticks per
second. All 780 consecutive decoded samples around the transition matched
the video packet timestamps in presentation order. Steps were 10 or 11
ticks. Review used the video stream alone and both displays in the same
camera frames.

| Video tick | Time (s) | Observation |
|---:|---:|---|
| 17,349 | 28.9150 | Last intact green test window |
| 17,359 | 28.9317 | First view of the underlying desktop during the change |
| 17,369 | 28.9483 | Full desktop in place of the test window |
| 17,379 | 28.9650 | Last frame without the warning |
| 17,389 | 28.9817 | Amber “Selected window unavailable” legible on the second display |
| 17,399 | 28.9983 | Warning still legible |

Using the first desktop change gives a 20–40 tick interval (33.3–66.7 ms).
Using the fully changed desktop for the late edge of closure and the
next readable frame for the late edge of the notice gives a wider
10–50 tick interval (16.7–83.3 ms). These bounds describe video sampling
only. They do not calibrate camera exposure, display scanout or the
production worker. The separate display power-cycle observation stands.

### Visible pixels in a controlled window loss on e648456

Could the polling client and the compositor consume the two-second budget?
The earlier phone trial exercised a direct presenter. This diagnostic
added the [polling client](../../projects/F10Recorder.Windows/WorkerRecorder.cs)
and a private status-only peer using the normal named pipe and
[worker protocol](../../projects/F10Recorder.Windows/WorkerProtocol.cs).
The peer used the production video progress, lifecycle, verified window
selection and notification code. It simulated the producer and status
service. There was no encoder, live storage admission or recording worker.

The peer started an attempt and withheld the first frame report. A
[one-second timer](../../projects/F10Recorder.Windows/CaptureHealthSnapshot.cs)
exposed an unconfirmed start. The user could see “Waiting for video”
while the attempt remained eligible to start. A synthetic positive
count cleared the notice. Then the owned, nonactivating window closed
just after a successful check. The next 250 ms poll saw that the original
marker had gone. The target changed from generation 1 to 2. The real
[notice stack](../../projects/F10Recorder.Desktop/StorageNoticeStack.cs)
rendered the warning in a separate window.

Observe the first legible sample in the notification rectangle on an
uninterrupted display. Use only a normally visible, fully opaque window
owned by the test client with zero display affinity. Stop if overlapping
windows, changed bounds, foreground changes or a protected surface prevent
observation. Check the warning stripe, background, title contrast and the
actual text. Measure both ends of each pixel read and all state changes on
one 10 MHz QPC.

| Origin and notice | Native visible and opaque (ms) | First confirmed pixel sample (ms after origin) |
| --- | ---: | ---: |
| Simulated producer launch to “Waiting for video” | 1236.4441 | 1312.0738–1316.4234 |
| Start of window close to “Selected window unavailable” | 389.4052 | 389.5793–394.4150 |

The first startup sample at 1239.9919–1246.6803 ms had no matching
warning stripe. The second sample read “No video frame confirmed yet.
F10 is still trying.” The card cleared within 46.1474 ms of the
positive count. Closing the window took 10.3803 ms. Discovery took
248.0488 ms from the start of closing and the client received the
event after 363.8484 ms. Its image included “Application unavailable.
Select another window to resume.” All 17 status replies used the same
peer and profile. Focus stayed with the original foreground application.

**Both messages were legible in software within two seconds in this
diagnostic.** These intervals bracket the reads. The panel's first visible
output remains unmeasured. A provisional startup message cannot establish failure detection.
The production worker, live video loss, scheduling under recording load
and physical visibility still need a joint measurement. The test read
three small rectangles and kept two matching images. Verify the private
manifest against SHA-256
`5b18c7e9b48717e56d4e7ee3f4627004ab36e7c230b411084a80a23e60a1cf7d`.

## Historical controls and comparisons

The [earlier monitor control](../m0-review/wgc-monitor-comparison-20261025.md)
used another backend. Two archived moving-window exports on 1f0340b
retained all 75 eligible marker positions. Keep the original candidate
boundaries when comparing results below.

Historical CS2 borderless and Fullscreen traces contained 13,585 and 5,378 non-dropped Independent Flip events respectively across their **entire** files, one swap chain each. These totals include time outside capture. The Fullscreen trace lacked the final 0.501 s of worker coverage. Both clips decoded through EOF including audio. Decoded video PTS matched sorted packet PTS exactly, with strictly increasing decode timestamps. This cannot identify the original picture or establish its absolute acquisition time. The [older transition test](../m0-review/capture-recovery-20261025.md) found two stale pictures despite orderly timestamps. Use checksummed source IDs and independent display evidence. Do not assign identity by nearest timestamp or reject static scenes.

On 1eeae94 the selected-window fixture reported loss at 262.61 ms, Save eligibility by 490.62 ms and distinct producer sessions. Retained and recovered clips decoded 433 and 494 pictures. UI status and native window observations lack optical timing. A separate notice-only CS2 trial reproduced minimization without recording. This does not isolate a cause or demonstrate acquisition failure.

### Submission identity in the four retained fixture clips

The four independent six-second recordings below predate the change of mode
experiment. Rechecking them required no live source. For each clip verify the
private manifest, process closure and trace coverage, then use the
[submission validator](../../tests/validate-frame-submissions.py). Require
each PresentMon entry QPC to fall in exactly one render-begin to Present-return
interval on the matching PID and swap chain. Require consecutive ordinals,
successful calls, matching sync interval, no drop and increasing display
estimates for distinct decoded IDs. Check each checksum and its inverse,
then match its submission count to successful DXGI frame statistics.

| Private trial | PresentMon rows in trace | Decoded pictures | Distinct IDs with a matching count |
| --- | ---: | ---: | ---: |
| desktop-01, borderless monitor | 1,016 | 360 | 358 |
| framed-01, framed monitor | 1,014 | 360 | 359 |
| client-01, framed window | 935 | 360 | 360 |
| rate-03, borderless window | 933 | 360 | 358 |

All 1,440 pictures mapped to submissions reported as Hardware Composed
Independent Flip. Counts are per run. Trace totals include setup and teardown.
The checks rejected a changed PID, chain, drop flag, time or display interval
and a missing or duplicated row in each trace (28 negative controls).
Display time here means PresentMon entry QPC plus msUntilDisplayed. It is an
estimate from the presentation path. Independent optical confirmation of the
visible IDs remains open.

Replaying the window rate selector against the decoded packets gives median
selected SystemRelativeTime minus estimated display time of +3.196 and
+2.764 ms, respectively. One sample in each window clip precedes the estimate.
For the monitor clips 355 and 358 output slots precede it. A scheduled slot
cannot establish when Desktop Duplication actually acquired a picture.
No clock was shifted to make these differences positive.

### Measuring desktop acquisition separately

An offline control first reproduced the retained queue and window-stop
engine byte for byte. A private observer built from those sources records
AcquireNextFrame entry and result, LastPresentTime, pointer updates, publication,
selector choice, filter handoff, encode and mux events in process-local
shared memory. The reader keeps desktop and pointer times separate, reconstructs
eligibility at the slot deadline and checks the actual dequeued identity.
A pointer-only update can carry the previous desktop picture.

An initial CPU harness used the uninstrumented selector header. Its validation
failed on missing publications. After fixing the include path the instrumented
selector picked publication ordinals 2, 2, 3, 4, 4, 4 from four synthetic
publications. Forty corrupt or mismatched controls were rejected. A separate
generated source delivered 60 encoder inputs and 60 packets. This verifies
the measurement code offline. Real acquisition, transition freshness and
worker behavior still need separate evidence. The observer is private and
has no storage calibration or product authorization.

| Private SHA-256 reference | Digest |
| --- | --- |
| Four-clip cross-check manifest | ed7ab189d408b6bd09c6a075dfbac4c4017df9ef83c29b72e7375c17be3b31c2 |
| Uninstrumented relink | c8b8529bb1bd69ec70fcf8e4b96e90e63c941ad1cb8d64d31fd9c861bfe18b0d |
| Desktop observer | 474b1f4e39d6154b52173dfff438a30b81e9c7a10e70666114f56b302af7a4d9 |
| Build manifest | 21f43e4bc843d62867ee5ef77fcd21b07a28964d942bf52c99fc181ff708b700 |
| CPU controls manifest | b01c62d9889b732ef62d3ac55460379972f3e337edb765dfee4677b7b64c19a4 |
| Validation manifest | 88fbf800b899ac7b665b1cc1fcf81d41931ae3ad2d425caf4a37305c257a6bc6 |

### A held picture with regular output time

The retained rate-03 clip is a useful negative control. Zero-based window
input 4 supplied picture 365 to output slots 19, 20 and 21. PresentMon
reported submissions 365 through 372 as displayed. The next input timestamp
was 41.712 ms later, although the two reads were only 2.9391 ms apart.
Neither regular packet cadence nor the count of callbacks detects this
hold. The rate selector repeated a real input across three slots. These
observations leave the cause of the upstream timing gap open.

On client-01 the observed dequeue to handoff interval ranged from 0.128 to
4.9344 ms. In 322 of 360 selected inputs the read QPC preceded the reported
SystemRelativeTime. Keep this difference signed and check dequeue, read
and handoff order independently. Do not silently clamp a reported timestamp.
Offline controls rejected pictures displaced by 1.176 s and 3.109 s with
perfectly ordered packets, and flagged the known three-slot hold for review.

### Interrupted primary monitor transition

The first instrumented desktop attempt was **inconclusive**. The D3D11
fixture changed the same foreground window from a framed 1600 × 900 client to
a 1920 × 1080 borderless client and back. The operator independently read
6, 3, 8 in order. All 1,016 logged submissions used one HWND and swap chain,
reported windowed DXGI state and retained focus. At the end of the logged
interval (5.355 s) the fixture could no longer confirm the separate magenta
marker. The guard stopped the producer as the fixture exited. The specific
failed marker predicate was not recorded. No evidence identifies user input
as the cause. The window run was withheld.

The private observer returned one initial cursor-only result before the first
desktop texture. The queue retains the pointer time but the probe requires
a desktop picture before publication. Accounting for that initial probe
separately explains 629 successful acquisitions, 628 publications and 309
selector outputs handed to the filter. All 604 other acquisition results
were timeouts. The trace ends abruptly. It cannot certify normal shutdown.

The MP4 has no movie metadata. Preserve it unchanged. To inspect the prefix,
parse the physical AVC lengths in the media data and compare each complete
access unit with its mux log size. An Annex B filler changes the stored size
by one byte on this path. Verify these sizes and positions against both
complete retained desktop MP4s first (720 packets). Those files have identical
AVC decoder configuration. With their sequence and picture parameter sets,
301 complete access units from the interrupted run decoded. Exclude the
truncated next unit and all unavailable output. This diagnostic cannot prove
final packet timing, the original decoder configuration or file usability.

The prefix contained 300 distinct checksummed IDs and 140 external marker
observations. Raw desktop stamp to acquisition return ranged from 0.831 to
7.424 ms. At return to the smaller window the ordinary layout check rejected
one picture. The framed margins were present, but the prior 1920 × 1080
surface was scaled into the new 1600 × 900 client. Its inverse row, checksum
and visible digit identified the last borderless picture, 878. The desktop
update occurred 9.038 ms after resize began and before submission 879.
This short intermediate surface differs from the multi-second stale pictures
in the historical exclusive test.

| Zero-based output index | Picture | Desktop stamp relative to return start (ms) | PresentMon result |
| ---: | ---: | ---: | --- |
| 238 | 876 | −8.255 | Independent Flip |
| 239 | 878 | +9.038 | Independent Flip before resize |
| 240 | 879 | +26.725 | Composed Flip, dropped |
| 241 | 881 | +38.470 | Composed Flip, dropped |
| 242 | 884 | +58.474 | Independent Flip |

Only 298 of 301 decoded pictures have a corresponding non-dropped PresentMon
row. The trace lacks calls 613, 614 and 616 on entry, including captured
picture 613. It marks 879 through 881 as dropped on return, including the two
captured pictures in the table. Preserve those contradictions. A complete
submission log cannot replace independent evidence of which pictures were
displayed. The operator's correct sequence confirms the phases only.

| Private SHA-256 reference | Digest |
| --- | --- |
| Transition plan | c0cdc2893f0c40603d56265589c2752e70d3d8c497cddff7963d7d47e09ef02b |
| Interrupted desktop manifest | 8fd389b43e3bcb549ec4baad95c2da329463f38cece9e3eab74e2f24ba421be8 |
| Prefix reconstruction manifest | fb9d048e7c2a8e280814e4638f7d65beb3a34e48b506e8d3dfba9b35346db3e9 |
| Partial mapping manifest | b0f094ea97ab2003b19f7b961d732947f279a21e18051280bc95dddfcf67c609 |

### Complete desktop recording with a fixed render surface

The second diagnostic kept the D3D11 surface at 1920 × 1080 across the
same two client-size changes. It used the same HWND and swap chain throughout.
The separate marker moved to the left. The fixture still checked its identity,
visibility, position, occlusion and foreground ownership. The operator read
7, 8, 9 in order before inspection of the stored key. There was no separate
operator confirmation of the marker. The previous trial remains inconclusive.

The MP4 contained one H.264 video stream. All 360 pictures at 60 FPS decoded,
packet and decoded PTS agreed and integer PTS and DTS increased. All 1,174
fixture submissions completed. The native trace recorded 728 publications,
708 acquisition timeouts and one initial cursor-only result before the first
texture. Of 361 handoffs, the 360 packets selected 359 distinct publications
and yielded 359 distinct source IDs. The only repeated ID lasted two frames.
The display control confirmed an unchanged 1920 × 1080, 240 Hz primary monitor.

| Render phase | Decoded pictures | Pictures including the magenta marker |
| --- | ---: | ---: |
| Framed, 1600 × 900 client | 108 | 39 |
| Borderless, 1920 × 1080 client | 132 | 65 |
| Restored, 1600 × 900 client | 120 | 51 |

Two ordinary barcode locations failed at the switches. Re-read the same
two decoded pictures using the previous content layout and new client
rectangle. The framed barcode has a (360, 112) offset in surface coordinates.
The borderless barcode has zero offset. Require a unique checksum and inverse,
the original digit and acquisition within one output period of the resize.
At zero-based indexes 107 and 239 this identifies pictures 613 and 877 at
+8.946 and +3.029 ms respectively. The table counts them by rendered ID.

The maximum selected desktop timestamp step was 33.1131 ms. The raw stamp
preceded acquisition return by 0.0516–3.7389 ms. Relative to the QPC epoch,
decoded PTS minus the desktop timestamp ranged from −8.0668 to +10.3566 ms.
No timestamp or picture was replaced. These measurements cover an instrumented
video-only probe, with no inference about production performance or A/V sync.

**Display correspondence remains unresolved for two pictures.** The 1,009
PresentMon rows included 1,007 non-dropped Hardware Composed Independent Flip
and two dropped Composed Flip entries. The trace omitted submissions 614 and
615. Picture 615 is in the MP4 and also lacks a matching DXGI statistics
sample. PresentMon marked 879 and 880 dropped, although picture 879 was
captured and has a matching DXGI statistics count. Retain the discrepancy
between witnesses. The 358 other decoded pictures have non-dropped rows.
Fixing render resolution alone did not remove the mismatch. The conditional
window recording did not run under this grant.

| Private SHA-256 reference | Digest |
| --- | --- |
| Fixed render plan | 502b651e8a12e563c5b8975f40fa4d3899b4d0256a41e494a504df9caf4553e2 |
| Desktop manifest | 63ee30378882762f28c61bd3cf1c6402a7a4a2e419ff7dea64ca64a4940000d0 |
| Desktop MP4 | 60b940f345007c0bc14b61bce7c1a41f8ad1c9dc6a5981198c1f2a37cf8d7271 |
| Transition analysis | b4e58ec9534214c49017945a37b513615ec324d49bc3dd0b07b1473673b5de24 |

### Selected-window transition and marker exclusion

The separate HWND-only run used the same fixed-surface fixture binary.
The controller rejected a desktop source before launch. The operator read
8, 7, 9 in order. All 1,180 presentations used the selected foreground HWND
and one swap chain. The 360 decoded pictures have 360 distinct increasing
checksummed IDs, split 106, 132 and 122 across the three phases. The
1920 × 1080 H.264 file decoded to EOF with increasing packet DTS and PTS,
decoded PTS equal to packet PTS and a 60 Hz cadence. There was no audio.

The observer reported three size changes, to 1920 × 1080, 1616 × 939 and
1602 × 932. These are capture surface sizes. The client itself returned to
1600 × 900. All 666 raw timestamps progressed. Replaying the rate-filter
queue identified 360 different input ordinals. The largest raw step was
20.8548 ms, or 25.0267 ms between selected inputs. Dequeue to handoff
ranged from 0.1132 to 8.5852 ms. Read QPC minus SystemRelativeTime ranged
from −3.6773 to +20.9134 ms. Output PTS relative to the sampled epoch
minus the selected raw timestamp ranged from −8.9891 to +2.9303 ms.

**Marker exclusion passed on these two clips.** Decode every pixel to
RGB24. For magenta require red and blue above 190 and green below 70.
For teal require red below 45 and green and blue strictly between 125 and
210. Of 746,496,000 pixels per clip, the desktop contained 5,952,000 magenta
pixels (155 appearances of the 240 × 160 marker) and 133,489,677 teal pixels.
The selected window contained zero of either color, including both switches.
The positive control and identity checks support exclusion of these two
specific outside surfaces. They cannot exclude all possible unrelated pixels.

PresentMon supplied 1,019 rows with no missing submission inside its interval.
It marked Composed Flip submissions 613, 614 and 878 dropped. The saved
window included 614 and 878 at indexes 106 and 238. Neither has a matching
successful DXGI statistics count. The other 358 pictures have non-dropped
Hardware Composed Independent Flip rows. The strict comparison failed and
was retained. The important distinction is between fresh client content
available to WGC and an independently demonstrated physical display change.
No observed multi-second freeze, desktop fallback or missing decoded interval
was needed to produce the disagreement.

These are source diagnostics. They do not prove worker admission for a
1600 × 900 start, audio alignment, loss or recovery in a game, or hardware
qualification. Repeating the same PresentMon observation cannot independently
resolve disputed physical presentations.

| Private SHA-256 reference | Digest |
| --- | --- |
| HWND-only plan | 0e6d182cf2d7d185c62b8f276bee241292509a6f231398ff6923d8e86603bf64 |
| Window manifest | a15e63d97f9cca5dbdac30812b48e4ffb0109388a405c5153faa618e26a166d0 |
| Window MP4 | ce895f7cc051cf273679da4da47331b2cc672b43067d8b6817561ad9ca2a3666 |
| Window timing analysis | 939be49a34f6b88ae1a334d99530b11192bf4824abd02d8db0ca0cb2b64aa106 |
| Window pixel scan | 6d122f3cfc18d95b36d2ead1edf8910fe29f5d38bc89281af564b90d499d0ec0 |
| Monitor pixel scan | 949b1622938735062dc1b58f4aa090ce418075cd24e25085ea8b5cef4f1e8f32 |

### Checking each render interval

Could a misplaced PresentMon row explain the four discrepancies? Recheck
each swap chain against the render start and Present return for every
source ID. The intervals did not overlap. Both DXGI counts matched every
source ID and the return times agreed across the two logs. Assign each
PresentMon QPC only to a containing interval on the same swap chain.
Reject duplicates and leave absent rows empty. As a sensitivity check,
substitute a different chain for each row and require zero matches.

All 1,009 monitor and 1,019 window rows had a unique interval. Adding
the reported API duration to each PresentMon QPC placed the end 2–15
ticks before the recorded return on the 10 MHz clock. The assignment
agreed with the earlier analysis for all 720 decoded positions. In each
clip 358 had both a non-dropped row and a successful statistics sample.

| Route and decoded ID | PresentMon | Successful statistics count for this ID | Return to source read |
| --- | --- | --- | --- |
| Monitor 615 | Absent | No | 10.8521 ms |
| Monitor 879 | Dropped | Yes | 6.2057 ms |
| Window 614 | Dropped | No | 9.5285 ms |
| Window 878 | Dropped | No | 4.7476 ms |

One later Present had already returned before each of those four reads.
Choosing the latest return could therefore give a different answer from
the decoded picture. Preserve the decoded IDs. The analysis rules out a
row shift under these bounds. It cannot measure light from the panel.
Another identical trace would leave the same ambiguity. A new experiment
needs an independent observation of the displayed IDs during each switch.
The SHA-256 of the private interval comparison is
`cdf995a19fbcdff79f480b5bd05b67a9eff04acf8e08073c05b207e9e4ce789f`.

## CS2 Windowed in Practice

The owner selected Windowed at 1600 × 900. Both runs observed the same
foreground game process and window, a visible title bar and a client
origin of (160, 90) on the 1920 × 1080 primary. The selected-window
observer scaled the client to 1920 × 1080. The separate desktop run
captured the whole primary. Both traces reported a single swap chain,
Hardware: Independent Flip throughout and no dropped events. The window
geometry distinguishes this case from Fullscreen Windowed.

| Observation | Selected window | Primary monitor |
| --- | ---: | ---: |
| Engine interval | 6.4033838 s | 6.3537253 s |
| Present events in that interval | 1,723 | 1,440 |
| Maximum interval between those events | 11.7832 ms | 14.3297 ms |
| Present events in the full trace | 4,830 | 4,437 |
| Decoded 1920 × 1080 frames | 360 | 360 |
| Output ticks at 60 Hz | 20–379 | 16–375 |

WGC delivered 660 increasing raw timestamps over 5.9942107 s. The largest
gap followed input 4 and lasted 45.8829 ms, spanning eight game Present
calls. Replaying all deltas with numbered substitutes and the recorded
337,335 µs RTC offset reproduced every packet tick. It selected 358
distinct inputs, using input 4 for outputs 3–5 (one-based). The MP4
offset was constant at −333 µs. The equivalent Fullscreen Windowed run
had a 58.3991 ms gap. One run per mode cannot establish a mode effect.

The central-region check described below found no changes of eight levels
or more at window outputs 4 and 5, consistent with the replay. On the
desktop the corresponding outputs were 3 and 4. The desktop demux log
showed a 47 ms interval between ticks 17 and 18, without a raw acquisition
trace. Both video-only clips decoded through EOF with ordered timestamps.
All 16 helper processes exited normally and both trace sessions closed.

## CS2 Fullscreen Windowed in Practice

The owner reported Fullscreen Windowed. Two serial video-only trials used
the same CS2 process lifetime, foreground window and primary display bounds.
The first targeted the window by handle. The second explicitly targeted
the whole primary display after the first trial closed and passed its
checks. Neither route switched sources. PresentMon identified the game
despite its general privilege warning. Each trace contained one swap chain,
only Hardware: Independent Flip events and zero marked drops.

| Observation | Selected window | Primary monitor |
| --- | ---: | ---: |
| Engine interval | 6.4285594 s | 6.3796080 s |
| Present events in that interval | 1,705 | 1,507 |
| Maximum interval between those events | 14.2903 ms | 16.4080 ms |
| Present events in the full trace | 4,640 | 4,486 |
| Decoded 1920 × 1080 frames | 360 | 360 |
| Output ticks at 60 Hz | 22–381 | 17–376 |

The WGC observer delivered 644 increasing raw timestamps over 5.9915201 s.
The largest gap was 58.3991 ms after the fourth input. Fourteen game
Present calls fell inside that raw timestamp interval. Replaying all input
deltas with numbered substitutes and the recorded 372,177 µs RTC offset
reproduced the 360 packet ticks with 356 distinct inputs. Input 4 occupied
outputs 3–6 and input 312 occupied outputs 176–177 (one-based). The latter
preceded a 20.853 ms gap. The MP4 applied a constant −667 µs offset.

All 360 grayscale thumbnails differed in each clip. To check for small
compression differences, reduce the central 960 × 540 region to 96 × 54
grayscale and count pixels changing by at least eight levels between
neighbors. Only window outputs 4, 5, 6 and 177 had zero such changes,
matching the repeated inputs in the offline replay. The monitor clip had
59 pairs below that threshold. The scenes were different and the delayed
desktop selector did not expose raw timestamps. This pixel check alone
cannot identify a stale frame or rank the routes.

Both clips decoded through EOF with ordered packet and frame timestamps.
All 16 helper processes exited normally and both trace sessions closed.
These short observations support testing Fullscreen Windowed on this
setup. They do not establish continuous freshness, worker recovery or a
general workaround for exclusive presentation.

## League of Legends presentation baseline

The owner reported ordinary Fullscreen in Practice Tool. With F10 capture absent from the trial, one eight-second PresentMon 2.6.0 observation returned 1,918 events over 7.9965273 s from a single game PID and swap chain. All were Hardware: Independent Flip, none marked dropped. The longest interval between Present calls was 6.7506 ms at 10 MHz QPC. The foreground window and process lifetime matched at each sampled check. PresentMon warned about short-lived or other-account processes. All rows identified the intended game. The observer exited normally and its named trace session was absent on recheck.

To reproduce with separate authorization, keep the same game setting and observe the foreground gameplay PID with PresentMon v1 metrics and QPC time for eight seconds, with input and GPU tracking disabled. Group rows by process, swap chain, mode and drop flag. Check the first and last QPC and all adjacent deltas. This baseline supports testing both OPT rows. Recheck presentation throughout recording, since capture or notices may change it. No pictures or sound were collected and no F10 behavior was tested.

## League of Legends primary monitor diagnostic

The owner reported ordinary Fullscreen in Practice Tool. The foreground
game process, window and 1920 × 1080 primary bounds matched at each check.
Primary output lookup agreed before and after the run. The same delayed
Desktop Duplication diagnostic as the numbered desktop tests used the
99e42cf graph. PresentMon reported one game PID and swap chain throughout,
despite its general privilege warning. All events were Hardware: Independent
Flip. Of the 3,997 events, 492 preceded the engine interval, 1,452 fell
within it and 2,053 followed it. The only event marked dropped occurred
after engine exit. The largest spacing between non-dropped events during
the 6.3619858 s engine interval was 12.6396 ms.

The video-only MP4 decoded through all 360 H.264 frames at 60 fps. Decoded
PTS matched packet PTS, DTS increased and relative timing followed selector
ticks 17 through 376 within 1 µs. All 360 grayscale 96 × 54 thumbnails
differed. Applying the same reduction to the central 960 × 540 region
gave 359 distinct thumbnails. This shows variation, without proving the
identity or acquisition time of any game picture. All 11 job processes
exited normally and the named ETW session closed.

Together with the selected-window observation, this covers both capture
intents on one ordinary Fullscreen game in separate runs. Neither run
establishes a fix for Legacy Flip or a reason to change a game's settings.
CS2 provides separate observations for Windowed and Fullscreen Windowed.

## League of Legends selected-window diagnostic

The first controller attempt failed during foreground identification because the script referenced an unimported Python module. No tracker or capture started. After correcting that reference, checking the actual foreground identity and obtaining fresh consent, one trial completed. The two observations used different game process lifetimes.

The foreground Practice Tool window on the primary display retained its identity and bounds at sampled checks. PresentMon reported one swap chain, 4,063 Independent Flip events and zero marked dropped across the 17-second trace. Of those, 1,524 covered the 6.3821101-second engine interval. The same general privilege warning appeared as in the baseline. Every CSV row identified the game. This single trial did not reproduce the two-frame Legacy Flip stall.

| Measurement | Result |
| --- | --- |
| Windows Graphics Capture | 680 successful dequeues, renders and handoffs. The 678 empty polls were interleaved with successful delivery. |
| Raw SystemRelativeTime | 680 strictly increasing values spanning 5.9941732 s. Maximum adjacent gap 29.2315 ms. |
| Encoded output | 360 H.264 packets and 360 fully decoded 1920 × 1080 frames. Strict PTS and DTS order, decoded PTS matched packets, six seconds at 60 fps. No audio stream. |
| Picture variation | All 360 downscaled 96 × 54 grayscale frames differed. Compression and small movements can change pixels even when much of the scene is stationary. Displayed picture identity is unverified. |
| Shutdown | All five job processes exited, none forcibly terminated. The named ETW session was absent. |

**Absolute timing remains unresolved.** The observer records the raw value immediately after reading SystemRelativeTime. With a 10 MHz QPC, subtract the raw 100 ns value from the event counter and divide by 10,000 for milliseconds. This difference was negative for 620 of 680 events, with minimum −3.7943 ms, median −2.66985 ms and maximum 26.7934 ms. Do not interpret that difference as capture latency or correct it by shifting PTS. Independent source and display witnesses are still needed to establish the epoch and picture alignment.

For reproduction after separate authorization, bind the original foreground HWND, PID and process birth. Monitor the primary 1920 × 1080 bounds, use the two-slot WGC observer with the selected-window graph in ReplayEngine.cs, cursor enabled, 120 Hz ceiling, first-delivery clock anchor and 60 fps rate filter. Use H.264 NVENC p3 low latency, 20 Mbps CBR, GOP 60, no B frames. Limit to 360 frames and 14 seconds, stop after two seconds without handoff or on source loss. Collect PID-scoped PresentMon v1 QPC events across the whole engine interval. Require one Independent Flip chain, at least 300 advancing acquisitions and handoffs each spanning five seconds or more, and no gap over 125 ms. Decode through EOF and check packet and frame timestamps.

The instrumented observer wrote a single private MP4 instead of worker segments. No desktop source, audio, F10 notices, storage admission, Save or recovery was exercised. The result supports further selected-window testing under ordinary Fullscreen. It cannot qualify SRC-W-OPT or the whole-display route.

## Clock and picture cross-checks

The negative difference also occurs outside League of Legends. Read each trace in recorded order. For every RAW_TIME event subtract its recorded 100 ns value from the QPC sampled by the observer at 10 MHz. Verify each HANDOFF value equals that raw timestamp minus the first raw timestamp. This equality held for every input in the four native traces below. Changing the final handoff by one tick was rejected in each replay.

| Native observation | Negative differences | Minimum / median / maximum (ms) |
| --- | ---: | --- |
| League of Legends window | 620 / 680 | −3.7943 / −2.66985 / 26.7934 |
| Earlier composed monitor control, i09-06 | 64 / 69 | −5.4978 / −3.5758 / 0.5922 |
| Legacy Flip window, i19-45 | 2 / 2 | −1.9756 / −1.39285 / −0.8101 |
| Legacy Flip window, i19-46 | 2 / 2 | −2.0307 / −1.33085 / −0.6310 |

The monitor control stopped on dropped presentations and left a 48-byte file. It supplies event timing only. A different October callback observer also returned three negative differences in 476 calls. Its callback position differs and its media was retired. These comparisons give no basis for a fixed offset or for using the sign to detect stalls.

For the League of Legends diagnostic, the first RTC reading minus the supplied epoch was 334,952 µs. Rounding to 60 Hz selected tick 20. Encoder inputs and packets ran from tick 20 through 379. Rounding each packet to microseconds reproduced every mux input. Each MP4 PTS and DTS was exactly 333 µs earlier than that input, so the file preserved all relative packet intervals. Perturbing one stored timestamp by 1 µs failed this comparison. The conversion from 680 handoffs to 360 encoder inputs still lacks a picture-by-picture witness. Neither clock comparison establishes absolute display or audio alignment.

A separate archived production experiment on 36fc18d (i19-62) supplied a control for the picture reader. Run [submission validation](../../tests/validate-frame-submissions.py) on the original source inventory. Decode the 768 × 64 pixel region at (32, 32) to 32 × 2 grayscale cells using nearest-neighbor sampling. Verify complementary rows and the XOR checksum of the three ID bytes with 0xA7. The 2,197 submissions validated. All 508 decoded IDs matched the retained barcode bytes, with 484 distinct IDs and at most two consecutive frames per ID. Both single-bit corruption and a complementary pair with a wrong checksum were rejected. After subtracting the first value of each series, video PTS minus the corresponding Present-return time ranged from −9.9245 to 33.0797 ms. The [submission counter](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-idxgiswapchain-getlastpresentcount) and [frame statistics](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/ns-dxgi-dxgi_frame_statistics) do not by themselves identify a captured image. This older trial still failed its tracker exit, presentation-mode and strict cadence checks.

## Numbered borderless window and exclusion

**The diagnostic passed for this source and marker.** The first attempt stopped during the initial foreground or geometry check before capture. The second stopped on foreground loss just after the marker appeared. Its 104 handoffs and 48-byte MP4 cannot establish exclusion. No foreground recipient was identified. The third attempt used an explicit click, native nonactivating marker placement and a show/hide focus check before acquisition. Each attempt had separate permission.

Reproduce with the pinned two-slot observer and a 1920 × 1080 borderless D3D11 source drawing checksummed IDs at 120 Hz on the 240 Hz primary. Bind the original HWND. Disable cursor and capture border, cap WGC at 60 Hz and pass through the native relative timestamps with a microsecond encoder and MP4 time base. Use H.264 NVENC without B frames and a six-second cutoff. Omit the production RTC anchor, rate conversion, audio, rolling segments and Save to isolate acquisition. Use PID-scoped PresentMon, record source IDs and Present-return QPC, and validate the submission inventory and barcode using the procedure above.

- All 1,099 source submissions validated across the fixture lifetime. The engine interval contained 766 Hardware Composed: Independent Flip events on one swap chain, none marked dropped. The general PresentMon privilege warning was present. All measured rows named the fixture.
- All 360 raw timestamps advanced. The first 359 yielded 359 decoded pictures with distinct increasing IDs from 364 to 1,083. The last handoff was at 6.0061237 s, beyond the cutoff. The largest raw gap was 33.3726 ms. Subtracting the first raw value reproduced every handoff timestamp. MP4 PTS differed from the corresponding relative acquisition values by at most 0.5 µs. PTS and DTS strictly increased.
- After subtracting the first value of each series, video PTS minus the matching source Present-return time ranged from −3.4149 to 9.0701 ms, with a 3.0268 ms median. The observer read QPC earlier than the raw value on 304 of 360 events. No optical display time or absolute latency follows from these measurements.
- The separate 240 × 160 magenta window at (1380, 640) reported a paint and passed center hit tests. Foreground checks stayed on the source. Of the saved IDs, 102 preceded the marker phase, 120 belonged to it and 137 followed. Full-resolution RGB decoding found no pixel in that rectangle in any frame with red and blue above 190 and green below 70. Maximum red was 89. This covers that specific occluder, not every possible privacy boundary.
- The first offline rawvideo conversion emitted non-monotonic DTS warnings. Repeating with -enc_time_base demux preserved the input precision and produced no warnings. Barcode and marker sample bytes were identical in both conversions. The original MP4 remained unchanged. The earlier 508-frame control and both corrupted barcode checks still behaved as expected.

All seven task processes exited without forced termination and the named ETW session was absent. The production rate conversion, worker lifecycle, clock alignment with audio, visible warning and recovery across mode changes still require independent evidence.

## Offline replay of the 60 FPS selection

The [window acquisition policy](../../tests/window-capture.md#acquisition-and-output-rates) requests up to 120 acquisitions per second for 60 FPS output. The numbered diagnostic above capped acquisition at 60 and bypassed rate conversion. Use its saved IDs to check the filter separately. Use the League trace to test a real 120 Hz ceiling with synthetic labels because its raw images are unavailable.

1. Obtain clock-filter.txt from the pinned SDK Release CoreChecks run. Follow the [clock test](../../tests/audio-clock.ps1) to substitute the first RTC reading and a different value on later frames. Supply the timestamp differences recorded at HANDOFF in a 1/10,000,000 time base. Verify them against raw times minus the first value.
2. Feed one 32 × 2 grayscale barcode per input to the pinned window-stop queue engine. Use the original decoded cells of the numbered MP4 and check each corresponding relative timestamp within half a microsecond. Exclude the last acquisition beyond the recording cutoff. For League, encode ordinal labels 1 through 680 instead of game pixels.
3. Apply the clock expression and fps=fps=60:round=near. Inspect timestamps on both sides. For each output tick, predict the last input whose rounded tick does not exceed it. Compare all output barcode identities with that prediction. Reject an altered final ID and a shifted final tick.

| Inputs | First delivery offset (µs) | Output ticks | Distinct output labels |
| --- | ---: | --- | ---: |
| 680 League ordinal labels | 334,952 | 20–379 | 359 |
| 359 numbered pictures | 0 | 0–358 | 356 |
| Same pictures | 334,952 | 20–378 | 356 |
| Same pictures | 434,952 | 26–384 | 356 |
| Same pictures | 343,285 | 21–379 | 351 |

All input intervals survived the clock expression exactly. Every output label matched the prediction. The longest hold was two frames. All 360 simulated League output ticks matched the recorded packet ticks. This cannot identify the original game picture selected at each tick. The numbered offsets are controlled inputs. Increasing the offset by 100 ms moved the sequence by six ticks without changing any ID. Increasing it by 8,333 µs instead changed the ID at 194 of 358 shared ticks. The first clock reading can therefore affect sampling even when all relative input intervals survive. This is insufficient grounds for a clock correction.

A synthetic run of the diagnostic observer also logged 120 filter inputs and 60 outputs. The reader rejected changed input and output times. Replaying a 60 Hz capped source cannot establish which pictures a live 120 Hz acquisition would supply.

## Live rate conversion on the numbered window

**The video decoded and excluded the marker. Startup freshness remains open.** The first prompt timed out without a registered click or capture. A separately authorized trial on 927df36 used a 30-second start button, then the same numbered source and marker check. The diagnostic observer used the selected-window video graph with cursor enabled, a 120 Hz WGC ceiling, the RTC anchor, fps=60:round=near, production H.264 NVENC options and a 360-frame MP4 limit. Debug logging was enabled. No audio, desktop acquisition, rolling buffer, worker or Save was involved.

- The submission inventory validated 1,100 source calls. During the engine interval, PresentMon identified 764 Hardware Composed: Independent Flip events on one chain with zero marked dropped. All rows identified the fixture despite the general privilege warning. Source and tracker exited successfully, all seven processes closed and ETW was absent.
- All 671 raw timestamps advanced. Handoff deltas matched exactly. The first RTC offset was 304,598 µs. The epoch bracket was 5 µs. All 671 filter input times, 360 output ticks (18–377), encoder packets, mux timestamps and decoded PTS passed the timing comparison. The first raw timestamp was 304.5351 ms after the bracket midpoint. The difference is not a calibrated latency.
- The six-second clip contained 360 decoded frames with 355 distinct, ordered source IDs. There were 100 distinct IDs before the marker, 119 during it and 136 after it. The source retained focus. No magenta pixels were detected across the full 240 × 160 marker rectangle. Relative video PTS minus Present-return time ranged from −1.3030 to 74.8597 ms after subtracting the first value of each series.

### Startup hold

ID 367 occupied frames 3–7 (one-based). ID 378 followed. Raw acquisition timestamps jumped by 83.4161 ms while ten source calls returned and ten PresentMon events were recorded. The next filter input advanced from rounded tick 20 to 25. The filter emitted the preceding picture at ticks 20 through 24. A separate two-frame hold of ID 648 occurred at frames 143–144. Neither event was the earlier two-second Legacy Flip stall.

Replay the 671 HANDOFF deltas with ordinal barcodes and the measured RTC offset using the offline procedure above. The pinned queue engine reproduced the same 360 ticks and all five repeat positions (4–7 and 144). This explains the output holds from input timing without proving why the input gap occurred. No timestamp or threshold was changed.

The trace shows 88.7237 ms between the second completed handoff and the next demand. The first encoder send began 88.7869 ms after that handoff. The debug log places NVENC initialization between the first filter output and the third filter input. The equivalent demand gap was 33.9678 ms in the League diagnostic and 0.0230 ms in the unretimed numbered trial, where encoding had already started. Different acquisition rates, filter graphs and workloads limit this comparison. Isolate encoder startup from capture demand and callback scheduling before attributing cause. Do not mask the gap by retiming output or treating each 60 Hz packet as a fresh source picture.

### Where encoder startup can delay demand

[ReplayEngine](../../src/ReplayEngine.cs) runs the window graph directly with `-filter_complex` for video alone. With system audio it opens Matroska first and reads the graph as a separate `lavfi` input with queue size 32. The [window profile](../../projects/F10Recorder.Windows/WindowReplayProfile.cs) requires mixed system audio. The live rate comparison above used the direct route.

In the FFmpeg 9.0.2 source, follow `sch_filter_send` to `send_to_enc` in fftools/ffmpeg_sched.c. The first frame can synchronously open the encoder before enqueueing. The open callback in fftools/ffmpeg_enc.c calls `avcodec_open2`. The NVENC success message in libavcodec/nvenc.c marks loading the functions. Device and encoder setup still follow.

For an offline check, run the pinned window-stop queue engine with `-loglevel time+debug` and a null output. Generate 0.4 s of unpaced 1920×1080 testsrc2 at 120 Hz, convert to NV12 or upload BGRA to D3D11, set time base to 1/10000000 and apply `showinfo=checksum=0,fps=fps=60:round=near`. Compare wrapped_avframe with the same H.264 NVENC options as the numbered trial. Every run had 48 filter reads, 24 writes and 24 video packets. Measure the largest interval between consecutive fps read log lines, using millisecond wall-clock prefixes. Count writes before the output header.

| Generated video route | Wrapped maximum (ms) | NVENC maximum (ms) | Writes before header with NVENC |
| --- | ---: | ---: | ---: |
| Direct, D3D11 | 7 | 33 | 1 |
| D3D11 through a second null filter graph | — | 42 | 2 |
| Direct, NV12 | 1 | 222 | 1 |
| Separate lavfi input, NV12 | 3 | 154 | 2 |
| Separate lavfi input, NV12 with generated audio | 3, 2 | 151, 141 | 2 |

The last row used copyts and a 0.4 s 48 kHz sine input first, queue sizes 64 and 32, stereo AAC and the same null sink. In every NVENC run the longest interval spanned both the function-load message and the output header. Separating the graphs allowed another output before the header but still left a pause. These observations include scheduling and logging overhead. They cannot measure live acquisition latency or prove the cause of the 83 ms gap. Generated audio bypassed the worker and its pipe.

The archived Legacy Flip traces provide a separate check. Relative to the second HANDOFF_DONE, i19-45 and i19-46 reached DEMAND at 0.7370 and 0.6160 ms, EMPTY at 0.7660 and 0.6445 ms, and first SEND at 59.0420 and 44.6432 ms respectively. Both continued to request frames after SEND. The i19-44 worker log also shows the segment header before repeated zero-frame progress reports. Encoder startup alone cannot account for the sustained lack of pictures in the two observer traces.

### Separate video input on the numbered window

On 69cefb3 the observer used the same window and encoder configuration with `-copyts -thread_queue_size 32 -f lavfi` and timestamped debug logging. This isolates the video input arrangement used with system audio. The run omitted audio, worker, segmentation and Save. The 1,096 submissions validated. PresentMon identified the fixture despite the same privilege warning. Its single chain had 761 Hardware Composed: Independent Flip events during the engine interval, none marked dropped. All seven processes exited and the tracker session closed.

All 704 raw timestamps advanced. Handoff deltas, filter input times, output ticks 17–376, packets, mux rescaling and decoded timestamps agreed. The RTC offset was 284,560 µs with a 5 µs epoch bracket. The 360 decoded frames contained 358 distinct ordered IDs, including 103 before the marker, 120 during and 135 after. Focus stayed with the fixture. The full 240 × 160 marker rectangle contained zero magenta pixels. Relative video PTS minus Present-return time ranged from −1.0838 to 41.6003 ms after subtracting the first value of each series.

ID 365 occupied frames 3–5. ID 372 followed. Five source returns and five PresentMon events fell in the 41.712 ms gap between raw timestamps five and six. Offline ordinal replay with the measured offset and all 704 deltas reproduced all 360 ticks and both repeats at frames 4 and 5.

The timing of demand differed from the direct trial. After handoff three, demand resumed in 0.0827 ms and the queue was empty. WAIT to the next CALLBACK took 48.0645 ms. Two callbacks arrived close together. The next two raw timestamps still advanced by about 8.34 ms each. The 41.712 ms gap followed those two timestamps. The first encoder SEND started after the fifth dequeue. Thus the raw gap and callback delay occurred at different positions in the trace. The observer cannot distinguish delayed notification from delayed execution of the callback. These two single trials do not establish that switching routes improves freshness.

## Retained replay and interruption disclosure

The [selected-window storage contract](../storage-admission.md#selected-window-evidence) prevents reusing the one-minute measurement from the 1eeae94 recovery trial. The actual catalog loader rejected it on the current host with the pinned window-stop engine. The engine and policy matched, but Core and Windows assembly hashes differed. An intentionally wrong host identity failed the earlier host check. No receipt was activated. The old build also contained supervisor and notification changes outside the current main branch. Its warning and recovery timings cannot qualify this build.

On 1f0340b a successful Save requested at or after confirmed window loss identifies missing footage after loss and reports the saved duration. A request timestamped before loss keeps its own endpoint and message. Previously a short retained save reported only limited earlier history. Two [ownership cases](../../projects/F10Recorder.WorkerChecks/ReplayOwnershipChecks.cs) reproduced that omission. The suite passed 104/104 after the change, including a complete interval requested at the loss boundary. This checks the notification text generated from the completed request. It does not measure when a user sees the warning, identify the precise first missing frame or disclose every possible gap.

For the [closed sample checks](../../tests/window-capture.md#retained-replay-from-closed-samples), verify the archived segment digests, simulate loss 250 ms beyond the last listed segment, exclude the warmup segment, request Save and check publication identity, producer closure and rejection after retirement. Run the independent decoder on the eligible source pictures and each saved file. The first sandbox attempt failed at hard-link creation. It was retained separately. The following runs used fresh directories with native hard-link access.

| Private input | Eligible start (s) | Listed end (s) | Saved end (s) | Ordered pictures |
| --- | ---: | ---: | ---: | ---: |
| i19-08, 3374, video only | 1.300 | 2.700 | 2.700 | 42 at 30 Hz |
| i19-08, d71b, video only | 1.300 | 2.400 | 2.400 | 33 at 30 Hz |
| i19-02, 14a8, stereo | 1.600 | 2.600 | 2.600 | 60 at 60 Hz |
| i19-02, 1620, stereo | 1.433333 | 2.783333 | 2.683333 | 75 at 60 Hz |

All four MP4 hashes matched before and after the notice change. The scaled marker positions matched exactly. The 1080p stereo outputs had equal audio and video track durations. In the last case the independently derived AAC boundary excluded the final 100 ms of video. These are bounded exports with a test reservation. They establish neither live worker admission nor perceptual synchronization.

The current [measurement analyzer](../../tests/window_measurement.py) also rechecked 59 hash-bound files from i19-07 on 827c69d. Each of the two historical saves had 372 pictures, at most two consecutive copies and zero excess stale time under the next-paint test with its one-frame and clock allowances. The largest coded A/V bound was 39.346 ms. The archived runs lack transition call brackets, playback continuity observations and a paired notice observation. Controller detection alone cannot fill those gaps.

## Attended notice and closure check

The [close diagnostic](../../tests/window-capture.md#selected-window-measurements) used the queue product built from the 1f0340b source, the numbered 1920 × 1080 borderless fixture, selected-window capture, 60 Hz H.264 and default stereo loopback. A launcher DPI precheck stopped before any capture. After correcting the native argument type and validating geometry in preview, one capture ran. The fixture and encoder exited normally. Continuous playback checks passed on both sides of shutdown. No automatic clip appeared before the explicit retained Save.

The observer reported **444 on the primary display, then 980 on the second display**, in order, before the challenge record was opened. Both matched. The observer reported no interruption, loss of focus or difficulty reading either card. The first card remained inside the checked upper-right rectangle during sampling. The saved interval overlapped 211 pictures from 173 distinct fixture paints during that observation. The [decoder](../../tests/window_measurement.py) found no unexpected tile in the 768 × 384 region across 493 source and 373 saved pictures. The second card followed closure and cannot demonstrate exclusion. Neither card activated the UI in the harness.

The loss card changed displays. [StorageNoticeStack](../../projects/F10Recorder.Desktop/StorageNoticeStack.cs) positions cards using the foreground window at layout time. After closure that may be on another display. This trial did not log the new foreground owner or establish same-display placement. Keep the separate placement work on #19 distinct.

The controller detected loss within 0–29.0814 ms of the bracketed close operation. The presenter returned 15.3558 ms after detection. These bounds cover neither worker transport nor the first visible pixel. The observer confirmed readability without a synchronized optical timestamp. **The two-second visible warning gate remains open.**

Producer shutdown took 203.732 ms after detection. The retained MP4 contained 373 ordered pictures over 6.217 s with stereo AAC. The longest repeated run was two pictures. The analyzer measured zero excess stale time after its clock and one-frame allowances. The two complete coded A/V events had conservative bounds of 35.535 and 33.213 ms. This was a close-only test with a private reservation. It did not exercise restoration, the production worker, the post-loss Save message or a game presentation mode.

## Checking the return to a supported window

The previous analyzer accepted the i19-07 pair even when the second source generation was replaced in memory with the first. The [restore check](../../tests/window-capture.md#selected-window-measurements) now rejects that mutation. The unmodified pair passed with generations 1 and 2, separate sessions, last pre-loss source ID 497 and first recovered ID 532. These IDs include preroll. The numerical difference does not measure missing video duration.

The old archive cannot bound healthy return. The updated controller records when it first observes a closed segment after checking the original target, playback and session health. The analyzer compares it with the start of the restore call and verifies the first recovered picture was painted after the call completed. Synthetic controls accept exactly ten seconds and reject one millisecond beyond it, a changed process, a reused session and a stale picture. This is a private acquisition check. Worker readiness, manual restart and pause during a live transition require separate evidence.

### Live minimize and restore

The bb7b2c9 controller used the same Core and Windows binaries as the attended close trial. One authorized sequence captured the original borderless 1920 × 1080 fixture with stereo loopback, minimized it, saved the retained interval, restored it, then closed it and saved the new interval. Both commands had one selected-window source and no desktop source. The fixture identity and reference scope matched. The generation advanced from 1 to 2 with distinct session directories.

| Observation | Minimize | Close after restore |
| --- | ---: | ---: |
| Controller detection bracket (ms) | 5.0014–22.2400 | 0–23.4601 |
| Detection to producer absence (ms) | 252.5263 | 202.5767 |
| Decoded source / saved pictures | 492 / 372 | 493 / 373 |
| Saved duration (s) | 6.200 | 6.217 |
| Largest coded A/V bound (ms) | 38.319 | 42.657 |

Both post-loss saves followed confirmed producer exit and passed publication identity and full decode checks. The first publication preceded the restore call by 16.4713 ms. Playback checks passed through both shutdowns. Each source had at most three consecutive copies of a picture and zero excess stale time under the analyzer allowances. The four complete audio markers met the 50 ms bound. Both encoders and the fixture exited successfully.

The last decoded source ID before loss was 553. The fixture finished painting ID 554 before minimization. It produced no paints while minimized and resumed at 555. The second source began at 587, painted 489.9885–498.1663 ms after the restore call started. These are publication times, not capture latency. The controller observed its first healthy closed segment **2.7093658 s** after the call started, including the 7.949 ms restore call. This meets the ten-second diagnostic check. The separate saves do not bridge the missing interval. This run did not measure a visible warning, exercise a production worker or test pause and manual restart.

## Retry and pause controls

After consecutive startup failures the monitor and window supervisors could
wait 8, 16 and then 30 seconds between attempts. A source returning at the
start of a long wait could miss the 10-second recovery deadline before any
new acquisition. Both now wait two seconds after the first failure and at
most four seconds thereafter. This reserves a nominal six seconds for the
rest of recovery at the cost of more retries during persistent failures.
Shutdown, scheduling, initialization and the first usable segment still
need end-to-end timing.

The paused window supervisor also used to query the target before completing
a pending reset. An exception there could prevent cleanup and bypass the
retry wait while paused. The supervisor now drains without polling while
paused and checks the target again on resume. The [state checks](../../tests/capture-status.md)
reject stale readiness after a simulated minimize, pause and resume. The
[retirement check](../../tests/replay-ownership.md) exercises the actual paused
supervisor with a throwing provider. Both regressions failed before their
respective fixes. Neither check acquired media.

On resume, a discovery exception before the reset completed left that
request pending. The supervisor treated the same request as a new command
and retried after just 20 ms in the regression run. It now distinguishes
the request present at entry from a later request. The nonmedia resume
check exercises the normal first retry delay, then confirms the supervisor
reports the minimized window without granting readiness. Pause and shutdown
still interrupt the wait.

### Pausing during source loss on 4e753a2

The private control used the measured Windows and Core assemblies, denied
all producer starts and did not open the account catalog. All 192 combinations
of loss notifications, environment resets, pause, stale status, resume and
closure preserved the newer intent. The actual window supervisor completed
a delayed discovery returning a minimized target after Pause. Four more
display resets while paused caused no target discovery. Explicit Resume
requested a new observation, which correctly reported the closed target.

With closed nonmedia sources and the production replay supervisor, repeated
environment resets did not begin another session during 10.548 seconds of
pause. Explicit Resume opened a different session. This tests control flow.
No live acquisition, physical recovery time or real saved output follows
from this control.

**Save during a voluntary pause failed the specification on this candidate.**
A second control used two independent closed-source sessions and the real
cache. Register a two-second nonmedia manifest, stop acquisition and confirm
loss separately for Display and Window. Before Pause, each reported two
seconds and permitted Save. After Pause and retirement, the former session
reported zero, Save was disabled and the request returned a pause rejection.
The test kept its sentinel files. Zero here means no accessible history,
not proof that media was physically deleted.

On 4e753a2 the [host](../../projects/F10Recorder.Windows/RecorderHost.cs) and
[engine](../../src/ReplayEngine.cs) also prevented Save when paused. The
monitor supervisor released retained history on pause. The window supervisor
retired its old session on pause or reset. This conflicted with
[Q11](../release-plan.md) and the [beta decision on paused history](../beta-spec.md#4-capture-video-manual-recording-and-screenshots).
Distinguish a voluntary pause with bounded, confirmed footage from a storage
hold, unconfirmed producer exit or an empty session. Those conditions still
require their respective protections.

Manual recording with explicit new Start after interruption belongs to
[#28](https://github.com/ju57/f10-recorder/issues/28). The current application
does not expose it. Replay Resume cannot stand in for that verification.
Keep this requirement visible for the integrated recovery tests in
[#54](https://github.com/ju57/f10-recorder/issues/54).

| Private SHA-256 reference | Digest |
| --- | --- |
| Pause control manifest | da43a53e15c21a606d11c83a8560bc309dcfd714afa498a6a8694feb05fc3d1c |
| Display and window loss control manifest | 8a7634524a2606264b83efc49297df29d556dfdaf7a9681e509834a4b5eac916 |

### Saving confirmed history while paused

The supervisor keeps the nominated replay session during a voluntary
pause. The cutoff is the Pause command or an earlier source loss. A
previous loss keeps its original reason. An ordinary pause does not
raise a false display or window loss. The supervisor must finish stopping
the producer, release the capture storage guard and confirm the available
interval before enabling Save. Paused footage still needs normal export
admission, reservations, validation and publication. Resume starts a fresh
timeline. A paused restart of the worker has no session to offer.

The [retirement checks](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement)
failed in three new cases on the previous implementation. The first
correction still lost footage if a topology notification arrived immediately
before Pause. A separate worker trial exposed a reply reporting zero
seconds and Save available while the drain completed. The
[status checks](../../tests/capture-status.md) now require a consistent
paused reply. All ten retirement and 22 status cases passed in the
3bb3975 source build. The [offscreen checks](../../tests/replay-precision.md#offscreen-replay-action-checks)
verified the Settings and Overlay actions with controlled replies.

Four private trials used the real worker pipe with closed inputs and
capture disabled. Each admitted one Save while paused, stayed unready
with zero capture processes, published the requested session's file and
quit normally. A restart request while paused did not start a producer.
The source-loss cases explicitly marked the loss in the cache before
Pause. The other cases used the same files without marking a loss.

| Retained sample | Pause without reported loss | Pause after reported loss | Independent verification |
| --- | --- | --- | --- |
| Monitor, video only | 14.35 s | 14.35 s, Display | All 861 decoded pictures matched the completed source segments exactly. PTS and DTS progressed together at 60 fps. |
| Selected window, existing mixed audio | 1.25 s | 1.25 s, Window | All 75 pictures in order at 60 fps, no marker displacement, continuous AAC packet timing, 60,281 decoded stereo samples and equal reported track durations. |

Each pair was byte-identical to its earlier retained export. The private
controller used the existing closed-source test interface and in-memory
storage fixture. It could not activate a live source or publish a catalog.
Separate held-worker checks verified refusal before engine launch, retained
the hold across replacement and preserved the profile and startup state.
The original private video-only receipt passed 27 checks on 4e753a2 with
61 retained inputs and failed the new build's scope check. Do not copy
that calibration to the new worker. These results cover stopped media,
worker commands and output. Live shutdown, session transfer on a real
source return and physical warning latency remain separate observations.

| Private SHA-256 reference | Digest |
| --- | --- |
| Closed worker Windows assembly | 0ba6cb8a1c7599e790d3b2881d7b61340a3cec4239fb12ef8a0d727bba2afd64 |
| Closed worker Core assembly | 7832b90cb31d5735779a43cc925b9fc9f0305a21d1d722b0417c95c75dceec4a |
| Monitor MP4, both cases | 58c33fb05ff39b4c63474ac2810c183dd532f76b95a793067947a3ed7836df51 |
| Window MP4, both cases | 34a2a0b5d550415a1f62f496897df5e566338cf3fab33fec230e5dd09112bd05 |

### Adversarial checks after the first paused exports

The first review found failures outside those four samples. The following
comparisons use controlled transport, files and callbacks. In particular,
the handover check does not create a new live capture process.

| Changed condition | Failure on the reviewed implementation | Regression check after correction |
| --- | --- | --- |
| A second topology change arrives inside the display stop callback | The restart flag disqualified the stopped session | The session survives an environment reset. An explicit restart still retires it. |
| The tail contains separate playback and microphone streams | The reader expected a single AAC stream and could leave zero coverage | Read the declared layout. Two pictures are covered with complete audio and only one with a shorter common tail. Missing or shifted microphone data fails. |
| An export remains blocked while the original window returns | The next source could not open until the old export finished | An empty replacement leaves two seconds accessible even with a concurrent topology change. A usable replacement opens while the export is still held. The accepted file retains the old identity and window-loss disclosure. A fresh request uses the new timeline. |
| Repair or replacement of capture settings while paused | Even a failed repair could remove the only copy of the session | Refuse before disposing the owner. Applying a shortcut or rolling back a failed settings commit preserves the same two seconds. |
| A status subscriber runs during Pause | The callback ran inside the replay admission lock | Notify after committing the pause and leaving the lock. Recheck accepted work before Resume. |
| The same worker reply contains display recovery and a successful Save | Both notices went to one temporary card | The source warning, Save outcome and storage problem occupy different cards. A short monitor interruption is not described as an unavailable window. |

Use the [retirement checks](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement),
[host checks](../../tests/replay-output-demand.md#--replay-storage-host-resume)
and [hidden notice checks](../../tests/storage-controls.md). These supplement
the [status controls](../../tests/capture-status.md). Replacing a capture
session or repairing the engine can require saving the paused replay first,
then resuming or exiting. No check authorizes starting on a different window.

### Rechecking stopped inputs on f4713e4

The private Release worker on f4713e4 repeated all four paused exports
above. The hashes of both pairs were unchanged. The monitor decoder
matched all 861 pictures in each file to the completed segments and
found one tick per frame with PTS equal to DTS. Both window exports
again contained 75 ordered pictures and 60,281 decoded stereo samples.
No capture process started. The stop and storage checks passed before
each Save.

The Windows and Core assemblies below identify this particular test build.
A separate Avalonia build of the same source produced different assembly
hashes. The old monitor receipt passed with its original build but failed
the new scope check before capture. Treat a rebuild as a new candidate
until the identity check succeeds.

| Private Release assembly | SHA-256 |
| --- | --- |
| Windows | 9f3e625d1f87f4b8dfcb96a23084e76f89603edd83a41f8897c0bedc049963a6 |
| Core | c967f43bfa94b62972f82e3806cde703c53801eab086472095b4ace985141edc |

The same worker build passed 15 retirement, 23 status, 106 ownership,
nine host, six held-worker, 218 duration, 106 acquisition plan, 137
catalog, 137 playback storage and 12 runtime checks. Race and durable
storage checks passed. The hidden Settings, Overlay and notice checks
used a separate build from the same commit with controlled worker events.
They verify content and action availability. Physical visibility and
timing still require a live witness.

The [generated audio fixtures](../../tests/audio-clock.md#generated-audio-track-replays)
allowed an additional comparison. Each had eleven one-second segments.
Register the generated source in a closed private worker, prepare all
eleven indexes and check the reported ten seconds. For the loss case
stop acquisition, mark display loss and confirm closure first. Send
Pause over the pipe, require Save to become available while unready,
request restart while still paused and Save the original interval
[1, 11). Compare the published file with the packet output for the
same layout. Independently run the replay scorer for both layouts.

On 3bb3975 the mixed control passed. With separate tracks, ten seconds
became zero and Save stayed unavailable. The log recorded two AAC layout
rejections, one for each candidate tail. On f4713e4 all ten seconds
remained available for both layouts, including separate tracks after a
reported display loss. Every published file matched the reference bytes.
Each decoded to 600 pictures and 480,000 stereo frames per track. The
scorer confirmed channel order, tones and silent intervals. The separate
files contained 944 AAC packets against 472 for the mix, including
preroll. These are generated signals. The check cannot qualify live
two-track input, microphone capture or storage capacity.

| Private comparison | SHA-256 |
| --- | --- |
| Generated segment and reference inventory | 64233d2c29ff8b10bd0a4ae8391413ab4a373f5c5d366c558488edb9434f2c45 |
| Separate published MP4, with and without display loss | cc490d13f71397e2b4f7e8a50d33382c87201b01171f1e93748bd44c2b1f3fe8 |
| Mixed published MP4 | c701cbf3eb6ce6046e5c35a2abb7d1a10d35557e0bb6aed0fa8e36b3b18c2bab |
| Recheck inventory, 42 manifests including two expected refusals | 51a334c884eb6e8f91dcb8120dfa1e450f3ee1f55eab16b2d74593d586b19617 |

### Retention and notice recheck on ca5f559

The second review found ways to lose history or its explanation while
capture was stopped. The following comparisons use private profiles and
controlled events. No screen, audio device or new game input was acquired.

| Condition | Earlier observation | Result after correction |
| --- | --- | --- |
| Change a shortcut during display loss | Two engine starts, zero seconds, Save disabled | One engine start, the same display binding, ten seconds, Save enabled |
| Read the closed manifest during a transient failure | A failed read could discard two seconds | Retry once at confirmation. A later failed availability poll leaves verified history intact. |
| Truncate the published list before the first maintenance pass | An empty list could be mistaken for an empty recording | After EOF compare count and final interval with the publisher. Persistent failure preserves inputs, stops capture and rejects Save. |
| Final transport segment lacks a required audio track | The video endpoint alone is unsafe | Use only the preceding verified boundary. Two unverified rows leave Save unavailable. |
| Read the storage hold during a paused command | Five cases held the engine admission lock over a durable read | Perform the read outside that lock and recheck session, pause, producer and stop state before admission. Both durable and in-memory stops still reject Save. |
| An older export finishes while shutdown is joining a replacement | A disposal error handler could outlive ownership of the profile | Join the handler before releasing ownership. The accepted output and failed inputs survive. |
| Owner callbacks run after a new capture attempt starts | A brief interruption could disappear | Report the interruption once with the current phase. A newer Pause clears the pending event. |
| Loss, Save, and ready events arrive together | The ready message could hide the saved duration and gap | Retain separate storage, source and Save cards. Check their text in the hidden desktop controls. |

Reproduce with the [manifest controls](../../tests/replay-manifest.md),
[retirement cases](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement),
[status controls](../../tests/capture-status.md), [host checks](../../tests/replay-output-demand.md#--replay-storage-host-resume)
and [hidden desktop controls](../../tests/storage-controls.md).
The private Release worker passed 9 manifest, 22 retirement, 24 status,
106 ownership, 10 host, 6 held-worker, 218 duration, 106 acquisition plan,
137 catalog, 137 playback storage and 12 runtime checks. Storage race and
durable stop checks passed. The desktop and portable checks used their own
builds. Hidden rendering verifies content and actions only.

The four paused exports from existing display and window inputs and the
three generated audio cases again matched the reference files byte for
byte. Each ran through the worker control channel with no capture launch.
The independent decoders verified 861 display pictures per file, 75
window pictures and 60,281 stereo samples per file, and 600 pictures
with 480,000 stereo frames per track for each generated audio case.
The earlier private monitor calibration passed 27 checks on the measured
worker with 61 retained inputs. It failed the scope check on ca5f559
before acquisition. Both Windows and Core changed. A fresh qualification
must use the exact candidate intended for the next worker experiment.

| Private input or inventory | SHA-256 |
| --- | --- |
| Release Windows | 50111ace3d3f4165dd773451e3c857cb46057441b5890f2b7c76a4066d346bc1 |
| Release Core | 6b7de1b130a76c21de69c91169cad49198c61cdc00beab0f337c2b028e4695b2 |
| WorkerChecks | ed38f240c953d4c2074c5da01c724c2cc6dacf4bd698cf76e02efe9435079cd9 |
| Inventory of 59 private manifests including the original failures and rejection control, 3,908 files | e651a0649d61a5f86f7744ea10114f6c312f35e1f9f60f796ddad6bc5e85e60a |

### Storage stops and delayed notices on 1d5adf4

The third review identified three races. Each failure was reproduced
before the fix with controlled inputs and no media acquisition.

| Sequence | Before | After |
| --- | --- | --- |
| A replacement producer has no completed segment when storage stops | Two retirement checks lost the earlier session | The in-memory stop and the durable stop both preserve the two manifests, prior segment and accepted publication through shutdown. New Save requests stay blocked. |
| A display change interrupts a running window before a new attempt | Two status checks missed the interruption | Report the interrupted producer once, even when the window remains available. A display change while idle does not invent a loss. |
| A notice arrives during Apply, or a Save result follows dismissal of a source warning | The hidden desktop controls lost the interruption or replaced the Save result with a ready message | Preserve an existing interruption and deliver a new one after Apply. Keep the Save result and its gap information when capture becomes ready. |

Repeat the [retirement](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement),
[status](../../tests/capture-status.md) and [desktop controls](../../tests/storage-controls.md).
The first two groups passed 24 and 27 checks. The hidden controls passed
both the notice and action checks. These tests do not measure screen
visibility. All other [worker groups](#retention-and-notice-recheck-on-ca5f559)
passed again. The seven paused exports again matched the reference
bytes, frame counts, timestamps and audio checks. A shortcut change
during loss kept the original ten seconds and launched no producer.

The private monitor receipt from 4e753a2 failed admission before launch.
A matching earlier build still passed the positive control. The storage
preview for the window describes a separate collection of six acquisitions
with system audio and a 1920 × 1080 fixture. The preview collected nothing.
Neither route supplies a measurement for a 1600 × 900 client.

| Private input or inventory | SHA-256 |
| --- | --- |
| Release Windows | 696b07a232b41b04bb458fa53081038f66c23110667676b4b471ead0f334491f |
| Release Core | 31d5a33e5a04cefc57d71e5b5ee93061580d3fe68c4ac33041de8395d49fe130 |
| WorkerChecks | 276ccbe9f6f6c67f678d61e06a02c449c8954ac1f7ec9e64b2f2040d95a829dd |
| Inventory of 53 private manifests including the original failures and rejection control, 3,755 files | d3e64546fe221b505c84b374cc73b235432b52395bc49a8c3f5e0fa9a08b204b |
| Modeled window return and startup observations | e74e1d362fec4c5ebb46df0df6815cf88b8e23a14a607ef5780f7b8fd0ff468 |
| Static window storage preview | f43e454f9c52b786c5fbd7f355aa319648ab86f75c2329a162dd0d6565a5c300 |

### Pending loss and Save admission on 19996af

The fourth review found a time when the durable storage hold was
already in force but no Pause command had reached the engine. With an
empty replacement and two seconds on the stopped source, the engine
offered Save and accepted a request without reading the hold. After the
fix it refuses both before Pause. The hold read runs outside the replay
admission lock. The engine rechecks which session owns Save. An armed
capture still uses its existing in-memory stop fence. A worker reply that
already shows a hold cannot advertise readiness or Save.

| Controlled observation | Before | After |
| --- | --- | --- |
| Submit Save from the display interruption callback | Offered and accepted against an unfrozen timeline | Refused during drain. After confirmation the new request ends at the retained boundary and discloses display loss. |
| Two display changes between the last poll and the drain | The old sequence could miss the loss when acknowledging the first change failed | The first observation supplies the cutoff. The later change remains pending. |
| Two changes followed immediately by Pause | Both sources froze at the later pause | Both keep the first cutoff and the source-specific gap. |
| A window producer fails and the next attempt begins before owner delivery | The retry replaced the pending failure | A stopped producer leaves one interruption for the owner. An intermediate startup error remains distinct. |
| The client receives readiness followed by loss | An active card survived in one reply and across two replies | Only current readiness is shown. Loss clears an older ready card without removing Save or storage results. |
| Apply a shortcut with confirmed history | The status promised a new buffer even when keeping the session | Wait for confirmation without claiming a restart. |

The initial loss comparisons reproduced the supervisor's earlier order
of calls on the real cache and lifecycle. The corrected display test
enters the engine's loss handler directly with controlled two-second
inputs and calls the real request path synchronously from the notice.
The window failure uses the lifecycle with a controlled owner read.
These are ordering checks. No live loss time is inferred.

The [retirement](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement)
and [status](../../tests/capture-status.md) checks passed 28 and 29
cases. The [desktop checks](../../tests/storage-controls.md) used
the actual client with controlled replies and hidden controls.
The [default synthetic profile](../../tests/window-capture.md) is outside
the storage envelope. Its paused assertions are not counted.

All seven paused outputs again matched the reference bytes, including
the track and timestamp checks described [above](#retention-and-notice-recheck-on-ca5f559).
The window sample listed 1.35 s before Pause. Its verified AAC boundary
excluded the last 100 ms of video, leaving the same 1.25 s as the
[earlier export](#separate-video-input-on-the-numbered-window).
A shortcut change during loss preserved ten seconds, the original
engine context and the display binding. The worker launched no
acquisition process. It refused the earlier 4e753a2 monitor receipt
before prelaunch.

The 300-segment controlled catalog export timed out after 60 s while
other checks were decoding in parallel. The ownership suite passed
105 of 106 checks. Under the same timeout, an isolated run of the
unchanged binaries passed 106 of 106. That case took 54.833 s for
300 copies and 412,660 inventory leaf reads. The earlier 1d5adf4 check
took 58.688 s. Keep the timeout as a failure. The comparison does
not establish its cause or measure live Save latency. The [other
groups](#retention-and-notice-recheck-on-ca5f559) also passed. No
timeout, admission rule or diagnostic baseline changed.

| Private input or inventory | SHA-256 |
| --- | --- |
| Release Windows | d4341ec44bc549e581aadeedd73cb7ed2b65d62ae113f1483951005c382de070 |
| Release Core | a1fadcbad8262e72acf4d219a22570d1fa7cdb56a437c1e3730c27db5ad3840c |
| WorkerChecks | f7a43202b32a26e4d3d5abe98badec51d645042acf22b8bd83b7315756a7979a |
| 73 private manifests including the original failures, timeout and rejection control, 6,431 files | e88e4ce3ef25490e6d8c8d6e4db391e11be3b0512e516a34e98e6646e0e124a3 |

### Storage status and interruption causes on ef58e80

The fifth review found two ways to mislead someone trying to save the
last footage. Three controls reproduced them before the fix.

| Observation | Before | Verified behavior |
| --- | --- | --- |
| An active reply still says “F10 to save” while the metrics report a storage hold | The worker removed readiness and Save but kept the instruction | The worker removes the instruction. Tray, settings and overlay show the hold. Resume intent and an accepted result survive. |
| A producer reports an audio error with no evidence of display loss | Saving the last two seconds attributed the gap to the display | The engine freezes before notification, waits for that stop and reports an interruption. A separate window case keeps the accepted export across an empty replacement. |
| The first poll reports an interruption after recovery | The card blamed the selected window | A late event alone gives “Recording was interrupted”. An observed closed window retains its specific notice. |

A display change or an isolated display video stall still identifies the
affected capture. An audio failure or encoder exit alone cannot do so.
The desktop receives a short progress failure message. Encoder diagnostics
remain in the local log. The [controlled checks](../../tests/replay-ownership.md#monitor-interruption)
do not exercise a live source or measure the time until a notice is visible.

The pinned build passed 30 retirement cases, 29 capture status cases,
106 ownership cases in isolation, 218 duration checks, 106 acquisition
controls, 15 clock and identity checks, nine manifest checks and both
137-case storage suites. The independent output validator passed 82 cases,
volume reservations passed 31 checks and producer recovery passed four.
The volume report also records two costs. The first inventory reader
expected 33 verdicts and stopped. The corrected reader checks both cost
records separately. Source checks, release and Avalonia builds, architecture
checks, portable rules, controlled worker and hidden desktop checks passed.
The existing loopback allocation advisory remains.

Seven paused exports from closed samples matched the [reference
outputs](#pending-loss-and-save-admission-on-19996af) byte for byte.
Both monitor decodes matched all 861 pictures. Both selected-window
decodes matched 75 pictures and 60,281 stereo samples, including the
verified 100 ms trim. Three synthetic audio cases each decoded 600
pictures and 480,000 stereo frames per track. Only the three cases
with an injected source loss reported that source on Save. An unrelated
shortcut change preserved ten seconds of history during loss.

The worker launched no new acquisition in these export checks.
The private monitor receipt for 4e753a2 failed admission on this build.
No capacity measurement, account activation, physical timing or game
qualification follows from these checks.

| Private input or inventory | SHA-256 |
| --- | --- |
| Release Windows | 44efc8e1a268e39c3967ef8f8ec1ecc2ed7e9b8db485526b536df10929aee36c |
| Release Core | d1e5f07fd3b9b7d52c7747bbb85c46c12fae58729026c552a24acceb0856c60a |
| WorkerChecks | 4e84a5f1cddfa3368302664348561c14ae0f28f0f05c944d722d311984e2d6b1 |
| 69 private manifests including the three reproductions and refusal controls, 5,671 files | 9c57ae2673ea3e5980eecae6f8955f3de517bf6cbb658818a073717768b2ba73 |

### Pause and Resume notices on a5e4acf

A system change could be reported as a lost window even when the target
was still available. A storage hold could be described as missing footage.
The desktop could also replace the saved interval with the Resume notice
in the same update. Controlled tests reproduced all three failures. The
worker now keeps the earliest cutoff, attributes a loss only to an
observed cause and gives the same storage refusal to the shortcut and
control channel. Save and Resume can be read and dismissed independently.
Stale readiness cannot make a paused export claim recording continues.

The [offline checks](../../tests/replay-ownership.md#monitor-interruption)
passed 30 retirement, 29 capture status, 106 ownership and 11 host cases.
The desktop passed both notice and action checks and all 28 profile entry
checks. A deliberately incorrect existing profile failed only the intended
case. The storage and output suites from the [previous verification](#storage-status-and-interruption-causes-on-ef58e80)
passed again, including withdrawal of the private catalog. Source checks,
the product and desktop builds and architecture checks passed with the
existing loopback advisory.

All seven exports matched the previous files byte for byte. Full decoding
confirmed 861 pictures per monitor case, 75 pictures and 60,281 stereo
samples per window case and 600 pictures and 480,000 stereo frames per
track in each generated audio case. Exactly three exports reported the
injected losses. The shortcut change preserved all ten seconds. These
tests used closed inputs with zero acquisition launches. The old monitor
receipt still failed admission. No new live timing, game qualification
or storage measurement is implied.

| Private input or inventory | SHA-256 |
| --- | --- |
| Release Windows | 5a45bd97ed579e547c705d51b2af97317cf95d767dfdcc90f9f9df4ab688bc59 |
| Release Core | 036d4a4161d32208e3217b92fd14416ec29230547a69908a20a424639126e467 |
| WorkerChecks | cc65edc525c3b98b87433b4b4d395b595d1684fdad3476c063d14afb3ddd9194 |
| 72 private manifests including the original reproductions and refusals, 5,627 files | c71711f7d33ef6a9283310be71807f1956966169702335dc86477ed0cffb05c6 |

### Save rejections and queued outcomes on 85937f0

**Before the engine exists.** The worker and shortcut returned “Recording
preferences loaded” for three different refusals. The new host tests start
with an existing stop, a failed first admission and an empty voluntary
pause. The first two now explain the storage block. The third reports a
pause without confirmed footage. A fourth control preserves the original
profile activation instructions. None of the four requests started capture,
accepted a Save, cleared a hold or wrote startup settings.

**After an accepted Save.** The first result in a worker update could
disappear before display if the next request found no new footage. The
hidden desktop test reproduced this with a two-second interval after
display loss. It now checks both dismissal orders for Saved plus Skipped
and Saved plus Resume. The interval, gap and original request time remain
available independently. A burst of five outcomes and a rejection reused
three passive result windows. Another 64 results can wait, after which
the desktop warns about overflow. These controls check presentation
state and actions, without measuring physical visibility or claiming the
full Captures history.

The [worker checks](../../tests/replay-ownership.md#monitor-interruption)
passed 15 host, 30 retirement, 29 capture status and 106 ownership cases.
The desktop profile checks passed all 28 cases and detected the one
deliberate mismatch. The previous storage, source, build and architecture
checks passed again with the same loopback advisory. The seven exports
from closed sources matched the [previous verification](#pause-and-resume-notices-on-a5e4acf)
in bytes, start, end and gap disclosure. Full decodes matched again.
No acquisition ran. The monitor receipt for 4e753a2 still failed admission.
The monitor identity checks cover replay. Screenshot selection on a change
of primary display is separate and remains unverified.

| Private input or inventory | SHA-256 |
| --- | --- |
| Release Windows | 5150ae6bfd0465d185ba8583a224de11f06af0eab2a527547fe80504a961263f |
| Release Core | 2090f68d2dfdeed9020dd9c2b96fd954c13a5fdfaf53af7bb7e69dc99560c1ba |
| WorkerChecks | 33b77e6df035152e36b207b1dd594e512a91dd03729cb9cdf6024978d9fdf8bb |
| 64 private manifests including the original reproductions and refusals, 5,096 files | ef911a53d9f3be3dbfd892c866b25b389814af54ff8417ca7bfd5aba03b3b919 |

### Keeping the result across worker changes on d50dabc

The next controlled repair had two admission points. Removing the
measurement before replacement left the retired engine reachable on
50ab06d. Removing it at the last Resume check could leave a false
running indication. The [host](../../projects/F10Recorder.Windows/RecorderHost.cs)
now drops the disposed engine reference. The shortcut and Save command
both explain the storage hold. Refused Resume preserves the pause. The
private tests require an explicit successful Resume after the measurement
returns.

A completed Save survived an engine change while its duration and
interruption notice disappeared. The outcome and the notice now travel
together even across replacement. The test queues delivery until after
the change, polls twice and checks for one result with the original
interval and cause. The UI also removes a queued request's progress
message on promotion or completion. A separate active result remains.

The supervisor can have three accepted Saves from different sessions
and one additional cleanup pending. At four pending retirements it waits
between producers with the confirmed replay available. Shutdown or reset
can still retire the final session. The [retirement checks](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement)
include the same pressure without any accepted Save.

### Atomic manifest replacement on f872a14

Four runs on d50dabc failed to replace the MKV segment list at updates
138, 200, 154 and 168. A separate loop of 2,000 atomic replacements
received five Windows access denials. All five succeeded on the
immediate next attempt with the same arguments. The competing reader
or other cause of the original errors remains unknown.

The [manifest publisher](../../projects/F10Recorder.Windows/ReplayManifestStream.cs)
now retries that atomic operation once on Windows access denied. A
persistent denial keeps the previous list and the temporary file for
diagnosis. Other failures propagate. The controlled conflict suite
passed 8 of 11 before correction and all 12 with the bounded retry,
including a persistent failure and a different error. It passed again
on the separate e648456 WorkerChecks build. No producer or recording
was needed for these checks.

### Isolated window admission on e648456

Could a window session use its own private measurement throughout the
worker lifecycle? A selected window could previously use only the account
catalog. The isolated monitor worker explicitly rejected that source.
A second problem appeared during the offline controls. Replacing the
file with a valid serialization of the same model left both an earlier
lookup and the running storage guard satisfied.

A [bound window receipt](../storage-admission.md#selected-window-evidence)
now identifies the protected directory, duration and exact bytes.
The ordinary window route retains its account location. Private
qualification takes a separate binding for the one-minute window,
a named playback endpoint, one mixed track and a 1920 × 1080 client.
The worker passes it through admission, the final launch check,
supervision and retained Save demand. Never substitute monitor data,
a different endpoint, a different client size or a different catalog.

The [catalog controls](../../projects/F10Recorder.WorkerChecks/WindowStorageChecks.cs)
loaded six synthetic acquisition records and their paired exports on a
fictional host. The private lookup succeeded for that controlled
identity only. Changing a single whitespace byte left the numerical
revision equal but invalidated the earlier selection. A writer and
removal also blocked use. The simulated active guard requested a stop
on replacement. A paused host using the real loader refused Resume with
missing, damaged and withdrawn evidence. It kept the pause in memory
and on disk without starting a producer.

The current [storage preview](../../tests/window-capture.md#selected-window-storage-preview)
is unchanged. Positive launch still requires six qualified sources,
independent review and issuance for this exact build and machine.
The preview started no recording. The older 4e753a2 monitor receipt
failed ordinary admission again with a capture argument or scope
mismatch. Neither a source change nor reuse of the earlier receipt
can establish live window recovery.

### Closed worker verification on e648456

The combined Release build used the same Windows and Core files for
the application, worker checks and UI checks. Separate builds from
the same commit included different symbol paths and different hashes.
Use the combined set for this comparison. The following counts are
controls on one host. No game qualification is implied.

| Check | Result |
| --- | --- |
| Ownership, retirement, status, host, paused worker | 106, 31, 30, 22 and 6 passed |
| Catalog, playback storage, acquisition controls, storage runtime | 140, 137, 106 and 12 passed |
| Output validation, reservation assertions, producer recovery | 82, 31 and 4 passed |
| Profile entry | 28 passed and the deliberate mismatch failed in the expected check |
| Separate e648456 worker build | 218 duration and 12 manifest controls passed |

The [closed worker comparison](#pause-and-resume-notices-on-a5e4acf)
repeated all seven exports. Each trace showed one accepted request,
available footage in pause and zero capture launches. Each MP4's
SHA-256, start, end and source-loss field matched the corresponding
85937f0 output. The display pair had 861 ordered pictures each and
matching PTS and DTS. The window pair had 75 pictures and 60,281
decoded stereo samples each. Only the interrupted member of each
pair reported the gap. The three generated audio cases preserved
600 pictures and 480,000 stereo frames per track. These are exports
from closed inputs. A live worker pause and restart during an outage
still needs verification.

| Private input or inventory | SHA-256 |
| --- | --- |
| Release Windows | 35c1c9709f35cbcbbed0e8a670737a39b4361c329681a1130fa31f4a4e5ea9e6 |
| Release Core | 0e432b6ef3e588ab6f0a81a36258894363bf2ce2a6a32dd6165cf08c701a1f8f |
| Release Desktop | d2508874dcc37e72f4cd4afe9b3f6cf527926b4228330fad7a1f359829f608fc |
| WorkerChecks | 75d7f4f0e677fd782d6522a451600bdbce1ee79333ed14c18e3b5b844586f7a1 |
| 91 manifests, including refusals and rehearsals, 9,481 files | e8fb1e701cde286cb16d61bd802eeccf06351178f03649f9117de5c64c51f8c9 |

### First positive encoder count and readiness

The two earlier monitor interruption journals contain four producer
lifetimes. Start each comparison at the first worker status reporting
that producer's PID. Bracket the first positive count and first ready
state using the start of the preceding negative query and the end of
the positive query. Subtract the latest and earliest possible times
of the initial PID observation respectively. These are polling bounds,
not process launch times, acquisition timestamps or physical observations.

| Earlier trial | Producer | Positive encoded count (s) | Ready (s) |
| --- | --- | --- | --- |
| First | Original | 0.162–0.261 | 3.610–3.716 |
| First | Replacement | 0.442–1.571 | 3.387–4.419 |
| Second | Original | 0.173–0.294 | 3.566–3.679 |
| Second | Replacement | 0.472–0.599 | 2.548–2.653 |

Bounds are rounded outwards. The second trace and a local clock check
gave 10 MHz. The first comparison assumes the same frequency. Both
replacement producers initially exposed the previous session's buffer.
Its duration cannot prove that the new producer is healthy. The first
replacement's positive sample was queried 1.521 s after the initial
query. A long polling gap makes a 1.5 s cutoff ambiguous. Do not equate
absence of a report with established source loss or count a starting
notice as a timed failure. Any early feedback must preserve startup,
privacy, storage admission and the previous confirmed history.

The local recheck verified the journal digests, separated the three
Save envelopes from the status samples, and retained the exact
intervals. Its SHA-256 is
`9b8cbcd9261fa10855c88ef4a38fb56bdfd41cbe0cbcaaee56ae9881b661e5bc`.

## What desktop output timestamps establish

The CPU replay in [the native delay controls](../../tests/ffmpeg-delay-capture.c)
used five seconds at 10 MHz with 120 input pictures per second, each ready
1 ms after its timestamp. The selector matched the predicted newest eligible
input at each of 300 output slots. With only the first input, all 300 slots
repeated it. Removing inputs from 1 s up to 3.5 s still gave 300 outputs,
including 150 consecutive uses of one picture before new input at slot 210.
Withholding all inputs until 2.5 s yielded only slots 150 through 299.

Desktop Duplication can time out on an unchanged screen. Once a picture
exists, regular output timestamps alone cannot establish that acquisition
continued. Repeated pixels alone cannot establish failure either. These
controls exercise the selector, without measuring any monitor or game.
A changing numbered source and an independent presentation trace can
distinguish stale pictures from a static scene.

## Numbered borderless desktop

On 99e42cf the primary output lookup and independent display preview agreed.
The same numbered borderless fixture filled the 1920 × 1080 primary at
240 Hz and submitted at 120 Hz. The diagnostic used the required delayed
Desktop Duplication graph from the Windows assembly, a separate lavfi input,
cursor, reference H.264 NVENC options and a video-only MP4. The engine
confirmed delayed timing. Between launch and exit PresentMon logged 758
Hardware Composed: Independent Flip events on the fixture swap chain, none
marked dropped. The fixture retained focus and reported windowed DXGI state.

All 360 decoded pictures had valid checksummed IDs. Each of the 358 distinct
IDs mapped by submission count to successful DXGI frame statistics. The
separate magenta panel occupied the sampled area on zero-based frames 107
through 226 inclusive. No magenta samples appeared outside that interval.
The [selected-window comparison](#separate-video-input-on-the-numbered-window)
excluded the same panel. This confirms the expected difference on the two
diagnostic paths, without testing a switch between them.

The first IDs were 404, 406, 406, 406, 411. No later ID repeated. The
largest step between the corresponding Present returns was 41.708 ms.
The demux log paused for 43 ms between ticks 15 and 16 during encoder
startup. The logs do not establish why the picture repeated. The first
360 selector ticks ran from 14 through 373 at 60 Hz. Relative MP4 PTS
matched those ticks within 1 µs. Subtracting each picture's Present return
from its epoch-based output timestamp gave a median 1.199 ms and maximum
35.123 ms. These are clock comparisons, not acquisition or display latency.
There was no raw acquisition trace, audio, production worker or source loss.

## Numbered window on the primary desktop

The same delayed desktop route on 99e42cf recorded a 1600 × 900 client
inside a standard titled window. Both teal margins and the contrasting
title strip were present throughout the 360 decoded frames. The separate
magenta panel occupied the sampled area on frames 106 through 224 inclusive
(zero-based), with no magenta samples outside that interval. Both focus
checks and the windowed DXGI state held. PresentMon reported 758 Hardware
Composed: Independent Flip events on the fixture swap chain during the
engine interval, none marked dropped. The same presentation label occurred
in the borderless trial, so the label alone cannot distinguish the modes.

All 359 distinct checksummed IDs matched successful DXGI frame statistics
by submission count. The first IDs were 406, 408, 408, 411. Only 408
repeated. The demux log again showed a 43 ms interval between its second
and third ticks. The maximum step between sampled Present returns was
25.031 ms. MP4 PTS followed ticks 15 through 374 at 60 Hz within 1 µs.
The output timestamp minus the corresponding Present return had median
5.884 ms and maximum 18.877 ms. The same timing and worker limitations
as in the borderless diagnostic apply.

## Selected client of the numbered window

The WGC observer targeted the original window handle throughout a separate
run of the framed fixture. The reference graph captured the 1600 × 900 client
without its border and scaled it to 1920 × 1080. The fixture retained focus
and windowed DXGI state. During the engine interval PresentMon logged 761
Hardware Composed: Independent Flip events on the fixture swap chain with
none marked dropped.

All 360 decoded frames had different, increasing checksummed IDs (362 to
1080), each confirmed by DXGI statistics using the submission count.
The source logged 105 of these IDs before the separate panel, 120 while
it was visible and 135 after. Neither the magenta panel nor the teal
background appeared in the 96 × 54 grid sampled on every frame. The
projected panel interior also had zero magenta samples. The same grid
detected both colors in the [monitor recording](#numbered-window-on-the-primary-desktop)
(9,520 magenta and 505,205 teal samples). This tests the chosen markers,
not every possible disclosure.

All 672 increasing raw timestamps reached the rate filter. The longest
interval was 20.8561 ms. The first timestamp was 281.134 ms after the
epoch midpoint. The filter model selected 360 different inputs. Pairing
those timestamps with the decoded IDs gave a median 11.328 ms from
Present return to raw timestamp (3.219–20.664 ms). This pairing depends
on the filter model. The packet clock survived muxing with a constant
−333 µs offset. This video-only observer run did not exercise the worker,
audio, source loss or recovery.

## Production verification boundary

**Historical limits before 0dfe9d7 and b4154c5.** The selected-window worker
could not start at the tested 1600 × 900 client size. The observer scaled
that client to 1920 × 1080. The worker's session check required a 1920 × 1080
client at startup and after a generation change. A running session could fit
a resize into its fixed canvas. A new session waited for the reference size,
including after a supported window returned smaller. The
[Native profile](#native-window-evidence-at-1600--900) now has its own scope.

If video stalled while the original window stayed open, returning to a
supported presentation without a new window generation could leave the
worker waiting. The original options were to minimize and restore the
window or select it again. The handle alone could not establish fresh
delivery. The [motion check](#recovery-on-the-original-window) adds a
conditional route back to normal admission. The ten-second bound on the
live worker remains unproven.

On the [1d5adf4 build](#storage-stops-and-delayed-notices-on-1d5adf4)
the 54 retained pre-quit reports from i19-44 still first indicated a
video stall at 1.81 s. Holding the count at one gave the same result.
Increasing it at each report never triggered a stall. Before the first
report, an otherwise clean health snapshot was healthy at 14.99 s and
unhealthy at 15 s. Neither snapshot flagged interrupted window video.
A report-based timeout cannot alone guarantee a visible failure in 2 s.

In a separate model, call `WindowReplayBinding.Verify` and
`WindowReplayProfile.CheckDelivery` 44 times with the same window and
process lifetime. At a nominal 250 ms per poll this represents 11 s.
The uninterrupted control was eligible on the first poll. After a
video interruption, clearing the stall flag alone never made the same
generation eligible. Changing the handle also failed. Observing the
original window minimized with a new generation at poll one and
restored at poll two made it eligible at poll two. These calls tested
eligibility only. They did not wait for a clock, open a real window,
start a producer or prove fresh pictures.

The [identity-only check](../../tests/window-capture.md#isolated-window-identity-checks)
ran with the paused worker and its real control channel after the resume
fix. The fixture passed the geometry check at the reference size and failed
it after resize. Restoration produced a fresh generation. A substitute
window in the same process with the same title required explicit selection.
The worker and fixture closed normally. This check acquired no media and
could not measure live recovery or visible warning time.

Every row now has a game diagnostic. The monitor probes bypassed the
worker and did not expose raw acquisition timestamps. Rechecking the
one-minute window receipt with the 99e42cf queue build still failed in
the catalog loader. The engine and policy matched, but Windows and Core
assembly identities differed. The same rejection occurred on the queue
build with the resume fix. The ordinary storage coordinator requires
qualified headroom before acquisition. No receipt was activated and no
storage check was relaxed. A production run requires matching evidence.
Keep the six rows open pending the remaining source, transition and timing
checks. The independent release checks remain separate.

### Separating client size from output size

The following comparison predates the second Native profile.

The 1600 × 900 and 1920 × 1080 diagnostics can produce the same normalized
WGC arguments. The width and height in that graph describe the output.
The window identity check also survives a resize. Neither one proves the
client size when the producer starts.

The launch check in this comparison reads the client rectangle before storage admission
and again after admission immediately before process creation. It checks
the original selection separately. For a 1920 × 1080 client the request
uses the original v1 scope. For other positive dimensions it hashes the
ordered width and height with the original recipe under a separate source
identifier. This preserves the endpoint, exporter, duration and argument
bindings. An invalid or unreadable rectangle cannot match. A sampled check
cannot make Windows process creation atomic with a resize. The fixed output
canvas and running-session resize behavior remain necessary.

The [controlled catalog tests](../../projects/F10Recorder.WorkerChecks/WindowStorageChecks.cs)
held all other inputs fixed. Using the old recipe alone gave the same
request for both clients. With the new binding, the storage coordinator
rejected the smaller request against an otherwise matching v1 model before
acquiring the capture guard. Changing height by one pixel, swapping the
dimensions, changing duration, endpoint or arguments each changed the
request. The [identity check](../../tests/window-capture.md#isolated-window-identity-checks)
also rejected a previously matching scope after a real resize. These are
nonmedia checks. At that point the catalog accepted only v1.

**Controlled 1600 × 900 experiment.** A digest alone could describe six
observations even when one came from a 1920 × 1080 client. The generic
receipt builder validates the paired export metadata but cannot inspect
the rectangles behind that digest. The test therefore checks each rectangle
against the requested dimensions and links it to the acquisition identity
and capture command at the same position in the receipt. Substituting any
one of those three fields at each of the six positions failed even after
recomputing the digest. Missing observations and a digest over a different
order also failed.

The ordinary reader rejected the synthetic receipt specifically because
its scope differed from the v1 profile. In a separate test, a controlled
catalog callback supplied the matching model to the storage coordinator.
Removing one observation caused the coordinator to request a safety stop
on withdrawal. This exercises the guard without starting a producer.
It neither measures capacity nor establishes the origin of real observations.

**Earlier proposal for fixed 1080p output.** A 1600 × 900 client with
explicit 1080p output would need an additional measurement. The owner
selected Native at 1600 × 900. The following conditions describe the
separate fixed-output proposal, which remains outside this change.

1. Select the receipt by the original window's current client width and
   height, output recipe and requested duration. Require a separate,
   versioned receipt. Reject missing, conflicting or mismatched evidence.
   Never try a monitor receipt or the nearest available size.
2. Independently measure the new cell under the
   [selected-window storage contract](../storage-admission.md#selected-window-evidence).
   Bind client rectangles and window lifetimes to all six acquisitions and
   their paired exports. Preserve the existing host, volume, audio, growth,
   held-out and closure checks. Rehashing an existing receipt supplies none
   of this evidence.
3. Use the same cell for Apply, resume and prelaunch. Pin its revision to
   the session for supervision and retained exports. If the original
   window returns at a different size, check that new cell before starting
   a fresh session. Retain the old session's evidence for accepted saves.
4. Before enabling the cell, test withdrawal, replacement during admission,
   resize during launch, return without a matching receipt, and export of
   accepted footage during recovery. Verify real acquisition, warning and
   recovery timing on the final candidate.

The fixed-output proposal issued no receipt. The later [Native measurement](#native-storage-measurement-and-active-save-on-0ce6b60)
applies only to its own client and canvas.

**Isolation is a separate constraint.** On 85937f0 the three static previews
for window storage, window privacy and playback acquisition did not start
capture. The window storage preview still describes the existing #19
cohort. Its one-minute cell takes six independent sources with system
playback. The [private worker reader](../../projects/F10Recorder.Windows/ReplayCalibrationCatalog.cs)
rejects a window when given the private monitor binding. Without that
binding the ordinary window reader uses the account catalog. Neither
path can use a separate private window receipt in this build. A private
window experiment would need a source-specific binding checked from
admission through prelaunch, supervision and replay export. Withdrawal
or a different revision must stop use of that binding. Keep #19 and all
account activation separate. The [e648456 reader](#isolated-window-admission-on-e648456)
supports this separate binding. The [active Save check](#native-storage-measurement-and-active-save-on-0ce6b60)
used it on the subsequent build.

## Same-window delivery after a quiet interval

On 20 December, two controlled observations separated the following cases.

1. Can an existing input produce a burst of repeated pictures after a real
   pause in presentation?
2. Can a new reader opened during that pause distinguish a single static
   picture from subsequent motion on the original window?

Both ran on the same host as the prior game diagnostics. Each used its
own nonactivating 960 × 540 D3D11 test window and a 120 Hz flip source.
The window stayed open and at a fixed size. Escape, foreground change,
loss of the original window or a time or space limit ended the trial.
The source logged QPC around each submission. The reader used the
selected handle only, with cursor and window border off. Both omitted
audio. Neither started the replay worker or wrote a calibration.

### What the current reader reports

Use the pinned c8b8529 engine and compare two 510-frame testsrc2 inputs
at 60 fps. Omit indices 150–344 in the second, retaining the time gap
before applying the same nearest-rounding fps filter. Hash the raw
outputs in order. All 195 omitted indices became copies of index 149.
The unmodified control produced different pictures. An earlier attempt
with nullsrc failed before processing because the filter was absent.

Next encode the numbered window through gfxcapture, H.264 NVENC,
20 Mbps, first-sample relative PTS and the same 60 fps conversion.
Stop submitting after ID 316, then resume after 3.2654 s. The last
input and the next were 3.2658 s apart by input PTS. All 25 progress
messages inside the gap, excluding 250 ms on either side, reported
frame 130. The fps filter logged the held output only after new input.

| Independent observation | Result |
| --- | --- |
| Source and input | 688 submitted IDs, 588 reads observed at the filter |
| Closed output | One video stream, 510 frames, 310 distinct decoded IDs |
| Held run | 196 copies of ID 316 at indices 132–327 |
| After the run | First ID 318 at index 328, 178 distinct pictures through index 509 |
| Packet and picture checks | PTS and DTS equal and advancing, durations within 1.01 µs of the 60 Hz period, valid checksums and complements on every decoded picture |

The held picture was correct during this deliberately static interval.
No unseen ID or return to an earlier ID appeared. The same progress
pattern could conceal missing motion in a different scene. Counting
converted pictures cannot decide whether the source has returned.

### A new reader on a stationary window

Start a separate reader 200 ms into the quiet period. Use only the
original window, gfxcapture with a 160 × 90 canvas and a 12 Hz ceiling,
download BGRA with passthrough timing, and read up to twelve whole
pictures from a private pipe. Keep only the times and counts. Use no fps
conversion, cursor, encoder delay estimate, fixture IDs or file output
to make the decision.

For this experiment require four pictures in a one-second interval,
each arriving at least 60 ms after the preceding accepted one. For each
pair, at least 288 of the 14,400 pixels must differ by 24 or more in one
RGB channel. Ignore alpha. Check a static picture, a lone late change,
three repeating pictures, a burst, an expired sequence, an incomplete
frame, alpha only, the pixel-count boundary and a moving control. All
behaved as expected. Testsrc2 with nominal spacing also passed through
the raw pipe.

During the 3.2584 s quiet interval the live observation returned a single
picture. The first new submission was ID 94. The reader discarded the
old sample from its time window and satisfied the rule **320.0675 ms**
after rendering resumed, 316.9188 ms after that first Present returned.
The clock measures delivery to software. No pixel files were retained
from this observation.

Low-motion scenes can remain unconfirmed. Animation unrelated to
gameplay in the selected window can satisfy a pixel-change rule.
A new reader cannot prove what a later replay producer will receive.
This is evidence for a candidate eligibility check. It leaves the
ten-second worker recovery, real game modes and capture clock checks open.

### First discovery and repeated failures

On 3d1d674 the first failed lookup on startup or Resume now reports
Recovering before retry backoff. The prior control missed both reports
(30/32). The new [retirement checks](../../projects/F10Recorder.WorkerChecks/ReplayRetirementChecks.cs)
passed 33/33 including superseding commands and the original backoff.
A paused worker and its actual selected test window supplied the geometry
for a separate check. An in-place shortcut change kept the resized canvas.
An edit requiring a new session still failed the 1920 × 1080 launch check.
The geometry control did not apply settings to a running producer.

On c282292 the [notice checks](../../tests/storage-controls.md#launch-effects)
replayed two losses with the same reason, including a recovery and new
loss in one reply. The earlier client discarded the second warning
in both Recovering and TargetMinimized. It also undid a dismissal of
Waiting for video during an unrelated Apply. The new client displayed
the new warning once, suppressed obsolete readiness and kept the
dismissal for the original launch.

The same controls initially failed to associate two separate pairs of
file actions with two saved intervals. The successful result now carries
its request ID and published path, including across worker replies and
a reused result slot. Both interactive surfaces kept their own file and
folder actions. A visible passive result stayed while either of two
controlled interactions held its timer, then expired without dismissing
the storage warning. An export failure stayed until dismissal. These
tests exercised timer ownership directly and did not move the pointer
or inject keys. The earlier e648456 pixel timing belongs to that build.

### Recovery on the original window

The same-generation regression in the [status tests](../../tests/capture-status.md)
failed on the previous logic. Even verified motion on the original window
left it waiting for a manual restore. From 0dfe9d7 a stalled replay can
request another attempt after the producer has stopped safely. The
[supervisor](../../src/ReplayEngine.cs) checks the source, client size,
pause, pending commands and storage admission. The
[reader](../../projects/F10Recorder.Windows/WindowReturnProbe.cs)
uses only the selected HWND. It inspects at most twelve 160 × 90 BGRA
pictures in memory, without audio, cursor or pixel files. Starts are at
least two seconds apart. A failed launch also consumes the interval.

The [motion check](../../projects/F10Recorder.Windows/WindowMotion.cs)
requires four distinct pictures in one second under the spacing and
pixel thresholds above. Withdrawal invalidates the result. The reader
joins its process and pipe before any restart. Motion only permits an
attempt. A new producer still requires fresh identity and storage checks.
The supervisor keeps the interruption recorded until it attaches that
producer. Pause prevents automatic recovery. For a quiet scene, minimize
and restore the original window or select it again.

A direct trial used the production reader on the development build before
nullable annotations. An owned D3D11 window stopped drawing for 3.252 s
without losing its identity. The first check rejected the still image.
The second recognized motion within 797.602 ms of resuming drawing,
796.216 ms after the first returning Present. The third rejected a
withdrawn validity check. Starts were 3.014 and 2.051 s apart.
The [earlier observation](#same-window-delivery-after-a-quiet-interval)
used a separate reader. Neither measured the subsequent worker startup,
a new replay session or the ten-second recovery bound. Low motion can
remain unconfirmed. Window animation can pass even if gameplay is frozen.

### Native window evidence at 1600 × 900

The approved second size uses a Native output of 1600 × 900.
[Launch geometry](../../projects/F10Recorder.Windows/WindowReplayProfile.cs)
and [storage admission](../storage-admission.md#selected-window-evidence)
distinguish it from the original 1920 × 1080 scope. It needs a separately
measured v2 receipt per duration. The private worker pins the file, size
and duration. It cannot borrow v1 data, another window size or a monitor
measurement. A failed check blocks acquisition. The scope change added
no preference or UI control.

The [identity-only test](../../tests/window-capture.md#isolated-window-identity-checks)
first failed on the missing size. On the b4154c5 build the client changed
from 1920 × 1080 to 820 × 540, then 1600 × 900 and back. The paused worker
recognized the supported sizes and refused a mismatched scope. In the
controlled receipt, substituting one field at a time across twelve paired
outputs failed in all 72 cases. A different valid receipt could not replace
the selected one in use. The [collector](../../projects/F10Recorder.WorkerChecks/WindowCalibration.cs)
checks input streams before decoder mapping. Two synthetic clips each
decoded to 60 pictures and 48,000 stereo frames. Only the Native input
passed the size rule. The other was 1920 × 1080 with a misleading filename
and metadata. Neither clip counts toward a measurement.

The capture-disabled [previews](../../tests/window-capture.md) on 04e7565
retain the original 1080p plan and give Native its own fixture and crop.
Each one-minute profile needs six fresh sources with system playback and
two verified exports per source. The previews issued no receipt. The later
[active Save check](#native-storage-measurement-and-active-save-on-0ce6b60)
used the measured Native cell. Live recovery still needs verification.

### Paused publication and notifications on 04e7565

The 17e7ff0 timer fix deducts time already shown before a screenshot
suspends a result. The previous native test gave a saved result another
full lifetime on each return. Two suspensions now preserve the remaining
time. A separate failure stays visible. These controls use the notification
windows without a real screenshot, focus injection or audio.

From 04e7565 one immutable notification carries both message and file
through the [worker protocol](../../projects/F10Recorder.Windows/WorkerProtocol.cs)
and [client queue](../../projects/F10Recorder.Desktop/StorageNoticeStack.cs).
Only a saved result may carry that file. A simulated error containing a
file reference lost the reference on receipt. The saved result still
exposed the matching actions.

The [closed worker comparison](#closed-worker-verification-on-e648456)
now also checks the notification returned on the actual control channel.
In seven cases it had the published file, accepted request ID and a
five-second duration. The worker stayed paused during Save with zero producer starts.
The four retained cases saved 861 monitor pictures or 75 selected-window
pictures per file. Each loss case named the correct lost source.
The controls without a loss had no false warning. The three generated
audio cases each yielded 600 pictures and 480,000 stereo frames per track.
All seven MP4 hashes, selected intervals and loss reasons matched e648456.
The cases used closed inputs and a controlled capacity model. They cannot
establish live storage capacity or the delay until a visible warning.

The same locked build passed 106 ownership, 34 status, 33 retirement,
22 host, 6 paused Resume, 144 catalog, 137 playback storage, 106 playback
acquisition, 12 runtime, 251 duration and 12 manifest checks. The host
rejected missing, invalid and withdrawn private window receipts.
The monitor receipt from 4e753a2 failed admission on this build.
Of 28 profile checks all passed on the intended input. The changed
control failed only its existing-profile assertion. Both native notice
checks passed. The source checks, product and Avalonia builds and
architecture checks passed with the existing audio allocation advisory.

| Private input or inventory | SHA-256 |
| --- | --- |
| Reader observation | `64072363fdf70e1cd8fe9040226a8612912b712a8c0809d35f394de6cdb39ede` |
| Native client identity | `562de73bfd61cfa0cd899387143c4d7c99b577f08b6e21c98e9076318feccf79` |
| Synthetic decoder comparison | `1b3ad6ea1e9e43f3a8b836f1ba0e4b747612e32955cdc833b7fc86298255591f` |
| Joint build | `b5b57403f683ca3eec4eea5c4005d3c7d20cb5e2d48dc58beaf5348dcc5c2d7e` |
| Core | `4bc9aa05edbcd8b9dc404b7fc54991d066a9019cfa2b41c8844e3704ec2e0888` |
| Windows | `041eb5968c3e53b3b123a1a994bf4863005b72cc836be5b69906856d62ed8613` |
| Desktop | `15a1e586680261744f0b075f10d4ba39b13ae6da658e428695ad5c681088f1f9` |
| WorkerChecks | `00ce1893de9e3643f2276a65a646e4666fcb4f48bca2b50685221f30fd57a8e0` |
| 51 manifests and 4,989 files including the seven exports | `0faa101dcece42371984df827235ebfc563bcf4a0a43168fbcd2c155b8995316` |

### Collector admission and interrupted saves on 5da23a3

Review exposed two independent faults in the Native path. A synthetic
1600 × 900 proposal failed the [capacity document check](../../projects/F10Recorder.WorkerChecks/ReplayCapacityQualification.cs)
because that check expected the 1080p recipe. Fixing it exposed a second
failure. The collector asked for the default canvas before H02, the first
held-out run. It would have rejected the measured size after the three
training runs. On 7e26118 both checks use the proposed canvas. The
[collector test](../../projects/F10Recorder.WorkerChecks/WindowCalibrationChecks.cs)
accepts the matching controlled profile and rejects substitution in both
directions. The independent 1080p and Native previews kept the same bytes
as on 04e7565. Neither preview supplies an admission receipt.

Two more controls failed on 7e26118. An input read error looked like
a stationary picture. Three undismissed errors could also hide the
saved file and its gap. On 5da23a3 the [reader](../../projects/F10Recorder.Windows/WindowReturnProbe.cs)
reports an unexpected pipe failure during recovery and distinguishes it
from the requested shutdown. The [notice stack](../../projects/F10Recorder.Desktop/StorageNoticeStack.cs)
can show a fourth, timed result when the three earlier results require
dismissal. The existing waiting queue still has a limit of 64. These
tests exercise the error paths. They do not measure screen latency.

The pinned build passed 35 status, 106 ownership, 33 retirement, 22 host,
6 paused Resume, 145 catalog, 38 capacity and 251 duration checks.
The 17 interface cases, 15 replay actions and two native notice checks
passed. The old monitor measurement failed admission as expected. The
changed profile control failed only the intended sensitivity check.
All seven [paused exports](#paused-publication-and-notifications-on-04e7565)
matched 04e7565 byte for byte with the same intervals and loss reasons.
The recheck covered 49 current trial manifests and four earlier failing
cases, 5,081 files in all. Source, product, Avalonia and architecture
checks passed with the unchanged audio buffer advisory.

| Private input or inventory | SHA-256 |
| --- | --- |
| Joint build | `e1408a4304bcc8eaca05d6170b0e2b469a80588d6bb04d526237e6796f706a38` |
| Core | `751ad1cf6bb1b9b58e0660046b56d79365187e80679a6f6ea502a1f6824c1e93` |
| Windows | `6cbfd8525b4024e7abba1322cb8312129cc5d77c5dacdad167ef692231fe4557` |
| Desktop | `a55af71b860b2ce441ff7faef7a77d30dc668f7862ed095fbf77b1112e75a58f` |
| WorkerChecks | `e3c36cc0e18f681120f597f8fd08e718c7d4115b08816270e06454515b91de75` |
| Four regressions and 49 current trials | `983c895877290a0f2f5e3be7a322a658ddd53ea6437a5c7a5a7278dda06df86c` |

These controls used completed inputs. The following trial used a live
producer and a separate measurement for its exact profile.

### Native storage measurement and active Save on 0ce6b60

**One controlled window passed the active Save check.** The private profile
used a 1600 × 900 client and canvas, H.264 NVENC at 20 Mbps and 60 fps,
one minute of replay, cursor on and a mixed stereo track from the default
playback device. Microphone capture was off. The worker used the Core and
Windows binaries [listed above](#collector-admission-and-interrupted-saves-on-5da23a3).
The helper at 0ce6b60 corrected the Native preview to describe a centered
window. The desktop, worker and capture code did not change. The account
catalog and installed recorder stayed untouched.

The [collector](../../tests/window-capture.md#selected-window-storage-preview)
measured T01, T02 and T03. Two independent reviewers checked the training
receipts and model before H02, H01 and H03 ran in that order. All three
held-out pairs stayed within the frozen estimates without a refit. Each
of six acquisitions yielded two one-minute exports. Independent video
decoding found 3,600 pictures per file and the same source ID at all
21,600 paired positions. T01 and H01 each held a single picture throughout
their own run. The other four cases advanced. The matching IDs describe the selected
footage. They say nothing about identity of the encoded bytes.

The reviewers checked the original commands, focus and window lifetime,
368 selected segments, outputs, motion and process closure before forming
a private receipt from the original profile and measurement. The collector
kept its original pending-review result. The subsequent decision has a
separate record. All 18 reader, binding and storage controls passed. A
paused worker refused Resume with the receipt missing, damaged or withdrawn.
These checks supplied no live footage. Other resolutions, devices, durations
and builds still need their own applicable evidence.

For the active trial a private caller started [RecorderWorker](../../projects/F10Recorder.Windows/RecorderWorker.cs)
paused, applied a verified selection and requested Resume. A D3D11 test
window presented a moving stripe and a checksummed counter at a target
of 120 submissions per second. The selected handle, process lifetime,
window marker and client size stayed fixed. The command used only
`gfxcapture` with that handle. The controller observed one producer.
At 3 s of buffered history it sent one normal [Save request](../../projects/F10Recorder.Windows/WorkerProtocol.cs).
Admission, the saved notification and the final outcome identified
the same request and one published MP4.

| Check | Observation |
| --- | --- |
| Available history | The worker accepted 1.500000 through 4.733805 s on the common acquisition clock and reported 3.234 s saved out of 60 s. |
| Full file | H.264, 195 pictures in 3.250 s. AAC stereo at 48 kHz, 152 packets in 3.233812 s after the initial skip. Both tracks decoded fully. PTS and DTS increased without packet gaps. The video end exceeded the cut by 16.195 ms, within one frame. |
| Picture identity | All 195 decoded IDs were distinct, increasing and present among the same window's 986 submissions. The stripe agreed with each ID. No unreadable codes. |
| Time | The last selected Present returned 7.0389 ms before the request. The largest step between selected returns was 33.4974 ms. Relative PTS progression differed from submission time by at most 16.91 ms. |
| Worker outcome | The worker emitted Saved 2.2873 s after the request. The caller observed it after 2.3239 s. The trial confirmed Paused 7.2529 s after Resume and closed all owned processes. |

The initial file verifier stopped with exit code 1 after the worker
succeeded. It expected a file immediately below the output root. The
[application folder rule](../../src/ApplicationFolders.cs) adds one directory
named after the selected application. A subsequent offline check required
that exact directory, the original file hash and the same request. It
rejected the root, a desktop destination and an extra nested directory.
Only the expected parent and report destination changed. The original
run and failure remain in the evidence. No second capture was needed.

The check compared two complementary rows of 32 cells and the stripe
position in every picture. It rejected a changed stripe independently
of the counter. This check ties images to real submissions. It does not
establish physical display time or the raw Windows acquisition timestamp
of each image. The test did not interrupt the source, operate a physical
hotkey, measure a visible notification or test a game. Audio decoding
does not measure A/V drift. Keep these timing and presentation gates open.

| Private evidence | SHA-256 |
| --- | --- |
| Helper build with Native preview fix | `373301f2a1a3bbc13b7c5e23bc2ffeddb1bc1cb1b35ddf4b3cc9650c7b307e34` |
| Six-source plan | `d121259f1e6afce05b562f95d5c69a6c093a6c5b9a2a4251d7ed2086208dfe32` |
| Frozen model | `63058bea32d1da77cbef6121604dd8fdffd7e3645ce2bfebc41325d5d036352b` |
| Closed calibration inventory | `26abb6e8fa050c73b5ff0e9026bd69fe6b0a9c29e9e9ff494f91302e03229aae` |
| Paired decoded IDs | `24b18b15af175c81b5e5102e343b03e2772e3477d6333908825f0bf3c68135b0` |
| Independent review record | `3c9d6f6a3b6f76fb602f89984bda85a5277d9236527c8631711cb20277c2e382` |
| Private admission | `dcc7374712e4df5d3b147f33f7bc41a62faae20f453c7b505400400d1624cc96` |
| Regular Save trial with the original verifier failure | `187ebcdda8082b224de4caf1039849c0413390e17c0e854cf07f1145b72da6c9` |
| Published MP4 | `d3127813be68428362bbc06769fa4b7456f8707777f70358a90ff787a2cafb2b` |
| Closed-file verification manifest | `1ae23fb4fc6c66f931e840fe9a60679bc205f0e2e7ba0aef0263fa1c1d2fc976` |
| Decoded IDs and submission times | `892b1f71de2a2f487c2d81dc290446f71a7c69947a006306d94a7f77837903ab` |

## Selected window minimization with live notifications

The measured Windows, Core and Desktop assemblies used the private Native
profile again. The test controller ran from 2dcb9e0 with only a wording
correction pending in this report. A separate marker overlapped the test
window on the primary display. The foreground application was on the other
display. The client received real events through its regular polling path.

The worker sent “Selected window minimized” 221.1742 ms after the start
of the minimize call. The composed card was fully legible by 390.9073 ms.
The witness checked ownership, opacity, capture affinity, position and
overlap around a single 360 × 112 pixel read. The card appeared on the
foreground display, away from the captured window. This exposed a routing
defect. The timing is a software observation on a continuously available
display. Independent optical timing remains a separate release requirement.

With the producer stopped, the worker still offered 3.25 s of history.
It admitted a Save during loss and emitted Saved 1.39924 s after that request.
The worker and client both reported “No footage after window loss.”
The final MP4 decoded completely. Its 195 H.264 pictures and 154 AAC
packets covered 3.25 s on each track without PTS or DTS gaps. All 195
selected IDs were distinct and increasing, from 294 to 682. The moving
stripe agreed with every ID. The last selected submission preceded the
frozen end by 31.0793 ms. The largest relative timing difference was
8.8548 ms. No pixels matched the external marker in its rectangle.

The test source submitted ten more pictures after restoration. Its
stacking-order check then found an overlapping window above the marker
and closed the source. It did not identify that window. The controller
requested Pause 101.4739 ms after the start of restoration. All 15
processes exited. This trial cannot establish a recovery time. Both
submission logs contain 696 rows. A separate closed-file check used
those counts in place of the missing clean renderer exit record to
verify only the completed pre-loss interval. The unsuccessful overall
trial remains in the evidence.

| Private evidence | SHA-256 |
| --- | --- |
| Interrupted trial manifest | `f449c2231fba41c293d9efe08d66d6753d9e40c1eb656fa42b6975d413d71fe5` |
| Loss card | `2f0ff6f5d03e772cf8c5387d19906346dadc08411e811ac0a18236000c29eef8` |
| Retained publication | `fe65b0256eeb0336f67ecb6162a8f7349534b97ae250b117bbdfa1b1253b98df` |
| Retained verification | `f44ab6bbb026d105543ea444642dd184dd0f40be83594e6c1a9f169b33867a47` |
| Loss and return events | `b5a43986072dbe6b77c23fc89792a8547641fdd3a74ff21ec8a80e37a6b4c342` |

## Notification display after the placement failure

The worker reports the Windows display name for the selected source.
For window capture the hint follows only the verified original window.
A replacement cannot move a warning by reusing the title or handle.
For monitor capture it follows the bound monitor or the configured output
on adapter zero. The UI matches the name to an attached screen and uses
its own pixel coordinates and scale. The whole stack moves with the
source. If the screen has gone away, the primary display keeps the warning
reachable. The hint cannot change what the recorder captures.

Before the fix, the hidden stack check failed with keyboard focus on a
different display. The corrected stack passed with simultaneous target,
storage, result and transient cards, a missing display and an older status
without a placement hint. In a separate two-screen test a real paused
worker followed the selected window to the other screen. It retained that
display through minimization and replacement until explicit re-selection.
The visible target and storage notice tests passed without taking focus.
These checks do not time the corrected live notification.

A review of the initial rectangle implementation exposed a second issue
with an explicit output index. After a simulated failed lookup, the prior
host kept reporting no display in all 19 polls over 2.595 s despite a
valid output. The new check simulates a missing output and an invalid
handle in sequence, then verifies a successful retry without a second
display event. Failed lookups are spaced by at least 500 ms. A valid
cached handle avoids enumeration until a display or selection change.
The updated client, paused worker on two screens and visible notice checks
passed again. This test did not vary system DPI settings. The measured
monitor recording profile still requires the primary display.

A closed-input comparison kept the exact Native receipt, host, engine and
playback profile fixed. The previous product accepted the model and both
admission and Resume. The routing build changed the Windows and Core
assembly hashes. Its catalog rejected the exporter identity and both
operations refused to start. Neither test opened a capture producer.
The first candidate assertion omitted the catalog's qualification prefix.
A second check matched the full reason and exercised both refusals.
The prior measurements apply only to the earlier product.

## Automatic return on the captured display

The corrected build 4cda41b required a separate private measurement for
the 1600 × 900 Native window at 60 fps, one minute of history, cursor and
mixed system playback. The six cases closed 367 segments. All twelve
files decoded, with zero differences in 21,600 pairs of picture IDs.
Two cases deliberately held a still picture. The model was frozen before
the three holdouts. Independent reviews, three negative start controls
and 18 reader and admission checks passed. The private catalog was used
only by the isolated worker. The measurement covers this exact profile
and these original assemblies.

Two setup attempts stopped before presentation. A subsequent trial lost
the marker's unobstructed view before minimization. A longer control
detected an external overlapping surface about six seconds into the run.
Its origin is unknown. The final control allowed the D3D surface to settle
for 7.8 s before showing the marker and releasing the window to the worker.
It rejected an intentional occluder. Overlap checks continued every four
submissions during recording.

The worker created “Selected window minimized” 43.1 ms after the start
of minimization. The poll observed it by 95.9 ms. The F10 card was
legible on the primary display containing the captured window by
**287.6 ms**. The first 360 × 112 read after composition matched, with
ownership, opacity, position and overlap checked around the read. Both
Save results also appeared on that display. The client verified the text
and bounds of those two cards. Only the warning underwent a pixel check.
The software time bound does not measure optical display latency.

The worker had stopped its producer and offered Save by 263.1 ms.
While the window was still minimized, it saved the available history.
The worker notification and UI result said “No footage after window
loss. Saved 3.183 s of 60 s. Earlier history unavailable.” This message
accompanied publication. The two files contain separate intervals.

Restoration began 2.118 s after minimization. The original process and
window returned without re-selection. The first source picture retained
in the second file was submitted 1.723 s after restoration began. A new
producer advanced from 13 to 125 encoded pictures with a completed second
ready to save by **3.078 s**. It started automatically in a new replay
session. The second result disclosed the limited history again.

| Replay | Video / audio duration (s) | Pictures / distinct | Source IDs | Last submission before cutoff (ms) | Maximum relative timing difference (ms) |
| --- | --- | --- | --- | ---: | ---: |
| Retained | 3.183312 / 3.183333 | 191 / 191 | 1360–1741 | 26.4109 | 17.0104 |
| Recovered | 3.200000 / 3.198646 | 192 / 191 | 1958–2338 | 31.9497 | 24.6031 |

Both files passed full video and audio decode, PTS and DTS checks.
Every picture matched the source's complemented ID and moving stripe on
the correct side of the interruption. ID 1990 appeared twice in succession.
No pixels matched the external marker in either replay. The timing check
compares Present return with decoded PTS, using the frozen end for the
first cutoff and the new request for the second. It cannot establish
native acquisition time or physical presentation.

The final paused samples reported no producer and 5.872 s available.
Neither Save was requested during voluntary Pause. The explicit new
Start required after an interrupted manual recording belongs to the
[manual recording path](https://github.com/ju57/f10-recorder/issues/28).
Automatic replay recovery does not test that requirement.

| Private evidence | SHA-256 |
| --- | --- |
| Build manifest | `28a307c9b4322847c20e3f393d6b4769e24e0cc831f6b6cc155d795059bb20d3` |
| Native storage results | `96d50fa898fff01108b1ec3a8a7667691cdc43c561aae8936ecf2c4f0ee4a36f` |
| Paired picture verification | `3de63f0019c4054172c91d7a6e61274c4f4a4e4bb0dbb0a5ca2585e1c91b2a78` |
| Independent storage review | `b714e7b0aebbe3d9ce343817bf32d4f6568cd9dd961bd3a9e9aba26a17adf569` |
| Private admission | `394c873211ba88e77020fa378c9a9a3ed54eec9b9ad329a3afe7e787f132ea5d` |
| Minimization and return manifest | `b0123f9a221b386e3dbd4b9e4826ad09c43b44d106b0ea496638ba2c605a2da1` |
| Warning pixels | `2f0ff6f5d03e772cf8c5387d19906346dadc08411e811ac0a18236000c29eef8` |
| Worker events and display bounds | `2434d0a1f124f2d1666c1d37254809e33b483b1b986c67a6439bf224f884807d` |
| Two replay verifications | `e6194195ae6cf3f1962288c0cfc6a9852aa398c86bac8f7538a01833691379fc` |
| Retained replay | `e955fc1da1f08e4d473c15e1e32b93d3a1223faf2fcdbda7524d3768a41cf85b` |
| Recovered replay | `fe12536e9bd19d06f90f3ae938550506aea53f54c9940a499843b2cd98850efe` |

## Save during voluntary Pause

In a second trial on the same Native build, the loss card was legible
within 549 ms. The worker had already stopped its producer and offered
3.217 s of history when it received Pause. Save was unavailable in the
immediate reply. After confirmation the offer returned with the same
duration. A single request during Pause saved that interval with
“No footage after window loss.” in the result.

The original window then returned while replay was still paused.
During the next 2.306 s, 25 worker polls and eight client updates showed
no producer, Pause and an available Save. The worker kept the same
history. No producer attempted to open. Only an explicit Resume allowed
the next session. It was advancing with a completed second ready to save
within **4.241 s of Resume**, or 6.547 s from the return of the window.

The paused replay contained 193 pictures and 191 distinct IDs, from
1237 to 1621. IDs 1280 and 1288 each repeated once. The last submission
before the interruption was 1624. The second replay contained 194 distinct
pictures, from 2242 to 2627. Both publications passed full A/V decode
and packet timing checks. All IDs, complements and moving stripes matched
the expected side of the interruption. No marker pixels were present.
The maximum relative source time differences were 9.270 and 16.253 ms.
The two result cards and the warning were on the captured display.

| Private evidence | SHA-256 |
| --- | --- |
| Pause trial manifest | `17d243a6069d447eb6ef16a993a32c15998b4ab8c4c172485cfe5fc46b3034fd` |
| Paused Save and Resume events | `ceb75a3995147e06f2ddd79568f60954ad7f0da9d3d7aec3d6b43031ab53502c` |
| Two replay verifications | `962297057f3499a8b9fc4e6166dedba9e46204e77f0b83569be302fccd79f194` |
| Paused replay | `0ecfd992975a0917286a9ff4f191a1613b4cb0394c8eaea3fe5db713845dfb65` |
| Resumed replay | `f7546a096b27a9197fd9370dab71f4c2ae8b489a0a797486923e0623dc9e0348` |

## Interruption without a window change

The source stopped submitting after picture 1754. The window remained
visible, the marker stayed in place and the source checks found the same
window generation. This exercises an input gap. It cannot explain the
historical failure while a game continued to present.

On 4cda41b, 20 consecutive status polls reported 313 encoded pictures over
1.506 s. The shared progress value moved from 5.016667 to 5.132792 s during
that interval. Timing from the last Present return, the worker created
the warning after 1.599 s and the polling client observed it by 1.874 s.
A legible “Waiting for a window” card explained that video had stopped.
The read of its pixels on the captured display ended by **1.902 s**.

The worker stopped the producer, offered 4.25 s of history and accepted
Save. About 90 ms after the request, a storage check for detecting renewed
motion encountered a busy reservation lock. The worker classified that as
a capture retirement failure and entered a storage hold. This identifies
the failed check. The trace cannot identify who held the lock.

The test controller asked to quit before the accepted Save had finished.
The worker correctly refused to exit. The controller ended with a
zero-byte partial output. There is no publication or recovery result for
this trial. The partial file, snapshot and five original segments were
retained.

The [reservation regression](../../tests/replay-output-demand.md#--replay-storage-contention)
reproduced the exception with an isolated real ledger. Five other cases
passed. The corrected motion check reads no pictures on contention and
receives no capacity credit. A later supervisor poll must verify the
window and storage again. Consecutive conflicts still fail. The six cases
then passed, including a change to the ledger during sampling, a withdrawn
model and insufficient space. These controls open no recorder.

| Private evidence | SHA-256 |
| --- | --- |
| Quiet source manifest | `69fd8a820d81ff31400f08cdf6a1d32bd6c131de1fb8ddcda0ef19a362af7803` |
| Source presentations | `ab43ad18fa253732e4e089a52ac3ae2d03cd37611a675749efa9e40a8eb10a7c` |
| Worker events | `98d78552b5d071bf9ff7d053c4e2de18b625e0b3b4849bf7dc48d014d516cc2e` |
| Warning pixels | `c5ee322028a9a9221ddcf1fab5c506f7b030e2b64774ee730fc8d562fb6666e1` |
| Reservation failure | `c4008eba100fc1f4a9440aa8cb1898b637a1df96987512e351c5e54d119a902b` |
| First contention suite | `1ae8a0378c0a4243fe3cd445881c3842ba73da76f460f8a35f8ddbfe86da2da1` |
| Extended contention suite | `a86f3c6147be398766c241dce82a6797d9f7d7905013e55bd69ab78dbe2a01fb` |

## Source loss during screenshot exclusion

The host hides F10 notices before taking a screenshot. A stalled video
stream can retain its original window identity. Previously, a screenshot
could keep the loss notice hidden while waiting for an image for up to
15 seconds. The host could also start reading after a delayed UI reply,
even though an interruption had already reached the worker.

On a new source warning or a coalesced interruption, the host now cancels
the pending image request. If the reader has not started, no image can
be acquired and the UI may present the warning. The host drains the
pending UI preparation until reply or timeout. Once reading has started,
keep exclusion in force until the reader closes. The capture process checks
for cancellation at 50 ms intervals while waiting, then rechecks before
publishing. The identity checks still apply. An unsuccessful request
does not consume replay history or switch to desktop capture.

The [closed host checks](../../tests/replay-output-demand.md#--replay-storage-host-resume)
used no live image source. On the earlier host, a late acknowledgement
reached the rejecting test reader after the interruption. On the changed
host, all 25 checks passed. The two interrupted preparations admitted no
reads, including an interruption followed by a retry in the same update.
A controlled in-flight read kept exclusion until it returned. Capture
status passed 35/35 and retirement passed 33/33. This checks when the
UI may show the notice. It does not time visible pixels on an interrupted
source or qualify actual screenshot content under [#21](https://github.com/ju57/f10-recorder/issues/21).

| Private check | SHA-256 of manifest |
| --- | --- |
| Late reply on earlier host | `65de98a473494ebeecac72e9ea68abde5250b41d144d12a11af31a5a764b2535` |
| Three new interruption controls with previous host cases | `1ee7a5b044b277403b0e96a347174541ce44601fb20c913264f3f5f6a035cdb3` |
| Capture status | `e930f372688582986c525bcb09d3114e6739625c5418bd13ea6b54ec1efdab11` |
| Retirement | `368467601aa9e5cbe2e2107f9463c3ae68dcb24fe603a65d7bd629b2160fdffd` |

The reverse order also matters. When a screenshot request arrived just
after a source warning, it could hide the notice before the next UI poll.
The host now refuses that request for two seconds from the warning.
It reports the refusal without asking either UI to hide. Only a new
source warning starts this interval. A repeated status does not extend
it, and an explicitly paused recorder still allows independent screenshots.
All 29 closed host checks passed, including a coalesced interruption.

With the queue engine on `4af3aa9`, a generated 64 × 64 stream without
output closed 5.4 ms after cancellation in one run. The healthy control
saved a PNG. The stale identity control refused publication. No partial
file remained. This measures cancellation after signalling, not the
time to detect a stall. The UI reply has no per-request identifier.
A reply after a preparation timeout can still race a later preparation.
Cross-request UI acknowledgements and screenshot contents remain
unverified under [#21](https://github.com/ju57/f10-recorder/issues/21).

| Additional check | SHA-256 of manifest |
| --- | --- |
| Warning before screenshot on earlier host | `133091e0c38c9ac7ab3c4d0423570067456fa1c400f58e30d86f91e241e0c493` |
| Both request orders, expiry and pause | `d71dbb8f9b80430fae6a6519f00e2a36adfa76d02912552ddc1ec8020c68e85a` |
| Generated images, cancellation and stale identity | `fed1837c88da57be3b4c77b346c14c85adc925e6a3bc11f2fa98062f11814001` |

## Recheck and acceptance

Steps 1–3 reproduce historical diagnostics using their original inputs.
Step 4 covers the full release gate. The [functional conclusion](#what-the-investigation-establishes)
uses the distinct game, transition and worker checks above.

1. Build with the pinned SDK and run [replay ownership](../../tests/replay-ownership.md) after preview. The native run passed 104 checks on f91ea34 and 106 on the 3bb3975 source build. The sandbox run failed five checks involving a catalog timeout, hard links and a pipe. Repeat the duration admission checks with WorkerChecks --replay-duration-admission-checks (218 on the previous build and 251 on 04e7565).
2. In the retained i19-47 evidence directory run python -B replay.py and python -B minimize.py. Expect exit 1 for the two reproduced stalls, 2 for invalid evidence. One simulated handoff a second later prevents expiry within the short replay. To repeat the timing comparison, feed `CaptureVideoProgress.Observe` (formerly `WindowVideoProgress.Observe`) each pre-quit frame count and elapsed time from i19-44 and evaluate Stalled immediately afterwards. Repeat with constant one and strictly increasing counts.
3. For each i19-05 clip run ffmpeg -xerror with video and audio mapped to the null muxer. Compare ffprobe video frame PTS against packet PTS and check packet DTS in demux order. Group the corresponding PresentMon CSV by PID, swap chain, drop flag and presentation mode. Restrict conclusions to covered intervals.
4. Before qualifying a beta row, bind source, actual presentation, displayed IDs, acquisition timestamps, full decode, packet timing and privacy across transitions on the same candidate. Verify visible loss within 2 s, continued Save ownership, gap disclosure, fresh session where required and healthy return within 10 s subject to pause and explicit manual restart. No desktop fallback. Repeat on each claimed hardware route with representative games. Reassess common failures before release. CS2 Fullscreen Windowed worked in the two diagnostic clips on this PC. Verify that option on any other affected configuration. Sustained genuine exclusive capture belongs to #106. Display affinity and NVIDIA coexistence remain separate under #44.

### Private inputs

Additional SHA-256 manifest identifiers for the 20 December controls.

| Observation | Manifest |
| --- | --- |
| Synthetic gap | `330c71858139949adf5bc433126050a48f3d3d13d41cf93a85671bc826293d52` |
| Quiet interval and return | `6f627c9f1ebcc73870a8e21c5ba396140c61b9a4a478599beca741a5729026c0` |
| Full decoding and timestamps | `f74b28896b9b3fc0756f5c15edd9e82290ac95f047852cb5bc82dd9231086048` |
| Motion controls | `6ea57e3957c9e93f7752d14f34e2861d8ac7f94505a9655dbee9156ca028c6ed` |
| Fresh reader | `849b04a98df171533ade2ec3576efcb59396789e9c16c024e58bee3cd9e6b53d` |
| Discovery and reset precedence | `9ca93e30329c905f168e750bef2438728d88d7ab432d725016a3b1b4fc643914` |
| Launch geometry | `94855576cfb409d3ae7ff4ffbe11d602be0d2fc6c3d159209b19af216a3e90c2` |
| Hidden loss and result checks | `4660e9f2380122301908fc2bc69322e3f665dd44860c09dcc053cf4a60cf0a1d` |
| Passive lifetime | `3ecfeba2de8b8bc3da32cfe3c4e40eb99870dfa6624632414fbba40ffcb39b46` |

SHA-256 identifiers in reproduction order. Retain the original manifests, matching binaries, logs, traces and media privately through independent review and dependent evidence decisions. No automatic retirement. Without those inputs the affected comparisons remain historical.

The three optical manifests bind the original phone video digests, in
trial order. At the 19 December recheck the first two originals were no
longer available at their supplied locations. Their ordered packet times,
decoded RGB samples, transition crops and measurement records remained
available. The last original still matched its digest. Recomputing every
recorded region measurement from 1,410, 660 and 780 consecutive samples
respectively reproduced all three scans. The original-resolution crops
show the warning at the reported edges of the second and third trials.
An amber-pixel count alone cannot establish legibility.
The first two videos cannot be decoded again without verified originals.
Keep this evidence private until the owner releases it after review.

| Optical witness | SHA-256 of private manifest |
| --- | --- |
| Power button, initial diagnostic | a5237c658c63467724c0c3e2efb7927e3f1f2384cd75e840c605d3209ac6d815 |
| Power button, functional recovery | 8e77867930cd6632954ebfcb08eed189893571c8eb3b0f3e1ff3a351af446689 |
| Window closure, continuous display | 3e8bdb804c6703d9056d7f06629d495d6bc60bd899c0ebec5d7e44dfa06a0b14 |
| Recheck with per-file hashes and original availability | 98fda0dc87f14ace9308a7faf3c15f62a9d917aa45ce162e34742edf8f86c89b |

| Input | SHA-256 |
| --- | --- |
| i19-45 trace | D7D164ACD296E794C1065999EFD40E67765E40E5ADCFC8476F1969EE17A209D7 |
| i19-46 trace | FAE9ED4EB290ED3912DD28CF46D2A3AAECF17DD7D44B25C00FD6A0C3F7C60483 |
| i19-44 FFmpeg log | bd6c436da5f2473e3c506ca3a76f22a6f0ae2dbc810ef5d82600c4e54b7ffadb |
| Windows DLL under test | 1C739528124634A4895D84FD72E321A6D77E01959A3582FAF362623776C35F23 |
| CS2 borderless clip | 3d396184986139a0d7164492e2ae85a3880159541c565e575c366c25e7b4e085 |
| CS2 Fullscreen clip | 98969a05240c094eded3a1cadd235f57f856c8785a220f01a7cf7af4298c1b53 |
| Native ownership result | B841942DAF3D0E066B3B04824558578A41327FEB304FEB8D3904EC2F44B4B47A |
| League of Legends presentation CSV | 3ca3f60e4933d2b2da53a1f38433ce3300da14e02bfb1d057bf5dcf52f6846c6 |
| LoL window diagnostic plan | 09ef6b9a7d980048dcdd15e198f1903c8ecbe93863f9c26dc3606992fe167097 |
| WGC observer executable | 28a15263bb3741b179ca48e1d67141ad935354136c782b61899e08a4007a718e |
| LoL window trace | 8b6e7d005de605ffa973cd6c44fc8313369a976f78adc5d473b198ac9f99b4a6 |
| LoL window clip | 94cc811e4c8fe81449631b641fe96f36b4b0b3cdacdf8bf448a2c0881b73d763 |
| LoL window manifest | DFA010DF6166453E4AAD77C1CE78C526E22C01838E41CFF8DDC04CD0C5833A34 |
| i09-06 incomplete monitor manifest | d80f6d5e40dcd232189b4a2024b19a7599586215275a6bb0e26d3f33009e9aa5 |
| i19-45 live manifest | 1de2f4fd640b1da15a838521952fc18f8f5169e4cd1be8ea26faea6f7f205b3e |
| i19-46 live manifest | f34a838129eaac3d71901a5c6f4bffccbfe6ae037b586ba19c992bc751f282b8 |
| October window observer messages | a7f230787dd4640a225144278decc896261118319a7ef292a476dbd254fb43ff |
| i19-62 numbered clip | 823afbb4cc574d050d8cdf6c186ec96c4d8f65a31e581198abe52e1658aa5338 |
| Numbered window plan | 8f191af0db46e47ac187a42191ca665e724d1d896bdf3a83499b9a74907a0df2 |
| Numbered window manifest | 4477376FE22CBC09A5CE02B2C3D4D65B54F7E24D3F0473B90D5581862E3AC395 |
| Numbered window clip | 371f80e13b6e0ba47fc3205b8ebd37e36ebf6827d019da93d9adbcab10ea6c08 |
| Numbered window observer trace | 524806e6ad5c8f1829d70dabac2a3cb4d81ad69e7cd2e6d195bb6328f5e1704d |
| Window-stop queue engine for offline replay | c8b8529bb1bd69ec70fcf8e4b96e90e63c941ad1cb8d64d31fd9c861bfe18b0d |
| Live rate conversion plan | 1582d89c0b74ad7fc0867f2bdc7e70d508ea750490ba644e8743c2b672f2b845 |
| Live rate conversion manifest | 281ac913bc57e6d6d4fad167a70639511f73e410eee147943ba922b973de66ed |
| Live rate conversion MP4 | b396ffbb5c6e5aab8d248101f553af161497bf2570b351f08365f773c67b6201 |
| Live rate conversion observer trace | 068b6f8aeff99f95939fc1071fa0377b5f4d0e4f5f0b6d6100068dbbf7cff16d |
| Live rate conversion filter log | 3f2c8fe7f09689a040ba7d08bc953a2225ec00093b20a80eaa13bc81bf07dfbf |
| Synthetic startup measurements and manifest digests | 235c1d87f71df3b849af7ed528575697b25828c3d35e01e7f1b9ae40a7aed85b |
| Separate input plan | 9ee1c470d3cf339a394b1eb7494ef15ed81d612d3f5115010c89b3f82072ac41 |
| Separate input manifest | 862ee751b107517e5ae94c7fe67d56a1889187502fa7dbd7a8d4ebadf1b7dfe7 |
| Separate input MP4 | f97e5d2db5032896ec3ef530c2621ca5a6f401ff6881c8b738db72cc93acdb46 |
| Separate input trace | f5d5345d910bcf3414ae5d1e040cbfd1950d8b7be46f83d6fb635fb3a044617c |
| Separate input filter log | 5dfd5e85dac96547eb9991ed66331db35aa00959c9177de768eefb15ae2aca55 |
| Queue build Core on 1f0340b | c983fe75f8874cf3705e39bd3bbbba71ec9f43c97f9da647c2f147c6f54868bb |
| Queue build Windows on 1f0340b | 7302d94c6168278ea4812a978bb50358e8ea649e40d88698ba221570b1deb4ee |
| i19-08 inventory | a5d13ba1b34fe89acd68d14f7914247772a038eda5224300ec16a1eaf575e482 |
| i19-02 A/V inventory, cross-checked against closed07 and closed08 | 591cda1d449d3aaba93867d9afe9b92a6057fe94729427dac60b7e3b09e1f466 |
| Paired closed export reports | 90b87c952f4bf61158ae5a11e16850c21af92c498a692bb26325b11af09690bf |
| i19-07 inventory | 394f1d315fd80d7c59ddc2513934b58a59f1f7119b252a588d4f1ac419a27982 |
| Attended close manifest | 3c7868373a7167d0b4a2dc8493cc6e6317343f6c36286ff7ac82f093ab65c2e9 |
| Notice challenge and timing | 8a0f9b170496edf9a3da68212a8cdb172af620fd3a8a1d3c6dce26b92ed0ea3e |
| Attended close MP4 | 0f730a77eba0e9353f6cd938a73d75546d249dd18b8b98bc82ac814646cd4d65 |
| Attended close decoder report | 49f327bcdfab0ad70383cdb0d7376d4de8f9c08ccdb73b90bb36b7827955f06d |
| Restore controller assembly | b2b9455b785a7671c055a672762924e0e13ae411f763d2ac001655518b5c3bf1 |
| Restore manifest | 299abc4b22d5a62bafd4c0b153c58eb4b179ab03c37ce6bd4e62f4445f31c01d |
| Retained MP4 after minimization | aab2d5b1976fdd29cfeeeb94a9595d6aff91f941424667540b08c7d1860472e3 |
| New session MP4 after restore | 0f864052830389ec267be184147edbef577d4ea3dde113fc65a0f4f0ff9cbe96 |
| Restore decoder report | bcf311b22df4a3bddca850fb715a38550852cf9c6957e03276b493aba63bce52 |
| Borderless desktop manifest | bc4cbadcaba9b5f29a951428ead171efb5c5dc4eff3ad3920adaeb086959d292 |
| Borderless desktop MP4 | 804e7994568db64ed2802b0ad11c4834951629782ea671921f1642e7d73bfeff |
| Framed desktop manifest | 2ae091c28ec1d6f492e8dd8bb4fcc49f41002bc30ecd595769c3ee12184959cd |
| Framed desktop MP4 | 03b4e4c8cabaa83bee082cfab6909189077b4142ce53f03080c1649599f71991 |
| Selected client manifest | 72863880a46859c67ee764ff4dda514c70864f06674dec30fffe8397832cf899 |
| Selected client MP4 | a8c901be2759aab102d6a2a220574a18d7e653d1441910290cfed27c90cb7a24 |
| League of Legends desktop manifest | 46aba8a58e0b0c51c45928e3cd293d9f5ccee48c68990ff52079f9d25bea87fb |
| League of Legends desktop MP4 | 745d1abd78b61401046ea84862906c7e52cf50c02e78d66b9ad1a4d0f759a2d5 |
| CS2 Fullscreen Windowed WGC manifest | 3771d8d84d4c98e2f801c373301f35f39354107ce7a6d7aad8cd996cd54e2b61 |
| CS2 Fullscreen Windowed WGC MP4 | 056ade66f267b0248d1d78f92aca44a2e91fe6a94915ff572908305c150fcdda |
| CS2 Fullscreen Windowed desktop manifest | bd7b031eb7dbea791cdd42ff3327b5dcf35678d065044f75371c2f1dc8ec127b |
| CS2 Fullscreen Windowed desktop MP4 | 17ad532173004f2044e87db87b59e57926971d38c80d6a8d907e31d07c71f11c |
| CS2 Windowed WGC manifest | 29cedd2cd39f081ca82add897033cc0c5e26733bc2e31af7bd2e0c58da04e115 |
| CS2 Windowed WGC MP4 | e928bac26bd74131adf79ea0013797f446d73c4ce916329adcd469063795a2cd |
| CS2 Windowed desktop manifest | ec1c34ae76afd27f8fe359603b96ed808dfe2861d8d3fdb5a8b76b127fd7552e |
| CS2 Windowed desktop MP4 | 0fc688e9a4eb08440893c3365c40b3c86661981e335000efdcda87f38882f793 |
