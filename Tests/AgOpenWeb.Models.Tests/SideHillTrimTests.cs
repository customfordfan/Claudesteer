// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;

namespace AgOpenWeb.Models.Tests;

[TestFixture]
public class SideHillTrimTests
{
    private const double Tilt = 0.14; // 8 degrees of roll

    private static SideHillTrim Drive(double miss, double tilt, double weight, double seconds, double missRate = 0)
    {
        var t = new SideHillTrim();
        for (double s = 0; s < seconds; s += 0.1)
        {
            var (f, steady) = t.Follow(tilt, 3, 0.1);
            t.Update(miss, f, weight * steady, 0.1, 3, missRate);
            t.Shift(f, weight * steady);
        }
        return t;
    }

    [Test]
    public void A_steady_miss_on_a_steady_side_hill_is_learned_and_taken_back()
    {
        var t = Drive(0.04, Tilt, 1, 200);
        Assert.That(t.Active, Is.True);
        Assert.That(t.Shift(Tilt, 1), Is.LessThan(-0.01)); // pushes against the miss
    }

    [Test]
    public void A_miss_within_the_receivers_noise_changes_nothing()
    {
        var t = Drive(0.006, Tilt, 1, 300);
        Assert.That(t.Active, Is.False);
        Assert.That(t.Shift(Tilt, 1), Is.EqualTo(0));
    }

    [Test]
    public void Level_ground_a_bend_a_swinging_or_large_miss_learn_nothing()
    {
        Assert.That(Drive(0.04, 0.01, 1, 300).Gain, Is.EqualTo(0));     // level
        Assert.That(Drive(0.04, Tilt, 0, 300).Gain, Is.EqualTo(0));     // not straight or not steady
        Assert.That(Drive(0.04, Tilt, 1, 300, 0.05).Gain, Is.EqualTo(0)); // swinging
        Assert.That(Drive(0.2, Tilt, 1, 300).Gain, Is.EqualTo(0));      // the planner still settling
    }

    [Test]
    public void The_shift_never_passes_its_cap()
    {
        var t = Drive(0.07, Tilt, 1, 2000);
        Assert.That(Math.Abs(t.Shift(Tilt, 1)), Is.LessThanOrEqualTo(SideHillTrim.CapM));
    }

    [Test]
    public void A_roll_that_changes_is_not_steady()
    {
        var t = new SideHillTrim();
        t.Follow(0.14, 3, 0.1);
        var (_, steady) = t.Follow(0.0, 3, 0.1);
        Assert.That(steady, Is.EqualTo(0));
    }

    [Test]
    public void A_bend_is_not_straight()
    {
        Assert.That(SideHillTrim.Straightness(0), Is.EqualTo(1));
        Assert.That(SideHillTrim.Straightness(1.0 / 100), Is.EqualTo(0));
    }
}
