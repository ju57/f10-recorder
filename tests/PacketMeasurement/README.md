# Playback packet allocation on main d1f643f

**Keep the owned arrays for now.** For 10 ms stereo float packets the array accounts for
386,400 B/s of the input timeline in both layouts (71% of 545,664 B/s mixed or
545,699 B/s separate). The cost is measurable
even during flagged silence. The accelerated run cannot establish a live pause or missed
deadline that warrants changing ownership. Revisit with worker allocation stacks and GC
pause correlation if playback falls behind. The [earlier run](https://github.com/ju57/f10-recorder/blob/43279d93ac57b54cccae97ff779a68f579236303/tests/PacketMeasurement/README.md)
on 280794d covered mixed playback only. Treat its timings as historical. The table
below uses the implementation merged in [PR 158](https://github.com/ju57/f10-recorder/pull/158).

## Reproduce

Use the [fixture](Program.cs) from this report with product sources at
[d1f643f37cbaf1b7c0674ca952f1ce59b2a2e229](https://github.com/ju57/f10-recorder/commit/d1f643f37cbaf1b7c0674ca952f1ce59b2a2e229).
If testing later, copy this fixture directory alone into a clean checkout of that revision.
Run from the root in a fresh PowerShell session with SDK 10.0.401 on PATH.
Use a quiet build window and a fresh output directory.

```powershell
New-Item -ItemType Directory artifacts/i120
$env:DOTNET_TieredCompilation=0
dotnet build tests/PacketMeasurement -c Release --disable-build-servers -p:UseSharedCompilation=false
dotnet tests/PacketMeasurement/bin/Release/net10.0/PacketMeasurement.dll > artifacts/i120/results.csv
```

Windows x64, .NET 10.0.12 workstation GC. Measured DLL SHA-256
`E1C7602E140F1A293416675069EC58AB52CF05BBE786B5ACC5AE1649868BECE1`.
The [project](PacketMeasurement.csproj) compiles Core's three linked sources directly.
It models [CaptureEndpoint](../../src/LoopbackAudio.cs) with an exact new array and managed
copy, skipping the copy for silent packets. The control supplies immutable fixture data
directly from 128 prebuilt blocks. This isolates allocation and copying together.
Neither path opens a device. Both call the real Add and Advance with exact sample
timestamps and a final drain. Mixed uses playback alone. Separate injects a synthetic
second track, filling it with -0.25f when the start frame divided by 240 (integer)
modulo seven is below three and leaving it untouched otherwise. The reference uses
fresh zeroed storage so stale samples in reused scratch would fail the comparison.
The layout timings include different callback workloads. Before timing, each path checks 300 packets
byte-for-byte against direct [transport](../../src/TimestampedAudio.cs) writes at expected
positions with explicit gap silence. This checks queue delivery, not the mux format itself.

## Measurements

48 kHz stereo f32le, 300 seconds of packets per sample. Short, normal and long use
240/480/960 frames (1,920/3,840/7,680 bytes), bracketing the buffer's 10 ms silence
block. Other rows use 480 frames. Advance trails the end by 100 ms as in playback,
or 500 ms for delay. Silent flags every packet. Gap inserts 480 missing frames before
each subsequent hundred-packet group (299 discontinuities, 302.99 seconds total).
These are synthetic sizes and delays, with no sleeping or blocked pipe.

Each cell gives **copy / control**. Time is elapsed ms per entire sample, median
[min–max]. Rates divide bytes by returned frames / 48,000, rounded to B/s.
GC counts are per sample. Gen 2 was always zero.

| Case | Allocated B | B/s | Gen 0 | Gen 1 | Processing ms |
|---|---:|---:|---:|---:|---|
| Mixed short | 212179392 / 95539392 | 707265 / 318465 | 12 / 5 | 0 / 0 | 15.50 [13.64–19.96] / 9.97 [9.21–10.57] |
| Mixed normal | 163699112 / 47779112 | 545664 / 159264 | 9 / 2 | 0 / 0 | 8.39 [7.68–10.85] / 4.61 [4.24–4.92] |
| Mixed long | 139458960 / 23898960 | 464863 / 79663 | 8 / 1 | 0 / 0 | 6.04 [5.66–6.62] / 2.45 [2.30–2.63] |
| Mixed silent | 163699112 / 47779112 | 545664 / 159264 | 9 / 2 | 0 / 0 | 7.44 [6.38–12.44] / 4.99 [4.65–6.00] |
| Mixed gap | 164163160 / 48243160 | 541810 / 159224 | 9 / 2 | 0 / 0 | 10.63 [9.35–12.09] / 5.32 [4.99–5.88] |
| Mixed delay | 163699928 / 47779928 | 545666 / 159266 | 9 / 2 | 0–4 / 0 | 9.07 [8.22–9.79] / 4.86 [4.72–5.33] |
| Separate short | 212188032 / 95548032 | 707293 / 318493 | 12 / 5 | 0–1 / 0 | 17.20 [15.90–18.50] / 11.88 [11.15–16.57] |
| Separate normal | 163709672 / 47789672 | 545699 / 159299 | 9 / 2 | 0 / 0 | 10.24 [9.49–11.49] / 5.72 [5.57–6.92] |
| Separate long | 139473360 / 23913360 | 464911 / 79711 | 8 / 1 | 0 / 0 | 8.19 [7.86–9.32] / 3.34 [3.20–3.45] |
| Separate silent | 163709672 / 47789672 | 545699 / 159299 | 9 / 2 | 0 / 0 | 9.12 [8.24–16.23] / 6.39 [6.20–10.45] |
| Separate gap | 164173720 / 48253720 | 541845 / 159258 | 9 / 2 | 0 / 0 | 11.91 [10.18–13.07] / 6.23 [6.11–6.60] |
| Separate delay | 163710488 / 47790488 | 545702 / 159302 | 9 / 2 | 0–4 / 0 | 10.86 [9.86–11.27] / 6.02 [5.76–6.31] |

After 5,000 warm-up packets per path, eight pairs alternate order. A blocking full
collection precedes each sample outside the counters. Current-thread allocated bytes
include construction, packet objects, queue growth and Matroska headers through
Stream.Null. Counts use process-wide GC.CollectionCount and time uses Stopwatch.
Bytes repeated exactly across rounds. Copy minus control equals payload plus 24 B
per packet. Delay increases queue residency and sometimes Gen 1 collections.
With 10 ms packets, up to 50 arrays await Advance just before delivery versus 10
normally (192,000 versus 38,400 payload bytes by schedule).

No other dotnet, MSBuild, csc or VBCSCompiler process appeared in roughly 100 ms
polls during measurement. Short bursts, unrelated load and scheduling remain possible.
Ranges describe this run only. Separate silent timing overlaps the control. No native Marshal.Copy,
real clock jitter, microphone acquisition, pipe backpressure, FFmpeg or video contention was measured.
This establishes no live GC rate, A/V sync, save latency, resource or release result.

## Ownership and failure paths

1. WASAPI lends data until ReleaseBuffer in finally. PlaybackPackets forwards the fresh
   managed array to [AudioPacketBuffer](../../src/AudioPacketBuffer.cs). Add validates,
   maps time, fills unsigned silence and queues the same reference. Signed and float
   silence depend on zero initialization. The 1,001st packet throws **after** enqueue.
2. Advance dequeues and may discard pre-epoch data, trim or fail on late data.
   [MicrophoneTrack.Mix](../../projects/F10Recorder.Windows/MicrophoneTrack.cs) may edit
   the playback span inline for mixed output. For separate tracks WritePacket leaves
   playback intact and directs the callback to microphone scratch, grown or cleared
   for the valid length each time. Gap padding has its own reusable storage.
   WriteAcquired writes a
   header then synchronously passes the payload slice to the [pipe](../../src/AudioPipe.cs)
   supplied by [ReplayEngine](../../src/ReplayEngine.cs). That write is the last reader
   of the playback array. Separate output then writes the second block header and
   microphone slice at the same timestamp. Scratch remains owned by the buffer and
   must survive that second payload write. FFmpeg reads pipe bytes. A blocked write
   can outlive a stop request.
3. ReopenDelivery takes exclusive delivery during retry and joins before handback.
   The queue survives endpoint loss. Dispose signals stop, closes the destination and
   waits up to 1,500 ms for the worker. Timeout cannot establish completion. Dequeued
   arrays become collectible after their last use, including on exceptions. Undrained
   arrays remain reachable until the buffer and its owners are released.

Before considering pooling, require poisoned oversized buffers with exact valid lengths,
signed/float zero and u8 midpoint checks, byte and timestamp equivalence across both layouts including mixing,
gaps and trims, and tracked exactly-once returns across rejected input, overflow, write
failure, retry, cancellation and shutdown. Stall the last reader past the join timeout
and fail on early recycle, double return or outstanding leases after actual producer exit.
