# Windows capture investigation for [#9](https://github.com/ju57/f10-recorder/issues/9)

[Full investigation, evidence identifiers and reproduction steps](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md)

21 December 2026 · **Functional feasibility demonstrated for both capture
sources in all three modes on the reference PC.** The [monitor capture](https://github.com/ju57/f10-recorder/issues/18) and
[selected-window capture](https://github.com/ju57/f10-recorder/issues/19)
work followed from those results. This investigation qualified no beta row.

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
| SRC-D-WIN | [CS2 Windowed, 1600 × 900](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#cs2-windowed-in-practice) | 1,440 | 360 | — | [Framed window and exterior marker](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#numbered-window-on-the-primary-desktop) |
| SRC-D-BFL | [CS2 Fullscreen Windowed](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#cs2-fullscreen-windowed-in-practice) | 1,507 | 360 | — | [Desktop Duplication through two switches](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#complete-desktop-recording-with-a-fixed-render-surface) |
| SRC-D-OPT | [League of Legends Fullscreen](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#league-of-legends-primary-monitor-diagnostic) | 1,452 | 360 | — | [Monitor interruption and return](#physical-warning-on-4e753a2) |
| SRC-W-WIN | [CS2 Windowed, 1600 × 900](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#cs2-windowed-in-practice) | 1,723 | 360 | 660 | [Live Save and automatic return](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#automatic-return-on-the-captured-display) |
| SRC-W-BFL | [CS2 Fullscreen Windowed](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#cs2-fullscreen-windowed-in-practice) | 1,705 | 360 | 644 | [Window capture through two switches](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#selected-window-transition-and-marker-exclusion) |
| SRC-W-OPT | [League of Legends Fullscreen](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#league-of-legends-selected-window-diagnostic) | 1,524 | 360 | 680 | [Selected-window acquisition and clock](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#clock-and-picture-cross-checks) |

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

Recheck the [render intervals](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#checking-each-render-interval) in the two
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

## What stopped advancing

The [exclusive fullscreen investigation](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/m0-review/exclusive-fullscreen-followup-20261025.md)
and [monitor WGC comparison](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/m0-review/wgc-monitor-comparison-20261025.md)
record the October controls for [#106](https://github.com/ju57/f10-recorder/issues/106).

Four prior selected-window production starts in Legacy Flip produced no history. Recovery began 14.402–14.471 seconds after first video logging. In the traced case two video inputs reached the rate filter, the worker saw zero buffered seconds and the segmenter saw two video packets only during shutdown. The original decision snapshot is unavailable.

Replaying the two independent observer traces at their recorded polling times reproduced a two-second handoff stall in each. Both two-slot and four-slot Windows Graphics Capture pools yielded two handoffs then 19 empty dequeues. Between the last handoff and the watchdog decision the source produced 240 and 242 non-dropped Legacy Flip events respectively. These counts use the watchdog interval only. Positive demand and completed dispatch, render and reference scopes narrow the first observed break to frame availability. Neither increasing capacity nor a later encoder timeout restored acquisition. Local release does not prove resource reclamation. The underlying Windows or driver mechanism remains unknown.

## Worker interruptions and visible feedback

The following measurements exercise the real replay worker with isolated
profiles. They include actual files saved during loss and after return.
For the December recheck the controlled client used the product status polling
and notice stack. No installed account was activated. The interruption
and the physical screen blackout use different time origins.

| Interruption | Visible evidence | Retention and supported return |
| --- | --- | --- |
| [Monitor removed and restored](#physical-warning-on-4e753a2) on 4e753a2 | First warning seen at 4.025 s, immediately on recovery of the remaining display. **Physical deadline missed.** | 14.867 s retained. New recording of the original display, healthy within 8.859 s. No secondary display markers. |
| [Window minimized](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#automatic-return-on-the-captured-display) on 4cda41b | Warning on the capture display within 288 ms | 3.183 s retained. New session healthy within 3.078 s of restore. 383 decoded pictures across both files. |
| [Pause during loss](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#save-during-voluntary-pause) on 4cda41b | Warning within 549 ms | Saved 3.217 s while paused. No producer on restore until explicit Resume. Healthy within 4.241 s of Resume. |
| [Submissions stopped](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#interruption-without-a-window-change) on 4cda41b | Warning within 1.902 s | **Failed.** Temporary reservation contention during Save was treated as retirement failure. The partial result remains excluded. |
| No change of window or visibility on 928e744 | Worker event by 1.826 s, first verified pixels at **2.018642 s**. **Missed.** | Retained and fresh Saves succeeded. Healthy by 3.896 s after drawing resumed. |
| Same experiment with the 314c49e desktop | Delay warning within **1.064 s**, confirmed loss within **1.843 s** on the active capture display | Retained and fresh Saves succeeded. Healthy by **4.719 s** after drawing resumed. |

The power cycle passed the functional check for a disconnected monitor.
Its blackout cannot establish the two-second visible target on a working
panel. The earlier [wrong-display notice](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/research/capture-presentation.md#selected-window-minimization-with-live-notifications)
and the slow reading on 928e744 also remain failures. In the latter
run a client flag at 1.997 s could not establish legible pixels.

On the 314c49e desktop a provisional delay card and the worker's
interruption report were separate observations. The delay card alone
never authorizes recovery or proves the worker detected a failure.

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

### Visible pixels in a controlled window loss on e648456

A simulated producer and status service drove the real polling and
notification path. Withholding the first frame showed “Waiting for video”.
A positive frame count cleared it. Closing the selected test window
produced “Application unavailable” without changing focus. Both messages
were legible within two seconds in software. The diagnostic measured
neither physical display latency nor recording load.

### Saving confirmed history while paused

The supervisor keeps the nominated replay session during a voluntary
pause. The cutoff is the Pause command or an earlier source loss. A
previous loss keeps its original reason. An ordinary pause does not
raise a false display or window loss. The supervisor must finish stopping
the producer, release the capture storage guard and confirm the available
interval before enabling Save. Paused footage still needs normal export
admission, reservations, validation and publication. Resume starts a fresh
timeline. A paused restart of the worker has no session to offer.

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
and source retention. The live timing results remain specific to
the builds that produced them.

## Selected-window controls

### Isolated window admission on e648456

A [private measurement](../storage-admission.md#selected-window-evidence)
bound the protected directory, duration and exact catalog bytes for the
one-minute selected-window route with a named playback endpoint, one
mixed track and a 1920 × 1080 client. The controlled lookup rejected a
whitespace-only rewrite, removal or a competing writer. The simulated
active guard requested a stop on replacement. These checks cannot
authorize recording or substitute for an issued receipt.

### Separating client size from output size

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

### Recovery on the original window

The original probe sampled the selected HWND at 160 × 90. Its motion
test required four distinct pictures in one second, at least 60 ms
apart. Each pair needed 288 pixels with an absolute difference of at
least 24 in one RGB channel. This could miss movement confined to 287
pixels. The [later integrated checks](selected-window-recovery.md)
exercise that case. The earlier threshold describes the experiment only.
