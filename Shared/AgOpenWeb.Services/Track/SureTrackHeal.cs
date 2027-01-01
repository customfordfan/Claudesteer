// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.Services.Track;

/// <summary>
/// Joins the two pieces a stop left in a row. The operator who shuts the implement off to clear a clog and pulls away
/// again leaves a few metres with nothing recorded, and the rows after it were another pass of the job: the line ended
/// there, and AutoSteer let go at the break (T, 31 Dec 2026). Two pieces are joined only where the second goes on
/// exactly where the first was heading, so two lines of their own are never made into one.
/// <para>Pure: it holds no state and knows nothing of the application.</para>
/// </summary>
internal static class SureTrackHeal
{
    /// <summary>A break longer than this is not healed (T: 25 m).</summary>
    internal const double MostGapM = 25.0;
    /// <summary>
    /// The second piece must start this near the line the first was on (T, 31 Dec 2026: "a little more accepting of
    /// breaks that don't quite line up"), and never further than a third of the row spacing, so the piece of the row
    /// beside, a whole spacing away, is never taken for this one.
    /// </summary>
    internal const double MostOffM = 0.25;
    /// <summary>And no further round than this: at the point of a V the two go their own ways.</summary>
    internal const double MostTurnDeg = 6.0;
    /// <summary>The share of the row spacing the sideways limit is held under.</summary>
    internal const double OffOfSpacing = 1.0 / 3.0;
    /// <summary>A piece shorter than this does not say where it is heading well enough to be joined.</summary>
    internal const double LeastPieceM = 10.0;
    /// <summary>The way and the bend of each end are read over this much of it.</summary>
    internal const double WayOverM = 9.0;
    private const double BridgeStepM = 1.0;

    /// <summary>A row piece recorded: its points, which row of the implement, and the pass of the job it was in.</summary>
    internal readonly record struct Piece(IReadOnlyList<Vec3> Points, int Row, int Pass);

    /// <summary>
    /// The pieces with each break healed: the later piece joined to the earlier one, in the earlier one's pass, with
    /// the seam drawn between them. The order of the pieces is kept; <paramref name="seams"/> takes what was healed.
    /// </summary>
    internal static List<Piece> Heal(IReadOnlyList<Piece> pieces, List<SureTrackSeam>? seams = null,
        double rowSpacingM = 0)
    {
        double mostOff = rowSpacingM > 0 && double.IsFinite(rowSpacingM)
            ? Math.Min(MostOffM, rowSpacingM * OffOfSpacing) : MostOffM;
        var healed = new List<Piece>(pieces.Count);
        foreach (var piece in pieces) healed.Add(piece);

        // By row of the implement: only the same row of the same job goes on from the same place. A field holds a
        // piece of every row for every pass of the job, so the ends are read once each and the starts are looked up
        // by where they lie (cells the length of the longest break healed), never piece against piece.
        var byRow = new Dictionary<int, List<int>>();
        for (int i = 0; i < healed.Count; i++)
        {
            if (healed[i].Points.Count < 2) continue;
            if (!byRow.TryGetValue(healed[i].Row, out var list)) byRow[healed[i].Row] = list = new List<int>();
            list.Add(i);
        }

        var gone = new bool[healed.Count];
        var ends = new End[healed.Count];
        var starts = new Dictionary<(long, long), List<int>>();
        var near = new List<int>();
        foreach (var (_, list) in byRow)
        {
            starts.Clear();
            foreach (int i in list)
            {
                ends[i] = EndOf(healed[i], true);
                var start = EndOf(healed[i], false);
                ends[i] = ends[i] with { Start = start.At, StartE = start.WayE, StartN = start.WayN, Read = ends[i].Read && start.Read };
                if (!ends[i].Read) continue;
                var cell = CellOf(start.At);
                if (!starts.TryGetValue(cell, out var there)) starts[cell] = there = new List<int>();
                there.Add(i);
            }

            foreach (int first in list)
            {
                if (gone[first] || !ends[first].Read) continue;
                // Joined, the piece ends where the one it took up ends, so it is asked again from there.
                while (true)
                {
                    int next = NextFrom(first, ends, starts, gone, near, mostOff);
                    if (next < 0) break;
                    var join = new Join(ends[first].At, ends[first].WayE, ends[first].WayN,
                        ends[next].Start, ends[next].StartE, ends[next].StartN);
                    var points = new List<Vec3>(healed[first].Points);
                    points.AddRange(Between(join));
                    points.AddRange(healed[next].Points);
                    healed[first] = healed[first] with { Points = points };
                    seams?.Add(new SureTrackSeam(join.End.Easting, join.End.Northing, join.Start.Easting, join.Start.Northing));
                    gone[next] = true;
                    ends[first] = ends[first] with { At = ends[next].At, WayE = ends[next].WayE, WayN = ends[next].WayN, Bend = ends[next].Bend };
                }
            }
        }

        for (int i = healed.Count - 1; i >= 0; i--)
            if (gone[i]) healed.RemoveAt(i);
        return healed;
    }

    /// <summary>The piece that takes up where <paramref name="first"/> left off, or -1 with none.</summary>
    private static int NextFrom(int first, End[] ends, Dictionary<(long, long), List<int>> starts, bool[] gone,
        List<int> near, double mostOff)
    {
        near.Clear();
        var (ce, cn) = CellOf(ends[first].At);
        for (long de = -1; de <= 1; de++)
            for (long dn = -1; dn <= 1; dn++)
                if (starts.TryGetValue((ce + de, cn + dn), out var there)) near.AddRange(there);

        foreach (int next in near)
        {
            if (next == first || gone[next]) continue;
            if (GoesOn(ends[first], ends[next], ends[next].Pass, ends[first].Pass, mostOff)) return next;
        }
        return -1;
    }

    private static (long, long) CellOf(Vec2 at) =>
        ((long)Math.Floor(at.Easting / MostGapM), (long)Math.Floor(at.Northing / MostGapM));

    /// <summary>A piece's two ends as they were read: where each is, the way it goes and how the last of it bends.</summary>
    private readonly record struct End(bool Read, int Pass, Vec2 At, double WayE, double WayN, double Bend,
        Vec2 Start, double StartE, double StartN);

    private static End EndOf(Piece piece, bool atEnd)
    {
        bool read = Way(piece.Points, atEnd, out Vec2 at, out double te, out double tn, out double bend);
        return new End(read, piece.Pass, at, te, tn, bend, default, 0, 0);
    }

    /// <summary>Whether <paramref name="next"/> takes up where <paramref name="first"/> left off.</summary>
    private static bool GoesOn(End first, End next, int healedPass, int firstPass, double mostOff)
    {
        if (firstPass == healedPass) return false; // one pass: a gap in it is the pass's own, left as it is
        Vec2 end = first.At, start = next.Start;
        double te = first.WayE, tn = first.WayN, bend = first.Bend, se = next.StartE, sn = next.StartN;

        double along = (start.Easting - end.Easting) * te + (start.Northing - end.Northing) * tn;
        if (along <= 0 || along > MostGapM) return false;

        // Where the first piece was heading, its own bend carried on over the break: a bend is not read as a turn away.
        CarryOn(end, te, tn, bend, along, out Vec2 to, out double ce, out double cn);
        double right = (start.Easting - to.Easting) * cn - (start.Northing - to.Northing) * ce;
        if (Math.Abs(right) > mostOff) return false;
        if (ce * se + cn * sn < Math.Cos(MostTurnDeg * Math.PI / 180.0)) return false;
        return true;
    }

    /// <summary>The two ends a seam is drawn between, with the way each goes.</summary>
    private readonly record struct Join(Vec2 End, double EndE, double EndN, Vec2 Start, double StartE, double StartN);

    /// <summary>Carries a way on over an arc of <paramref name="bend"/> radians a metre for <paramref name="metres"/>.</summary>
    private static void CarryOn(Vec2 from, double te, double tn, double bend, double metres,
        out Vec2 to, out double ce, out double cn)
    {
        double turn = bend * metres;
        ce = te * Math.Cos(turn) - tn * Math.Sin(turn);
        cn = te * Math.Sin(turn) + tn * Math.Cos(turn);
        double along, right;
        if (Math.Abs(turn) < 1e-6) { along = metres; right = 0; }
        else { along = Math.Sin(turn) / bend; right = (1 - Math.Cos(turn)) / bend; }
        to = new Vec2(from.Easting + along * te - right * tn, from.Northing + along * tn + right * te);
    }

    /// <summary>
    /// The end of a piece, the way it goes there and how it bends (radians a metre, + to the left), read over the last
    /// (or the first) <see cref="WayOverM"/> of it.
    /// </summary>
    private static bool Way(IReadOnlyList<Vec3> points, bool atEnd, out Vec2 at, out double te, out double tn, out double bend)
    {
        at = default;
        te = tn = 0;
        bend = 0;
        double length = 0;
        for (int i = 1; i < points.Count; i++) length += GeometryMath.Distance(points[i - 1], points[i]);
        if (length < LeastPieceM) return false;

        int last = atEnd ? points.Count - 1 : 0, step = atEnd ? -1 : 1;
        at = new Vec2(points[last].Easting, points[last].Northing);
        double over = 0;
        int back = last;
        for (int i = last + step; i >= 0 && i < points.Count; i += step)
        {
            over += GeometryMath.Distance(points[i], points[i - step]);
            back = i;
            if (over >= WayOverM) break;
        }
        // Half the reach back, and the whole of it: the turn between the two chords is how it bends.
        int middle = last;
        double half = 0;
        for (int i = last + step; i >= 0 && i < points.Count; i += step)
        {
            half += GeometryMath.Distance(points[i], points[i - step]);
            middle = i;
            if (half >= over / 2) break;
        }
        // The three places in the order the row was driven, the end asked for last (or first). A straight end is
        // thinned to its two ends, and then the way it goes is the chord itself, bending neither way.
        if (middle == back || middle == last) return Chord(points[atEnd ? back : last], points[atEnd ? last : back],
            out te, out tn, out _);
        int p0 = atEnd ? back : last, p1 = middle, p2 = atEnd ? last : back;
        if (!Chord(points[p0], points[p1], out double be, out double bn, out double firstLeg)) return false;
        if (!Chord(points[p1], points[p2], out te, out tn, out double lastLeg)) return false;

        double turn = Math.Atan2(be * tn - bn * te, be * te + bn * tn);
        double along = 0.5 * (firstLeg + lastLeg);
        if (along > 1e-6) bend = turn / along;
        // The way at the end asked for: half a chord on from the last chord, or half a chord back from the first.
        if (atEnd) CarryOn(at, te, tn, bend, 0.5 * lastLeg, out _, out te, out tn);
        else CarryOn(at, be, bn, bend, -0.5 * firstLeg, out _, out te, out tn);
        return true;
    }

    /// <summary>The unit way from one point to another and how far it is.</summary>
    private static bool Chord(Vec3 from, Vec3 to, out double te, out double tn, out double length)
    {
        te = to.Easting - from.Easting;
        tn = to.Northing - from.Northing;
        length = Math.Sqrt(te * te + tn * tn);
        if (length < 1e-6) { te = tn = 0; return false; }
        te /= length;
        tn /= length;
        return true;
    }

    /// <summary>
    /// The points between the two pieces, both ends left out: a curve that leaves the first piece the way it was going
    /// and comes into the second the way that one goes, so the point of a bend is not cut off.
    /// </summary>
    private static List<Vec3> Between(Join join)
    {
        var points = new List<Vec3>();
        double gap = GeometryMath.Distance(join.End, join.Start);
        int steps = Math.Max(2, (int)Math.Ceiling(gap / BridgeStepM));
        for (int i = 1; i < steps; i++)
        {
            double t = (double)i / steps, t2 = t * t, t3 = t2 * t;
            double h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
            points.Add(new Vec3(
                h00 * join.End.Easting + h10 * gap * join.EndE + h01 * join.Start.Easting + h11 * gap * join.StartE,
                h00 * join.End.Northing + h10 * gap * join.EndN + h01 * join.Start.Northing + h11 * gap * join.StartN, 0));
        }
        return points;
    }
}
