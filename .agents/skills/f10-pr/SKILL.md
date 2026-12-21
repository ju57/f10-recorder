---
name: f10-pr
description: Draft or refresh a ju57/f10-recorder pull request body from the issue, diff, evidence and review results. Use for all F10 PRs including investigations, documentation and epic consolidation.
---

# F10 pull requests

Adapted from Matt Pocock's PR skill, which credits Dex Horthy's [Show Me](https://github.com/humanlayer/skills/blob/main/plugins/show-me/skills/show-me/SKILL.md). Use this F10 format directly. Writing a body grants no publication, recording or merge authority.

Read the owning issue and comments when applicable, the current base-to-head diff, available reports and actual review and check results. Follow the repository's `docs/agents/issue-tracker.md` and `GLOSSARY.md`. Write for a maintainer skimming GitHub. Use short paragraphs, linked artifacts and concrete bullets. Keep implementation details only where they explain the outcome or risk.

When other PRs compete for main, follow [final integration](../../../docs/agents/issue-tracker.md#final-integration) before the last base refresh and merge request.

Start with **Refs #N** as a plain line for the owning issue. Use one line per verified owning issue. Omit the line for genuinely untracked work. Never infer ownership from examples, dependencies or PR numbers. Avoid automatic closure keywords.

Use these five level-two headings in order. Replace all prompts with actual information.

## Summary

Lead with one or two sentences explaining the outcome and who it affects. Keep the smallest useful visual beside the explanation. Use a short diff for a change, a tree for structure, or a call sequence for behavior. Keep the outcome here without a separate Outcome heading.

## Acceptance

Map each agreed criterion to the delivered behavior or linked report in a short bullet. Call out partial work, limits and remaining dependencies. Use the requested outcomes when there is no ticket. Keep release qualification separate.

## Evidence

Pair **Before** and **After** observations on the same scenario. Show the failure and the corrected result, a measured comparison, a relevant visual or a linked report. For investigations contrast the initial unknown with the supported finding. State when evidence is missing. Keep sensitive data and local machine paths out of GitHub.

## Verification

Record checks run, results and limits. Follow the [review procedure](../../../docs/agents/issue-tracker.md#review-before-merge) for reviewer identities, separate results, revision and finding resolution. Distinguish local checks from hosted CI and GitHub Codex review. Refresh stale results after a push and label pending checks explicitly.

## Merge Danger

- **Door** — One-way or two-way. Explain rollback and any effects a revert cannot undo.
- **Blast Radius** — Name the affected component or users and the concrete failure risk.

Before publishing, check the references, links, head and claims against the source material. Preserve unrelated maintainer edits when refreshing a body.
