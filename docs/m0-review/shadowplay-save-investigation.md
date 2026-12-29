# ShadowPlay save investigation

The [24 October investigation and 2 November recheck](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/m0-review/shadowplay-save-investigation.md)
motivated the [indexed reader prototype](../../tests/indexed-reader-prototype.md).
Indexing encoded samples before Save could reduce repeated input probing.
Keep immutable chunks and pin selected bytes through export. Holding a
reader or an index alone cannot prevent overwritten input.

The observed keyframe selection and mux handoff do not establish frame-exact
cuts, safe overwrite behavior, A/V continuity or a latency result for F10.
Verify the exact boundary, timestamps, publication and background resource
costs on the implementation being assessed.
