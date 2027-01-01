// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Track;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Track;

/// <summary>
/// A stop to clear a clog ends the recording and starts the next pass of the job, so one pass planted in one go came
/// back as two lines with a few metres between them, and AutoSteer let go there (T, 31 Dec 2026). The pieces are
/// healed back into one line, and where they were joined is marked on the map.
/// </summary>
[TestFixture]
public class SureTrackHealedRowTests
{
    private const int Rows = 16;

    private static double Bend(double n) => 0.0008 * (n - 40) * (n - 40);

    /// <summary>A pass planted in two goes, the sections off between <paramref name="stopAt"/> and the metre it starts again.</summary>
    private static List<TrackModel> InTwoGoes(double stopAt, double onAgain, double to = 160)
    {
        var field = SureTrackOwnPassLineTests.Plant("corn", 1, Bend, 0, stopAt);
        field.AddRange(SureTrackOwnPassLineTests.Plant("corn", 2, Bend, onAgain, to));
        return field;
    }

    [Test]
    public void A_stop_to_clear_a_clog_leaves_the_pass_with_one_whole_line()
    {
        var field = InTwoGoes(60, 70);
        var svc = new SureTrackGuidanceService(SureTrackOwnPassLineTests.Tool(Rows));

        var snap = svc.Enable(field, null);

        Assert.That(snap.Passes, Has.Count.EqualTo(1), "one pass was planted, so one line is steered");
        var line = snap.Passes[0].Track;
        Assert.That(line.Points[0].Northing, Is.EqualTo(0).Within(1.0));
        Assert.That(line.Points[^1].Northing, Is.EqualTo(160).Within(1.0));
        Assert.That(snap.Seams, Has.Count.EqualTo(Rows), "each row of the pass was healed, and says so");
    }

    [Test]
    public void The_healed_line_runs_through_the_break_where_the_implement_would_have_gone()
    {
        var snap = new SureTrackGuidanceService(SureTrackOwnPassLineTests.Tool(Rows)).Enable(InTwoGoes(60, 72), null);

        Assert.That(snap.Passes, Has.Count.EqualTo(1));
        double most = 0;
        foreach (var p in snap.Passes[0].Track.Points)
            if (p.Northing > 55 && p.Northing < 77) most = Math.Max(most, Math.Abs(p.Easting - Bend(p.Northing)));

        Assert.That(most, Is.LessThan(0.05), "the bridge follows the bend, not a straight line across it");
    }

    [Test]
    public void A_break_longer_than_twenty_five_metres_is_left_as_two_lines()
    {
        var snap = new SureTrackGuidanceService(SureTrackOwnPassLineTests.Tool(Rows)).Enable(InTwoGoes(60, 90), null);

        Assert.That(snap.Passes, Has.Count.EqualTo(2), "a break that long is two goes at the field, not one pass");
        Assert.That(snap.Seams, Is.Empty);
    }

    [Test]
    public void A_pass_planted_beside_another_is_never_joined_onto_it()
    {
        var field = SureTrackOwnPassLineTests.Plant("corn", 1, Bend, 0, 160);
        field.AddRange(SureTrackOwnPassLineTests.Plant("corn", 2, n => Bend(n) + Rows * 0.762, 0, 160));
        var snap = new SureTrackGuidanceService(SureTrackOwnPassLineTests.Tool(Rows)).Enable(field, null);

        Assert.That(snap.Passes, Has.Count.EqualTo(2));
        Assert.That(snap.Seams, Is.Empty, "nothing was broken, so nothing is marked");
    }
}
