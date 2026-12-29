# Selected-window recovery on the reference PC

[Issue #19](https://github.com/ju57/f10-recorder/issues/19) continues
the [capture investigation](capture-presentation.md). These observations
cover selected-window capture with a one-minute, 1920 × 1080, 60 fps replay
buffer at 20 Mbps, NVENC and default system playback. The microphone was
disabled. The [qualification matrix](../../tests/beta-qualification-plan.md#source-and-presentation-rows)
tracks other machines, monitor capture and shipment separately.

## Tested build

The private application and its worker were built from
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
Avalonia warning was used. No [UIAccess host](../fullscreen-notification-host.md)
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
They cannot establish a recorder drop rate. Use native input numbers and timestamps for rate conversion,
source segments and decoded outputs. Use the independent trace for
presentation mode. Without a numbered source or a separate content witness,
leave the individual game picture's display identity inconclusive.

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

## Evidence identifiers

The five Saves, segment inventories, timing traces, private build and
calibration receipt were available on the reference PC on 29 December
2026. Keep them private and preserve the failed attempts alongside
the successful trials. They are needed to reproduce the frame joins,
recheck storage compatibility and review the disputed display events.

To recheck a trial, match the build and inventory hashes below, then
verify each file against the inventory. Decode both tracks to the end
and repeat the joins and marker checks above. A missing or changed
input leaves the affected observation unverified on a new candidate.

Keep the originals until the owner releases the hold after independent
review and any dependent comparisons. Follow the [artifact lifecycle](../../tests/artifact-lifecycle.md)
and [scoped cleanup](../agents/operations.md#scoped-cleanup) before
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
