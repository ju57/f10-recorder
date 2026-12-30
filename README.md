# F10

F10 aims to be a lightweight, high-performance, open-source ShadowPlay alternative for Windows and Linux. Fast replay saves and low CPU/GPU, RAM and disk overhead are primary design goals.

**Current status: Windows/NVIDIA prototype using C#/.NET and Avalonia. Linux capture is not implemented; public binary release preparation is incomplete.** The modern .NET/Avalonia application is the only maintained product. F10's own code is [MIT licensed](LICENSE); dependency licenses are described in [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES).

The prototype saves recent local footage with a configurable global hotkey. It supports monitor capture and experimental selected-window capture, system audio, screenshots, and an independent recorder worker. Closing Settings hides the editor; **Quit** stops the application and worker when active work permits. No recording or telemetry is uploaded.

Replay length is configurable from **1 to 30 minutes**. Represented new-profile defaults are five minutes, primary monitor, system audio, native display resolution at 60 FPS, and H.264 at 20 Mbps. Existing valid preferences and shortcuts survive migration. Unversioned profiles wait for explicit Resume; migration itself never starts capture. The approved new-user setup and Overview shell remain separate implementation work.

Ordinary capture and replay output admission require applicable private storage calibration. **No qualified empirical model is shipped.** Missing or stale calibration rejects acquisition/save admission; building or installing the prototype does not establish recording readiness. See [storage admission](docs/storage-admission.md) and [the runtime architecture](docs/architecture.md).

## Run and install

Run these commands in PowerShell 7 from the repository root. Development uses the SDK pinned in [global.json](global.json). The initial package restore needs internet access.

```powershell
.\setup-development.ps1 -Check
.\setup-development.ps1 # only if the SDK is missing on Windows x64
.\run.ps1               # build and open paused Settings
```

[Run locally](docs/coding-standards.md#open-development-settings) without installing F10 or preparing a recording engine. The development window uses a private profile per worktree. Even paused Settings can interrupt NVIDIA Instant Replay and register global shortcuts. Use **Quit** before rebuilding.

For a separate Windows x64 publication run `.\build.ps1 -Publish`. Inspect it with `.\run.ps1 -Published` without rebuilding or installing. Use [SDK selection](docs/coding-standards.md#sdk-selection) to share a verified SDK across worktrees or select a specific host. Builds never download the SDK.

For the Issue #83 Windows qualification build, pass `-QueueEnginePath <path-to-ffmpeg.exe>` to the same build command. It verifies the delayed desktop sampler binary against the pinned SHA-256 and includes it in the build output. Explicit setup or repair uses that binary with the inspection tool and notices from the approved base archive. Omitting the option selects the stock engine.

The [production queue patch](patches/ffmpeg-9.0.2-queue.patch) applies to FFmpeg 9.0.2. Its [Windows layout check](tests/ffmpeg-queue-layout.c) reads the desktop filter’s options before queue initialization, while the queue lock is held, and after teardown without opening a capture device. The [sampler checks](tests/ffmpeg-delay-capture.c) cover long sessions, bounded queues and the clocked and legacy frame-rate paths.

For selected-window minimize testing, use the [window shutdown build](tests/window-capture.md#window-shutdown-build) with `-QueueEnginePath`. It includes the queue patch and lets the encoder finish when a minimized window stops delivering frames. The original queue and stock builds remain separate. Each application build accepts one exact engine digest at runtime.

Run `.\build.ps1` for a Release build in `bin/avalonia`. Add `-NoRestore` to reuse an existing restore for the same target. Publishing creates a fresh self-contained Windows x64 package under `bin/publications`. Run `./verify-publication.ps1` to check the selected package offline before installation. See [publication checks](docs/coding-standards.md#application-publications). End users do not need a separate .NET runtime. The prototype installer requires 64-bit Windows 10/11 and an NVIDIA GPU with NVENC. Codec availability depends on the actual GPU, driver and engine build.

```powershell
.\setup-development.ps1 -RecordingEngine
.\install.ps1 -WhatIf
.\install.ps1
```

[Development installation](docs/coding-standards.md#development-installation) verifies the latest matching publication and installs it under `%LOCALAPPDATA%\F10Recorder\application`. It never builds, seeds settings or changes Windows sign-in startup. Quit the recorder and wait for pending work first. Add `-Launch` only to start F10 normally after installation. Use `-PackagePath <trusted-package-directory>` to choose another compatible publication explicitly.

Setup downloads the pinned FFmpeg 9.0.2 package when no verified managed copy exists; a verified copy can be reused offline. F10 authenticates its private engine before probes and launches and ignores external PATH/profile-controlled engines. Missing or rejected bytes require explicit **Repair recording engine** or setup; worker restarts do not download dependencies. The exact package's notices and corresponding-source arrangement remain release requirements.

## Basic usage

Double-click the tray icon, choose **Settings…**, or launch the executable again to open the running editor. Configure Capture, Audio, Controls and Storage there. Replay pause/resume is immediate; other edits use **Apply changes**. Valid existing preferences take precedence over defaults.

[New profiles](src/Settings.cs) use F10 to save a replay, Alt+Z for the overlay and Alt+F1 for a screenshot. Existing valid bindings are preserved, including shortcuts from older installations. Check **Controls** for your actual bindings. A registered shortcut conflict is reported. Choose an available shortcut.

Replays are MP4 files in an application-name subfolder below the recordings root, normally Videos/F10 Recorder. Naming uses the foreground application at save time; whole-monitor history can span several applications. Screenshots are full-resolution PNGs in their separate destination, normally Pictures/F10 Recorder, and remain available while replay is paused. Existing clips are never automatically deleted.

The overlay offers Save replay, Screenshot, Pause/Resume and Recording settings. Escape, its close button or the backdrop dismisses it. Tray actions and `F10Recorder.exe --overlay` / `--screenshot` invoke the corresponding controls. Wait for the final save result before quitting: request acceptance is distinct from a checked, published MP4. Warm-up saves disclose available/requested history and require at least one second.

### Fullscreen compatibility

F10 targets Windowed, Borderless and modern optimized Fullscreen for beta. A game's Fullscreen label alone cannot tell you how Windows displays it. In genuine exclusive fullscreen, recording can freeze or leave you without a replay. If that happens, try Borderless or Windowed Fullscreen and check that a short saved clip shows moving gameplay before relying on replay.

See the [beta coverage decision](docs/beta-spec.md#fullscreen-coverage) and [post-beta work](https://github.com/ju57/f10-recorder/issues/106). Game compatibility, HDR fidelity, source/device transitions and NVIDIA coexistence are not broadly qualified. Showing capture-excluded F10 surfaces interrupted NVIDIA Instant Replay in a controlled comparison, including paused UI. See [window capture](tests/window-capture.md) and [the architecture](docs/architecture.md) for the precise limits. The [accepted visual direction](docs/brand-guidelines.md) describes the intended UI rebuild.

## Verify

Select checks by changed behavior and their [documented launch effects](tests/test-effects.md). Preview supported `-Plan` routes before execution. Follow the [recording policy](tests/experiment-contract.md#recording-permission) and [artifact cleanup procedures](tests/artifact-lifecycle.md#scoped-cleanup).

Portable checks need no GPU or capture:

```powershell
dotnet run --project projects/F10Recorder.CoreChecks -- artifacts/core-checks
```

Use the [effects index](tests/test-effects.md) to find worker, migration, security, clock, replay and native checks. Expensive game measurements also require [experiment admission](tests/experiment-contract.md). Hosted CI and synthetic checks do not establish live capture, gaming overhead or release qualification. Local evidence belongs under ignored `artifacts/`.

## Contributing

Follow [AGENTS.md](AGENTS.md) and keep local authorization outside version control.

Follow the [coding standards](docs/coding-standards.md) and use the [glossary](GLOSSARY.md) for shared terms.

Use a feature branch and open a pull request against `main`. Follow the [review requirements](docs/agents/issue-tracker.md#review-before-merge). Mark drafts ready to start GitHub Codex review. Every PR needs that review on its latest commit.

Merge requires **Core checks (Ubuntu)**, **Windows build**, **Codex PR review**, resolved conversations and linear history. Direct pushes, force pushes and branch deletion are blocked on `main`, including for administrators. Agents need explicit owner approval in chat to merge the exact reviewed head. Pin the merge to that SHA and obtain fresh approval if it changes.

[CI](.github/workflows/ci.yml) checks Markdown formatting with markdownlint-cli2 and local links with Lychee. Ready PRs run the portable Linux and Windows suites unless they qualify for the documentation shortcut below. Hosted CI does not validate GPU capture or fullscreen games. Use the local Windows/NVIDIA migration suite for those checks. CI is read-only. A separate [review workflow](.github/workflows/codex-review.yml) reads PR metadata and can write commit statuses. It runs only trusted code from `main`. Action versions are pinned to commit hashes. Keep recordings, machine paths, credentials, vendor binaries and raw reverse-engineering extracts out of PRs.

### Protected changes

Before weakening enforcement, adding suppressions, expanding diagnostic baselines or reducing test coverage, explain the reason, alternatives and narrowest exception. Obtain explicit owner consent in chat. Never post, edit or simulate owner approval.

The [review verifier](.github/scripts/codex_review.py) flags potential protected changes. Inspect the diff even when no advisory appears. Every protected change requires explicit owner consent in chat before merge, even when enforcement stays intact. Identify the PR and reviewed SHA, explain the effect, alternatives and narrowest scope, and verify consent for that revision. One message may authorize both the change and its merge.

### CI events and merge checks

Drafts run Markdown, artifact and review checks. Marking a PR ready starts
a fresh run. Label changes and new commits replace earlier automatic runs.
Ready PRs and main pushes that change only regular Markdown documents under
`docs/`, `README.md` or `GLOSSARY.md` can skip the portable and Windows suites.
Markdown and local links must pass. Both required gates verify the routing
decision and expected suite results. CI changes and mixed changes run both
suites. Add `full-ci` to force both suites on any PR, including drafts.
Tags and manual dispatches always run both suites.

On full runs the Windows build gate requires every Windows development job.
Separate disposable runners check setup and offline builds, build identity,
publication, rotation, installation with uninstall, and recovery. The last
two prepare the approved engine and publish from source. They compare
sign-in state in the runner account and use private installation directories.
Use the [launcher checks](tests/test-effects.md#development-launcher)
on a local Windows desktop for visible Settings, worker identity and restart.
Hosted launch checks cover rejection paths without opening a window.

For merge, check the latest automatic ready PR event on the current head
and labels. Require both gates from attempt one and a separate current
Codex review. Reject cancelled runs, missing jobs and stale or partial
reruns. Diagnose failures from the original job logs. Manual runs and
retries are diagnostic only. Test event changes with
`python -B .github/scripts/test_ci_events.py` and verify hosted results.
Keep tag testing offline. Test manual dispatch only with separate
authorization. After merge, check the main push by merge SHA.
If a required event disappears, pause merges, repair the workflow through
review and recheck affected events before resuming. Never bypass missing
checks. See the [archived rollout procedure](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/ci-events.md#verify-a-rollout).

## Public release milestones

The near-term target is a **Windows + NVIDIA public beta**, with Linux following separately. The [beta specification](docs/beta-spec.md) owns accepted behavior and mandatory release gates; the [release plan](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/release-plan.md) retains milestone ordering and the dated planning decisions. Current delivery scope and completion are recorded in GitHub issues. Source integration, planning closeout and passing CI do not establish binary-release acceptance.

Remaining beta work includes faster qualified replay saves, new-footage save policy and queues, manual recording, audio/device integration, the accepted interface, supported hardware/game qualification, trusted offline packaging, signing and external-beta acceptance. The [ticket graph](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/beta-implementation-tickets.md) is the publication-time map; follow its live issue links for current dependencies and state.

The [beta work packages](https://github.com/ju57/f10-recorder/issues/10)
progress from approved scope through security and capture, recording
features, integrated UI, frozen candidate qualification and external
validation. Only the maintainer can approve the exact public artifacts.
For historical paths cited in the beta specification, see the
[planning archive](https://github.com/ju57/f10-recorder/tree/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs).
The current [design references](docs/design/README.md) include the
approved logo and layouts.

## Cross-platform direction

Initial hardware scope is NVIDIA on Windows and Linux; AMD and Intel are outside the initial release scope. Linux X11 and Wayland need separately qualified capture/audio, shortcuts, ownership and packaging. Avalonia UI support supplies no recording backend. See [platform and architecture details](docs/architecture.md#cross-platform-direction).

## Documentation

| Source | Responsibility |
| --- | --- |
| Current GitHub issue | Agreed delivery scope, acceptance and live completion/dependency state |
| [Beta specification](docs/beta-spec.md) | Accepted product requirements, numerical gates and release criteria |
| [ADRs](docs/adr/) and [glossary](GLOSSARY.md) | Architectural decisions and shared terminology |
| [Coding standards](docs/coding-standards.md) | Code organization, C# conventions, resource ownership and verification |
| [Brand guide](docs/brand-guidelines.md) | Approved visual direction; [design skill](.agents/skills/f10-design/SKILL.md) routes UI work |
| [Architecture](docs/architecture.md) | Runtime mechanisms and candidate-specific limitations |
| [Test-effects index](tests/test-effects.md) and linked test pages | Verification procedures, effects, bounds and evidence limits |
| [Agent guidance](AGENTS.md) and [issue workflow](docs/agents/issue-tracker.md) | Repository work and issue/PR closeout conventions |
| Dated research, review and verification reports | Findings bound to their stated candidate, workload and retained evidence |

An approved amendment identifies the requirement it changes, records its approval/source, and is linked from the affected documentation. A newer timestamp alone does not override an accepted requirement. Keep each rule in its owning document and use links elsewhere. Current task scope does not silently reduce product requirements or release gates. Historical reports preserve their original results; verify applicability before reusing them.

## Uninstall

Quit from the tray menu and preview removal with `./uninstall.ps1 -WhatIf`. Finish any [interrupted replacement](docs/coding-standards.md#development-installation) first. Run `./uninstall.ps1` to remove the verified application, matching managed engine files and F10 sign-in entry. Add `-RemoveSettings` to remove `settings.json` too. Media, recovery data, backups, logs, caches, unknown files and external FFmpeg installations stay in place.
