# F10 Recorder

F10 Recorder keeps recent local footage available for replay saves. These terms describe the product vocabulary, including planned features. See the [README](README.md) for current behavior and the [beta specification](docs/beta-spec.md) for requirements.

## Language

### Profiles and settings

**Recording profile**:
A set of recording preferences and associated local recorder state, including its **rolling replay cache**. Default and custom profiles have the same meaning.
_Avoid_: FFmpeg installation

**Recorder worker**:
The part of F10 responsible for recording and saving footage for a **recording profile**, independent of whether the controls are open.
_Avoid_: Settings window

**Notification host**:
A separate Windows process for showing a passive, fixed warning when a selected window becomes unavailable. The [fullscreen design](docs/architecture.md#fullscreen-notification-host) keeps recording and interactive controls in their existing processes.

**Profile ownership**:
The exclusive right of one **recorder worker** to manage a **recording profile** and its **rolling replay cache**.
_Avoid_: UI ownership

**Managed recording engine**:
The approved FFmpeg dependency maintained by F10 Recorder, separate from **recording profiles** and external FFmpeg installations.
_Avoid_: Discovered FFmpeg, system FFmpeg

**Applied settings**:
The choices currently in effect for the **recorder worker**.
_Avoid_: Last saved preferences

**Pending settings**:
Saved choices awaiting application, for example a change that must wait for recording resources to become available.
_Avoid_: Unsaved edits

### Capture and audio

**Capture source**:
The display or individual window selected for recording. In whole-display capture, changing the foreground application leaves the source unchanged.
_Avoid_: Foreground app

**Selected-window capture**:
Recording restricted to the chosen window for its lifetime. Loss of that window leaves the source unavailable even if another window has the same title.
_Avoid_: Desktop fallback

**Capture session**:
A continuous recording period whose footage shares one timeline. Resuming replay creates a fresh session even when the **capture source** is unchanged.
_Avoid_: Application session

**Stale frame**:
An earlier image presented as current footage after the source has moved on. A genuinely static scene can look identical across fresh frames.
_Avoid_: Any repeated image

**Displayed presentation**:
The visible shape and framing of a **capture source** on the selected display, including stretching or aspect-ratio borders.
_Avoid_: Raw render proportions

**Recording canvas**:
The fixed output dimensions for a session, within which the **displayed presentation** fits as the source changes size.
_Avoid_: Current window size

**Acquisition clock**:
The shared time reference for when audio and video were captured in a **capture session**.
_Avoid_: Export progress

**Audio track layout**:
The arrangement of audio in a recording. Mixed combines contributions into one track, while separate assigns system audio to track one and microphone audio to track two.
_Avoid_: Audio device selection, stereo channels

**Known silence**:
An interval with a confirmed reason for silence, such as a muted microphone. Missing or corrupt audio alone cannot establish that reason.
_Avoid_: Missing packets

**Manual recording**:
A recording explicitly started and stopped by the user, independent of the replay retention duration.
_Avoid_: Long replay

**Recovery**:
Salvage of usable footage from an unfinished **manual recording**. Disjoint intervals represent separate clips.
_Avoid_: Resume recording

### Game display settings and Windows presentation

**Windowed**:
A game setting that puts the game in a desktop window, usually with a title bar and visible borders.

**Borderless fullscreen**:
A game window that covers the display without a title bar or borders. Games also call this “Borderless”, “Fullscreen Windowed” or “Windowed Fullscreen”.

**Fullscreen (game setting)**:
A menu choice that fills the display. Even when the menu says “Exclusive Fullscreen”, the actual **presentation mode** can vary.

**Presentation mode**:
How a game frame reaches the display. This can change while the game setting and **displayed presentation** stay the same.

**Composed presentation**:
A **presentation mode** in which Windows combines the game image with the desktop. Both **windowed** and **borderless fullscreen** games can use it.

**Independent Flip**:
A **presentation mode** in which the display reads frames directly from the game without the game taking exclusive ownership of the display.

**Exclusive fullscreen (FSE)**:
A state in which the game has sole control of the display output. F10 uses “genuine exclusive fullscreen” and “traditional fullscreen” for this state.

**Legacy Flip**:
A **presentation mode** in which the game owns the display output and switches which image buffer the display reads. A `Hardware: Legacy Flip` event is evidence that the game process used **exclusive fullscreen** at that moment.

**Fullscreen Optimizations**:
A Windows feature that can run a game requesting **exclusive fullscreen** in an optimized **borderless fullscreen** window instead.

### Replay history and boundaries

**Rolling replay cache**:
Temporary storage for recent footage from which replay saves draw their inputs. Saving a replay leaves the history available for overlapping saves.
_Avoid_: Recordings library

**Completed segment**:
An independently decodable, finished piece of recorded history eligible for replay selection.
_Avoid_: In-progress segment

**Replay cutoff**:
The end boundary for a replay on its **capture session** timeline, determined by the original request and bounded by the end of acquisition.
_Avoid_: Export start time

**Full replay**:
Available rolling history ending at the **replay cutoff**, limited by the configured replay duration. Successive files may overlap.
_Avoid_: Buffer dump

**Warm-up save**:
A replay saved while less continuous history is available than the configured duration. Its length reflects the footage actually available.
_Avoid_: Padded replay

**Replay checkpoint**:
The endpoint of the most recent successfully published replay in a **capture session**, regardless of the replay policy used.
_Avoid_: Last button press

**New-footage replay**:
Retained footage after the **replay checkpoint** up to the **replay cutoff**. Without a checkpoint in that **capture session**, the available rolling history applies.
_Avoid_: Incremental recording

### Experiment coordination

**Host turn**:
Exclusive use of a shared host by one executor for one bounded attempt until the coordinator records release.
_Avoid_: Recording permission

**Turn receipt**:
An expiring, single-use record binding a confirmed **host turn** to its executor, output, scenario and reviewed build.
_Avoid_: Plan approval

**Independent experiment plan review**:
A read-only assessment of the need, method, acceptance criteria and safeguards for an experiment.
_Avoid_: Implementation code review, recording consent

### Save lifecycle

**Functional verification**:
Evidence that a specific behavior works under stated conditions. A bounded worker or Desktop check can establish a functional claim.
_Avoid_: Qualification from a short run

**Qualification**:
Evidence of compliance under the prescribed operating conditions, measurements and acceptance criteria for a claim.
_Avoid_: Any test using production components

**Replay storage calibration**:
Measurements of the space needed to capture replay history, stop recording and save a replay under specific conditions.
_Avoid_: Performance qualification

**Storage compatibility**:
The assurance that a **replay storage calibration** still applies to another recorder build under the same conditions. Each operation still requires **storage admission**.
_Avoid_: Identical builds

**Measurement provenance**:
The record of which recorder build, conditions and observations produced a **replay storage calibration**. Reusing the calibration preserves that record.
_Avoid_: Current recorder version

**Export revalidation**:
Repeating the space measurements for saving a replay from preserved inputs when the original capture and shutdown measurements still apply.
_Avoid_: New capture

**Storage admission**:
The decision whether a proposed operation fits alongside existing storage commitments while preserving required free space on each affected volume.
_Avoid_: Free space on the destination alone

**Replay save availability**:
The **recorder worker**’s latest assessment of whether a new replay request can start or join the queue. An available slot can fill or **storage admission** can fail before the worker accepts the request.
_Avoid_: Guaranteed acceptance, reserved slot

**Accepted replay save**:
A request the **recorder worker** has taken responsibility for, whether waiting or exporting. Its eventual result can be saved, failed, canceled or skipped.
_Avoid_: Saved clip, save notification

**Skipped: no new footage**:
The result when a queued **new-footage replay** resolves to less than one second after earlier saves finish and the worker confirms release of the skipped request's resources. No file is published and the **replay checkpoint** stays unchanged.
_Avoid_: Export failure

**Publication**:
The point at which a valid, closed recording becomes the final saved file. A late cancellation or notification failure leaves a published replay saved.
_Avoid_: Request acknowledgement, temporary output

**Replay save latency**:
Elapsed time from the original request to **publication** of a playable replay, including any queue wait. Queue wait is also reported separately.
_Avoid_: Export duration, time to first feedback

**Session retirement**:
The end of admission for a **capture session**, with its resources retained until outstanding saves finish. Stopping acquisition alone can leave history available for new requests.
_Avoid_: Pause replay
