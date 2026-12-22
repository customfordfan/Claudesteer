# AutoPath

**Rows recorded at planting, steered after.** The rows a planter puts down are recorded and steered again by every later implement (fork only; from T's GeminiSteer
fork, 21 Dec 2026: a John Deere AutoPath-like feature). **A row** is a track of its own type (`TrackType.Row`, 512,
`Track.IsRow`, `Track.RowMeta`: its row set, row spacing, the pass and the place across it it was recorded on;
`trackType` 512 and `rowSetId` ... in `field.geojson`, Docs/FIELD_FILE_FORMATS.md): open, finite, driven as it lies, with
no offset passes, nudge or U-turn (`IsActiveTrackClosed` counts it). **Recorded** two ways: *Row* in the quick-line
buttons (`track.recordRow`) is a curve recording whose Finish makes one row (`track.finishCurve` routed to
`AutoPathController.FinishRowRecording`, 2 points enough); the Tracks dialog's row bar records every row of the
implement while its sections are on (`AutoPathRecorderService`: one row per row unit at the tool's row spacing, sampled
after each GPS cycle). **Chosen**: with *auto-select row* on, the row nearest the tractor within the capture distance and
heading (`RowSelectionService`, `track.selectNearestRow`), also as AutoSteer goes on (the screen's button,
`AutoPathController.PrepareEngage`, and any engage by the view model's property change; none in reach takes AutoSteer
off and says so). **Steered across the width** (`AutoPathGuidanceService`, Phase 4): the row sets are put side by side
across the field, the seams between two planter passes (the guess rows) are found, and passes centred for the implement
in use are made (a 12-row combine over 24-row corn), with the alignment, a shift across and stepping pass by pass
(`autopath.*`, the lateral and cycle buttons while its passes steer, `OwnsSteering`), drawn on the map
(`drawAutoPathGuidanceSk`) from the Scene's tail and set from the Config frame's tail (`AutoPathFrameTests`). The view
model holds none of it: `AutoPathController` (`ViewModels/AutoPath`, registered in `BackendServices`, started and stopped
by `WebBackend`) drives it through the view model's public members, and the finish command takes the row's maker as its
parameter. GeminiSteer's own passive implement steering was not brought. Tests: `AutoPathGuidanceTests`,
`AutoPathRecorderTests`, `FiniteRowPathTests`, `AutoPathFrameTests` (RemoteServer).
