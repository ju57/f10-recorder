<img src="docs/design/assets/f10-logo.png" alt="F10 keycap" width="104">

# F10

Save the last few minutes of gameplay with one hotkey. F10 is an open-source
alternative to NVIDIA ShadowPlay. Recordings stay on your computer. F10 uploads
neither footage nor telemetry.

## Features

- Keep 1–30 minutes of replay history with system audio. New profiles start at five minutes.
- Capture a monitor or try experimental single-window capture.
- Save MP4 replays and full-resolution PNG screenshots with configurable shortcuts.

## Current status

**Windows 10/11 x64 prototype for NVIDIA GPUs.** Public binaries are still in
preparation. [Linux capture](docs/architecture.md#cross-platform-direction) is planned.

You can try Settings without recording. Recording requires an
[approved engine](docs/development.md#prepare-a-development-recording-engine)
and valid [storage calibration](docs/storage-admission.md). No qualified model
ships with the prototype. Missing or stale calibration blocks capture and replay saves.

### Fullscreen compatibility

Exclusive fullscreen can freeze capture or leave you without a replay.
Try Borderless or Windowed and check for motion in a short saved clip.
Game compatibility, HDR, device changes and NVIDIA coexistence remain
[under evaluation](docs/beta-spec.md#fullscreen-coverage).

## Quick start

From the checkout root, use PowerShell 7 on Windows with Git and Python 3.11+
available as `git` and `python`.
The first build needs internet access for locked packages and auditing.

```powershell
./setup-development.ps1 -Check
./run.ps1 -Plan
```

[Select or prepare the pinned SDK](docs/development.md#sdk-selection) if needed.
Missing UI output is expected before the first build.

On a **fresh clone only**, initialize shared build storage once before
building or opening Settings. In existing checkouts follow the
[reservation instructions](tests/artifact-lifecycle.md#shared-disk-reservations).
Never reinitialize a missing or damaged ledger.

```powershell
New-Item -ItemType Directory -Path artifacts -Force
python -B tests/artifact_reservations.py init
```

**Opening Settings can interrupt NVIDIA Instant Replay and register global
shortcuts even while replay is paused.** When ready, run `./run.ps1`.
Look for **F10 (Development)** with replay paused. You can
[verify the running build](docs/development.md#identify-a-desktop-build).

## Basic usage

Double-click the tray icon to open Settings. Pause or resume replay immediately.
Choose **Apply changes** for other edits. Check **Controls** for conflicts and
existing bindings, which take precedence over [new profile defaults](src/Settings.cs).

| Shortcut | Action |
| --- | --- |
| F10 | Save a replay, normally under Videos/F10 Recorder |
| Alt+Z | Open the overlay. Press Escape to dismiss it. |
| Alt+F1 | Take a screenshot, even while paused, normally under Pictures/F10 Recorder |

During warm-up, saves need at least one second of history. Wait for the final
save result before quitting. Clips are grouped by the foreground app at save
time, but monitor replays can include other apps. F10 never auto-deletes clips.

Closing Settings hides it. Choose **Quit** from the tray before rebuilding.

### Uninstall

Quit F10 and preview removal with `./uninstall.ps1 -WhatIf`. Follow
[removal and recovery](docs/development.md#development-installation)
to preserve profiles and media.

## Documentation

- [Development](docs/development.md) covers builds, profiles, installation and recovery.
- [Architecture](docs/architecture.md), [decisions](docs/adr/) and the [glossary](GLOSSARY.md) explain the recorder.
- [Brand guidelines](docs/brand-guidelines.md) and [design references](docs/design/README.md) define the interface.
- [Test effects](tests/test-effects.md) describes checks, safeguards and evidence limits.

### Public release milestones

The first target is a Windows/NVIDIA public beta. The [beta specification](docs/beta-spec.md)
defines requirements and release gates. [Issues](https://github.com/ju57/f10-recorder/issues)
track delivery. Only the maintainer can approve exact public artifacts.

Link approved amendments from affected documents and identify the changed
requirement and approval source. Neither recency nor task scope overrides
accepted requirements. Check that historical evidence applies to the build
and workload before reusing it.

## Contributing

Start with the [contributor guide](CONTRIBUTING.md) to choose work, find
checks and open a pull request.

## License

F10 uses the [MIT license](LICENSE). See [third-party notices](THIRD_PARTY_NOTICES)
for dependency licenses.
