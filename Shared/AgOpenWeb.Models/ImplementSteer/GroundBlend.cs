// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>The ground worked out at a place by <see cref="GroundBlend"/>, with how sure it is (one standard
/// deviation).</summary>
public readonly record struct BlendedGround(double Height, GroundGradient Gradient, double HeightSigmaM, double SlopeSigmaDeg);

/// <summary>
/// The smooth ground between the logged points: the likeliest surface through the heights and the slopes the tractor read
/// standing on them, and how sure it is at each place (a Gaussian process on a tilted plane, Matérn 3/2). A dip between
/// two passes is drawn only where their tilts say there is one; between two level passes at the same height it stays
/// level. Near a pass it is sure, and between passes far apart it says that it is not.
///
/// <para><b>How bent the ground may be</b> is taken from the points themselves: <see cref="Gather"/> takes the spread of
/// the slopes read round the place, never under <see cref="LeastSlopeSpread"/>, as one pass along a terrace reads one
/// slope all the way and says nothing of the bank beside it.</para>
///
/// <para>Each source has a height of its own (<see cref="OffsetSigmaM"/>, less when its shift is known): two days a few
/// centimetres apart are not read as a step.</para>
///
/// <para>Thread: not shared; it keeps its working arrays from one place to the next. Values Simulator-only.</para>
/// </summary>
public sealed class GroundBlend
{
    /// <summary>How far the ground's slope holds, metres.</summary>
    public const double LengthM = 12.0;
    /// <summary>The spread of slope (rise over run, one standard deviation) expected of any ground, and the most.</summary>
    public const double LeastSlopeSpread = 0.035, MostSlopeSpread = 0.15;
    public const double HeightSigmaM = 0.02, SlopeSigmaDeg = 0.4;
    public const double OffsetSigmaM = 0.04, KnownOffsetSigmaM = 0.012;
    /// <summary>The points one place is worked out from, at most, one from each square of <see cref="NearSpacingM"/>
    /// (<see cref="FarSpacingM"/> further out): along a pass the next point says what this one did.</summary>
    public const int MostPoints = 48;
    public const int LeastPoints = 4;
    public const double NearSpacingM = 1.2, FarSpacingM = 2.4, NearM = 5.0;

    /// <summary>Points straying more than this many times what smooth ground and their noise allow (a step in the ground, two
    /// days that do not say the same) make the place within <see cref="StrayM"/> of them less sure, by as much.</summary>
    public const double StrayFrom = 1.3, StrayM = 3.0;

    private const double PlaneSlope = 0.12, PlaneHeight = 1.0;
    private const int MostRows = MostPoints * 3 + 2;

    private readonly TerrainPoint[] _p = new TerrainPoint[MostPoints];
    private readonly double[] _d2 = new double[MostPoints];
    private readonly Dictionary<long, int> _square = new();
    private readonly double[] _x = new double[MostRows], _y = new double[MostRows], _u = new double[MostRows], _v = new double[MostRows];
    private readonly int[] _source = new int[MostRows];   // the height rows' source; −1 for a slope row
    private readonly bool[] _known = new bool[MostRows];
    private readonly double[] _z = new double[MostRows], _noise = new double[MostRows], _alpha = new double[MostRows], _w = new double[MostRows];
    private readonly double[] _l = new double[MostRows * MostRows];
    private int _points, _rows;
    private double _e0, _n0, _z0, _s2, _slope2;
    private static readonly double A = Math.Sqrt(3) / LengthM;

    /// <summary>The points taken by the last <see cref="Gather"/>.</summary>
    public int Points => _points;

    /// <summary>Takes the points round (<paramref name="e"/>, <paramref name="n"/>) that <paramref name="use"/> lets
    /// through (null: all) and makes the surface from them. <paramref name="shiftKnown"/>: a source whose height shift is
    /// known. False with too few to say anything.</summary>
    public bool Gather(IReadOnlyList<TerrainPoint> from, double e, double n, Func<ushort, bool>? shiftKnown = null,
        Func<TerrainPoint, bool>? use = null)
    {
        _e0 = e; _n0 = n; _points = 0; _rows = 0;
        _square.Clear();
        for (int k = 0; k < from.Count; k++)
        {
            var p = from[k];
            if (use != null && !use(p)) continue;
            double de = p.E - e, dn = p.N - n, d2 = de * de + dn * dn;
            double w = d2 < NearM * NearM ? NearSpacingM : FarSpacingM;
            long key = TerrainSurface.CellKey((int)Math.Floor(de / w) + (w == NearSpacingM ? 0 : 1000), (int)Math.Floor(dn / w));
            if (_square.TryGetValue(key, out int at))
            {   // one point a square: the nearer
                if (d2 < _d2[at]) { _p[at] = p; _d2[at] = d2; }
                continue;
            }
            if (_points == MostPoints)
            {   // full: the furthest gives way
                int far = 0;
                for (int i = 1; i < _points; i++) if (_d2[i] > _d2[far]) far = i;
                if (d2 >= _d2[far]) continue;
                foreach (var (k2, i2) in _square) if (i2 == far) { _square.Remove(k2); break; }
                _p[far] = p; _d2[far] = d2; _square[key] = far;
                continue;
            }
            _p[_points] = p; _d2[_points] = d2; _square[key] = _points++;
        }
        if (_points < LeastPoints) return false;
        Spread();
        _z0 = _p[0].Up;
        for (int i = 0; i < _points; i++) AddPoint(_p[i], true, shiftKnown);
        return Factor(0);
    }

    /// <summary>Adds the slopes read at <paramref name="p"/>, not its height, to the points gathered.</summary>
    public bool AddSlopes(in TerrainPoint p)
    {
        int from = _rows;
        AddPoint(p, false, null);
        return _rows == from || Factor(from);
    }

    // how much the slopes read round the place differ
    private void Spread()
    {
        double sE = 0, sN = 0, sEE = 0, sNN = 0; int c = 0;
        for (int i = 0; i < _points; i++)
        {
            ref var p = ref _p[i];
            if (!double.IsFinite(p.RollDeg) || !double.IsFinite(p.PitchDeg) || !double.IsFinite(p.HeadingRad)) continue;
            var g = GroundGradient.FromAttitude(p.HeadingRad, p.RollDeg, p.PitchDeg);
            sE += g.East; sN += g.North; sEE += g.East * g.East; sNN += g.North * g.North; c++;
        }
        double spread = c < 2 ? 0 : Math.Sqrt(Math.Max(0, Math.Max(sEE / c - sE * sE / c / c, sNN / c - sN * sN / c / c)));
        spread = Math.Clamp(1.2 * spread, LeastSlopeSpread, MostSlopeSpread);
        _slope2 = spread * spread;
        _s2 = _slope2 / (A * A);
    }

    private void AddPoint(in TerrainPoint p, bool height, Func<ushort, bool>? shiftKnown)
    {
        double x = p.E - _e0, y = p.N - _n0;
        if (height) Row(x, y, 0, 0, p.Source, shiftKnown?.Invoke(p.Source) == true, p.Up - _z0, HeightSigmaM * HeightSigmaM);
        if (!double.IsFinite(p.HeadingRad)) return;
        double sin = Math.Sin(p.HeadingRad), cos = Math.Cos(p.HeadingRad), ns = SlopeSigmaDeg * Math.PI / 180;
        if (double.IsFinite(p.RollDeg) && Math.Abs(p.RollDeg) < 45) Row(x, y, cos, -sin, -1, false, -Math.Tan(p.RollDeg * Math.PI / 180), ns * ns);
        if (double.IsFinite(p.PitchDeg) && Math.Abs(p.PitchDeg) < 45) Row(x, y, sin, cos, -1, false, Math.Tan(p.PitchDeg * Math.PI / 180), ns * ns);
    }

    private void Row(double x, double y, double u, double v, int source, bool known, double z, double noise)
    {
        if (_rows == MostRows) return;
        _x[_rows] = x; _y[_rows] = y; _u[_rows] = u; _v[_rows] = v; _source[_rows] = source; _known[_rows] = known;
        _z[_rows] = z; _noise[_rows++] = noise;
    }

    // the covariance of two readings, each a height (source ≥ 0) or a slope along (u, v)
    private double Cov(double x1, double y1, double u1, double v1, int s1, double x2, double y2, double u2, double v2, int s2, bool known)
    {
        double dx = x1 - x2, dy = y1 - y2, r = Math.Sqrt(dx * dx + dy * dy), ex = Math.Exp(-A * r);
        if (s1 >= 0 && s2 >= 0)
        {
            double o = known ? KnownOffsetSigmaM : OffsetSigmaM;
            return _s2 * (1 + A * r) * ex + PlaneHeight * PlaneHeight + PlaneSlope * PlaneSlope * (x1 * x2 + y1 * y2) + (s1 == s2 ? o * o : 0);
        }
        // d/dx1 of the height's: −s² a² ex (dx, dy); d/dx2 the opposite
        if (s1 >= 0) return _slope2 * ex * (dx * u2 + dy * v2) + PlaneSlope * PlaneSlope * (x1 * u2 + y1 * v2);
        if (s2 >= 0) return -_slope2 * ex * (dx * u1 + dy * v1) + PlaneSlope * PlaneSlope * (x2 * u1 + y2 * v1);
        double dot = u1 * u2 + v1 * v2;
        double c = r < 1e-9 ? _slope2 * dot : _slope2 * ex * (dot - A * (dx * u1 + dy * v1) * (dx * u2 + dy * v2) / r);
        return c + PlaneSlope * PlaneSlope * dot;
    }

    // the Cholesky factor's rows from the first new one on, then the weights
    private bool Factor(int from)
    {
        for (int i = from; i < _rows; i++)
        {
            int ri = i * MostRows;
            for (int j = 0; j <= i; j++)
            {
                double sum = Cov(_x[i], _y[i], _u[i], _v[i], _source[i], _x[j], _y[j], _u[j], _v[j], _source[j], _known[i]);
                if (i == j) sum += _noise[i];
                int rj = j * MostRows;
                sum -= Dot(_l.AsSpan(ri, j), _l.AsSpan(rj, j));
                if (i == j)
                {
                    if (!(sum > 1e-12)) return false;
                    _l[ri + i] = Math.Sqrt(sum);
                }
                else _l[ri + j] = sum / _l[rj + j];
            }
        }
        for (int i = 0; i < _rows; i++)
            _alpha[i] = (_z[i] - Dot(_l.AsSpan(i * MostRows, i), _alpha.AsSpan(0, i))) / _l[i * MostRows + i];
        // _alpha is L⁻¹z: a prediction is its product with L⁻¹k, which its sureness needs anyway. Each one's square is
        // how far its reading strays from what the others say, 1 on ground as smooth as it was taken to be
        return true;
    }

    private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        var va = System.Runtime.InteropServices.MemoryMarshal.Cast<double, System.Numerics.Vector<double>>(a);
        var vb = System.Runtime.InteropServices.MemoryMarshal.Cast<double, System.Numerics.Vector<double>>(b);
        var acc = System.Numerics.Vector<double>.Zero;
        for (int i = 0; i < va.Length; i++) acc += va[i] * vb[i];
        double s = System.Numerics.Vector.Sum(acc);
        for (int i = va.Length * System.Numerics.Vector<double>.Count; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    private (double Mean, double Var) Predict(double x, double y, double u, double v, int source, bool known)
    {
        for (int i = 0; i < _rows; i++)
        {
            double k = Cov(x, y, u, v, source, _x[i], _y[i], _u[i], _v[i], _source[i], known);
            _w[i] = (k - Dot(_l.AsSpan(i * MostRows, i), _w.AsSpan(0, i))) / _l[i * MostRows + i];
        }
        double mean = Dot(_w.AsSpan(0, _rows), _alpha.AsSpan(0, _rows));
        double own = Cov(x, y, u, v, source, x, y, u, v, source, known);
        return (mean, Math.Max(0, own - Dot(_w.AsSpan(0, _rows), _w.AsSpan(0, _rows))));
    }

    /// <summary>The ground at the place. <paramref name="source"/>: the height as that source would read it (its shift
    /// known or not); none, the height of the ground itself.</summary>
    public BlendedGround At(double e, double n, int source = int.MaxValue, bool shiftKnown = false)
    {
        double x = e - _e0, y = n - _n0;
        var h = Predict(x, y, 0, 0, source, source == int.MaxValue || shiftKnown);
        var g = Predict(x, y, 1, 0, -1, false);
        var f = Predict(x, y, 0, 1, -1, false);
        double sw = 0, sa = 0;
        for (int i = 0; i < _rows; i++)
        {
            double dx = _x[i] - x, dy = _y[i] - y, w = Math.Exp(-2 * (dx * dx + dy * dy) / (StrayM * StrayM));
            sw += w; sa += w * _alpha[i] * _alpha[i];
        }
        double strays = sw > 1e-3 ? Math.Max(1, Math.Sqrt(sa / sw) / StrayFrom) : 1;
        return new BlendedGround(_z0 + h.Mean, new GroundGradient(g.Mean, f.Mean), strays * Math.Sqrt(h.Var),
            strays * Math.Sqrt(Math.Max(g.Var, f.Var)) * 180 / Math.PI);
    }
}
