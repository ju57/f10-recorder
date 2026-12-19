# Offline CI result comparison

Refs #144. Run from a trusted checkout root with Python 3.11+ and Git.

    python -I -B -m unittest discover -s tools/ci-observer -v

Call observe(revision, current, page, local_classifier, status, conclusion, reported)
as in [the fixtures](test_observe.py). Only the independent verdict and the two
observed legacy results (Ubuntu, Windows) are compared. None means unavailable, including an absent gate.
Ready describes context naming only. Even unanimous success grants no authority.
An overall failure can come from either side. Preserve it separately. Codex
review stays independently required. No workflow consumes this module.

## Collector boundary

The callbacks model trusted inputs offline. A future collector would run after
completion from reviewed default-branch code with read-only metadata access.
Never check out or execute PR content, consume candidate artifacts as authority,
or grant a token to the observed tree. Require ju57/f10-recorder, the CI workflow
ID and path, its actual reviewed workflow blob, and an authenticated event snapshot.
Bind run ID and attempt, status and conclusion, ref, action, original draft and
full-ci label state, base and head, and the tested merge SHA with ordered parents
base and head. For main use before and after, for tag and dispatch repeat the
tested SHA as base and head. Reject missing provenance. Jobs alone cannot
establish event action, label history, final reported selection or merge identity.

Read all pages from /repos/ju57/f10-recorder/actions/runs/{run}/attempts/{attempt}/jobs
with page(run, attempt, number) returning total_count and jobs. Never mix attempts
or fill partial reruns from earlier successes. Raise ValueError on transport or
provenance errors. Supply reported from the final route selection for that same
attempt, never the shadow proposal. Recompute from complete local Git history
using the trusted classifier matching the base. Finally current() must reconstruct
the latest applicable revision independently, including superseding events on
the same head and changes to base, merge, draft or labels. This is a point-in-time
comparison. Missing evidence cannot justify rollout.

Rollback consists of removing this directory. The workflow, command inventory,
shadow pins, both protected contexts and review policy are untouched. Hosted
collection, negative hosted cases and protection migration remain separate work.
