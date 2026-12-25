// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>Trains a <see cref="SparseGp"/> away from the GPS cycle (phase 11: "retrained every few minutes in the
/// background while working"). <see cref="Train"/> returns at once; <paramref name="done"/> is called on the trainer's
/// own thread with the model, or null for none. The arrays are the trainer's from then on.</summary>
public interface ISlipModelTrainer
{
    /// <summary>Trains on <paramref name="n"/> replays (<see cref="SparseGp.Train"/>'s arrays).</summary>
    void Train(double[] miss, double[] sens, double[] x, int n, Action<SparseGp?> done);
}

/// <summary>What the stronger learning holds for one tractor and implement: the model in use and, for each part of the
/// field (<see cref="SlipFeatures.Region"/>), whether it is used there and its record there against the linear model.
/// Saved with the pair (<see cref="MemoryGainState.Slip"/>).</summary>
public sealed record LearnedSlipState(SparseGp? InUse, bool[] UsedIn, double[] InUseScores, double[] LinearScores, int[] Replays)
{
    /// <summary>Trials lost in each part of the field (<see cref="LearnedSlip.MaxLost"/>); null in a state saved before.</summary>
    public int[]? Lost { get; init; }
}

/// <summary>
/// The stronger learning (phase 11 of the plan, "Stronger learning: background sparse Gaussian process candidate, used
/// only where it out-scores the linear model"). The linear model is phase 7's (<see cref="MemoryGainLearner"/>: physics,
/// the ground's memory times a learned gain, and the live bias the estimator finds from the implement's own GPS, which
/// the planner holds the same over its whole horizon). Where the slip changes with the conditions in a way the physics
/// does not have quite right (a bend pulled harder than its coefficients say, a slope the implement answers late), the
/// bias held is wrong as soon as the conditions ahead change, and the plan with it.
///
/// <para>What it learns from: phase 7's replays, two seconds along the tractor's actual path (never its plan: a tractor
/// steering badly teaches it nothing). For each it keeps the working point's miss with the linear model, how much a
/// little more slip in each quarter of the replay moves that miss (<see cref="Probe"/>), and the conditions
/// (<see cref="SlipFeatures"/>) at the start and in each quarter. A <see cref="SparseGp"/> f is trained on them, away
/// from the cycle, so that its change from the conditions at the start, <c>c(x) (f(x) − f(x_0))</c> added to the slip,
/// takes the misses away; c is its confidence. The planner is given that change at each point ahead
/// (<see cref="LinePreview.TakeLearnedFrom"/>): where it has seen nothing like it c is 0 and the plan is phase 7's
/// exactly, and it never moves a slip by more than the trust gate's 3°. (Learning the live bias itself was tried first:
/// on the slide simulator even the estimator's own bias over the next two seconds, known in advance, made the replays'
/// misses larger, not smaller.)</para>
///
/// <para><b>Adopted only when better</b>, as the plan has it. Every model in hand is scored on the replays against the
/// linear model, in each part of the field apart (<see cref="SlipFeatures.Region"/>). The model in use is used in a part
/// only after beating the linear model there by <see cref="BeatShare"/> for <see cref="AdoptSeconds"/> of replays, and
/// stops being used there as soon as it does not beat it for <see cref="DropSeconds"/>. A model trained again replaces
/// the one in use only after beating it, all parts together, by <see cref="PromoteShare"/> for
/// <see cref="PromoteSeconds"/>: several minutes.</para>
///
/// <para>Training: every <see cref="RetrainEvery"/> replays, on the last <see cref="Capacity"/>, by <see cref="Trainer"/>
/// on its own thread; with none (the slide simulator, the tests) on the caller's thread at once.</para>
///
/// <para>Thread: its owner's (the GPS cycle); a model trained elsewhere crosses once, whole, when the cycle takes it.
/// Nothing allocated per fix (the training's copies every few minutes).</para>
/// </summary>
public sealed class LearnedSlip
{
    /// <summary>Each replay is looked at in this many parts.</summary>
    public const int Blocks = 4;
    /// <summary>The slip added in one part to see how it moves the miss (radians, about 0.1°).</summary>
    public const double Probe = 0.002;
    /// <summary>The replays kept for training (about 30 minutes of them).</summary>
    public const int Capacity = 4000;
    /// <summary>The first training after this many replays (a minute of them), then every <see cref="RetrainEvery"/>
    /// more (two minutes). Simulator-only values.</summary>
    public const int MinReplays = 120;
    public const int RetrainEvery = 240;
    /// <summary>A model is used in a part of the field after its score there is under this share of the linear model's ...</summary>
    public const double BeatShare = 0.9;
    /// <summary>... for this many seconds of replays (Simulator-only value).</summary>
    public const double AdoptSeconds = 60;
    /// <summary>It stops being used there after this many seconds of replays not under the linear model's score.</summary>
    public const double DropSeconds = 10;
    /// <summary>A newer model replaces the one in use when its score is under this share of it for <see cref="PromoteSeconds"/>.</summary>
    public const double PromoteShare = 0.95;
    public const double PromoteSeconds = 120;
    /// <summary>The scores weigh the last this many replays most.</summary>
    public const int ScoreMemory = 200;
    /// <summary>On trial in a part of the field, the model steers one time the implement comes to such a part and not
    /// another, a whole bend at a time: with and without it are then compared over the same places. (Turns of 10 seconds
    /// compared one half of a bend with the other: the implement is furthest off where a bend starts and ends, so what
    /// was judged was where the turn fell, and a model that steered 2 cm better lost three trials of three.) The turns go
    /// off, on, on, off, on, off, off, on ...: with two bends to a pass, turn about would give one bend always to the
    /// model. A stay longer than this many seconds is several turns ...</summary>
    public const double TrialPeriod = 30;
    /// <summary>... the first this many seconds after a change within a stay left out (the steering still answering it) ...</summary>
    public const double TrialSettle = 4;
    /// <summary>... out of that part of the field for this many seconds, the stay is over (a flicker of the slope or the
    /// curve is not) ...</summary>
    public const double TrialAway = 2;
    /// <summary>... the implement further than this from its line (metres: coming onto a pass, brought round by hand) left
    /// out ...</summary>
    public const double TrialFarM = 0.3;
    /// <summary>... at least this many turns before anything is judged ...</summary>
    public const int TrialTurns = 4;
    /// <summary>A trial's turn comes in and goes out over this many seconds, not at once: a step in the plan is a jolt of
    /// its own.</summary>
    public const double TrialRamp = 2;
    /// <summary>... until each has this many seconds measured there (Simulator-only value) ...</summary>
    public const double TrialSeconds = 60;
    /// <summary>... and it is used there when the implement's mean square distance from its line with it is under this
    /// share of the distance without it; otherwise it is not tried there again until another model is in use.</summary>
    public const double TrialShare = 0.9;
    /// <summary>A trial is stopped once both turns have this many seconds measured and the implement is further from its
    /// line with the model by more than <see cref="TrialEarlyWorse"/> times (mean squares; Simulator-only values).</summary>
    public const double TrialEarlySeconds = 20;
    /// <summary>In a turn with the model, the implement further from its line than this many times its usual distance
    /// there without it (root mean square), and than <see cref="TrialHarmPeak"/> times the furthest it was there without
    /// it, for <see cref="TrialHarmSeconds"/> in all ends the trial at once, lost.</summary>
    public const double TrialHarm = 2;
    public const double TrialHarmSeconds = 0.5;
    /// <summary>See <see cref="TrialHarm"/>: where a bend starts the implement is as far off without the model too.</summary>
    public const double TrialHarmPeak = 1.2;
    /// <summary>After a trial lost in a part of the field, another model is tried there only when its score is under this
    /// share of the linear model's ...</summary>
    public const double RetryShare = 0.6;
    /// <summary>... and none after this many lost there.</summary>
    public const int MaxLost = 2;
    public const double TrialEarlyWorse = 1.3;

    /// <summary>The numbers as set (TEMPORARY, TemporaryTuning); by default the constants.</summary>
    public TemporaryTuning Set { get; set; } = TemporaryTuning.Default;

    private const int D = SlipFeatures.Count, Row = (Blocks + 1) * D;
    private readonly double[] _miss = new double[Capacity], _sens = new double[Capacity * Blocks], _x = new double[Capacity * Row];
    private int _head, _count, _sinceTraining;

    private SparseGp? _inUse, _candidate;
    private Arrival? _arrived;
    private bool _training;
    private readonly bool[] _usedIn = new bool[SlipFeatures.Regions];
    private readonly double[] _linear = new double[SlipFeatures.Regions], _inUseScore = new double[SlipFeatures.Regions],
        _candidateScore = new double[SlipFeatures.Regions], _beat = new double[SlipFeatures.Regions],
        _notBeat = new double[SlipFeatures.Regions];
    private readonly int[] _replays = new int[SlipFeatures.Regions], _candidateReplays = new int[SlipFeatures.Regions];
    private double _promote, _inUseAll, _candidateAll;
    private int _allReplays;
    private readonly bool[] _trialIn = new bool[SlipFeatures.Regions], _refused = new bool[SlipFeatures.Regions];
    private readonly double[] _onSq = new double[SlipFeatures.Regions], _onT = new double[SlipFeatures.Regions],
        _offSq = new double[SlipFeatures.Regions], _offT = new double[SlipFeatures.Regions], _harm = new double[SlipFeatures.Regions];
    private readonly int[] _lost = new int[SlipFeatures.Regions];
    private readonly double[] _strength = new double[SlipFeatures.Regions], _stay = new double[SlipFeatures.Regions],
        _away = new double[SlipFeatures.Regions], _peakSq = new double[SlipFeatures.Regions], _settle = new double[SlipFeatures.Regions];
    private readonly int[] _turn = new int[SlipFeatures.Regions];
    private double _lastSteeredT = double.NaN;

    private sealed record Arrival(SparseGp? Model, int Generation);
    private int _generation;

    /// <summary>Trains away from the cycle; null: on the caller's thread at once.</summary>
    public ISlipModelTrainer? Trainer { get; set; }

    public SparseGp? InUse => _inUse;
    public SparseGp? Candidate => _candidate;
    public bool UsedIn(int region) => _usedIn[region];
    public bool UsedAnywhere => _inUse is not null && Array.IndexOf(_usedIn, true) >= 0;
    /// <summary>On trial in a part of the field (<see cref="TrialPeriod"/>).</summary>
    public bool OnTrialIn(int region) => _trialIn[region];
    /// <summary>Steering somewhere now: used there, or on trial there and in its turn to steer.</summary>
    public bool SteersAnywhere
    {
        get
        {
            if (_inUse is null) return false;
            for (int r = 0; r < SlipFeatures.Regions; r++) if (_usedIn[r] || (_trialIn[r] && _strength[r] > 0)) return true;
            return false;
        }
    }
    /// <summary>The turn of a trial in a part of the field, now or the next time the implement comes to one: true, the
    /// model steers there.</summary>
    public bool TrialTurn(int region) => (System.Numerics.BitOperations.PopCount((uint)_turn[region]) & 1) != 0;
    /// <summary>Parts of the field where the trial found the steering no better with the model (until another model).</summary>
    public bool RefusedIn(int region) => _refused[region];
    public int TrialsWon { get; private set; }
    public int TrialsLost { get; private set; }
    public int Windows => _count;
    public int Trainings { get; private set; }
    public int Promotions { get; private set; }
    public double LinearScore(int region) => _linear[region];
    public double InUseScore(int region) => _inUseScore[region];
    public int RegionReplays(int region) => _replays[region];

    public LearnedSlipState Save() => new(_inUse, (bool[])_usedIn.Clone(), (double[])_inUseScore.Clone(),
        (double[])_linear.Clone(), (int[])_replays.Clone()) { Lost = (int[])_lost.Clone() };

    public void Restore(LearnedSlipState? state)
    {
        if (state is null || state.UsedIn is null || state.UsedIn.Length != SlipFeatures.Regions
            || state.InUseScores?.Length != SlipFeatures.Regions || state.LinearScores?.Length != SlipFeatures.Regions
            || state.Replays?.Length != SlipFeatures.Regions) return;
        if (state.InUse is { } g && !Usable(g)) return;
        _inUse = state.InUse;
        for (int r = 0; r < SlipFeatures.Regions; r++)
        {
            _usedIn[r] = _inUse is not null && state.UsedIn[r];
            _inUseScore[r] = Finite(state.InUseScores[r]);
            _linear[r] = Finite(state.LinearScores[r]);
            _replays[r] = Math.Max(0, state.Replays[r]);
            _lost[r] = state.Lost?.Length == SlipFeatures.Regions ? Math.Clamp(state.Lost[r], 0, MaxLost) : 0;
        }
        static double Finite(double v) => double.IsFinite(v) && v >= 0 ? v : 0;
    }

    /// <summary>A model read from a file is used only when it is whole.</summary>
    private static bool Usable(SparseGp g)
    {
        int m = g.Alpha?.Length ?? 0;
        if (m == 0 || g.Inducing?.Length != m * D || g.VarianceForm?.Length != m * m) return false;
        if (!double.IsFinite(g.Mean) || !(g.SignalVar > 0) || !(g.Length > 0)) return false;
        foreach (double v in g.Alpha) if (!double.IsFinite(v)) return false;
        foreach (double v in g.Inducing) if (!double.IsFinite(v)) return false;
        foreach (double v in g.VarianceForm) if (!double.IsFinite(v)) return false;
        return true;
    }

    /// <summary>One replay (<see cref="MemoryGainLearner"/>): the working point's miss with the linear model (metres),
    /// how much <see cref="Probe"/> more slip in each part moves it (per radian), and the scaled features at the start and
    /// in each part (<see cref="Blocks"/> + 1 rows). Also takes a model the background has finished.</summary>
    public void AddWindow(double miss, ReadOnlySpan<double> sens, ReadOnlySpan<double> x)
    {
        TakeArrived();
        if (!double.IsFinite(miss)) return;
        for (int b = 0; b < Blocks; b++) if (!double.IsFinite(sens[b])) return;
        _miss[_head] = miss;
        sens[..Blocks].CopyTo(_sens.AsSpan(_head * Blocks, Blocks));
        x[..Row].CopyTo(_x.AsSpan(_head * Row, Row));
        _head = (_head + 1) % Capacity;
        if (_count < Capacity) _count++;
        _sinceTraining++;
        if (!_training && _count >= Set.MinReplays && (Trainings == 0 || _sinceTraining >= Set.MinReplays * (RetrainEvery / MinReplays))) StartTraining();
    }

    private void StartTraining()
    {
        _sinceTraining = 0;
        Trainings++;
        // oldest first, so the replays held back to choose the model's settings are the newest
        int n = _count;
        var miss = new double[n];
        var sens = new double[n * Blocks];
        var x = new double[n * Row];
        int start = (_head - n + Capacity) % Capacity;
        for (int i = 0; i < n; i++)
        {
            int k = (start + i) % Capacity;
            miss[i] = _miss[k];
            Array.Copy(_sens, k * Blocks, sens, i * Blocks, Blocks);
            Array.Copy(_x, k * Row, x, i * Row, Row);
        }
        if (Trainer is { } trainer)
        {
            _training = true;
            int gen = _generation;
            trainer.Train(miss, sens, x, n, g => Interlocked.Exchange(ref _arrived, new Arrival(g, gen)));
        }
        else Take(SparseGp.Train(miss, sens, x, n, Blocks));
    }

    private void TakeArrived()
    {
        var a = Interlocked.Exchange(ref _arrived, null);
        if (a is null) return;
        if (a.Generation != _generation) return;
        _training = false;
        Take(a.Model);
    }

    private void Take(SparseGp? g)
    {
        if (g is null || !Usable(g)) return;
        if (_inUse is null)
        {
            // the first model is in use at once: it still steers nowhere until it beats the linear model in a part
            _inUse = g;
            Array.Clear(_inUseScore); Array.Clear(_beat); Array.Clear(_notBeat); Array.Clear(_usedIn);
            ClearTrials();
            _inUseAll = 0;
            return;
        }
        _candidate = g;
        Array.Clear(_candidateScore); Array.Clear(_candidateReplays);
        _candidateAll = 0; _allReplays = 0; _promote = 0;
    }

    /// <summary>The correction <paramref name="model"/> gives at the scaled features <paramref name="x"/> against
    /// <paramref name="referenceMean"/> (its value at the conditions now), radians, within the trust gate.</summary>
    public static double Change(SparseGp model, ReadOnlySpan<double> x, double referenceMean)
    {
        double mu = model.Predict(x, out double c);
        return Math.Clamp(c * (mu - referenceMean), -ChainModel.MaxMemorySlip, ChainModel.MaxMemorySlip);
    }

    /// <summary>The correction the model in use gives the planner at <paramref name="x"/>: 0 where it is not used
    /// (<see cref="UsedIn"/>), or it has seen nothing like it.</summary>
    public double UsedChange(ReadOnlySpan<double> x, double referenceMean)
    {
        if (_inUse is not { } g) return 0;
        int r = SlipFeatures.Region(x);
        if (_usedIn[r]) return Change(g, x, referenceMean);
        if (!_trialIn[r] || _strength[r] <= 0) return 0;
        return _strength[r] * Change(g, x, referenceMean);
    }

    /// <summary>The implement's distance from its line (metres) at <paramref name="t"/> (seconds), the implement in
    /// <paramref name="region"/>: the trial's measure (<see cref="TrialPeriod"/>), only while driving on a line with the
    /// implement steering on.</summary>
    public void Steered(double t, int region, double lateral)
    {
        double dt = t - _lastSteeredT;
        _lastSteeredT = t;
        if (!(dt > 0 && dt < 1) || !double.IsFinite(lateral)) return;
        for (int r = 0; r < SlipFeatures.Regions; r++)
        {
            if (!_trialIn[r]) continue;
            // in and out gradually: most of it while the implement is elsewhere, before the bend it is for
            _strength[r] = Math.Clamp(_strength[r] + (TrialTurn(r) ? dt : -dt) / TrialRamp, 0, 1);
            if (r == region || _stay[r] <= 0) continue;
            _away[r] += dt;
            if (_away[r] < TrialAway) continue;
            bool counts = _stay[r] >= TrialSettle;
            _stay[r] = _away[r] = _settle[r] = 0;
            if (counts) NextTurn(r);
        }
        if (region < 0 || region >= SlipFeatures.Regions || !_trialIn[region]) return;
        bool on = TrialTurn(region);
        _away[region] = 0;
        _stay[region] += dt;
        _settle[region] -= dt;
        if (_settle[region] <= 0 && _strength[region] == (on ? 1 : 0))
        {
            double sq = lateral * lateral;
            bool far = Math.Abs(lateral) > TrialFarM;
            if (on)
            {
                if (!far) { _onSq[region] += sq * dt; _onT[region] += dt; }
                // the implement well outside what it does without the model there: the trial ends at once, lost
                if (_offT[region] >= TrialEarlySeconds / 2 && sq > TrialHarmPeak * TrialHarmPeak * _peakSq[region]
                    && sq > Set.TrialHarm * Set.TrialHarm * (_offSq[region] / _offT[region]))
                {
                    _harm[region] += dt;
                    if (_harm[region] >= TrialHarmSeconds) { EndTrial(region, false); return; }
                }
            }
            else
            {
                if (!far) { _offSq[region] += sq * dt; _offT[region] += dt; }
                _peakSq[region] = Math.Max(_peakSq[region], sq);
            }
        }
        if (_stay[region] < TrialPeriod) return;
        _stay[region] = 0;
        _settle[region] = TrialSettle;
        NextTurn(region);
    }

    /// <summary>A turn of a trial is over; judged after as many turns with the model as without.</summary>
    private void NextTurn(int region)
    {
        int turns = ++_turn[region];
        if (turns < TrialTurns || (turns & 1) != 0) return;
        if (_onT[region] < TrialEarlySeconds || _offT[region] < TrialEarlySeconds) return;
        double ratio = _onSq[region] / _onT[region] / Math.Max(1e-9, _offSq[region] / _offT[region]);
        // clearly worse with it, the trial is stopped early, so trying costs little; clearly better, by the same measure, it
        // is won early
        if (ratio < TrialEarlyWorse && ratio > 1 / TrialEarlyWorse && (_onT[region] < Set.TrialSeconds || _offT[region] < Set.TrialSeconds)) return;
        EndTrial(region, ratio < TrialShare);
    }

    private void EndTrial(int region, bool won)
    {
        _trialIn[region] = false;
        ClearTrial(region);
        if (won) { _usedIn[region] = true; TrialsWon++; }
        else { _refused[region] = true; _lost[region]++; TrialsLost++; }
    }

    /// <summary>A trial in <paramref name="region"/> for a model whose score there is <paramref name="score"/>: after a
    /// trial lost there, only for a model that forecasts far better (<see cref="RetryShare"/>), and never after
    /// <see cref="MaxLost"/> lost.</summary>
    private bool MayTry(int region, double score) =>
        _lost[region] < MaxLost && score < (_lost[region] == 0 ? Set.BeatShare : RetryShare) * _linear[region];

    private void ClearTrials()
    {
        Array.Clear(_trialIn); Array.Clear(_refused);  // _lost is kept: it is the pair's, not the model's
        for (int r = 0; r < SlipFeatures.Regions; r++) ClearTrial(r);
    }

    private void ClearTrial(int r)
    {
        _onSq[r] = _onT[r] = _offSq[r] = _offT[r] = _harm[r] = _peakSq[r] = 0;
        _strength[r] = _stay[r] = _away[r] = _settle[r] = 0;
        _turn[r] = 0;
    }

    /// <summary>A replay scored (<see cref="MemoryGainLearner"/>): the part of the field it started in, and the square of
    /// the working point's miss two seconds on with the linear model alone, with the model in use and with the newer one
    /// (NaN: no such model).</summary>
    public void Replayed(int region, double linear, double inUse, double candidate)
    {
        if (!double.IsFinite(linear) || region < 0 || region >= SlipFeatures.Regions) return;
        int n = ++_replays[region];
        double w = 1.0 / Math.Min(n, ScoreMemory);
        _linear[region] += (linear - _linear[region]) * w;
        if (_inUse is not null && double.IsFinite(inUse))
        {
            _inUseScore[region] += (inUse - _inUseScore[region]) * w;
            if (_inUseScore[region] < Set.BeatShare * _linear[region])
            {
                _notBeat[region] = 0;
                _beat[region] += MemoryGainLearner.Every;
                // beating it on the replays earns a trial on the line, never its use at once: on the slide simulator a
                // better forecast steered worse as often as better
                if (_beat[region] >= AdoptSeconds && !_usedIn[region] && !_trialIn[region] && !_refused[region]
                    && MayTry(region, _inUseScore[region]))
                    _trialIn[region] = true;
            }
            else
            {
                _beat[region] = 0;
                if (_inUseScore[region] >= _linear[region])
                {
                    _notBeat[region] += MemoryGainLearner.Every;
                    if (_notBeat[region] >= DropSeconds)
                    {
                        _usedIn[region] = false;
                        _trialIn[region] = false;
                        ClearTrial(region);
                    }
                }
            }
        }
        if (_inUse is not null && _candidate is not null && double.IsFinite(inUse) && double.IsFinite(candidate))
        {
            int c = ++_candidateReplays[region];
            double wc = 1.0 / Math.Min(c, ScoreMemory);
            _candidateScore[region] += (candidate - _candidateScore[region]) * wc;
            int all = ++_allReplays;
            double wa = 1.0 / Math.Min(all, ScoreMemory);
            _inUseAll += (inUse - _inUseAll) * wa;
            _candidateAll += (candidate - _candidateAll) * wa;
            // one that won its trial on the line gives way only to one that forecasts far better: a better forecast
            // steers worse as often as better, and the newer one has its own trial to win
            if (_candidateAll < (Array.IndexOf(_usedIn, true) >= 0 ? RetryShare : PromoteShare) * _inUseAll)
            {
                _promote += MemoryGainLearner.Every;
                if (_promote >= PromoteSeconds) Promote();
            }
            else _promote = 0;
        }
    }

    private void Promote()
    {
        _inUse = _candidate;
        _candidate = null;
        Promotions++;
        // the newer model's own record in each part carries over; it steers nowhere until it has won its own trial
        ClearTrials();
        for (int r = 0; r < SlipFeatures.Regions; r++)
        {
            _inUseScore[r] = _candidateScore[r];
            _beat[r] = 0; _notBeat[r] = 0;
            _trialIn[r] = _candidateReplays[r] > 0 && MayTry(r, _candidateScore[r]);
            _usedIn[r] = false;
        }
        _promote = 0; _allReplays = 0;
    }

    /// <summary>Everything forgotten: no model, no replays (another tractor or implement).</summary>
    public void Clear()
    {
        _inUse = null; _candidate = null;
        _generation++; _training = false;
        _count = 0; _head = 0; _sinceTraining = 0;
        Array.Clear(_usedIn); Array.Clear(_linear); Array.Clear(_inUseScore); Array.Clear(_candidateScore);
        Array.Clear(_beat); Array.Clear(_notBeat); Array.Clear(_replays); Array.Clear(_candidateReplays);
        _promote = 0; _inUseAll = 0; _candidateAll = 0; _allReplays = 0;
        ClearTrials();
        Array.Clear(_lost);
        _lastSteeredT = double.NaN;
    }
}
