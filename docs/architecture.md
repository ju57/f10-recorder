# Application architecture and prototype behavior

This page describes the maintained application and the working-tree replay candidate.
It separates implemented mechanisms from their remaining qualification limits.
Accepted beta behavior is specified in [the beta specification](beta-spec.md);
current task scope and completion belong to the linked GitHub issue. See the
[documentation responsibilities](../README.md#documentation) before reconciling differences.

## Application stack

F10 uses **C# on .NET 10 LTS with Avalonia UI**, retaining native capture/audio integrations and FFmpeg/NVENC. [Avalonia's rendering architecture](https://docs.avaloniaui.net/docs/fundamentals/architecture) supports a custom interface without embedding a browser. [.NET 10's support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) makes it a suitable maintained runtime target. [global.json](../global.json) pins the SDK; the project files and NuGet lockfiles pin application dependencies. Dependency auditing remains enabled.

| UI choice | Benefit for F10 Recorder | Cost or limitation |
| --- | --- | --- |
| C# + Avalonia | Keeps one application language, allows custom styling, and supports Windows/Linux UI | Requires platform-specific capture and overlay work |
| Electron + native recorder | Strong HTML/CSS ecosystem and flexible visual design | Bundles Chromium and Node, adds a JavaScript/native control boundary, and needs ongoing browser-runtime maintenance |
| Tauri + native recorder | HTML/CSS UI using the operating system's webview | Introduces Rust plus a web UI alongside the existing C# recorder; webview behavior varies by platform |

See the official [Electron process model](https://www.electronjs.org/docs/latest/tutorial/process-model) and [Tauri architecture](https://v2.tauri.app/concept/architecture/). Resource use must be measured on the finished app; this comparison is about architecture, not benchmark results. The [approved F10 visual guide](brand-guidelines.md) uses NVIDIA App-inspired neutral dark surfaces and green emphasis with Discord-inspired rounded controls and solid icons. It is a review-board direction; production UI migration, keyboard access and readable recording state remain separate work.

The application separates three SDK projects: `F10Recorder.Core` contains configuration, replay selection and notification rules; `F10Recorder.Windows` contains native capture/audio, encoder probing, screenshots, application identity, global shortcuts and Windows session/display/power handling; `F10Recorder.Desktop` contains the Avalonia interface. The migrated app has no WinForms or System.Drawing dependency. Native Win32 message dispatch replaces the old helper window, and icons are embedded assets. Frames stay in the capture/encoder pipeline rather than passing through UI controls.

See [ADR 0004](adr/0004-maintain-only-the-modern-application.md) for the maintained-product boundary and treatment of legacy code and verification fixtures.

## Worker and profile ownership

The Windows recorder now runs in an independent per-user worker process. It owns buffering, replay saves, shortcuts and display/session recovery; the Avalonia process connects for settings, status and notifications. If the UI crashes, buffering continues and reopening the app reconnects to the existing buffer. **Quit** explicitly stops both processes; an active settings change, replay save or screenshot must finish before Quit is accepted. Closing Settings only hides the window. The worker uses the same installed executable in an internal worker mode, so installation requires no additional service or elevated privileges. Moving the rest of retention/save/recovery into the shared engine and implementing Linux adapters remain outstanding.

The local control channel is a versioned named pipe restricted to the current Windows user, with separate identities for each session and configured data directory. Messages and concurrent connections are bounded; there is no network listener. Pause state persists across worker restarts. The worker tracks the attached UI process so application-name folders retain the external application's identity, and screenshot capture waits for the UI to acknowledge hiding its overlay.

Window recording and screenshots share one worker-owned lifetime marker. Settings marks candidates when the user refreshes the list. Apply validates the selected marker and establishes an independent worker marker before Settings can release its copy. A saved executable and class cannot authorize another window after destruction or worker restart. Windows can deny access to elevated applications. An unavailable source never falls back to the desktop. See [window capture](../tests/window-capture.md) for storage prerequisites and verification limits.

The recorder uses protocol version 7, including configurable replay-cache locations, authenticated engine capability responses and profile compatibility/activation results. Quit older recorder processes before opening this build; mixed versions are rejected so an older editor cannot reset a cache location it does not understand, or a new UI delegate to a worker without the current settings contract.

### Security boundaries

Apply the [account boundary](adr/0001-windows-account-security-boundary.md),
[managed engine](adr/0002-managed-recording-engine.md) and
[profile ownership](adr/0003-protected-profile-ownership.md) decisions.
Only the launched encoder may receive audio. A failed recipient or window
identity check must fail the affected operation. Preserve UI exclusion while
the active settings are uncertain. A window screenshot checks a private
lifetime marker as well as tracking generation because Windows can reuse a
handle. The marker detects replacement within the trusted-owner boundary.

The [original security review](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/security-remediation.md)
did not exercise a different account. Use the [security checks](../tests/security.md)
and final candidate review before claiming cross-account coverage.

## Storage controls and admission

Storage provides separate inset folder pickers for recordings, screenshots and replay cache, plus an editable decimal-GB cache budget and Reset edits. New profiles keep Videos/F10 Recorder, Pictures/F10 Recorder and a 10 GB budget; valid existing choices are retained. Apply preserves unrelated preferences and pause, and rejects invalid budgets without discarding the draft. Cache-folder changes use a separate per-profile child in the selected folder, leave existing media/cache in place and keep retained old cache charged to the budget. See [Storage controls and integration checks](../tests/storage-controls.md). [Replay output admission](../tests/replay-output-demand.md) now connects a protected reference-model catalog, explicit unmeasured status and shared finite replay commitments to ordinary workers. Ordinary capture now has a durable storage stop and explicit Resume checks, including shared qualified growth claims. No qualified empirical model is shipped: unmeasured acquisition and production output admission reject before unsafe work. The reference unfinished-tail envelope and export supervision are documented in [storage admission and producer commitments](storage-admission.md); other profiles, queued/manual/recovery writers and the native failure matrix remain unqualified.

A session-independent file lock in account-protected storage permits only one worker to open a given user's recording profile, so a second Windows session cannot clear an active replay cache. Profile identity includes its filesystem identity, so path aliases share ownership. Concurrent sessions must use separate `--data-dir` profiles. Focused checks exercise rejection before cache cleanup and reuse after ownership is released; genuine cross-account execution remains a separate acceptance check.

## Cross-platform direction

The initial hardware scope is **NVIDIA on Windows and Linux**. GPU probing must determine which NVENC codecs actually work; installing FFmpeg with an encoder listed does not prove hardware support. AMD and Intel support is outside the initial release scope.

| Platform | Current state | Backend/integration scope |
| --- | --- | --- |
| Windows + NVIDIA | Working prototype with limited acceptance coverage | Desktop Duplication, WASAPI loopback, native shortcuts, startup and composited overlay |
| Linux X11 + NVIDIA | Not implemented | Validated native capture/audio backend, shortcuts, startup and window identity |
| Linux Wayland + NVIDIA | Not implemented | ScreenCast portal/PipeWire capture, desktop-supported shortcuts, session restoration and overlay behavior |

[Avalonia currently defaults to X11/XWayland on Linux](https://docs.avaloniaui.net/docs/platform-specific-guides/linux); that UI support does not supply a recording backend. Wayland capture needs the [ScreenCast portal](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.ScreenCast.html), and shortcuts need supported desktop integration such as the [GlobalShortcuts portal](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.GlobalShortcuts.html). Permission persistence, application identification, global hotkeys, and overlay placement depend on the compositor. Automatic capture without a prompt and NVIDIA-style overlays in every fullscreen game cannot yet be promised. Application-name folders need a documented fallback wherever the desktop does not expose the foreground application.

## Capture and replay pipeline

Windows Desktop Duplication captures the monitor. FFmpeg encodes with NVIDIA NVENC into independently decodable one-second segments. H.264 and HEVC use MPEG-TS and AV1 uses Matroska. Precise MP4 export preserves the physical picture boundaries and the shared audio/video acquisition clock. A supervisor checks progress and completed segments.

The Audio page selects playback and microphone by Windows endpoint ID. Its playback meter previews the draft selection. Each recording client keeps its applied ID across Windows default changes. While a selected input is missing, its contribution is silent and the desktop warns about the affected input. The other input and video keep running. A returning microphone retains its enabled, muted or disabled state. Permission denial revokes capture until the user explicitly enables the microphone after Windows restores access.

The supervised recorder keeps a 48 kHz stereo float transport and the original session clock. It opens the selected render mix directly when it matches. Otherwise it requests shared-mode conversion from WASAPI, as for the 48 kHz mono microphone. An unsupported conversion leaves that input silent while the recorder retries. Each client anchors its own device counter to acquisition time. The [recovery checks](../tests/audio-clock.md#same-device-recovery-and-content-alignment) cover changed rates, counter resets and both track layouts.

[Storage admission](../tests/audio-clock.md#playback-device-selection) still checks the exact endpoint and mix observed at launch. A converted cold start cannot borrow a receipt for a different native mix. A client reopened inside an admitted session retains the launch scope. Recovery preserves mute and requires a usable packet before reporting an enabled microphone as active. A denial keeps its explanation through inventory refreshes until the user enables the input or changes selection.

With an active microphone queue the mixer delivers up to 10 ms of playback at a time. This lets a short-period microphone refill the queue between writes. When the input has yet to supply the next slice, the writer allows 20 ms beyond its end on the delayed clock and then substitutes silence. Neither the device period nor a missing input changes the acquisition timestamps.

### Acquisition clock and cadence

System-audio capture uses one acquisition clock for WASAPI and Desktop Duplication. A streaming Matroska PCM input preserves audio acquisition timestamps with a nominal 100 ms delivery cushion. On a live playback client, allow up to 20 ms more before inferring silence from an empty queue. A confirmed gap or a disconnected endpoint needs no extra wait. On the queue-enabled engine, the corrected 1080p60 reference surface paces pictures against the session’s QPC epoch and passes its 60 Hz timestamps directly to the output. Sources without those timestamps use a one-time UTC bridge into the same session epoch. The separate bounded input queues still share FFmpeg's scheduler, so delayed audio can throttle video acquisition. The path without system audio retains a direct filter-graph source and uses the same QPC save epoch and one-time video bridge. Output passthrough avoids a second CFR conversion. See [the acquisition-clock checks](../tests/audio-clock.md) for startup, sample and timestamp verification.

On the ordinary polling path the acquisition ceiling is four times output FPS (240 Hz at 60 FPS). [FFmpeg documents ddagrab as a maximum polling rate with no background buffering](https://ffmpeg.org/ffmpeg-filters.html#ddagrab), so that ceiling does not promise fresh pictures. That polling path sends GPU frames through an FPS filter with nearest-frame rounding. `ConfiguredCaptureRateLimit` and `ConfiguredOutputFramesPerSecond` describe the configured policy; decoded picture identities establish actual cadence. UI integration and controlled fixtures do not establish real-game performance, audible audio quality, perceptual A/V alignment or installation readiness.

### Replay export and publication

Saving waits for the current segment to finish and protects the selected completed inputs with local hard links (copy fallback) while recording continues. Eligible H.264 60 FPS MPEG-TS footage uses protected packet indexing: a partial head is re-encoded when needed, complete interior pictures and independent tail prefixes are copied, and AAC packets retain genuine source preroll with sample-clock priming and tail edits. Valid unsupported layouts, codecs and frame rates use the full-interval decode/re-encode exporter and its explicit concat inpoints/durations. Recognized input corruption fails the save. Both paths retain exact physical cuts rather than losing a head GOP. Full replay remains the default and repeated saves overlap. Warm-up requires at least one second and reports saved/requested duration and unavailable earlier history.

An accepted request is separate from Saved. The candidate hybrid path checks the complete closed MP4's container, enabled samples, configuration, clocks, boundaries and coded bytes against an immutable proof established from protected inputs before muxing. It keeps the checked file immutable through storage release and publishes that file identity. A missing or mismatched hybrid proof fails. This normal check does not decode every picture or audio frame: corruption already present when input evidence is established can escape it. Full decoding remains mandatory for qualification and diagnostics, and the legacy exporter retains its full software decoder before publication. This deliberately changes the earlier full-decode-before-every-Saved promise.

The candidate selects bounded cancellable batch indexing and direct packet writing, with exact re-encoding as its compatibility fallback. The accepted twenty-save implementation cohort on `69b5f50` reached observable Saved in 2.670 seconds median and 3.024 seconds p95. [Issue #53](https://github.com/ju57/f10-recorder/issues/53) owns integrated product latency and the ordinary one- and thirty-minute sessions. Validation cost is reported separately from total save cost. Ordinary storage admission requires evidence applicable to the consuming binaries and scratch recipe. The [five-minute exception](storage-admission.md#private-five-minute-receipt) retains the measured limits only for the reviewed private consumer and its C: profile. See [exact replay checks](../tests/replay-precision.md) and [latency investigation and qualification boundaries](../tests/replay-latency.md). Wait for the final save result before quitting.

### Disk cache and diagnostics

The rolling buffer uses disk, not RAM. At 20 Mbps, five minutes is about 760 MB plus approximately ten seconds of retention headroom. A bounded segment manifest, time pruning, a byte limit, per-session cache directories, and Windows process jobs control temporary storage and encoder lifetime. Clips are never automatically deleted. No recording or telemetry is uploaded.

Configuration and rotating diagnostic logs live in `%LOCALAPPDATA%\F10Recorder`. Settings changes rebuild the buffer. Only one interactive instance runs for your Windows user. If another app owns F10, choose a different hotkey; the tool reports the conflict. Windows startup is at **user sign-in**, when the desktop becomes available.

### Cleanup after a failure

A capacity poll owns the stop decision until fenced. Draining an obsolete
query during shutdown can release growth only after producer absence,
supervisor and query closure, and completion of outstanding seals.
If staged export Join and abort both fail, preserve the original failure
and retain the uncertain operation through cleanup. This protects borrowed
inputs without proving the operation can be reclaimed.

See the [capacity controls](../projects/F10Recorder.WorkerChecks/ReplayCapacityMonitoringChecks.cs),
[staged process](../projects/F10Recorder.Windows/ReplayStagedProcess.cs)
and [original exception audit](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/exception-handler-audit.md).

## Fullscreen notification host

For selected-window loss, F10 uses the [ordinary Avalonia card](../projects/F10Recorder.Desktop/StorageNoticeStack.cs) and can ask a separate [Windows notification host](../projects/F10Recorder.NoticeHost/host.cpp) to show a fixed warning. This is the chosen UIAccess design for #19. The default build has no host digest and cannot activate this path.

### Decision and limits

A signed lab comparison on one machine produced a readable fullscreen card with click-through when the ordinary control failed. The new host uses a smaller DirectComposition surface and different text. That comparison does not qualify this binary. [Microsoft advises against UIAccess](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-securityoverview) for non-assistive applications and for window priority alone. F10 is a recorder. The owner selected this direction knowing that risk. Signing eligibility, security review, deployment and actual compatibility remain release questions.

Only the native host requests UIAccess. Desktop, the worker and the interactive overlay retain their ordinary privileges. This keeps the [modern application](adr/0004-maintain-only-the-modern-application.md) and its worker independent of the short-lived Windows renderer. There is no game hook, service, external overlay runtime or recorder connection in the host.

### Security boundary

- [Desktop](../projects/F10Recorder.Desktop/FullscreenNotice.cs) checks for an exact monitor-sized foreground window. This is a routing hint and can include borderless windows. It does not identify DXGI presentation mode. Without a matching display name, the host stays off. The normal card and its dismissible action remain available on failure. Both cards may appear when Windows composes both surfaces.
- One active launch and one replaceable request per Desktop. Desktop pins the installed image bytes, checks [Windows signature trust](../projects/F10Recorder.Windows/NoticeHostTrust.cs) with UI disabled and cache-only retrieval, and passes only the literal selector --loss-v2 followed by eight lower-case hexadecimal digits each for the foreground window and the selected display number, then 32 GUID digits for a stop event. Only canonical Windows display names with a positive decimal suffix can supply that number. Desktop rechecks both identities after signature verification. The host independently verifies both before drawing and while visible. It never uses the argument as a window to manipulate.
- The cancellation event is local to this session and restricted to the current account. The host verifies the owner and opens it for synchronization and security inspection only. Under the [account trust model](adr/0001-windows-account-security-boundary.md), another process running as the same user could also ask for this fixed card. The event does not authenticate F10 or carry text, paths, commands or pixels.
- The host requires its expected UIAccess bit, a non-elevated token and medium to below-high integrity. It refuses to show without passive styles and capture exclusion. It exits on focus or bounds changes, cancellation or expiry. Its eight-second watchdog bounds the presentation thread, excluding image loading and shell startup. A hung shell launch leaves the UI responsive and holds the single launch slot.
- Desktop cancels on hide, replacement or disposal. During screenshot preparation the new client delays acknowledgement for host exit. The worker matches an operation ID to each negotiated request. Older workers leave the host disabled. An unconfirmed host exit suppresses further launches and screenshot acknowledgements for this Desktop session. The worker retains its existing three-second timeout. When preparation times out it keeps the reader closed and asks the user to reopen F10 and try again.
- The passive copy uses the same [type scale](brand-guidelines.md), 360 × 112 logical pixels and 105-pixel top inset as the ordinary card. It stays centered when possible and shifts left on narrower displays to keep the ordinary right-hand column usable. If both cannot fit, only the ordinary presenter runs. Desktop suppresses or cancels the passive copy whenever the ordinary stack wraps into another column. Check scaling, typography, simultaneous cards, capture exclusion and user-visible duration on the packaged candidate. Do not treat window creation or a recorded frame as proof of physical visibility.

### Build and packaging

Run [build.ps1](../projects/F10Recorder.NoticeHost/build.ps1) with `-Zig <path to Zig 0.15.2> -Plan` to preview. Omit `-Plan` for the x64 build and offline checks. The script creates unsigned host-false.exe and host-true.exe in a fresh directory under ignored `artifacts/notice-host/`. It prints the directory before compilation so failed outputs can be matched to the run. It verifies the manifest settings and runs separate offline checks with UIAccess off. These check the request, token policy and fixed warning surface in memory, including the neutral rounded background, caution stripe and opaque text. The host uses Segoe UI without loading an external font. It accepts no input. Dismissal stays on the ordinary card. Run MigrationTests `--notice-fixture --check` for the managed protocol and fallback checks.

For a separately authorized package, build the UIAccess variant first, review the native imports and manifest, then Authenticode-sign it with the approved F10 identity. Verify the trusted chain, publisher and timestamp. Run `./build-avalonia.ps1 -Publish -NoticeHostSha256 <64 hex digits>` with the SHA-256 of that exact signed file. The script sets the Desktop build property `F10NoticeHostSha256` and isolates intermediate files and Desktop output under `artifacts/notice-package`. It refuses an existing `desktop` output folder. Inspect the metadata in `desktop/F10Recorder.Desktop.dll` against the signed host hash before signing Desktop. This step neither copies the host nor creates an installer. Keep both out of the ordinary per-user installer. The digest binds the reviewed image and cannot establish publisher trust by itself.

Install both under the system Program Files directory in `F10 Recorder`, naming the helper `F10Recorder.NoticeHost.exe`. The installer must verify protected ownership and permissions on the directory, parents and dependencies, reject writable or redirected paths and update the signed pair together. Initial DLL resolution precedes the host entry point. Never run from a writable staging directory with UIAccess, grant temporary trust, or disable Windows security checks. Roll back to an ordinary package without the digest.

### Qualification

The [fullscreen fixture](../tests/frame-pacing.md#fullscreen-notice-fixture) simulates loss using MigrationTests. Its presenter action does not launch the installed host. Use the actual packaged Desktop and worker for [beta coverage](beta-spec.md#fullscreen-coverage). Verify the signed installed process identity, token, observed mode, loss-to-readable-warning time, input reaching the source, no minimization, dismissal, screenshot and saved replay privacy, recovery and simultaneous notices. Compare CPU, GPU, working set, disk I/O, frame pacing and end-to-end replay save latency against the ordinary build. Test unavailable, untrusted and mismatched hosts separately. Sustained exclusive fullscreen remains outside the beta claim. Recording requires its own bounded approval.
