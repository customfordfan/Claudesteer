# AutoPath

**Rows recorded at planting, steered after.** The rows a planter puts down are recorded and steered again by every later implement (fork only; from T's GeminiSteer
fork, 21 Dec 2026: a John Deere AutoPath-like feature). **A row** is a track of its own type (`TrackType.Row`, 512,
`Track.IsRow`, `Track.RowMeta`: its row set, row spacing, the pass and the place across it it was recorded on;
`trackType` 512 and `rowSetId` ... in `field.geojson`, Docs/FIELD_FILE_FORMATS.md): open, finite, driven as it lies, with
no offset passes, nudge or U-turn (`IsActiveTrackClosed` counts it). **Recorded** two ways: *Row* in the quick-line
buttons (`track.recordRow`) is a curve recording whose Finish makes one row (`track.finishCurve` routed to
`AutoPathController.FinishRowRecording`, 2 points enough); the Tracks dialog's row bar records every row of the
implement while its sections are on (`AutoPathRecorderService`: one row per row of the implement, sampled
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

**The implement's rows are its sections'** (`ImplementRows` in Models): there is no row count and no row spacing to set.
Tool › Sections › *Rows per section* (`ToolConfig.RowsPerSection`, `tool.rowsPerSection`, 1 to 48, 1 by default, saved
with the tool profile as `rowsPerSection`, last in the Config frame) says how many rows one section works, for a planter
whose clutch drives several; zones can't say it, as they only group sections for the zone buttons and the switch box, and
each section still goes on and off by itself. A row recorded lies evenly in its own section's width
(`SectionControlState.PositionLeft` and `PositionRight`, so sections of other widths and the implement's offset are in
it, and `WorkSideShift`) and is recorded while that section is on. The row set keeps the mean spacing. **Steering along
them** takes as many recorded rows as the implement in use is wide (`ConfigurationStore.ActualToolWidth` over the
recorded rows' own spacing, `ImplementRows.Covered`), so a sprayer or a header needs no rows of its own set; rows
recorded one by one carry no spacing, and it is measured between them (`AutoPathGuidanceService.MeasuredSpacing`). The
page shows the count and the spacing (Tool › Sections and the Tracks dialog's AutoPath bar, `implementRowsText`). A tool
profile's `autoPathRowCount` and `autoPathRowSpacing` from before are left unread.
