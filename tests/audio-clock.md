# Audio/video acquisition clock

## Virtual microphone and one mixed track

Run the Release MigrationTests executable with `<fresh-root> --microphone-ui`
on Windows. See [test effects](test-effects.md#virtual-microphone). This
offscreen check uses the desktop microphone selector, WorkerRecorder client,
worker message framing in memory, a simulated worker and a private profile.
The desktop worker now supplies these controls in source builds. This check
does not launch or change an installed recorder.

The fixture emits 48 kHz float stereo PCM in 480-frame blocks on one sample
timeline. The generated system channels carry 440 and 660 Hz. A virtual
microphone supplies 997 Hz even while the gate is closed. Delayed input from
an earlier revision must never pass through a later unmute. The microphone
must remain disabled after denial, including after reload. The shortcut
check invokes the mute action directly without registering a Windows key.

| Seconds | Expected output |
| --- | --- |
| 0–1 | Both sources |
| 1–4 | Playback through mute, disappearance and muted return |
| 4–5 | Both sources after unmute and two shortcut toggles |
| 5–7 | Playback during denial and after permission restoration |
| 7–8 | Both sources after explicit Enable |
| 8–9 | Microphone only |
| 9–10 | Digital silence |
| 10–11 | Playback only |

With FFmpeg and ffprobe on PATH, run
`python -I -B tests/microphone_mix.py <fixture-root> <fresh-output>`.
The verifier checks every PCM sample, encodes the mix with generated pictures,
decodes the MP4, checks advancing timestamps and scores each channel independently.
AAC scoring excludes 100 ms at each transition to avoid codec overlap. The raw
PCM comparison includes those edges. This tests already normalized blocks.
It cannot establish native microphone timing, permission detection, clock
normalization, replay storage admission, hardware hotkeys or a production Save.

### Audio page and worker pipe

Run the Release MigrationTests executable with `<fresh-root> --microphone-worker`
on Windows. Read [worker check effects](test-effects.md#virtual-microphone)
first. Unlike the component check above, this connects SettingsPanel and
WorkerRecorder to a paused RecorderWorker using the private pipe. Only an
in-process adapter can supply the simulated devices. The ordinary desktop
starts its worker with the native microphone adapter.

This case starts from a committed, paused profile. It tests stale and expired
requests, simulated default changes, selection through Apply and Reset, keeping
Mute available while another selection is pending, and
preserving disabled intent after permission restoration. Controlled persistence
callbacks exercise denial at startup, cancellation during a write, loss of access
during a write, and a failed write. A pending grant cannot authorize samples.

The offscreen setup cases use a simulated worker reply, the worker's selection
logic and real profile commits. Disconnect the pending input before Apply,
either during a device refresh with playback off or on the worker's final
inventory check. Finish must retain the selected identity disabled. Reconnection
requires explicit Enable. Unknown identities, stale revisions and missing
selections outside first setup must still fail.

The same Python verifier accepts the resulting `mix.mka`. The timing table
above applies, with Unmute alone at 4 s and an explicit Disable at 9 s. The test
feeds synthetic stereo and microphone blocks to the worker-owned mixer and
writes the mix through TimestampedAudio. At 8–10 s the simulated playback
samples are zero. No live playback setting or replay stream schema changes.
The test covers the worker controls and mixer, leaving production capture,
device clocks and export outside its scope.

### One-minute microphone rehearsal

Use the [offscreen worker](#audio-page-and-worker-pipe) and a previously
verified [named playback receipt](replay-output-demand.md#one-minute-named-stereo-calibration).
Read the [effects and budgets](test-effects.md#virtual-microphone) first.
The [rehearsal](../projects/F10Recorder.MigrationTests/MicrophoneRehearsal.cs)
has no live mode. It asks a separate production storage guard to admit and
resume the one-minute profile using a private copy. The worker stays paused.

1. Build Release MigrationTests for Windows. To reuse a measured desktop
   build, stage the projects in a private checkout under `artifacts/` and
   pass `-p:QualificationProductDirectory=<absolute-desktop-bin>` on both
   restore and build. Keep each project's qualification lock separate from
   its normal checked-in lock. Use the same Windows runtime for both steps.
   Compare the SHA-256 of Core, Windows and Desktop in both folders.
2. From the repository root preview `--microphone-rehearsal-plan`, then use
   `--microphone-rehearsal <fresh-root> <private-receipt> <file-SHA256>`.
   Both paths must be under `artifacts/`. Use the uppercase file digest.
   The receipt must match the measured endpoint, host, volume and exporter.
3. Use `python -I -B tests/microphone_mix.py <fresh-root> <fresh-output> --rehearsal`
   to check the saved worker transitions and the generated media independently.

The selected input starts disabled. System playback carries 440 Hz left and
660 Hz right. The virtual microphone supplies 997 Hz continuously, even
when the worker must discard it. Time is counted in generated sample frames.

| Seconds | Control | Expected microphone contribution |
| --- | --- | --- |
| 0–12 | Enable icon | Both channels |
| 12–24 | Mute icon | None |
| 24–36 | Unmute icon | Both channels |
| 36–48 | Disable via WorkerRecorder | None |
| 48–60 | Enable icon | Both channels |

Check `result.json` for worker exit, revisions, persistence, meter and source
hash. The verifier checks every PCM sample, the fixed capture resampler,
AAC channel amplitudes, H.264 decode and continuous timestamps. It excludes
100 ms at the ends of each AAC stage. Its negative controls substitute decoded
blocks to expose leaks, missing sources and channel swaps. Separate gain
controls attenuate the measured microphone levels. Within each central eight
seconds the weakest neighboring positive reference must reach 0.005 linear
amplitude. The closed peak must be below both 0.002 and 5% of that reference.
These are diagnostic bounds for the stimulus. An inadequate source is
inconclusive. They do not relax any recording or timing acceptance criteria.

For an attended comparison, first bind the real worker to the same private
receipt, check its prelaunch veto and confirm the exact microphone and
playback IDs. Keep the 997 Hz stimulus independent of recorded playback
and continuous across both closed intervals. Align observed revisions and
acquisition time to the actual Save cutoff before comparing steady windows.
Require the matching Saved event and decode that exact file. The generated
fixture alone cannot verify hardware pickup, native timing or a replay Save.

### Microphone controller

Use the same frozen Release MigrationTests build throughout. Read
[effects and shutdown](test-effects.md#microphone-controller) first.
All output directories must be fresh and under `artifacts/`. Keep device
identity, plans, receipt hashes and logs private. Use uppercase SHA-256.

1. Preview `--microphone-controller-plan`. Run
   `--microphone-controller-check <fresh-root>` for the
   [offscreen controls](../projects/F10Recorder.WorkerChecks/MicrophoneControllerChecks.cs).
   They exercise the actual detached Audio button, typed client Disable,
   simulated acknowledgements, Save cutoff, early release, wrong and spent
   preflights and stereo markers. Nothing is rendered to an audio device.
2. With device metadata access use
   `--microphone-controller-inputs <fresh-root>`. Choose an available
   capture device explicitly from `inputs.json`. Its identifier differs
   from the measured playback identifier. Do not select by label alone.
3. Use `--microphone-controller-preflight <stereo.json> <plan-hash> <receipt-file-hash> <input-hash> <fresh-root>`.
   The [controller](../projects/F10Recorder.WorkerChecks/MicrophoneController.cs)
   uses the named one-minute recipe. A virtual panel warms up separately.
   The real worker starts with the selected input committed disabled.
   It must match the measured scope before the launch veto. Confirm
   zero capture PID, no microphone peak, inactive microphone shortcut,
   normal Quit, producer-free storage guard release, empty cache and
   output, and unchanged startup state in `controller.json` and the
   private profile. Keep the unspent `mic-preflight.json` and its hash.

**Obtain explicit microphone and playback permission** and verify
[screen and system audio scope](../docs/agents/issue-tracker.md#recording-permission).
Coordinate the external signal before starting. Replace
the preflight verb with `--microphone-controller-take`, use a new root
and append `<mic-preflight.json> <preflight-hash> --record-primary-hyperx-and-selected-microphone-once`.
The original preflight is consumed before attempting capture. Changed
receipts, worker or driver, Desktop, Core, Windows, scope, microphone,
playback, host, startup or volume invalidate the binding.

Use the [five intervals](#one-minute-microphone-rehearsal) with an
independent, continuous 997 Hz acoustic source near the microphone.
Keep that signal off the named system mix. The controller plays 440 Hz
left and 660 Hz right. Keep the primary cover focused. The
[cycle](../projects/F10Recorder.WorkerChecks/MicrophoneCycle.cs) checks
the worker revision and persisted mode at each action, watches the
meter and binds all transitions to the single Save request. It stops
the stimulus and requests microphone Disable after the admission reply
or on failure, before waiting for publication or settling a lost reply.

Inspect `controller.json`, `named-tone.json`, `publication.json` and
the actual Saved MP4 after shutdown. The controller checks publication
identity, clock and file hash. Independently decode the saved file,
align measured intervals to the actual trigger and verify both stereo
markers and acoustic pickup. The synthetic verifier expects exact
generated levels and frame counts. It cannot certify a hardware recording.

### Windows microphone adapter with virtual endpoints

The Windows [LoopbackChecks](../projects/F10Recorder.LoopbackChecks/MicrophoneChecks.cs)
route also compiles the [input adapter](../projects/F10Recorder.Windows/MicrophoneCapture.cs)
and worker controls against Core. The test executable substitutes a controlled
endpoint factory, permission check and QPC. See [effects](test-effects.md#virtual-microphone).
Read `microphone.json` for the scenarios completed before exit.

- Verify capture direction, active state and exact ID before activation.
  Request shared 48 kHz mono float conversion and keep normal playback
  samples unchanged on absent, unsupported or invalid microphone data.
- Drain packets on one owner thread. Preserve tails across stereo blocks,
  handle silent buffers and device resets, and correct small timing errors
  without cutting continuous PCM. The virtual 3 MHz counter and 100 ns
  packet timestamps share an epoch. Test both signs of a 1 ms clock error.
- Reject pre-open audio and stale revisions, including mute during packet
  release, and persist denial even when a mute write is in flight. Bound
  queue growth and retries when the OS still lists an invalidated endpoint.
- An enabled microphone returning after absence stays unavailable until a
  timed packet can reach the mixer, including a packet of digital silence.
  Keep an empty client open while waiting. When a device returns during
  pause, keep its controls available and require confirmation on resume.
  Exercise native invalidation and unsupported format even if the device
  list never showed an absence. Mix the first returned packet while the
  second packet is still being released. Check denial during the second access
  check of both Enable and Unmute.
  Interrupt that input if reads span 100 ms of counter time with every
  packet wholly before opening or behind delivered audio. Check the
  timely tail of 250 and 450 ms backlogs against a persistently late clock.
  A denial from the client can outlive an inventory reading. Preserve the
  reason for the disabled choice and require explicit Enable. Check the
  selected label, microphone action and error together on a return and
  a denial between polls. Older status replies must keep their own state.

### Mixed recording transport

The same LoopbackChecks invocation runs the [threaded pipeline check](../projects/F10Recorder.LoopbackChecks/PipelineChecks.cs).
It drives both capture threads with virtual endpoints and a common 3 MHz
clock. The [microphone owner](../projects/F10Recorder.Windows/MicrophoneTrack.cs)
is scoped to a recording clock, so a playback retry keeps the microphone
and a capture restart resets its samples and meter. The writer mixes
before timestamped PCM delivery, including during idle playback. It keeps
the original playback packet boundaries and timestamps through clock corrections.

The calibration routing check attaches the helper's generated mixer only
to a separate lane. It checks that a mixed session refuses this source,
the failed attachment is released, and the generated route starts no
native microphone client. The ordinary threaded paths still use the
virtual Windows input adapter.

CI compares the complete generated `mix.mka` and `separate.mka` against
the eleven intervals above. During idle playback, issue Disable at 9.130 s
to include the complete microphone interval through 9 s. Repeat in memory
at the original 9.110 s with the last 20 ms still pending. Both layouts
must then have silence from 8.980 s with no samples from the revoked
microphone. Also check overlapping playback times, packets over 100 ms,
restart at sample zero and shutdown during blocked microphone startup.
`pipeline.json` and `separate.json` record client lifetimes and the resampler.
Run `python -I -B tests/microphone_mix.py <loopback-root> <fresh-output>`
for the mix. Repeat with a different output directory and `--separate`
for system audio first and microphone second. Each pair of PCM blocks
shares an acquisition timestamp, including when either input is silent.
The verifier checks every PCM frame and applies the recorder's fixed
resampling and AAC settings to generated video, then decodes and scores
each MP4 channel independently. With `--separate` it also remuxes three
invalid MP4s (missing, extra and swapped tracks) and substitutes decoded
samples to check mute leakage, truncation and nonfinite silence.
This transport check creates its own MP4. Use it as the source for the
[generated replay check](#generated-audio-track-replays).

The [Core transport checks](../projects/F10Recorder.CoreChecks/ReplayTransportChecks.cs)
exercise the separate replay reader with generated MPEG-TS packets. Each
AAC stream has its own packet boundaries. Both must have the same continuous
sample coverage and valid 48 kHz stereo AAC headers. The mixed reader
continues to reject an extra stream. These checks cover indexing only.

Monitor and window capture use the existing stereo 48 kHz float transport
for both a matching playback mix and a converted one. The current
[video-only storage profile](../docs/storage-admission.md#playback-specific-measurements)
requires zero audio streams. With system audio off no microphone client
is started. With system audio on, missing playback can still supply silence
under the microphone. The new binaries require their own storage admission.
On cold start, scope uses the observed native mix. The virtual tests below
exercise the conversion directly, independent of production admission.
In an admitted session a returning device can change rate without changing
the launch scope, transport or acquisition epoch.

The direct, unconverted 44.1 kHz and surround controls deliberately start
a native-format stream without a microphone thread or mixer. On this path
the worker reports the format restriction separately
from access, clears the meter and releases Alt+F2. The Audio page explains
when a previously enabled microphone will resume and still allows Mute.
Enable and Unmute are blocked until the restriction clears. Ending the stream
clears the warning. Compatible playback respects a saved mute, disabled input
or intervening permission denial. The offscreen check also verifies that a
stale status cannot restore the green icon.

The [Alt+F2 checks](#microphone-mute-shortcut) drive mute and unmute
in the threaded test. The private worker and endpoint checks are separate.
Neither opens a physical endpoint, calls the Windows microphone privacy
API, registers Alt+F2 or saves a replay. The following test adds a real
worker Save using generated replay history.

### Same-device recovery and content alignment

The [virtual client test](../projects/F10Recorder.LoopbackChecks/RecoveryMedia.cs)
drives both production capture threads and the normal mixer. The virtual
clients generate the signals on each native sample grid and linearly
interpolate to 48 kHz. Their position counters advance at the native mix
rate. Windows performs shared-mode conversion in production.
See [stream flags](https://learn.microsoft.com/en-us/windows/win32/coreaudio/audclnt-streamflags-xxx-constants),
[client initialization](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize)
and [packet timing](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer).
Use the activated mix rate to convert absolute counter positions. Fractional
periods can differ by one client frame after rounding. Keep counted samples
across that difference only when the native counter advances. Reopening
never changes the recording schema or session epoch.

| Seconds | System audio | Microphone |
| --- | --- | --- |
| 0–2 | Cold start at 48 kHz mixed or 44.1 kHz separate | Enabled |
| 2–4 | Missing, then a different ID with the same name | Continues |
| 4–5 | Original ID returns at 44.1 kHz mixed or 96 kHz separate | Continues |
| 5–6 | Continues | Disconnect at 5.1 s discards the queued 100 ms |
| 6–7 | Missing again | Original input returns at 96 or 44.1 kHz |
| 7–8 | Original ID returns at 48 kHz | Mute at 7.2 s, queued samples silent from 7.1 s, muted across another loss |
| 8–9 | Continues | Denied, permission restored, still disabled across loss and return |
| 9–11 | Continues | Explicit Enable, both clients reset counters at 9.5 s with trustworthy acquisition times |

Repeat both layouts with unequal packet periods. At cold start and during
the 6 s microphone return, supply 100 ms of microphone audio one poll
after playback first comes due. From 9 s, deliver 1 ms microphone packets
against 100 ms playback packets. The check compares all samples and
timestamps and requires the same SHA-256 as the encoder input below.
Let the final empty playback poll cross the first 100 ms boundary by
one sample. Only time observed before that poll can establish inactivity.
Also start an empty poll one sample past the nominal deadline, while a
device running 500 ppm slow can still be acquiring that packet. Test
the first long packet after short packets and subsequent long packets.
An attempt to read or assume the endpoint's default period fails the
virtual client.
Verify that an actually late packet still fails the separate late test.

Use the [launch effects and limits](test-effects.md#generated-recovery-markers).
Run Release `F10Recorder.LoopbackChecks <loopback>` once. For **each** of
`mixed` and `separate`, choose new folders under `artifacts/` and run the
following commands with Python 3.12 or later and the local FFmpeg pair on
PATH. Use the same layout for all four steps.

```text
python -I -B tests/audio_recovery.py --prepare <loopback> <prepared> <layout>
F10Recorder.WorkerChecks --audio-tracks-check <prepared>/chunks <publication> <layout>
python -I -B tests/audio_recovery.py --score <publication> <scored> <layout>
F10Recorder.WorkerChecks --audio-tracks-worker <prepared> <digest> <worker> <layout>
```

Use `saved.sha256` from `<scored>/score.json` as the uppercase digest.
The [worker test](../projects/F10Recorder.WorkerChecks/ReplayLayoutSaves.cs)
checks the response and matching Saved event in memory. Inspect the request
ID and range, published path, digest, pipeline and shutdown trace in
`<worker>/worker.json`. This is a private worker with a closed source.
The [scorer](audio_recovery.py) inspects the actual cold MP4 and the
published replay. It checks for a single 192 × 64 video stream before
probing frames and bounds the raw decode. It requires contiguous timestamps
and numbered pictures
with parity, complementary cells and a flash every 0.5 s. A matched filter
locates the coded chirp for each flash independently on both channels,
including each source in the mix. Pilots verify the surviving input and
silence. Reject a missing, wrong or ambiguous code. A known signed delay
on each of 20 independent calibration pulses per source and channel before
and after the case must resolve within the 1 ms uncertainty allowance.
Subtract no fitted offset. Require every absolute offset plus uncertainty
to stay within 50 ms. Segment boundary skew cannot establish this result.

Expect 660 pictures and 16 audible markers per source and channel on cold
start, then 600 pictures and 14 markers in the [1, 11) second Save. Keep
the raw sample comparison, negative controls and per-marker results.
These digital checks isolate recovery and publication. Acoustic delay,
live consent and driver behavior, two-hour drift and release qualification
require separate evidence.

#### Recorded recovery results

The Release check on 2026-12-28 used LoopbackChecks `AD7F100BC289`,
WorkerChecks `CE0F89A12B4A`, the scorer `F9BC3FAC243F` and FFmpeg
`6E733E77A963` (SHA-256 prefixes). The original recovery path rejected
the 44.1 kHz return. The revised path preserved every expected PCM sample
through both losses, returns and counter resets. In both layouts the cold
MP4 decoded to 660 consecutive pictures and 528,000 stereo frames per track.
Each worker Save matched the scored file byte for byte and decoded to 600
pictures and 480,000 stereo frames per track.

With unequal device periods the first attempt lost microphone samples
64 ms into a 100 ms playback packet. In the reverse order, playback
consumed the first microphone samples before the packet arrived. After
the delivery change both schedules matched the complete encoder inputs
with one, two and four logical processors available to .NET.

An empty poll could emit one sample of silence over valid audio and
interrupt recording. This happened both when the poll crossed a nominal
100 ms deadline and when it started one sample later. A 10 ms default
period did not protect the first 100 ms block in the simulation. With
the pre-poll clock reading and bounded idle margin, LoopbackChecks
`246FF6843E73` reproduced both encoder inputs byte for byte in both
cases. WorkerChecks `67A9E8DD276B` saved both layouts again from the
22 verified segments.
Each result had the same complete digest as the calibrated replay below.

| Output | Markers per source and channel | Largest absolute offset | MP4 SHA-256 prefix |
| --- | ---: | ---: | --- |
| Mixed cold start | 16 | 0 ms | `0D280F855D74` |
| Mixed Save | 14 | 0 ms | `57756A94824E` |
| Separate system and microphone cold start | 16 | 0 ms on each track | `EEA257843B4F` |
| Separate system and microphone Save | 14 | 0 ms on each track | `C899A625E19C` |

Both calibrations recovered every injected delay with zero residual.
All ten negative controls failed as expected. Including the 1 ms allowance,
each measured channel passed the 50 ms gate. Keep the private score sheets,
input manifests and files for review through issue closeout. The steps
above regenerate the digital evidence.

A separate silent Windows loopback check observed 480 device ticks per
441 converted frames after priming. Treating these as client frames
introduced false gaps. Replaying all 124 packet timestamps per client
after scaling gave a maximum difference from the packet clock of 0.042 ms
at 48 kHz and 0.046 ms at 44.1 kHz. This check read timing metadata only.
It cannot establish A/V alignment or microphone behavior.

### Generated audio track replays

Read [test effects](test-effects.md#generated-audio-track-replays) first.
Use only a verified eleven-second `mixed.mp4` or `separate.mp4` from the
[virtual loopback test](#mixed-recording-transport). In PowerShell, set
`$source` to that file and `$chunks` to a new empty directory. Keep both
AAC streams in their original order when present.

```powershell
ffmpeg -v error -xerror -n -nostdin -i $source -map 0:v:0 -map 0:a -t 11 -vf fps=60 -c:v libx264 -preset veryfast -threads 2 -g 60 -bf 0 -force_key_frames 'expr:gte(t,n_forced*1)' -flags +cgop -c:a copy -f segment -segment_time 1 -segment_format mpegts -reset_timestamps 0 -avoid_negative_ts disabled -segment_format_options 'mpegts_copyts=1:avoid_negative_ts=disabled' "$chunks/%06d.ts"
if ($LASTEXITCODE) { throw 'Fixture conversion failed.' }
0..10 | ForEach-Object {
    "file '$($_.ToString('D6')).ts'"
    "duration 1.000000"
    "inpoint $_.000000"
} | Set-Content "$chunks/concat.txt" -Encoding ascii
```

Run Release WorkerChecks with `--audio-tracks-plan`, then
`--audio-tracks-check <chunks> <fresh-output> mixed|separate`. It checks
profile scopes, mismatched source rejection, serial packet construction and
publication through ReplayCache using a closed generated source and private
test demand. Maintenance must prepare all eleven indexes before Save.
The published path must use the bounded packet pipeline, join its workers
and complete parallel checked reads. Compare the SHA-256 of `packet.mp4` to the file at `published`
in `result.json`. Run
`python -I -B tests/microphone_mix.py <published-file> <fresh-score> --replay mixed|separate`
with the matching layout. Expect the interval [1, 11), 600 pictures and
480,000 decoded stereo frames per track. The independent scorer checks
the system channels and microphone tone against their expected intervals.

In separate mode a second, isolated cache runs the exact path through
materialization. It checks all eleven protected aliases against the source
bytes and tests that each denies write access. It deliberately stops at
encoder entry. Require closed handles and dependencies in
`cached-fallback/check.json` and no published file. A retained empty scratch
file is allowed only at the request's own partial path.

For the staged case, take the three final pictures of the first **separate**
chunk and write a video-only boundary to a fresh `$boundary` path.

```powershell
ffmpeg -v error -xerror -n -nostdin -i "$chunks/000000.ts" -map 0:v:0 -an -vf 'trim=start_frame=57:end_frame=60,setpts=PTS-STARTPTS' -fps_mode passthrough -c:v libx264 -preset veryfast -threads 2 -g 60 -bf 0 -flags +cgop -f mpegts $boundary
if ($LASTEXITCODE) { throw 'Boundary preparation failed.' }
```

WorkerChecks `--audio-tracks-stage <chunks> <fresh-output> <boundary>`
uses the real accepted Save, staging feed, source hash, packet writer and
publication. The simulated encoder returns the supplied video after the
entire protected input arrives. Verify `pipeline.feedHash` against the
first chunk, then run
`python -I -B tests/microphone_mix.py <staged-file> <fresh-score> --staged-reference <published-separate-file>`.
The 0.95–10.95 s cut starts 2,400 stereo frames earlier. The verifier
compares all 477,600 overlapping frames per track after decoding.

The `command` and `decode` arrays are plans for exact fallback. The focused
check does not start either process. For an offline software comparison
substitute libx264 for the video encoder and its hardware-specific options,
preserve the audio graph and use a fresh destination. Check both exit codes.
For separate audio only, save the decoder's stdout and stderr separately
as `progress.txt` and `decode.txt`. WorkerChecks `--audio-tracks-decode <folder>`
exercises just the receipt parser. A third audio stream or a missing AAC
packet with a timestamp gap must fail. Score the exact file independently
as above. This cannot qualify NVENC, live capture or storage.

The offscreen MigrationTests `<fresh-root> --playback-ui` checks the draft,
Apply, reset and persisted choice with simulated worker replies. The
[private worker](#audio-page-and-worker-pipe) checks the selected layout on
the pipe, refusal of legacy Apply, and preservation across a device change.
Its separate mixer fixture still tests a single mix independently of the
paused profile. Neither test starts recording.

### Microphone mute shortcut

The Windows [worker shortcut](../projects/F10Recorder.Windows/MicrophoneShortcut.cs)
uses Alt+F2 with key repeat suppressed. It is active for a writable,
activated profile with system audio on and an available microphone in
enabled or muted mode. An existing replay, overlay or screenshot shortcut
keeps its binding. Controls shows conflicts or unavailable registration.
Use the Audio button to enable a disabled microphone, including after
Windows restores permission. Toggling mute does not restart the engine.

Run [LoopbackChecks](#playback-device-selection) for the
[simulated registration and dispatch checks](../projects/F10Recorder.LoopbackChecks/MicrophoneShortcutChecks.cs).
They check the chord, registration and release counts, conflicts, failed
preference writes, stale or duplicate presses, timer wrap, disappearance,
denial, restoration and shutdown. Inspect `shortcut.json` and the
[mixed output](#mixed-recording-transport) for state and audio evidence.
The [offscreen worker check](#audio-page-and-worker-pipe) verifies the
Controls row and Audio tooltip using simulated status, and verifies that
the private worker does not claim the shortcut. These checks inject no
keyboard input and do not test physical Windows delivery. Configurable
shortcut editing is tracked in [#38](https://github.com/ju57/f10-recorder/issues/38).

#### Attended Windows shortcut check

Run WorkerChecks with `--microphone-shortcut-plan` first. With permission to
register the global shortcut, use a fresh private output directory and run
`--microphone-shortcut-attended artifacts/<fresh-folder> --register-alt-f2`.
See [effects and shutdown](test-effects.md#virtual-microphone). The
[helper](../projects/F10Recorder.WorkerChecks/MicrophoneShortcutCheck.cs)
uses the Windows message loop, a paused profile and a simulated input.

Wait for `READY Alt+F2` or verify that `ready.json` matches the running
process and no result exists. Only then press and release Alt+F2 twice,
about two seconds apart. A pass requires successful exit and two accepted
events in `result.json` with increasing revisions, the same selected input
and persisted transitions from enabled to muted and back to enabled.
Check the event log and window shutdown. A registration failure ends the
attempt before any key press. Inspect `registrationStatus` and the optional
Windows error in `registrationError`. The final `status` reflects disposal.
A busy shortcut leaves physical delivery unverified. Keep the existing
owner's binding intact. This check provides no recorded audio evidence.

## Playback device selection

Use fresh isolated output folders under `artifacts/` and the [test effects](test-effects.md) guidance. These Release checks require no device access, worker process or live acquisition. All run in Windows CI.

- `F10Recorder.MigrationTests <fresh-root> --playback-ui` exercises the offscreen Audio controls with a controlled device list and meter result. It checks same-name choices, default changes, Reset, Apply, disappearance, disabled audio, renaming and return. A controlled worker reply uses a real profile commit.
- `F10Recorder.WorkerChecks --playback-packets <fresh-root>` sends settings and status through framed in-memory messages. It checks the render-only ID predicate and compares complete generated 48 kHz stereo PCM transports with the expected timeline. The two IDs differ only by case. Each file has a 440 or 880 Hz tone, one second of silence, then the original tone on a new client counter. The acquisition clock and save cutoff keep the same epoch.
- `F10Recorder.LoopbackChecks <fresh-root>` runs the [loopback thread](../src/LoopbackAudio.cs) with a virtual render endpoint and clock. It checks missing startup, a different ID, three device loss codes, a format mismatch followed by loss, compatible return with a reset counter, cancellation and hard failures. Expected PCM and timestamps cover the entire outage. The [delayed reopen checks](../projects/F10Recorder.LoopbackChecks/ReopenChecks.cs) also observe writes while setup is blocked, force a writer pass during a slow client start, and exercise a late first packet, concurrent writer and endpoint failures, cancellation and shutdown with a blocked writer. The [Audio page checks](../projects/F10Recorder.MigrationTests/PlaybackChecks.cs) also verify that the format warning changes to unavailable after another disconnect and clears on recovery.
- `F10Recorder.WorkerChecks --playback-recovery-check <fresh-root>` rehearses one bounded interruption using simulated worker snapshots. It compares the production PCM transport with expected timestamped packets, including the complete silent interval and the returning client's reset frame counter. See [offline recovery](#offline-recovery) for the optional video check.

The [held correction route](profile-migration.md#launch-effects) separately checks same-name ID changes through a real paused worker and reopen. A disabled input keeps its saved identity. Windows endpoint enumeration, real meter readings, physical routing and saved A/V require their own checks. Meter activity alone cannot establish captured content. A live check needs distinct coded signals on the selected and other endpoints, a worker save and independent decoding, with no Windows volume changes.

[Storage admission](../docs/storage-admission.md#playback-specific-measurements) requires matching capture headroom for the exact playback endpoint and format, or a separate video-only measurement. An active switch without matching evidence must fail before tearing down replay. [Offline checks](replay-output-demand.md#playback-storage-checks) exercise both layouts without opening a device.

### Offline recovery

Preview `F10Recorder.WorkerChecks --playback-recovery-plan`. The [controller](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryController.cs) starts at simulated readiness. Allow two seconds of healthy audio before the disconnect prompt. The operator has up to 12 seconds for Windows to report absence. After two seconds of confirmed absence and warning, the operator has up to 16 seconds for Windows to rediscover the same ID. Require at least two seconds of stable recovery. Stop on the first failure or at 40 seconds.

The [response limits](../docs/beta-spec.md#accepted-numerical-gates) are independent of operator time. Require a visible warning within two seconds of loss and healthy capture within ten seconds of return. Measure conservatively from the last poll before either Windows or the recorder first signals the change. The offline fixture simulates visibility and media health. Live evidence would require observing the actual UI and capture. The fixture checks both event orders at the inclusive limits and one millisecond late.

Session, capture process, epoch, playback selection and the owner's active capture model revision must remain fixed. A missing heartbeat over 400 ms, stalled picture or time counters over 1.5 seconds, storage warning or hold, unexpected stop or second loss rejects the attempt. This check issues no Save. A fresh worker has no output selection, so its output demand is `Unmeasured` with no revision. The controller separately requires safe capture status and a matching owner observation on every poll. It never authorizes a recording or export.

The [rehearsal](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryChecks.cs) optionally accepts two extra operands after the fresh folder, a retained audio-only poll log and its uppercase SHA-256. It uses presence and availability observations only. Worker state and video progress are simulated throughout. Gaps during stable baseline and recovery cues of up to 1.5 seconds can receive additional simulated polls counted in the report. The controller itself never interpolates. Audio changes use the first 10 ms packet boundary at or after the observed transition. The report is ineligible for live admission.

Run `F10Recorder.WorkerChecks --playback-recovery-monitor-check <fresh-folder>` for the
[elapsed-time rehearsal](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryMonitorChecks.cs).
It exercises the [monitor](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryMonitor.cs)
with simulated worker, endpoint, screen and media observations. Two dedicated STA
threads run sequentially, each generating an in-memory chirp and waiting for
1,182 or 1,174 ms. Polls continue on the owner thread. Inspect `polls.jsonl`
for the scenario, poll intervals, phase changes, prompt delivery, cue thread
times, joins and failures. The monitor never fills gaps. Every consecutive
pair must fit within 400 ms from the first read's start through the second
read's completion. The previous read's start also bounds the response clocks.
An advancing counter after a stall still fails the 1.5 second limit.

The adapter expects an already admitted capture, with retention set before
session registration, and the GUID from its capture directory. The cache's
internal session ID is separate. Its owner must provide bounded, cancelable
worker and safety calls, timely prompts, independent evidence of a readable
Settings panel and a compatible selected endpoint, and an independent health
signal available before the return chirp. A worker warning flag alone cannot
prove visibility. The owner must join the worker and confirm producer exit
before inspecting preserved closed segments for picture and audio continuity.
No live command is exposed by this rehearsal.

### Offline operator sequence

Preview `F10Recorder.WorkerChecks --playback-recovery-plan`. Run
`--playback-recovery-stimulus-check <fresh-folder> <one-digit-cards> <two-digit-cards>`
with the retained [card fixtures](#recovery-inputs-and-closed-media).
The [software rehearsal](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryStimulusChecks.cs)
uses the elapsed-time monitor. It simulates foreground ownership, the operator,
Windows discovery, capture health and the named audio sink. No window opens.
The [stimulus](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryStimulus.cs)
waits up to eight seconds for its own unobscured foreground window before
readiness. It never clicks, activates another process or treats launch order
as evidence. Once ready, deactivation or a hidden surface ends the check.
The separate capture-excluded Settings card must remain nonactivating.

The renderer targets 60 Hz with a private timer. It decodes a 192 × 64
counter and complement from each generated bitmap. Inspect `sequence.jsonl`
for picture times, late slots, the two instructions and their replacements,
polls, cue hashes and joins. Hold replaces the disconnect prompt. The return
chirp waits for the restored instruction. The monitor continues sampling
through both simulated playback calls. A software receipt establishes
rendering only. Actual presentation times, observable warning and independently
decoded media still require evidence from the same admitted session.

For the [whole-frame readback check](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryFrameChecks.cs),
use the same preview followed by `--playback-recovery-frame-check <fresh-folder>`.
The Windows software rasterizer (WARP) receives the prepared 1000 × 180
panel. The check copies it back, compares the full panel, verifies every
counter row and checks the instruction against the requested phase. It
injects mixed counters, a stale label, cancellation and synthetic display
observations. No window or swap chain is created.

The [flip path](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryFrame.cs)
for a separately authorized test owner uses an opaque black back buffer
and submits each checked panel once. Acknowledgment needs the next present
count, the matching refresh and its timestamp, with advancing refresh
and acquisition-clock readings. After the first numbered frame, a display
gap over 50 ms fails. Keep the 100 ms observation deadline and separately
check the original recorded-picture timing and audio limits. A software
readback supplies no evidence of display timing or recorder behavior.

The monitor check also withdraws a picture after preparation and before
submission. The [signal port](../projects/F10Recorder.WorkerChecks/PlaybackSignalPort.cs)
can supply one stereo chirp on the selected endpoint with 200 ms of leading
silence and silence after the last sample. The check verifies exact boundaries
across uneven buffer sizes in memory. The two-output isolation sequence uses
its original generator. A live observer must independently confirm stabilization,
packet timestamps, content and the return deadline in the retained recording.

Run `python tests/playback_recovery.py` for the software check plan. Add `--check <fixture-root> <fresh-output>` to [encode and independently decode](playback_recovery.py) numbered pictures with the generated audio. This local companion requires Python 3.11+ and FFmpeg with libx264 and ffprobe on PATH. It checks every picture number, timestamps, stereo tone, decoded silence and return. Negative controls cover a repeated picture with advancing timestamps, a missing picture, a shifted timestamp, unexpected sound, late audio and missing audio. No camera, microphone, system audio, recorder or real storage model participates. A live worker run still needs independent admission, an owner and shutdown path, a moving source and decoded evidence from that session.

### Recovery inputs and closed media

The [input check](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryInputChecks.cs)
uses a synthetic 16-second recovery fixture from the preceding section. Keep
its original `recovery.json`, movie directory and tool versions together.
Preview `python -I -B tests/playback_recovery_segments.py plan` and
`F10Recorder.WorkerChecks --playback-recovery-plan`. Run these steps with
fresh outputs under `artifacts/`.

1. Use the [segment check](playback_recovery_segments.py) with
   `prepare <movie-directory> <recovery.json> <fresh-segments>`. It preserves
   the original AAC and encodes one-second closed H.264 groups in MPEG-TS.
2. Run `--playback-recovery-input-check <fresh-check> <one-digit-cards> <two-digit-cards> <segments>`.
   Supply trusted software renders of the actual Settings status card at
   824 logical pixels and 1× scale. Each folder contains `before-824.png`,
   `absent-824.png`, `waiting-824.png` and `restored-824.png`. Use a healthy
   buffer counter with one digit in the first set and two digits in the
   second. The warning must persist when the picker lists the endpoint
   before loopback has recovered. The [observer](../projects/F10Recorder.WorkerChecks/PlaybackRecoveryInputs.cs)
   checks the heading and detail region, ignoring the changing seconds
   digits. Reject unsupported geometry or unknown pixels. A supplied
   bitmap and a simulated visibility flag cannot establish live visibility.
3. Use the Python check with `verify <movie-directory> <recovery.json> <check>`.
   It binds the transition times and final file hashes before checking all
   picture numbers, independent segment decode, AAC timing, stereo cues
   and silence. The synthetic clock starts at zero and includes one AAC
   priming packet. A single initial group can cross the MPEG-TS 33-bit
   timestamp boundary. The normalized packet times must still match exactly.

For a separately verified, stopped native session use
`--playback-recovery-retained-check <fresh-check> <segments.csv> <SHA256>`.
This reads the first 16 closed files after the deliberately excluded startup
chunk. Compare the [inventory](../projects/F10Recorder.WorkerChecks/PlaybackRecoverySegments.cs)
with the original retained hashes. This check covers a native prefix only.
Use actual native manifest times and the acquisition epoch for live media.
Never apply the synthetic first timestamp, priming or duration assumptions
to a native run.

### Offline coded playback analysis

Use Python 3.12+ on Windows and the measured managed FFmpeg 9.0.2 bin
directory. The script checks both executable hashes. Follow the
[test effects](test-effects.md) and use a separate new output folder per
command. Stop after any unexpected result and retain its report and log.

```powershell
python -I -B tests/playback_isolation.py plan
python -I -B tests/playback_isolation.py check --tools $bin --output $freshControls
python -I -B tests/playback_isolation.py analyze --tools $bin --output $freshReport --selected A --input $mp4 --sha256 $receiptHash
```

For analysis, supply the saved **MP4** SHA-256 from the independent trial
manifest. Inputs must be local artifacts up to 512 MB. This check targets a
60-second H.264 file at 60 fps with one 48 kHz stereo AAC track. It checks
decoded frame times and sample counts, keeps the audio PTS origin, and
scores both channels separately. It allows up to 60 seconds per tool process,
twelve processes for the rehearsal and three for analysis.

The rehearsal encodes clean A and B examples and an A example with B mixed
into the right channel during simultaneous bursts at −20 dB relative to A.
It also tests decoded samples and timestamps with known faults. The scoring
rules are specific to this fixture.

- At 1, 29 and 57 seconds, start four slots spaced 500 ms apart in the
  order A alone, B alone, both, quiet. Show IDs 17 through 28 in order for
  six frames each. Use five black or white 32 × 24 cells, most significant
  bit first, at the top left. Keep this strip black otherwise. Allow four
  to eight frames per ID and 150 ms placement error. Measure from the first
  decoded appearance, independently of the scheduled time.
- Each active signal plays two successive 100 ms tones in both channels.
  A uses 600 then 1000 Hz, B uses 1600 then 2000 Hz. Reverse each pair in
  the middle group. Generated tones have peak 0.04 and 2 ms outer ramps.
- Find the first selected frequency at or above the 0.008 peak threshold in
  5 ms bins within 120 ms of each active marker. Require absolute onset
  offset plus one bin to fit within 50 ms. An ambiguous boundary needs
  investigation. This allowance covers binning only.
- Check the middle 80 ms of each tone. Require the intended frequency at
  or above 0.008 peak. Each competing frequency and the other half of the
  selected code must stay at or below both 0.0012 peak and 5% of the
  intended amplitude. Outside selected bursts plus one bin on each side,
  require every bin's RMS at or below 0.001 and 5% of the quietest verified
  selected tone's equivalent RMS. Spectral checks exclude transitions.

The [named worker prelaunch](replay-output-demand.md#named-worker-prelaunch)
and this rehearsal are complementary offline checks. Before claiming
physical isolation, bind a worker Save and its cutoff to the same clock as
the visual cues and independently witness both named render endpoints
playing their codes. A quiet competitor interval in the saved file cannot
prove that B played. This script neither starts devices nor verifies the
absolute cutoff, physical presentation latency or two-hour drift.

### Audio-only startup probe

Use the reviewed stereo plan and distinct competitor ID hash from the
[two-endpoint simulation](#two-simulated-playback-endpoints). Preview the
[effects](test-effects.md) with `--playback-audio-probe-plan`. Run
`--playback-audio-probe-check <stereo.json> <plan-SHA256> <competitor-ID-hash> <fresh-folder>`
offline. The simulation injects separate frame and timestamp faults.

With permission for both outputs, use `--playback-audio-probe` with those
four inputs, a new folder and the trailing `--play-and-monitor-both-once`.
The 3.2-second probe covers selected only, competitor only, both and quiet.
The first rejection on each mix remains in `probe.json` while the probe
collects the rest of the bounded packet trace. `PeakRms` gives the highest
packet RMS in each 250 ms window relative to the scheduled audio cues.
Inspect packet continuity and signal levels separately. A zero exit means
the probe completed. This route cannot establish visual sync, isolation
in a replay or continuity under recording load. This probe retains the
raw first interval for diagnosis. Never chain a live take.

### Stabilization before the first cue

The single take keeps the common clock origin, first cue at one second
and cutoff at 60 seconds. Each observer may exclude only its first packet
if it carries the discontinuity flag. That packet must start no earlier
than 50 ms before the origin and end within the first 50 ms. Its successor
must have the exact next frame position, a later timestamp within 50 ms
of both the first packet and the origin, and no discontinuity flag. Record
the excluded timestamp and initial delta in the take. An unflagged first
packet always starts the timing baseline.

From the first trusted packet onward, require contiguous positions,
strictly increasing timestamps and an absolute error of at most 2 ms
per interval, including during stabilization. Compare against the exact
frame duration without rounding to whole ticks. Neither observer can
reset its baseline. Both must demonstrate at least five consecutive
intervals covering at least 100 ms in timestamps and 4,800 sample frames
by 500 ms on the shared clock. A 150 ms stall after admission and before
the first cue stops the take. Scoring windows and Save timing are unchanged.

Use `--playback-audio-probe-replay <fresh-folder>` for virtual controls.
The same command runs 24 fixed-step schedules and 12 schedules with simulated
coarse sleeps of 14.8–15.9 ms, 1 ms of additional timer latency and varied
status costs. It saves the comparison in `schedule.json`, one full success in
`status.json` and partial traces for late or skipped cues, mismatched refresh,
lost readiness and a stalled controller. These cases use generated data only.
Optionally append `<probe.json> <SHA256>` for a completed 3.2-second trace
with 480-frame packets. The check feeds the saved packet metadata and
generated PCM into the same take loop. Delivery cadence, remaining packets,
display timestamps and cutoff are simulated. No device or export is used.

#### Black frames before cue groups

The same offline command writes `black-probes.json`. It compares the
ordinary 24 transitions with an extra black frame 500 ms before each
group, at 0.5, 28.5 and 56.5 seconds from the signal origin. It parses both
controller modes and checks that neither accepts the other's preflight.
The separate [idle comparison](#standalone-idle-comparison)
stops after the first flash of the second group.

Each probe uses ID zero and needs its own presentation count and matching
refresh strictly before 100 ms. Use `loopMs` and `Probe` to distinguish it
from a required return to black. `Submit`, `Displayed` and `Matched` use the
reported stopwatch frequency. The [checks](../projects/F10Recorder.WorkerChecks/PlaybackMarkerChecks.cs)
compare all 12 flash timestamps, 12 clears, both audio observations and
overlap results against the ordinary schedule. They include a 96 ms wait,
24 ms simulated status checks, and failures for missing, repeated, skipped,
late or inconsistent evidence. An invalid case must stop before the simulated
cutoff. This experiment cannot show whether Windows will report a new
refresh after a long pause.

#### Standalone idle comparison

The [display controls](test-effects.md#standalone-idle-comparison) exercise
both schedules with virtual time. The [standalone helper](../projects/F10Recorder.WorkerChecks/PlaybackIdleCover.cs)
uses the same marker scheduler and one-query polling loop as the take.
Each schedule starts with the four setup frames and a confirmed black cover.
The first flash targets 5.5 seconds after that black refresh, within the
five-to-six-second range observed with worker startup. The clock starts
from the refresh even if confirmation arrives later.

| Target after confirmed black | Original | Probes |
| --- | --- | --- |
| 5.0 s | Hold black | Redraw black |
| 5.5, 6.0, 6.5 and 7.0 s | Flash 17–20 | Same |
| 7.1 s | Clear flash 20 | Same |
| 33.0 s | Hold black | Redraw black |
| 33.5 s | Flash 21 | Same |
| 33.6 s | Clear flash 21 | Same |

Each flash has a scheduled clear 100 ms later. Both schedules hold black
for 26.4 seconds between the clear of 20 and flash 21. Redrawing black
interrupts inactivity on the graphics surface while keeping the image black.
Require distinct presentation counts, advancing refreshes, the existing
20 ms flash tolerance, strict 100 ms observation deadline and four-to-eight
60 Hz frame periods of visibility per flash.

Compare `comparison.frames` in the two `cover.json` reports by `kind`,
`targetMs` and `Id`. Presentation counts differ between schedules.
`blackMs` measures the confirmed black interval before a flash, including
any redraw. `idleBeforeSubmitMs` runs from the preceding confirmed refresh
to the next submission. `confirmationMs` measures submission to observation.
Use `display-polls.json` for the last reading on failure. A stale probe
ends its schedule before the next flash. Two passing display checks leave
behaviour under capture load unresolved.

### Two simulated playback endpoints

Start with the retained [named stereo plan](replay-output-demand.md#one-minute-named-stereo-calibration)
and its SHA-256. Choose a different eligible render ID by its complete hash
from the bound inventory. An equal display name is allowed. No current
endpoint lookup is needed. Use the same measured Core and Windows libraries,
the [test effects](test-effects.md) limits and separate fresh directories.

```powershell
& $dotnet $workerChecks --playback-signals-plan
& $dotnet $workerChecks --playback-signals-check $plan $sha $otherIdHash $freshPair
python -I -B tests/playback_isolation.py plan
python -I -B tests/playback_isolation.py pair --tools $bin --manifest "$freshPair/simulation.json" --sha256 $simulationHash --output $freshMedia
```

Use the SHA-256 of `simulation.json` recorded in the trial manifest for
`$simulationHash`. The two compressed float32 stereo sources and the 3,600
five-cell strips come from WorkerChecks. Python checks their hashes and uses
the recorded delays to align the sources with the strip. Eight bounded
tool processes encode, probe and decode two synthetic files. The
[independent scorer](#offline-coded-playback-analysis) checks their content
and compares decoded onsets to the simulated packet observations.

The simulation runs two observers before either output and advances both
ports every 10 ms of simulated time. Packet sizes differ from the generator
write sizes. Injected delays are 10 ms for A and 17 ms for B. Timestamps
use 100 ns units on one synthetic clock. Require contiguous sample positions,
valid timestamps, packet time steps within 2 ms of expected, twelve ordered
presentations within 20 ms of schedule and a simulated Save cutoff within
50 ms of the end. Reject missing observers and interrupted streams.

The independent packet observer checks both channels near each marker.
It retains levels and times, discarding each 5 ms sample block. An active
burst must start within 45 ms of the visual cue. Score the central 70 ms
of each tone using the same peak and interference limits as the file
scorer. Check quiet intervals around the burst and across inactive slots.
At IDs 19, 23 and 27, require all four measured onsets to be within 20 ms
of each other. Compare the decoded bin center with the observed center
within 5 ms. The two example files each contain one output.

Only simulated ports are reachable from these commands. Simulation does
not establish physical routing, speaker audibility or worker readiness.

### Single Save controller

Follow [test effects](test-effects.md) and
[evidence reuse](experiment-contract.md#before-new-recordings). Start with
the [private worker inputs](replay-output-demand.md#offline-playback-switching-with-two-measured-receipts)
and the [simulated pair](#two-simulated-playback-endpoints) for that exact
stereo plan. Use a fresh private directory for each command. The first six
arguments in `$workerInputs` below are the stereo plan, its SHA-256, named
receipt SHA-256, video-only receipt, its SHA-256 and the fresh directory.

```powershell
& $dotnet $workerChecks --playback-switch-controller-plan
& $dotnet $workerChecks --playback-switch-controller @workerInputs $history $historyDigest $pair $pairHash
# Replace the output directory inside $workerInputs before the next check.
& $dotnet $workerChecks --playback-switch-controller-preflight @workerInputs $pair $pairHash
python -I -B tests/playback_isolation.py plan
python -I -B tests/playback_isolation.py publication --tools $bin --manifest $controllerReport --sha256 $reportHash --output $freshAnalysis
```

The closed rehearsal expects 62 one-second generated H.264/AAC transport
segments at 60 fps, numbered from zero, and their CSV in private storage.
Use synthetic A from the pair with one second of black and silence added
on each side. Keep a common timestamp origin and closed GOPs. Bound the
total to 32 MB. Compute the history digest as SHA-256 of concatenated ASCII
uppercase SHA-256 hex strings in numeric chunk order followed by the CSV.
The controller copies this exact set and exercises the worker over its
current-user pipe. It stamps one request at the end of the virtual cue
schedule. The retained session uses reported progress at 61 seconds, with
one second of pre-roll. The simulated media-clock log tests the parser
separately. Neither result qualifies a physical acquisition clock.

Preflight checks the actual named worker recipe and throws before launching
the producer or starting loopback. Keep the generated `preflight.json` and
its manifest hash. A different helper, receipt, pair, host, volume, exporter,
schedule or endpoint selection requires a new preflight. No catalog is installed.

**Check each take.** Verify [recording scope](../docs/agents/issue-tracker.md#recording-permission)
for the primary display and both named mixes. Coordinate the attended playback
and obtain any outstanding playback permission before using `--playback-switch-take` with the
same first six inputs in a fresh directory, the pair and hash, matching
preflight file and hash, and the explicit
`--record-primary-and-monitor-both-named-mixes-once` acknowledgment.
The controller marks the preflight spent before launch. No retry.

For the [black frame diagnostic](#black-frames-before-cue-groups), use
`--playback-switch-black-probe-preflight` and, after the same scope
and playback checks, `--playback-switch-black-probe-take`. Each uses the arguments
of its ordinary counterpart, including a fresh folder for each command and
the same final acknowledgment for the take. The receipt binds
`ProbeBeforeGroups` to true for this pair and false for the ordinary pair.
The diagnostic redraws black 500 ms before flashes 17, 21 and 25. Each
redraw must be confirmed independently. The following flash still needs
its own count, matching refresh and original timing. The ordinary take
keeps its original schedule.

The full-screen black DXGI surface must be foreground before acquisition,
with an unlocked local desktop. Initial activation can settle for 300 ms.
If focus is still absent, click the prompt within eight seconds of showing
the cover. A subsequent loss of focus stops the trial, even after focus
returns. The cover surrounds the worker lifetime.

The first focus event in the cover or worker trace contains a bounded
`startup` record. Convert differences between its QPC timestamps to seconds
using `Frequency`. `FocusAdmitted` marks the controller's decision after
processing input. Only the click path explicitly refreshes the form to clear
the prompt. Compare `RefreshBegin` and `RefreshEnd` with `SurfaceBegin`,
`SurfaceEnd`, `Submit` and `PresentReturn`. Paint fields describe WinForms
callbacks through initial acknowledgment. A callback can occur while waiting
for DXGI. Neither a paint nor a successful Present establishes display.

For cover markers, the second column of `dxgi-present.csv` is
`statistics_observed_qpc`, the time of each statistics query result. Earlier
cover traces labeled this value `present_return_qpc`. The separate pacing
fixture continues to report actual Present return times under that name.
Only a matching `sync_qpc` supplies `Displayed`. A marker
requires matching present counts and display and sampling refresh counts
from [DXGI frame statistics](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/ns-dxgi-dxgi_frame_statistics).
On stale statistics for the initial cover, the fixture calls [DwmFlush](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-idxgiswapchain-getframestatistics)
and checks the exact present again. Before the worker starts, the initial
black frame must be acknowledged within one second. For the ordinary
and long-gap display checks the window starts at the black frame submission.
The first two stale samples can trigger immediate flushes. Further startup
flushes are spaced by at least 1/60 second, up to 60 calls in total.
After the last flush the fixture keeps polling until the same deadline.
It checks focus and stop requests between samples and logs each sample.
It never resubmits the frame or accepts a late observation.

The single take and its [display-only warm-up check](test-effects.md) sample
the fresh surface before submitting four unscored dark frames at sync
interval 2. They sample after each submission and after waiting for the next slot.
If the final slot opens before two setup counts are confirmed, the helper
continues reading statistics while a later setup count is still possible.
It checks focus and cancellation between polls, keeps the slot for black
and uses the original deadline. There are no extra submissions.
At least two distinct setup counts must have matching refresh pairs and
timestamps within their own submission and observation bounds. Counts,
refreshes and timestamps must advance together. Repeated identical
readings add no evidence. The single black frame at interval 1 must then
confirm count 5 with its own later refresh and timestamp. The one-second
window starts at the **first setup submission** and includes the final
focus and stop check. The worker starts only after this check succeeds.
Inspect `startup.Warmup` in `worker-take.json` or `cover.json`. The setup
frames precede capture. Timed marker IDs still start at 17. Preflight
opens no display surface and cannot verify this sequence.

Every timed cue and return to black requires its own matching refresh
observed strictly before 100 ms from submission. The ordinary and long-gap
display checks retain the synchronous two-flush comparison. The take and
warm-up check instead [schedule changes independently of confirmation](../projects/F10Recorder.WorkerChecks/PlaybackMarkers.cs).
They sample the oldest pending presentation once per iteration without a
compositor flush. While evidence is pending, the loop requests another
iteration within 1 ms or at the next change, whichever comes first.
The take continues servicing both audio ports. Native calls and wake-ups
can still run late. A late observation cannot extend the window.

At the scheduled end of a marker, submit black even when the numbered
frame is still pending. Its confirmation must retain the original count,
refresh pair and timestamp bounds. A newer count cannot stand in for
an older one. A marker and its clear can both be pending, but no new
numbered cue may follow an unconfirmed clear. Require all twelve cues
and their twelve clears before stamping a Save request. The diagnostic
also requires all three redraws.

Check for an observation between submission and acknowledgment. Both
endpoint observers must start before playback. The controller timestamps
the Save at the cue boundary, then checks the two observations before
sending that request. It compares the worker trigger, media-clock epoch,
interval and correlated Saved event. A lost acknowledgment uses the exact
trigger and a separate cleanup deadline. The controller cancels only its
own pending request and checks for settlement before Quit.

Health checks run before the common origin, then at 175 ms plus multiples
of 250 ms from that origin, and again before dispatch after verification.
Each numbered marker is due on a 250 ms boundary and returns to black
100 ms later. The offset leaves 75 ms on either side of the nominal check
slot. Late loop iterations do not shift subsequent deadlines. The actual
display timestamp must still be within 20 ms of each numbered target.

The take and standalone display check use a private high-resolution waitable
timer in the last 32 ms before a transition. The take also uses it before
cutoff. After pumping the UI, request at most 2 ms or the remaining time,
whichever is shorter. Skip the wait if the deadline has arrived. Outside the
32 ms window the loop can sleep normally. No spin loop, global timer change
or retry is needed. A timer failure stops the check.

Reject an overdue or skipped numbered cue as soon as the loop detects it.
Check the matching refresh as soon as it arrives. A failure ends the take
before another numbered cue or Save. If a failed query crossed the clear
deadline, request black before propagating the error. This request alone
supplies no display evidence. Keep the final timeline checks as well.
The 20 ms check validates the timing of the generated test signal. The audio
observers and the publication check already use the measured display timestamp
to assess alignment. Neither a scheduled time nor the time of the statistics
query substitutes for that timestamp.

On a live attempt, `worker-take.json` includes the in-memory `schedule`
when the worker exits, including handled failures. It contains at most
242 checks and 24 transitions, or 27 transitions for the diagnostic.
Controller times use 100 ns units. Subtract
`Origin100ns` and divide by 10,000 for elapsed milliseconds.

- In `Checks`, compare `Start`, `Pumped`, `Safe` and `Validated` to separate
  the UI pump, safety checks and worker status round trip with validation.
  `Failed` timestamps the exception when a step throws.
- In `Transitions`, compare the previous UI pump and wake times in
  `PreviousAdvance` with its `Deadline`, `Loop100ns` and `Entry100ns`.
  `Deadline` is the next scheduled transition or cutoff. Audio servicing occurs
  between wake and the next loop. ID zero identifies black. Only an extra
  redraw has `Probe: true`. All other ID zero entries are required clears.
- Display fields `Submit`, `PresentReturn`, `FirstQuery`, `Displayed` and
  `Matched` use **raw stopwatch ticks**. Divide differences by `Frequency`
  for seconds. Only a validated refresh supplies `Displayed` and its converted
  `Observed100ns`. Nulls indicate stages that were not reached or completed.
  `Cutoff100ns` records the loop boundary and cannot establish a Save.

After a display-only check or live take, inspect `display-polls.json` beside
the main report. The helper collects timed markers and returns to black in
memory and writes this separate diagnostic at shutdown, including handled
failures. The initial cover still uses the startup trace. Match entries by
order, marker ID and submission tick. All times here use raw stopwatch ticks.

- `Polls` counts queries, flushes and pauses. For the take and warm-up
  check the timed entries contain queries only. The outer loop owns
  the waits. `Steps` retains the first 32
  operations per transition. `Omitted` counts later operations. Each step
  has a kind, begin and end ticks and a result (HRESULT for queries and
  flushes, null for a completed pause). Query samples include both refresh
  counters, the present count and sync timestamp.
- Compare `LargestQueryGapTicks` between consecutive query results with
  `Longest`, the longest measured operation. A long gap alone cannot identify
  a blocked call. Scheduling delays can also occur between operations.
  `Last` and `LastQuery` preserve the final operation and last returned
  sample even after overflow or a failed flush. For milliseconds, multiply
  tick differences by 1,000 and divide by `Frequency`.
- Use these fields for diagnosis only. A stale query, timeout or failed
  refresh check cannot supply a display timestamp.

Use the manifest hash of the final `controller.json` for closed work or
`worker-take.json` for a live result. The Python publication check binds
the one-minute MP4 and `take.json` hashes, decodes the selected audio and
video, and checks marker and tone offsets against the observations. An
accepted Save alone is insufficient. Preserve failures and partial evidence.

### Display event comparison

The [optional display check](test-effects.md) compares the usual DXGI
statistics with PresentMon's event-derived display times. It has no path
to the single take. Preview the effects first. The ordinary offline
cover controls write `event-controls.json` using simulated rows.

Read `events.json` alongside `cover.json` and `display-polls.json`. The
first four setup frames and black are unscored. For each of the next
eight calls, check the actual count, marker ID, PID, swap chain, interval
and unique DXGI start and end inside that call. The v1 stream supplies
the start tick and the durations to return and display. The source thread
and session name are local context. The CSV cannot attest either one.
Never use a nearby event, a row number or the PresentMon frame ID as
the submitted count.

`Shown`, `Received` and `Delivered` are raw stopwatch ticks for the
derived display time, pipe read and controller dequeue respectively.
Both receipt and delivery must precede 100 ms from submission. A row
first seen during shutdown has no delivery tick. Inspect the signed
event minus DXGI difference, the numbered cue error (±20 ms), and
the visible interval through each clear (four to eight 60 Hz frames).
A clean comparison means the diagnostic collected all eight timely
observations and the primary check succeeded. It establishes neither
clock equivalence nor completeness of Windows tracing. Missing, dropped,
late or ambiguous results cannot replace a failed primary observation.
Replaying a closed trace cannot measure the original delivery delay.

## Common clock checks

Run `tests/audio-clock.ps1` for common-epoch checks, bit-exact timestamped PCM
round trips in all five supported sample formats, and evaluation of the actual
FFmpeg timestamp expression. A delayed PCM write must preserve acquisition PTS.
The expression test checks a 100 ms acquisition-origin change and a later RTC
change without changing source frame intervals.

Native device positions order complete PCM packets. Continuous packets retain
their bytes even when individual QPC observations jitter; there is no padding or
trimming at those boundaries. The first trustworthy observation anchors this
stream to the existing session epoch. Subsequent observations update phase at
roughly one-second intervals, with a 0.1 smoothing factor and at most one
millisecond of correction per update. Apply at most a quarter of the shorter
adjacent packet at a time. Carry the remaining correction across trusted
packets and cancel it on a new acquisition anchor. At 48 kHz the modeled
envelope is ±500 ppm with ±0.6 ms alternating timestamp jitter. Thirty-minute
Core checks bound settled timing error to 8 ms. Include a returning 96 kHz
device delivering 48 or 64 converted frames per packet. The old 48-frame
case rejected ordinary drift as a clock jump. The revised checks measured
a maximum 5.604 ms error across those short periods.

The microphone adapter fits adjacent mono packets to this timeline before
mixing. Fit packets of at least three frames using a one-sample step for
short packets and up to one sample per complete 10 ms for longer packets.
A fixed one-sample step lost a transition
from the expected 20 ms window after 33 seconds with 100 ms packets. Toggle
the virtual input every 100 ms and locate all 2,400 edges per direction in
the stereo output. The four-minute cases measured a maximum 5.021 ms error
after a 96 kHz return at both signs of 500 ppm. These clock models and
in-memory mixer checks are separate from the decoded content measurements
and live hardware qualification.

Acquisition packet PTS may differ slightly from nominal PCM duration. The real
FFmpeg audio path uses `aresample=async=100:min_comp=0.001:min_hard_comp=0.1:comp_duration=1:flags=res`
to reconcile gradual drift without inserting zeros per packet. Soft compensation
can stretch/squeeze up to 100 samples/second; hard compensation remains possible
at an actual 100 ms discontinuity. Bit-exact decoding before that filter and
signal/marker checks after the actual filter/AAC encode establish different facts.
The synthetic source retains its existing filter.
Resampling initializes even when input/output rates match. A lazy initialization
at the first positive correction can reanchor PTS instead of continuing gradual
compensation; threshold fixtures cover both signs around 1 ms and positive steps
below/above the 100 ms hard threshold using the actual production filter constant.

Declared silence and actual inactivity have format-correct silence heartbeats.
After emitted inactivity, resumed packets reanchor to trustworthy QPC even on
endpoints whose device frame counter pauses and resumes without a counter gap.
Padding up to an already queued resume does not arm another idle transition;
subsequent queued native packets retain their continuous clock despite QPC jitter.
Counter gaps/discontinuities establish a marked, trustworthy acquisition boundary.
Overlapping reset ranges, unmarked backwards counters, unexplained clock jumps
over 50 ms, initial timestamp errors or more than five seconds of timestamp
uncertainty fail playback capture for worker recovery. Reject reported
acquisition more than 50 ms into the future even on a reset. The counter
at read time supplies only this upper bound. An invalid microphone clock
interrupts that input and reports a warning while other capture continues.
For a short playback timestamp-error run,
counted frames predict continuity and the next trustworthy counter reconciles it;
ignoring the reported counter during that run is a conservative policy. Negative
initial frames are explicitly clipped at the session origin. Late packets cannot
overwrite emitted idle audio. These policies do not silently discard a reset's
payload or reset the video/save epoch.

`tests/audio-clock.ps1` also decodes the actual portable packet-delivery fixtures
in all five supported formats, requiring bit-exact native payload after jitter,
silent flags and timestamp-error recovery. Separate fixtures verify true gaps,
idle-to-audio, pre-epoch clipping and overlapping-reset rejection. Live validation
still needs ordinary named-pipe/FFmpeg backpressure, coded A/V markers, repeated
five-minute exports and current CS2 listening before promotion.

Real system audio uses QPC positions on one session epoch. A streaming Matroska
PCM pipe preserves those positions at microsecond resolution with a nominal
100 ms audio delivery cushion. Video uses a one-time UTC bridge into the same
epoch, then retains ddagrab's timestamp intervals. Separate bounded input queues
still share FFmpeg's scheduler; delayed audio can throttle video acquisition.
During a retry the WASAPI thread lends exclusive ownership of the audio
buffer to a temporary writer while it releases the lost client and while
it opens the selected endpoint. The one-second retry interval starts at
the failed attempt, so a slow Stop consumes part of that interval. This
also covers the first activation when the probe reported an absence or
the microphone controller is present. The writer
drains queued packets and advances silence to the usual 100 ms cushion.
It initially stops at the sample position just before `IAudioClient.Start`
so a short backlog can still be placed on the original clock. If Start
blocks for more than 300 ms, the writer keeps mixing with playback silence
300 ms behind acquisition. This leaves 200 ms of headroom in the microphone
queue. If 48 microphone packets accumulate, keep the normal 100 ms cushion
for the rest of that attempt. Short periods can fill all 64 slots before
the first sample is due. Leave the next packet with WASAPI until the mixer
frees a slot. Keep checking access and device state. If the unread interval
reaches the requested 100 ms client buffer, the packet limit still rejects
an overrun. The playback warning stays active. On the first drain only, validate
the whole backlog and skip the portion acquired during Start that the writer
has already covered. Preserve the exact undelivered tail, including part of
a packet. Older, unlocatable or subsequently late packets still fail capture.
The 600 ms blocked Start checks compare all microphone samples, silence,
playback return and timestamps in memory on a normal cold start, a return
between discovery and activation, and a later reconnection. Repeat the
cold start with 1 ms and 2 ms microphone packets. Repeat the 1 ms cadence
through a 96 kHz microphone return and a playback outage. Without a consumer
both cadences must still trip the 64-packet guard. Check disconnection and
access denial with all 64 slots occupied. The 600 ms blocked Stop
check also verifies progress and the warning before Stop returns, then
compares every sample through the next two reconnects.

An active microphone queue needs time to refill between playback writes.
Deliver long playback packets in slices of up to 10 ms, preserving each
sample and its acquisition time. If the microphone has yet to supply the
slice, allow up to 20 ms beyond its end on the delayed output clock.
Continue polling both devices. A stalled microphone cannot hold up the
writer beyond that deadline. Without a pending microphone queue, including
the synchronous calibration mixer, keep the full native packet.

An active playback client can have an empty queue just before a long
packet becomes available. The [default engine period](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getdeviceperiod)
describes scheduling. The recorder makes no assumption about the size
of the next packet. Reserve 20 ms more before inferring silence from
an empty queue, setting that deadline at 120 ms. Queued audio, a confirmed
gap and a disconnected endpoint keep the original schedule. CoreChecks
tests the first sample due after the margin expires. The loopback tests
also remove the device during service lookup and verify same-ID recovery.

The worker joins the writer before processing packets or retrying. Successful
retries log the retry begin, client start and start return QPC readings.
Generated tests cannot establish the Windows device or desktop timing.

The existing `fps`
filter supplies CFR pictures; a second output CFR conversion must not fabricate
frames before the first acquisition.

The first GOP is startup pre-roll while the two devices become available. It is
excluded from buffer readiness and export. Subsequent closed GOPs retain their
normal independent decoding and pruning/pinning rules. Export explicitly maps
the expected audio track so missing codec parameters cannot silently produce a
video-only successful save.

Live verification must identify the test binary and FFmpeg arguments, use an
isolated profile, and preserve installed settings and recordings. Compare coded
chirp/flash markers against source presentation logs on cold and warm starts,
then inspect a full five-minute replay: marker coverage, offset, drift, frame
repeats, all-track decoding, PTS/DTS, and segment boundaries. Container start/end
skew alone is not perceptual sync. Do not accept an absent audio track or loosen
source/pacing gates to make a trial pass. Physical DAC/scanout latency and an RTC
step during the initial bridge are outside this software-clock measurement.

References: [FFmpeg9.0.2 ddagrab source](https://github.com/FFmpeg/FFmpeg/blob/n9.0.2/libavfilter/vsrc_ddagrab.c),
[setpts expression semantics](https://ffmpeg.org/ffmpeg-filters.html#setpts_002c-asetpts),
[Matroska PCM mappings](https://www.matroska.org/technical/codec_specs.html), and
[Matroska element specification](https://www.matroska.org/technical/elements.html).


Save cutoffs with system audio enabled or disabled use the capture session's
existing QPC media epoch, sampled once when Save is handled before async work.
FFmpeg's `-copyts` progress reports can subtract a first-report origin; they
remain liveness/metrics only and must not be compared directly with manifest
times. Source stop freezes the first stop request; retained exports still clamp
to the same session's last completed segment. A trigger older than a replacement
epoch cannot save that replacement's footage. The direct video-only graph now
uses the same bridge/QPC cutoff; synthetic fixtures retain their modeled clock.
The first live segment is excluded while the capture source becomes available,
including audio-off sessions.

Portable checks cover nonzero origins, report-origin differences, fractional
selection/export bounds, UTC independence, concurrent repeated stop, stale
generation and full five-minute intervals including the preceding head GOP. Live endpoint checks must
retain actual selected TS/snapshot inputs and exact trigger/epoch/cutoff receipts;
source submission age remains a bounded proxy, not acquisition/scanout or a
physical hotkey latency qualification. No constant offset should be fitted.

Closed live segments now retain the session timestamps instead of resetting each
file to zero. Nested muxers disable automatic negative-timestamp shifting; TS
also uses `mpegts_copyts=1`. Exact export supplies explicit per-file inpoints,
excludes decoder preroll and restores the video frame clock before trimming.
Audio and video subtract the same requested origin. See [precision checks](replay-precision.md);
generated-source evidence does not replace native device/clock acceptance or
fresh storage calibration for this recipe.

The v3 exact fallback maps MPEG-TS audio carried one 33-bit timestamp epoch ahead
back to the first segment before concat selection. This preserves the AAC priming
offset at session start. The [closed worker checks](replay-ownership.md#closed-worker-checks)
exercise four early intervals and a later new-footage interval. After selection,
trim and timestamp subtraction share one integer 48 kHz start tick. The exclusive
end adds the rounded sample count of the selected interval, which can be
shorter than requested. Both calculations use nearest-even rounding.
Original timestamp gaps remain visible to the decoder. Policy v7 requires its
own calibration evidence.
