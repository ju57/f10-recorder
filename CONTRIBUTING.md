# Contributing to F10

## Getting started

Follow the [quick start](README.md#quick-start) to try Settings.
The [development guide](docs/development.md) covers setup and build commands.
Agents also follow [repository instructions](AGENTS.md) and the
[issue workflow](docs/agents/issue-tracker.md).

## Choosing work

Check [open issues](https://github.com/ju57/f10-recorder/issues) and related
pull requests for scope, blockers and active owners. Coordinate before
starting overlapping work.

## Making changes

Work on a feature branch from `main`. Follow the [coding standards](docs/coding-standards.md)
and [glossary](GLOSSARY.md). Update the [relevant documentation](README.md#documentation).

### Protected changes

Before weakening enforcement, adding suppressions, expanding diagnostic
baselines or reducing coverage, explain the reason, alternatives and narrowest
exception. Obtain explicit owner consent in chat first.

Inspect the diff even if the [review verifier](.github/scripts/codex_review.py)
flags nothing. Every protected change requires explicit owner consent in chat
before merge, even if enforcement stays intact. Identify the PR, reviewed SHA,
effect, alternatives and narrowest scope. One message may approve both change
and merge for that revision. Never post, edit or simulate owner approval.

## Verifying your changes

1. Identify affected projects and behaviour from the diff. Search tests across
   languages for changed filenames, symbols and command selectors. For example,
   a Python test may inspect a C# entry point. Include surrounding guards when
   changing dispatch order. Search hits supplement behaviour-based checks.
2. Look up matching test names and commands in [CI](.github/workflows/ci.yml).
   Check [launch effects](tests/test-effects.md) and preview supported `-Plan`
   routes. Start offline. Follow [experiment admission and recording permissions](tests/experiment-contract.md)
   and [artifact limits and cleanup](tests/artifact-lifecycle.md).
3. Run applicable checks before opening the PR. Keep evidence under ignored
   `artifacts/`. Hosted and synthetic checks cannot establish live capture,
   gaming overhead or release qualification. Use the [local migration suite](tests/migration.md)
   for Windows/NVIDIA capture and fullscreen checks.

Portable checks need no GPU or capture. From the repository root in PowerShell, run the following commands.

```powershell
$sdk = ./resolve-sdk.ps1
& $sdk restore projects/F10Recorder.CoreChecks --locked-mode
if ($LASTEXITCODE) { throw 'Core restore failed.' }
$output = Join-Path artifacts ("core-checks-" + [guid]::NewGuid())
& $sdk run --project projects/F10Recorder.CoreChecks -c Release --no-restore -p:ContinuousIntegrationBuild=true -- $output
```

## Opening a pull request

Target `main`. Describe the change, checks run, results and remaining gaps.
Exclude recordings, machine paths, credentials, vendor binaries and raw
reverse-engineering extracts.

Every CI run checks the [CI event contract](#ci-event-contract) on Ubuntu.
Drafts also run Markdown, artifact and review checks. Mark ready to start GitHub
Codex review and fresh CI. New commits and label changes replace automatic
runs. Add `full-ci` to run both suites even on drafts.

Ready PRs and main pushes changing only regular Markdown under `docs/`,
`README.md` or `GLOSSARY.md` may skip the portable and Windows suites.
The event contract, Markdown and local links must pass. Both gates verify routing and expected
results. Mixed changes, CI changes, tags and manual dispatches run both suites.

## Review and merge

Resolve conversations and follow the [review requirements](docs/agents/issue-tracker.md#review-before-merge).
Merge requires **Core checks (Ubuntu)**, **Windows build**, **Codex PR review**
and linear history. Direct pushes, force pushes and deletion of `main` are
blocked even for administrators.

For CI changes, keep actions pinned to commits, CI read-only and the
[status-writing review workflow](.github/workflows/codex-review.yml) on trusted
code from `main`.

### CI event contract

**Run the local checks below only when changing CI workflows or event routing.**
GitHub Actions runs the event contract on every CI run. Ordinary application
development requires no additional Python setup for these checks.

Use standard CPython 3.14 with pip and venv. From the repository root in
PowerShell, prepare a fresh environment with the same hash-checked PyYAML
wheels as CI. Setup needs package access. The tests run offline.

```powershell
$venv = Join-Path artifacts ("ci-events-" + [guid]::NewGuid())
python -I -m venv $venv
if ($LASTEXITCODE) { throw 'Virtual environment setup failed.' }
$python = Join-Path $venv $(if ($IsWindows) { 'Scripts/python.exe' } else { 'bin/python' })
& $python -I -m pip --isolated --disable-pip-version-check install --only-binary=:all: --require-hashes --retries 2 --timeout 15 -r .github/scripts/ci-events-requirements.txt
if ($LASTEXITCODE) { throw 'PyYAML installation failed.' }
```

Run both checks in the same PowerShell session. The routing tests use Git and Bash
(Git for Windows in its default location on Windows).

```powershell
& $python -I -B .github/scripts/test_ci_events.py
if ($LASTEXITCODE) { throw 'CI event contract failed.' }
& $python -I -B .github/scripts/test_ci_routing.py
if ($LASTEXITCODE) { throw 'CI routing checks failed.' }
```

Verify hosted draft and ready PR results too. A workflow cannot report a
trigger that prevents it from starting. Keep tag testing offline. Manual
dispatch tests require separate authorization.
