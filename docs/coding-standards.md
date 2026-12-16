# F10 coding standards

Use these conventions for new and changed code. Keep unrelated formatting and migrations out of the diff. The [glossary](../GLOSSARY.md) defines names, the [ADRs](adr/) explain design decisions and the [beta specification](beta-spec.md) owns product requirements.

## Choose the owner first

| If the change concerns | Put it in | Check it with |
| --- | --- | --- |
| Portable settings rules, interval selection, clock arithmetic or media parsing | [Core](../projects/F10Recorder.Core/) | [CoreChecks](../projects/F10Recorder.CoreChecks/) with deterministic inputs |
| Capture, audio devices, native handles or engine interaction | [Windows](../projects/F10Recorder.Windows/) | Focused [worker](../projects/F10Recorder.WorkerChecks/) or [loopback](../projects/F10Recorder.LoopbackChecks/) checks |
| Avalonia controls, commands and worker integration | [Desktop](../projects/F10Recorder.Desktop/) | Presentation checks and the affected native flow from [test effects](../tests/test-effects.md) |

Inspect the consuming project files before changing linked files under `src/`. For example, [Settings.cs](../src/Settings.cs) compiles into [Core](../projects/F10Recorder.Core/F10Recorder.Core.csproj). Keep platform discovery outside portable validation. Pass the discovered values to the rule so tests can supply them directly.

Keep capture and export alive independently of UI controls. Send commands asynchronously and display worker results on the UI thread. Keep frame buffers, blocking I/O and waits for worker shutdown off that thread.

## Write readable C#

- Use four spaces, braces on their own lines for multiline blocks and the surrounding file's namespace style. Follow [.gitattributes](../.gitattributes) for line endings.
- Use PascalCase for types, methods, properties and constants, camelCase for parameters and locals. Match adjacent private fields. Give task-returning asynchronous methods the `Async` suffix unless an existing contract fixes the name.
- Use the narrowest useful visibility. Keep implementation types internal and immutable inputs read-only where practical. Respect the project's nullable context and [warnings-as-errors policy](../projects/Directory.Build.props).
- Name units and clock domains at boundaries. In [ReplaySaveClock](../src/ReplaySaveClock.cs), `triggerQpc` and `EpochQpc` share a counter. Subtract them before converting the elapsed ticks to seconds using the counter frequency. Keep wall time for human timestamps.
- Explain the constraint behind a non-obvious branch, lock or limit. Prefer a named rule and a focused test over a comment restating the expression.

## Preserve identity and lifetime

- Separate persisted intent, applied values and transient identities. A saved preference can be pending. Bind the selected window to its original lifetime. Windows can reuse the same numeric handle for a replacement window. A device label can match multiple endpoints. Test replacement and loss without silently widening capture.
- Keep profile ownership and control access within the [account boundary](adr/0001-windows-account-security-boundary.md). Follow the [profile lease rules](adr/0003-protected-profile-ownership.md) across aliases and sessions. Use the [managed engine](adr/0002-managed-recording-engine.md).
- Identify who releases every handle, buffer, reservation and temporary file. Use scoped disposal for local resources. When transferring ownership to queued work, cover rejection, cancellation, failure and normal completion. Retain shared inputs until the last reader releases them.
- Make competing state transitions explicit. Keep locks short, keep callbacks outside critical sections where possible and avoid waiting for external work under a lock. Bound queues and background work. Define what the caller sees when capacity runs out.
- Validate lengths, offsets and counts before allocating or seeking. Check arithmetic for overflow. Reject incomplete data with an actionable diagnostic. After publication, report cleanup problems separately and keep the save successful. Before publication, report Failed if uncertain resource release prevents confirming a cancellation or skip.

## Review a replay change

Use the [session ownership decision](adr/0005-replay-save-and-session-ownership.md), [save validation contract](replay-save-validation.md) and [storage admission rules](storage-admission.md) together.

1. Freeze the original request identity, time, source, session, policy and destination. Use the shared acquisition clock for audio and video. Protect independently decodable completed segments before pruning or export. Never use `-segment_wrap`.
2. Exercise two queued saves. If A fails, B's new-footage start still uses the last published checkpoint. If A succeeds, B uses A's endpoint in the same session. Protect enough history for either outcome.
3. Test cancellation on both sides of publication. A canceled job leaves the checkpoint unchanged. Once the final file is published, preserve Saved even if cancellation arrives or the notice fails. Check the file, the result and the owning session's checkpoint together. See [queue implementation](../projects/F10Recorder.Windows/ReplayCache.Queue.cs) and [ownership checks](../tests/replay-ownership.md).

## Make verification reproducible

- In scripts, declare inputs and output locations, check native exit codes and return failure on invalid or incomplete results. Keep evidence separate from user media. Restrict cleanup to owned resources and preserve failed results.
- Pair a behavior change with a check that distinguishes the previous behavior from the new one. Include the relevant boundary or failure case. For audio layout changes, verify the exported track count, order, timing and independently decoded content. Distinguish known silence from missing or corrupt audio.
- Use the [pinned SDK](../global.json), [build script](../build-avalonia.ps1) and applicable [CI commands](../.github/workflows/ci.yml). Keep dependency changes and corresponding lock files together. Follow [agent guidance](../AGENTS.md) for recording authorization, test budgets and evidence retention.
- For performance claims report end-to-end request-to-publication latency alongside capture CPU, GPU, RAM and disk I/O. Include work moved to acquisition or background preparation. State the tested build, duration, workload and evidence limits.

When a change introduces a shared product term or changes its meaning, update the glossary in the same change. Keep implementation details in code or [architecture](architecture.md). Flag conflicts with an ADR for explicit resolution.
