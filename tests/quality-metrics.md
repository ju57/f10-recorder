# Advisory C# report

Run from a clean checkout with Git history, Python 3 and the [pinned SDK](../global.json).
On full runs the last step of the [Portable suite](../.github/workflows/ci.yml) runs these
commands and logs elapsed time. Compare the SHA-256 of the UTF-8 report
with LF endings on the same checkout. Check the checkout SHA separately.
A broken tool or failed fixture fails the step. No metric has a pass threshold.

```sh
dotnet build tests/Metrics -c Release
python3 -B -m unittest discover -s tests -p test_quality_metrics.py -v
python3 -B tests/quality_metrics.py
```

## Reading the counts

- As in [#113](https://github.com/ju57/f10-recorder/issues/113), use tracked
  physical Compile paths from ordinary Release MSBuild evaluation under
  projects/. Exclude generated outputs and standalone test tools. Each
  consuming project includes linked files. Unique counts each path once.
  Core, Desktop and Windows are product. The remaining projects are checks.
- Divide nullable and format scope by the files column. Nullable counts the
  [lint](lint_csharp.py) convention of a first-line enable with no later
  directive. Format scope counts paths subject to mandatory whitespace
  checks since be2a00d. Read the lint result separately for compliance.
- Suppressions count pragma warning disable directives and attributes
  spelled SuppressMessage or UnconditionalSuppressMessage with optional
  Attribute suffix. This syntax scan cannot resolve aliases or policy settings.
  [Baseline](Guards/baseline.txt) counts accepted instances by rule and
  source path, including any suppression entries. These can overlap. Only
  the product guards validate actual matches. Missing baseline means unavailable.
- Obsolete means deprecated direct NuGet package versions. List explicit
  IDs and versions, deduplicating identical pairs across projects. Zero
  references means an empty denominator. Deprecation metadata is unavailable
  offline. Lock files establish versions only. No transitive audit here.
- Project line and branch coverage are unavailable until instrumented
  project runs exist. The [#118 pilot](https://github.com/ju57/f10-recorder/blob/c14c84d9ab42cdc4e1fb866d4a3d6a86daad44a1/docs/research/core-test-pilot.md)
  measured 7/8 lines and 7/8 branches for one isolated class at 1412cde.
  Do not assign those ratios to Core.

## Hotspots

The SDK Roslyn parser uses default symbols for consistent comparisons.
Conditional variants, constructors, accessors and top-level statements are
outside this measure. Count ordinary method declarations with bodies,
including nested lambda and local function code in their enclosing method.
Show each maximum with its first example in path and source order.

- Nesting counts enclosing if, for, foreach, while, do, catch, switch
  statements and ternaries including the current node. Else-if adds depth.
- Complexity estimates decisions as one plus those constructs except switch
  statements, plus each switch label, switch expression arm and short-circuit
  AND or OR. This is a syntax heuristic. Review the actual control flow.
- Lines span the declaration including attributes through its last token,
  inclusive. Parameters count declared arguments including extension receivers.

On the 280794d product tree, Windows ReplayCache.SaveAsync spans 796 lines
with complexity 202 and nesting 5. RecorderWorker.Run has 10 parameters.
Use these examples for review, without inferring defects or runtime cost.
