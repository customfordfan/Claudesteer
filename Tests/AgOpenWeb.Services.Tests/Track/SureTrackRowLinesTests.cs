// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Track;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Track;

/// <summary>Every row of the job, as the map is given it: thinned, and made once per job.</summary>
[TestFixture]
public class SureTrackRowLinesTests
{
    [Test]
    public void Every_row_is_given_with_far_fewer_points_and_nowhere_more_than_3_cm_off()
    {
        var rows = new[] { Row(0, 0.762), Row(1, 0.762) };
        var view = new SureTrackRowLines().Of(rows);
        Assert.That(view.Rows, Has.Count.EqualTo(2));
        Assert.That(view.SpacingMeters, Is.EqualTo(0.762));
        for (int r = 0; r < 2; r++)
        {
            Assert.That(view.Rows[r].Count, Is.LessThan(rows[r].Points.Count / 5));
            Assert.That(rows[r].Points.Max(p => Off(p, view.Rows[r])), Is.LessThanOrEqualTo(SureTrackRowLines.ToleranceMeters + 1e-9));
        }
    }

    [Test]
    public void The_rows_are_made_once_and_another_job_or_none_is_another_version()
    {
        var lines = new SureTrackRowLines();
        var job = new[] { Row(0, 0.762) };
        var first = lines.Of(job);
        Assert.That(lines.Of(job), Is.SameAs(first));
        var other = lines.Of(new[] { Row(0, 0.508) });
        Assert.That(other.Version, Is.Not.EqualTo(first.Version));
        Assert.That(other.SpacingMeters, Is.EqualTo(0.508));
        var none = lines.Of(Array.Empty<TrackModel>());
        Assert.That(none.Version, Is.Not.EqualTo(other.Version), "switched off, the screens are told");
        Assert.That(none.Rows, Is.Empty);
    }

    [Test]
    public void Rows_recorded_one_by_one_with_no_spacing_are_given_the_usual_one()
        => Assert.That(new SureTrackRowLines().Of(new[] { Row(0, 0) }).SpacingMeters, Is.EqualTo(SureTrackRowLines.DefaultSpacingMeters));

    // A row on a gentle bend, a point every metre.
    private static TrackModel Row(int index, double spacing)
        => TrackModel.FromRow("R" + index, Enumerable.Range(0, 400).Select(n => new Vec3(index * 0.762 + n * n / 4000.0, n, 0)).ToList(),
            new RowMetadata("s", "S", spacing, 1, index, 2));

    private static double Off(Vec3 p, IReadOnlyList<Vec2> line)
    {
        double best = double.MaxValue;
        for (int i = 1; i < line.Count; i++)
        {
            double de = line[i].Easting - line[i - 1].Easting, dn = line[i].Northing - line[i - 1].Northing;
            double t = Math.Clamp(((p.Easting - line[i - 1].Easting) * de + (p.Northing - line[i - 1].Northing) * dn) / (de * de + dn * dn), 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(p.Easting - line[i - 1].Easting - t * de, 2) + Math.Pow(p.Northing - line[i - 1].Northing - t * dn, 2)));
        }
        return best;
    }
}
