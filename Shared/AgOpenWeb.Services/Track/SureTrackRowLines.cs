// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.Services.Track;

/// <summary>The rows of a job as the map draws them, and a version that changes with them.</summary>
public sealed record SureTrackRowsView(long Version, double SpacingMeters, IReadOnlyList<IReadOnlyList<Vec2>> Rows);

/// <summary>
/// Every row of the job SureTrack steers along, for the map only: nothing steers by it. A row is kept to a millimetre,
/// more points than a screen can show, so each is thinned to <see cref="ToleranceMeters"/>, once per job.
/// <para><b>Thread.</b> Any: the web server's threads ask (the broadcast loop, each screen connecting). The rows given
/// are an array nobody changes, and the answer is one object replaced whole under the lock.</para>
/// </summary>
public sealed class SureTrackRowLines
{
    /// <summary>How far a row drawn may lie from the row kept.</summary>
    public const double ToleranceMeters = 0.03;

    /// <summary>The spacing taken for rows recorded one by one, which carry none.</summary>
    public const double DefaultSpacingMeters = 0.762;

    private readonly object _lock = new();
    private IReadOnlyList<Models.Track.Track>? _source;
    private SureTrackRowsView _view = new(0, 0, Array.Empty<IReadOnlyList<Vec2>>());

    /// <summary>The rows thinned, the same object until other rows are given.</summary>
    public SureTrackRowsView Of(IReadOnlyList<Models.Track.Track> rows)
    {
        lock (_lock)
        {
            if (ReferenceEquals(rows, _source))
                return _view;
            var lines = new List<IReadOnlyList<Vec2>>(rows.Count);
            double spacing = double.PositiveInfinity;
            foreach (var row in rows)
            {
                if (row.Points.Count < 2)
                    continue;
                var thin = SureTrackRecorderService.SimplifyDouglasPeucker(row.Points, ToleranceMeters);
                lines.Add(thin.ConvertAll(p => new Vec2(p.Easting, p.Northing)));
                if (row.RowMeta is { RowSpacingMeters: > 0 } meta)
                    spacing = Math.Min(spacing, meta.RowSpacingMeters);
            }
            _source = rows;
            _view = new SureTrackRowsView(_view.Version + 1, double.IsFinite(spacing) ? spacing : DefaultSpacingMeters, lines);
            return _view;
        }
    }
}
