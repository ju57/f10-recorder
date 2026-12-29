---
name: f10-design
description: Design, implement or assess F10’s visible interface and identity, including copy, notifications, overlay presentation, focus, shortcuts and accessibility. Excludes internal APIs and capture-only tests.
---

# F10 design

Use the F10 checkout attached to the task. Read the [brand guide](../../../docs/brand-guidelines.md)
and the affected screen's decisions. During a PR review, supply the relevant
decisions to the existing reviewers in the same pass.

## Resolve the relevant source

- For the approved logo and provenance, check the [asset record](../../../docs/design/assets/ASSETS.md) and [approval](../../../docs/design/assets/f10-logo-approved.json).
- Use [accepted layouts](../../../docs/design/README.md), the [beta spec](../../../docs/beta-spec.md), its approved amendments and the issue criteria. Consult the [release plan](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/release-plan.md) for dated rationale. A later proposal alone cannot supersede an accepted decision.
- The [HTML examples](../../../docs/design/wireframes.html) and [theme](../../../docs/design/f10-theme.css) illustrate visual intent only.

## Apply the approved decisions

- Keep **F10** visible without renaming code, executables, folders or user media.
  Preserve the [approved keycap](../../../docs/design/assets/f10-logo.png)
  and its alpha, geometry, shading and lettering. Its material treatment is
  unique to the logo. Redesign or recolor only by explicit request.
- Follow the guide for typography, surfaces, icons and controls. Compare the
  approved Hanken Grotesk with [native styles](../../../projects/F10Recorder.Desktop/Ui.cs)
  before claiming a match. Keep the desktop window size and scrolling behavior.
- Check keyboard focus, shortcuts and accessible names for icon controls.
  Keep replay and manual recording distinct. Use the shared dismissible notices
  and keep the passive recording indicator unbranded. Dismissing an issue
  leaves the underlying condition intact.
- Preserve optional audio during setup and ongoing saves or finalization
  through navigation and exit cancellation.

## Verify the actual change

Inspect the affected rendering at its intended size and on relevant backgrounds. Preserve logo aspect ratio and alpha; separate small-size export work from approval of the master artwork. Browser size samples do not establish Windows tray/DPI readability, exact font geometry or capture exclusion.

Keep the approved asset and source/provenance records aligned. Report what was inspected, what remains an implementation limit, and whether the change is only a review artifact. For native checks, preview [launch effects](../../../tests/test-effects.md) and follow [recording permission](../../../docs/agents/issue-tracker.md#recording-permission). Visual approval alone does not approve native integration, installation, signing, release or performance claims.
