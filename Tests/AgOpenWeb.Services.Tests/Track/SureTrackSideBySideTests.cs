// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Track;
using NUnit.Framework;
using static AgOpenWeb.Services.Tests.Track.SureTrackOwnPassLineTests;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Track;

/// <summary>
/// An implement that does not go a whole number of times into the planted passes: 12 rows on 16 (T, 31 Dec 2026, a field
/// of 209 passes along the terraces). Its passes start at the outer edge of the first pass planted and follow the rows.
/// </summary>
[TestFixture]
public class SureTrackSideBySideTests
{
    private const double Spacing = 0.762;
    private const double Width = 16 * Spacing;

    /// <summary>Passes one beside the other, each with a shape of its own; every other one planted back the other way.</summary>
    private static List<TrackModel> Field(int passes, double way = 1, double joint = Spacing, Func<int, (double From, double To)>? ends = null)
    {
        var field = new List<TrackModel>();
        for (int i = 0; i < passes; i++)
        {
            var (from, to) = ends?.Invoke(i) ?? (0, 200);
            field.AddRange(Plant("corn", i + 1, MiddleOf(i, way, joint), from, to, south: i % 2 == 1));
        }
        return field;
    }

    private static Middle MiddleOf(int i, double way = 1, double joint = Spacing) =>
        n => way * i * (Width - Spacing + joint) + 3 * Math.Sin(n / 40) + 0.08 * Math.Sin(n / 15 + 2 * i);

    private static List<SureTrackPass> Lines(List<TrackModel> field, int rows, int shift = 0)
    {
        ConfigurationStore store = SureTrackOwnPassLineTests.Tool(rows, SureTrackAlignmentMode.Auto);
        store.Tool.SureTrackRowPhaseShift = shift;
        return new SureTrackGuidanceService(store).Enable(field, null).Passes.ToList();
    }

    /// <summary>A row of the field at a northing, counted from the left of the first pass's rows going east.</summary>
    private static double RowAt(int row, double n, double joint = Spacing) =>
        Beside(MiddleOf(row / 16, 1, joint), (row % 16 - 7.5) * Spacing)(n);

    private static double At(TrackModel line, double n)
    {
        for (int i = 1; i < line.Points.Count; i++)
        {
            Vec3 a = line.Points[i - 1], b = line.Points[i];
            if ((a.Northing - n) * (b.Northing - n) <= 0 && a.Northing != b.Northing)
                return a.Easting + (b.Easting - a.Easting) * (n - a.Northing) / (b.Northing - a.Northing);
        }
        return double.NaN;
    }

    private static double Length(TrackModel t) => t.Points.Zip(t.Points.Skip(1), GeometryMath.Distance).Sum();

    [Test]
    public void Twelve_rows_on_sixteen_go_side_by_side_from_the_outer_edge_and_run_between_the_rows_planted()
    {
        var lines = Lines(Field(6), 12);

        Assert.That(lines.Select(l => (l.StartRowNumber, l.CoveredRowCount)),
            Is.EqualTo(Enumerable.Range(0, 8).Select(k => (12 * k + 1, 12))), "96 rows, every one taken once");
        for (int k = 0; k < 8; k++)
            for (double n = 5; n <= 195; n += 5)
                Assert.That(At(lines[k].Track, n), Is.EqualTo(0.5 * (RowAt(12 * k + 5, n) + RowAt(12 * k + 6, n))).Within(0.03),
                    $"line {k + 1} at {n:0} m");
    }

    [TestCase(1, TestName = "The_first_twelve_rows_start_at_the_west_edge_when_the_second_pass_was_planted_east")]
    [TestCase(-1, TestName = "The_first_twelve_rows_start_at_the_east_edge_when_the_second_pass_was_planted_west")]
    public void The_first_twelve_rows_start_at_the_edge_away_from_the_second_pass(int way)
    {
        // 32 rows are 12, 12 and 8: which edge the count starts from shows in where the 8 are.
        var field = Field(2, way);
        var lines = Lines(field, 12);

        Assert.That(lines.Select(l => l.CoveredRowCount).OrderDescending(), Is.EqualTo(new[] { 12, 12, 8 }));
        double outer = -way * 7.5 * Spacing;
        double first = Beside(MiddleOf(0, way), outer + way * 5.5 * Spacing)(100);
        Assert.That(lines.Where(l => l.CoveredRowCount == 12).Min(l => Math.Abs(At(l.Track, 100) - first)), Is.LessThan(0.03));
        double left = Beside(MiddleOf(1, way), way * 4 * Spacing)(100); // the 8 left over are the far ones of the second pass
        Assert.That(Math.Abs(At(lines.Single(l => l.CoveredRowCount == 8).Track, 100) - left), Is.LessThan(0.03));
    }

    [Test]
    public void The_joint_between_two_passes_stays_as_wide_as_it_was_planted()
    {
        var lines = Lines(Field(6, joint: 1.0), 12);

        Assert.That(lines, Has.Count.EqualTo(8), string.Join("; ", lines.Select(l => $"line {l.CoveredRowCount} from {l.StartRowNumber} at {l.Track.Points[0].Easting:0},{l.Track.Points[0].Northing:0.0} to {l.Track.Points[^1].Northing:0.0}")));
        for (int k = 0; k < 8; k++)
            Assert.That(At(lines[k].Track, 100),
                Is.EqualTo(0.5 * (RowAt(12 * k + 5, 100, 1.0) + RowAt(12 * k + 6, 100, 1.0))).Within(0.03), $"line {k + 1}");
    }

    [Test]
    public void The_shift_moves_every_line_as_many_rows_over()
    {
        var lines = Lines(Field(6), 12, shift: 4);

        Assert.That(lines.Select(l => l.CoveredRowCount), Is.EqualTo(new[] { 4, 12, 12, 12, 12, 12, 12, 12, 8 }));
        Assert.That(At(lines[1].Track, 100), Is.EqualTo(0.5 * (RowAt(9, 100) + RowAt(10, 100))).Within(0.03));
    }

    [Test]
    public void Where_the_pass_beside_ends_the_line_goes_over_to_the_rows_that_are_left()
    {
        // The second pass is only half as long: the 12 rows that take 4 of the first pass go on for those 4 alone.
        var lines = Lines(Field(2, ends: i => i == 0 ? (0, 300) : (0, 150)), 12);

        Assert.That(lines.Select(l => (l.CoveredRowCount, (int)Math.Round(Length(l.Track) / 25) * 25)),
            Is.EquivalentTo(new[] { (12, 300), (12, 150), (8, 150), (4, 150) }));
        var alone = lines.Single(l => l.CoveredRowCount == 4).Track;
        Assert.That(At(alone, 220), Is.EqualTo(0.5 * (RowAt(13, 220) + RowAt(14, 220))).Within(0.03));
    }

    [Test]
    public void Passes_that_end_a_few_metres_apart_make_no_short_lines()
    {
        var lines = Lines(Field(6, ends: i => (i % 3 * 6, 200 - i % 2 * 9)), 12);

        Assert.That(lines, Has.Count.EqualTo(8), string.Join("; ", lines.Select(l => $"line {l.CoveredRowCount} from {l.StartRowNumber} at {l.Track.Points[0].Easting:0},{l.Track.Points[0].Northing:0.0} to {l.Track.Points[^1].Northing:0.0}")));
        Assert.That(lines.Min(l => Length(l.Track)), Is.GreaterThan(170));
    }

    [Test]
    public void Passes_that_part_have_lines_of_their_own_and_none_goes_across_the_ground_between()
    {
        // From 100 m on the second pass turns away round a terrace, and the third lies beside it all the way.
        Middle first = n => 0, away = n => n < 100 ? 0 : (n - 100) * (n - 100) / 250;
        var field = Plant("corn", 1, first, 0, 250);
        field.AddRange(Plant("corn", 2, n => Width + away(n), 0, 250));
        field.AddRange(Plant("corn", 3, Beside(n => Width + away(n), Width), 0, 230));
        foreach (int rows in new[] { 12, 8, 24 })
            foreach (var line in Lines(field, rows))
            {
                // On the rows all the way; only at its ends, over the last 30 m of rows left over, may its middle run beside them.
                double length = Length(line.Track), s = 0;
                var points = line.Track.Points;
                for (int i = 0; i < points.Count; i++)
                {
                    if (i > 0) s += GeometryMath.Distance(points[i - 1], points[i]);
                    double most = s < 31 || s > length - 31 ? 0.5 * rows * Spacing : 0.9;
                    Assert.That(field.Min(r => Nearest(r, points[i])), Is.LessThan(most), $"{rows} rows at {points[i].Easting:0},{points[i].Northing:0}");
                }
            }
        Assert.That(Lines(field, 12).Max(l => Length(l.Track)), Is.GreaterThan(240), "the first pass's own line goes all the way");
    }

    [Test]
    public void Ground_planted_apart_starts_again_at_its_own_edge()
    {
        var field = Field(2);
        for (int i = 0; i < 3; i++) { int k = i; field.AddRange(Plant("corn", 3 + i, n => 200 + k * Width, 0, 200)); }
        var lines = Lines(field, 12);

        Assert.That(lines.Select(l => l.CoveredRowCount), Is.EqualTo(new[] { 12, 12, 8, 12, 12, 12, 12 }));
        Assert.That(At(lines[3].Track, 100), Is.EqualTo(200 - 2 * Spacing).Within(0.03));
    }

    [TestCase(1)]
    [TestCase(-1)]
    public void A_pass_planted_elsewhere_in_between_does_not_part_two_that_lie_side_by_side(int way)
    {
        // T, 31 Dec 2026: strip 1, strip 2 along a line of its own in another part of the field, then strip 3 beside strip 1.
        var field = Plant("corn", 1, MiddleOf(0, way), 0, 200);
        field.AddRange(Plant("corn", 2, n => 300 + 0.4 * n, 0, 200));
        field.AddRange(Plant("corn", 3, MiddleOf(1, way), 0, 200, south: true));
        var lines = Lines(field, 12);

        var together = lines.Where(l => At(l.Track, 100) < 100).ToList();
        Assert.That(together.Select(l => l.CoveredRowCount).OrderDescending(), Is.EqualTo(new[] { 12, 12, 8 }));
        double first = Beside(MiddleOf(0, way), -way * 2 * Spacing)(100); // from the edge of strip 1 away from strip 3
        Assert.That(together.Where(l => l.CoveredRowCount == 12).Min(l => Math.Abs(At(l.Track, 100) - first)), Is.LessThan(0.03));
        Assert.That(lines.Except(together).Select(l => l.CoveredRowCount).OrderDescending(), Is.EqualTo(new[] { 12, 4 }));
    }

    [Test]
    public void A_guess_row_of_23_to_38_inches_keeps_the_lines_whole_and_each_on_the_rows_of_the_pass_its_middle_is_on()
    {
        // T, 31 Dec 2026: strips 1, 3 and 12 of the job side by side, the guess row between the last two 23 to 38 inches wide.
        const double inch = 0.0254;
        Middle wide = n => 2 * Width + (0.5 + 7.5 * Math.Sin(n / 30)) * inch;
        var field = Plant("corn", 1, _ => 0, 0, 200);
        field.AddRange(Plant("corn", 3, _ => Width, 0, 200));
        field.AddRange(Plant("corn", 12, wide, 0, 200));
        var lines = Lines(field, 12);

        Assert.That(lines.Select(l => (l.StartRowNumber, l.CoveredRowCount)), Is.EqualTo(new[] { (1, 12), (13, 12), (25, 12), (37, 12) }));
        for (double n = 5; n <= 195; n += 5)
        {
            Assert.That(At(lines[0].Track, n), Is.EqualTo(-2 * Spacing).Within(0.01));
            Assert.That(At(lines[1].Track, n), Is.EqualTo(Width - 6 * Spacing).Within(0.01));
            Assert.That(At(lines[2].Track, n), Is.EqualTo(Width + 6 * Spacing).Within(0.01), $"the third line at {n:0} m");
            Assert.That(At(lines[3].Track, n), Is.EqualTo(Beside(wide, 2 * Spacing)(n)).Within(0.02));
        }
    }

    [Test]
    public void A_pass_more_planted_beside_leaves_the_lines_before_it_where_they_are()
    {
        var field = Field(6);
        var svc = new SureTrackGuidanceService(SureTrackOwnPassLineTests.Tool(12, SureTrackAlignmentMode.Auto));
        var before = svc.Enable(field.Take(5 * 16).ToList(), null).Passes.Take(6).Select(p => p.Track).ToList();
        var after = svc.Refresh(field).Passes.Take(6).Select(p => p.Track).ToList();

        Assert.That(after, Is.EqualTo(before).Using<TrackModel>(ReferenceEquals));
    }

    private static double Nearest(TrackModel row, Vec3 p)
    {
        double best = double.MaxValue;
        for (int i = 1; i < row.Points.Count; i++)
        {
            Vec3 a = row.Points[i - 1], b = row.Points[i];
            double e = b.Easting - a.Easting, n = b.Northing - a.Northing;
            double t = Math.Clamp(((p.Easting - a.Easting) * e + (p.Northing - a.Northing) * n) / (e * e + n * n), 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(a.Easting + t * e - p.Easting, 2) + Math.Pow(a.Northing + t * n - p.Northing, 2)));
        }
        return best;
    }
}
