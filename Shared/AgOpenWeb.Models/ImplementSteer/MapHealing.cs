// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// Which of today's points replace the map's where the live check (<see cref="TerrainMapCheck"/>) took it out. The tractor
/// and the map disagreeing there has two causes that look alike: the ground was changed since it was logged (the map is to
/// be put right), or the tractor's roll or pitch is wrong (its sign, its zero: the map is right and must not be spoilt). So
/// the points of such a stretch wait until the tractor's readings are proved on this job, either way:
/// <list type="bullet">
/// <item>they agreed with the map over <see cref="ProofM"/> metres of ground sloping at least <see cref="ProofSlopeDeg"/>
/// across the tractor (a roll the wrong way round agrees with a map on level ground only);</item>
/// <item>or the heights of today's own driving say the same as they do: between two places near each other, on passes side
/// by side or where one way crosses another (a headland pass and the passes that run out onto it: fields of terraces are
/// driven a pass here and a pass there, T, 22 Dec 2026), the ground rises by what the readings at both of them give, and neither reads to one side of it by more than <see cref="MaxBiasDeg"/> (a roll
/// zero set wrong: passes driven both ways would hide it) (RTK heights, no map needed: the whole field may have
/// changed).</item>
/// </list>
/// Never proved, the points are never given and the map stays as it was, taken out for the job only.
///
/// <para>Not shared: the caller locks. Allocates only as its lists grow, a sample every <see cref="SampleM"/> metres.
/// Values Simulator-only.</para>
/// </summary>
public sealed class MapHealing
{
    public const double ProofM = 100, ProofSlopeDeg = 1.5;
    public const double SampleM = 3.0;
    /// <summary>Two samples are compared, of passes side by side or crossing: this far apart across the tractor, and no more than
    /// <see cref="AlongM"/> along it, the other driven at least <see cref="ApartSeconds"/> before.</summary>
    public const double MinAcrossM = 3, MaxAcrossM = 20, AlongM = 1.6, ApartSeconds = 20;
    /// <summary>Pairs needed, and the slope between them (root mean square, degrees) that shows anything.</summary>
    public const int MinPairs = 30;
    public const double PairSlopeDeg = 1.5;
    /// <summary>The heights' rise for the readings' (1: the same), and how closely they go together.</summary>
    public const double MinShare = 0.6, MaxShare = 1.5, MinFit = 0.8;
    /// <summary>How far the roll may read to the tractor's right or left of what the heights give, degrees, on average.</summary>
    public const double MaxBiasDeg = 1.0;
    /// <summary>Points waiting at most: some 10 km of ground. More are not kept.</summary>
    public const int MaxWaiting = 40_000;

    private const double BucketM = 10;
    private readonly record struct Sample(double E, double N, double Up, double HeadingRad, GroundGradient Slope, double T);
    private readonly Dictionary<long, List<Sample>> _samples = new();
    private readonly List<(TerrainPoint P, double T)> _spell = new(), _waiting = new();
    private double _agreedM, _lastE = double.NaN, _lastN, _sampleE = double.NaN, _sampleN;
    private double _pp, _pa, _aa, _bias;
    private int _biases;
    private int _pairs;

    /// <summary>The tractor's roll and pitch are proved on this job.</summary>
    public bool Proved { get; private set; }
    /// <summary>Points waiting to be given, or to be proved.</summary>
    public int Waiting => _waiting.Count;

    public void Reset()
    {
        _samples.Clear(); _spell.Clear(); _waiting.Clear();
        _agreedM = 0; _lastE = _sampleE = double.NaN;
        _pp = _pa = _aa = _bias = 0; _pairs = _biases = 0;
        Proved = false;
    }

    /// <summary>One point of the ground at <paramref name="t"/> seconds, with what the live check said of it and the map's
    /// roll there (NaN: no map).</summary>
    public void Look(double t, in TerrainPoint p, TerrainCheckOutcome outcome, double mapRollDeg)
    {
        double ds = Math.Sqrt((p.E - _lastE) * (p.E - _lastE) + (p.N - _lastN) * (p.N - _lastN));
        _lastE = p.E; _lastN = p.N;
        bool moving = ds is > 0 and < 5;
        if (moving && outcome == TerrainCheckOutcome.Agrees && Math.Abs(mapRollDeg) >= ProofSlopeDeg)
            _agreedM += ds;
        switch (outcome)
        {
            case TerrainCheckOutcome.Disagrees: _spell.Add((p, t)); break;
            case TerrainCheckOutcome.TakeOut:
                _spell.Add((p, t));
                if (_waiting.Count + _spell.Count <= MaxWaiting) _waiting.AddRange(_spell);
                _spell.Clear();
                break;
            default:   // a short one: a bank between two passes, a bump
                if (_waiting.Count + _spell.Count <= MaxWaiting) _waiting.AddRange(_spell);
                _spell.Clear();
                break;
        }
        if (!Proved) Prove(t, p);
    }

    /// <summary>The points older than <paramref name="upTo"/>, once proved, oldest first: they replace the map's, and are
    /// given once. Whether there were any.</summary>
    public bool Take(double upTo, List<TerrainPoint> into)
    {
        if (!Proved || _waiting.Count == 0) return false;
        int n = 0;
        while (n < _waiting.Count && _waiting[n].T <= upTo) into.Add(_waiting[n++].P);
        _waiting.RemoveRange(0, n);
        return n > 0;
    }

    private void Prove(double t, in TerrainPoint p)
    {
        if (_agreedM >= ProofM) { Done(); return; }
        if (!double.IsFinite(p.RollDeg) || !double.IsFinite(p.HeadingRad)) return;
        if ((p.E - _sampleE) * (p.E - _sampleE) + (p.N - _sampleN) * (p.N - _sampleN) < SampleM * SampleM) return;
        _sampleE = p.E; _sampleN = p.N;
        var here = new Sample(p.E, p.N, p.Up, p.HeadingRad, GroundGradient.FromAttitude(p.HeadingRad, p.RollDeg,
            double.IsFinite(p.PitchDeg) ? p.PitchDeg : 0), t);
        double fe = Math.Sin(p.HeadingRad), fn = Math.Cos(p.HeadingRad);
        int bi = Bucket(p.E), bj = Bucket(p.N), reach = (int)Math.Ceiling(MaxAcrossM / BucketM);
        for (int j = bj - reach; j <= bj + reach; j++)
            for (int i = bi - reach; i <= bi + reach; i++)
            {
                if (!_samples.TryGetValue(TerrainSurface.CellKey(i, j), out var list)) continue;
                foreach (var o in list)
                {
                    if (t - o.T < ApartSeconds) continue;
                    double de = o.E - here.E, dn = o.N - here.N;
                    double along = de * fe + dn * fn, across = Math.Abs(de * fn - dn * fe);
                    if (Math.Abs(along) > AlongM || across < MinAcrossM || across > MaxAcrossM) continue;
                    // as a slope, so passes near and far weigh the same
                    double read = ((o.Slope.East + here.Slope.East) * de + (o.Slope.North + here.Slope.North) * dn) / 2 / across;
                    double risen = (o.Up - here.Up) / across;
                    _pp += read * read; _pa += read * risen; _aa += risen * risen;
                    _pairs++;
                    Bias(here, de, dn, o.Up - here.Up);
                    Bias(o, -de, -dn, here.Up - o.Up);
                }
            }
        long key = TerrainSurface.CellKey(bi, bj);
        if (!_samples.TryGetValue(key, out var own)) _samples[key] = own = new List<Sample>(8);
        own.Add(here);
        double least = Math.Tan(PairSlopeDeg * Math.PI / 180);
        if (_pairs < MinPairs || _pp / _pairs < least * least || !(_aa > 0)) return;
        double share = _pa / _pp;
        if (Math.Abs(_bias / Math.Max(1, _biases)) > Math.Tan(MaxBiasDeg * Math.PI / 180)) return;
        if (share is >= MinShare and <= MaxShare && _pa / Math.Sqrt(_pp * _aa) >= MinFit) Done();
    }

    /// <summary>How much more the roll at <paramref name="s"/> rises to its own right than the ground does towards the
    /// other pass.</summary>
    private void Bias(in Sample s, double de, double dn, double risen)
    {
        double right = de * Math.Cos(s.HeadingRad) - dn * Math.Sin(s.HeadingRad);
        if (Math.Abs(right) < MinAcrossM) return;
        _bias += (s.Slope.East * de + s.Slope.North * dn - risen) / right;
        _biases++;
    }

    private void Done() { Proved = true; _samples.Clear(); }

    private static int Bucket(double metres) => (int)Math.Floor(metres / BucketM);
}
