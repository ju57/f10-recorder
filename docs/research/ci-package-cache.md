# Keep CI package restores uncached

Refs #141

On Windows the measured cache hit plus locked Desktop restore took the
same nine seconds as fetching packages directly in the same job. Identifying
the SDK added two seconds. A miss also needed a lookup and a 15-second
upload. Ubuntu's CoreChecks lock contains only a project reference and
Core has no package dependency to reuse. Keep both jobs on the current
[workflow](../../.github/workflows/ci.yml).

## What the runners spent

Use the 12 successful main pushes in the [baseline ledger](ci-baseline/jobs.csv).
Filter branch `main` and OS `windows-latest`. For each job ID read
`GET /repos/ju57/f10-recorder/actions/jobs/{job_id}`, subtract step start
from completion in whole seconds and sum steps starting with `Restore`.
Desktop is the first such step.

| Windows main sample | Runner seconds | Runner minutes |
|---|---:|---:|
| Entire jobs | 3,964 | 66.07 |
| Three explicit restores combined | 233 | 3.88 |
| Desktop alone | 187 | 3.12 |

Desktop ranged from 12 to 19 seconds, averaging 15.58. In the subsequent
[main control](https://github.com/ju57/f10-recorder/actions/runs/50037185528)
at d283bf3, Windows took 276 seconds (4.60 minutes), including 17, 1
and 1 seconds for Desktop, WorkerChecks and MigrationTests. Ubuntu took
35 seconds including three for restore. These are elapsed runner times,
excluding queue time and without billing adjustments.

## One hosted round trip

The [isolated push](https://github.com/ju57/f10-recorder/actions/runs/50039582001/job/154257951223)
used [50877c2](https://github.com/ju57/f10-recorder/commit/50877c238dca238d5570eb98896d47f539af1b45)
on d283bf3. Only the experiment branch contains the probe. Windows X64
selected SDK 10.0.405 under global.json's latestPatch policy.

| Desktop path | Steps in seconds | Total | Runner minutes |
|---|---|---:|---:|
| Direct, empty package folder | restore 9 | 9 s | 0.15 |
| Populate | identify 2 + miss 1 + restore 9 + save 15 | 27 s | 0.45 |
| Reuse | identify 2 + hit 7 + forced restore 2 | 11 s | 0.18 |

These are alternative paths reconstructed from one job. Count identification
once per job. Exclude the one-second folder rename used only to isolate the
hit. The Actions cache entry recorded 569,571,165 bytes saved and accessed
immediately afterwards. Each full hit transfers that archive again. The
25 local Desktop `.nupkg` files totalled 294,839,597 bytes. Their combined
size estimates package payload only. It excludes protocol and billing costs.

Even against the slower historical sample, one population and eleven hits
would cost 148 seconds versus 187, saving 0.65 runner minutes (0.98% of
Windows time) for about 6.83 GB of archive transfers. This optimistic
scenario assumes an unchanged key and constant timings. The faster paired
control showed no saving even excluding SDK detection. A single runner,
second-resolution timestamps, a second restore in the same job and varying
feed speed limit generalization. Revisit if repeated independent runs show
net savings after uploads, misses and extraction.

## Reproduce and check failures

1. The original feature push ran at 50877c2. Since 6cfb5a5, feature
   pushes alone no longer start CI. For a separately authorized repeat,
   apply only the probe steps to an isolated branch based on current main
   and manually dispatch CI on that branch. Keep current event and
   concurrency rules. Use read-only contents,
   checkout credentials disabled and actions/cache restore and save pinned
   to `55cc8345863c7cc4c66a329aec7e433d2d1c52a9`. Start with a new
   runner-temp NUGET_PACKAGES directory. Use an exact run-specific key
   containing OS, architecture, resolved SDK and the hash of global.json,
   `projects/**/*.csproj`, `projects/**/packages.lock.json`,
   `projects/Directory.Build.props` and `**/NuGet.Config`. This excludes
   RID-specific locks and test tools outside projects. No prefix fallback.
   Save only that package directory after successful
   locked Desktop restore. Rename it away, fetch the exact key and run the
   same restore with `--force --no-http-cache`. Check step times and cache
   size with `gh cache list --ref <probe-ref> --json key,sizeInBytes`.
   Never promote a PR archive into a trusted job. No cross-run reuse ships.
2. For the historical local controls use d283bf3. With the Actions
   service absent locally, copy the Desktop, Windows and
   Core project and lock files under a fresh directory preserving layout
   and the shared projects/Directory.Build.props. Point NUGET_PACKAGES and
   NUGET_HTTP_CACHE_PATH at fresh scratch directories. With SDK 10.0.401
   on Windows, run `dotnet restore F10Recorder.Desktop/F10Recorder.Desktop.csproj --locked-mode --force --no-http-cache`
   from that copy twice. Both exited zero (16.02 s empty and 0.96 s warm).
   This exercises the shipped path without any cache service. It does not
   simulate a timeout inside the experimental action.
3. Keep packages warm. In the copied Desktop lock change requested ranges
   from `[12.1.4, )` to `[12.1.3, )` and repeat. Restore the original lock,
   change Desktop package references from 12.1.4 to 12.1.3 instead and
   repeat. Both failed with exit 1 and NU1004. The changed lock also changes
   a hashed input. At 520474a the Windows project warning edit invalidates
   the conservative project hash even though locked Desktop restore still
   passed with the same packages.

## Applicability at 15198e5 and rollback

The timings above belong to the original runs. Comparing d283bf3 with
15198e5, the CI jobs are identical. Commit 6cfb5a5 changed event routing
and concurrency. The SDK policy, shared restore settings, lock files and
project references are unchanged. The warning edit at 520474a changes
the probe hash, so an exact key would need a fresh population even with
the same packages.

The audio changes in d1f643f leave Desktop and WorkerChecks referencing
Windows, which references Core. MigrationTests still references Desktop
and WorkerChecks. The new `tests/PacketMeasurement` tool in ab51f9a
compiles linked sources without package or project references. Neither
the CI jobs nor the probe's project glob include it. These checks support
keeping the existing restore policy without projecting the measured
runner times onto the newer application or event mix.

The trigger and concurrency changes (Refs #138) require no cache setup.
There is no cache action, cache permission, retry or restore bypass to
roll back. To return from the probe to the uncached path, remove its SDK
output, package override, cache steps, rename and second restore. Keep every
original locked restore and its failure status, all-dependency audit and
warnings-as-errors settings, and every build and test. No test retry is
part of this experiment. No selection or release qualification claim follows.
