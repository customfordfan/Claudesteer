// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;

namespace AgOpenWeb.Services.Track;

/// <summary>
/// The lines of an implement that does not go a whole number of times into the planted passes: its passes are laid side
/// by side over the rows, from the outer edge of the first pass planted. The joint between two planted passes is a joint
/// where it was planted, as wide as it was made. Every line follows the planted pass its middle is on, so none cuts
/// across the field; where two passes do not lie side by side (<see cref="Joint"/>), or the count of the rows does not
/// agree across their joint (rows that started or ended between them), a line ends and another starts.
/// <para>Pure: worked out by <see cref="SureTrackGuidanceService"/> under its lock, it holds no state of the
/// application.</para>
/// </summary>
internal sealed class SureTrackSideBySide
{
    /// <summary>A line made.</summary>
    /// <param name="FirstRow">The first of the rows it takes, counted across the part of the field from 0.</param>
    /// <param name="Straddles">It reaches over a joint between two planted passes.</param>
    internal sealed record MadeLine(List<Vec3> Points, int FirstRow, int LastRow, int RowCount, bool Straddles);

    /// <summary>A planted pass given.</summary>
    internal readonly record struct Planted(int Number, SureTrackPassLines Lines);

    /// <summary>
    /// The joint between two passes may be this much wider or narrower than a row spacing, in spacings: past half a row
    /// a row of the next pass would be at another row unit's place.
    /// </summary>
    private const double MostJointOff = 0.5;
    /// <summary>
    /// A joint that good somewhere goes on as long as it is off by less than this: a wobble on the day it was planted
    /// does not cut the line, whose own rows are where they were.
    /// </summary>
    private const double MostJointWobble = 1.0;
    /// <summary>A joint off by more for no longer than this goes on too.</summary>
    private const int MostStationsApart = 30;
    /// <summary>The joint is judged by its mean over this far each way, so a wobble does not cut a line.</summary>
    private const int JointMeanStations = 10;
    /// <summary>Two passes side by side for less than this are not taken for neighbours.</summary>
    private const int LeastJointStations = 10;
    /// <summary>cos 20°: passes turned further from each other do not lie side by side.</summary>
    private const double LeastSameWay = 0.94;
    /// <summary>A pass shorter than this is not where the count starts, if there is a longer one.</summary>
    private const double LeastFirstPassM = 50.0;
    /// <summary>Rows left over for less than this along a pass have no line of their own where a line of more rows goes on.</summary>
    private const double LeastOwnLineM = 30.0;
    private const double MostUnrecordedM = SureTrackPassLines.MaxGapM;

    private const int Left = 0, Right = 1;

    /// <summary>What lies beside a pass at one station; Node -1 for nothing.</summary>
    private readonly record struct Joint(int Node, int Station, double Gap, bool SameWay)
    {
        public static readonly Joint None = new(-1, 0, 0, false);
    }

    /// <summary>One unbroken run of a planted pass.</summary>
    private sealed class Node
    {
        public required int Number { get; init; }
        public required SureTrackPassLines Lines { get; init; }
        public required List<SureTrackPassLines.Station> Stations { get; init; }
        public required bool[] Recorded { get; init; }
        public required Joint[][] Beside { get; init; }
        public int Rows => Lines.RowCount;
        public double Length => Stations[^1].S - Stations[0].S;

        /// <summary>Which part of the field it is in, from 1; 0 before it is placed.</summary>
        public int Part;
        /// <summary>Driven the other way from the one the part's lines are given in.</summary>
        public bool Reversed;
        /// <summary>The row its left row is, counted across the part from where the count starts, looking the part's way.</summary>
        public int Column;
    }

    private readonly double _spacing;
    private readonly int _implementRows;
    private readonly bool _between;
    private readonly int _shift;
    private readonly List<Node> _nodes = new();

    private SureTrackSideBySide(double spacing, int implementRows, bool between, int shift)
    {
        _spacing = spacing;
        _implementRows = implementRows;
        _between = between;
        _shift = shift;
    }

    /// <summary>The lines over <paramref name="passes"/> (in the order they were planted), left to right in each part of the field.</summary>
    /// <param name="shift">The first joint of the implement's passes this many rows in from the edge.</param>
    public static List<MadeLine> Lay(IEnumerable<Planted> passes, double spacing, int implementRows, bool between, int shift)
    {
        var work = new SureTrackSideBySide(spacing, implementRows, between, shift % implementRows);
        foreach (var pass in passes)
            for (int k = 0; k < pass.Lines.StretchCount; k++)
                foreach (var run in pass.Lines.StationsOf(k))
                {
                    var beside = new[] { new Joint[run.Count], new Joint[run.Count] };
                    Array.Fill(beside[Left], Joint.None);
                    Array.Fill(beside[Right], Joint.None);
                    work._nodes.Add(new Node
                    {
                        Number = pass.Number, Lines = pass.Lines, Stations = run,
                        Recorded = pass.Lines.RecordedAt(k, run), Beside = beside,
                    });
                }
        work.FindJoints();
        work.CountRows();
        return work.MakeLines();
    }

    // ── Which passes lie side by side, and where ───────────────────────────────

    /// <summary>How far the outer row on a side of the pass is from its middle.</summary>
    private static double Reach(Node node, int side) => side == Right
        ? node.Lines.OffsetAt(node.Rows - 1, 0)
        : -node.Lines.OffsetAt(0, 0);

    private void FindJoints()
    {
        const double cell = 4.0;
        var places = new Dictionary<(int, int), List<(int Node, int Station)>>();
        for (int n = 0; n < _nodes.Count; n++)
            for (int i = 0; i < _nodes[n].Stations.Count; i++)
            {
                var m = _nodes[n].Stations[i].Middle;
                var key = ((int)Math.Floor(m.Easting / cell), (int)Math.Floor(m.Northing / cell));
                if (!places.TryGetValue(key, out var there)) places[key] = there = new();
                there.Add((n, i));
            }

        for (int n = 0; n < _nodes.Count; n++)
            for (int side = Left; side <= Right; side++)
            {
                var found = new Joint[_nodes[n].Stations.Count];
                for (int i = 0; i < found.Length; i++) found[i] = Nearest(n, i, side);
                KeepTrueJoints(n, side, found);
            }

        Joint Nearest(int n, int i, int side)
        {
            var node = _nodes[n];
            var at = node.Stations[i];
            double way = side == Right ? 1 : -1;
            double reach = Reach(node, side);
            var target = at.Right(way * (2 * reach + _spacing)); // the middle of a pass as wide, one spacing on
            int ce = (int)Math.Floor(target.Easting / cell), cn = (int)Math.Floor(target.Northing / cell);
            double best = cell * cell;
            var joint = Joint.None;
            for (int de = -1; de <= 1; de++)
                for (int dn = -1; dn <= 1; dn++)
                {
                    if (!places.TryGetValue((ce + de, cn + dn), out var there)) continue;
                    foreach (var (m, j) in there)
                    {
                        // Each pair is looked at once, from the pass planted first.
                        if (m < n || (m == n && j <= i)) continue;
                        var other = _nodes[m].Stations[j];
                        double e = other.Middle.Easting - target.Easting, no = other.Middle.Northing - target.Northing;
                        double off = e * e + no * no;
                        if (off >= best) continue;
                        double along = at.East * other.East + at.North * other.North;
                        if (Math.Abs(along) < LeastSameWay) continue;
                        // Where the other pass crosses the line square to this one.
                        e = other.Middle.Easting - at.Middle.Easting;
                        no = other.Middle.Northing - at.Middle.Northing;
                        double ahead = e * at.East + no * at.North;
                        double right = e * at.North - no * at.East;
                        double turned = other.East * at.North - other.North * at.East;
                        right -= ahead * turned / along;
                        bool same = along > 0;
                        double gap = way * right - reach - Reach(_nodes[m], same ? 1 - side : side);
                        best = off;
                        joint = new Joint(m, j, gap, same);
                    }
                }
            return joint;
        }
    }

    /// <summary>
    /// Of the passes found beside one, those that lie beside it a spacing off, for long enough; written down on both.
    /// </summary>
    private void KeepTrueJoints(int n, int side, Joint[] found)
    {
        for (int from = 0; from < found.Length;)
        {
            int to = from + 1;
            while (to < found.Length && found[to].Node == found[from].Node && found[to].SameWay == found[from].SameWay
                && (found[to].Node < 0 || Math.Abs(found[to].Station - found[to - 1].Station) <= 4)) to++;
            if (found[from].Node >= 0 && to - from >= LeastJointStations)
            {
                var sums = new double[to - from + 1];
                for (int i = from; i < to; i++) sums[i - from + 1] = sums[i - from] + found[i].Gap;
                int start = -1, held = -1; // the joint being followed, and the last station it held at
                bool good = false;         // it was near enough a row spacing somewhere
                for (int i = from; i < to; i++)
                {
                    int a = Math.Max(from, i - JointMeanStations), b = Math.Min(to, i + JointMeanStations + 1);
                    double mean = (sums[b - from] - sums[a - from]) / (b - a);
                    double off = Math.Abs(mean - _spacing) / _spacing;
                    if (off > MostJointWobble) continue;
                    if (start >= 0 && i - held > MostStationsApart) End();
                    if (start < 0) start = i;
                    held = i;
                    good |= off <= MostJointOff;
                }
                End();

                void End()
                {
                    if (start >= 0 && good && held + 1 - start >= LeastJointStations) Write(start, held + 1);
                    start = -1;
                    good = false;
                }
            }
            from = to;
        }

        void Write(int start, int end)
        {
            var mine = _nodes[n].Beside[side];
            int m = found[start].Node;
            bool same = found[start].SameWay;
            var theirs = _nodes[m].Beside[same ? 1 - side : side];
            for (int i = start; i < end; i++)
            {
                if (mine[i].Node >= 0) continue;
                mine[i] = found[i];
                // The stations of the other pass up to the next one's: none left out on the outside of a bend.
                int j = found[i].Station, next = i + 1 < end ? found[i + 1].Station : j;
                for (int k = j; ; k += Math.Sign(next - j))
                {
                    if (theirs[k].Node < 0) theirs[k] = new Joint(n, i, found[i].Gap, same);
                    if (k == next) break;
                }
            }
        }
    }

    // ── The count of the rows across the field ─────────────────────────────────

    /// <summary>The joint on a side of the pass as the part's lines look, both passes saying so.</summary>
    private Joint BesideAt(int n, int station, int side)
    {
        var node = _nodes[n];
        int own = node.Reversed ? 1 - side : side;
        var joint = node.Beside[own][station];
        if (joint.Node < 0) return joint;
        var back = _nodes[joint.Node].Beside[joint.SameWay ? 1 - own : own][joint.Station];
        return back.Node == n && Math.Abs(back.Station - station) <= 4 ? joint : Joint.None;
    }

    /// <summary>
    /// Counts the rows from the outer edge of the first pass planted, the edge away from the pass planted next to it
    /// first, over the longest joints first: where the rows do not come out even all round, it shows at the shortest.
    /// </summary>
    private void CountRows()
    {
        var joints = new List<(int To, bool SameWay, int Side, int Length)>[_nodes.Count];
        for (int n = 0; n < _nodes.Count; n++)
        {
            var lengths = new Dictionary<(int, bool, int), int>();
            for (int side = Left; side <= Right; side++)
                foreach (var j in _nodes[n].Beside[side])
                    if (j.Node >= 0 && j.Node != n)
                        lengths[(j.Node, j.SameWay, side)] = lengths.GetValueOrDefault((j.Node, j.SameWay, side)) + 1;
            joints[n] = new();
            foreach (var ((to, same, side), length) in lengths) joints[n].Add((to, same, side, length));
        }

        int part = 0;
        for (int seed = 0; seed < _nodes.Count; seed++)
        {
            if (_nodes[seed].Part != 0) continue;
            int first = FirstPass(seed);
            var root = _nodes[first];
            root.Part = ++part;
            // The edge away from its first neighbour is the left one or the right one of the rows, as the count goes.
            int neighbour = int.MaxValue, towards = Right;
            foreach (var (to, _, side, _) in joints[first])
                if (to < neighbour) { neighbour = to; towards = side; }
            root.Column = towards == Right ? -_shift : _shift - root.Rows;

            var open = new PriorityQueue<(int From, int To, bool SameWay, int Side), (int, int, int)>();
            Open(first);
            while (open.TryDequeue(out var next, out _))
            {
                var node = _nodes[next.To];
                if (node.Part != 0) continue;
                var from = _nodes[next.From];
                node.Part = part;
                node.Reversed = from.Reversed != !next.SameWay;
                bool right = (next.Side == Right) != from.Reversed;
                node.Column = right ? from.Column + from.Rows : from.Column - node.Rows;
                Open(next.To);
            }

            void Open(int n)
            {
                foreach (var (to, same, side, length) in joints[n])
                    if (_nodes[to].Part == 0) open.Enqueue((n, to, same, side), (-length, n, to));
            }
        }

        int FirstPass(int seed)
        {
            // The nodes are in the order they were planted, so the first found is the first planted.
            var seen = new SortedSet<int> { seed };
            var stack = new Stack<int>(seen);
            while (stack.TryPop(out int n))
                foreach (var j in joints[n])
                    if (seen.Add(j.To)) stack.Push(j.To);
            foreach (int n in seen)
                if (_nodes[n].Length >= LeastFirstPassM) return n;
            return seed;
        }
    }

    // ── The lines ──────────────────────────────────────────────────────────────

    /// <summary>What the implement does at a station of the pass its middle is on.</summary>
    private readonly record struct Taken(int FirstRow, int LastRow, double Middle, bool OnJoint);

    private readonly record struct Stop(int Station, double Gap, bool Straddles);

    private int PassOf(int column) => (int)Math.Floor((double)column / _implementRows);

    /// <summary>A line being made.</summary>
    /// <param name="Pass">The pass of the implement, counted across the part.</param>
    /// <param name="Middle">Where the implement's middle runs, the way the part's lines are given.</param>
    private sealed record Making(Node Node, int Pass, Taken Taken, List<Stop> Stops, double Length, List<Vec2> Middle);

    private List<MadeLine> MakeLines()
    {
        var made = new List<Making>();
        for (int n = 0; n < _nodes.Count; n++)
        {
            var node = _nodes[n];
            var taken = new Dictionary<int, Taken?[]>(); // by pass of the implement, at each station; null: not on this one
            var gaps = new double[node.Stations.Count];
            for (int i = 0; i < node.Stations.Count; i++)
            {
                var (leftEnd, rightEnd) = RowsBeside(n, i, out gaps[i]);
                int last = PassOf(node.Column + node.Rows - 1 + _implementRows);
                for (int pass = PassOf(node.Column - _implementRows); pass <= last; pass++)
                {
                    // As rows of this pass: 0 its left one.
                    int a = pass * _implementRows - node.Column, b = a + _implementRows - 1;
                    bool atLeft = a <= leftEnd, atRight = b >= rightEnd;
                    a = Math.Max(a, leftEnd);
                    b = Math.Min(b, rightEnd);
                    if (a > b) continue;
                    double middle = a + SureTrackGuidanceService.ComputeTargetSlotPosition(b - a + 1, _between, atLeft, atRight);
                    int under = Math.Clamp((int)Math.Floor(middle), leftEnd, rightEnd);
                    if (under < 0 || under >= node.Rows) continue; // its middle is on another pass, which has the line
                    if (!AnyRecorded(n, i, a, b)) continue;
                    bool onJoint = under == node.Rows - 1 && middle > under && rightEnd >= node.Rows;
                    if (!taken.TryGetValue(pass, out var here)) taken[pass] = here = new Taken?[node.Stations.Count];
                    here[i] = new Taken(a, b, middle, onJoint);
                }
            }
            foreach (var (pass, here) in taken)
            {
                var runs = RunsOf(node, here);
                GoOnOverShortOnes(node, runs);
                foreach (var (rows, stations) in runs)
                    Finish(pass, rows, stations.ConvertAll(i => new Stop(i, gaps[i], rows.FirstRow < 0 || rows.LastRow >= node.Rows)));
            }

            void Finish(int pass, Taken taken, List<Stop> stops)
            {
                double length = node.Stations[stops[^1].Station].S - node.Stations[stops[0].Station].S;
                if (stops.Count < 2 || length < SureTrackPassLines.MinLengthM) return;
                made.Add(new Making(node, pass, taken, stops, length, MiddleOver(node, taken, stops)));
            }
        }
        for (int i = made.Count - 1; i >= 0; i--)
            if (GoesWithALongerOne(made[i], made)) made.RemoveAt(i);

        // Left to right in each part; its rows counted from its left one.
        var leftmost = new Dictionary<int, int>();
        foreach (var node in _nodes)
            leftmost[node.Part] = Math.Min(leftmost.GetValueOrDefault(node.Part, int.MaxValue), node.Column);
        var order = new List<(int Part, int First, int At)>(made.Count);
        for (int i = 0; i < made.Count; i++)
            order.Add((made[i].Node.Part, made[i].Node.Column + made[i].Taken.FirstRow - leftmost[made[i].Node.Part], i));
        order.Sort();
        var lines = new List<MadeLine>(made.Count);
        foreach (var (_, first, at) in order)
        {
            var (node, _, taken, stops, _, middle) = made[at];
            var thin = SureTrackRecorderService.SimplifyDouglasPeucker(middle.ConvertAll(p => new Vec3(p.Easting, p.Northing, 0)),
                SureTrackRecorderService.SimplifyToleranceMeters);
            if (thin.Count < 2) continue;
            int rows = taken.LastRow - taken.FirstRow + 1;
            lines.Add(new MadeLine(CurveProcessing.CalculateHeadings(thin), first, first + rows - 1, rows, stops.Exists(s => s.Straddles)));
        }
        return lines;
    }

    /// <summary>
    /// A short stretch of rows left over at the end of a longer line of the same pass of the implement is no line of its
    /// own: the longer one runs beside it already, or goes on along those rows to where they end.
    /// </summary>
    private bool GoesWithALongerOne(Making rest, List<Making> made)
    {
        if (rest.Length >= LeastOwnLineM) return false;
        double reach = 0.5 * _implementRows * _spacing;
        foreach (var longer in made)
        {
            if (longer.Node.Part != rest.Node.Part || longer.Pass != rest.Pass || longer.Length <= rest.Length) continue;
            if (rest.Middle.TrueForAll(p => longer.Middle.Exists(q =>
                    Math.Abs(q.Easting - p.Easting) <= reach && Math.Abs(q.Northing - p.Northing) <= reach
                    && GeometryMath.Distance(p, q) <= reach))) return true;

            // Where the longer line's middle would run by the rows left over.
            double middle = longer.Taken.Middle + longer.Node.Column - rest.Node.Column;
            var on = MiddleOver(rest.Node, rest.Taken with { Middle = middle, OnJoint = false }, rest.Stops);
            if (GoOn(longer.Middle, on)) return true;
            longer.Middle.Reverse();
            on.Reverse();
            bool before = GoOn(longer.Middle, on);
            longer.Middle.Reverse();
            if (before) return true;
        }
        return false;
    }

    /// <summary>Carries a line on past its end along <paramref name="next"/>, moved sideways to start where the line ends.</summary>
    private bool GoOn(List<Vec2> line, List<Vec2> next)
    {
        if (line.Count < 4) return false;
        Vec2 end = line[^1], back = line[^4];
        double length = GeometryMath.Distance(end, back);
        if (length < 0.5) return false;
        double te = (end.Easting - back.Easting) / length, tn = (end.Northing - back.Northing) / length;
        double Ahead(Vec2 p) => (p.Easting - end.Easting) * te + (p.Northing - end.Northing) * tn;
        int from = next.FindIndex(p => Ahead(p) > 0.5);
        if (from < 0 || Ahead(next[from]) > 2 * MostUnrecordedM) return false;
        double ahead = Ahead(next[from]);
        double e = end.Easting + ahead * te - next[from].Easting, n = end.Northing + ahead * tn - next[from].Northing;
        if (Math.Sqrt(e * e + n * n) > MostJointWobble * _spacing) return false;
        for (int i = from; i < next.Count; i++) line.Add(new Vec2(next[i].Easting + e, next[i].Northing + n));
        return true;
    }

    /// <summary>The stretches of a pass over which the implement takes the same rows.</summary>
    private static List<(Taken Rows, List<int> Stations)> RunsOf(Node node, Taken?[] taken)
    {
        var runs = new List<(Taken Rows, List<int> Stations)>();
        for (int i = 0; i < taken.Length; i++)
        {
            if (taken[i] is not { } rows) continue;
            if (runs.Count > 0 && runs[^1].Rows == rows && Touch(node, runs[^1].Stations, i)) runs[^1].Stations.Add(i);
            else runs.Add((rows, new List<int> { i }));
        }
        return runs;
    }

    private static bool Touch(Node node, List<int> before, int next) =>
        node.Stations[next].S - node.Stations[before[^1]].S <= MostUnrecordedM;

    /// <summary>
    /// The passes beside one another do not end at the same place to the metre: a line of more rows goes on over a
    /// short stretch where only some of them were planted, rather than end for one of a few metres on the rest.
    /// </summary>
    private static void GoOnOverShortOnes(Node node, List<(Taken Rows, List<int> Stations)> runs)
    {
        while (true)
        {
            int shortest = -1, into = -1;
            double least = LeastOwnLineM;
            for (int k = 0; k < runs.Count; k++)
            {
                double length = LengthOf(k);
                if (length >= least) continue;
                int beside = -1;
                if (k > 0 && Touch(node, runs[k - 1].Stations, runs[k].Stations[0])) beside = k - 1;
                if (k + 1 < runs.Count && Touch(node, runs[k].Stations, runs[k + 1].Stations[0])
                    && (beside < 0 || LengthOf(k + 1) > LengthOf(beside))) beside = k + 1;
                if (beside < 0 || LengthOf(beside) < length) continue;
                (shortest, into, least) = (k, beside, length);
            }
            if (shortest < 0) return;
            int first = Math.Min(shortest, into);
            runs[first].Stations.AddRange(runs[first + 1].Stations);
            runs[first] = (runs[into].Rows, runs[first].Stations);
            runs.RemoveAt(first + 1);
            if (first + 1 < runs.Count && runs[first + 1].Rows == runs[first].Rows
                && Touch(node, runs[first].Stations, runs[first + 1].Stations[0])) Join(first);
            if (first > 0 && runs[first - 1].Rows == runs[first].Rows
                && Touch(node, runs[first - 1].Stations, runs[first].Stations[0])) Join(first - 1);
        }

        double LengthOf(int k) => node.Stations[runs[k].Stations[^1]].S - node.Stations[runs[k].Stations[0]].S;

        void Join(int k)
        {
            runs[k].Stations.AddRange(runs[k + 1].Stations);
            runs.RemoveAt(k + 1);
        }
    }

    /// <summary>
    /// The outermost rows either way that lie side by side with this pass at a station and are counted the same, as rows
    /// of this pass, no further than the implement reaches.
    /// </summary>
    private (int Left, int Right) RowsBeside(int n, int station, out double gapRight)
    {
        gapRight = double.NaN;
        int left = 0, right = _nodes[n].Rows - 1;
        for (int side = Left; side <= Right; side++)
        {
            int at = n, i = station;
            while (side == Right ? right < _nodes[n].Rows + _implementRows : left > -_implementRows)
            {
                if (!TryStep(ref at, ref i, side, out double gap)) break;
                if (side == Right)
                {
                    if (right == _nodes[n].Rows - 1) gapRight = gap;
                    right += _nodes[at].Rows;
                }
                else left -= _nodes[at].Rows;
            }
        }
        return (left, right);
    }

    /// <summary>To the pass beside, when the rows are counted the same on both sides of the joint.</summary>
    private bool TryStep(ref int n, ref int station, int side, out double gap)
    {
        var joint = BesideAt(n, station, side);
        gap = joint.Gap;
        if (joint.Node < 0) return false;
        Node from = _nodes[n], to = _nodes[joint.Node];
        if ((from.Reversed == to.Reversed) != joint.SameWay) return false;
        int column = side == Right ? from.Column + from.Rows : from.Column - to.Rows;
        if ((column - to.Column) % _implementRows != 0) return false;
        n = joint.Node;
        station = joint.Station;
        return true;
    }

    private bool AnyRecorded(int n, int station, int first, int last)
    {
        for (int side = Left; side <= Right; side++)
        {
            int at = n, i = station, left = 0; // the left row of the pass looked at, as a row of the first
            while (true)
            {
                var node = _nodes[at];
                for (int r = Math.Max(first - left, 0); r <= Math.Min(last - left, node.Rows - 1); r++)
                    if (node.Recorded[i * node.Rows + (node.Reversed ? node.Rows - 1 - r : r)]) return true;
                if (side == Right ? left + node.Rows > last : left <= first) break;
                int rows = node.Rows;
                if (!TryStep(ref at, ref i, side, out _)) break;
                left += side == Right ? rows : -_nodes[at].Rows;
            }
        }
        return false;
    }

    /// <summary>Where the implement's middle runs over these stops, the way the part's lines are given.</summary>
    private List<Vec2> MiddleOver(Node node, Taken taken, List<Stop> stops)
    {
        var points = new List<Vec2>(stops.Count);
        var gaps = taken.OnJoint ? JointWidths(stops) : null;
        for (int k = 0; k < stops.Count; k++)
        {
            double offset = gaps != null
                ? PlaceOf(node, node.Rows - 1) + 0.5 * (node.Reversed ? -gaps[k] : gaps[k])
                : PlaceOf(node, taken.Middle);
            points.Add(node.Stations[stops[k].Station].Right(offset));
        }
        if (node.Reversed) points.Reverse();
        return points;
    }

    /// <summary>How wide the joint is at each stop; where the pass beside is not there, from the nearest places it is.</summary>
    private double[] JointWidths(List<Stop> stops)
    {
        var gaps = new double[stops.Count];
        int known = -1;
        for (int k = 0; k <= stops.Count; k++)
        {
            if (k < stops.Count && double.IsNaN(stops[k].Gap)) continue;
            double from = known >= 0 ? stops[known].Gap : k < stops.Count ? stops[k].Gap : _spacing;
            double to = k < stops.Count ? stops[k].Gap : from;
            for (int i = known + 1; i < k; i++) gaps[i] = from + (to - from) * (i - known) / (k - known);
            if (k < stops.Count) gaps[k] = to;
            known = k;
        }
        return gaps;
    }

    /// <summary>Metres right of the pass's middle, the way it was driven, of a row counted the part's way.</summary>
    private double PlaceOf(Node node, double row) => node.Lines.OffsetAt(node.Reversed ? node.Rows - 1 - row : row, _spacing);
}
