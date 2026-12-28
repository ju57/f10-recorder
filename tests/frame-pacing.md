# Controlled frame-pacing verification

Read the [launch-effects index](test-effects.md) before execution. This route
captures desktop pixels and system audio under the [recording policy](../docs/agents/issue-tracker.md#recording-permission).
Game overhead and exact frame lineage have separate protocols in
[game-benchmark.md](game-benchmark.md) and [frame-lineage.md](frame-lineage.md).

## Source and diagnostic variants

After checking desktop availability, run `./tests/frame-pacing.ps1 -Seconds 45 -FramesPerSecond 60 -RequireAcceptance`. The default source renders checksummed frame IDs on a GPU flip-model swap chain, uses the DXGI frame-latency wait handle, and records `Present` returns plus `GetFrameStatistics` acknowledgements against QPC. The primary display must sustain the requested source rate; on compatible refresh rates the fixture uses hardware presentation intervals. It temporarily requests that the display/system stay awake and balances that request and its timer-resolution request on exit. It uses an isolated profile and does not apply settings or change sign-in startup. Reports, source logs and clips stay under ignored `artifacts/pacing-*` directories. The default tests the production pipeline; `-Variant before-policy` reproduces the former acquisition ceiling equal to output FPS, and `-Variant legacy-input` additionally restores the old lavfi video-input path. The output-only variant retains four-times acquisition headroom but removes the graph FPS stage; output-clock-only retains the old acquisition ceiling with explicit output pacing. Diagnostic rate fields describe the configured production policy; captureArguments records the actual overridden command. Other variants are diagnostic experiments, not shipping policies. `-VideoCodec hevc_nvenc` or `av1_nvenc` exercises those encoders; `-NoAudio` isolates audio scheduling. `-SourceMode paced` retains the GDI/QPC fixture and `legacy` its uneven 16ms timer. `-SourceMode dxgi-static` stops presenting after one second to check that unchanged-desktop recording continues.

## Source qualification and capture gates

The controlled-source gate requires at least 98% of the requested source rate and source p95 intervals within 1.1 source frame periods. DXGI acknowledgement counts and QPC timing must also corroborate at least 98% of the requested presentation rate with at least 95% acknowledgement coverage. The earlier 1.5-period qualification admitted uneven GDI updates that could exceed the repeat limit under ideal CFR sampling at some clock phases; this source qualification was tightened. The capture thresholds remain unchanged: at least 95% distinct output frames per second, at most 5% repeated identities, motion-hold p95 within two output frame periods, valid monotonic identities/timestamps, the configured output rate, full decode, and audio/video timestamp boundary skew within 150ms. An unqualified source is inconclusive. Reports also model ideal resampling of logged source commits over 100 clock phases; that model does not identify exact visible GDI frame times. Without `-RequireAcceptance`, the runner succeeds when measurement completes even if acceptance fails. `-SourceFramesPerSecond 120 -FramesPerSecond 60` tests independent clocks. These are controlled-source results, not a real-game benchmark or perceptual A/V synchronization measurement.

## Fullscreen notice fixture

Use the Release MigrationTests and WorkerChecks binaries together, without the
capture launcher. Run `F10Recorder.MigrationTests.exe --notice-fixture --plan`
for effects and `--notice-fixture --check` for offline mode and timing checks.
Neither opens a window. The separate attended command takes a fresh output path,
one mode from the table below, a target of 30–240 FPS and
`notice`, `presenter`, `overlay` or the windowed-only `loss` action. For example, after approval and
[storage preflight](artifact-lifecycle.md), run one case under a 25-second
process-tree deadline.

```powershell
F10Recorder.MigrationTests.exe --notice-fixture artifacts/notice-borderless-01 borderless 200 notice
```

| Mode | Window | Allow tearing at creation | Request tearing on Present | Request DXGI fullscreen |
| --- | --- | --- | --- | --- |
| `windowed` | Framed | Yes | Yes | No |
| `borderless` | Monitor-sized | Yes | Yes | No |
| `borderless-chain` | Monitor-sized | Yes | No | No |
| `borderless-zero` | Monitor-sized | No | No | No |
| `fullscreen` | Monitor-sized | No | No | Yes |

The `presenter` action starts a separate unprivileged MigrationTests process
after three seconds of stable focus. Inherited pipes carry a fixed handshake
and one simulated target loss. No click is needed. The child checks passive
styles, capture affinity, warning expiry and recovery. The child requests
capture exclusion (`0x11`), which can interrupt NVIDIA Instant Replay
even without recording. The controller checks
foreground ownership again before sending the loss and allows two seconds
from launch to acknowledgement. Keep the 25-second tree deadline. The log
cannot establish physical readability, input delivery or exclusion from
recorded media. Check these independently before considering product use.

All modes use sync interval zero. Compare adjacent monitor-sized rows to isolate
one choice at a time. Start with `borderless-zero` when the two endpoints already
have opposite visibility results. If the card remains visible, compare directly
with `fullscreen`, which also performs the required buffer resize on transition.
If it disappears, `borderless-chain` separates creation flags from per-frame flags.
Neither the source's requested flags nor successful submission prove visibility.

The child foregrounds a moving D3D11 stripe and binary frame counter on the primary
screen. The fullscreen case requests DXGI fullscreen, checks the reported state
and returns to windowed before releasing the swap chain. A display transition
may flicker or fail. Escape in the source aborts. Avoid switching apps. Keep the
display at its existing resolution. Check restoration before starting another run.

* **Notice.** Watch the top right after three seconds. The real four-second startup
  card uses simulated state. No recorder runs. A click on the harmless source
  through the card can be compared with the logged screen bounds and timestamps.
* **Loss.** Use `windowed 60 loss` in place of
  `borderless 200 notice`. Click the setup prompt within eight seconds to give
  the source focus. For matched comparisons, use the same FPS and action
  in each separately approved mode. Setup precedes the DXGI fullscreen
  request. Record presentation evidence separately before classifying a
  fullscreen run as optimized or exclusive. This initial click is separate from the measured click.
  A controlled worker-client update simulates a
  minimized target after three seconds. Read the three digits and left-click
  once near the middle of the warning while it covers the moving test source.
  Skip the click if the source is missing or the card is unclear. Report the
  digits and any interruption before opening any private trial files. The source logs
  only clicks it receives. The check requires a single left click inside both
  rectangles, after the first 250 ms and by the last stable sample before
  fade. The four-second card must expire while its problem remains, then
  simulated recovery clears it. Preserve the private report and logs even
  on failure. Failed observations and rejected clicks retain the available
  challenge and sampling interval. A zero challenge means none was issued. Require `clickVerified` and a successful exit
  for click evidence. A missing or mismatched observer report is inconclusive.
  The interval starts at simulated status delivery and ends at source mouse
  dispatch. It includes reading and reaction time. It cannot establish the
  two-second real capture-loss deadline, recording exclusion or game behavior.
  The loss runner reserves a fresh directory with `attempt.json` before UI
  startup. It binds a trial ID to the Desktop, runner and WorkerChecks module
  version IDs and requested mode/FPS. Keep the approved build manifest too.
  After shutdown inspect `result.json` for the first failure, source PID,
  exit code (null if unknown), cleanup error, missing or empty files and any
  fallback witness. A warning expiry or recovery assertion is a product
  failure. Uncertain focus, click or readiness timeout is inconclusive.
  Invalid mode/FPS consumes the directory without launching. Early source
  exit or incomplete evidence blocks verification. Only `mechanics-verified`
  with exit zero and complete files qualifies for independent visual review.

  Keep partial output under the [artifact lifecycle](artifact-lifecycle.md).
  Follow [evidence closure](experiment-contract.md#evidence-closure) for a
  planned experiment after producers stop. Never retry in that directory.
  A failed result write attempts `reporting-failure.json` and stderr.
  An unwritable root, hard kill or power loss can leave no report or only
  partial logs. Treat absent or unreadable results as unverified, confirm
  shutdown separately and preserve the directory.

  From the checkout, `--notice-fixture --check` writes synthetic cases to
  `artifacts/notice-offline/<id>`. It exercises the real witness and result
  writer with simulated source and cleanup events, including overlapping
  failures. It opens no windows and proves no live process or display behavior.
* **Overlay.** Press O in the source within eight seconds. Click the overlay's
  close button or press Escape within five seconds. Check that controls receive
  input and the source regains focus. Recorder commands are disconnected, the
  editor can read startup status and no startup settings are changed.

Retain `notice.log` and the source folder with its identity, event, frame and DXGI
logs. A missing foreground source, minimization, unexpected fullscreen state,
presentation gap over 250 ms between submissions returning, or failed cleanup
invalidates a comparison. The gap guard detects stalls only. Exit zero does not
prove visible output, input delivery, capture exclusion or game compatibility.
For classification, use a separately approved PresentMon trace of the **source
PID** in `source/ready.json`, aligned by QPC. The requested state alone does not
identify the [presentation mode](../GLOSSARY.md). Record the player's report
and compare both the visible and failing cases before using this as a reproducer.
