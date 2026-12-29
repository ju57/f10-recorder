# Replay precision prototype

The [24 October command review](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/m0-review/precision-command-review.md) explains why seeking or a
concat inpoint cannot by itself establish an independently decodable
arbitrary-frame cut during stream copy. Use the
[prototype measurements](../../tests/precision-export-prototype.md)
to distinguish candidate recipes from executed trials.

The tagged concat parser marks `option` as `NEEDS_FILE | NEEDS_UNSAFE` and rejects it with safe mode enabled. The controlled prototype's `-safe 0` on its own generated absolute-path manifest is therefore not directly transferable to production's `-safe 1` path. Any implementation must separately enforce generated-manifest ownership, canonical contained filenames, immutable pinned inputs, an exact option/value allowlist and local-file-only protocol access. Do not accept arbitrary manifests/options or globally remove production checks to copy the timing configuration. [Concat syntax/parser, lines 428 and 468–470](https://raw.githubusercontent.com/FFmpeg/FFmpeg/n9.0.2/libavformat/concatdec.c).
