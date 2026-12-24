// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.ImplementSteer;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>When the wheels do not follow the angle asked for (<see cref="WheelFollowWatch"/>), a steering taken to
/// turn them at 15 degrees a second.</summary>
public class WheelFollowWatchTests
{
    private const double Dt = 0.1;
    private static readonly SteeringResponse Assumed = new(15, 0, 0.2);

    // the longest the wheels were off, and whether that was a fault, for the angle asked at each time and the wheels'
    // answer to it
    private static bool Faulty(Func<double, double> asked, Func<double, double, double> nextWheel, double forS = 12)
    {
        var watch = new WheelFollowWatch();
        double wheel = 0;
        for (double t = 0; t < forS; t += Dt)
        {
            wheel = nextWheel(wheel, asked(t - Assumed.DelayS));
            if (watch.Add(t, asked(t), wheel, 2.0, Assumed, 40)) return true;
        }
        return false;
    }

    private static Func<double, double, double> Wheels(double degS) =>
        (wheel, asked) => wheel + Math.Clamp(asked - wheel, -degS * Dt, degS * Dt);

    // from one lock to the other and back, 3 s each: a steering of 15 degrees a second is still turning
    private static double LockToLock(double t) => t < 0 ? 0 : (int)(t / 3) % 2 == 0 ? 35 : -35;

    [Test]
    public void Wheels_quicker_than_assumed_are_no_fault() =>
        Assert.That(Faulty(LockToLock, Wheels(40)), Is.False);

    [Test]
    public void Wheels_as_quick_as_assumed_are_no_fault() =>
        Assert.That(Faulty(LockToLock, Wheels(15)), Is.False);

    [Test]
    public void Wheels_that_stay_where_they_are_are_a_fault() =>
        Assert.That(Faulty(t => t < 0 ? 0 : 10, (wheel, _) => wheel), Is.True);

    [Test]
    public void Wheels_that_turn_the_other_way_are_a_fault() =>
        Assert.That(Faulty(t => t < 0 ? 0 : 5, (wheel, asked) => Wheels(15)(wheel, -asked)), Is.True);

    [Test]
    public void Wheels_that_go_well_past_the_angle_asked_and_stay_there_are_a_fault() =>
        Assert.That(Faulty(t => t < 0 ? 0 : 10, (wheel, asked) => Wheels(40)(wheel, asked * 1.5)), Is.True);
}
