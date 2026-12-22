// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;

namespace AgOpenWeb.Models.Tests;

/// <summary>Where the ground map was checked on this job (<see cref="CheckedGround"/>): beside the ground driven with the
/// map agreeing, never ahead of the tractor, and not where the last look disagreed.</summary>
[TestFixture]
public class CheckedGroundTests
{
    private static void North(CheckedGround g, double e, double from, double to, Func<double, bool> agrees)
    {
        for (double n = from; n <= to; n += 0.2) g.Look(e, n, 0, agrees(n));
    }

    [Test]
    public void The_ground_beside_a_pass_that_agrees_is_checked_and_none_ahead_of_it()
    {
        var g = new CheckedGround();
        North(g, 0, 0, 100, _ => true);
        Assert.Multiple(() =>
        {
            Assert.That(g.Contains(12, 50) && g.Contains(-12, 50), Is.True);
            Assert.That(g.Contains(12, 106), Is.False, "ahead");
            Assert.That(g.Contains(25, 50), Is.False, "too far beside");
        });
        g.Clear();
        Assert.That(g.Contains(12, 50), Is.False);
        Assert.That(g.Cells, Is.Zero);
    }

    [Test]
    public void The_last_look_counts()
    {
        var g = new CheckedGround();
        North(g, 0, 0, 100, _ => true);
        g.Look(300, 300, 0, true);
        North(g, 12, 0, 100, n => n is < 40 or > 60);
        Assert.That(g.Contains(20, 50), Is.False, "found wrong on the next pass");
        Assert.That(g.Contains(20, 20), Is.True);
    }

    [Test]
    public void A_tight_turn_checks_nothing()
    {
        var g = new CheckedGround();
        for (double a = 0; a < Math.PI; a += 0.02) g.Look(8 - 8 * Math.Cos(a), 8 * Math.Sin(a), a, true);
        Assert.That(g.Cells, Is.Zero);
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
        Assert.That(trust.Trust >= CheckedGround.AgreesFrom, Is.EqualTo(agrees));
        Assert.That(map.TryAttitude(0.2, 60, 0, out _), Is.False, "the planner still reads nothing there");
    }
}
