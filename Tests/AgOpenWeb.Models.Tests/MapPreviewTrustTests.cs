// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>Phase 6 of the plan for steering a passive implement (the map preview): how far the map is trusted, and the
/// map's slope read along the line. The simulator's terraced fields hold the gate (<c>MapPreviewGateTests</c>); these hold
/// each rule to a plane.</summary>
public class MapPreviewTrustTests
{
    private const double Deg = Math.PI / 180;

    /// <summary>A plane falling <paramref name="slopeDeg"/> towards the east, logged on passes north and south.</summary>
    private static TerrainSurface EastFallingPlane(double slopeDeg, double toNorth = 120)
    {
        var b = new TerrainSurfaceBuilder();
        double t = Math.Tan(slopeDeg * Deg);
        var g = new GroundGradient(-t, 0);
        for (double e = -10; e <= 10; e += 3)
            for (double n = -5; n <= toNorth; n += 1)
            {
                double h = ((int)Math.Round(e / 3) & 1) == 0 ? 0 : Math.PI;
                b.Add(new TerrainPoint(e, n, 100 - t * e, h, g.RollDeg(h), g.PitchDeg(h), 1));
            }
        return b.Build();
    }

    /// <summary>A tractor driving north up the middle, its IMU reading <paramref name="reads"/> at each northing; the trust
    /// after each metre.</summary>
    private static List<double> DriveNorth(TerrainSurface map, Func<double, (double Roll, double Pitch)> reads, double to = 100)
    {
        var t = new MapPreviewTrust();
        var seen = new List<double>();
        for (double n = 0; n <= to; n += 0.5)
        {
            var (r, p) = reads(n);
            seen.Add(t.Look(map, 0, n, 0, r, p, 3, 2.5));
        }
        return seen;
    }

    [Test]
    public void A_map_the_tractor_agrees_with_is_trusted_once_checked_over_10_m()
    {
        var map = EastFallingPlane(5);
        var g = new GroundGradient(-Math.Tan(5 * Deg), 0);
        var seen = DriveNorth(map, _ => (g.RollDeg(0), g.PitchDeg(0)));
        Assert.That(seen[10], Is.EqualTo(0), "not trusted before 10 m checked");
        Assert.That(seen[^1], Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void A_map_off_by_the_same_slope_everywhere_is_trusted_the_planner_takes_the_difference_out()
    {
        // the map 5°, the ground 6.5°: a survey's tilt, the same everywhere
        var map = EastFallingPlane(5);
        var g = new GroundGradient(-Math.Tan(6.5 * Deg), 0);
        Assert.That(DriveNorth(map, _ => (g.RollDeg(0), g.PitchDeg(0)))[^1], Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void A_map_of_other_ground_is_not_trusted()
    {
        // the map falls east 5°, the ground west 5° (another field's file)
        var map = EastFallingPlane(5);
        var g = new GroundGradient(Math.Tan(5 * Deg), 0);
        Assert.That(DriveNorth(map, _ => (g.RollDeg(0), g.PitchDeg(0))).Max(), Is.EqualTo(0));
    }

    [Test]
    public void A_map_the_tractor_disagrees_with_from_place_to_place_is_not_trusted()
    {
        // the ground rolls ±2° about the map's every 6 m: a map that no longer shows this ground's shape
        var map = EastFallingPlane(5);
        var seen = DriveNorth(map, n =>
        {
            var g = new GroundGradient(-Math.Tan((5 + 2 * Math.Sin(2 * Math.PI * n / 6)) * Deg), 0);
            return (g.RollDeg(0), g.PitchDeg(0));
        });
        Assert.That(seen.Skip(60).Max(), Is.EqualTo(0));
    }

    /// <summary>The ground changed since it was logged from 50 to 80 m, with nothing in the map to show it: the first pass
    /// over it tells, by the tractor's own tilt (T, 22 Dec 2026), and past it the map is used again.</summary>
    [TestCase(3)]
    [TestCase(-3)]
    public void A_map_that_parts_from_the_tractor_is_dropped_at_once_and_used_again_past_it(double changedDeg)
    {
        var map = EastFallingPlane(5);
        var t = new MapPreviewTrust();
        double droppedAt = double.NaN, backAt = double.NaN;
        for (double n = 0; n <= 100; n += 0.3)
        {
            double mid = n + 1.25;   // where the tractor's tilt is read
            var g = new GroundGradient(-Math.Tan((5 + (mid is >= 50 and < 80 ? changedDeg : 0)) * Deg), 0);
            t.Look(map, 0, n, 0, g.RollDeg(0), g.PitchDeg(0), 3, 2.5);
            if (mid < 50 && mid > 20) Assert.That(t.Trust, Is.EqualTo(1).Within(1e-9), $"at {mid:0.0} m");
            if (mid >= 50 && double.IsNaN(droppedAt) && t.Trust == 0) droppedAt = mid;
            if (mid > 51 && mid < 80) Assert.That(t.Trust, Is.Zero, $"at {mid:0.0} m");
            if (mid >= 80 && double.IsNaN(backAt) && t.Trust > 0.99) backAt = mid;
        }
        Assert.That(droppedAt, Is.LessThan(51), "within a metre");
        Assert.That(backAt, Is.InRange(80 + MapPreviewTrust.BackM, 80 + MapPreviewTrust.BackM + 4));
    }

    [Test]
    public void A_bump_and_a_noisy_sensor_do_not_drop_a_right_map()
    {
        var map = EastFallingPlane(5);
        var rng = new Random(3);
        var t = new MapPreviewTrust();
        for (double n = 0; n <= 120; n += 0.3)
        {
            double bump = n is > 60 and < 60.8 ? 2 : 0;
            t.Look(map, 0, n, 0, 5 + bump + rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, 3, 2.5);
            if (n > 20) Assert.That(t.Stopped, Is.False, $"at {n:0.0} m");
        }
        Assert.That(t.Trust, Is.GreaterThan(0.9));
    }

    [Test]
    public void A_map_that_stays_parted_is_judged_afresh()
    {
        // from 50 m on the map is 2° off for good: a whole tilt, which the planner takes out
        var map = EastFallingPlane(5, 600);
        var t = new MapPreviewTrust();
        double backAt = double.NaN;
        for (double n = 0; n <= 500; n += 0.5)
        {
            t.Look(map, 0, n, 0, n < 50 ? 5 : 7, 0, 3, 2.5);
            if (n > 60 && double.IsNaN(backAt) && t.Trust > 0.99) backAt = n;
        }
        Assert.That(backAt, Is.InRange(350, 375));
    }

    [Test]
    public void Standing_still_nothing_is_learnt()
    {
        var map = EastFallingPlane(5);
        var g = new GroundGradient(-Math.Tan(5 * Deg), 0);
        var t = new MapPreviewTrust();
        for (int i = 0; i < 200; i++) t.Look(map, 0, 10, 0, g.RollDeg(0), g.PitchDeg(0), 0.1, 2.5);
        Assert.That(t.Trust, Is.EqualTo(0));
        Assert.That(t.CheckedM, Is.EqualTo(0));
    }

    [Test]
    public void The_line_reads_the_maps_slope_at_its_points_and_none_where_the_map_has_none()
    {
        var map = EastFallingPlane(5);
        var line = new LinePreview();
        line.Clear(0);
        for (double n = 0; n < 200; n += LinePreview.Spacing) line.Add(0, n, 0, 0);
        line.TakeGroundFrom(map);
        Assert.That(line.GroundAt(50, out var g), Is.True);
        Assert.That(g.RollDeg(0), Is.EqualTo(5).Within(0.05), "+ right side down: the ground falls east");
        Assert.That(line.GroundAt(180, out _), Is.False, "past the map's end");
    }

    /// <summary>On a terrace's bank no plane tells the ground, so the planner has no use for the map there; a pass driven
    /// along it can still say whether the map is this ground, by the slope logged there.</summary>
    [TestCase(0, true)]
    [TestCase(6, false)]
    public void A_pass_along_a_terraces_bank_checks_the_map(double regradedDeg, bool agrees)
    {
        static double Bank(double e) => 0.5 * Math.Exp(-e * e / 8);
        static double Roll(double e) => -Math.Atan(-e / 4 * Bank(e)) * 180 / Math.PI;
        var b = new TerrainSurfaceBuilder();
        for (int k = -6; k <= 6; k++)
            for (double n = 0; n <= 120; n += 2.9)
                b.Add(new TerrainPoint(k * 3.05, n, 100 + Bank(k * 3.05), 0, Roll(k * 3.05), 0, 0));
        var map = b.Build();
        Assert.That(map.CellAt(0.2, 60).State, Is.EqualTo(TerrainCellState.PoorFit), "the bank");
        var trust = new MapPreviewTrust();
        for (double n = 10; n <= 100; n += 0.5) trust.Look(map, 0.2, n, 0, Roll(0.2) + regradedDeg, 0, 3, 3);
        Assert.That(trust.Trust >= 0.5, Is.EqualTo(agrees));
        Assert.That(map.TryAttitude(0.2, 60, 0, out _), Is.False, "the planner still reads nothing there");
    }
}
