# Selected-window recovery on the reference PC

[Issue #19](https://github.com/ju57/f10-recorder/issues/19) continues
the [capture investigation](capture-presentation.md). These observations
cover selected-window capture with a one-minute, 1920 × 1080, 60 fps replay
buffer at 20 Mbps, NVENC and default system playback. The microphone was
disabled. The [qualification matrix](../../tests/beta-qualification-plan.md#source-and-presentation-rows)
tracks other machines, monitor capture and shipment separately.

The [handover checks](#failure-and-return-by-presentation-mode)
identify the revised recorder and its results. The [first build](#tested-build)
covers the game Saves and the original controlled comparison.

| Revised build on the reference PC | Legible warning | Advancing capture with Save |
| --- | ---: | ---: |
| [Windowed, minimize and restore](#framed-window) | 0.420 s | 4.186 s |
| [Borderless, stall and fresh low motion](#borderless-stall-and-mode-changes) | 1.354 s | 5.714 s |
| [Optimized fullscreen, leave and return](#optimized-fullscreen) | 0.481 s | 4.106 s |

Measure warning time from loss and recovery time from supported
return. The League row measures both from departure and includes the
time away. Full history still needs to refill.

## Tested build

The first private application and its worker were built from
`9a963da026c8edcd4e219ecc3bbffe608fa04733`, including the
[audio changes](https://github.com/ju57/f10-recorder/pull/227) on
`10ac3d93387bfc6d2bd5755e7b1f9706788b3f13`. The table identifies
the bytes used for these tests. A rebuild can embed a different revision.
Recheck its identity and [storage admission](../storage-admission.md#reuse-after-rebuilding-the-recorder)
before relying on a result.

| Component | SHA-256 |
| --- | --- |
| Core | `a6da37e5a661de623bad832aa1c3199910d58792112d452decd2e4dfb5772cbf` |
| Windows | `f4acf07775322f89847976f26f6390bea6084531928d677d3a0815b886bb574f` |
| Desktop | `9c188b6cf69ab70d45fb83a5c0dfb2ff308cb8bb8197d318f359468ccab02d95` |
| FFmpeg 9.0.2 | `059e8ceecff1e2af99fe14e2f13ed613d9de5341be7dfeb9619948caf2a7eb06` |

Follow the [window engine build](../../tests/window-capture.md#window-shutdown-build)
including the clock patch. Build with the pinned SDK and
`./build-avalonia.ps1 -QueueEnginePath $engine`. This opts in to
one exact engine hash. Earlier engines can establish the original
broad-motion condition only. The silent reader needs the acquisition
clock to check small changes against the start of the attempt.
Recording retains its common audio and video clock. The ordinary
Avalonia warning was used. No [UIAccess host](../architecture.md#fullscreen-notification-host)
was installed or qualified.

## Storage and signals

The private loader rejected the previous six pairs from `56542d0` on
the same endpoint after the capture changes. A first attempt on the
integrated build stopped on input during the second export of T01.
The partial file and its companion were retained and excluded. A new
fixed batch used three training sources and three held-out sources
in T01, T02, T03, H02, H01, H03 order. All six foreground handoffs
were checked against the original process, window and challenge.
The final batch left focus to Windows. An earlier helper requested
focus for the previous window when the test window closed. Its logs
do not establish whether focus actually changed. The selected-window
helper was corrected before this batch.

Each pair came from the same acquisition and selection. Both variants
decoded through the end with 3,600 video samples, 48 kHz stereo AAC
and non-silent audio. Static cases kept their picture IDs. Moving cases
advanced at all three sample points. The greatest difference between
audio and video track boundaries after edit lists was 14.19 ms at
either end across the twelve files. This is a track timing check.
It does not measure optical display latency or acoustic sync.

### Collecting acquisition times

For the numbered source and the two games, the private launcher set
`FFREPORT` only on the test worker. Its FFmpeg children wrote a debug
report (level 48) to a random, current-user-only named pipe. The reader
checked the client process ID and executable path and kept a separate
log per process. The normal warning-level output stayed in place.

Use the capture process for each session. Pair its native timestamps
in 100 ns units with the input indices and output decisions of FFmpeg's
frame-rate filter. Keep the report, segment list and presentation log
together. The timing results include this instrumentation. They do
not measure capture overhead or establish a performance baseline.

## Which window is recorded

[Window selection](../../src/WindowCaptureTarget.cs) keeps the
[lifetime marker from #97](https://github.com/ju57/f10-recorder/pull/97).
The [exact handle reuse test](../../tests/security.md) documents the
earlier fix. A separate paused-worker check rejected a missing marker
with every other identifier unchanged, a stale picker row and an
ambiguous match. The [#9 revision](https://github.com/ju57/f10-recorder/commit/6862fe7558a5059c5334aeae64079294795504ee)
and this candidate have identical selection code. The live trial below
used a same-title replacement with a different handle. It did not force
numeric handle reuse.

The picker and worker hold separate markers. The worker rechecks
identity before launch and after initialization. This assumes a
cooperative application. Validation and opening a window in a separate
encoder process are not atomic.

## Controlled source

The D3D11 test alternated between a 1600 × 900 framed client and a
1920 × 1080 borderless client on the same display. The source recorded
the submission, picture code, swap-chain count and performance-counter
times. A separate observer read the test region of the screen. A different
window put a coloured checker over the source. It had to be visible there
and absent from the capture. The worker checked the selected window,
process birth, class and lifetime marker. No desktop source was enabled.

### Loss and return

| Trigger | Confirmed warning in ms | What the first legible card said |
| --- | ---: | --- |
| Submissions stopped, window still visible | 1,430.14 | Waiting for a window. Video stopped. Waiting for movement. |
| Minimize | 424.79 | Selected window minimized |
| Return with a 1280 × 720 client | 395.65 | Waiting for a 1920 × 1080 or 1600 × 900 client area |
| Close | 466.43 | Selected window unavailable |

Measure from the last submission or the start of the corresponding
window operation to the end of the first legible read of the recorder's
warning on the target display. Check ownership, display, opacity and
occlusion around the read. Exclude the earlier session's card and
provisional startup messages. Each observation was below two seconds.
The [earlier stall](capture-presentation.md#worker-interruptions-and-visible-feedback)
took 2,018.64 ms on a different build.

The stalled window then cycled through three old patterns for 831
submissions. Three complete reader attempts saw 12 repeated inputs each.
The worker kept the footage and started no new recorder. The same
window then updated **only 287 cells**
in the 160 × 90 sample. Seven new acquisitions spanned 513.03 ms. A
different producer started on the original window without minimize,
restore or reselection. The fresh Save decoded with the new picture IDs.

| Operation | Advancing capture with Save available in ms |
| --- | ---: |
| Initial Resume | 4,150.05 |
| Automatic return on the 287-cell update | 4,590.78 |
| Restore to a supported size | 3,054.98 |
| Resume after Pause | 4,172.15 |
| Manual restart | 4,287.15 |

Each interval includes renewed progress on a distinct producer. Pause
prevented automatic restart. A same-title replacement in the same process
was a different window. The worker left it unselected and still allowed
a Save of the original.

The [reader](../../tests/window-capture.md#loss-and-recovery) distinguishes
movement from old, reordered and delayed acquisitions. The
[capture status controls](../../tests/capture-status.md) also reject a
paced replay of old times and bursts from a queue. A static image can
keep waiting. A program that repaints old content with new timestamps
can be indistinguishable from a genuine update.

### Saved media

| Save | Source segments | Source pictures | Saved pictures | Distinct acquisitions in Save | Decoded stereo sample frames | Tail disclosure |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| After stall | 14 | 814 | 814 | 699 | 651,827 | Recording interrupted |
| Fresh session | 6 | 360 | 256 | 252 | 204,367 | No interruption |
| After close | 5 | 254 | 253 | 247 | 202,697 | Window loss |

These were short selections of 13.567, 4.252 and 4.217 seconds. All
reported the limited history. The first and last also disclosed the
missing tail. The fresh Save started its own timeline.

For each saved H.264 picture, join the selected source segment and
packet position, frame-rate conversion decision, original Windows
acquisition time, submission ID and decoded picture. Compare the
decoded code even where export re-encoded the packet. Just 77, 0 and
102 video payloads respectively matched byte for byte. Decode both tracks
through the end. The 25 eligible transport streams contained 1,428
pictures. All 1,323 saved pictures matched.

Presentation and decode timestamps increased in each track. Video
PTS equalled DTS. Consecutive transport pictures were 1,500 ticks
apart at 90 kHz. In the MP4s, video steps were 800 ticks at 48 kHz
except for one 799-tick step in each interrupted Save. Both tracks
started at zero after trimming audio priming. Audio minus video track
end was +0.02, −14.81 and +0.02 ms respectively. Decoded PCM sample
counts include codec padding. These checks do not establish acoustic
sync, drift or the delay to the first acquisition.

**Privacy.** None of the decoded source or saved pictures contained
the outside marker at full resolution. Downscaling produced 135 colour
matches at edges of the lit cells. In the original resolution the cell
centres differed from the expected colours by at most 4 of 255 per
channel. An NVIDIA overlay prompt appeared **inside** the selected
image. Overlay coexistence remains open under
[#44](https://github.com/ju57/f10-recorder/issues/44).

The original check requiring six observations inside the Saves failed.
Marker 265 preceded the first saved acquisition by 265.45 ms. Its
output ticks 130–139 belonged to excluded warmup. The Save started at
tick 151 with ID 274. The same check matched all five observations
inside the selections, at 614, 878, 1127, 3043 and 5693. There is no
saved observation for 265.

### Presentation through the switches

The first Save included 352 framed and 462 borderless pictures. Each
saved picture had a PresentMon event within its source's Present call.
Across the full source trace, PresentMon recorded 6,009 events for
6,010 submissions. It reported 5,993 Hardware Composed Independent
Flip and 16 Composed Flip events.

| First new picture | Geometry | Acquisition after geometry ready | Zero-based saved indices | Screen digit | Matching DXGI samples |
| --- | --- | ---: | --- | ---: | ---: |
| 614 | Borderless | 6.00 ms | 178–211 | 4 | 38 |
| 878 | Framed | 15.71 ms | 359–392 | 1 | 37 |

To recheck the [two disputed switches](capture-presentation.md#freshness-at-the-four-disputed-switches),
hold each first submission and show a random digit. Read only the
test digit on screen, record the result before consulting the source,
and compare the separate screen checksum, original submission, DXGI
counts bracketing the read and saved pictures. Both digits matched.
Each held input filled 34 output positions. PresentMon marked both as
dropped under Composed Flip. The independent screen observations
corroborate the held content despite that disagreement. They do not
measure light from the panel or change the earlier #9 observations.

Of 1,196 distinct saved picture IDs, 1,190 had both a non-dropped
PresentMon event and matching DXGI statistics. In addition to the two
held digits, four more IDs had a dropped event. Physical presentation
of **615, 879, 1127 and 1128** remains inconclusive. The next IDs with
both records after the three changes were 617, 880 and 1129.

The ordinary code reader missed one picture, index 177. During resize,
the previous image had shifted. Two complementary 32-bit rows and the
moving stripe identified 613 in the original segment and the Save at
both resolutions. Acquisition was 6.61 ms after resize began and 6.81 ms
before submission 614. The displaced code check passed two positive
and 68 negative controls. The original missing read remains recorded.

### Why the nearest event cannot identify a game picture

Count each Windows acquisition once, including two extra acquisitions
of already known picture IDs. The 1,323 output pictures used 1,198
acquisitions. For six, PresentMon marked the matching event as dropped.
For each of the other 1,192, compare the decoded ID's actual Present
call with the closest non-dropped display estimate on that swap chain.
Compute each estimate as the event's QPC time plus `msUntilDisplayed`.

The closest estimate gave a different submission **585 times**.
Using the last estimate before acquisition still disagreed 335 times.
There were no ties. These counts measure errors in the matching method.
They cannot establish a recorder drop rate. Use native input numbers
and timestamps for rate conversion, source segments and decoded outputs.
Use the independent trace for presentation mode. Without a numbered
source or a separate content witness, leave the individual game
picture's display identity inconclusive.

## Game settings and observed presentation

The operator confirmed the following game settings, including the
CS2 change in Practice and League of Legends in Practice Tool.
PresentMon independently reported Hardware Independent Flip in each
steady interval. Those intervals exclude the CS2 switch. A setting
alone cannot identify the presentation path.

| Selected window | Game setting and size | PresentMon events in the steady interval | Acquisitions | Saved pictures |
| --- | --- | ---: | ---: | ---: |
| CS2, borderless | Fullscreen Windowed, 1920 × 1080 | 2,310 | 813 | 445 |
| CS2, framed | Windowed, 1600 × 900 | 2,002 | 784 | 440 |
| League, optimized fullscreen | Fullscreen, 1920 × 1080 | 1,774 | 818 | 445 |

After Resume, the first ready status arrived in 4.172 s for CS2 and
3.073 s for League. These times measure startup. The controlled source
above covers the separate loss and recovery intervals.

CS2 kept the same process, window lifetime and recorder through the
switch. The swap chain changed. In a window from 100 ms before the
cue to 100 ms after the framed client appeared, PresentMon reported
1,264 Hardware Independent Flip events, one Hardware Composed
Independent Flip and two dropped presents. The longest interval
between events was 166.72 ms. The longest native acquisition gap
in the recording was 70.90 ms. In League, all 2,909 events across
the saved acquisition interval were Independent Flip, with no
reported drops.

The operator saw both external checkers above the CS2 window.
During an earlier League attempt on the same display, the operator
reported that the game minimized as the checker appeared and did
not see it. The trace changed to Composed Flip around that time.
The cause is uncertain. Collection stopped before Save. That attempt
gives no warning or recovery measurement. For the completed run we
put the unrelated checker on a second display before returning to
the game. The operator saw the moving game and the second checker
during play. This checks cross-display exclusion. Same-display
exclusion was checked with CS2 and the numbered source. The game
trials used no screen pixel reads. If Fullscreen changes presentation
or minimizes on this PC, try the [borderless workaround](../../README.md#fullscreen-compatibility).

### Game media

| Game | Source segments | Source pictures | Native inputs logged | Saved pictures | Adjacent input reuses | Decoded stereo sample frames |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CS2 | 35 | 2,100 | 4,092 | 1,722 | 10 | 1,377,867 |
| League | 17 | 1,020 | 1,999 | 731 | 1 | 584,989 |

All eligible transport streams and both Saves decoded to the end.
The checker was absent throughout. For each of the 2,453 saved
pictures, follow the input index, native acquisition time and
frame-rate conversion decision to the source file, packet and
output timestamp. Rate conversion used a single acquisition for at
most four consecutive CS2 outputs and two League outputs. The two
exports used re-encoding. For the central luma sample, the greatest
absolute difference between paired source and saved values was 2
out of 255 for CS2 and 3 for League. This sample corroborates the
timing matches. Neither game labels its submitted pictures. The
identity of the individual game picture actually displayed remains
inconclusive. Use the numbered source above for that comparison.

The initial CS2 check rounded a six-place decimal up to the next
frame, selecting index 158. The original packet starts at 157/60 s,
one third of a microsecond earlier than the list entry. Both map to
sample 125,600 on the export clock. A separate check used the original
90 kHz packets and the 48 kHz export clock. It verified the rounded
list and selected indices 157–1878 for CS2 and 95–825 for League.
The League list differed by one third of a microsecond in the
opposite direction. The final League acquisition was 4.78 ms after
the request, within one frame. Video PTS and DTS increased in order.
CS2 had 1,720 steps of 800 ticks and one of 799. League had 730
steps of 800 ticks.

These results apply to the tested recorder and reference PC. The
[earlier game samples](capture-presentation.md#evidence-by-source)
are separate observations. Sustained exclusive fullscreen remains
with [#106](https://github.com/ju57/f10-recorder/issues/106).

## Failure and return by presentation mode

A League handover on the first build exposed a storage stop during
recovery. The fix changes how the [storage coordinator](../../projects/F10Recorder.Windows/ReplayStorageCoordinator.cs)
publishes the new guard to concurrent status reads. A reader now sees
the complete handover, including a consistent reason and identity
for a local stop. A real stop still blocks recording.

The following results use `dc468180ad4e3eda7f6181afbb28cbc7739eefa1` on the same
base as [the first build](#tested-build). The storage coordinator was
the only recorder source that changed between the two builds.
This is why we reused the first build’s game Saves and selection
checks and repeated the affected handovers in all three modes.
Both builds used the same opt-in clock engine. The revised private
binaries had these SHA-256 digests.

| Component | SHA-256 |
| --- | --- |
| Core | `009db58f2a22da5948fed26ef19143a61533a28f24df41225f1fca1d166a6dfb` |
| Windows | `5632af14a765f5cd54fa84ba9f519791967dc686e258164bf84dbdc7d0d02b98` |
| Desktop | `9239d3094e5c7bcd593d760eae8045220324d91aeca98a5b13d42f5178d767ad` |

The loader rejected the earlier measurements after the exporter
binary changed. The idle guard stopped the first calibration attempt
before acquisition. Both code reviews preceded calibration. A fresh
plan review preceded the successful six-pair batch. The model was
frozen before the held-out cases.
All 12 exports decoded through 3,600 pictures and 2,880,000 stereo
sample frames each. The largest track boundary difference was 11.94 ms.
Independent review verified all 368 source segments, four snapshot
aliases and 6,623 storage observations. The private loader accepted
the scoped result. No system profile was changed.

### Borderless stall and mode changes

Start a selected-window replay of the numbered source. Switch
between the framed and borderless sizes, then stop submissions while
keeping the borderless window visible. Continue with the same window,
the three old patterns and finally the 287-cell changes. Use the same
[card timing and progress checks](#loss-and-return).

| Trigger | Confirmed legible warning in ms |
| --- | ---: |
| No submissions | 1,353.80 |
| Minimize | 571.03 |
| Unsupported 1280 × 720 client | 230.18 |
| Close | 510.43 |

There was no false restart during 826 cyclic submissions. Three
complete reader attempts saw 12 repeated inputs each. Seven new
acquisitions then spanned 508.86 ms. From the start of fresh updates,
the original window recovered in **5,713.72 ms** without a visibility
change or reselection. A supported size after the 720p refusal restored
advancing replay in 3,311.29 ms. Pause held.
Explicit Resume took 3,182.21 ms and manual restart took 3,159.63 ms.
All five producers, including the initial one, were distinct. After
close, the same-title replacement remained unselected.

| Save | Eligible segments | Source pictures | Saved pictures | Distinct acquisitions in Save | Decoded stereo sample frames in Save |
| --- | ---: | ---: | ---: | ---: | ---: |
| After stall | 15 | 878 | 878 | 738 | 702,889 |
| Fresh | 6 | 360 | 253 | 248 | 201,916 |
| After close | 5 | 252 | 250 | 245 | 200,761 |

All 26 eligible segments and three Saves decoded through both tracks.
Every saved picture matched a source packet, conversion decision,
native time and numbered submission. The three export logs show
concatenation and NVENC re-encoding. Only 84, zero and 141 compressed
video payloads respectively matched byte for byte. Interrupted Saves
disclosed the missing tail. The fresh Save reported only the limited
history. All six checker observations fell within the three Saves,
at IDs 265, 614, 878, 1127, 3173 and 5581. The full-resolution
segment and Save checks found no outside marker.

Two first-pass checks needed investigation.

- The fresh Save started at transport tick 217,500 of 90,000 per
  second, or frame 145. Reading the printed 2.416667 s as the exact
  lower bound skipped that frame. Both times map to sample 116,000
  at 48 kHz. Checking the original rational time, the rounded segment
  boundaries and every output PTS and DTS gave 253 frames, starting
  at 0, 799 and 1,599 ticks. Each Save rejected 22 altered clocks,
  positions or counts.
- The ordinary layout missed zero-based frame 594 in the first
  Save. It matched frame 54 of chunk 10. During resize both axes
  shifted. Two complementary rows and the stripe identified ID 1126
  in both copies, 10.88 ms before submission 1127. The additional
  reader applied only to these two records. It passed two positive
  and 68 negative controls. Preserve the original unresolved read.

For [the two held digits](#presentation-through-the-switches), the
independent screen insets showed 1 and 6 for IDs 614 and 878 before
the source log was opened. Acquisition followed geometry readiness by
7.53 and 11.44 ms. Both held inputs again filled 34 output positions.
The screen reads and 36 and 37 matching DXGI samples corroborate the
content despite PresentMon reporting drops. These are software
observations. Physical presentation remains inconclusive for IDs
265, 266, 615, 879, 1127 and 1128 in this run.

### Framed window

The same numbered source ran with a visible caption and a 1920 × 1080
client on the primary display. Eight pixels at the left and 37 at the
bottom of the client were offscreen. Each new producer required an
admitted client size. The CS2 resize at 1600 × 900 used an already
running session.

Minimizing the window produced a legible “Selected window minimized”
and restore instruction in **419.37 ms**. Within **4,185.39 ms** of
the restore request, two samples on the original window showed the new
producer advancing from 188 to 203 frames with Save available. Each
side had five complete eligible segments. Both tracks decoded through
the end. Every picture matched a numbered submission, native input
and presentation record. The largest acquisition gap was 33.39 ms
or less. PresentMon reported Hardware Composed Independent Flip with
no drops in either measured interval.

| Interval | Video pictures | Different acquisitions | Numbered source range | Presentation events | Stereo sample frames |
| --- | ---: | ---: | --- | ---: | ---: |
| Before minimize | 253 | 252 | 515–1019 | 504 | 208,896 |
| After restore | 259 | 259 | 1345–1862 | 517 | 203,776 |

No eligible picture in the retained recording used an acquisition
from the start of minimize or later. The fresh recording contained
89 eligible pictures by the second healthy sample. The final six
acquisitions in the fresh selection followed the pause request and
preceded confirmation of shutdown. These observations concern the
replay cache. The export checks used the separate Saves above.

An earlier framed trial on the first binaries failed observer shutdown.
The named trace was stopped separately and its absence verified twice.
The last row was incomplete. A diagnostic matched 522 pictures to the
complete prefix. The new trial above closed cleanly and stands on
its own.

### Optimized fullscreen

In League Practice Tool, use Fullscreen at 1920 × 1080 on the
primary display. Open the timing window first. On Enter, bring the
game forward. Verify a stable, healthy recording of the marked game.
Have the timing window come forward once. Do not send a minimize
request. The interruption is the loss of a usable original source.
Focus alone does not establish a loss.

Require the worker to stop the original producer and retain footage
with Save available. Inspect only the visible recorder card on the
correct display, checking ownership, opacity and occlusion. Request
a return to the same window once, within three seconds of departure
and only after the warning and retention checks. Time both the
legible warning and the second advancing, Save-ready sample on a
new producer **from the call to switch away**. This includes time
spent away from the game.

On the first build, the game stayed non-minimized with a 1 × 1
client. The recorder retained 4.355 s and showed “Waiting for a
window” with both supported sizes by 522.49 ms. The full-size game
returned. The worker reported a storage stop during startup, so the
test stopped before healthy capture. The trace is consistent with
a status read spanning guard creation. It lacks lock timestamps.
The [storage tests](../../projects/F10Recorder.WorkerChecks/ReplayCapacityMonitoringChecks.cs)
reproduced that ordering independently. The 272 retained pictures
from this run provide no recovery result.

For each session, inspect all complete eligible segments after the
interruption or final pause. Verify the source lifetime and command,
pin the segment list, check the video and audio packet clocks and
decode both tracks. Pair each output with its input acquisition.
Use PresentMon to check the display mode independently. Compare
acquisition time and session origin plus video PTS with departure,
pause and the worker’s cutoff. Report crossing and shutdown pictures
separately. Buffered encoder output can continue after cutoff.

On the revised build the operator confirmed the setting, the return
of the timing window and the moving game afterward. Windows again
reported a 1 × 1 client without minimization.
The first cutoff was 33.57 ms after departure. A legible “Recording
was interrupted” warning was on the primary display by **480.81 ms**.
The worker then reported the unsupported client size and made
4.416 s of completed history available by 585.61 ms. The return
request was at 714.16 ms. By **4,105.79 ms** the new producer had
advanced from 123 to 139 frames with Save available. No storage
stop occurred. Both capture sessions, the UI and trace closed.

| Interval | Complete segments | Decoded pictures | Stereo sample frames | Stable pictures | Stable presentation events |
| --- | ---: | ---: | ---: | ---: | ---: |
| Before leaving | 5 | 286 | 225,280 | 263 | 1,044 |
| On return | 5 | 270 | 211,968 | 257 | 1,022 |

The stable intervals used the same swap chain. All their events
were Hardware Independent Flip with no reported drops. The largest
native input gaps were at most 54.23 and 29.21 ms respectively.
An independent trace gap of 206.66 ms crossed the outward switch.
Another of 389.96 ms occurred on return. The first file set includes
a change to Composed Flip. The stable presentation result does not
extend across those gaps. No external checker was detected.

**Where the dark pictures went.** The first session failed the check
that requires every coded picture to have visible content. A second
check confirmed the failure and decoded the entire fresh session
independently. We preserved both results. Of 286 pictures, 263
preceded departure on both clocks. Two were in the transition before
cutoff. Three had acquisition before cutoff and video PTS after it.
Another 18 were after cutoff on both clocks. The fresh recording
ended with 13 pictures after the pause cutoff on both clocks.

In the last pre-switch segment two pictures were nearly black and
12 had zero luma at all 5,184 centre samples. The first nearly black
picture arrived 106.07 ms after the cutoff. The first dark one
arrived 139.45 ms after it. The encoder finished writing these
pictures as it shut down. The [stopped cache](../../projects/F10Recorder.Windows/ReplayCache.cs)
caps history at the earlier of the verified complete media and the
interruption cutoff. The last complete segment ended at 7.333333 s.
The frozen endpoint was 6.9830819 s. At 60 fps, only ticks 154
through 418 were available. The dark tail began at tick 426.

**Closed export check.** To reproduce the boundary without a new
game session, take the five original segments after warmup. The first
AAC packet starts at tick 231,279 on the 90 kHz clock. The
[hybrid plan](../../projects/F10Recorder.Core/ReplayHybridPlan.cs)
requires audio from tick 227,160 or earlier. The expected route
is the [exact fallback](../../projects/F10Recorder.Windows/ReplaySaveExport.cs).
Use the tested assemblies to generate the retained interval, concat
list and [exact export and validation arguments](../../projects/F10Recorder.Windows/ReplayExactExport.cs).
Run the pinned encoder on private copies. Preserve the observed end
time instead of substituting the end of the last segment.

The encoder produced a 265-picture MP4 from ticks 154–418. Full
decode passed. An independent decoder matched all 265 pictures to
their input timing and sampled content. The largest centre difference
was 2 of 255. No dark picture or outside checker entered the result.
The initial reader expected all steps to equal 800 ticks. The printed
trim origin of 2.566666667 s gave one 799-tick step and 263 of 800
on the 48 kHz clock. Both tracks started at zero after 875 samples
of AAC priming. Audio ended 11 ticks before video. The repeated
decode agreed with the original packet and pixel records.

This was a separate offline check of the export recipe. The live
handover stopped at retained and fresh history and issued no Save.
It gives no evidence of publication or acoustic sync. The original
dark pictures remain in the private source files.

### Discovery retry after the live checks

[CI on the report revision](https://github.com/ju57/f10-recorder/actions/runs/52542453595)
reported 34 of 36 retirement checks passing. A local reproduction on
`2c1a6b8` identified two early retries. When the discovery provider
threw before a target was available, the worker queried it again after
115 ms at startup and 108 ms on Resume. The existing checks require
at least 1.8 s. The worker queried the provider before checking
whether the encoder delay had elapsed.

The only recorder change in this correction is in the
[window supervisor](../../src/ReplayEngine.cs) at
`299638e9e0ac9c0da199cdb9ceeb0b9ab3da9948`. When discovery throws
with no active producer and no target, report the error and wait before
querying again. A new command interrupts the wait. When discovery works,
continue observing the window during an encoder retry.

Run the [retirement checks](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement)
and [capture status checks](../../tests/capture-status.md) in fresh
directories. The ordinary and clock builds each passed all 37 retirement
checks and all 72 capture status checks. On the clock build the logged
interval from the discovery failure to the minimized status was
2.017 s at startup and 2.004 s on Resume. With a new Restart during Resume it was 0.106 s.
The failure was reported **before** the wait. These are controlled
provider tests without live acquisition.

For [evidence reuse](../../tests/experiment-contract.md#before-new-recordings),
compare the two controlled switch runs, the completed framed
trial, both game Saves and the successful League handover. The worker
logs contained no discovery exception. In all 2,776 sampled replies the
supervisor exception counter (`Recoveries`) was zero. A normal window
loss follows a separate path. The correction leaves the observed loss,
recovery, capture and export paths unchanged. The live results remain
bound to the binaries listed above.

The private one-minute loader accepted the receipt on the measured
`dc46818` binaries and rejected it as incompatible on the new clock
build. A new live run on that build needs applicable storage evidence.
No new recording was needed to reproduce the discovery failure.

| Offline clock build at `299638e` | SHA-256 |
| --- | --- |
| Core | `fa38c108f4451c033f50ab1bc23f9653f217ab9562f4b56ab428c3bfd32f72dc` |
| Windows | `e75907734a6c352afac4ad8c53e1ec85e53210c1085570aad192a2d998619dd7` |
| Desktop | `0f47d00b99385ca9192bfe0700ed6e3df1a3be1273cec02ba2f47a751d53cf33` |

### Resume during a supervisor poll

A second failure required a precise ordering. The supervisor could read
the old reset number, then see the new recording intent after Resume.
If the first lookup threw, the worker treated the failure as obsolete.
It skipped both the error status and the retry delay.

To reproduce it offline, use the Resume case in the
[retirement fixture](../../projects/F10Recorder.WorkerChecks/ReplayRetirementChecks.cs).
In a private diagnostic build, move that case’s single `Pause(false)`
from the caller to immediately after the supervisor reads its reset
number. Keep the first lookup that throws, the second lookup that reports
a minimized window, the timing checks and every other case unchanged.
On `3ba486a` the request changed from 0 to 1 at that point.
The next lookup followed in 1 ms. The other 36 cases passed.

At `6cb2607b6b2138151b9add309b0f8a50f2c8bcca` the
[lifecycle](../../projects/F10Recorder.Windows/CaptureLifecycle.cs)
returns Pause and the reset number under one lock. Window discovery
runs outside the lock. A paused poll stays paused. The next poll uses
the Resume request. Moving the same command to just after this paired
read also changed the request from 0 to 1. This time the supervisor
reported the failure, then reported the minimized window 1.996 s
later. The separate Restart control interrupted the delay in 0.108 s.
Both intervals use the logged status times.

The [new regression](../../tests/replay-ownership.md#f10recorderworkerchecks---replay-retirement)
also checks the command on both sides of Resume. The diagnostic
passed all 38 retirement cases. With the injected timing removed,
the ordinary and clock variants each passed all 38 retirement and
72 capture status checks.

Each of the six live trials started with Resume. The
[worker host](../../projects/F10Recorder.Windows/RecorderHost.cs)
starts a new engine when none exists. Only the two numbered switch
trials later paused and resumed an existing engine. Both showed
Paused, Starting and then Buffering on a fresh attempt before the
separate Restart command. Neither showed a discovery failure.

The correction leaves the video and audio paths and the criteria for
accepting a window unchanged. The measurements above still refer to
their original builds. The private loader also rejected the earlier
receipt on this clock build. No new calibration or recording took
place for this check.

| Offline clock build at `6cb2607` | SHA-256 |
| --- | --- |
| Core | `fc84dd84535e30c972d870135a32c1806a1df5972e09df846d3715a197e590bc` |
| Windows | `7f6dc2c3cf06ccb103614f2b52c2159d6139f8b24a66b7ee569e76a019d98b62` |
| Desktop | `d08d8a5a7806d43cffd270eb0a0048da0ef0419cc98d5027ad52d918d90a3e25` |

### What these results cover

In all three modes the confirmed warning was legible within two
seconds. Each supported return produced advancing replay within ten
seconds on the reference PC. The checks establish selected-window recovery for the
tested binaries. They leave the broader G-CAP and G-SEC decisions,
other devices and the optical identity of individual game pictures
open. Recheck affected observations if capture, notification, storage
or export behavior changes.

## Evidence identifiers

The eight Saves, segment inventories, timing traces, private builds and
calibration receipts were available on the reference PC on 29 December
2026. Keep them private and preserve the failed attempts alongside
the successful trials. They are needed to reproduce the frame joins,
recheck storage compatibility and review the disputed display events.

To recheck a trial, match the build and inventory hashes below, then
verify each file against the inventory. Decode both tracks to the end
and repeat the joins and marker checks above. A missing or changed
input leaves the affected observation unverified on a new candidate.

Keep the originals until the owner releases the hold after independent
review and any dependent comparisons. Follow the [artifact lifecycle](../../tests/artifact-lifecycle.md)
and [scoped cleanup](../../tests/artifact-lifecycle.md#scoped-cleanup) before
retiring any copy. Preserve the audit record permanently. A merge alone
does not release these files.

| Item | SHA-256 |
| --- | --- |
| Selected-window admission | `7cc6a1e9cb9a301338ddd3542d2aa3ea3e56e8def0684ad4f3bcba10b5f8b29c` |
| Controlled trial inventory | `90edf2a81367c7936ba82e6c6b4a90def76b4cbbbc3af7a274c011416095fb9a` |
| Packet and acquisition joins | `cddba2c83c8a4ad30eb02e3054af5031e233cb1c794d0c1adbc91e5a8ed58ad7` |
| Save after stall | `e708b376b168b26e26d8658279e920388dbaa04345366e20ef95ce1b8e03aa52` |
| Fresh Save | `005be7c0d010e9cdf60ae4429bcb945fa5cc092e83f74d2f98b9e9935ff38427` |
| Save after close | `6ddd26ae572adc970b886fbef65228713ef7898086a723b9f512834e66f4b993` |
| CS2 inventory including both audits | `40befeb68694d0c08e597c67bb44acda0d5cbbb610418d63ba0eec720cd1342e` |
| CS2 Save | `5bd3577034dd856d002c4dbbd5e1447fd16740dca6b7c292ebb7819300d0a349` |
| CS2 acquisition and packet correspondence | `317db5e3f3d6570de09f5ec2dc16361af82f7fbeaad6821784e1530090fb37f9` |
| League inventory | `7df126d1bdb57c131890d84205bcb7eed48640be5b8939d78d4db032af136015` |
| League Save | `84cb43311cbf216f4e108ab4ceffd974bf6c103b014c6ad11bc3b797aba48940` |
| League acquisition and packet correspondence | `b07f0901e620907db8ce8106db0bde8b56b81b4b6dea213b89e8520d70b7490b` |
| Revised admission | `799a66bb172203f35d703e36325d28d7fb0065eff5b49c1932eb6f2dfcd34d27` |
| Revised controlled trial inventory | `d38697c6f77c3fad215475eea0dbe390f628f6fc2aca0310942bc08c08dc72f9` |
| Revised packet and acquisition joins | `a1832b4ce9cb8432de625bfda0b7efcff184b63062797da4f74ccc83a0d44cf3` |
| Displaced picture at the borderless return | `ef646789ccf752694f6a315c238f84826032f657491d9bcb8761aa9f4ab741c2` |
| Revised Save after stall | `cb3298a3cea5fcfeb38832ba1e545f2ce9469e61b6684a84ef50824b929f3a69` |
| Revised Save after close | `3d22f96242c6be82fb2c6d60f1bbf6cf8309d4e664cccdeecb3008b0d29312d7` |
| Revised fresh Save | `7c68085641502e78cb3dec7094faebd72ae4c6c4ed6c04b9705b7ddf2c64f954` |
| Framed trial inventory on revised build | `2ff64b574dc32bd9f63a5310ffff9f5c3d0bb56d5de564785fbcbfcf3308b91a` |
| Framed result on revised build | `f09d357ae9ac6e0a1ca9948d799a7f8f3a53c740180923caca21cd13dd0ddfca` |
| League inventory at storage stop | `e4632decac9d5017bd1dd4ea2fca36a0ba2a592e159d1c2772326ce301fce575` |
| League analysis at storage stop | `016e98d3db1d515df4f9f2aae4fef0d6a077178fce4e868c5a065f98623ac305` |
| League handover inventory | `f060e407eb4cf82589374135dd19195ec9ddd098fb3c690db04d39d08f8b8241` |
| League handover analysis and packet joins | `8d571b5bbcbf3190bb5a6ada1798baa647be0252683b17d00cbea72008888708` |
| Full and failed checks of the handover | `67ce7c4c264cf0290fa73e2a64a8c25bd4baed46074f8053390ea38f42cd39d5` |
| Closed League export preview | `3646238d22a1dc30d99fcbb0a9126748b14acf90df6c6f47fbd8ed63fe429324` |
| Closed League MP4 | `77581179abe835f19d8284e4b161686ee59d99b0b83b821763e6f81248609667` |
| Closed League picture checks | `7e2178ceb219fdc5f5df7e1aa68b3086f87b0f7a35e45862040801fbb553d7e7` |
| Closed League track timing | `5f564c9483fabf0464c8153d913dd0d0e12024db54233897634c81daee89f913` |
| Offline export inventory | `1a783f4d2a8f6b73048c9b987c27ec8ebab5115f7e6a80a7df9ed9fd3db1b102` |
| Discovery failure reproduction | `db56cdbc8227e9763dc2cec8430957b52543739e65da858d24b9ea63b7c3edfc` |
| Discovery exception counts and log identifiers | `28554ef2ecbc7eab8cefd24c9912a338f34f8aa6e71e0954580e603fa0d04c1b` |
| Retirement checks after the correction | `aa6a56872b05c19b4075ec8a5d3c88dee9fd27ec8921b08b71e36f10365a7faa` |
| Capture status checks after the correction | `b43430fee1649febeb9435c560186ab4c1353995a9ec7ea71361e0d3b1cc50f2` |
| Clock build discovery timing | `a63781900210413be7bfe278ef2e8e4cf126fc5b2f2116effae774d05403012b` |
| Original private receipt lookup | `ccda4e4a3e18de056216fa68a6fa7d70de124e90e2b947b9b815f6406139a6ed` |
| Updated private receipt lookup | `c6970d5b06de8fbc9d7d20d1caa3ba495538d4767524ae940a96e98e8ef3eff0` |
| Resume between the two reads | `dea8c8f273d4cf9ef8f3db6e605102fb524db0132ec2bbef9818d2084df24f57` |
| Timing with separate reads | `67feb8c5761d8997ad6e6a0b1ceed9c32a8772f0f919fdbee0d0815def1f02bd` |
| Resume after the paired read | `826ffb321d03c148b1517b9cf67cd12a8797712655e101c1304fd1e02aacb612` |
| Timing with the paired read | `4af2f6d0487affc0a269d0354a8942c4e0d4db6ceb3f16e74974ed67be97292e` |
| Observed commands and input log identifiers | `90b088fdd99578f0ca4f6c1e0883d8d317e1f99e417464892318d91966d9bf8f` |
| Ordinary retirement checks at `6cb2607` | `826ffb321d03c148b1517b9cf67cd12a8797712655e101c1304fd1e02aacb612` |
| Ordinary capture checks at `6cb2607` | `b43430fee1649febeb9435c560186ab4c1353995a9ec7ea71361e0d3b1cc50f2` |
| Clock retirement checks at `6cb2607` | `826ffb321d03c148b1517b9cf67cd12a8797712655e101c1304fd1e02aacb612` |
| Clock capture checks at `6cb2607` | `b43430fee1649febeb9435c560186ab4c1353995a9ec7ea71361e0d3b1cc50f2` |
| Private receipt lookup at `6cb2607` | `9bf5d40b5495af1629ce135e109d6676e411441a90296b730ef47c19d5b48cd4` |
