// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// The ground points of a field, kept small and found by where they are: 20 bytes a point (the heading, roll and pitch
/// to 0.1°) in squares of <see cref="SquareM"/>. A field driven for years holds hundreds of thousands, and a slow tablet
/// keeps them all while the field is open; the cells made from them are kept only near the tractor.
///
/// <para>A source (<see cref="TerrainPoint.Source"/>: one opening of the field, or an older run of rows) may have a height
/// shift (<see cref="SetShift"/>): RTK heights move a few centimetres from one day to the next, and a day found to be so
/// much higher than the days before is read that much lower.</para>
///
/// <para>Thread: not shared; its owner's (the ground map's worker).</para>
/// </summary>
public sealed class GroundPoints
{
    public const double SquareM = 2.0;
    private const short None = short.MinValue;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Packed
    {
        public float E, N, Up;
        public short Heading, Roll, Pitch;
        public ushort Source;
    }

    private sealed class Square
    {
        public Packed[] P = new Packed[4];
        public int Count;
    }

    private readonly Dictionary<long, Square> _squares = new();
    private readonly Dictionary<ushort, float> _shift = new();

    public int Count { get; private set; }

    /// <summary>The height taken off <paramref name="source"/>'s points as they are read, metres; null: not known.</summary>
    public double? Shift(ushort source) => _shift.TryGetValue(source, out float s) ? s : null;

    public void SetShift(ushort source, double metres) => _shift[source] = (float)metres;

    public void Add(in TerrainPoint p)
    {
        long key = Key(p.E, p.N);
        if (!_squares.TryGetValue(key, out var s)) _squares[key] = s = new Square();
        if (s.Count == s.P.Length) Array.Resize(ref s.P, s.Count * 2);
        s.P[s.Count++] = new Packed
        {
            E = (float)p.E, N = (float)p.N, Up = (float)p.Up,
            Heading = Tenths(p.HeadingRad * 180 / Math.PI % 360), Roll = Tenths(p.RollDeg), Pitch = Tenths(p.PitchDeg),
            Source = p.Source,
        };
        Count++;
    }

    /// <summary>Takes out the points within <paramref name="radius"/> that <paramref name="which"/> names, their heights as
    /// they were added. The number taken out.</summary>
    public int Remove(double e, double n, double radius, Predicate<TerrainPoint> which)
    {
        int gone = 0;
        double r2 = radius * radius;
        for (int j = Index(n - radius); j <= Index(n + radius); j++)
            for (int i = Index(e - radius); i <= Index(e + radius); i++)
            {
                long key = TerrainSurface.CellKey(i, j);
                if (!_squares.TryGetValue(key, out var s)) continue;
                int kept = 0;
                for (int k = 0; k < s.Count; k++)
                {
                    ref var q = ref s.P[k];
                    double de = q.E - e, dn = q.N - n;
                    if (de * de + dn * dn <= r2 && which(Unpack(q, 0))) { gone++; continue; }
                    s.P[kept++] = q;
                }
                s.Count = kept;
                if (kept == 0) _squares.Remove(key);
            }
        Count -= gone;
        return gone;
    }

    /// <summary>The points within <paramref name="radius"/> of the place, added to <paramref name="into"/> with their
    /// source's shift taken off their heights.</summary>
    public void Near(double e, double n, double radius, List<TerrainPoint> into)
    {
        double r2 = radius * radius;
        for (int j = Index(n - radius); j <= Index(n + radius); j++)
            for (int i = Index(e - radius); i <= Index(e + radius); i++)
            {
                if (!_squares.TryGetValue(TerrainSurface.CellKey(i, j), out var s)) continue;
                for (int k = 0; k < s.Count; k++)
                {
                    ref var q = ref s.P[k];
                    double de = q.E - e, dn = q.N - n;
                    if (de * de + dn * dn <= r2) into.Add(Unpack(q, ShiftOf(q.Source)));
                }
            }
    }

    /// <summary>The points in the box, as <see cref="Near"/>.</summary>
    internal void InBox(double e0, double n0, double e1, double n1, List<TerrainPoint> into)
    {
        for (int j = Index(n0); j <= Index(n1); j++)
            for (int i = Index(e0); i <= Index(e1); i++)
            {
                if (!_squares.TryGetValue(TerrainSurface.CellKey(i, j), out var s)) continue;
                for (int k = 0; k < s.Count; k++)
                {
                    ref var q = ref s.P[k];
                    if (q.E >= e0 && q.E <= e1 && q.N >= n0 && q.N <= n1) into.Add(Unpack(q, ShiftOf(q.Source)));
                }
            }
    }

    /// <summary>Whether a point lies within <paramref name="radius"/> of the place.</summary>
    public bool AnyWithin(double e, double n, double radius)
    {
        double r2 = radius * radius;
        for (int j = Index(n - radius); j <= Index(n + radius); j++)
            for (int i = Index(e - radius); i <= Index(e + radius); i++)
            {
                if (!_squares.TryGetValue(TerrainSurface.CellKey(i, j), out var s)) continue;
                for (int k = 0; k < s.Count; k++)
                {
                    double de = s.P[k].E - e, dn = s.P[k].N - n;
                    if (de * de + dn * dn <= r2) return true;
                }
            }
        return false;
    }

    /// <summary>The middle of every square with a point in it.</summary>
    public IEnumerable<(double E, double N)> Squares()
    {
        foreach (long key in _squares.Keys)
            yield return (((int)(key >> 32) + 0.5) * SquareM, ((int)key + 0.5) * SquareM);
    }

    private double ShiftOf(ushort source) => _shift.TryGetValue(source, out float s) ? s : 0;

    private static TerrainPoint Unpack(in Packed q, double shift) => new(q.E, q.N, q.Up - shift,
        Degrees(q.Heading) * Math.PI / 180, Degrees(q.Roll), Degrees(q.Pitch), q.Source);

    private static short Tenths(double degrees) =>
        double.IsFinite(degrees) && Math.Abs(degrees) <= 360 ? (short)Math.Round(degrees * 10) : None;

    private static double Degrees(short tenths) => tenths == None ? double.NaN : tenths / 10.0;

    private static int Index(double metres) => (int)Math.Floor(metres / SquareM);

    private static long Key(double e, double n) => TerrainSurface.CellKey(Index(e), Index(n));
}
