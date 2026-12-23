// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.ImplementSteer;
using AgOpenWeb.SlideSimulator;
using static AgOpenWeb.SlideSimulator.Tests.ImplementLineGateTests;

namespace AgOpenWeb.SlideSimulator.Tests;

/// <summary>
/// The soft spots (<see cref="SoftSpots"/>) on the south-west Iowa terraces' contour pass, which crosses a sandy strip
/// twice, the first pass over that ground: nothing learned yet, no map. Each implement with them and without.
/// </summary>
[Category("Learning")]
public class SoftSpotGateTests
{
    private const double Hz = 10;
    private const int Seeds = 2;

    private static (double Mean, double P95) Drive(ImplementSpec implement, double mph, bool soft)
    {
        var s = Enumerable.Range(1, Seeds).AsParallel().Select(seed => RunPlanner(Courses.IowaTerraces(40), implement, mph, Hz,
            sensors: Sensors(Hz, seed), world: new Conditions(null, 0), ground: new GroundLearning { UsesSoftSpots = soft }).Item1).ToArray();
        return (s.Average(x => x.Mean) * 100, s.Average(x => x.P95) * 100);
    }

    [TestCase("16-row drawbar planter", 12)]
    [TestCase("16-row drawbar planter", 10)]
    [TestCase("tow-between air seeder", 12)]
    public void The_sandy_strip_costs_a_quarter_less_the_first_time_it_is_crossed(string name, double mph)
    {
        var implement = Implements.Single(i => i.Name == name);
        var (before, with) = (Drive(implement, mph, soft: false), Drive(implement, mph, soft: true));
        TestContext.Out.WriteLine($"{name} {mph} mph, mean/p95 cm: without {before.Mean:0.0}/{before.P95:0.0}, with {with.Mean:0.0}/{with.P95:0.0}");
        Assert.That(with.P95, Is.LessThan(0.75 * before.P95));
        Assert.That(with.Mean, Is.LessThan(before.Mean));
    }

    /// <summary>At 6 mph this seeder's tractor swings across its line: followed quicker there, it swung more and more
    /// (18 cm at its 95th percentile against 11).</summary>
    [Test]
    public void A_swinging_tractor_is_not_made_to_swing_more()
    {
        var (before, with) = (Drive(ImplementSpec.TowBetweenSeeder, 6, soft: false), Drive(ImplementSpec.TowBetweenSeeder, 6, soft: true));
        TestContext.Out.WriteLine($"mean/p95 cm: without {before.Mean:0.0}/{before.P95:0.0}, with {with.Mean:0.0}/{with.P95:0.0}");
        Assert.That(with.P95, Is.LessThanOrEqualTo(before.P95));
        Assert.That(with.Mean, Is.LessThanOrEqualTo(before.Mean));
    }
}
