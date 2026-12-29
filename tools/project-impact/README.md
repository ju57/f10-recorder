# Offline project impact

From the repository root with Python 3.10+ and Git supporting
`--no-lazy-fetch`, run the trusted tool and inventory against local HEAD.

```sh
python -I -B tools/project-impact/impact.py src/LoopbackAudio.cs projects/F10Recorder.CoreChecks/ReplayMp4Checks.cs
python -I -B -m unittest discover -s tools/project-impact -v
```

Pass exact repository paths as separate arguments with forward slashes.
The first path reaches Windows and LoopbackChecks directly, Desktop and
WorkerChecks through Windows, and MigrationTests transitively. The second
reaches CoreChecks by default inclusion, WorkerChecks by link and
MigrationTests through WorkerChecks. JSON records one reason per project
per input. Exit 0 means these paths mapped in this snapshot. Exit 2 reports
uncertainty and includes all projects. Treat any error or missing output
as unknown. No result authorizes exclusions.

Only committed HEAD is read. For deletions inspect the old snapshot too.
For renames supply both names and inspect both revisions with the same trusted
tool. Keep the union and all uncertainty, including absent paths. A single
snapshot cannot recover removed edges or detect an omitted change.
This tool makes no workflow or job decisions.

## Model and maintenance

[inputs.txt](inputs.txt) pins the reviewed Git blob IDs and paths for all
14 C# projects and shared build inputs. Compare with
`git ls-tree -r HEAD` after any drift. Review the build semantics before
updating the tab-separated inventory, extend the model and tests as needed,
then rerun both commands. Any new, missing or modified recognized build
input invalidates the graph. Supplying even a pinned build path as changed
also includes every project.

The [shared target](../../projects/Directory.Build.targets) compiles the
[replay storage generator](../../projects/ReplayStorageGenerator.cs) directly.
Both are shared build inputs. The tool verifies their blob IDs without
executing the target or generator.

The tool also recognizes the 12-project snapshot at `6cfb5a5` for historical
comparisons. Only when the SHA-256 of all sorted path records outside
`tools/project-impact/` matches that snapshot does the tool use its original
Avalonia script, Desktop and Windows project pins and omit the PacketMeasurement,
Metrics and two storage build pins.
Each record is a Git blob ID, tab, repository path and LF. Any other tree
missing either project reports drift. [PacketMeasurement.xml](PacketMeasurement.xml)
is a test fixture matching the pinned project blob, so the three shared
audio links can be tested even in a shallow checkout of the older snapshot.

The script reads Git objects without checkout, fetching or MSBuild evaluation.
Use a trusted Git installation, absolute PATH entries, local Git configuration and tool copy
(including the pins) when inspecting untrusted trees. Only reviewed project
XML is parsed. Include paths are matched in memory. Links, submodules and
case collisions in any path component invalidate the snapshot. Tree names
outside the current ASCII letters, digits, dot, underscore and hyphen
convention also trigger uncertainty.

The model covers ordinary project-local C# sources, literal Compile links
and the union of ProjectReference edges across conditions. It does not
simulate generated inputs, external assemblies (including the frozen
AcceptanceUi product), runtime loading, package behavior or test discovery.
Other changed paths such as assets and scripts remain uncertain.
See the [historical suite predictions](shadow.md) for the retired CI experiment.
