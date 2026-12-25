// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;

namespace AgOpenWeb.Models.Tests;

/// <summary>The stronger learning (phase 11 of the plan for steering a passive implement): the sparse Gaussian process
/// finds a pattern the linear model leaves and nothing in noise, and <see cref="LearnedSlip"/> uses a model only after
/// it beats the linear model on the replays and then steers better in its on-and-off trial. The gate on the slide
/// simulator is <c>StrongerLearningGateTests</c>.</summary>
public class StrongerLearningTests
{
    private const int D = SlipFeatures.Count, B = LearnedSlip.Blocks, Row = (B + 1) * D;

    /// <summary>Replays whose misses a slip of <paramref name="truth"/> (radians, at the scaled features) would take away,
    /// as phase 7's replays give them, with <paramref name="noise"/> metres of noise.</summary>
    private static (double[] Miss, double[] Sens, double[] X) Replays(int n, Func<double[], double> truth, double noise, int seed)
    {
        var rng = new Random(seed);
        var miss = new double[n]; var sens = new double[n * B]; var x = new double[n * Row];
        var p = new double[D];
        for (int i = 0; i < n; i++)
        {
            // the conditions drift through a replay: a bend coming on, a slope changing
            for (int j = 0; j < D; j++) p[j] = rng.NextDouble() * 4 - 2;
            Array.Copy(p, 0, x, i * Row, D);
            double f0 = truth(p), m = 0;
            for (int b = 0; b < B; b++)
            {
                for (int j = 0; j < D; j++) p[j] += (rng.NextDouble() - 0.5) * 0.6;
                Array.Copy(p, 0, x, i * Row + (b + 1) * D, D);
                double s = 0.5 + rng.NextDouble() * 1.5;
                sens[i * B + b] = s;
                m -= s * (truth(p) - f0);
            }
            miss[i] = m + noise * (rng.NextDouble() * 2 - 1) * Math.Sqrt(3);
        }
        return (miss, sens, x);
    }

    // 1° more slip in a curve to the right of 50 m, as much less to the left: a pattern in the curve alone
    private static double Bend(double[] x) => 0.0175 * Math.Tanh(x[3]);

    [Test]
    public void The_model_finds_a_pattern_the_linear_model_leaves_and_takes_most_of_it_off_new_replays()
    {
        var (miss, sens, x) = Replays(800, Bend, 0.002, 1);
        var g = SparseGp.Train(miss, sens, x, 800, B);
        Assert.That(g, Is.Not.Null);
        Assert.That(g!.Explained, Is.GreaterThan(0.5));
        var (m2, s2, x2) = Replays(300, Bend, 0.002, 2);
        double before = 0, after = 0;
        for (int i = 0; i < 300; i++)
        {
            before += m2[i] * m2[i];
            double r = m2[i] + g.MissChange(s2.AsSpan(i * B, B), x2.AsSpan(i * Row, Row), B);
            after += r * r;
        }
        TestContext.Out.WriteLine($"explained {g.Explained:P0} on its own held back, {1 - after / before:P0} on new replays; M {g.M}, length {g.Length}");
        Assert.That(after, Is.LessThan(0.5 * before));
    }

    [Test]
    public void Noise_alone_gives_no_model()
    {
        var (miss, sens, x) = Replays(800, _ => 0, 0.03, 3);
        Assert.That(SparseGp.Train(miss, sens, x, 800, B), Is.Null);
    }

    [Test]
    public void Too_few_replays_give_no_model()
    {
        var (miss, sens, x) = Replays(40, Bend, 0.002, 4);
        Assert.That(SparseGp.Train(miss, sens, x, 40, B), Is.Null);
    }

    [Test]
    public void Far_from_what_it_was_trained_on_the_model_is_not_sure_and_changes_nothing()
    {
        var (miss, sens, x) = Replays(800, Bend, 0.002, 5);
        var g = SparseGp.Train(miss, sens, x, 800, B)!;
        var far = new double[D]; Array.Fill(far, 40);
        g.Predict(far, out double c);
        Assert.That(c, Is.LessThan(0.01));
        Assert.That(LearnedSlip.Change(g, far, g.Predict(new double[D], out _)), Is.EqualTo(0).Within(1e-4));
    }

    [Test]
    public void A_change_is_never_more_than_the_trust_gate_allows()
    {
        var g = new SparseGp
        {
            Inducing = new double[D], Alpha = [1000], VarianceForm = [1], SignalVar = 1, NoiseVar = 0.1, Length = 1,
        };
        Assert.That(Math.Abs(LearnedSlip.Change(g, new double[D], -1000)), Is.EqualTo(ChainModel.MaxMemorySlip).Within(1e-12));
    }

    [Test]
    public void The_inverse_of_a_symmetric_matrix_is_its_inverse()
    {
        double[] a = [4, 1, 0.5, 1, 3, 0.2, 0.5, 0.2, 2];
        var inv = SparseGp.SpdInverse(a, 3)!;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                double s = 0;
                for (int k = 0; k < 3; k++) s += a[i * 3 + k] * inv[k * 3 + j];
                Assert.That(s, Is.EqualTo(i == j ? 1 : 0).Within(1e-9));
            }
    }

    // ---- LearnedSlip: adopted only when better ----

    /// <summary>A learned slip with a model trained on the bend pattern, fed until it is in use.</summary>
    private static LearnedSlip WithModel(ISlipModelTrainer? trainer = null)
    {
        var slip = new LearnedSlip { Trainer = trainer };
        var (miss, sens, x) = Replays(LearnedSlip.MinReplays, Bend, 0.002, 6);
        for (int i = 0; i < LearnedSlip.MinReplays; i++) slip.AddWindow(miss[i], sens.AsSpan(i * B, B), x.AsSpan(i * Row, Row));
        return slip;
    }

    private const int Curve = 2; // SlipFeatures.Region: curved, level

    private static void Beat(LearnedSlip slip, double share, double seconds)
    {
        for (double t = 0; t <= seconds; t += MemoryGainLearner.Every) slip.Replayed(Curve, 1e-4, share * 1e-4, double.NaN);
    }

    /// <summary>Driving on the trial's clock: the implement <paramref name="on"/> metres from its line in the model's
    /// turns and <paramref name="off"/> in the others, in the curve.</summary>
    private static double Drive(LearnedSlip slip, double from, double seconds, double on, double off)
    {
        double t = from;
        for (; t < from + seconds; t += 0.1) slip.Steered(t, Curve, slip.TrialTurn(Curve) ? on : off);
        return t;
    }

    [Test]
    public void A_first_model_is_held_but_steers_nowhere_until_it_wins_a_trial()
    {
        var slip = WithModel();
        Assert.That(slip.InUse, Is.Not.Null);
        Assert.That(slip.SteersAnywhere, Is.False);
        Assert.That(slip.UsedChange([0, 0, 0, 1, 0, 0], 0), Is.EqualTo(0));

        Beat(slip, 0.5, LearnedSlip.AdoptSeconds - 1);
        Assert.That(slip.OnTrialIn(Curve), Is.False, "not on trial before it has beaten the linear model long enough");
        Beat(slip, 0.5, 2);
        Assert.That(slip.OnTrialIn(Curve), Is.True);
        Assert.That(slip.UsedIn(Curve), Is.False, "a better forecast is a trial, never its use at once");
    }

    [Test]
    public void A_model_that_steers_better_in_its_trial_is_used_there()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        Drive(slip, 0, 4 * (LearnedSlip.TrialSeconds + LearnedSlip.TrialPeriod), on: 0.03, off: 0.05);
        Assert.That(slip.UsedIn(Curve), Is.True);
        Assert.That(slip.TrialsWon, Is.EqualTo(1));
        Assert.That(slip.UsedChange([0, 0, 0, 1, 0, 0], slip.InUse!.Predict(new double[D], out _)), Is.Not.EqualTo(0));
    }

    [Test]
    public void A_model_that_steers_no_better_is_refused_and_another_is_tried_only_if_it_forecasts_far_better()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        Drive(slip, 0, 4 * (LearnedSlip.TrialSeconds + LearnedSlip.TrialPeriod), on: 0.05, off: 0.05);
        Assert.That(slip.RefusedIn(Curve), Is.True);
        Assert.That(slip.UsedIn(Curve), Is.False);
        Assert.That(slip.SteersAnywhere, Is.False);
        // the same record again earns no new trial
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        Assert.That(slip.OnTrialIn(Curve), Is.False);
    }

    [Test]
    public void A_trial_that_takes_the_implement_far_off_its_line_ends_at_once()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        double t = Drive(slip, 0, 2 * LearnedSlip.TrialSeconds, on: 0.03, off: 0.03);
        Assert.That(slip.OnTrialIn(Curve), Is.True, "no decision yet");
        // the next turn with the model: the implement 4 times as far off
        while (!slip.TrialTurn(Curve)) t = Drive(slip, t, 0.1, 0.03, 0.03);
        t = Drive(slip, t, LearnedSlip.TrialSettle + 1, on: 0.12, off: 0.03);
        Assert.That(slip.RefusedIn(Curve), Is.True);
        Assert.That(slip.TrialsLost, Is.EqualTo(1));
    }

    [Test]
    public void A_trial_comes_in_and_goes_out_gradually()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        double[] x = [0, 0, 0, 1, 0, 0];
        double f0 = slip.InUse!.Predict(new double[D], out _), full = LearnedSlip.Change(slip.InUse, x, f0);
        double t = 0;
        while (!slip.TrialTurn(Curve)) t = Drive(slip, t, 0.1, 0.03, 0.03);
        Assert.That(slip.UsedChange(x, f0), Is.EqualTo(0), "its first turn is without the model");
        Drive(slip, t, 0.5, 0.03, 0.03);
        double part = slip.UsedChange(x, f0);
        Assert.That(Math.Abs(part), Is.GreaterThan(0).And.LessThan(Math.Abs(full)));
    }

    /// <summary>Bends of 18 s with 6 s of straight between, the implement <paramref name="start"/> metres from its line in
    /// the first half of a bend and <paramref name="end"/> in the second, times <paramref name="withModel"/> while the
    /// model steers.</summary>
    private static double Bends(LearnedSlip slip, double from, int bends, double start, double end, double withModel)
    {
        const int Straight = 0;
        int k = (int)Math.Round(from * 10);
        for (int b = 0; b < bends; b++)
        {
            for (int i = 0; i < 180; i++, k++)
                slip.Steered(k / 10.0, Curve, (i < 90 ? start : end) * (slip.TrialTurn(Curve) ? withModel : 1));
            for (int i = 0; i < 60; i++, k++) slip.Steered(k / 10.0, Straight, 0.02);
        }
        return k / 10.0;
    }

    [Test]
    public void A_trial_compares_whole_bends_with_whole_bends()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        // three times as far off where a bend starts as where it ends, whoever steers: turns by the clock compared one
        // half of a bend with the other
        Bends(slip, 0, 12, start: 0.09, end: 0.03, withModel: 0.85);
        Assert.That(slip.TrialsLost, Is.EqualTo(0));
        Assert.That(slip.UsedIn(Curve), Is.True, "15 % nearer its line in every bend it steered");
    }

    [Test]
    public void A_trial_turn_is_a_whole_bend_and_never_the_same_bend_of_every_pass()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        var turns = new List<bool>();
        double t = 0;
        for (int b = 0; b < 4; b++)
        {
            turns.Add(slip.TrialTurn(Curve));
            t = Bends(slip, t, 1, 0.05, 0.05, 1);
        }
        Assert.That(turns, Is.EqualTo(new[] { false, true, true, false }));
    }

    [Test]
    public void A_model_clearly_better_wins_before_the_whole_time()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        Bends(slip, 0, LearnedSlip.TrialTurns, 0.05, 0.05, withModel: 0.6);
        Assert.That(slip.UsedIn(Curve), Is.True);
    }

    [Test]
    public void Coming_onto_a_line_from_far_off_is_not_measured()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        double t = 0;
        for (int b = 0; b < 12 && slip.OnTrialIn(Curve); b++)
        {
            // a pass joined 2 m off, in the turns without the model only
            if (!slip.TrialTurn(Curve)) { for (int i = 0; i < 30; i++, t += 0.1) slip.Steered(t, Curve, 2); }
            t = Bends(slip, t + 0.05, 1, 0.05, 0.05, 1);
        }
        Assert.That(slip.RefusedIn(Curve), Is.True, "no better in the bends themselves");
    }

    [Test]
    public void A_model_that_won_its_trial_gives_way_only_to_one_that_forecasts_far_better()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        Bends(slip, 0, 12, 0.05, 0.05, withModel: 0.8);
        Assert.That(slip.UsedIn(Curve), Is.True);
        var (miss, sens, x) = Replays(LearnedSlip.RetrainEvery, Bend, 0.002, 7);
        for (int i = 0; i < LearnedSlip.RetrainEvery; i++) slip.AddWindow(miss[i], sens.AsSpan(i * B, B), x.AsSpan(i * Row, Row));
        for (double s = 0; s <= 2 * LearnedSlip.PromoteSeconds; s += MemoryGainLearner.Every) slip.Replayed(Curve, 1e-4, 0.5e-4, 0.4e-4);
        Assert.That(slip.Promotions, Is.EqualTo(0));
        Assert.That(slip.UsedIn(Curve), Is.True, "a forecast a fifth better does not put it out of use");
        for (double s = 0; s <= 20 * LearnedSlip.PromoteSeconds && slip.Promotions == 0; s += MemoryGainLearner.Every) slip.Replayed(Curve, 1e-4, 0.5e-4, 0.1e-4);
        Assert.That(slip.Promotions, Is.EqualTo(1), "one that forecasts far better takes its place, on trial again");
        Assert.That(slip.OnTrialIn(Curve), Is.True);
    }

    [Test]
    public void The_saved_state_keeps_the_model_where_it_is_used_and_the_trials_lost()
    {
        var slip = WithModel();
        Beat(slip, 0.5, LearnedSlip.AdoptSeconds + 1);
        Drive(slip, 0, 4 * (LearnedSlip.TrialSeconds + LearnedSlip.TrialPeriod), on: 0.05, off: 0.05);
        var state = slip.Save();
        var back = new LearnedSlip();
        back.Restore(state);
        Assert.That(back.InUse, Is.EqualTo(slip.InUse));
        Assert.That(back.Save().Lost, Is.EqualTo(state.Lost));
        Assert.That(back.Save().Lost![Curve], Is.EqualTo(1));
    }

    [Test]
    public void A_broken_model_read_back_is_not_used()
    {
        var slip = WithModel();
        var state = slip.Save() with { InUse = slip.InUse! with { Alpha = [double.NaN] } };
        var back = new LearnedSlip();
        back.Restore(state);
        Assert.That(back.InUse, Is.Null);
    }

    /// <summary>Coming to where the ground tips down, the learning reads the pitch the map shows where the tractor will be
    /// when the implement is there, not the level ground the tractor stands on.</summary>
    [Test]
    public void The_learning_reads_the_pitch_ahead_where_a_map_shows_it()
    {
        // a model of the pitch alone: steeper down, more slip
        var steep = new double[D];
        SlipFeatures.Fill(steep, 0, -8, 0, 3, 1);
        var g = new SparseGp { Inducing = steep, Alpha = [0.02], VarianceForm = [1], SignalVar = 1, NoiseVar = 0.1, Length = 3 };
        var slip = new LearnedSlip();
        slip.Restore(new LearnedSlipState(g, [true, true, true, true], new double[4], new double[4], new int[4]));
        Assert.That(slip.InUse, Is.Not.Null);

        // north along a straight; from 12 m on the ground falls 8° ahead. The implement at 0, the tractor 6 m ahead of it
        var line = new LinePreview();
        line.Clear(-5);
        for (int i = 0; i < 90; i++) line.Add(0, -5 + i * LinePreview.Spacing, 0, 0);
        double At(double station, double trust)
        {
            line.TakeLearnedFrom(slip, 0, 6, 0, 0, 0, 3, 1, trust);
            return line.LearnedAt(station);
        }
        Assert.That(At(7, 1), Is.Zero, "no map: the pitch as now");

        for (int i = 0; i < line.Count; i++)
            line.SetGround(i, new GroundGradient(0, line.N(i) >= 12 ? -Math.Tan(8 * Math.PI / 180) : 0));
        double there = At(7, 1);
        Assert.That(Math.Abs(there), Is.GreaterThan(0.001), "the implement at 7 m: the tractor is over the edge");
        Assert.That(At(4, 1), Is.Zero.Within(1e-9), "the implement at 4 m: the tractor is still on the level");
        Assert.That(Math.Abs(At(7, 0.5)), Is.LessThan(Math.Abs(there)).And.GreaterThan(0), "half trusted, less of it");
        Assert.That(At(7, 0), Is.Zero, "a map not trusted: the pitch as now");
    }

    private sealed class Held : ISlipModelTrainer
    {
        public (double[] Miss, double[] Sens, double[] X, int N, Action<SparseGp?> Done)? Job;
        public void Train(double[] miss, double[] sens, double[] x, int n, Action<SparseGp?> done) => Job = (miss, sens, x, n, done);
    }

    [Test]
    public void A_model_trained_away_from_the_cycle_is_taken_at_the_next_replay()
    {
        var trainer = new Held();
        var slip = WithModel(trainer);
        Assert.That(slip.InUse, Is.Null, "nothing until the trainer answers");
        var j = trainer.Job!.Value;
        j.Done(SparseGp.Train(j.Miss, j.Sens, j.X, j.N, B));
        Assert.That(slip.InUse, Is.Null, "taken by the cycle, not by the trainer's thread");
        slip.AddWindow(0, new double[B], new double[Row]);
        Assert.That(slip.InUse, Is.Not.Null);
    }

    [Test]
    public void An_answer_for_another_pair_is_not_taken()
    {
        var trainer = new Held();
        var slip = WithModel(trainer);
        var j = trainer.Job!.Value;
        slip.Clear();
        j.Done(SparseGp.Train(j.Miss, j.Sens, j.X, j.N, B));
        slip.AddWindow(0, new double[B], new double[Row]);
        Assert.That(slip.InUse, Is.Null);
    }
}
