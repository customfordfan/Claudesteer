// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>What of a slip bias is the hill's (<see cref="SlopeShare"/>), and that the biases held through a U-turn go
/// with it (<see cref="ChainEstimator.HeldShift"/>). A whole field on a side slope is <c>ImplementSteerJobs</c> (J22).</summary>
public class SlopeShareTests
{
    private const double Deg = Math.PI / 180;

    private static SlopeShare After(params (double Bias, double Roll, double Seconds)[] passes)
    {
        var share = new SlopeShare();
        share.Reset(1);
        foreach (var (bias, roll, seconds) in passes)
            for (double t = 0; t < seconds; t += 0.1) share.Add(bias, roll, 0.1);
        return share;
    }

    [Test]
    public void One_pass_along_a_side_hill_reads_the_bias_as_the_hills_and_one_on_the_level_as_the_machines()
    {
        Assert.Multiple(() =>
        {
            Assert.That(After((0.7, 5, 60)).PerDegree * 10, Is.EqualTo(1.4).Within(0.2), "5° one way to 5° the other: it changes sides");
            Assert.That(After((0.7, 0.2, 60)).PerDegree * 0.4, Is.EqualTo(0).Within(0.03), "level: it stays");
        });
    }

    [Test]
    public void After_a_pass_each_way_the_hills_part_and_the_machines_are_told_apart()
    {
        Assert.Multiple(() =>
        {
            // the implement pulls 0.6° to the right whichever way it goes
            Assert.That(After((0.6, 5, 120), (0.6, -5, 120)).PerDegree * 10, Is.EqualTo(0).Within(0.12), "the machine's own");
            // and one that slides 0.1° for each degree of roll besides
            Assert.That(After((1.1, 5, 120), (0.1, -5, 120)).PerDegree * 10, Is.EqualTo(1).Within(0.12), "both at once");
        });
    }

    [Test]
    public void No_number_is_no_reading()
    {
        var share = After((0.7, 5, 60));
        double before = share.PerDegree;
        share.Add(double.NaN, 5, 0.1); share.Add(0.7, double.NaN, 0.1); share.Add(0.7, 5, 0); share.Add(0.7, 5, double.NaN);
        Assert.That(share.PerDegree, Is.EqualTo(before));
    }

    // a trailed drill that slides 0.14° for each degree of roll more than the model has it, 90 s along a side hill; then a
    // U-turn and 10 s along the next pass, the hill leaning the other way. The implement's bias at the end, degrees.
    private static (double Before, double After) ThroughAUTurn(double rollDeg, double rollAfterDeg)
    {
        const double perDeg = 0.14;
        var none = new ChainSlips(SlipCoefficients.None, SlipCoefficients.None, SlipCoefficients.None);
        var g = new ChainGeometry
        {
            Wheelbase = 3, AntennaAhead = 1.5, AntennaHeight = 3, Kind = ChainKind.Trailed,
            PinBehind = 1.3, ToolToAxle = 5, ToolToWork = 4, ImplementAntenna = new AntennaPlace(4.5, 0, 2),
        };
        var est = new ChainEstimator(g, none);
        var truth = new ChainState { Speed = 2, Eta = 1 };
        double before = 0;
        const double turnFrom = 90, turnFor = 11;
        for (int i = 0; i < 1110; i++)
        {
            double t = i * 0.1, turned = Math.Clamp((t - turnFrom) / turnFor, 0, 1);
            double roll = rollDeg + (rollAfterDeg - rollDeg) * turned;
            bool turning = turned is > 0 and < 1;
            truth.WheelDeg = turning ? Math.Atan(Math.PI / (turnFor * truth.Speed) * g.Wheelbase) / Deg : 0;
            truth.TractorRoll = truth.ImplementRoll = roll;
            truth.ImplementBias = perDeg * roll * Deg;
            est.OnPlannedPath = turning;
            if (i > 0) ChainModel.Step(ref truth, g, none, 0.1);
            var (ae, an) = ChainModel.TractorAntennaGround(truth, g);
            var (ie, inn, ih) = ChainModel.ImplementAntennaGround(truth, g);
            // the antennas lean with the roll, right side down
            double te = Math.Sin(roll * Deg);
            est.AddTractor(new TractorReading(t, ae + Math.Cos(truth.Heading) * g.AntennaHeight * te, an - Math.Sin(truth.Heading) * g.AntennaHeight * te,
                truth.Speed, truth.Heading / Deg, roll, 0, ChainModel.YawRate(truth, g) / Deg, truth.WheelDeg));
            est.AddImplement(new ImplementReading(t, ie + Math.Cos(ih) * 2 * te, inn - Math.Sin(ih) * 2 * te, roll, ih / Deg));
            if (t < turnFrom) before = est.State.ImplementBias / Deg;
        }
        Assert.That(est.HoldsWander, "still held on the first metres of the pass");
        return (before, est.State.ImplementBias / Deg);
    }

    [Test]
    public void Through_a_U_turn_on_a_side_hill_the_held_slide_changes_sides_with_the_hill()
    {
        var (before, after) = ThroughAUTurn(5, -5);
        TestContext.Out.WriteLine($"the implement's slide {before:F2}° before the turn, {after:F2}° held after it");
        Assert.That(before, Is.EqualTo(0.7).Within(0.1), "read along the first pass");
        Assert.That(after, Is.EqualTo(-0.7).Within(0.2), "held as it was, the plan had the drill slide uphill");
    }

    [Test]
    public void Through_a_turn_that_keeps_the_same_lean_the_held_slide_stays()
    {
        var (before, after) = ThroughAUTurn(5, 5);
        Assert.That(after, Is.EqualTo(before).Within(0.05));
    }
}
