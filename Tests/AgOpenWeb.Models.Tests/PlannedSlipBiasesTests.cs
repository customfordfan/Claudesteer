// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;

namespace AgOpenWeb.Models.Tests;

/// <summary>What the plan takes of the estimator's slips (<see cref="PlannedSlipBiases"/>): as far as each stands out of
/// its estimate's own noise. How it steers is <c>ImplementSteerTurnRigTests</c> and <c>ImplementSteerFullRigTests</c>.</summary>
public class PlannedSlipBiasesTests
{
    private const double Dt = 0.1, Mean = 0.004, Swing = 0.008; // radians

    private static readonly ChainSlips NoSlip = new(SlipCoefficients.None, SlipCoefficients.None, SlipCoefficients.None);

    private static PlannedSlipBiases Biases() => new(new ChainGeometry
    {
        Wheelbase = 3, AntennaAhead = 1.5, AntennaHeight = 3, Kind = ChainKind.Trailed,
        PinBehind = 1.3, ToolToAxle = 5, ToolToWork = 4,
        ImplementAntenna = new AntennaPlace(4.5, 0, 2),
    }, NoSlip, BiasDamping.Default);

    private static LinePreview Line(double curvature)
    {
        var line = new LinePreview();
        line.Clear(0);
        for (int i = 0; i < 100; i++) line.Add(0, i * LinePreview.Spacing, 0, curvature);
        return line;
    }

    /// <summary>The rear slip planned with, on average over the last 6 s of <paramref name="seconds"/> of an estimate that
    /// swings about its mean every 3 s.</summary>
    private static double Planned(PlannedSlipBiases biases, LinePreview line, double seconds, ref bool running, double rollDeg = 0)
    {
        double sum = 0;
        int n = 0, fixes = (int)Math.Round(seconds / Dt);
        for (int i = 0; i < fixes; i++)
        {
            var now = new ChainState { Speed = 2, Eta = 1, TractorRoll = rollDeg, ImplementRoll = rollDeg, RearBias = Mean + Swing * Math.Sin(2 * Math.PI * i * Dt / 3) };
            biases.Apply(ref now, running, Dt, line);
            running = true;
            if (i >= fixes - 60) { sum += now.RearBias; n++; }
        }
        return sum / n;
    }

    [TestCase(6)]
    [TestCase(30)]
    public void Slips_let_go_after_a_hold_are_weighed_as_ones_never_held(double secondsAfter)
    {
        var line = Line(0);
        bool running = false;
        double neverHeld = Planned(Biases(), line, secondsAfter, ref running);

        var biases = Biases();
        biases.Held = true;
        running = false;
        for (int i = 0; i < 600; i++) // a minute round the headland: the estimate held, so it does not move
        {
            var now = new ChainState { Speed = 2, Eta = 1, RearBias = Mean };
            biases.Apply(ref now, running, Dt, line);
            running = true;
        }
        biases.Held = false;
        double afterAHold = Planned(biases, line, secondsAfter, ref running);

        TestContext.Out.WriteLine($"never held {neverHeld:F5}, after a hold {afterAHold:F5} rad of {Mean}");
        Assert.That(neverHeld, Is.LessThan(0.5 * Mean), "an estimate that swings twice its own size is not planned with whole");
        Assert.That(afterAHold, Is.LessThan(0.5 * Mean), "nor after a hold, in which it did not move at all");
    }

    [Test]
    public void On_a_side_hill_a_slip_is_planned_with_before_its_noise_is_known_and_on_level_ground_it_is_not()
    {
        bool running = false;
        double level = Planned(Biases(), Line(0), 8, ref running);
        running = false;
        double sideHill = Planned(Biases(), Line(0), 8, ref running, rollDeg: 8);
        TestContext.Out.WriteLine($"after 8 s: level {level:F5}, side hill {sideHill:F5} rad of {Mean}");
        Assert.That(sideHill, Is.GreaterThan(2 * level), "held back there, the implement ran 3 mm further off its line at 12 mph");
    }

    [Test]
    public void Round_a_bend_a_slip_is_planned_with_whole_however_it_moves()
    {
        bool running = false;
        double onTheStraight = Planned(Biases(), Line(0), 30, ref running);
        running = false;
        double roundTheBend = Planned(Biases(), Line(1 / 25.0), 30, ref running);
        Assert.That(roundTheBend, Is.EqualTo(Mean).Within(0.2 * Mean), "it moves with the bend: that is no noise");
        Assert.That(onTheStraight, Is.LessThan(0.5 * Mean));
    }

    /// <summary>A level, straight pass driven for 30 s with the implement's slip estimated as given; the plan's share then
    /// and the slip planned with.</summary>
    private static (double Share, double Bias) PulledAside(double implementBias, ChainKind kind = ChainKind.Trailed, BiasDamping? damping = null)
    {
        var biases = new PlannedSlipBiases(new ChainGeometry
        {
            Wheelbase = 3, AntennaAhead = 1.5, AntennaHeight = 3, Kind = kind, PinBehind = 1.3, ToolToAxle = 5, ToolToWork = 4,
            ImplementAntenna = new AntennaPlace(4.5, 0, 2),
        }, NoSlip, damping ?? BiasDamping.Default);
        var line = Line(0);
        var now = new ChainState();
        for (int i = 0; i < 300; i++)
        {
            now = new ChainState { Speed = 2, Eta = 1, ImplementBias = implementBias };
            biases.Apply(ref now, i > 0, Dt, line);
        }
        return (biases.PlanShare, now.ImplementBias);
    }

    /// <summary>A 60 ft planter the soil pulls sideways runs 9 cm beside its line on level ground: the slip was estimated
    /// and the plan handed back all the same.</summary>
    [TestCase(0.02)]
    [TestCase(-0.02)]
    public void A_trailed_implement_pulled_aside_on_level_ground_is_planned_for(double bias)
    {
        var (share, planned) = PulledAside(bias);
        Assert.That(share, Is.GreaterThan(0.95));
        Assert.That(planned, Is.EqualTo(bias).Within(0.1 * Math.Abs(bias)));
    }

    [Test]
    public void A_slip_as_small_as_the_receivers_wander_leaves_level_ground_to_the_tractors_own_steering() =>
        Assert.That(PulledAside(0.001).Share, Is.LessThan(0.05));

    [Test]
    public void A_mounted_implement_on_level_ground_is_left_to_the_tractors_own_steering() =>
        Assert.That(PulledAside(0.02, ChainKind.RearMounted).Share, Is.Zero);

    [Test]
    public void With_no_pull_floor_level_ground_is_handed_back_whatever_pulls_the_implement() =>
        Assert.That(PulledAside(0.02, damping: BiasDamping.Default with { PullFloor = 0 }).Share, Is.Zero);
}
