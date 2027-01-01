// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.ImplementSteer;
using NUnit.Framework;

namespace AgOpenWeb.SlideSimulator.Tests;

/// <summary>
/// Level ground where the soil pulls the implement to one side (<see cref="BiasDamping.PullFloor"/>; T, 31 Dec 2026: a
/// 60 ft pull-type planter drifts 5 to 10 inches off its line on flat ground), with tractors and implements from small
/// to very large, deep tillage to hardly any drag. The pull is on the implement's openers alone
/// (<see cref="Soil.OpenerPullEast"/>), a share of its weight; every number here is simulator-only.
/// </summary>
public class SoilPullGateTests
{
    internal sealed record Rig(string Name, TractorSpec Tractor, ImplementSpec Implement, double Pull)
    {
        public bool Trailed => Implement.Linkage is Linkage.Drawbar or Linkage.TowBetween or Linkage.SemiMounted;
        public override string ToString() => Name;
    }

    private static TrailedSpec Body(double mass, double axle, double cg, double wheelShare, double track, double openers, double grip,
        double draft, double sidePull = 0) => new()
    {
        Mass = mass, ToAxle = axle, ToCg = cg, WheelShare = wheelShare, WheelTrack = track, Cornering = 4.5, ToOpeners = openers,
        OpenerStiffness = grip, Draft = draft, OpenerSidePull = sidePull,
    };

    private static ImplementSpec Drawbar(string name, double width, double toWork, TrailedSpec body) => new()
    {
        Name = name, Linkage = Linkage.Drawbar, Width = width, ToWork = toWork, Tool = body, Antenna = new AntennaSpec(toWork + 0.2, 0, 2),
    };

    private static readonly TractorSpec Small = new()
    {
        Wheelbase = 2.2, Track = 1.6, Mass = 4200, CgAhead = 0.95, DrawbarBehind = 1.0, ThreePointBehind = 0.85, AntennaAhead = 1.1,
        AntennaHeight = 2.7, MaxSteerDeg = 42,
    };
    private static readonly TractorSpec Mid = TractorSpec.RowCrop;
    private static readonly TractorSpec Large = new()
    {
        Wheelbase = 3.15, Track = 2.2, Mass = 17_000, CgAhead = 1.35, DrawbarBehind = 1.4, AntennaHeight = 3.5,
    };
    // the size of a big four-wheel drive, steered by its front wheels (the simulator has no articulated tractor)
    private static readonly TractorSpec Huge = new()
    {
        Wheelbase = 3.9, Track = 2.6, Mass = 26_000, CgAhead = 2.1, DrawbarBehind = 1.7, AntennaAhead = 2.4, AntennaHeight = 3.8,
        MaxSteerDeg = 32, Steering = new(20, 0.2, 0.1),
    };

    private static readonly ImplementSpec LightSeeder = Drawbar("light seeder 3 m", 3, 2.3, Body(900, 2.6, 2.2, 0.85, 2, 2.3, 9_000, 2_000));
    private static readonly ImplementSpec ThreePoint = ImplementSpec.ThreePointTool;

    internal static readonly Rig[] Fleet =
    [
        new("small + light seeder 3 m", Small, LightSeeder, 0.03),
        new("small + trailed sprayer, no drag", Small, Drawbar("sprayer 12 m", 12, 3.4, Body(2500, 3.3, 3.1, 0.9, 1.7, 3.3, 0, 0)), 0.02),
        new("small + heavy drill 4 m", Small, Drawbar("drill 4 m", 4, 3.6, Body(5500, 4.2, 3.6, 0.8, 3, 3.6, 60_000, 12_000)), 0.03),
        new("mid + light harrow 12 m", Mid, Drawbar("harrow 12 m", 12, 5, Body(2200, 3.5, 4, 0.7, 4, 5, 12_000, 6_000)), 0.03),
        new("mid + semi-mounted drill", Mid, ImplementSpec.SemiMountedDrill, 0.03),
        new("large + 16-row planter", Large, ImplementSpec.DrawbarPlanter, 0.04),
        new("large + 60 ft planter", Large, Drawbar("60 ft planter", 18.3, 7.5, Body(14_000, 8, 7.3, 0.85, 4, 7.5, 135_000, 36_000, 300)), 0.045),
        new("large + disc harrow 10 m", Large, Drawbar("disc harrow 10 m", 10, 5, Body(10_000, 5, 5, 0.5, 4, 5, 260_000, 60_000, 3_000)), 0.08),
        new("large + light seeder 3 m", Large, LightSeeder, 0.03),
        new("huge + deep ripper 5 m", Huge, Drawbar("ripper 5 m", 5, 4, Body(7500, 5.5, 4.2, 0.4, 3.5, 4, 450_000, 110_000)), 0.15),
        new("huge + tow-between seeder", Huge, ImplementSpec.TowBetweenSeeder, 0.04),
        new("huge + 60 ft air drill, cart between", Huge, ImplementSpec.TowBetweenSeeder with
        {
            Width = 18.3, ToWork = 7, Antenna = new AntennaSpec(7.4, 0, 2), Tool = Body(14_000, 8, 6.5, 0.9, 9, 7, 220_000, 55_000),
            Tank = ImplementSpec.TowBetweenSeeder.Tank! with { Mass = 22_000, ToAxle = 5.5, ToCg = 5.1, ToRearHitch = 7.2 },
        }, 0.04),
        new("mid + 3-point cultivator", Mid, ThreePoint, 0.04),
        new("large + 3-point subsoiler 4 m", Large, ThreePoint with { Width = 4, MountedMass = 2500, MountedOpenerStiffness = 350_000, MountedReach = 1.3 }, 0.15),
        new("small + 3-point seeder 3 m", Small, ThreePoint with { Width = 3, MountedMass = 600, MountedOpenerStiffness = 15_000, MountedReach = 1.2 }, 0.03),
    ];

    /// <summary>Level ground, a little looser than firm, whose soil pulls the openers east by a share of the implement's weight.</summary>
    private sealed class PullingSoil(Func<double, double> pullAtNorth) : ITerrain
    {
        public double Height(double e, double n) => 0;
        public Soil SoilAt(double e, double n) => new(0.8, 0, 0) { OpenerPullEast = pullAtNorth(n) };
    }

    private static Course Level(string name, Func<double, double> pull) => new(name, new PullingSoil(pull), GuidePath.From(0, 0, 0).Straight(400));
    private static Course NoPull(double a) => Level("no pull", _ => 0);
    private static Course Steady(double a) => Level("steady pull", _ => a);
    private static Course Changing(double a) => Level("changing pull", n => a * 0.8 * (Math.Sin(n / 17) + Math.Sin(n / 31 + 1) + Math.Sin(n / 53 + 2)));
    // whole one way, over to the other in 5 m, every 60 m
    private static Course Flipping(double a) => Level("pull that flips sides", n => a * Math.Clamp(Math.Sin(Math.PI * n / 60) * 60 / Math.PI / 2.5, -1, 1));

    private const int Seeds = 2;
    private static readonly double[] Speeds = [5, 9];

    private static (ImplementLineGateTests.Score B, ImplementLineGateTests.Score P, int Stops)[] Pair(Course course, Rig r, double mph,
        ImplementLineGateTests.Conditions w, BiasDamping? biases)
        => Enumerable.Range(1, Seeds).Select(k =>
        {
            var s = ImplementLineGateTests.Sensors(10, k);
            var b = ImplementLineGateTests.RunTractorOnly(course, r.Implement, mph, 10, 100, s, w, tractor: r.Tractor);
            var (p, st) = ImplementLineGateTests.RunPlanner(course, r.Implement, mph, 10, 100, sensors: s, biases: biases, world: w, tractor: r.Tractor);
            return (b, p, st.Stops);
        }).ToArray();

    private sealed record Result(Rig Rig, double Mph, string Course, double B, double Bp, double P, double Pp, int Stops)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"{Course,-22}{Rig.Name,-37}{Mph,3} mph: tractor-only {B * 100,5:0.0} p95 {Bp * 100,5:0.0} | planner {P * 100,5:0.0} p95 {Pp * 100,5:0.0} cm") +
            (Stops > 0 ? $" STOPS {Stops}" : "");
    }

    private static Result[] Run(Func<double, Course> course, ImplementLineGateTests.Conditions w, IEnumerable<Rig> rigs, BiasDamping? biases = null)
    {
        var jobs = (from r in rigs from m in Speeds select (r, m)).ToArray();
        var res = new Result[jobs.Length];
        Parallel.For(0, jobs.Length, j =>
        {
            var (r, m) = jobs[j];
            var c = course(r.Pull);
            var x = Pair(c, r, m, w, biases);
            res[j] = new(r, m, c.Name, x.Average(y => y.B.Mean), x.Average(y => y.B.P95), x.Average(y => y.P.Mean), x.Average(y => y.P.P95), x.Sum(y => y.Stops));
        });
        foreach (var r in res) TestContext.Out.WriteLine(r);
        return res;
    }

    private static ImplementLineGateTests.Conditions World(bool second) => new(second ? DynamicWorld.Default : null, 0);

    /// <summary>Metres: a couple of millimetres are not chased (T, 1 Jan 2027). The most seen: 2.2 mm with no pull (the 60 ft
    /// air drill, 9 mph), 2.9 mm with a pull that flips sides (the small tractor's drill, 9 mph).</summary>
    private const double Couple = 0.003;

    /// <summary>The quick look of every test run: the 60 ft planter and the small tractor's drill, pulled and not.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void A_wide_planter_and_a_small_drill_pulled_aside_are_held_nearer_their_line(bool second)
    {
        var rigs = Fleet.Where(f => f.Name.Contains("60 ft planter") || f.Name.Contains("heavy drill")).ToArray();
        var pulled = Run(Steady, World(second), rigs).Concat(Run(Changing, World(second), rigs)).ToArray();
        var notPulled = Run(NoPull, World(second), rigs);
        Assert.Multiple(() =>
        {
            foreach (var r in pulled) Assert.That(r.P, Is.LessThan((r.B > 0.05 ? 0.5 : 0.9) * r.B), r.ToString());
            foreach (var r in notPulled) Assert.That(r.P, Is.LessThan(r.B + Couple), r.ToString());
            foreach (var r in pulled.Concat(notPulled)) Assert.That(r.Stops, Is.Zero, r.ToString());
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Hardening")]
    public void A_trailed_implement_the_soil_pulls_aside_on_level_ground_is_held_nearer_its_line(bool second)
    {
        var w = World(second);
        var trailed = Fleet.Where(f => f.Trailed).ToArray();
        var steady = Run(Steady, w, trailed);
        var changing = Run(Changing, w, trailed);
        Assert.Multiple(() =>
        {
            foreach (var r in steady.Concat(changing))
            {
                Assert.That(r.Stops, Is.Zero, r.ToString());
                Assert.That(r.P, Is.LessThan(r.B + Couple), r.ToString());
            }
            // where tractor-only leaves the implement 4 cm or more off: at least half of a lasting pull's drift, a quarter of a changing one's
            foreach (var r in steady.Where(r => r.B > 0.04)) Assert.That(r.P, Is.LessThan(0.5 * r.B), r.ToString());
            foreach (var r in changing.Where(r => r.B > 0.04)) Assert.That(r.P, Is.LessThan(0.75 * r.B), r.ToString());
        });
    }

    /// <summary>The hardest the soil can do: with the tractor moved over for a pull one way, a pull that turns round puts the
    /// implement off by both until the tractor is over. Its error is lower on average; its worst moments can be worse than
    /// tractor-only's, and are printed.</summary>
    [TestCase(false)]
    [TestCase(true)]
    [Category("Hardening")]
    public void A_pull_that_flips_sides_leaves_the_implement_nearer_its_line_on_average(bool second)
    {
        foreach (var r in Run(Flipping, World(second), Fleet.Where(f => f.Trailed)))
        {
            Assert.That(r.Stops, Is.Zero, r.ToString());
            Assert.That(r.P, Is.LessThan(r.B + Couple), r.ToString());
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Hardening")]
    public void With_no_pull_every_implement_is_steered_as_near_its_line_as_tractor_only(bool second)
    {
        foreach (var r in Run(NoPull, World(second), Fleet))
        {
            Assert.That(r.Stops, Is.Zero, r.ToString());
            Assert.That(r.P, Is.LessThan(r.B + Couple), r.ToString());
        }
    }

    [Test]
    public void A_mounted_implement_on_level_ground_is_steered_as_tractor_only_steers_it()
    {
        foreach (var r in Run(Changing, World(false), Fleet.Where(f => !f.Trailed)))
            Assert.That(r.P, Is.EqualTo(r.B).Within(Couple), r.ToString());
    }

    /// <summary>The whole fleet on level ground, or on the gate's hills and curves (<c>SET=hills</c>), with the pull seen and
    /// with level ground handed back as before; <c>FLOORS</c> (<see cref="BiasDamping.PullFloor"/>, commas), <c>WORLD</c>,
    /// <c>ONLY</c> (parts of names, commas).</summary>
    [Test, Explicit]
    public void Look()
    {
        var only = (Environment.GetEnvironmentVariable("ONLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var rigs = Fleet.Where(f => only.Length == 0 || only.Any(f.Name.Contains)).ToArray();
        Func<double, Course>[] courses = Environment.GetEnvironmentVariable("SET") == "hills"
            ? ImplementLineGateTests.GateCourses.Select(c => (Func<double, Course>)(_ => c())).ToArray()
            : [NoPull, Steady, Changing, Flipping];
        var floors = Environment.GetEnvironmentVariable("FLOORS") is { Length: > 0 } f
            ? f.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)) : [0, BiasDamping.Default.PullFloor];
        foreach (var d in floors.Select(x => BiasDamping.Default with { PullFloor = x }))
        {
            TestContext.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"== PullFloor {d.PullFloor}"));
            foreach (var c in courses) Run(c, ImplementLineGateTests.Conditions.FromEnv, rigs, d);
        }
    }
}
