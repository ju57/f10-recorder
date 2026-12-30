# Concurrent manual and replay encoding

28 December 2026 · [Investigation #27](https://github.com/ju57/f10-recorder/issues/27) · [Manual integration #28](https://github.com/ju57/f10-recorder/issues/28)

**Use independent encoders for the first manual implementation.** Share the selected source, acquisition clock and applied settings. Give each recording its own encoder lifetime, fixed canvas, bounded writer, storage claims and failure result. In this experiment sharing reduced CPU, memory and intermediate writes. It offered no clear save latency benefit. A fault confined to one encoder input cost both consumers their future footage on the shared path. With two encoders the unaffected recording survived. Distinct Native sizes also required different encoded pictures.

This is a finite decision for the next implementation. Nothing here adds manual controls, qualifies a backend or changes [the beta gates](../beta-spec.md#accepted-numerical-gates).

## What was compared

At [d4a9b86](https://github.com/ju57/f10-recorder/commit/d4a9b8654dce3723c87381e1d82ba5894b329b0d), [ReplayEngine](../../src/ReplayEngine.cs) submits saves to [ReplayCache](../../projects/F10Recorder.Windows/ReplayCache.cs). The recorder has no corresponding production manual session. A retained 12 December prototype at f0ca191 decoded one-track 640×360 clips and exercised bounded writers in isolation. Its save re-encoded the clip outside the worker. All 404 inventoried files still matched. We reused its marked frames, stereo pulses, segment fan-out and fault controls, then replaced that save path for the comparison.

- **A, shared.** One continuously running audio/video encoder process. Deliver each closed one-second segment only to consumers active for that interval. Pausing replay stops its intake. Manual continues to receive segments.
- **B, independent.** Feed the same scheduled frames and corresponding sample ranges to separate processes. Stop the replay process on pause and start another on resume. Stop manual independently. At most two capture encoders run together.
- **C, different Native sizes.** Apply B after the synthetic displayed source changes from 1920×1080 to 1600×900 at manual start. Keep the older replay at 1920×1080 with a 6:5 enlargement on both axes. Both later starts take the current size. Direct packet sharing would require the same coded picture to have two dimensions. Exclude it for this case. These are [supported geometries](../../projects/F10Recorder.Windows/WindowReplayProfile.cs) supplied by a fixture. No live window detection was exercised. The earlier 640×360 to 480×360 control also checked padding on aspect change under [ADR 0006](../adr/0006-match-displayed-presentation.md).

Both A and B stage TS files and make separate verified copies for the two writers. Each encoder has 36 frame slots. Each consumer has two pending segment slots plus its current write. Submission never waits for a writer. A full writer detaches. These are experimental bounds. A full encoder input queue fails the test. The candidate does not isolate a hung encoder pipe.

## Results

The normal runs used the order A1, B1, B2, A2, then C1. A separate integration pilot is excluded. Each row represents one complete schedule. Decimal MB except where indicated.

| Run | Capture CPU s | All CPU s | Peak RAM MB | GPU / encoder mean % | Peak device MiB | Worker save ms | Cold request ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| A1 | 1.53 | 6.91 | 281 | 19.4 / 8.2 | 1550 | 325 | 542 |
| B1 | 3.83 | 9.56 | 479 | 11.4 / 8.3 | 1779 | 323 | 536 |
| B2 | 3.84 | 9.88 | 484 | 8.9 / 7.2 | 1709 | 343 | 564 |
| A2 | 2.00 | 8.03 | 285 | 17.3 / 4.3 | 1865 | 375 | 615 |
| C1 | 3.89 | 10.89 | 482 | 10.7 / 6.0 | 2064 | 397 | 636 |

Capture CPU sums the actual capture processes through exit. All CPU includes the Python source, hashing, monitoring and copies, worker process and finalizers through the last output, before independent decode. It excludes the external GPU observer. The worker used 0.44–0.50 CPU s and both finalizers together 0.41–0.52 CPU s across A and B. Peak RAM sums sampled working sets, including shared pages. At 200 ms intervals short peaks can be missed. GPU and memory are whole-device samples every 250 ms on one RTX 4070 Ti. Overall GPU was higher in A. Device utilization and memory include unrelated work and do not establish attributable savings.

| Run | Capture alone, cores / MB | With save, cores / MB | Encoder % during capture alone | TS produced MB | Volume read / write MB | Retained MB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| A1 | 0.31 / 235 | 0.54 / 281 | 5.2 | 11.02 | 0.34 / 60.80 | 81.54 |
| B1 | 0.46 / 430 | 0.76 / 479 | 8.7 | 18.64 | 0.19 / 74.36 | 93.32 |
| B2 | 0.52 / 429 | 0.76 / 484 | 8.9 | 18.64 | 0.21 / 71.74 | 93.32 |
| A2 | 0.39 / 235 | 0.64 / 285 | 4.5 | 11.02 | 10.82 / 59.61 | 81.54 |
| C1 | 0.60 / 424 | 0.86 / 482 | 7.3 | 18.64 | 0.41 / 71.89 | 93.32 |

Capture alone means both consumers active from 3–11 s. The save window spans 11–13 s. Cores are summed process CPU seconds per elapsed second between samples in each window. MB is peak working set in that window. Volume counters span first input scheduling through finalization and include other activity. Caching can delay writes. Process read/write totals include raw pipes and are much larger (3.79/3.24 GB A, 6.05/5.49 GB B, 5.14/4.58 GB C). Neither counter measures physical writes attributable solely to F10.

Sharing avoided about 7.62 MB of intermediate TS. It still wrote 18.89 MB of consumer copies versus 18.64 MB in B. Generated PCM inputs also differed (6.59 vs 11.24 MB). The three MP4s totalled 17.51 vs 17.26 MB. Retained bytes include decoded PCM and evidence. Do not extrapolate the observed disk delta directly to a live, pipe-fed recorder.

Worker time starts immediately before `TrySave` and ends at observed completion after validation and publication. Cold time includes launching the diagnostic, copying the closed history, indexing and exit. It starts at the controller request around 11.5 s for a fixed 11 s cutoff. Neither measures hotkey-to-notification latency. Both A and B produced byte-identical replay saves. Two pairs on a short synthetic source cannot rank latency or predict gameplay.

## Reproduction and decoded evidence

1. Build Release [WorkerChecks](../../projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj) with SDK 10.0.401 on Windows at the pinned revision. Preview [generated audio track replays](../../tests/test-effects.md#generated-audio-track-replays). The private diagnostic adds a test entry point only to WorkerChecks. It uses [GeneratedSource](../../projects/F10Recorder.WorkerChecks/ReplayAudioTrackChecks.cs) with closed fixtures. Core and Windows are unchanged. Use isolated roots, one [host turn](../../tests/experiment-contract.md#shared-host-turn), [preflight, reservation and inventory](../../tests/artifact-lifecycle.md) for each trial, and normal Windows publication rights.
2. Generate 1,020 YUV420p frames at 60 fps. Use ten central luma cells, least significant bit first, 32 or 224, and an inverted row below. Advance a striped background. Feed identical bytes to matching consumers. For second *s* place a 100 ms stereo sine burst starting at sample 24,000 of that second, 48 kHz, amplitude 17,000 in signed 16-bit PCM. Frequencies are (500 + 100 × s) Hz on system and (3,500 + 100 × s) Hz on the second synthetic lane. Use absolute indices even for later starts. Supply timestamped PCM blocks of 480 stereo pairs per lane. No physical input.
3. Pace by frame index. Use H.264 NVENC P3 low latency, CBR 5 Mb/s, 10 Mb buffer, no B frames, forced IDR and closed GOP every 60 frames. Use stereo AAC at 192 kb/s per track. Segment MPEG-TS every second, preserving timestamps within each producer. Verify copies by hash on close. Start replay at 0, manual at 2, pause replay at 13, resume fresh at 14, stop manual at 15 and end at 17 seconds. Copy video and trim/re-encode audio for manual and fresh MP4s using timestamped concat lists relative to each producer's start. These two assemblies exercise the candidate writers outside the production save path.
4. During manual encoding copy replay seconds 0–10 into a fresh private session, write the one-second segment manifest, register ten seconds of history with one second of preroll, and maintain until all eleven indexes are ready. Submit one save with the generated 11 s cutoff. Require completion before pause, bound publication identity, source packet integrity, joined readers, eleven hits and zero misses. The bridge uses a 32 MiB cache, at most 11 MiB of inputs and the fixture's 12 MiB output allowance. This exercises the worker's save module from a separate process against closed inputs while the producers run. The controller handles lifecycle commands. It does not drive desktop IPC, live cache rotation or production storage admission.
5. Probe packet continuity, dimensions, codec, sample rate, stereo count and order. Decode every output with error termination, compare every frame ID and its inverse, check both channels of every lane for tone and onset, and verify exact decoded counts. The ten-second replay had 600 pictures and 944 AAC packets across the two tracks. All five main runs passed the following checks.

| Output | Frame IDs inclusive | Stereo pairs per track | A and B | C |
| --- | --- | ---: | --- | --- |
| Published replay [1, 11) | 60–659 | 480,000 | 1920×1080 | 1920×1080 |
| Manual [2, 15) | 120–899 | 624,000 | 1920×1080 | 1600×900 |
| Fresh replay [14, 17) | 840–1019 | 144,000 | 1920×1080 | 1600×900 |

Manual includes the complete pause. The fresh output excludes old history and continues after manual stop. Maximum marker onset error was six samples and maximum within-channel offset range four samples. The synthetic clock verifies content alignment only. Source submission ran up to 39.1 ms late in the timed runs. No frames were lost. Peak input queue was 13/36, peak pending writes 1/2 and longest observed handoff to verified copy 15.8 ms.

**Between keyframes.** All eleven timed replay inputs matched across A and B. Reuse one set with [the staged check](../../tests/audio-clock.md#generated-audio-track-replays), substituting the same NVENC recipe for the three pre-encoded opening pictures. The stock WorkerChecks simulated the child, verified the protected feed and published [0.95, 10.95). E1 decoded IDs 57–656. Skipping the first 2,400 pairs gave exactly the same 477,600 overlapping stereo pairs per track as A1. This separate check carries no timing claim.

## Worker command and status check

The resource trials measure the save module. Two additional functional runs W1 (A) and W2 (B) repeat the same schedule through the current-user worker pipe. They are excluded from the resource comparison.

Reuse [the closed worker pattern](../../projects/F10Recorder.WorkerChecks/ReplayLayoutSaves.cs) and [RunSwitchWorker](../../projects/F10Recorder.WorkerChecks/ReplayPlaybackSwitchWorker.cs) with the retained `pipe.targets` entry point and `piperun.ps1`. Preview `--closed-queue-plan` and `--playback-switch-plan`. Give the worker a private profile and an in-memory closed-only storage model as in [the host checks](../../projects/F10Recorder.WorkerChecks/ReplayStorageHostResumeChecks.cs). The profile uses the one-minute 20 Mb/s reference settings for host admission. Its closed source explicitly describes the ten-second 5 Mb/s fixture. This tests command handling with generated history. It cannot qualify live admission at either bitrate.

First replay the retained matching inputs. W0 stopped before worker launch because the private buffer parent was missing. W01 created the parent first and matched the original MP4. The concurrent checks use the following sequence.

- Send `save` while manual is running. Require an accepted request for the registered session and [1, 11), then a successful `saved` event with the same request ID and trigger timestamp. Verify that only the published MP4 exists under the output root.
- At frames 780 and 840 signal the test client to send `pause` true and false. Check paused status and savable retained history, then resumed status without stale save availability. Verify the original MP4 hash, normal quit, release of the closed source, empty reservation ledger and unchanged startup fingerprint before manual stop.
- The controller schedules the producers and routes the candidate segments independently of the pipe. It assembles the fresh file, while the closed worker has no second source. No production manual command, live acquisition or UI is involved.

Both runs passed. From issuing the pipe command to observing Saved took 357 ms (W1) and 326 ms (W2), including client polling. The controller observed publication at 12.28 and 12.29 seconds respectively, before pause in each case. Both workers quit before the manual stop at about 15 seconds. Each of the six decoded files matched its A1 or B1 counterpart byte for byte. See `trace.json` for the worker events and `events.json` for the controller schedule. The local `worker-index.json` SHA-256 is `4a6eba1d9e748f801b41d8cf197d24bfcc7385a959c411d3dc56526aa11c389a`.

## Failures and rejected paths

| Run | Injected fault | Observed result |
| --- | --- | --- |
| F1, shared | Manual create collision on segment 4 | Sentinel unchanged. Replay save and fresh replay decoded. |
| F2, shared | Replay never drains | Third offer rejected on segment 2. Manual decoded through stop. |
| F3, independent | Replay create collision on segment 4 | Sentinel unchanged. Manual decoded through stop. |
| F4, independent | Manual never drains | Third offer rejected on segment 4. Replay save and fresh replay decoded. |
| F5, independent | Manual encoder input fails at second 6 | Replay save and fresh replay decoded. Manual stopped receiving segments. |
| F6, independent | Replay encoder input fails at second 6 | Manual decoded through stop. A new replay producer delivered the fresh interval. |
| F7, shared | Shared encoder input fails at second 6 | Both writers ended at segment 5. Neither could complete the requested interval. |

Segments are numbered from zero on the source timeline. Segment 4 covers [4, 5) and reaches the writer after it closes. F1–F4 use one AAC track with the system signal. F5–F7 use two. Each surviving file passed the same ID, sample and marker checks. F5–F7 replace one producer's next raw frame with three bytes and close its pipe. FFmpeg reported corrupt input and exited with error −1094995529. F7 is a successful fault injection and a failed recording outcome. The controller retained segments and skipped finalizing incomplete intervals. It did not attempt shared restart. These results isolate a process-local failure. Source loss, GPU reset, disk exhaustion, blocked in-flight I/O, crash recovery and accepted saves already running at failure remain unqualified.

The first pilot P1 failed at publication with an invalid Windows handle in a restricted environment. The partial MP4 was retained. R1 using the same closed inputs with normal Windows file access published identical bytes. P2 repeated the whole schedule successfully under those conditions. This narrows the failure to the publication context without proving a specific OS cause. All subsequent publication checks used normal access. Earlier rejected concatenations and controller failures remain in the December 12 evidence.

## Decision for manual integration

- Resolve Native at each start. Preserve the running consumer's source identity, applied audio layout and canvas. Use one acquisition timeline. Keep transport bounded independently per encoder and writer. Establish explicit deadlines and a terminal error for a stalled branch without stopping a healthy peer.
- Admit the extra encoder, memory and growing manual working/finalization storage before committing to the second recording. If capacity is unavailable, preserve the existing recording and surface the start failure. Never borrow replay segments as manual-owned storage. Retain recoverable manual material separately.
- Keep replay pins, publication, checkpoint and retirement under [replay ownership](../adr/0005-replay-save-and-session-ownership.md). Preserve accepted saves across pause and replacement. Manual stop must leave replay running. Preserve worker ownership across UI exit.
- Reconsider sharing only for identical source generation, clock, fixed canvas, encoding recipe and audio schema, with evidence that producer failure, late attachment between keyframes and slow outputs preserve required continuity. A writer queue alone cannot do this. Require representative end-to-end resource and save measurements before trading isolation for savings.

The comparison supports selecting a strategy. Production controls, sustained recording beyond replay retention, storage growth, actual device clocks, fullscreen, gaming load and the one-, five- and thirty-minute checks remain open. No G-REPLAY, G-AV, storage, matrix or release gate changes.

## Evidence custody

Local set **i27-8cdc**, SHA-256 of `index.json` `c7631f9e071f3634521858bfcf1df4bc755153b5b529019cf6fbbde19075b75d`. The index binds per-trial inventories, the earlier report and manifest, plans, build identities, controller, worker bridge and scoring scripts. Retain audit records permanently. Keep local media, PCM, partial files, inputs and rejected cases through independent review and the dependent handoff. Reconcile all dependencies and [cleanup authority](../../tests/artifact-lifecycle.md#scoped-cleanup) before retirement. Raw evidence is available on the test host only. In the issue worktree the set lives under the ignored issue checkpoint directory. Verify the index and inventories before using the retained scripts. Rebuild the private entry point by adding the retained `probe.targets` via `CustomAfterMicrosoftCommonTargets` in a separate WorkerChecks output with the normal Core and Windows libraries. The controller arguments are strategy (`shared`, `separate` or `resize`), fresh trial ID, layout (`separate` or `mixed`) and fault (`none` for the timed runs). Use the reservation wrapper with the current confirmed turn and fresh destinations. Score only the five normal runs after inventory with `python -B score.py a1 b1 b2 a2 c1`, substituting fresh IDs in schedule order. For F1–F7 inspect `result.json`, `events.json`, the affected process log and each surviving `*-decoded.json`. E1 uses `stage/result.json` and `overlap.json`.

- Controller SHA-256 `a2b8da939c928b775d97fee01968ca7062457b79a9117e040f746cee264aa650`. Managed engine `ac62892e9cf5f384b25ed2bbec7f7db3cf31f7c65c144e39b2c1c42b4f0d61b2`. Driver 621.47.
- Matching raw frames `bbced280363273d9548784c767fa9f115cffedbddf8816c459769500598ab3a9`. Matching published MP4 `38f64d598b907b8497385cdac5e6d270f01efe85e296bd9b7ffd65baf299473e`.
- Per case allow 90 seconds, one GPU, two concurrent capture encoders, 2 GB sampled working set and 12 GB process writes including pipes. Compare against four CPU cores, 80% mean device encoder utilization and 4 GiB device memory. Reserve 1 GB per case including 100 MB shutdown. Stop at 750 MB of trial files or 150 MB per file. Keep 64 GB free on the output volume and 150 GB on the system volume. These are private test limits only.
