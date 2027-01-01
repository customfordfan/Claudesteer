// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Track;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Track;

/// <summary>
/// A stop to clear a clog breaks a row in two and the rows after it are another pass of the job (T, 31 Dec 2026).
/// The two pieces are joined where the second goes on where the first was heading, and nowhere else.
/// </summary>
[TestFixture]
public class SureTrackHealTests
{
    private const double R = 400.0; // the row is a long bend, as a V curve round a terrace

    /// <summary>
    /// A piece of the bend from <paramref name="from"/> to <paramref name="to"/> metres along it, <paramref name="right"/>
    /// metres right of it, turned <paramref name="turnDeg"/> degrees about where it starts.
    /// </summary>
    private static List<Vec3> Piece(double from, double to, double right = 0, double turnDeg = 0)
    {
        var points = new List<Vec3>();
        for (double s = from; s <= to + 1e-9; s += 1.0)
        {
            double a = s / R;
            points.Add(new Vec3((R + right) * Math.Sin(a), R - (R + right) * Math.Cos(a), 0)); // centre (0, R), right is outward
        }
        if (turnDeg == 0) return points;
        double c = Math.Cos(turnDeg * Math.PI / 180.0), si = Math.Sin(turnDeg * Math.PI / 180.0);
        Vec3 at = points[0];
        return points.ConvertAll(p => new Vec3(
            at.Easting + c * (p.Easting - at.Easting) - si * (p.Northing - at.Northing),
            at.Northing + si * (p.Easting - at.Easting) + c * (p.Northing - at.Northing), 0));
    }

    /// <summary>
    /// A row recorded in two goes: <paramref name="first"/> metres planted, the sections off for <paramref name="gap"/>
    /// metres, then the rest, which may start <paramref name="right"/> metres to the side or <paramref name="turnDeg"/>
    /// degrees round.
    /// </summary>
    private static List<SureTrackHeal.Piece> Stop(double gap, double right = 0, double turnDeg = 0,
        double first = 60, double second = 60)
    {
        return new List<SureTrackHeal.Piece>
        {
            new(Piece(0, first), 3, 1),
            new(Piece(first + gap, first + gap + second, right, turnDeg), 3, 2),
        };
    }

    private static double LengthOf(IReadOnlyList<Vec3> p) => p.Zip(p.Skip(1), GeometryMath.Distance).Sum();

    [Test]
    public void A_stop_of_twelve_metres_in_a_row_is_healed_into_one_piece()
    {
        var seams = new List<SureTrackSeam>();
        var healed = SureTrackHeal.Heal(Stop(12), seams);

        Assert.That(healed, Has.Count.EqualTo(1));
        Assert.That(healed[0].Pass, Is.EqualTo(1), "it goes on in the pass it started in");
        Assert.That(LengthOf(healed[0].Points), Is.EqualTo(132).Within(0.2));
        Assert.That(seams, Has.Count.EqualTo(1), "and the healed part is marked");
    }

    [Test]
    public void The_seam_follows_the_bend_instead_of_cutting_across_it()
    {
        var healed = SureTrackHeal.Heal(Stop(12));

        foreach (var p in healed[0].Points)
        {
            double off = Math.Sqrt(p.Easting * p.Easting + (p.Northing - R) * (p.Northing - R)) - R;
            Assert.That(Math.Abs(off), Is.LessThan(0.02), $"at {p.Easting:0.0},{p.Northing:0.0}");
        }
    }

    [Test]
    public void A_stop_longer_than_twenty_five_metres_leaves_two_lines()
    {
        Assert.That(SureTrackHeal.Heal(Stop(20)), Has.Count.EqualTo(1), "T, 31 Dec 2026: 25 m is the gap to heal over");
        Assert.That(SureTrackHeal.Heal(Stop(30)), Has.Count.EqualTo(2));
    }

    [Test]
    public void A_piece_that_starts_to_the_side_is_not_joined_on()
    {
        Assert.That(SureTrackHeal.Heal(Stop(8, right: 0.4)), Has.Count.EqualTo(2));
        Assert.That(SureTrackHeal.Heal(Stop(8, right: 0.10)), Has.Count.EqualTo(1), "a hand's width is still the same row");
        Assert.That(SureTrackHeal.Heal(Stop(8, right: 0.22)), Has.Count.EqualTo(1),
            "T, 31 Dec 2026: a break that does not quite line up is healed too");
    }

    [Test]
    public void Close_rows_hold_the_sideways_limit_to_a_third_of_the_spacing()
    {
        // 15 inch rows: a piece 22 cm to the side is nearer the row beside than this one, so it is left as its own line.
        Assert.That(SureTrackHeal.Heal(Stop(8, right: 0.22), null, 0.381), Has.Count.EqualTo(2));
        Assert.That(SureTrackHeal.Heal(Stop(8, right: 0.10), null, 0.381), Has.Count.EqualTo(1));
    }

    [Test]
    public void At_the_point_of_a_V_where_the_two_pieces_go_their_own_ways_nothing_is_joined()
    {
        // The second piece leaves the point of the V at an angle: a seam to it would cut the corner off.
        Assert.That(SureTrackHeal.Heal(Stop(8, turnDeg: 20)), Has.Count.EqualTo(2), "20 degrees round is another line");
        Assert.That(SureTrackHeal.Heal(Stop(8, turnDeg: 10)), Has.Count.EqualTo(2), "and so is 10 degrees");
        Assert.That(SureTrackHeal.Heal(Stop(8, turnDeg: 5)), Has.Count.EqualTo(1),
            "T, 31 Dec 2026: a few degrees out is the same line driven on");
    }

    [Test]
    public void A_piece_too_short_to_say_where_it_is_heading_is_not_joined_on()
    {
        Assert.That(SureTrackHeal.Heal(Stop(8, second: 6)), Has.Count.EqualTo(2));
        Assert.That(SureTrackHeal.Heal(Stop(8, first: 6)), Has.Count.EqualTo(2));
    }

    [Test]
    public void The_row_beside_is_never_joined_onto_the_end_of_this_one()
    {
        var pieces = new List<SureTrackHeal.Piece> { new(Piece(0, 60), 3, 1), new(Piece(68, 128, right: 0.762), 4, 2) };

        Assert.That(SureTrackHeal.Heal(pieces), Has.Count.EqualTo(2));
    }

    [Test]
    public void A_gap_within_one_pass_of_the_job_is_left_as_it_was()
    {
        var pieces = new List<SureTrackHeal.Piece> { new(Piece(0, 60), 3, 1), new(Piece(68, 128), 3, 1) };

        Assert.That(SureTrackHeal.Heal(pieces), Has.Count.EqualTo(2), "the pass's own gaps are already seamd where they should be");
    }

    [Test]
    public void Two_stops_in_the_same_row_are_both_healed()
    {
        var pieces = new List<SureTrackHeal.Piece>
        {
            new(Piece(0, 60), 3, 1), new(Piece(70, 130), 3, 2), new(Piece(138, 198), 3, 3),
        };
        var seams = new List<SureTrackSeam>();

        var healed = SureTrackHeal.Heal(pieces, seams);

        Assert.That(healed, Has.Count.EqualTo(1));
        Assert.That(LengthOf(healed[0].Points), Is.EqualTo(198).Within(0.3));
        Assert.That(seams, Has.Count.EqualTo(2));
    }

    [Test]
    public void A_piece_recorded_back_the_other_way_is_not_joined_on()
    {
        var back = Piece(68, 128);
        back.Reverse();
        var pieces = new List<SureTrackHeal.Piece> { new(Piece(0, 60), 3, 1), new(back, 3, 2) };

        Assert.That(SureTrackHeal.Heal(pieces), Has.Count.EqualTo(2));
    }
}
