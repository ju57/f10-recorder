# Separate replay storage compatibility from measurement provenance

Whole assembly hashes invalidate costly replay measurements after unrelated edits, while a manual version alone can miss changes to storage demand. Use a common compatibility check across replay calibration routes that combines an automatically derived identity of storage-relevant behavior with an explicit contract version. Preserve the original receipt and exact measured build, including for historical evidence, and refuse reuse when equivalence cannot be verified.

## Consequences

Isolate the components that govern capture growth, shutdown and export demand. Include their relevant dependencies in the compatibility decision. An uncertain dependency blocks reuse. If only export changes and independence is proven, repeat export measurements from verified retained inputs, preserving training and held-out roles.

Validate historical evidence under its original rules. A signature or frozen authorization naming a specific consumer still requires valid authority for the new consumer. Diagnostics should distinguish reuse, incompatible evidence, missing proof and insufficient free space, and identify the action needed.

Each receipt format retains its own integrity, authority and applicability requirements. The worker must still check live capacity and reservations on each affected volume under the [storage admission rules](../storage-admission.md). Reuse gives no performance or release qualification to the consuming build.
