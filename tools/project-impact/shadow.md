# Historical CI suite predictions

Refs #176 and #143. This experiment ended without enabling exclusions.
The [event rules](../../docs/ci-events.md) determine which checks run.
The [offline graph](README.md) remains available to the
[local verification planner](../verification-plan/README.md).

The [original report at 9ba3467](https://github.com/ju57/f10-recorder/blob/9ba34672044c20cdaa474b27002924aa0e6f0e53/tools/project-impact/shadow.md)
records the suite map, coverage assumptions and historical samples.
The reporter compared both ends of each range and combined their impact.
It always retained portable checks and Desktop, and could suggest omitting
Worker only when no affected project required it. Uncertainty kept all suites.
The proposal never selected jobs.

## Evidence and limits

The following full runs passed. Each PR head had the tree of its squash.
Times are suite runner seconds from job start to completion, excluding queue,
routing and gates. The proposal column comes from offline replay.

| PR and run | Base to head | Paths | Portable | Windows before split or desktop + worker | Shadow result |
| --- | --- | ---: | ---: | --- | --- |
| [198](https://github.com/ju57/f10-recorder/actions/runs/50268895291) | 96623df to b07508d | 2 | 95 | 381 | Full, addition |
| [199](https://github.com/ju57/f10-recorder/actions/runs/50272326702) | 0f8c2af to 628ce09 | 33 | 72 | 364 | Full, earlier workflow |
| [200](https://github.com/ju57/f10-recorder/actions/runs/50276324873) | 712db85 to bf20d8e | 14 | 78 | 389 | Full, earlier workflow |
| [201](https://github.com/ju57/f10-recorder/actions/runs/50279980828) | 7ab0d58 to 414d173 | 4 | 83 | 167 + 222 | Full, allocation change |
| [202](https://github.com/ju57/f10-recorder/actions/runs/50282619723) | 361fecb to fbda377 | 7 | 95 | 305 + 247 | Full, mixed fixtures |

All 12 suite jobs were retained across five PRs, totalling 2,498 runner
seconds. None failed, so these runs cannot establish failure sensitivity.
The [profile checks](https://github.com/ju57/f10-recorder/actions/runs/50293925229)
and [exception audit](https://github.com/ju57/f10-recorder/actions/runs/50296623635)
also passed with all groups retained on replay. The code-only prefix of
#203 (`87d14c3` to `85b2488`) suggested omitting Worker offline, but the
complete PR added a report and retained every group.

The [controlled #209 comparison](https://github.com/ju57/f10-recorder/issues/176#issuecomment-7869755692)
replayed a formatting change from #200. Worker was proposed for omission
and passed in 250 seconds. All three groups ran. Actual savings were zero.
This single artificial case did not establish representative benefit, the
30% target or independence from runtime dependencies.

The [historical failure fixtures](https://github.com/ju57/f10-recorder/blob/9ba34672044c20cdaa474b27002924aa0e6f0e53/tools/project-impact/test_shadow.py)
used a compiler error directive as data in Desktop, linked audio and linked
MP4 files. The map retained every affected build in all three cases. It did
not compile the broken trees. Mixed changes and a two-range union retained
Worker. An earlier wrapper edit could invalidate later Desktop predictions,
so #211 pinned 125 script inputs. Retiring the prediction removes that
maintenance cost. The [routing tests](../../.github/scripts/test_ci_routing.py)
check actual selection without prediction files, including untrusted reports.

## Rollback

Use `full-ci` to force all suites on a PR. Removing the label re-evaluates
the event. Manual dispatch and tags also run full verification. To restore
the previous reporting behavior, revert only the simplification through a
reviewed PR, reconciling later changes to the workflow, tests and observer.
The label cannot restore removed code.
