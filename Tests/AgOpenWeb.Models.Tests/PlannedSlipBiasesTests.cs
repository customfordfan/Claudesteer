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
}
