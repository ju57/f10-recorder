# Playback packet allocation on main 280794d

**Keep the owned arrays for now.** For 10 ms stereo float packets the array accounts for
386,400 of 545,663 managed bytes per second of input timeline (71%). The cost is measurable
even during flagged silence. The accelerated run cannot establish a live pause or missed
deadline that warrants changing ownership. Revisit with worker allocation stacks and GC
pause correlation if playback falls behind. Remeasure after the audio layout changes in
[PR 158](https://github.com/ju57/f10-recorder/pull/158).

## Reproduce

Use the [fixture](Program.cs) from this report with product sources at
[280794d04cd8bfb49e186a3cce358d3925afd60a](https://github.com/ju57/f10-recorder/commit/280794d04cd8bfb49e186a3cce358d3925afd60a).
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
`271CF19ED589F6B2C52979BCCA42D048361746F09E37FF59C1F1B5C3445582EE`.
The [project](PacketMeasurement.csproj) compiles Core's three linked sources directly.
It models [CaptureEndpoint](../../src/LoopbackAudio.cs) with an exact new array and managed
copy, skipping the copy for silent packets. The control supplies immutable fixture data
directly from 128 prebuilt blocks. This isolates allocation and copying together.
Neither path opens a device. Both call the real Add and Advance with exact sample
timestamps, no mixer and a final drain. Before timing, each path checks 300 packets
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
| Short | 212179136 / 95539136 | 707264 / 318464 | 12 / 5 | 0 / 0 | 21.89 [19.97–26.04] / 14.83 [12.38–18.16] |
| Normal | 163698856 / 47778856 | 545663 / 159263 | 9 / 2 | 0 / 0 | 13.12 [11.59–15.05] / 7.56 [6.55–8.39] |
| Long | 139458704 / 23898704 | 464862 / 79662 | 8 / 1 | 0 / 0 | 9.72 [8.51–14.54] / 4.21 [3.87–4.36] |
| Silent | 163698856 / 47778856 | 545663 / 159263 | 9 / 2 | 0 / 0 | 15.32 [8.33–19.81] / 9.06 [7.50–10.09] |
| Gap | 164162904 / 48242904 | 541810 / 159223 | 9 / 2 | 0 / 0 | 12.81 [9.90–15.53] / 8.03 [5.55–8.71] |
| Delay | 163699672 / 47779672 | 545666 / 159266 | 9 / 2 | 0–4 / 0 | 13.54 [12.23–16.53] / 8.36 [7.76–9.33] |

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
Ranges describe this run only. Silent timing overlaps the control. No native Marshal.Copy,
real clock jitter, microphone, pipe backpressure, FFmpeg or video contention was measured.
This establishes no live GC rate, A/V sync, save latency, resource or release result.

## Ownership and failure paths

1. WASAPI lends data until ReleaseBuffer in finally. PlaybackPackets forwards the fresh
   managed array to [AudioPacketBuffer](../../src/AudioPacketBuffer.cs). Add validates,
   maps time, fills unsigned silence and queues the same reference. Signed and float
   silence depend on zero initialization. The 1,001st packet throws **after** enqueue.
2. Advance dequeues and may discard pre-epoch data, trim or fail on late data.
   [MicrophoneTrack.Mix](../../projects/F10Recorder.Windows/MicrophoneTrack.cs) may edit
   the span inline. Gap padding has separate reusable storage. WriteAcquired writes a
   header then synchronously passes the payload slice to the [pipe](../../src/AudioPipe.cs)
   supplied by [ReplayEngine](../../src/ReplayEngine.cs). That write is the last reader
   of this array. FFmpeg reads pipe bytes. A blocked write can outlive a stop request.
3. ReopenDelivery takes exclusive delivery during retry and joins before handback.
   The queue survives endpoint loss. Dispose signals stop, closes the destination and
   waits up to 1,500 ms for the worker. Timeout cannot establish completion. Dequeued
   arrays become collectible after their last use, including on exceptions. Undrained
   arrays remain reachable until the buffer and its owners are released.

Before considering pooling, require poisoned oversized buffers with exact valid lengths,
signed/float zero and u8 midpoint checks, byte and timestamp equivalence including mixing,
gaps and trims, and tracked exactly-once returns across rejected input, overflow, write
failure, retry, cancellation and shutdown. Stall the last reader past the join timeout
and fail on early recycle, double return or outstanding leases after actual producer exit.
