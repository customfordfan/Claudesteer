// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;
using Track = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.ViewModels.SureTrack;

/// <summary>
/// SureTrack (a row-guidance system for planted rows): passes made from where a job's rows really ran, whichever job
/// of the field the operator chooses (<see cref="UseJob"/>; its strips are kept as it is worked,
/// <see cref="Services.Track.JobStripsService"/>), and single rows recorded by driving. The job's rows are held here,
/// not among the field's lines. It drives the view model through its public members
/// only and holds every SureTrack state itself: a row is a curve recording finished with
/// <see cref="FinishRow"/> as the finish command's parameter, and AutoSteer going on is heard as
/// the view model's property change, the row under the tractor chosen before the GPS cycle is told.
/// <para><b>Thread.</b> Every member runs on the host loop (the web commands, the view model's
/// AutoSteer engage, its property changes). The GPS cycle's result arrives on the pipeline's worker
/// thread and is posted to the host loop before anything is read or changed.</para>
/// </summary>
public sealed class SureTrackController
{
    private readonly MainViewModel _vm;
    private readonly ConfigurationStore _store;
    private readonly IRowSelectionService _rows;
    private readonly Services.Track.JobStripsService _strips;
    private readonly ISureTrackGuidanceService _guidance;
    private readonly IGpsPipelineService _pipeline;
    private readonly IUiDispatcher _host;
    private readonly ILogger<SureTrackController>? _logger;
    private bool _started;
    private bool _recordingRow;
    private bool _picking;
    private JobRows? _job; // the job steered by; replaced whole
    private int _asked;    // counts the choices, so one that comes back from the disk after another is let go

    public SureTrackController(
        MainViewModel vm,
        ConfigurationStore store,
        IRowSelectionService rows,
        Services.Track.JobStripsService strips,
        ISureTrackGuidanceService guidance,
        IGpsPipelineService pipeline,
        IUiDispatcher host,
        ILogger<SureTrackController>? logger = null)
    {
        _vm = vm;
        _store = store;
        _rows = rows;
        _strips = strips;
        _guidance = guidance;
        _pipeline = pipeline;
        _host = host;
        _logger = logger;
    }

    /// <summary>A job's rows as they were when it was chosen.</summary>
    private sealed record JobRows(string TaskName, Track[] Rows);

    /// <summary>The job whose lines are used, "" for none. Any thread.</summary>
    public string JobInUse => System.Threading.Volatile.Read(ref _job)?.TaskName ?? "";

    /// <summary>The rows the passes are made from. Any thread: an array nobody changes.</summary>
    public IReadOnlyList<Track> GuidedRows => System.Threading.Volatile.Read(ref _job)?.Rows ?? Array.Empty<Track>();

    /// <summary>The cross-width guidance (passes over a row set), for the screens.</summary>
    public ISureTrackGuidanceService Guidance => _guidance;

    public void Start()
    {
        if (_started) return;
        _started = true;
        _vm.PropertyChanged += OnViewModelChanged;
        _pipeline.CycleCompleted += OnCycle;
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _pipeline.CycleCompleted -= OnCycle;
        _vm.PropertyChanged -= OnViewModelChanged;
    }

    // ---- Rows ------------------------------------------------------------------------------

    /// <summary>A row recorded by driving: a curve recording whose points make a finite row.</summary>
    public void StartRowRecording()
    {
        _vm.StartCurveRecordingCommand?.Execute(null);
        _recordingRow = _vm.IsRecordingCurve;
        if (_recordingRow) _vm.StatusMessage = "Row: drive along the row, then Finish";
    }

    /// <summary>Whether the curve being recorded is a row (its Finish makes a row, not a curve).</summary>
    public bool IsRecordingRow => _recordingRow && _vm.IsRecordingCurve;

    /// <summary>Finish the row being recorded: the view model ends the recording and hands its points here.</summary>
    public void FinishRowRecording()
    {
        _vm.FinishCurveRecordingCommand?.Execute((Action<List<Vec3>>)FinishRow);
        if (!_vm.IsRecordingCurve) _recordingRow = false;
    }

    private void FinishRow(List<Vec3> points)
    {
        _recordingRow = false;
        var rowPoints = Models.Guidance.CurveProcessing.CalculateHeadings(points);
        var row = Track.FromRow(NextRowName(), rowPoints);
        foreach (var t in _vm.SavedTracks) t.IsActive = false;
        _vm.AddSavedTrack(row);
        _rows.Invalidate();
        _vm.SelectedTrack = row;
        _vm.SaveTracksToFile();
        _vm.StatusMessage = $"Created row with {rowPoints.Count} points: {row.Name}";
        _logger?.LogDebug("[SureTrack] Row recorded: {Name}, {Count} points", row.Name, rowPoints.Count);
    }

    /// <summary>Choose the row (or, with cross-width guidance on, the pass) nearest the tractor.</summary>
    public void SelectNearestRow()
    {
        if (TryNearest(out var track, out var distance, out var what))
        {
            ChangeTrack(track, "SureTrack pass changed");
            _vm.StatusMessage = $"Selected {track.Name} ({distance:F2} m)";
        }
        else _vm.ReportFailure($"No {what} within capture distance");
    }

    public void SetRowSetVisible(string rowSetId, bool visible)
    {
        if (string.IsNullOrWhiteSpace(rowSetId)) return;
        bool changed = false;
        foreach (var t in _vm.SavedTracks)
        {
            if (t.IsRow && string.Equals(t.RowMeta?.RowSetId, rowSetId, StringComparison.Ordinal))
            {
                t.IsVisible = visible;
                changed = true;
            }
        }
        if (!changed) return;
        _rows.Invalidate();
        _vm.OnTrackVisibilityChanged(); // a hidden row being steered stops guidance, and the tracks are saved
    }

    public void DeleteRowSet(string? rowSetId)
    {
        if (string.IsNullOrWhiteSpace(rowSetId)) return;
        var toRemove = _vm.SavedTracks
            .Where(t => t.IsRow && string.Equals(t.RowMeta?.RowSetId, rowSetId, StringComparison.Ordinal))
            .ToList();
        if (toRemove.Count == 0) return;
        if (_vm.SelectedTrack != null && toRemove.Contains(_vm.SelectedTrack)) ChangeTrack(null, "SureTrack row set deleted");
        foreach (var t in toRemove) _vm.SavedTracks.Remove(t);
        _rows.Invalidate();
        _vm.SaveTracksToFile();
        _vm.StatusMessage = $"Deleted {toRemove.Count} SureTrack rows";
    }

    // ---- Cross-width guidance --------------------------------------------------------------

    /// <summary>Use SureTrack Lines: the passes are made from where <paramref name="taskName"/>'s rows ran, and the
    /// nearest is chosen. AutoSteer goes off if it was on another line; the operator puts it on.</summary>
    public async System.Threading.Tasks.Task UseJob(string taskName)
    {
        if (!_vm.IsFieldOpen) { _vm.ReportFailure("Open a field first"); return; }
        if (string.IsNullOrWhiteSpace(taskName)) return;
        int asked = ++_asked;
        var field = _vm.ActiveField;
        try
        {
            var rows = await _strips.LoadRowsAsync(taskName).ConfigureAwait(false);
            await _host.InvokeAsync(() =>
            {
                if (asked == _asked && ReferenceEquals(field, _vm.ActiveField)) GuideBy(new JobRows(taskName, rows.ToArray()));
            }).ConfigureAwait(false);
        }
        catch (Exception ex) { _logger?.LogError(ex, "[SureTrack] No lines from job {Job}", taskName); }
    }

    private void GuideBy(JobRows job)
    {
        var before = _job;
        System.Threading.Volatile.Write(ref _job, job); // before the passes: the web server's thread makes them again from it
        var snap = job.Rows.Length > 0 ? _guidance.Enable(job.Rows) : null;
        if (snap is not { IsEnabled: true, Passes.Count: > 0 })
        {
            _vm.ReportFailure($"No SureTrack lines can be made from {job.TaskName}");
            System.Threading.Volatile.Write(ref _job, before);
            if (before != null) _guidance.Enable(before.Rows); // the ones in use stay
            else _guidance.Disable();
            return;
        }
        _strips.GuidingBy = job.TaskName;
        _vm.IsAutoTrackEnabled = false; // Auto Track picks among the saved tracks, which the passes are not
        ChangeTrack(Nearest() ?? snap.Passes[0].Track, "SureTrack enabled");
        _vm.StatusMessage = $"SureTrack lines from {job.TaskName}: {snap.Passes.Count} passes";
        _logger?.LogInformation("[SureTrack] Lines from job {Job}: {Passes} passes, {Rows} rows",
            job.TaskName, snap.Passes.Count, snap.GuidanceRowCount);
    }

    private Track? Nearest()
    {
        var v = _vm.State.Vehicle;
        return _guidance.FindNearestPass(GuidedRows, new Vec2(v.Easting, v.Northing),
            v.Heading * Math.PI / 180.0, maxCaptureDistanceMeters: 1000.0, maxHeadingDiffDegrees: 89.0)?.Track;
    }

    public void DisableGuidance()
    {
        _asked++; // one still being read is let go too
        if (!_guidance.IsEnabled) return;
        if (_guidance.OwnsTrack(_vm.SelectedTrack)) ChangeTrack(null, "SureTrack disabled");
        LetGo();
        _vm.StatusMessage = "SureTrack lines off";
    }

    private void LetGo()
    {
        _guidance.Reset();
        System.Threading.Volatile.Write(ref _job, null);
        _strips.GuidingBy = null;
    }

    /// <summary>Whether the cross-width passes steer now: on, with one of them chosen or none.</summary>
    public bool OwnsSteering => _guidance.IsEnabled && (_vm.SelectedTrack == null || _guidance.OwnsTrack(_vm.SelectedTrack));

    /// <summary>
    /// A lateral move or the line cycle button while the passes steer: the next pass that way.
    /// <paramref name="right"/> is the driver's right (the pass order runs along the row set, so
    /// driving it the other way round the sides change).
    /// </summary>
    public void StepSide(bool right)
    {
        int delta = right ? 1 : -1;
        if (_vm.SelectedTrack != null && !_vm.State.Guidance.IsHeadingSameWay) delta = -delta;
        StepPass(delta);
    }

    public void StepPass(int delta)
    {
        if (!_guidance.IsEnabled) return;
        var next = _guidance.StepPass(GuidedRows, _vm.SelectedTrack, delta);
        if (next == null) { _vm.ReportFailure("No SureTrack passes available"); return; }
        if (ReferenceEquals(next.Track, _vm.SelectedTrack)) return;
        ChangeTrack(next.Track, "SureTrack pass changed");
        _vm.StatusMessage = $"Active pass: {next.Track.Name}";
    }

    /// <summary>A SureTrack setting or the tool changed: the passes are made again, and the tractor put on the nearest.</summary>
    public void RefreshAfterConfigChange() => PutOnRemadePasses(OwnsSteering, "SureTrack layout updated");

    /// <summary>The passes made again after a change of their rows or settings. With them steering before it
    /// (<paramref name="steered"/>, asked before the change: the web server's thread may make them again first) and the
    /// pass chosen no longer one of them, the nearest is chosen, AutoSteer off first (<see cref="ChangeTrack"/>); with
    /// none left, none is.</summary>
    private void PutOnRemadePasses(bool steered, string why)
    {
        if (!_guidance.IsEnabled) return;
        var snap = _guidance.Refresh(GuidedRows);
        if (!steered) return;
        if (!snap.IsEnabled || snap.Passes.Count == 0) { ChangeTrack(null, why); return; }
        if (_guidance.OwnsTrack(_vm.SelectedTrack)) return;
        ChangeTrack(Nearest() ?? snap.Passes[0].Track, why);
    }

    // ---- Hooks -----------------------------------------------------------------------------

    /// <summary>
    /// Before AutoSteer goes on, with *Select the nearest row* on: the row (or pass) under the
    /// tractor is chosen, and with none within the capture distance AutoSteer does not go on.
    /// </summary>
    /// <summary>The screen's AutoSteer button, before the view model checks there is a line: with rows and
    /// none chosen yet, the row under the tractor is chosen, or false once the operator is told why not.</summary>
    public bool PrepareEngage() => BeforeEngage();

    private bool BeforeEngage()
    {
        if (_vm.IsContourModeOn || !_store.Guidance.IsAutoSelectRowEnabled) return true;
        var selected = _vm.SelectedTrack;
        bool rowsSteer = OwnsSteering
            || (selected?.IsRow == true)
            || (selected == null && _vm.SavedTracks.Any(t => t.IsRow && t.IsVisible && t.Points.Count >= 2));
        if (!rowsSteer) return true;
        if (!TryNearest(out var track, out _, out var what))
        {
            _vm.ReportFailure($"AutoSteer not available - no {what} within capture distance");
            return false;
        }
        if (!ReferenceEquals(selected, track)) _vm.SelectedTrack = track;
        return true;
    }

    private void OnCycle(Models.State.GpsCycleResult result) => _host.Post(AfterCycle);

    private void AfterCycle()
    {
        if (!_started) return;
        // With the passes steering and AutoSteer off, the chosen pass follows the tractor (the
        // nearest within the capture distance, or the implement's width if that is wider).
        if (!_guidance.IsEnabled || _vm.IsAutoSteerEngaged || !_guidance.OwnsTrack(_vm.SelectedTrack)
            || !_store.Guidance.IsAutoSelectRowEnabled) return;
        if (_vm.IsAutoTrackEnabled) _vm.IsAutoTrackEnabled = false;
        var v = _vm.State.Vehicle;
        var found = _guidance.FindNearestPass(GuidedRows, new Vec2(v.Easting, v.Northing),
            v.Heading * Math.PI / 180.0,
            Math.Max(_store.Guidance.RowCaptureDistance, _store.ActualToolWidth),
            _store.Guidance.RowCaptureHeadingDegrees);
        if (found is { } f && !ReferenceEquals(f.Track, _vm.SelectedTrack)) _vm.SelectedTrack = f.Track;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsRecordingCurve) && !_vm.IsRecordingCurve) _recordingRow = false;
        if (e.PropertyName == nameof(MainViewModel.IsAutoSteerEngaged) && _vm.IsAutoSteerEngaged && !_picking)
        {
            // AutoSteer just went on (any door: a screen, the steer switch, a hotkey): the row under the tractor
            // is chosen now, before the view model tells the GPS cycle, or AutoSteer goes off again with why.
            _picking = true;
            try { if (!BeforeEngage()) _vm.ToggleAutoSteerCommand?.Execute("SureTrack: no row within capture distance"); }
            finally { _picking = false; }
            return;
        }
        if (e.PropertyName != nameof(MainViewModel.IsFieldOpen) || _vm.IsFieldOpen) return;
        // The field closed: its rows went with it.
        LetGo();
        _rows.Invalidate();
    }

    // ---- Helpers ---------------------------------------------------------------------------

    private bool TryNearest(out Track track, out double distance, out string what)
    {
        var v = _vm.State.Vehicle;
        var pivot = new Vec2(v.Easting, v.Northing);
        double heading = v.Heading * Math.PI / 180.0;
        var match = _guidance.IsEnabled
            ? _guidance.FindNearestPass(GuidedRows, pivot, heading,
                _store.Guidance.RowCaptureDistance, _store.Guidance.RowCaptureHeadingDegrees)
            : _rows.FindNearestRow(_vm.SavedTracks, pivot, heading,
                _store.Guidance.RowCaptureDistance, _store.Guidance.RowCaptureHeadingDegrees);
        what = _guidance.IsEnabled ? "SureTrack pass" : "row";
        track = match?.Track!;
        distance = match?.DistanceMeters ?? double.NaN;
        return match != null;
    }

    /// <summary>Another track chosen by SureTrack: AutoSteer goes off first, so the tractor never swings onto it by itself.</summary>
    private void ChangeTrack(Track? track, string why)
    {
        if (ReferenceEquals(track, _vm.SelectedTrack)) return;
        if (_vm.IsAutoSteerEngaged) _vm.ToggleAutoSteerCommand?.Execute(why);
        _vm.SelectedTrack = track;
    }

    private string NextRowName()
    {
        int n = 1;
        while (_vm.SavedTracks.Any(t => string.Equals(t.Name, Name(n), StringComparison.OrdinalIgnoreCase))) n++;
        return Name(n);
        static string Name(int i) => string.Create(CultureInfo.InvariantCulture, $"Row {i}");
    }
}
