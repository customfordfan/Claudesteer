// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// Which of today's points replace the map's where it was found wrong (<see cref="MapHealing"/>): none before the
/// tractor's roll is proved right on the job, so a roll the wrong way round, or its zero set wrong, never spoils a map.
/// The ground is a plane rising to the east; the tractor drives north and south on it, 12 m between passes.
/// </summary>
[TestFixture]
public class MapHealingTests
{
    // the passes driven with the map wrong everywhere; the IMU reads the ground's roll times sign, plus its bias
    private static MapHealing Drive(double slopeDeg, double sign, double biasDeg, bool bothWays, int passes = 4)
    {
        var healing = new MapHealing();
        double t = 0, rise = Math.Tan(slopeDeg * Math.PI / 180);
        for (int pass = 0; pass < passes; pass++, t += 30)
            for (double k = 0; k <= 200; k += 0.5, t += 0.2)
            {
                bool north = !bothWays || pass % 2 == 0;
                double e = pass * 12, n = north ? k : 200 - k, roll = north ? -slopeDeg : slopeDeg;
                healing.Look(t, new TerrainPoint(e, n, rise * e, north ? 0 : Math.PI, sign * roll + biasDeg, 0, 255),
                    TerrainCheckOutcome.TakeOut, 5);
            }
        return healing;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Todays_passes_prove_the_roll_by_their_heights(bool bothWays)
    {
        var healing = Drive(3, 1, 0, bothWays);
        Assert.That(healing.Proved, Is.True);
        var points = new List<TerrainPoint>();
        Assert.That(healing.Take(double.PositiveInfinity, points), Is.True);
        Assert.That(points, Has.Count.EqualTo(4 * 401));
        Assert.That(healing.Take(double.PositiveInfinity, points), Is.False, "given once");
    }

    [TestCase(-1, 0, true, TestName = "Roll_the_wrong_way_round_both_ways")]
    [TestCase(-1, 0, false, TestName = "Roll_the_wrong_way_round_one_way")]
    [TestCase(1, 2.5, true, TestName = "Roll_zero_wrong_both_ways")]
    [TestCase(1, 2.5, false, TestName = "Roll_zero_wrong_one_way")]
    [TestCase(1, -2.5, true, TestName = "Roll_zero_wrong_the_other_way")]
    public void A_roll_set_up_wrong_is_never_proved(double sign, double bias, bool bothWays)
    {
        foreach (double slope in new[] { 3.0, 6.0 })
        {
            var healing = Drive(slope, sign, bias, bothWays);
            Assert.That(healing.Proved, Is.False, $"on {slope} deg");
            Assert.That(healing.Take(double.PositiveInfinity, new List<TerrainPoint>()), Is.False);
        }
    }

    /// <summary>Fields of terraces are driven a pass here and a pass there (T, 22 Dec 2026): no two side by side, the
    /// whole map wrong. The headland passes they run out onto tell the same: where two ways cross, the pitch and the
    /// heights along one are the ground across the other.</summary>
    [TestCase(1, 0, true)]
    [TestCase(-1, 0, false)]
    [TestCase(1, 2.5, false)]
    [TestCase(1, -2.5, false)]
    public void Passes_far_apart_are_proved_where_the_headland_crosses_them(double sign, double biasDeg, bool proved)
    {
        const double slope = 4;
        var healing = new MapHealing();
        double t = 0, rise = Math.Tan(slope * Math.PI / 180);
        void Pass(double e0, double n0, double heading, double length)
        {
            var g = new GroundGradient(rise, 0);
            for (double k = 0; k <= length; k += 0.5, t += 0.2)
            {
                double e = e0 + Math.Sin(heading) * k, n = n0 + Math.Cos(heading) * k;
                healing.Look(t, new TerrainPoint(e, n, rise * e, heading, sign * g.RollDeg(heading) + biasDeg, g.PitchDeg(heading), 255),
                    TerrainCheckOutcome.TakeOut, 5);
            }
            t += 30;
        }
        Pass(-20, 0, Math.PI / 2, 340);
        Pass(320, 300, -Math.PI / 2, 340);
        foreach (double e in new[] { 0.0, 160, 70, 300 }) Pass(e, -5, 0, 310);
        Assert.That(healing.Proved, Is.EqualTo(proved));
    }

    [Test]
    public void Level_ground_proves_nothing()
    {
        Assert.That(Drive(0.3, 1, 0, true).Proved, Is.False);
        var healing = new MapHealing();
        for (int i = 0; i < 1000; i++)
            healing.Look(i * 0.2, new TerrainPoint(0, i * 0.5, 0, 0, 0.3, 0, 255), TerrainCheckOutcome.Agrees, 0.3);
        Assert.That(healing.Proved, Is.False);
    }

    [Test]
    public void Agreeing_with_the_map_on_a_slope_proves_the_roll_and_a_short_disagreement_waits_too()
    {
        var healing = new MapHealing();
        for (int i = 0; i <= 220; i++)
        {
            bool bump = i is >= 100 and < 105;
            healing.Look(i * 0.2, new TerrainPoint(0, i * 0.5, 0, 0, 3, 0, 255),
                bump ? TerrainCheckOutcome.Disagrees : TerrainCheckOutcome.Agrees, 3);
        }
        Assert.That(healing.Proved, Is.True);
        Assert.That(healing.Waiting, Is.EqualTo(5), "a bank between two passes: the ground as it is, once the roll is proved");
    }

    [Test]
    public void The_newest_points_wait_their_time()
    {
        var healing = Drive(3, 1, 0, true);
        var points = new List<TerrainPoint>();
        healing.Take(40, points);
        Assert.That(points, Has.Count.InRange(200, 202));
    }
}
