// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// What becomes of each new ground point: put in the map, left out because the spot is known, or taken for ground that has
/// changed (cut or filled) since it was logged, whose old points then go.
///
/// <para><b>The same spot.</b> A point within <see cref="SameSpotM"/> (10 inches) of an old one that says about the same
/// (<see cref="SameHeightM"/>, <see cref="SameTiltDeg"/>) adds nothing and is left out: a field driven on the same lines
/// for years stays as small as after the first time. A point further from any old one is added.</para>
///
/// <para><b>Changed ground.</b> Each point is compared with an old one at most <see cref="CompareM"/> away: the height the
/// old one gives at the new one's own place, carried there by the slopes the tractor read at both, so the bank between two
/// passes on a terrace is not a change; one that could still be the ground's own shape decides nothing.
/// <see cref="InARow"/> points one after another off the same way are a change; one or two are a bad reading, and nothing
/// comes of them. The old points nearer to a point found changed than to one found the
/// same go, as far as <see cref="ReachM"/>, each only if it is off the same way itself: the flat middle of a cut between two
/// passes too.</para>
///
/// <para><b>The day's shift.</b> RTK heights move a few centimetres from one day to the next. The most common difference
/// between today's points and the older ones is that shift (<see cref="ShiftNeeds"/> of them needed), and it is taken off
/// before anything is called changed; until it is known, only today's own points are compared so closely.</para>
///
/// <para>Thread: not shared; the ground map's worker. Values Simulator-only.</para>
/// </summary>
public sealed class GroundRepair
{
    public const double SameSpotM = 0.254, SameHeightM = 0.05, SameTiltDeg = 2.5;
    public const double CompareM = 1.6, ReachM = 6.0;
    public const int InARow = 4;
    /// <summary>Comparisons the day's shift needs, and the share of them within <see cref="ShiftWithinM"/> of it. One of more
    /// than <see cref="MostShiftM"/> (a base set up elsewhere) needs <see cref="BigShiftNeeds"/>: the day may have begun on
    /// a cut.</summary>
    public const int ShiftNeeds = 100, BigShiftNeeds = 500;
    public const double ShiftShare = 0.7, ShiftWithinM = 0.04, MostShiftM = 0.10;

    private const double TiltReachM = 1.5, PassedM = 8.0, RunGapM = 7.0, SureOff = 1.5;
    private const int OwnPass = 60, MostEarly = 1000;
    private const ushort Same = 0, Changed = 1;

    private readonly TerrainSurfaceBuilder _map;
    private readonly ushort _session;
    private readonly GroundPoints _verdicts = new();
    private readonly List<TerrainPoint> _near = new(), _nearVerdicts = new();
    private readonly Queue<(double E, double N, double Up)> _own = new();       // the last points of the pass being driven
    private readonly List<(TerrainPoint P, Finding F)> _run = new();
    private readonly List<(TerrainPoint P, bool Trusted, bool Added)> _early = new();
    private readonly Queue<(TerrainPoint P, Finding F)> _toClear = new();
    private readonly List<double> _differences = new();
    private bool _inChange;
    private int _way;

    private readonly record struct Finding(bool Any, bool SameSpot, bool Changed, bool Unsure, bool ByTilt, double Off, bool Today, double Older);

    public GroundRepair(TerrainSurfaceBuilder map, ushort session) { _map = map; _session = session; }

    /// <summary>Points put in the map and taken out of it since these lists were last cleared, for the field's file.</summary>
    public List<TerrainPoint> Added { get; } = new();
    public List<TerrainPoint> Removed { get; } = new();
    /// <summary>Those of <see cref="Added"/> that take the place of ground changed.</summary>
    public List<TerrainPoint> Repaired { get; } = new();

    /// <summary>Today's height shift, metres; null until known.</summary>
    public double? Shift { get; private set; }

    /// <summary>Stretches of ground found changed.</summary>
    public int Changes { get; private set; }

    /// <summary>One new point. <paramref name="trusted"/>: its roll and pitch agree with the map or were proved right
    /// (<see cref="MapHealing"/>). One that is not counts for its height alone, and only where the tractor stood about level
    /// and a wrong roll hardly moves it.</summary>
    public void Look(in TerrainPoint p, bool trusted)
    {
        if (AlreadyIn(p)) return;   // it counted for its height before its roll was proved
        var f = Compare(p);
        if (double.IsFinite(f.Older)) Differs(f.Older);
        if (Shift == null && f.Any && !f.Today && _early.Count < MostEarly)
        {
            // judged again once the day's shift is known; new ground goes into the map meanwhile
            bool add = trusted && !f.SameSpot;
            if (add) Add(p);
            _early.Add((p, trusted, add));
            return;
        }
        Judge(p, f, trusted, false);
    }

    /// <summary>The field is left: the old points still waiting for the tractor to be past them go.</summary>
    public void Finish()
    {
        while (_toClear.Count > 0) Clear();
    }

    private void Judge(in TerrainPoint p, Finding f, bool trusted, bool added)
    {
        if (f.Unsure && _inChange) f = f with { Changed = true, Off = f.ByTilt ? _way : f.Off };
        bool counts = trusted || (!f.ByTilt && Math.Abs(p.RollDeg) <= 2 && !(Math.Abs(p.PitchDeg) > 2));
        if (f.Changed && counts && (f.Today || Shift != null))
        {
            if (_run.Count > 0 && (_run[^1].F.ByTilt != f.ByTilt || Math.Sign(_run[^1].F.Off) != Math.Sign(f.Off)
                || Apart(_run[^1].P, p) > RunGapM)) _run.Clear();
            _run.Add((p, f));
            if (_inChange || _run.Count >= InARow)
            {
                if (!_inChange) Changes++;
                _inChange = true;
                _way = Math.Sign(f.Off);
                foreach (var (q, qf) in _run)
                {
                    if (!added || !q.Equals(p)) Add(q);
                    Repaired.Add(q with { Source = _session });
                    _verdicts.Add(q with { Up = qf.Off, Source = Changed });
                    _toClear.Enqueue((q, qf));
                }
                _run.Clear();
            }
        }
        else if (!f.Any || f.Unsure)
        {
            if (trusted && !added && !f.SameSpot) Add(p);
        }
        else if (!f.Changed)
        {
            _run.Clear();
            _inChange = false;
            _verdicts.Add(p with { Up = 0, Source = Same });
            if (trusted && !added && !f.SameSpot) Add(p);
        }
        while (_toClear.Count > 0 && Apart(_toClear.Peek().P, p) > PassedM) Clear();
    }

    private static double Apart(in TerrainPoint a, in TerrainPoint b) =>
        Math.Sqrt((a.E - b.E) * (a.E - b.E) + (a.N - b.N) * (a.N - b.N));

    private void Add(in TerrainPoint p)
    {
        var own = p with { Source = _session };
        _map.Add(own);
        Added.Add(own);
        _own.Enqueue((p.E, p.N, p.Up));
        if (_own.Count > OwnPass) _own.Dequeue();
    }

    // the new point against the old one that can say the most about it
    private Finding Compare(in TerrainPoint p)
    {
        _near.Clear();
        _map.Points.Near(p.E, p.N, CompareM, _near);
        double up = p.Up - (Shift ?? 0), best = double.PositiveInfinity, bestOlder = double.PositiveInfinity, older = double.NaN;
        var found = default(Finding);
        bool sameSpot = false;
        foreach (var o in _near)
        {
            bool today = o.Source == _session;
            if (today && OfThisPass(o)) continue;
            double d = Apart(o, p);
            var (off, may) = Off(p, up, o, d);
            if (!double.IsFinite(off)) continue;
            bool same = d <= SameSpotM && double.IsFinite(o.PitchDeg);
            sameSpot |= same;
            if (!today && may < bestOlder) { bestOlder = may; older = off + (Shift ?? 0); }
            double rank = may + (today ? 0 : 0.03);
            if (rank >= best) continue;
            best = rank;
            bool near = d <= SameSpotM, byHeight = Math.Abs(off) > may, byTilt = !byHeight && TiltApart(p, o) > SameTiltDeg;
            bool sure = near || Math.Abs(off) > SureOff * may;
            found = new Finding(true, false, (byHeight || byTilt) && sure, (byHeight || byTilt) && !sure, byTilt,
                byHeight ? off : 1, today, double.NaN);
        }
        return found with { SameSpot = sameSpot, Older = older };
    }

    private bool AlreadyIn(in TerrainPoint p)
    {
        _near.Clear();
        _map.Points.Near(p.E, p.N, 0.004, _near);
        foreach (var o in _near) if (o.Source == _session) return true;
        return false;
    }

    private bool OfThisPass(in TerrainPoint o)
    {
        foreach (var (e, n, _) in _own)
            if (Math.Abs(e - o.E) < 0.005 && Math.Abs(n - o.N) < 0.005) return true;
        return false;
    }

    // how much higher the new point is than the old one's ground at its place, and how much it may be without a change
    private static (double Off, double May) Off(in TerrainPoint p, double up, in TerrainPoint o, double d)
    {
        double e = p.E - o.E, n = p.N - o.N;
        bool ps = Slope(p, out var pg), os = Slope(o, out var og);
        if (!ps && !os && d > SameSpotM) return (double.NaN, 0);
        if (!os) og = pg;
        if (!ps || d <= SameSpotM) pg = og;
        double rise = 0.5 * ((pg.East + og.East) * e + (pg.North + og.North) * n);
        double bend = Math.Sqrt((pg.East - og.East) * (pg.East - og.East) + (pg.North - og.North) * (pg.North - og.North));
        return (up - o.Up - rise, SameHeightM + 0.25 * bend * d + 0.01 * d);
    }

    private static bool Slope(in TerrainPoint p, out GroundGradient g)
    {
        g = default;
        if (!double.IsFinite(p.HeadingRad) || !double.IsFinite(p.RollDeg)) return false;
        g = GroundGradient.FromAttitude(p.HeadingRad, p.RollDeg, double.IsFinite(p.PitchDeg) ? p.PitchDeg : 0);
        return double.IsFinite(p.PitchDeg);
    }

    private static double TiltApart(in TerrainPoint p, in TerrainPoint o)
    {
        if (!Slope(p, out var a) || !Slope(o, out var b)) return 0;
        return Math.Atan(Math.Sqrt((a.East - b.East) * (a.East - b.East) + (a.North - b.North) * (a.North - b.North))) * 180 / Math.PI;
    }

    // the old points round a changed one, once the tractor is past them and what lies ahead of it was looked at too
    private void Clear()
    {
        var (p, f) = _toClear.Dequeue();
        double reach = f.ByTilt ? TiltReachM : ReachM, up = p.Up - (Shift ?? 0);
        _map.Remove(p.E, p.N, reach, o =>
        {
            if (o.Source == _session && OfThisPass(o)) return false;
            double d = Apart(o, p);
            if (f.ByTilt) { if (TiltApart(p, o) < SameTiltDeg / 2) return false; }
            else
            {
                var (off, _) = Off(p, up, o with { Up = o.Up - (_map.Points.Shift(o.Source) ?? 0) }, d);
                if (!double.IsFinite(off)) off = up - o.Up;
                if (off * Math.Sign(f.Off) < Math.Max(SameHeightM, Math.Abs(f.Off) / 2)) return false;
            }
            if (!NearestIsChanged(o)) return false;
            Removed.Add(o);
            return true;
        });
    }

    private bool NearestIsChanged(in TerrainPoint o)
    {
        _nearVerdicts.Clear();
        _verdicts.Near(o.E, o.N, ReachM + 0.1, _nearVerdicts);
        double best = double.PositiveInfinity;
        bool changed = false;
        foreach (var v in _nearVerdicts)
        {
            double d = Apart(v, o);
            if (d < best) { best = d; changed = v.Source == Changed; }
        }
        return changed;
    }

    private void Differs(double off)
    {
        if (_differences.Count >= BigShiftNeeds) return;
        _differences.Add(off);
        int c = _differences.Count;
        if (c < ShiftNeeds || c % 50 != 0 || (Shift != null && c < BigShiftNeeds)) return;
        var sorted = _differences.ToArray();
        Array.Sort(sorted);
        int most = 0, at = 0;
        for (int i = 0, j = 0; j < c; j++)
        {
            while (sorted[j] - sorted[i] > 2 * ShiftWithinM) i++;
            if (j - i + 1 > most) { most = j - i + 1; at = i; }
        }
        double shift = sorted[at + most / 2];
        bool sure = most >= ShiftShare * c && (Math.Abs(shift) <= MostShiftM || c >= BigShiftNeeds);
        if (!sure || (Shift is { } known && Math.Abs(shift - known) < 0.02)) return;
        Shift = Math.Round(shift, 3);
        _map.SetShift(_session, Shift.Value);
        ShiftChanged = true;
        var early = _early.ToArray();
        _early.Clear();
        foreach (var (p, trusted, added) in early) Judge(p, Compare(p), trusted, added);
    }

    /// <summary>The shift was found since this was last cleared: it goes into the field's file.</summary>
    public bool ShiftChanged { get; set; }
}
