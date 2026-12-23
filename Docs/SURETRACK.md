# SureTrack

**Rows recorded at planting, steered after.** The rows a planter puts down are recorded and steered again by every later implement (fork only; from T's GeminiSteer
fork, 21 Dec 2026: a feature like John Deere's AutoPath; called AutoPath here too until T renamed it SureTrack, 23 Dec 2026). **A row** is a track of its own type (`TrackType.Row`, 512,
`Track.IsRow`, `Track.RowMeta`: its row set, row spacing, the pass and the place across it it was recorded on;
`trackType` 512 and `rowSetId` ... in `field.geojson`, Docs/FIELD_FILE_FORMATS.md): open, finite, driven as it lies, with
no offset passes, nudge or U-turn (`IsActiveTrackClosed` counts it). **Recorded** two ways: *Row* in the quick-line
buttons (`track.recordRow`) is a curve recording whose Finish makes one row (`track.finishCurve` routed to
`SureTrackController.FinishRowRecording`, 2 points enough); the Tracks dialog's row bar records every row of the
implement while its sections are on (`SureTrackRecorderService`: one row per row unit at the tool's row spacing, sampled
after each GPS cycle). **Chosen**: with *auto-select row* on, the row nearest the tractor within the capture distance and
heading (`RowSelectionService`, `track.selectNearestRow`), also as AutoSteer goes on (the screen's button,
`SureTrackController.PrepareEngage`, and any engage by the view model's property change; none in reach takes AutoSteer
off and says so). **Steered across the width** (`SureTrackGuidanceService`, Phase 4): the row sets are put side by side
across the field, the seams between two planter passes (the guess rows) are found, and passes centred for the implement
in use are made (a 12-row combine over 24-row corn), with the alignment, a shift across and stepping pass by pass
(`suretrack.*`, the lateral and cycle buttons while its passes steer, `OwnsSteering`), drawn on the map
(`drawSureTrackGuidanceSk`) from the Scene's tail and set from the Config frame's tail (`SureTrackFrameTests`). The view
model holds none of it: `SureTrackController` (`ViewModels/SureTrack`, registered in `BackendServices`, started and stopped
by `WebBackend`) drives it through the view model's public members, and the finish command takes the row's maker as its
parameter. GeminiSteer's own passive implement steering was not brought. Tests: `SureTrackGuidanceTests`,
`SureTrackRecorderTests`, `FiniteRowPathTests`, `SureTrackFrameTests` (RemoteServer).

**Saved rows are offered when a field opens, and the screen is kept small** (fork only; T, 23 Dec 2026). A field that opens
with shown rows asks "Autoguide Lines Available - Use them?" (`SureTrackController.Ask`, joined to the view model's
confirmation dialog in `WebBackend`; asked once the field has finished opening and no other dialog is shown, never while
AutoSteer steers). *Use them* turns the passes on (`EnableGuidance`) with the closest pass chosen, no distance limit;
*Not now* leaves them to the Tracks screen. Finding the closest line needs no setting: *Auto-select row* is on by default
(`GuidanceConfig.IsAutoSelectRowEnabled`), and the Tracks screen no longer shows it, the capture distance and heading, the
row-set list, Nearest Row, Align, Avoid guess, Guess lines, Shift, Rows or From Tool (their settings keep their
defaults and stay in the files). The number of rows is made from the implement's width and the row spacing as a recording
starts. What is left on the screen: the line list, Record SureTrack and Guide SureTrack; the pass arrows and the pass status went too (the closest pass is always chosen by itself). The row spacing is the implement's: Tool › Offset, *Crop row spacing*, in metres or feet as the units are set (`suretrack.rowSpacing`). Tests: `SureTrackOfferTests`.
