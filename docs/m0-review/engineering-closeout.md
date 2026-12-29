# M0 engineering closeout

On 25 October 2026 Q158 accepted the [beta specification](../beta-spec.md)
and assigned the open engineering gates in [issue #10](https://github.com/ju57/f10-recorder/issues/10).
The [full planning review](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/m0-review/engineering-closeout.md) records the original proposals
against the October snapshot. The table shows what remained to be proven
at that point.

| Research stream | Detailed report | Main conclusion |
| --- | --- | --- |
| Capture, presentation, overlay, FPS | [Capture research](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/m0-review/engineering-capture.md) | Keep explicit display/window intent. Normalize verified displayed presentation before Q157's fixed canvas. Clean NVIDIA coexistence and true exclusive-fullscreen visibility need bounded native evidence. |
| Replay, manual, audio, storage, recovery | [Engine research](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/m0-review/engineering-engine.md) | Replace segment-boundary approximation with a proven precise export strategy. Introduce durable worker-owned requests, timelines and reservations. Encoder sharing needs a measured comparison. |
| Installer, engine provenance, signing | [Release research](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/m0-review/engineering-release.md) | Freeze exact candidate inputs and offline per-user package design. Engine-path parity, corresponding source and Foundation approval are not established. |
| Migration, settings and qualification | This report | Version preferences/runtime state separately, preserve valid old values, make desired/applied generations explicit and freeze evidence plans before trials. |

For later observations see [capture feasibility](../research/capture-presentation.md)
and [concurrent recording](../research/manual-replay-encoding.md).
The [fullscreen amendment](../beta-spec.md#fullscreen-coverage) supersedes
the original release scope. Planning approval alone grants no permission
to run, install, sign or publish anything.
