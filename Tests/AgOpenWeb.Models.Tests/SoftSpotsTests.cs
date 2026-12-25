// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.ImplementSteer;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>A soft spot on a slope, read from the tractor's own slide (<see cref="SoftSpots"/>).</summary>
public class SoftSpotsTests
{
    private const double Speed = 5, Dt = 0.1, Deg = Math.PI / 180;
    private static readonly SlipCoefficients Tractor = ChainSlips.Default.Tractor;

    /// <summary>A tractor heading north on a slope, sliding <c>extra</c>(metres driven) radians more than physics.</summary>
    private sealed class Drive(double rollDeg = 8, double curvature = 0)
    {
        public readonly SoftSpots Spots = new();
        private double _t, _e, _n, _heading;
        public double Way { get; private set; }

        public void To(double way, Func<double, double> extra, bool taken = true)
        {
            while (Way < way)
            {
                double slip = Tractor.Rate * curvature + Tractor.Slip(rollDeg, 0, Speed, curvature) + extra(Way);
                _t += Dt; Way += Speed * Dt; _heading += curvature * Speed * Dt;
                _e += Math.Sin(_heading + slip) * Speed * Dt; _n += Math.Cos(_heading + slip) * Speed * Dt;
                Spots.Add(_t, _e, _n, _heading, rollDeg, 0, Speed, taken, Tractor, double.NegativeInfinity, Dt, double.NaN);
            }
        }

        public double Kept(double back) =>
            Spots.Memory.TryRead(_e, _n - back, 0, _t, out double x) ? x : double.NaN;
    }

    [Test]
    public void Sand_on_a_slope_is_known_within_three_metres_of_it_and_kept_where_it_was()
    {
        var d = new Drive();
        d.To(100, _ => 0);
        Assert.That(d.Spots.QuickShare, Is.Zero, "firm ground");
        d.To(103, _ => 2 * Deg);
        Assert.That(d.Spots.QuickShare, Is.EqualTo(1), "3 m into the sand");
        d.To(120, _ => 2 * Deg);
        Assert.That(d.Kept(5), Is.EqualTo(2 * Deg).Within(0.4 * Deg), "the sand 5 m behind the axle");
        Assert.That(d.Kept(40), Is.Zero, "the firm ground before it");
        d.To(120 + SoftSpots.LastsM + 5, _ => 0);
        Assert.That(d.Spots.QuickShare, Is.Zero, "out of the sand");
    }

    [Test]
    public void Sand_on_a_slope_the_other_way_is_read_the_other_way()
    {
        var d = new Drive(rollDeg: -8);
        d.To(100, _ => 0);
        d.To(120, _ => -2 * Deg);
        Assert.That(d.Kept(5), Is.EqualTo(-2 * Deg).Within(0.4 * Deg));
    }

    [Test]
    public void A_steady_crab_and_a_receivers_noise_are_no_soft_spot()
    {
        var random = new Random(1);
        var d = new Drive();
        for (int way = 5; way <= 300; way += 5)
        {
            d.To(way, _ => 1.5 * Deg + (random.NextDouble() - 0.5) * 0.4 * Deg);
            if (way > 30) Assert.That(d.Spots.QuickShare, Is.Zero, $"{way} m");
        }
        Assert.That(d.Kept(5), Is.Zero);
    }

    [Test]
    public void A_tractor_swinging_across_its_line_is_not_followed_quicker()
    {
        var d = new Drive();
        d.To(100, _ => 0);
        // two degrees each way every 16 m, as the tow-between seeder's tractor on the terraces at 6 mph
        d.To(116, w => 2 * Deg * Math.Sin((w - 100) / 16 * 2 * Math.PI));
        for (int way = 118; way < 200; way += 2)
        {
            d.To(way, w => 2 * Deg * Math.Sin((w - 100) / 16 * 2 * Math.PI));
            Assert.That(d.Spots.QuickShare, Is.Zero, $"{way} m");
        }
    }

    /// <summary>Sand crossed 40 m after the last swing: followed quicker after one swing, not after many.</summary>
    [TestCase(1, 1)]
    [TestCase(5, 0)]
    public void A_tractor_that_goes_on_swinging_is_left_calm_for_longer(int swings, double quick)
    {
        var d = new Drive();
        d.To(100, _ => 0);
        double end = 100 + 16 * swings;
        d.To(end, w => 2 * Deg * Math.Sin((w - 100) / 16 * 2 * Math.PI));
        d.To(end + SoftSpots.CalmM + 10, _ => 0);
        d.To(end + SoftSpots.CalmM + 14, _ => 2 * Deg);
        Assert.That(d.Spots.QuickShare, Is.EqualTo(quick));
    }

    /// <summary>On rough ground a lone reading uphill just before the sand is no swing: taken for one, it left the biases
    /// as they were for the first 30 m of the sand. One that goes on for metres is.</summary>
    [TestCase(0.5, 1)]
    [TestCase(4, 0)]
    public void A_lone_reading_uphill_before_the_sand_does_not_hold_it_back(double uphillM, double quick)
    {
        var d = new Drive();
        d.To(100, _ => 0);
        // a fix 3.5 cm off and the next one back is one reading; the tractor sliding uphill for 4 m is many
        if (uphillM < 1) { d.To(100.5, _ => -4 * Deg); d.To(101, _ => 4 * Deg); }
        else d.To(100 + uphillM, _ => -2 * Deg);
        d.To(110, _ => 0);
        d.To(114, _ => 2 * Deg);
        Assert.That(d.Spots.QuickShare, Is.EqualTo(quick));
    }

    [Test]
    public void A_strong_slide_uphill_is_never_kept()
    {
        var d = new Drive();
        d.To(100, _ => 0);
        d.To(120, _ => -2 * Deg);
        Assert.That(d.Kept(5), Is.Zero);
        Assert.That(d.Spots.QuickShare, Is.Zero);
    }

    [Test]
    public void Round_a_curve_nothing_is_read_as_soft()
    {
        var d = new Drive(curvature: 1 / 60.0);
        d.To(60, _ => 0);
        d.To(75, _ => 2 * Deg);
        Assert.That(d.Spots.QuickShare, Is.Zero);
    }

    [Test]
    public void With_a_poor_fix_nothing_is_read()
    {
        var d = new Drive();
        d.To(100, _ => 0);
        d.To(120, _ => 2 * Deg, taken: false);
        Assert.That(d.Spots.QuickShare, Is.Zero);
        Assert.That(d.Spots.Memory.TryRead(0, 115, 0, 30, out double x) && x != 0, Is.False);
    }

    [Test]
    public void Cleared_nothing_is_left()
    {
        var d = new Drive();
        d.To(100, _ => 0);
        d.To(120, _ => 2 * Deg);
        d.Spots.Clear();
        Assert.That(d.Spots.QuickShare, Is.Zero);
        Assert.That(d.Spots.Memory.Readings, Is.Zero);
    }

    [Test]
    public void A_reading_counts_from_nothing_to_whole()
    {
        Assert.That(SoftSpots.Strong(SoftSpots.NothingUnderRad), Is.Zero);
        Assert.That(SoftSpots.Strong(-0.02), Is.EqualTo(-0.02));
        Assert.That(SoftSpots.Strong(0.007), Is.EqualTo(0.0035).Within(1e-9));
    }
}
