# Isolate development runs and promote verified packages

A local edit needs a visible application whose identity a developer can
check. Reopening a tray instance can show an older build. Installing every
edit risks changing the developer's usual recorder and leaves other
worktrees competing for the same files.

## Decision

Share verified SDK versions and downloaded NuGet packages across worktrees.
Keep mutable CLI state, build outputs, development profiles and publication
selection local to each worktree. This costs more disk than a single output
tree. It lets independent builds run without replacing each other's files.

Build before launching unless the caller explicitly selects existing output.
Use the normal Settings window and [worker ownership](0003-protected-profile-ownership.md)
with a separate persistent profile, visible development identity and replay
paused. A fresh profile allows first-run comparisons. Require the selected
build and a matching paused worker before reporting success. A restart
requests graceful shutdown of the identified pair and can be refused.

Stage self-contained applications separately. Verify a package before
promoting it, then keep the previous ordinary selection for comparison.
Revision and modified state alone cannot distinguish consecutive edits.
Record the build inputs and payload digests as well. The transitional
per-user installer consumes a verified package and a separately verified
[managed engine](0002-managed-recording-engine.md). It never compiles.

## Consequences

Global shortcuts and the desktop remain shared. A paused window can still
interrupt other recording software. An active reader, protected package
or failed staging attempt can keep storage above the ordinary two-package
target. Package hashes establish consistency with a manifest. Trust in
the publisher, installation recovery and release qualification each
need separate evidence. See the [development guide](../development.md)
for the commands and safeguards.
