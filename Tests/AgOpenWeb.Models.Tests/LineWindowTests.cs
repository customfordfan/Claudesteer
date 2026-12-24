// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.ImplementSteer;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>Passive implement steering, phase 8: the line the app steers read for the planner (<see cref="LineWindow"/>).</summary>
public class LineWindowTests
{
    private static List<Vec3> North(double fromN, double toN, double e = 0) =>
        new() { new Vec3(e, fromN, 0), new Vec3(e, toN, 0) };

    [Test]
    public void A_line_is_read_round_the_tractor_the_way_it_is_driven()
    {
        var w = new LineWindow(); var line = new LinePreview();
        Assert.That(w.Fill(North(0, 500), false, true, 0, 0, 1.0, 100, line, out bool moved), Is.True);
        Assert.That(moved, Is.True);
        Assert.That(w.PivotStation, Is.EqualTo(100).Within(1e-9));
        Assert.That(w.PivotLateral, Is.EqualTo(1.0).Within(1e-9), "+ right of the way driven");
        Assert.That(line.Start, Is.LessThanOrEqualTo(100 - LineWindow.Behind));
        Assert.That(line.End, Is.GreaterThanOrEqualTo(100 + LineWindow.Ahead - 1));
        for (int i = 0; i < line.Count; i++)
        {
            Assert.That(line.E(i), Is.EqualTo(0).Within(1e-9));
            Assert.That(line.N(i), Is.EqualTo(line.Start + i * LinePreview.Spacing).Within(1e-9));
            Assert.That(line.Heading(i), Is.EqualTo(0).Within(1e-9));
            Assert.That(line.Curvature(i), Is.EqualTo(0).Within(1e-9));
        }

        // the same line at the next fix: not moved, stations carried on
        w.Fill(North(0, 500), false, true, 0, 0, 1.0, 101, line, out moved);
        Assert.That(moved, Is.False);
        Assert.That(w.PivotStation, Is.EqualTo(101).Within(1e-9));
    }

    [Test]
    public void Driven_the_other_way_the_stations_and_sides_turn_round()
    {
        var w = new LineWindow(); var line = new LinePreview();
        w.Fill(North(0, 500), false, false, 0, 0, 1.0, 100, line, out _);
        Assert.That(w.PivotStation, Is.EqualTo(-100).Within(1e-9));
        Assert.That(w.PivotLateral, Is.EqualTo(-1.0).Within(1e-9), "east is left going south");
        Assert.That(line.Heading(0), Is.EqualTo(System.Math.PI).Within(1e-9).Or.EqualTo(-System.Math.PI).Within(1e-9));
        Assert.That(line.N(1), Is.LessThan(line.N(0)));
    }

    [Test]
    public void Past_an_open_lines_end_it_runs_on_straight()
    {
        var w = new LineWindow(); var line = new LinePreview();
        w.Fill(North(0, 20), false, true, 0, 0, 0, 10, line, out _);
        Assert.That(line.N(0), Is.LessThan(0));
        Assert.That(line.N(line.Count - 1), Is.GreaterThan(60));
        Assert.That(line.E(line.Count - 1), Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void A_shift_moves_the_line_and_not_its_stations()
    {
        var w = new LineWindow(); var line = new LinePreview();
        w.Fill(North(0, 500), false, true, 0.3, 0, 0.3, 100, line, out _);
        Assert.That(w.PivotLateral, Is.EqualTo(0).Within(1e-9));
        Assert.That(line.E(0), Is.EqualTo(0.3).Within(1e-9));
        w.Fill(North(0, 500), false, true, 0.4, 0, 0.3, 100, line, out bool moved);
        Assert.That(moved, Is.True, "another shift is another line");
    }

    [Test]
    public void A_curve_reads_its_bend()
    {
        // a circle of 50 m radius, driven anticlockwise as its points go: turning left, curvature -1/50
        var pts = new List<Vec3>();
        for (int i = 0; i < 360; i++)
        {
            double a = i * System.Math.PI / 180;
            pts.Add(new Vec3(50 * System.Math.Cos(a), 50 * System.Math.Sin(a), 0));
        }
        var w = new LineWindow(); var line = new LinePreview();
        Assert.That(w.Fill(pts, true, true, 0, 0, 50, 0, line, out _), Is.True);
        for (int i = 0; i < line.Count; i++)
            Assert.That(line.Curvature(i), Is.EqualTo(-1.0 / 50).Within(0.002));
    }

    [Test]
    public void A_closed_lines_laps_count_on()
    {
        var pts = new List<Vec3> { new(0, 0, 0), new(0, 100, 0), new(100, 100, 0), new(100, 0, 0) };   // clockwise, 400 m
        var w = new LineWindow(); var line = new LinePreview();
        w.Fill(pts, true, true, 0, 0, 50, -0.01, line, out _);   // on the last side, near its end
        double s0 = w.PivotStation;
        Assert.That(s0, Is.EqualTo(350).Within(0.1));
        w.Fill(pts, true, true, 0, 0, 0, 5, line, out _);   // past the seam: the next lap
        Assert.That(w.PivotStation, Is.EqualTo(405).Within(0.1));
    }

    // the U-turn of a job with a 3 m trailed drill (the field job harness, J22): out of the pass to the right, and
    // round a long left loop that crosses its own way out
    private static readonly (double E, double N)[] CrossingTurn =
    {
        (-53.60, 195.76), (-53.51, 196.22), (-53.37, 196.67), (-53.19, 197.10),
        (-52.95, 197.51), (-52.68, 197.89), (-52.36, 198.23), (-52.01, 198.54),
        (-51.63, 198.81), (-51.21, 199.07), (-50.80, 199.33), (-50.39, 199.59),
        (-49.97, 199.85), (-49.56, 200.10), (-49.15, 200.36), (-48.73, 200.62),
        (-48.32, 200.88), (-47.91, 201.14), (-47.49, 201.40), (-47.08, 201.66),
        (-46.67, 201.92), (-46.26, 202.18), (-45.84, 202.43), (-45.43, 202.69),
        (-45.02, 202.95), (-44.60, 203.21), (-44.19, 203.47), (-43.78, 203.73),
        (-43.36, 203.99), (-42.95, 204.24), (-42.54, 204.50), (-42.12, 204.76),
        (-41.72, 205.05), (-41.35, 205.38), (-41.03, 205.75), (-40.74, 206.15),
        (-40.51, 206.58), (-40.33, 207.04), (-40.20, 207.51), (-40.12, 208.00),
        (-40.11, 208.50), (-40.14, 208.99), (-40.24, 209.47), (-40.39, 209.94),
        (-40.59, 210.39), (-40.84, 210.81), (-41.14, 211.21), (-41.48, 211.56),
        (-41.86, 211.87), (-42.27, 212.14), (-42.72, 212.36), (-43.18, 212.53),
        (-43.66, 212.64), (-44.15, 212.70), (-44.64, 212.70), (-45.13, 212.64),
        (-45.61, 212.53), (-46.08, 212.37), (-46.52, 212.15), (-46.93, 211.88),
        (-47.31, 211.57), (-47.66, 211.22), (-47.96, 210.83), (-48.21, 210.41),
        (-48.42, 209.96), (-48.57, 209.49), (-48.66, 209.00),
    };

    // the rear axle on it, a fix every 0.1 s, up to half a metre beside it
    private static readonly (double E, double N)[] AxleOnTheTurn =
    {
        (-53.87, 194.38), (-53.84, 194.60), (-53.81, 194.82), (-53.77, 195.04), (-53.73, 195.25),
        (-53.69, 195.47), (-53.64, 195.69), (-53.58, 195.90), (-53.52, 196.12), (-53.45, 196.33),
        (-53.37, 196.54), (-53.29, 196.74), (-53.21, 196.95), (-53.12, 197.15), (-53.02, 197.35),
        (-52.91, 197.55), (-52.80, 197.74), (-52.68, 197.93), (-52.56, 198.11), (-52.43, 198.29),
        (-52.29, 198.47), (-52.15, 198.64), (-52.01, 198.81), (-51.85, 198.97), (-51.70, 199.12),
        (-51.53, 199.28), (-51.37, 199.42), (-51.20, 199.57), (-51.02, 199.71), (-50.85, 199.84),
        (-50.67, 199.97), (-50.48, 200.10), (-50.29, 200.21), (-50.10, 200.32), (-49.90, 200.42),
        (-49.69, 200.50), (-49.48, 200.57), (-49.27, 200.64), (-49.06, 200.69), (-48.84, 200.74),
        (-48.62, 200.78), (-48.40, 200.82), (-48.18, 200.86), (-47.96, 200.90), (-47.75, 200.94),
        (-47.53, 200.98), (-47.31, 201.02), (-47.09, 201.07), (-46.88, 201.12), (-46.66, 201.19),
        (-46.45, 201.26), (-46.25, 201.34), (-46.04, 201.42), (-45.84, 201.51), (-45.64, 201.61),
        (-45.44, 201.71), (-45.24, 201.81), (-45.05, 201.92), (-44.86, 202.03), (-44.67, 202.15),
        (-44.48, 202.27), (-44.29, 202.39), (-44.11, 202.52), (-43.93, 202.65), (-43.76, 202.78),
        (-43.58, 202.92), (-43.41, 203.06), (-43.24, 203.21), (-43.07, 203.35), (-42.91, 203.50),
        (-42.75, 203.66), (-42.59, 203.81), (-42.43, 203.97), (-42.28, 204.13), (-42.13, 204.30),
        (-41.99, 204.47), (-41.85, 204.64), (-41.71, 204.81), (-41.57, 204.99), (-41.44, 205.17),
        (-41.32, 205.35), (-41.20, 205.54), (-41.08, 205.73), (-40.97, 205.92), (-40.87, 206.12),
        (-40.77, 206.32), (-40.68, 206.52), (-40.59, 206.72), (-40.51, 206.93), (-40.44, 207.14),
        (-40.38, 207.36), (-40.32, 207.57), (-40.28, 207.79), (-40.24, 208.01), (-40.21, 208.23),
        (-40.19, 208.45), (-40.18, 208.67), (-40.18, 208.89), (-40.19, 209.12), (-40.21, 209.34),
        (-40.25, 209.56), (-40.29, 209.77), (-40.34, 209.99), (-40.40, 210.20), (-40.48, 210.41),
        (-40.56, 210.62), (-40.66, 210.82), (-40.77, 211.01), (-40.88, 211.20), (-41.01, 211.39),
        (-41.14, 211.56), (-41.29, 211.73), (-41.45, 211.89), (-41.61, 212.04), (-41.78, 212.18),
        (-41.96, 212.31), (-42.15, 212.43), (-42.34, 212.54), (-42.54, 212.64), (-42.74, 212.73),
        (-42.95, 212.80), (-43.16, 212.87), (-43.38, 212.92), (-43.60, 212.96), (-43.82, 212.99),
        (-44.04, 213.00), (-44.26, 213.01), (-44.49, 213.00), (-44.71, 212.98), (-44.93, 212.94),
        (-45.14, 212.90), (-45.36, 212.84), (-45.57, 212.78), (-45.78, 212.70), (-45.98, 212.61),
        (-46.18, 212.51),
    };

    [Test]
    public void Where_a_U_turn_crosses_its_own_way_out_the_part_driven_is_read()
    {
        var path = new List<Vec3>();
        foreach (var (e, n) in CrossingTurn) path.Add(new Vec3(e, n, 0));
        var w = new LineWindow(); var line = new LinePreview();
        double was = double.NaN;
        foreach (var (e, n) in AxleOnTheTurn)
        {
            Assert.That(w.Fill(path, false, true, 0, 0, e, n, line, out _), Is.True);
            if (!double.IsNaN(was))
                Assert.That(w.PivotStation - was, Is.InRange(-0.3, 1.0), $"the axle's place along the turn jumped at {e}, {n}");
            was = w.PivotStation;
        }
    }

    [Test]
    public void An_axle_moved_to_another_part_of_the_line_is_read_there()
    {
        var path = new List<Vec3>();
        foreach (var (e, n) in CrossingTurn) path.Add(new Vec3(e, n, 0));
        var w = new LineWindow(); var line = new LinePreview();
        w.Fill(path, false, true, 0, 0, path[5].Easting, path[5].Northing, line, out _);
        // a jump of the position across the loop: more than SamePartM from the part it was on
        w.Fill(path, false, true, 0, 0, path[40].Easting, path[40].Northing, line, out _);
        Assert.That(w.PivotLateral, Is.EqualTo(0).Within(1e-9));
        Assert.That(w.PivotStation, Is.GreaterThan(15));
    }

    [Test]
    public void A_line_of_one_point_is_no_line()
    {
        var w = new LineWindow(); var line = new LinePreview();
        Assert.That(w.Fill(new List<Vec3> { new(0, 0, 0) }, false, true, 0, 0, 0, 0, line, out _), Is.False);
    }
}
