// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Track;

namespace AgOpenWeb.ViewModels.SureTrack;

/// <summary>
/// SureTrack in the "show all lines" view (fork only). A planter leaves a line for every row, but what is driven is the
/// pass over them, which is in no list of the field's: the view gets the passes in place of their rows, those guiding
/// now and, with guidance off or on other rows, those it would make for the implement in use. One picked turns the
/// guidance on if need be and is the pass chosen.
///
/// <para><b>Thread.</b> The host loop's: built and picked from web commands posted there.</para>
/// </summary>
public sealed class SureTrackLineList
{
    /// <summary>One pass in the view. <paramref name="Index"/> is below 0, so it is never a place in the field's list.</summary>
    public sealed record Line(int Index, Track Track, bool Visible, bool Active);

    /// <summary>The passes, and the places in the field's list of the rows they stand for. <paramref name="Only"/>:
    /// the passes are steering, so the view shows no AB line or curve.</summary>
    public sealed record Lines(IReadOnlyList<Line> Passes, IReadOnlySet<int> RowsCovered, bool Only);

    private sealed record Sent(Track Track, string RowSetId, bool Visible);

    private readonly MainViewModel _vm;
    private readonly SureTrackController _controller;
    private readonly ISureTrackGuidanceService _guidance;
    private readonly ISureTrackGuidanceService _preview; // makes the passes of rows not guided; nothing steers by it
    private List<Sent> _sent = new(); // the passes of the last list, by index: every screen shows that one

    /// <param name="preview">One of its own, not the one that guides.</param>
    public SureTrackLineList(MainViewModel vm, SureTrackController controller, ISureTrackGuidanceService guidance, ISureTrackGuidanceService preview)
    {
        _vm = vm;
        _controller = controller;
        _guidance = guidance;
        _preview = preview;
    }

    public Lines Build()
    {
        var tracks = _vm.SavedTracks;
        var sent = new List<Sent>();
        var passes = new List<Line>();
        var covered = new HashSet<int>();

        var guiding = _guidance.IsEnabled ? _guidance.Refresh(tracks) : null;
        if (guiding is { IsEnabled: true })
        {
            Add(guiding, visible: true);
            for (int i = 0; i < tracks.Count; i++)
                if (Guided(tracks[i], guiding.ActiveRowSetId)) covered.Add(i);
        }

        foreach (var set in _preview.GetAvailableRowSets(tracks))
        {
            var rows = new List<int>();
            for (int i = 0; i < tracks.Count; i++)
                if (tracks[i].IsRow && tracks[i].Points.Count >= 2 && SetIdOf(tracks[i]) == set.RowSetId) rows.Add(i);
            if (rows.All(covered.Contains)) continue;
            bool visible = rows.Any(i => tracks[i].IsVisible);
            if (visible && rows.All(i => covered.Contains(i) || !tracks[i].IsVisible)) continue; // its rows shown are guided
            // Rows recorded one by one are lines of their own until the guidance runs over them.
            if (set.RowSetId == SureTrackGuidanceService.UngroupedRowSetId && (guiding is not { IsEnabled: true } || !visible)) continue;
            var made = _preview.Enable(tracks, set.RowSetId);
            if (made.Passes.Count == 0) continue; // rows too short for a pass stay as they are
            Add(made, visible);
            covered.UnionWith(rows);
        }
        _preview.Reset();
        _sent = sent;
        return new Lines(passes, covered, _controller.OwnsSteering);

        void Add(SureTrackGuidanceSnapshot made, bool visible)
        {
            foreach (var pass in made.Passes)
            {
                sent.Add(new Sent(pass.Track, made.ActiveRowSetId!, visible));
                passes.Add(new Line(-sent.Count, pass.Track, visible, ReferenceEquals(pass.Track, _vm.SelectedTrack)));
            }
        }
    }

    /// <summary>The pass picked in the view (AutoSteer off, asked by the caller): its rows are shown, the guidance goes
    /// on over them and it is the pass chosen.</summary>
    public void Pick(int index)
    {
        if (Find(index) is not { } picked) { Changed(); return; }
        if (_controller.SelectPass(picked.Track)) return;
        if (!picked.Visible) Show(index);
        _controller.EnableGuidance(null); // every row shown, as the field's own question does
        if (!_guidance.IsEnabled) return; // told why
        if (SelectSame(picked.Track)) return;
        _controller.EnableGuidance(picked.RowSetId); // that set alone
        if (!SelectSame(picked.Track)) Changed();
    }

    /// <summary>Show the hidden rows of a pass in the view, nothing chosen.</summary>
    public void Show(int index)
    {
        if (Find(index) is not { } picked) { Changed(); return; }
        if (_vm.SavedTracks.Any(t => t.IsRow && !t.IsVisible && t.RowMeta?.RowSetId == picked.RowSetId))
            _controller.SetRowSetVisible(picked.RowSetId, true);
    }

    private Sent? Find(int index) => index < 0 && index >= -_sent.Count ? _sent[-index - 1] : null;

    private void Changed() =>
        _vm.ReportFailure("The SureTrack lines have changed. Press Show all lines again.");

    private bool SelectSame(Track line)
    {
        foreach (var pass in _guidance.CurrentSnapshot.Passes)
            if (SameLine(pass.Track.Points, line.Points)) return _controller.SelectPass(pass.Track);
        return false;
    }

    /// <summary>The same points to the centimetre, either way round.</summary>
    private static bool SameLine(List<Vec3> a, List<Vec3> b)
    {
        if (a.Count != b.Count) return false;
        return Same(turned: false) || Same(turned: true);

        bool Same(bool turned)
        {
            for (int i = 0; i < a.Count; i++)
                if (GeometryMath.DistanceSquared(a[i], b[turned ? b.Count - 1 - i : i]) > 1e-4) return false;
            return true;
        }
    }

    private static string SetIdOf(Track row) =>
        string.IsNullOrWhiteSpace(row.RowMeta?.RowSetId) ? SureTrackGuidanceService.UngroupedRowSetId : row.RowMeta.RowSetId;

    private static bool Guided(Track t, string? activeSetId) =>
        t.IsRow && t.Points.Count >= 2
        && (activeSetId == SureTrackGuidanceService.AllRowSetsId ? t.IsVisible : SetIdOf(t) == activeSetId);
}
