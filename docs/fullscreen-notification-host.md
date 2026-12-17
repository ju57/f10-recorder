# Fullscreen notification host

For selected-window loss, F10 uses the [ordinary Avalonia card](../projects/F10Recorder.Desktop/StorageNoticeStack.cs) and can ask a separate [Windows notification host](../projects/F10Recorder.NoticeHost/host.cpp) to show a fixed warning. This is the chosen UIAccess design for #19. The default build has no host digest and cannot activate this path.

## Decision and limits

A signed lab comparison on one machine produced a readable fullscreen card with click-through when the ordinary control failed. The new host uses a smaller DirectComposition surface and different text. That comparison does not qualify this binary. [Microsoft advises against UIAccess](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-securityoverview) for non-assistive applications and for window priority alone. F10 is a recorder. The owner selected this direction knowing that risk. Signing eligibility, security review, deployment and actual compatibility remain release questions.

Only the native host requests UIAccess. Desktop, the worker and the interactive overlay retain their ordinary privileges. This keeps the [modern application](adr/0004-maintain-only-the-modern-application.md) and its worker independent of the short-lived Windows renderer. There is no game hook, service, external overlay runtime or recorder connection in the host.

## Security boundary

- [Desktop](../projects/F10Recorder.Desktop/FullscreenNotice.cs) checks for an exact monitor-sized foreground window. This is a routing hint and can include borderless windows. It does not identify DXGI presentation mode. The normal card and its dismissible action remain available on failure. Both cards may appear when Windows composes both surfaces.
- One active launch and one replaceable request per Desktop. Desktop pins the installed image bytes and passes only a literal selector followed by eight lower-case hexadecimal digits identifying the current foreground window and 32 random GUID digits for a stop event. The host compares the digits against its own foreground observation. It never uses the argument as a window to manipulate.
- The cancellation event is local to this session and restricted to the current account. The host verifies the owner and opens it for synchronization and security inspection only. Under the [account trust model](adr/0001-windows-account-security-boundary.md), another process running as the same user could also ask for this fixed card. The event does not authenticate F10 or carry text, paths, commands or pixels.
- The host requires its expected UIAccess bit, a non-elevated token and medium to below-high integrity. It refuses to show without passive styles and capture exclusion. It exits on focus or bounds changes, cancellation or expiry. Its eight-second watchdog bounds the presentation thread, excluding image loading and shell startup. A hung shell launch leaves the UI responsive and holds the single launch slot.
- Desktop cancels on hide, replacement or disposal. During screenshot preparation the new client delays acknowledgement for host exit. The worker matches an operation ID to each negotiated request. Older workers leave the host disabled. An unconfirmed host exit suppresses further launches and screenshot acknowledgements for this Desktop session. The worker retains its existing three-second timeout.
- The card is 360 × 112 physical pixels, centered near the top. Check scaling, typography, simultaneous cards, capture exclusion and user-visible duration on the packaged candidate. Do not treat window creation or a recorded frame as proof of physical visibility.

## Build and packaging

Run [build.ps1](../projects/F10Recorder.NoticeHost/build.ps1) with `-Zig <path to Zig 0.15.2> -Plan` to preview. Omit `-Plan` for the x64 build and offline checks. The script creates unsigned host-false.exe and host-true.exe under ignored artifacts/notice-host. It verifies the manifest settings and runs only the separate nonvisual checks with UIAccess off. Run MigrationTests `--notice-fixture --check` for the managed protocol and fallback checks.

For a separately authorized package, build the UIAccess variant first, review the native imports and manifest, then Authenticode-sign it with the approved F10 identity. Verify the trusted chain, publisher and timestamp. Use the SHA-256 of the final signed file as the Desktop build property `F10NoticeHostSha256`. Sign Desktop afterwards. The digest binds the reviewed image and cannot establish publisher trust by itself.

Install both under the system Program Files directory in `F10 Recorder`, naming the helper `F10Recorder.NoticeHost.exe`. The installer must verify protected ownership and permissions on the directory, parents and dependencies, reject writable or redirected paths and update the signed pair together. Initial DLL resolution precedes the host entry point. Never run from a writable staging directory with UIAccess, grant temporary trust, or disable Windows security checks. Roll back to an ordinary package without the digest.

## Qualification

The [fullscreen fixture](../tests/frame-pacing.md#fullscreen-notice-fixture) simulates loss using MigrationTests. Its presenter action does not launch the installed host. Use the actual packaged Desktop and worker for [beta coverage](beta-spec.md#fullscreen-coverage). Verify the signed installed process identity, token, observed mode, loss-to-readable-warning time, input reaching the source, no minimization, dismissal, screenshot and saved replay privacy, recovery and simultaneous notices. Compare CPU, GPU, working set, disk I/O, frame pacing and end-to-end replay save latency against the ordinary build. Test unavailable, untrusted and mismatched hosts separately. Sustained exclusive fullscreen remains outside the beta claim. Recording requires its own bounded approval.
