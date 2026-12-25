// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>Phase 4 of the plan for steering a passive implement: the chain model, the steering slip, the estimator and
/// the prediction, each held to closed-form answers. The slide simulator holds the gate (<c>EstimatorGateTests</c>).</summary>
public class ChainEstimatorTests
{
    private const double Deg = Math.PI / 180;

    private static readonly ChainSlips NoSlip = new(SlipCoefficients.None, SlipCoefficients.None, SlipCoefficients.None);

    private static ChainGeometry Trailed => new()
    {
        Wheelbase = 3, AntennaAhead = 1.5, AntennaHeight = 3, Kind = ChainKind.Trailed,
        PinBehind = 1.3, ToolToAxle = 5, ToolToWork = 4,
        ImplementAntenna = new AntennaPlace(4.5, 0, 2),
    };

    private static ChainState Driving(double speed, double wheelDeg) => new() { Speed = speed, WheelDeg = wheelDeg, Eta = 1 };

    [Test]
    public void A_trailed_implement_on_a_steady_circle_runs_its_axle_on_the_closed_form_radius()
    {
        var g = Trailed;
        var s = Driving(3, 10);
        ChainModel.Step(ref s, g, NoSlip, 120);
        double r = g.Wheelbase / Math.Tan(10 * Deg);
        // the centre, R right of the rear axle
        double ce = s.E + Math.Cos(s.Heading) * r, cn = s.N - Math.Sin(s.Heading) * r;
        var (pe, pn, ph) = ChainModel.ToolPin(s, g);
        double ae = pe - Math.Sin(ph) * g.ToolToAxle, an = pn - Math.Cos(ph) * g.ToolToAxle;
        double expected = Math.Sqrt(r * r + g.PinBehind * g.PinBehind - g.ToolToAxle * g.ToolToAxle);
        Assert.That(Math.Sqrt(Math.Pow(ae - ce, 2) + Math.Pow(an - cn, 2)), Is.EqualTo(expected).Within(0.01));
    }

    [Test]
    public void An_implement_sliding_downhill_on_a_side_hill_trails_its_slip_uphill_of_the_tractors_heading()
    {
        var g = Trailed;
        var slips = new ChainSlips(SlipCoefficients.None, SlipCoefficients.None, SlipCoefficients.Implement);
        var s = Driving(3, 0);
        s.ImplementRoll = 8;
        ChainModel.Step(ref s, g, slips, 60);
        double beta = ChainModel.ImplementSlip(s, g, SlipCoefficients.Implement);
        Assert.That(beta, Is.GreaterThan(0.01), "the ground falls right: the implement slides right");
        Assert.That(ChainModel.Wrap(s.Psi1 - s.Heading), Is.EqualTo(-beta).Within(1e-4),
            "its axle travels along the line with its heading turned left by the slip");
    }

    /// <summary>What is towed pulls the hitch at the angle it stands at. On the level the fit has that in the curve's own
    /// term; going downhill the weight behind pulls less, and the axle ahead of it slides the other way.</summary>
    [Test]
    public void Downhill_in_a_curve_the_load_behind_moves_the_axles_slip_and_on_the_level_or_straight_it_does_not()
    {
        var both = ChainSlips.For(new ChainGeometry { Kind = ChainKind.TowBetween });
        foreach (var rear in new[] { both.Tractor, both.Tank })
        {
            double joint = 0.2;
            Assert.That(rear.PullSlip(joint, 0), Is.Zero, "on the level it is in the curve's own term");
            Assert.That(rear.PullSlip(0, -8), Is.Zero, "in line behind the tractor nothing pulls sideways");
            Assert.That(rear.PullSlip(joint, -8), Is.LessThan(0), "downhill");
            Assert.That(rear.PullSlip(joint, 8), Is.EqualTo(-SlipCoefficients.UphillShare * rear.PullSlip(joint, -8)).Within(1e-12), "uphill the other way, less of it");
            Assert.That(rear.PullSlip(-joint, -8), Is.EqualTo(-rear.PullSlip(joint, -8)).Within(1e-12), "a curve to the left");
            Assert.That(rear.PullSlip(joint, double.NaN), Is.Zero, "no pitch read is level");
        }
        foreach (var kind in new[] { ChainKind.RearMounted, ChainKind.Trailed })
            Assert.That(ChainSlips.For(new ChainGeometry { Kind = kind }).Tractor.PullSlip(0.2, -8), Is.Zero, $"{kind}: counted, it steered no better");
    }

    [Test]
    public void The_tractor_turns_as_its_wheels_say_times_the_steering_slip()
    {
        var g = Trailed;
        var s = Driving(3, 10);
        s.Eta = 0.8;
        Assert.That(ChainModel.YawRate(s, g), Is.EqualTo(0.8 * 3 * Math.Tan(10 * Deg) / 3).Within(1e-12));
        s.WheelDeg = double.NaN;
        s.YawRateIn = 0.05;
        Assert.That(ChainModel.YawRate(s, g), Is.EqualTo(0.05), "no wheel angle sensor: the yaw rate given");
    }

    [Test]
    public void The_steering_slip_reads_a_steady_turn_and_holds_on_a_straight()
    {
        var eta = new SteeringSlipEstimator();
        double t = 0;
        for (; t < 10; t += 0.1)
        {
            double kin = 3 * Math.Tan(8 * Deg) / 3 / Deg;
            eta.Add(t, 3, 8, 0.7 * kin, 3);
        }
        Assert.That(eta.Eta, Is.EqualTo(0.7).Within(0.005));
        for (; t < 20; t += 0.1) eta.Add(t, 3, 0, 0, 3);
        Assert.That(eta.Measuring, Is.False);
        Assert.That(eta.Eta, Is.EqualTo(0.7).Within(0.005), "held on the straight");
    }

    [Test]
    public void The_steering_slip_is_read_while_the_wheels_keep_turning_with_the_yaw_answering_late()
    {
        // the wheels never held: swung from side to side as a planner steers, the tractor's yaw answering them over
        // the tyres' relaxation length
        var eta = new SteeringSlipEstimator();
        double yaw = 0;
        for (double t = 0; t < 30; t += 0.1)
        {
            double wheel = 8 * Math.Sin(t * 0.7);
            double kin = 3 * Math.Tan(wheel * Deg) / 3 / Deg;
            yaw += (0.6 * kin - yaw) * (1 - Math.Exp(-0.1 * 3 / SteeringSlipEstimator.YawLagMetres));
            eta.Add(t, 3, wheel, yaw, 3);
        }
        Assert.That(eta.SecondsRead, Is.GreaterThan(10));
        Assert.That(eta.Eta, Is.EqualTo(0.6).Within(0.01));
    }

    [Test]
    public void A_moment_of_a_slow_turn_hardly_moves_the_steering_slip_and_a_real_turn_is_read_at_once()
    {
        // coming onto a pass the tractor turns at 2°/s for half a second, the yaw rate read a quarter too high
        var eta = new SteeringSlipEstimator();
        double wheel = Math.Atan(2 * Deg * 3 / 3) / Deg, t = 0;
        for (; t < 0.45; t += 0.1) eta.Add(t, 3, wheel, 2.5, 3);
        Assert.That(eta.SecondsRead, Is.EqualTo(0.5).Within(0.01));
        Assert.That(eta.Eta, Is.EqualTo(1).Within(0.08), "read whole it was 1.25");
        // a turn at 10°/s that turns a fifth less than its wheels, the yaw answering them over the relaxation length
        wheel = Math.Atan(10 * Deg * 3 / 3) / Deg;
        double yaw = 2 * 0.8;
        for (double end = t + 1; t < end; t += 0.1)
        {
            yaw += (8 - yaw) * (1 - Math.Exp(-0.1 * 3 / SteeringSlipEstimator.YawLagMetres));
            eta.Add(t, 3, wheel, yaw, 3);
        }
        Assert.That(eta.Eta, Is.EqualTo(0.8).Within(0.03));
    }

    [Test]
    public void A_hard_fast_turn_whose_tyres_give_way_is_not_kept_as_the_steering_slip_for_the_pass_after_it()
    {
        // a headland turn at 14 km/h: the tyres pushed sideways at 1.7 m/s² turn the tractor a quarter less than its
        // wheels say, on firm ground too; then the way out of it, the yaw dropping quicker than the lag modelled
        var eta = new SteeringSlipEstimator();
        double t = 0, wheel = 25;
        for (; t < 10; t += 0.1) eta.Add(t, 3.9, wheel, 0.75 * 3.9 * Math.Tan(wheel * Deg) / 3 / Deg, 3);
        for (; wheel > 0; t += 0.1, wheel -= 1.2) eta.Add(t, 3.9, wheel, 0.7 * 3.9 * Math.Tan(wheel * Deg) / 3 / Deg, 3);
        Assert.That(eta.Eta, Is.EqualTo(1).Within(0.02), "kept, the wheels were asked a quarter too much on the pass");
        // the same wheels at a walking pace on loose ground: that is steering slip
        for (double end = t + 5; t < end; t += 0.1) eta.Add(t, 1.2, 25, 0.75 * 1.2 * Math.Tan(25 * Deg) / 3 / Deg, 3);
        Assert.That(eta.Eta, Is.EqualTo(0.75).Within(0.01));
    }

    [Test]
    public void On_a_fast_curve_that_is_its_line_the_steering_slip_is_read_and_in_a_turn_by_hand_it_is_not()
    {
        // a 25 m curve at 12 mph, the tyres pushed sideways at 1.1 m/s² and turning the tractor a tenth less than its
        // wheels say: the curve goes on, and so does what the wheels must be asked for it
        double Read(bool planned)
        {
            var est = new ChainEstimator(Trailed, NoSlip) { OnPlannedPath = planned };
            const double v = 5.36, eta = 0.9;
            double yaw = v / 25, wheel = Math.Atan(yaw / eta * 3 / v) / Deg;
            for (double t = 0; t < 5; t += 0.1)
                est.AddTractor(new TractorReading(t, 25 * (1 - Math.Cos(yaw * t)), 25 * Math.Sin(yaw * t), v, yaw * t / Deg, 0, 0, yaw / Deg, wheel));
            return est.SteeringSlip.Eta;
        }
        Assert.Multiple(() =>
        {
            Assert.That(Read(planned: false), Is.EqualTo(0.9).Within(0.01), "steered on its line");
            Assert.That(Read(planned: true), Is.EqualTo(1), "a turn by hand or a U-turn");
        });
    }

    [Test]
    public void The_first_moments_of_a_curve_that_is_its_line_are_read_whole_and_those_of_a_way_onto_a_line_with_care()
    {
        // two tenths of a second of a turn at 6 degrees a second that turns the tractor a fifth less than its wheels say
        double Read(bool onLine)
        {
            var eta = new SteeringSlipEstimator { OnLine = onLine };
            for (int i = 0; i < 3; i++)
                eta.Add(i * 0.1, 4, Math.Atan(6 * Deg * 3 / 4) / Deg, 0.8 * 6, 3);
            return eta.Eta;
        }
        Assert.Multiple(() =>
        {
            Assert.That(Read(onLine: true), Is.EqualTo(0.8).Within(0.001), "a terrace curve starts: the wheels are asked for it at once");
            Assert.That(Read(onLine: false), Is.InRange(0.82, 0.99), "joining a pass such a moment says little of it");
        });
    }

    [Test]
    public void The_steering_slip_is_not_read_on_a_side_hill_where_the_wheels_hold_a_straight_line()
    {
        var eta = new SteeringSlipEstimator();
        for (double t = 0; t < 10; t += 0.1) eta.Add(t, 3, 2, 0.1, 3);
        Assert.That(eta.SecondsRead, Is.Zero);
    }

    /// <summary>Exact fixes of a chain run on the model itself (no slip, no noise), the tractor on a long curve.</summary>
    private static ChainEstimator Converged(ChainGeometry g, out ChainState truth, double seconds = 40)
    {
        var est = new ChainEstimator(g, NoSlip);
        truth = Driving(3, 4);
        for (double t = 0; t <= seconds + 1e-9; t += 0.1)
        {
            if (t > 0) ChainModel.Step(ref truth, g, NoSlip, 0.1);
            var (ae, an) = ChainModel.TractorAntennaGround(truth, g);
            double yaw = ChainModel.YawRate(truth, g) / Deg;
            est.AddTractor(new TractorReading(t, ae, an, 3, truth.Heading / Deg, 0, 0, yaw, 4));
            var (ie, inn, ih) = ChainModel.ImplementAntennaGround(truth, g);
            est.AddImplement(new ImplementReading(t, ie, inn, 0, ih / Deg));
        }
        return est;
    }

    [Test]
    public void The_estimator_finds_the_implement_from_exact_fixes_within_a_centimetre()
    {
        var g = Trailed;
        var est = Converged(g, out var truth);
        var w = est.WorkingPoint;
        var tw = ChainModel.WorkingPoint(truth, g);
        Assert.That(Math.Sqrt(Math.Pow(w.E - tw.E, 2) + Math.Pow(w.N - tw.N, 2)), Is.LessThan(0.01));
        Assert.That(est.HitchAngle, Is.EqualTo(ChainModel.Wrap(truth.Psi1 - truth.Heading)).Within(0.2 * Deg));
    }

    [Test]
    public void The_implement_is_lost_after_three_tenths_of_a_second_without_its_fixes()
    {
        var est = Converged(Trailed, out _, seconds: 5);
        Assert.That(est.ImplementLost(5.0), Is.False);
        Assert.That(est.ImplementLost(5.0 + ChainEstimator.ImplementLostSeconds + 0.05), Is.True);
    }

    [Test]
    public void The_estimator_allocates_nothing_per_fix()
    {
        var g = Trailed;
        var est = Converged(g, out var truth, seconds: 5);
        double t = 5;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            t += 0.1;
            ChainModel.Step(ref truth, g, NoSlip, 0.1);
            var (ae, an) = ChainModel.TractorAntennaGround(truth, g);
            est.AddTractor(new TractorReading(t, ae, an, 3, truth.Heading / Deg, 0, 0, ChainModel.YawRate(truth, g) / Deg, 4));
            var (ie, inn, ih) = ChainModel.ImplementAntennaGround(truth, g);
            est.AddImplement(new ImplementReading(t, ie, inn, 0, ih / Deg));
            ChainPredictor.Ahead(est.State, g, est.Slips, SteeringResponse.Default, stackalloc double[] { 4, 4 }, 0.5, 1);
        }
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [Test]
    public void The_prediction_with_the_wheels_held_is_the_model_run_on()
    {
        var g = Trailed;
        var est = Converged(g, out _);
        var now = est.State;
        var ahead = ChainPredictor.Ahead(now, g, est.Slips, SteeringResponse.Default, stackalloc double[] { now.WheelDeg }, 0.1, 1);
        var run = now;
        ChainModel.Step(ref run, g, est.Slips, 1);
        Assert.That(ahead.E, Is.EqualTo(run.E).Within(1e-6));
        Assert.That(ahead.N, Is.EqualTo(run.N).Within(1e-6));
        Assert.That(ahead.Psi1, Is.EqualTo(run.Psi1).Within(1e-9));
    }

    [Test]
    public void The_prediction_turns_the_wheels_no_faster_than_they_turn()
    {
        var g = Trailed;
        var now = Driving(3, 0);
        var ahead = ChainPredictor.Ahead(now, g, NoSlip, new SteeringResponse(10, 0.01, 0), stackalloc double[] { 30 }, 0.1, 1);
        Assert.That(ahead.WheelDeg, Is.EqualTo(10).Within(0.3));
    }

    /// <summary>The cost of one fix (both receivers, then a 1 s prediction) on a tow-between, the largest chain. Run on the
    /// host itself: <c>dotnet test Tests/AgOpenWeb.Models.Tests/ -c Release --filter FullyQualifiedName~ChainEstimatorTests.Timing</c>.</summary>
    [Test, Explicit("a timing")]
    public void Timing()
    {
        var g = new ChainGeometry
        {
            Wheelbase = 3, AntennaAhead = 1.5, AntennaHeight = 3, Kind = ChainKind.TowBetween, PinBehind = 1.3,
            TankToAxle = 4, TankToRearHitch = 6, ToolToAxle = 3, ToolToWork = 2, ImplementAntenna = new AntennaPlace(2, 0, 2),
        };
        var est = new ChainEstimator(g, NoSlip);
        var truth = Driving(3, 4);
        var sw = new System.Diagnostics.Stopwatch();
        double predict = 0;
        int n = 20000;
        for (int i = 0; i < n; i++)
        {
            double t = i * 0.1;
            ChainModel.Step(ref truth, g, NoSlip, 0.1);
            var (ae, an) = ChainModel.TractorAntennaGround(truth, g);
            var (ie, inn, ih) = ChainModel.ImplementAntennaGround(truth, g);
            if (i == n / 2) sw.Restart();
            est.AddTractor(new TractorReading(t, ae, an, 3, truth.Heading / Deg, 1, 0, ChainModel.YawRate(truth, g) / Deg, 4));
            est.AddImplement(new ImplementReading(t, ie, inn, 1, ih / Deg));
            var ahead = ChainPredictor.Ahead(est.State, g, est.Slips, SteeringResponse.Default, stackalloc double[] { 4 }, 0.1, 1);
            predict += ahead.E;
        }
        sw.Stop();
        TestContext.Out.WriteLine($"{sw.Elapsed.TotalMilliseconds * 1000 / (n / 2):0.0} µs a fix (estimate and a 1 s prediction) {predict:0}");
    }

    // Not steered along its line (a U-turn, a way onto a pass, driven by hand) and for 30 m after it, the receivers'
    // wander and the biases are held (a Schmidt update: still weighed, never moved). Never on a line or a curve, however
    // tight the tractor turns there: the estimate is the same as with no hold at all, to the last digit.
    private static ChainEstimator DriveCircle(double radius, ChainTuning tuning, bool planned)
    {
        var g = Trailed;
        double wheel = Math.Atan(g.Wheelbase / radius) / Deg;
        var est = new ChainEstimator(g, NoSlip, tuning);
        var truth = Driving(3, 0);
        var rnd = new Random(7);
        for (int i = 0; i < 600; i++)
        {
            double t = i * 0.1;
            truth.WheelDeg = i < 100 ? 0 : wheel;
            est.OnPlannedPath = planned && i >= 100 && i < 400;
            if (i > 0) ChainModel.Step(ref truth, g, NoSlip, 0.1);
            var (ae, an) = ChainModel.TractorAntennaGround(truth, g);
            var (ie, inn, ih) = ChainModel.ImplementAntennaGround(truth, g);
            est.AddTractor(new TractorReading(t, ae + 0.03 + 0.01 * rnd.NextDouble(), an + 0.01 * rnd.NextDouble(), 3,
                truth.Heading / Deg, 0, 0, 0, double.NaN));
            est.AddImplement(new ImplementReading(t, ie - 0.02 + 0.01 * rnd.NextDouble(), inn, 0, ih / Deg));
        }
        return est;
    }

    [TestCase(6.0)]
    [TestCase(25.0)]
    [TestCase(200.0)]
    public void Off_a_planned_path_nothing_is_held_however_tight_the_turn(double radius)
    {
        var with = DriveCircle(radius, ChainTuning.Default, planned: false);
        var without = DriveCircle(radius, ChainTuning.Default with { HoldWanderAfterMetres = 0 }, planned: false);
        Assert.That(with.WorkingPoint, Is.EqualTo(without.WorkingPoint), "to the last digit");
        Assert.That(with.State.CurveBias, Is.EqualTo(without.State.CurveBias));
    }

    [Test]
    public void On_a_planned_path_the_wander_and_biases_are_held()
    {
        var with = DriveCircle(6, ChainTuning.Default, planned: true);
        var without = DriveCircle(6, ChainTuning.Default with { HoldWanderAfterMetres = 0 }, planned: true);
        Assert.That(with.WorkingPoint, Is.Not.EqualTo(without.WorkingPoint), "held on the path");
    }
}
