# Windows capture investigation for [#9](https://github.com/ju57/f10-recorder/issues/9)

18 December 2026 · Offline checks and live diagnostic against the video configuration of 2763072160d8eaaf421857d0b93d3ec7592f9f90. **No beta row qualified.** The [amended contract](../beta-spec.md#fullscreen-coverage) and [source rows](../../tests/beta-qualification-plan.md#source-and-presentation-rows) apply. Keep #10, #18 and #19 blocked. No capture backend change or release recommendation.

## What stopped advancing

Four prior selected-window production starts in Legacy Flip produced no history. Recovery began 14.402–14.471 seconds after first video logging. In the traced case two video inputs reached the rate filter, the worker saw zero buffered seconds and the segmenter saw two video packets only during shutdown. The original decision snapshot is unavailable.

Replaying the two independent observer traces at their recorded polling times reproduced a two-second handoff stall in each. Both two-slot and four-slot Windows Graphics Capture pools yielded two handoffs then 19 empty dequeues. Between the last handoff and the watchdog decision the source produced 240 and 242 non-dropped Legacy Flip events respectively. These counts use the watchdog interval only. Positive demand and completed dispatch, render and reference scopes narrow the first observed break to frame availability. Neither increasing capacity nor a later encoder timeout restored acquisition. Local release does not prove resource reclamation. The underlying Windows or driver mechanism remains unknown.

The [#108 change](https://github.com/ju57/f10-recorder/pull/108) arms the selected-window deadline on a zero report. Feeding the current Windows assembly 54 archived zero counts with FFmpeg elapsed times flagged the first stall at a sampled 1.81 s. A simulated constant count of one did the same. Increasing counts never flagged. Before the first report the general health check still allows startup at 14.99 s and fails at 15 s without setting the window interruption flag. These are modeled observations. The live worker uses arrival time and polls separately. No visible warning time can be inferred.

## Evidence by source

| Reference row | Prior evidence | Remaining proof on current production |
| --- | --- | --- |
| SRC-D-WIN | [Monitor WGC control](../m0-review/wgc-monitor-comparison-20261025.md) decoded 171 distinct IDs over 5.984362 s | Production Desktop Duplication, chosen monitor and actual acquisition clock |
| SRC-D-BFL | No qualifying input reviewed | Borderless coverage, marker, transition and timing |
| SRC-D-OPT | No qualifying input reviewed | Verified ordinary Fullscreen setting and actual presentation through capture |
| SRC-W-WIN | Controlled file checks cover loss policy | Moving window, original identity, background exclusion and timing |
| SRC-W-BFL | CS2 on 1232ed1, 1,171 decoded frames. Separate 1eeae94 fixture recovered in 3.0015 s | Same-build privacy, timing and visible warning |
| SRC-W-OPT | CS2 Fullscreen on 1232ed1, 814 decoded frames. Later CS2 Practice startup was interrupted. League of Legends diagnostic sustained 680 handoffs and 360 decoded frames | Production worker, displayed identity, timing, transitions and privacy |

Historical CS2 borderless and Fullscreen traces contained 13,585 and 5,378 non-dropped Independent Flip events respectively across their **entire** files, one swap chain each. These totals include time outside capture. The Fullscreen trace lacked the final 0.501 s of worker coverage. Both clips decoded through EOF including audio. Decoded video PTS matched sorted packet PTS exactly, with strictly increasing decode timestamps. This cannot identify the original picture or establish its absolute acquisition time. The [older transition test](../m0-review/capture-recovery-20261025.md) found two stale pictures despite orderly timestamps. Use checksummed source IDs and independent display evidence. Do not assign identity by nearest timestamp or reject static scenes.

On 1eeae94 the selected-window fixture reported loss at 262.61 ms, Save eligibility by 490.62 ms and distinct producer sessions. Retained and recovered clips decoded 433 and 494 pictures. UI status and native window observations lack optical timing. A separate notice-only CS2 trial reproduced minimization without recording. This does not isolate a cause or demonstrate acquisition failure.

## League of Legends presentation baseline

The owner reported ordinary Fullscreen in Practice Tool. With F10 capture absent from the trial, one eight-second PresentMon 2.6.0 observation returned 1,918 events over 7.9965273 s from a single game PID and swap chain. All were Hardware: Independent Flip, none marked dropped. The longest interval between Present calls was 6.7506 ms at 10 MHz QPC. The foreground window and process lifetime matched at each sampled check. PresentMon warned about short-lived or other-account processes. All rows identified the intended game. The observer exited normally and its named trace session was absent on recheck.

To reproduce with separate authorization, keep the same game setting and observe the foreground gameplay PID with PresentMon v1 metrics and QPC time for eight seconds, with input and GPU tracking disabled. Group rows by process, swap chain, mode and drop flag. Check the first and last QPC and all adjacent deltas. This baseline supports testing both OPT rows. Recheck presentation throughout recording, since capture or notices may change it. No pictures or sound were collected and no F10 behavior was tested.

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

## Recheck and acceptance

1. Build with the pinned SDK and run [replay ownership](../../tests/replay-ownership.md) after preview. All 104 file checks passed in the native run. The sandbox run failed five checks involving a catalog timeout, hard links and a pipe. Repeat the duration admission checks with WorkerChecks --replay-duration-admission-checks (218 passed).
2. In the retained i19-47 evidence directory run python -B replay.py and python -B minimize.py. Expect exit 1 for the two reproduced stalls, 2 for invalid evidence. One simulated handoff a second later prevents expiry within the short replay. To repeat the timing comparison, feed WindowVideoProgress.Observe each pre-quit frame count and elapsed time from i19-44 and evaluate Stalled immediately afterwards. Repeat with constant one and strictly increasing counts.
3. For each i19-05 clip run ffmpeg -xerror with video and audio mapped to the null muxer. Compare ffprobe video frame PTS against packet PTS and check packet DTS in demux order. Group the corresponding PresentMon CSV by PID, swap chain, drop flag and presentation mode. Restrict conclusions to covered intervals.
4. Before claiming a row, bind source, actual presentation, displayed IDs, acquisition timestamps, full decode, packet timing and privacy across transitions on the same candidate. Verify visible loss within 2 s, continued Save ownership, gap disclosure, fresh session where required and healthy return within 10 s subject to pause and explicit manual restart. No desktop fallback. Repeat on each claimed hardware route with representative games. Reassess common failures before release. Borderless remains a possible workaround pending verification. Sustained genuine exclusive capture belongs to #106. Display affinity and NVIDIA coexistence remain separate under #44.

### Private inputs

SHA-256 identifiers in reproduction order. Retain the original manifests, matching binaries, logs, traces and media privately through independent review and dependent evidence decisions. No automatic retirement. Without those inputs the affected comparisons remain historical.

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
