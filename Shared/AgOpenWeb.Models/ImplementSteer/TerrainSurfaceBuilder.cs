// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// Builds the <see cref="TerrainSurface"/> from ground points (phase 3 of the plan for steering a passive implement,
/// "Ground ahead"): RTK points only (the caller keeps out the rest), a 1 m grid.
///
/// <para><b>A cell's ground</b> is worked out two ways. <see cref="GroundBlend"/> gives the smooth ground between the points
/// and how sure it is there. A plane is fitted to the points within <see cref="FitRadius"/> (3 m; too few there,
/// <see cref="MaxReach"/>, 6 m; heights or slopes straying from it, <see cref="NarrowRadius"/>, 1.5 m): on even ground it is
/// the steadier of the two, across a terrace's bank it is wrong and does not know it. So the plane is taken where both say
/// the same slope (<see cref="PlaneAgreesDeg"/>), else the smooth ground.</para>
///
/// <para><b>How sure.</b> Every cell carries how sure its slope is. Surer than <see cref="SureSigmaDeg"/> it is the ground;
/// less sure than <see cref="MaxBlendSigmaDeg"/>, or with no point within <see cref="BlendReach"/>, there is no map there;
/// between, an estimate the steering relies on less (a wide gap between two passes).</para>
///
/// <para><b>The plane.</b> Weighted least squares with one height per source (<see cref="TerrainPoint.Source"/>: two days may
/// sit a few centimetres apart in height and still share their slope), from two kinds of rows: each point's height, and the
/// slope the tractor read standing over it. Each row is weighted by exp(−2 d² / r²), d its distance from the cell's centre,
/// nothing past r.</para>
///
/// <para><b>What a build costs.</b> A point added works again only the blocks of 4 × 4 cells within <see cref="BlendReach"/>
/// of it. With a <see cref="Focus"/> the cells are made near the tractor only.</para>
///
/// <para>The numbers marked <i>simulator-only</i> were set on the slide simulator's terrace field and wait for real
/// field logs to be checked.</para>
///
/// <para>Thread: not shared. One thread adds points and builds (the terrain service's worker); the surfaces it builds
/// are read from anywhere.</para>
/// </summary>
public sealed class TerrainSurfaceBuilder
{
    public const double CellSize = 1.0;
    public const double FitRadius = 3.0;
    /// <summary>Simulator-only.</summary>
    public const double NarrowRadius = 1.5;
    public const double MaxReach = 6.0;
    /// <summary>Heights a fit needs. Simulator-only.</summary>
    public const int MinPoints = 4;
    /// <summary>A fit whose heights stray more than this from its plane (root mean square) is poor. Simulator-only.</summary>
    public const double PoorFitRmsM = 0.04;
    /// <summary>A fit the tractor's own slope readings stray more than this from (root mean square, degrees) is poor too: a
    /// terrace ridge between passes a few metres apart bends the ground under each pass, and their heights alone can
    /// still lie near one plane. Simulator-only.</summary>
    public const double PoorFitSlopeRmsDeg = 1.0;
    /// <summary>A slope less sure than this is no data. Simulator-only.</summary>
    public const double MaxSlopeSigmaDeg = 0.6;
    /// <summary>What a point's height is worth against the tractor's slope reading: RTK height noise, and the IMU's.
    /// Simulator-only.</summary>
    public const double HeightSigmaM = 0.02;
    public const double SlopeSigmaDeg = 0.4;
    /// <summary>How near a cell of a poor fit a logged slope must be to be its (<see cref="LoggedSlope"/>).</summary>
    public const double LoggedSlopeM = 2.5;
    /// <summary>Sources one fit tells apart; points of others in the window are left out of it.</summary>
    public const int MaxSources = 6;

    /// <summary>How far from the nearest point the ground between is worked out (<see cref="GroundBlend"/>).</summary>
    public const double BlendReach = 7.5;
    /// <summary>A slope surer than this is the ground (its whole weight, and the live check goes by it); one less sure than
    /// <see cref="MaxBlendSigmaDeg"/> is no data; between, it counts for less the less sure it is
    /// (<see cref="TerrainSurface.Weight"/>). Simulator-only.</summary>
    public const double SureSigmaDeg = 1.0, MaxBlendSigmaDeg = 2.5;
    /// <summary>The map preview's trust is judged on slopes at least this sure: on a pass along a terrace's bank too.</summary>
    public const double CheckSigmaDeg = 2.0;
    /// <summary>Where the plane and the smooth ground say the same slope, within this, the plane is taken (it takes in more
    /// points); else the smooth ground (a plane laid over a bank). Simulator-only.</summary>
    public const double PlaneAgreesDeg = 0.5;
    /// <summary>On a bank the ground turns degrees from cell to cell and the smooth ground is not sure of itself even under
    /// the tractor's own readings: where every reading within <see cref="ReadM"/> gives the slope worked out, within
    /// <see cref="ReadAgreesDeg"/>, it is at least this sure. Simulator-only.</summary>
    public const double ReadSigmaDeg = 1.5, ReadM = 0.8, ReadAgreesDeg = 2.0;
    /// <summary>The points a cell's smooth ground is worked out from lie this near, metres.</summary>
    private const double GatherM = 16.0;
    private const int BlockBits = 2, BlockSize = 1 << BlockBits, BlocksPerTile = TerrainSurface.TileSize / BlockSize;

    private readonly GroundBlend _blend = new();
    private readonly List<TerrainPoint> _near = new(), _wide = new();
    // tiles with points near and no cells yet; and the blocks of built tiles that points were added near
    private readonly HashSet<long> _unbuilt = new(), _dirty = new();
    private Dictionary<long, TerrainSurface.Tile> _tiles = new();
    private double _focusE = double.NaN, _focusN, _focusR;
    private int _version;

    /// <summary>The points the map is made from.</summary>
    public GroundPoints Points { get; } = new();

    public int PointCount => Points.Count;

    /// <summary>Whether tiles in focus wait to be built.</summary>
    public bool HasWork
    {
        get
        {
            foreach (var k in _unbuilt) if (InFocus((int)(k >> 32), (int)k, 0)) return true;
            return _dirty.Count > 0;
        }
    }

    /// <summary>Only the cells within <paramref name="radius"/> metres of the place are built from now on, the nearest
    /// first; those much further away are let go, and made again when it comes back to them.</summary>
    public void Focus(double e, double n, double radius)
    {
        _focusE = e; _focusN = n; _focusR = radius;
        List<long>? far = null;
        foreach (var k in _tiles.Keys)
            if (!InFocus((int)(k >> 32), (int)k, radius)) (far ??= new()).Add(k);
        if (far == null) return;
        var tiles = new Dictionary<long, TerrainSurface.Tile>(_tiles);
        foreach (var k in far) { tiles.Remove(k); _unbuilt.Add(k); }
        _dirty.RemoveWhere(k => !tiles.ContainsKey(TileOfBlock(k)));
        _tiles = tiles;
    }

    private double FromFocus(int ti, int tj)
    {
        double e = (ti + 0.5) * TerrainSurface.TileSize - _focusE, n = (tj + 0.5) * TerrainSurface.TileSize - _focusN;
        return Math.Sqrt(e * e + n * n);
    }

    private bool InFocus(int ti, int tj, double more) =>
        double.IsNaN(_focusE) || FromFocus(ti, tj) <= _focusR + more + TerrainSurface.TileSize * 0.71;

    public void Add(in TerrainPoint p)
    {
        if (!double.IsFinite(p.E) || !double.IsFinite(p.N) || !double.IsFinite(p.Up)) return;
        Points.Add(p);
        MarkDirty(p.E, p.N);
    }

    private static long TileOfBlock(long k) =>
        TerrainSurface.CellKey((int)(k >> 32) >> (TerrainSurface.TileBits - BlockBits), (int)k >> (TerrainSurface.TileBits - BlockBits));

    private void MarkDirty(double e, double n)
    {
        for (int j = Block(n - BlendReach); j <= Block(n + BlendReach); j++)
            for (int i = Block(e - BlendReach); i <= Block(e + BlendReach); i++)
            {
                long k = TerrainSurface.CellKey(i, j), tile = TileOfBlock(k);
                if (_tiles.ContainsKey(tile)) _dirty.Add(k); else _unbuilt.Add(tile);
            }
    }

    private static int Block(double metres) => TerrainSurface.CellIndex(metres) >> BlockBits;

    /// <summary>Takes out the points within <paramref name="radius"/> of the place that <paramref name="which"/> names: the
    /// ground there has changed since they were logged. The number taken out.</summary>
    public int Remove(double e, double n, double radius, Predicate<TerrainPoint> which) =>
        Points.Remove(e, n, radius, p =>
        {
            if (!which(p)) return false;
            MarkDirty(p.E, p.N);
            return true;
        });

    /// <summary>Gives <paramref name="source"/>'s heights the shift (<see cref="GroundPoints.SetShift"/>). Cells already
    /// built keep the slope they have: a source's own height is not in it.</summary>
    public void SetShift(ushort source, double metres) => Points.SetShift(source, metres);

    /// <summary>Builds the cells points were added near since the last build, and up to <paramref name="mostTiles"/> tiles
    /// not built yet, and gives the surface: every other tile is the last build's. <paramref name="notUsed"/>: the cells the
    /// live check took out.</summary>
    public TerrainSurface Build(IReadOnlySet<long>? notUsed = null, int mostTiles = int.MaxValue, CancellationToken cancel = default)
    {
        var tiles = new Dictionary<long, TerrainSurface.Tile>(_tiles);
        var again = new Dictionary<long, TerrainSurface.Tile>();
        foreach (var k in _dirty)
        {
            long tk = TileOfBlock(k);
            if (!again.TryGetValue(tk, out var tile)) again[tk] = tile = tiles[tk].Copy();
            FitBlock(tile, (int)(k >> 32), (int)k);
        }
        _dirty.Clear();
        foreach (var (k, tile) in again) { tile.Count(); tiles[k] = tile; }

        var next = new List<long>();
        foreach (var k in _unbuilt) if (InFocus((int)(k >> 32), (int)k, 0)) next.Add(k);
        if (next.Count > mostTiles)
            next.Sort((a, b) => FromFocus((int)(a >> 32), (int)a).CompareTo(FromFocus((int)(b >> 32), (int)b)));
        for (int t = 0; t < next.Count && t < mostTiles && !cancel.IsCancellationRequested; t++)
        {
            var tile = new TerrainSurface.Tile();
            int bi = (int)(next[t] >> 32) * BlocksPerTile, bj = (int)next[t] * BlocksPerTile;
            for (int j = 0; j < BlocksPerTile; j++)
                for (int i = 0; i < BlocksPerTile; i++) FitBlock(tile, bi + i, bj + j);
            tile.Count();
            tiles[next[t]] = tile;
            _unbuilt.Remove(next[t]);
        }
        _tiles = tiles;
        return new TerrainSurface(tiles, notUsed ?? new HashSet<long>(), ++_version);
    }

    private void FitBlock(TerrainSurface.Tile tile, int bi, int bj)
    {
        int e0 = bi << BlockBits, n0 = bj << BlockBits;
        bool blend = Gather(e0, n0, BlockSize);
        for (int j = 0; j < BlockSize; j++)
            for (int i = 0; i < BlockSize; i++)
            {
                var c = FitCell(e0 + i, n0 + j, blend);
                int k = (((n0 + j) & TerrainSurface.TileMask) << TerrainSurface.TileBits) | ((e0 + i) & TerrainSurface.TileMask);
                tile.State[k] = c.State;
                tile.Height[k] = (float)c.Height;
                tile.GradE[k] = (float)c.Gradient.East;
                tile.GradN[k] = (float)c.Gradient.North;
                tile.Rms[k] = (float)c.RmsM;
                tile.SlopeSigma[k] = (float)c.SlopeSigmaDeg;
                tile.Radius[k] = (float)c.RadiusM;
            }
    }

    // the points a block's planes and its smooth ground are made from
    private bool Gather(int ci, int cj, int size)
    {
        _near.Clear();
        Points.InBox(ci - BlendReach, cj - BlendReach, ci + size + BlendReach, cj + size + BlendReach, _near);
        if (_near.Count == 0) return false;
        double e = ci + size / 2.0, n = cj + size / 2.0;
        _wide.Clear();
        Points.Near(e, n, GatherM, _wide);
        return _blend.Gather(_wide, e, n, s => Points.Shift(s) != null);
    }

    /// <summary>The cell (<paramref name="ci"/>, <paramref name="cj"/>) fitted from the points added so far.</summary>
    public TerrainCell FitCell(int ci, int cj) => FitCell(ci, cj, Gather(ci, cj, 1));

    private TerrainCell FitCell(int ci, int cj, bool blend)
    {
        double ce = (ci + 0.5) * CellSize, cn = (cj + 0.5) * CellSize, nearest = double.PositiveInfinity;
        foreach (var p in _near)
            nearest = Math.Min(nearest, (p.E - ce) * (p.E - ce) + (p.N - cn) * (p.N - cn));
        if (!blend || nearest > BlendReach * BlendReach) return default;
        var smooth = _blend.At(ce, cn);
        double sigma = smooth.SlopeSigmaDeg;
        if (sigma > ReadSigmaDeg && Read(ce, cn, smooth.Gradient)) sigma = ReadSigmaDeg;
        if (sigma > MaxBlendSigmaDeg)
            return new TerrainCell(TerrainCellState.PoorFit, smooth.Height, LoggedSlope(ce, cn), smooth.HeightSigmaM,
                smooth.SlopeSigmaDeg, GatherM);
        var fit = Fit(ce, cn, FitRadius);
        if (!fit.Ok) fit = Fit(ce, cn, MaxReach);
        if (fit.Ok && fit.Poor) fit = Fit(ce, cn, NarrowRadius);
        double dE = fit.Gradient.East - smooth.Gradient.East, dN = fit.Gradient.North - smooth.Gradient.North;
        double agrees = Math.Tan(PlaneAgreesDeg * Math.PI / 180);
        if (fit.Ok && !fit.Poor && dE * dE + dN * dN <= agrees * agrees)
            return new TerrainCell(TerrainCellState.Data, fit.Height, fit.Gradient, fit.Rms, Math.Max(fit.SigmaDeg, smooth.SlopeSigmaDeg), fit.Radius);
        return new TerrainCell(TerrainCellState.Data, smooth.Height, smooth.Gradient, smooth.HeightSigmaM, sigma, GatherM);
    }

    // whether the tractor stood on the cell, and every reading there gives the slope worked out
    private bool Read(double ce, double cn, GroundGradient slope)
    {
        bool any = false;
        double within = Math.Tan(ReadAgreesDeg * Math.PI / 180);
        foreach (var p in _near)
        {
            double dx = p.E - ce, dy = p.N - cn;
            if (dx * dx + dy * dy > ReadM * ReadM || !double.IsFinite(p.HeadingRad) || !double.IsFinite(p.RollDeg) || !double.IsFinite(p.PitchDeg)) continue;
            var g = GroundGradient.FromAttitude(p.HeadingRad, p.RollDeg, p.PitchDeg);
            if ((g.East - slope.East) * (g.East - slope.East) + (g.North - slope.North) * (g.North - slope.North) > within * within) return false;
            any = true;
        }
        return any;
    }

    /// <summary>The slope logged nearest the cell's middle, within <see cref="LoggedSlopeM"/>: what a tractor read there,
    /// where the ground is not known well enough. It says nothing of the ground between two passes, so it is only for the
    /// live check (<see cref="TerrainSurface.TryCheckSlope"/>). NaN with none.</summary>
    private GroundGradient LoggedSlope(double ce, double cn)
    {
        double best = LoggedSlopeM * LoggedSlopeM;
        var slope = new GroundGradient(double.NaN, double.NaN);
        foreach (var p in _near)
        {
            double dx = p.E - ce, dy = p.N - cn, d2 = dx * dx + dy * dy;
            if (!(d2 <= best) || !double.IsFinite(p.HeadingRad) || !double.IsFinite(p.RollDeg) || !double.IsFinite(p.PitchDeg)) continue;
            best = d2;
            slope = GroundGradient.FromAttitude(p.HeadingRad, p.RollDeg, p.PitchDeg);
        }
        return slope;
    }

    private readonly record struct PlaneFit(bool Ok, double Height, GroundGradient Gradient, double Rms, double SigmaDeg,
        double Radius, double SlopeRmsDeg)
    {
        public bool Poor => Rms > PoorFitRmsM || SlopeRmsDeg > PoorFitSlopeRmsDeg;
    }

    private PlaneFit Fit(double ce, double cn, double radius)
    {
        const int maxN = 2 + MaxSources;
        Span<double> a = stackalloc double[maxN * maxN];
        Span<double> rhs = stackalloc double[maxN];
        Span<ushort> sources = stackalloc ushort[MaxSources];
        a.Clear(); rhs.Clear();
        int nSources = 0, heights = 0;
        double z0 = double.NaN;
        double wh = 1 / (HeightSigmaM * HeightSigmaM);
        double ss = SlopeSigmaDeg * Math.PI / 180;
        double ws = 1 / (ss * ss);
        double r2 = radius * radius;
        int n = 0; // unknowns in use: 2 + sources
        for (int pass = 0; pass < 2; pass++)
        {
            // pass 0 finds the sources (so the matrix's size is known), pass 1 adds the rows
            if (pass == 1)
            {
                if (heights < MinPoints || nSources == 0) return default;
                n = 2 + nSources;
            }
            foreach (var p in _near)
            {
                double dx = p.E - ce, dy = p.N - cn;
                double d2 = dx * dx + dy * dy;
                if (d2 > r2) continue;
                int s = sources[..nSources].IndexOf(p.Source);
                if (pass == 0)
                {
                    if (s < 0)
                    {
                        if (nSources == MaxSources) continue;
                        sources[nSources++] = p.Source;
                    }
                    heights++;
                    if (double.IsNaN(z0)) z0 = p.Up;
                    continue;
                }
                if (s < 0) continue;
                double g = Math.Exp(-2 * d2 / r2);
                // the height row: b dx + c dy + a_s = z
                AddRow(a, rhs, n, dx, dy, 2 + s, p.Up - z0, g * wh);
                double sin = Math.Sin(p.HeadingRad), cos = Math.Cos(p.HeadingRad);
                if (double.IsFinite(p.HeadingRad) && double.IsFinite(p.RollDeg) && Math.Abs(p.RollDeg) < 45)
                    AddRow(a, rhs, n, cos, -sin, -1, -Math.Tan(p.RollDeg * Math.PI / 180), g * ws);   // g·right = −tan roll
                if (double.IsFinite(p.HeadingRad) && double.IsFinite(p.PitchDeg) && Math.Abs(p.PitchDeg) < 45)
                    AddRow(a, rhs, n, sin, cos, -1, Math.Tan(p.PitchDeg * Math.PI / 180), g * ws);    // g·forward = tan pitch
            }
        }

        // Cholesky of the normal matrix, then the plane and the slope's variances
        Span<double> l = stackalloc double[maxN * maxN];
        l.Clear();
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
            {
                double sum = a[i * n + j];
                for (int k = 0; k < j; k++) sum -= l[i * n + k] * l[j * n + k];
                if (i == j)
                {
                    if (sum <= 1e-9 * Math.Max(1, a[i * n + i])) return default;   // a plane that can still turn
                    l[i * n + i] = Math.Sqrt(sum);
                }
                else l[i * n + j] = sum / l[j * n + j];
            }
        Span<double> x = stackalloc double[maxN];
        Solve(l, n, rhs, x);
        Span<double> unit = stackalloc double[maxN];
        Span<double> col = stackalloc double[maxN];
        unit.Clear(); unit[0] = 1; Solve(l, n, unit, col);
        double varB = col[0];
        unit.Clear(); unit[1] = 1; Solve(l, n, unit, col);
        double varC = col[1];
        double sigmaDeg = Math.Sqrt(Math.Max(0, varB + varC)) * 180 / Math.PI;
        if (sigmaDeg > MaxSlopeSigmaDeg) return default;

        // the heights' residual, and the newest source's height at the centre
        double sw = 0, swr = 0, sws = 0, swsr = 0;
        int newest = 0;
        for (int s = 1; s < nSources; s++) if (sources[s] > sources[newest]) newest = s;
        foreach (var p in _near)
        {
            double dx = p.E - ce, dy = p.N - cn;
            double d2 = dx * dx + dy * dy;
            if (d2 > r2) continue;
            int s = sources[..nSources].IndexOf(p.Source);
            if (s < 0) continue;
            double g = Math.Exp(-2 * d2 / r2);
            double res = p.Up - z0 - (x[0] * dx + x[1] * dy + x[2 + s]);
            sw += g; swr += g * res * res;
            if (!double.IsFinite(p.HeadingRad)) continue;
            double sin = Math.Sin(p.HeadingRad), cos = Math.Cos(p.HeadingRad);
            if (double.IsFinite(p.RollDeg) && Math.Abs(p.RollDeg) < 45)
            {
                double r = Math.Atan(-(x[0] * cos - x[1] * sin)) * 180 / Math.PI - p.RollDeg;
                sws += g; swsr += g * r * r;
            }
            if (double.IsFinite(p.PitchDeg) && Math.Abs(p.PitchDeg) < 45)
            {
                double r = Math.Atan(x[0] * sin + x[1] * cos) * 180 / Math.PI - p.PitchDeg;
                sws += g; swsr += g * r * r;
            }
        }
        double rms = sw > 0 ? Math.Sqrt(swr / sw) : 0;
        double slopeRms = sws > 0 ? Math.Sqrt(swsr / sws) : 0;
        return new PlaneFit(true, z0 + x[2 + newest], new GroundGradient(x[0], x[1]), rms, sigmaDeg, radius, slopeRms);
    }

    /// <summary>Adds w · row rowᵀ to the normal matrix and w · row · target to the right side, the row being
    /// (<paramref name="r0"/>, <paramref name="r1"/>) on the slope and 1 at <paramref name="one"/> (none: −1).</summary>
    private static void AddRow(Span<double> a, Span<double> rhs, int n, double r0, double r1, int one, double target, double w)
    {
        a[0] += w * r0 * r0; a[1] += w * r0 * r1; a[n] += w * r1 * r0; a[n + 1] += w * r1 * r1;
        rhs[0] += w * r0 * target; rhs[1] += w * r1 * target;
        if (one < 0) return;
        a[one] += w * r0; a[n + one] += w * r1;
        a[one * n] += w * r0; a[one * n + 1] += w * r1;
        a[one * n + one] += w;
        rhs[one] += w * target;
    }

    private static void Solve(ReadOnlySpan<double> l, int n, ReadOnlySpan<double> b, Span<double> x)
    {
        Span<double> y = stackalloc double[n];
        for (int i = 0; i < n; i++)
        {
            double s = b[i];
            for (int k = 0; k < i; k++) s -= l[i * n + k] * y[k];
            y[i] = s / l[i * n + i];
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = y[i];
            for (int k = i + 1; k < n; k++) s -= l[k * n + i] * x[k];
            x[i] = s / l[i * n + i];
        }
    }
}
