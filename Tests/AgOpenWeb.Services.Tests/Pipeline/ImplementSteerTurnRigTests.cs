// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.ImplementSteer;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Implement;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// The full rig (the app's realistic simulator, a trailed drill sliding on an ordinary field's gentle side hills, its own
/// board's sentences, every fix through the real GPS cycle) driven through everything between two passes: up a pass,
/// round the automatic U-turn and down the next one; from the headland onto a pass; the S beside a hard fence. T, 23 Dec
/// 2026: the U-turn is the tractor's, so its settings, the fence and the headland hold as they do without the implement
/// steering, which takes over again once the tractor is on the pass; and from no start is it worse than tractor-only.
/// </summary>
[TestFixture, NonParallelizable] // ConfigurationStore and the clock are statics
public class ImplementSteerTurnRigTests
{
    private static readonly Wgs84 Start = new(41.0203, -95.4497);
    private const double Dt = 0.1, ToolWidth = 6, Half = 150, HeadlandLine = 125;

    private GpsService _gps = null!;
    private GpsPipelineService _pipeline = null!;
    private LocalPlane _plane = null!;
    private ImplementSteerLink _link = null!;
    private List<GpsCycleResult> _results = null!;
    private TestClock _clock = null!;
    private PipelineIntents _intents = null!;
    private bool _withPlanner;
    private double _kmh = 8;

    [SetUp]
    public void SetUp()
    {
        _clock = new TestClock();
        Clock.Set(_clock);
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var c = ConfigurationStore.Instance;
        c.Vehicle.Wheelbase = 2.9; c.Vehicle.TrackWidth = 1.9; c.Vehicle.AntennaPivot = 1.2; c.Vehicle.AntennaHeight = 3.2;
        c.Vehicle.AntennaOffset = 0; c.Vehicle.MaxSteerAngle = 35; c.Vehicle.HitchLength = 1.5;
        c.AutoSteer.WheelSpeedDegS = 25;
        c.Tool.Width = ToolWidth; c.NumSections = 1; c.Tool.SetSectionWidth(0, ToolWidth * 100); c.Tool.Overlap = 0;
        c.Tool.IsToolTrailing = true; c.Tool.IsToolTBT = false; c.Tool.IsToolRearFixed = false; c.Tool.IsToolFrontFixed = false;
        c.Tool.TrailingHitchLength = 5; c.Tool.TrailingToolToPivotLength = 0;
        c.Connections.ImplementGpsEnabled = true;
        c.Connections.ImplementGpsAntennaBehindHitch = 5;
        c.Connections.ImplementGpsAntennaHeight = 2;
        c.Connections.RtkHold = false;
        c.Guidance.UTurnRadius = 7;
        c.Guidance.UTurnDistanceFromBoundary = 2;

        _gps = new GpsService();
        _gps.Start();
        var toolPosition = new ToolPositionService(c);
        var coverage = new CoverageMapService(c);
        var sections = new SectionControlService(toolPosition, coverage, c);
        var autoSteer = new AutoSteerService(new TrackGuidanceService(), Substitute.For<IUdpCommunicationService>(), _gps, c);
        _pipeline = new GpsPipelineService(_gps, toolPosition, new TrackGuidanceService(), sections, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, new Geometry.PolygonOffsetService(), c),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, c),
                NullLogger<YouTurnStateMachine>.Instance, c),
            Substitute.For<IAudioService>(), _intents = new PipelineIntents(), new GpsHeadingFusionService(c),
            NullLogger<GpsPipelineService>.Instance, c, new PositionEstimator(),
            _withPlanner ? new TurnPlannerService(NullLogger<TurnPlannerService>.Instance, inline: true) : null);
        _plane = new LocalPlane(Start, new SharedFieldProperties());
        _pipeline.SetLocalPlane(_plane);
        _pipeline.SetSimulatorEnabled(true);   // the app's simulator drives: its wheels and its implement are taken
        _pipeline.SynchronousMode = true;
        _link = new ImplementSteerLink();
        _pipeline.ImplementSteer = _link;
        _pipeline.Start();
        _results = new List<GpsCycleResult>();
        _pipeline.CycleCompleted += r => _results.Add(r);

        var boundary = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = Square(Half).Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() },
        };
        _pipeline.SetHasActiveField(true);
        _pipeline.SetBoundary(boundary);
        _pipeline.SetHeadlandLine(Square(HeadlandLine));
        _pipeline.SetHeadlandOn(true);
        _pipeline.SetActiveTrack(Models.Track.Track.FromABLine("AB", new Vec3(0, -Half, 0), new Vec3(0, Half, 0)), 0, 0);
        _pipeline.SetYouTurnConfig(uTurnSkipRows: 0, isSkipWorkedMode: false,
            headlandCalculatedWidth: Half - HeadlandLine, headlandDistance: Half - HeadlandLine);
        _pipeline.SetYouTurnEnabled(true);
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _gps.Stop();
        Clock.Reset();
    }

    private static List<Vec3> Square(double half)
    {
        var r = new List<Vec3>();
        for (double x = -half; x < half; x++) r.Add(new(x, -half, 0));
        for (double y = -half; y < half; y++) r.Add(new(half, y, 0));
        for (double x = half; x > -half; x--) r.Add(new(x, half, 0));
        for (double y = half; y > -half; y--) r.Add(new(-half, y, 0));
        return r;
    }

    private sealed record Run(double TractorOffM, int TurnFixes, int Steered, bool Completed, string? Stopped,
        double CropMeanM, double CropP95M, double AfterP95M);

    /// <summary>From 40 m up pass 0 to 40 m down the next pass, round the U-turn: how far the tractor went from the
    /// turn planned (at most), and the drill's working point off the next pass, over its first 40 m of crop and from 20 m
    /// after the turn.</summary>
    private Run Drive(bool on)
    {
        var c = ConfigurationStore.Instance;
        var chain = ProfileChain.From(c.Vehicle, c.Tool, c.Connections, c.Guidance, c.AutoSteer);
        _link.Settings = new ImplementSteerSettings(on, chain, null, 1, "rig", false, 0, null);
        var sim = new GpsSimulationService(c) { IsRealistic = true };
        var at = _plane.ConvertGeoCoordToWgs84(new GeoCoord(-100, ToolWidth / 2));
        sim.Initialize(at);
        sim.SetHeading(0);
        sim.StepDistance = _kmh / 40.0;
        sim.GpsDataUpdated += (_, e) => Feed(e.Data);
        sim.ImplementSentence += (s, _) =>
        {
            if (ImplementGpsSentence.TryParse(Encoding.ASCII.GetBytes(s), out var fix)) _link.Heard(fix, simulated: true);
        };
        _pipeline.SetAutoSteerEngaged(true);

        var crop = new List<double>();
        var after = new List<double>();
        List<Vec3>? turn = null;
        double tractorOff = 0;
        bool completed = false;
        double southAtCompletion = double.NaN;
        double steer = 0;
        int steered = 0, turnFixes = 0;
        string? stopped = null;
        for (double t = 0; t < 400 && stopped == null; t += Dt)
        {
            _clock.AdvanceSeconds(Dt);
            int before = _results.Count;
            sim.Tick(steer, Dt);
            if (_results.Count == before) continue;
            var r = _results[^1];
            if (r.AutoSteerDisengagedThisCycle) stopped = r.DisengageReason;
            steer = r.IsAutoSteerEngaged ? r.Guidance?.SteerAngle ?? 0 : 0;
            var rig = sim.Realistic!.Rig!;
            var w = rig.WorkingPoint;
            var wp = _plane.ConvertWgs84ToGeoCoord(sim.Realistic.Plane!.ConvertGeoCoordToWgs84(new GeoCoord(w.N, w.E)));

            if (!completed && r.YouTurn is { IsTriggered: true, TurnPath.Count: > 2 } yt)
            {
                turn ??= yt.TurnPath.ToList();
                turnFixes++;
                if (_link.View.Steering) steered++;
                tractorOff = Math.Max(tractorOff, DistanceTo(turn, r.Easting, r.Northing));
            }
            if (!completed && r.YouTurn is { JustCompleted: true })
            {
                completed = true;
                southAtCompletion = wp.Northing;
            }
            if (completed)
            {
                double down = southAtCompletion - wp.Northing;
                // the next pass is a drill's width west: its working line at x = -ToolWidth / 2
                double beside = Math.Abs(wp.Easting + ToolWidth / 2);
                if (wp.Northing is < HeadlandLine and > HeadlandLine - 40) crop.Add(beside);
                if (down > 20) after.Add(beside);
                if (down > 60) break;
            }
        }
        return new Run(tractorOff, turnFixes, steered, completed, stopped,
            crop.Count == 0 ? double.NaN : crop.Average(), crop.Count == 0 ? double.NaN : P95(crop), after.Count == 0 ? double.NaN : P95(after));
    }

    private static double DistanceTo(List<Vec3> p, double e, double n)
    {
        double best = double.PositiveInfinity;
        for (int i = 1; i < p.Count; i++)
        {
            double ax = p[i - 1].Easting, ay = p[i - 1].Northing, dx = p[i].Easting - ax, dy = p[i].Northing - ay;
            double l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0 : Math.Clamp(((e - ax) * dx + (n - ay) * dy) / l2, 0, 1);
            double px = ax + dx * t - e, py = ay + dy * t - n;
            best = Math.Min(best, px * px + py * py);
        }
        return Math.Sqrt(best);
    }

    private void Feed(SimulatedGpsData fix) => _gps.UpdateGpsData(new GpsData
    {
        CurrentPosition = new Position
        {
            Latitude = fix.Position.Latitude, Longitude = fix.Position.Longitude, Altitude = fix.Altitude,
            Heading = fix.HeadingDegrees, Speed = fix.SpeedKmh / 3.6,
        },
        FixQuality = 4, SatellitesInUse = fix.SatellitesTracked, Hdop = fix.Hdop,
        HasDualHeading = true, ImuHeading = fix.HeadingDegrees, ImuValid = true,
        ImuRoll = fix.RollDegrees, ImuPitch = fix.PitchDegrees,
        ImuYawRate = fix.YawRateDegS, SimulatorWheelDeg = fix.SteerAngleDegrees,
        SentenceType = GpsSentenceType.Simulator, IsValid = true,
        Timestamp = Clock.Current.Now, MotionTimestamp = Clock.Current.GetTimestamp(),
    });

    [TestCase(false)]
    [TestCase(true)]
    public void A_U_turn_is_driven_with_the_apps_own_steering_and_the_pass_after_it_is_never_worse(bool planner)
    {
        Run tractorOnly, forImplement;
        try
        {
            _withPlanner = planner;
            TearDown(); SetUp();
            tractorOnly = Drive(false);
            TearDown(); SetUp();
            forImplement = Drive(true);
        }
        finally { _withPlanner = false; }
        void Say(string name, Run r) => TestContext.Out.WriteLine(
            $"{name}: the tractor at most {r.TractorOffM * 100:F1} cm off the turn ({r.TurnFixes} fixes, {r.Steered} steered " +
            $"for the implement); next pass, first 40 m of crop mean {r.CropMeanM * 100:F1} cm, p95 {r.CropP95M * 100:F1} cm, " +
            $"from 20 m after the turn p95 {r.AfterP95M * 100:F1} cm; completed {r.Completed}, stopped: {r.Stopped ?? "no"}");
        Say("tractor-only", tractorOnly);
        Say("for the implement", forImplement);
        Assert.Multiple(() =>
        {
            Assert.That(tractorOnly.Completed && forImplement.Completed, "both turns made");
            Assert.That(forImplement.Stopped, Is.Null, "no stop");
            Assert.That(forImplement.TurnFixes, Is.GreaterThan(50), "the turn was seen");
            Assert.That(forImplement.Steered, Is.Zero, "nothing of the turn steered for the implement");
            Assert.That(forImplement.TractorOffM, Is.LessThanOrEqualTo(tractorOnly.TractorOffM + 0.05), "the tractor on the turn as without it");
            Assert.That(forImplement.CropMeanM, Is.LessThanOrEqualTo(tractorOnly.CropMeanM), "the next pass's first crop, mean");
            Assert.That(forImplement.CropP95M, Is.LessThanOrEqualTo(tractorOnly.CropP95M), "the next pass's first crop, p95");
            Assert.That(forImplement.AfterP95M, Is.LessThanOrEqualTo(tractorOnly.AfterP95M), "further down the next pass");
        });
    }

    [Test]
    public void Out_of_a_planner_turn_the_drill_settles_on_the_next_pass_and_does_not_swing_past_it()
    {
        // T, 17 Dec 2026: with steering for the implement, coming out of a U-turn onto the line the tractor swung past
        // it and took the neighbouring line. The search planner hands the turn over slanting, so the drill's target
        // path read onto the line jumped by metres; the drill swung 60 cm past the line and back (95 cm in the worst
        // case) where tractor-only settles within 8 cm.
        Run tractorOnly, forImplement;
        try
        {
            _withPlanner = true;
            TearDown(); SetUp();
            tractorOnly = Drive(false);
            TearDown(); SetUp();
            forImplement = Drive(true);
        }
        finally { _withPlanner = false; }
        TestContext.Out.WriteLine($"next pass p95: tractor-only {tractorOnly.AfterP95M * 100:F1} cm, for the implement {forImplement.AfterP95M * 100:F1} cm");
        Assert.Multiple(() =>
        {
            Assert.That(tractorOnly.Completed && forImplement.Completed, "both turns made");
            Assert.That(forImplement.Stopped, Is.Null, "no stop");
            Assert.That(forImplement.AfterP95M, Is.LessThanOrEqualTo(0.15), "settled on the next pass");
        });
    }

    // the passes' working lines lie every drill width from x = ToolWidth / 2
    private static double OffNearestPass(double e)
    {
        double k = Math.Round((e - ToolWidth / 2) / ToolWidth);
        return Math.Abs(e - ToolWidth / 2 - k * ToolWidth);
    }

    private sealed record EntryRun(double MeanM, double P95M, double MostM, int WayFixes, int Steered, bool OnPass, string? Stopped);

    /// <summary>AutoSteer engaged in the headland, slanting towards pass 0, with *Start of the pass*: the way onto the
    /// pass driven, then the pass. What counts is where the work starts: the drill's working point off its pass over the
    /// first 40 m of crop.</summary>
    private EntryRun DriveOnto(bool on, double startE = -25, double headingDeg = 55, double startN = -145)
    {
        var c = ConfigurationStore.Instance;
        c.Guidance.LineEntryMode = LineEntryMode.PassStart;
        _pipeline.SetYouTurnEnabled(false);
        var chain = ProfileChain.From(c.Vehicle, c.Tool, c.Connections, c.Guidance, c.AutoSteer);
        _link.Settings = new ImplementSteerSettings(on, chain, null, 1, "rig", false, 0, null);
        var sim = new GpsSimulationService(c) { IsRealistic = true };
        sim.Initialize(_plane.ConvertGeoCoordToWgs84(new GeoCoord(startN, startE)));
        sim.SetHeading(headingDeg * Math.PI / 180);
        sim.StepDistance = _kmh / 40.0;
        sim.GpsDataUpdated += (_, e) => Feed(e.Data);
        sim.ImplementSentence += (s, _) =>
        {
            if (ImplementGpsSentence.TryParse(Encoding.ASCII.GetBytes(s), out var fix)) _link.Heard(fix, simulated: true);
        };
        // a few fixes standing to settle the estimator, then AutoSteer on
        double steer = 0;
        for (int k = 0; k < 20; k++) { _clock.AdvanceSeconds(Dt); sim.Tick(0, Dt); }
        _pipeline.SetAutoSteerEngaged(true);

        var off = new List<double>();
        int wayFixes = 0, steered = 0;
        bool sawWay = false;
        string? stopped = null;
        for (double t = 0; t < 200 && stopped == null; t += Dt)
        {
            _clock.AdvanceSeconds(Dt);
            int before = _results.Count;
            sim.Tick(steer, Dt);
            if (_results.Count == before) continue;
            var r = _results[^1];
            if (r.AutoSteerDisengagedThisCycle)
            {
                stopped = r.DisengageReason;
            }
            steer = r.IsAutoSteerEngaged ? r.Guidance?.SteerAngle ?? 0 : 0;
            if (r.LineEntryPath is { Count: > 1 })
            {
                sawWay = true; wayFixes++;
                if (_link.View.Steering) steered++;
            }
            var w = sim.Realistic!.Rig!.WorkingPoint;
            var wp = _plane.ConvertWgs84ToGeoCoord(sim.Realistic.Plane!.ConvertGeoCoordToWgs84(new GeoCoord(w.N, w.E)));
            if (wp.Northing > -HeadlandLine && wp.Northing < -HeadlandLine + 40) off.Add(OffNearestPass(wp.Easting));
            if (wp.Northing > -HeadlandLine + 40) break;
        }
        off.Sort();
        return new EntryRun(off.Count == 0 ? double.NaN : off.Average(),
            off.Count == 0 ? double.NaN : off[(int)(0.95 * (off.Count - 1))], off.Count == 0 ? double.NaN : off[^1],
            wayFixes, steered, sawWay && off.Count > 20, stopped);
    }

    [Test]
    public void Onto_a_pass_from_the_headland_the_drill_starts_its_work_on_the_pass()
    {
        var tractorOnly = DriveOnto(false);
        TearDown(); SetUp();
        var forImplement = DriveOnto(true);
        void Say(string name, EntryRun r) => TestContext.Out.WriteLine(
            $"{name}: first 40 m of crop mean {r.MeanM * 100:F1} cm, p95 {r.P95M * 100:F1} cm " +
            $"({r.WayFixes} fixes on the way, {r.Steered} steered for the implement); on the pass {r.OnPass}, stopped: {r.Stopped ?? "no"}");
        Say("tractor-only", tractorOnly);
        Say("for the implement", forImplement);
        Assert.Multiple(() =>
        {
            Assert.That(tractorOnly.OnPass && forImplement.OnPass, "both drove the way onto the pass");
            Assert.That(forImplement.Stopped, Is.Null);
            Assert.That(forImplement.Steered, Is.Zero, "the way is driven with the app's own steering");
            Assert.That(forImplement.MeanM, Is.LessThanOrEqualTo(tractorOnly.MeanM), "mean: never worse than tractor-only");
            Assert.That(forImplement.P95M, Is.LessThanOrEqualTo(tractorOnly.P95M), "p95: never worse than tractor-only");
        });
    }

    /// <summary>Ways onto a pass (the start's northing, easting and heading): a study of 14 (the first, the test's above,
    /// with its neighbours, then starts nearer the pass and one that joins it from the side with no way planned), then nine
    /// that begin at the edge of the crop or leave the drill far off its pass there, up to 2.4 m, some of them where an
    /// earlier tuning wove. Steered for the implement, the 14 were twice as accurate on average over the first 40 m of crop
    /// and yet in 10 of them the worst moments (95th percentile) were worse than tractor-only's, by up to 6 cm, and in the
    /// join from the side 28 cm against 10 (T, 23 Dec 2026: never worse than tractor-only).</summary>
    private static readonly (double N, double E, double H)[] Starts =
    {
        (-145, -25, 55), (-145, -25, 50), (-145, -25, 60), (-145, -24, 55), (-145, -26, 55), (-146, -25, 55), (-144, -25, 55),
        (-145, -10, 40), (-145, -10, -40), (-145, 5, -55), (-145, 12, 30), (-145, 30, -20), (-145, -40, 45), (-145, 20, 60),
        (-134, 19, -9), (-134, -13, -32), (-135, 10, 10), (-137, 22, 12), (-139, -13, -40),
        (-147, 25, 14), (-145, 35, 6), (-136, 30, 19), (-135, 29, -56),
    };

    /// <summary>As near alike as two drives can be told apart, metres: the worst moments (95th percentile) are held to
    /// tractor-only's within it, the mean to tractor-only's itself.</summary>
    private const double Alike = 0.002;

    /// <summary>The one furthest moment, as the drill comes onto the crop 10 cm to 2.7 m off its pass whoever steers, is held
    /// to tractor-only's within 1.2 cm, or 1.5 % of it where it is over 80 cm. Of 240 starts at each of 5, 8, 12 and 14 km/h
    /// 51 of the 960 had it over 1 mm further, up to 1.1 cm at 8 km/h and up to 3.5 cm of 2.3 m at 14; the mean was nearer
    /// from every one.</summary>
    private static double AlikeAtTheMost(double tractorOnly) => Math.Max(0.012, 0.015 * tractorOnly);

    [TestCase(5)]
    [TestCase(8)]
    [TestCase(12)]
    public void Onto_a_pass_from_the_headland_no_start_is_worse_than_tractor_only(double kmh)
    {
        _kmh = kmh;
        try
        {
            var worse = new List<string>();
            double tractorSum = 0, implementSum = 0;
            foreach (var (n, e, h) in Starts)
            {
                TearDown(); SetUp();
                var tractorOnly = DriveOnto(false, e, h, n);
                TearDown(); SetUp();
                var forImplement = DriveOnto(true, e, h, n);
                tractorSum += tractorOnly.MeanM; implementSum += forImplement.MeanM;
                string line = $"start {n}/{e}/{h}: tractor-only mean {tractorOnly.MeanM * 100:F2} p95 {tractorOnly.P95M * 100:F2} most {tractorOnly.MostM * 100:F2} cm, " +
                    $"for the implement mean {forImplement.MeanM * 100:F2} p95 {forImplement.P95M * 100:F2} most {forImplement.MostM * 100:F2} cm, stopped: {forImplement.Stopped ?? "no"}";
                TestContext.Out.WriteLine(line);
                if (forImplement.Stopped != null || !(forImplement.MeanM <= tractorOnly.MeanM)
                    || !(forImplement.P95M <= tractorOnly.P95M + Alike) || !(forImplement.MostM <= tractorOnly.MostM + AlikeAtTheMost(tractorOnly.MostM)))
                    worse.Add(line);
            }
            Assert.Multiple(() =>
            {
                Assert.That(worse, Is.Empty, "worse than tractor-only from:\n" + string.Join("\n", worse));
                Assert.That(implementSum, Is.LessThan(0.7 * tractorSum), "and nearer the pass on average");
            });
        }
        finally { _kmh = 8; }
    }

    private static double P95(List<double> v)
    {
        var c = new List<double>(v);
        c.Sort();
        return c[(int)(0.95 * (c.Count - 1))];
    }

    private sealed record StepRun(double MeanM, double P95M, int SFixes, int Steered, bool SawS, string? Stopped, double WorstOutM, double EndE,
        double AfterMeanM, double AfterP95M, int AfterSteered);

    /// <summary>On the pass beside the hard west fence's pass, moved one pass left onto it (the drill's west end on the
    /// fence there): the S beside the fence, then the pass. The S keeps the app's own steering (held to the working
    /// point's path behind it, the drill swung 11 cm over the fence after it, against 3 cm); the pass after it is steered
    /// for the implement. The drill's working point off its pass from the move to 160 m on, on the pass after the S, and how far its west end
    /// went over the fence.</summary>
    private StepRun DriveStep(bool on)
    {
        var c = ConfigurationStore.Instance;
        _pipeline.SetYouTurnEnabled(false);
        _pipeline.SetBoundary(new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = Square(Half).Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(), IsHard = true,
            },
        });
        var chain = ProfileChain.From(c.Vehicle, c.Tool, c.Connections, c.Guidance, c.AutoSteer);
        _link.Settings = new ImplementSteerSettings(on, chain, null, 1, "rig", false, 0, null);
        var sim = new GpsSimulationService(c) { IsRealistic = true };
        const double from = -141; // pass -24's working line, the one beside the fence's at -147
        _pipeline.SetActiveTrack(Models.Track.Track.FromABLine("AB", new Vec3(0, -Half, 0), new Vec3(0, Half, 0)), -24, 0);
        sim.Initialize(_plane.ConvertGeoCoordToWgs84(new GeoCoord(-110, from)));
        sim.SetHeading(0);
        sim.StepDistance = _kmh / 40.0;
        sim.GpsDataUpdated += (_, e) => Feed(e.Data);
        sim.ImplementSentence += (s, _) =>
        {
            if (ImplementGpsSentence.TryParse(Encoding.ASCII.GetBytes(s), out var fix)) _link.Heard(fix, simulated: true);
        };
        _pipeline.SetAutoSteerEngaged(true);

        var off = new List<double>();
        var after = new List<double>();
        int sFixes = 0, steered = 0, afterSteered = 0;
        bool sawS = false;
        double movedAt = double.NaN, sEndedAt = double.NaN, worstOut = 0, steer = 0, endE = double.NaN;
        string? stopped = null;
        for (double t = 0; t < 200 && stopped == null; t += Dt)
        {
            _clock.AdvanceSeconds(Dt);
            int before = _results.Count;
            sim.Tick(steer, Dt);
            if (_results.Count == before) continue;
            var r = _results[^1];
            if (r.AutoSteerDisengagedThisCycle) stopped = r.DisengageReason;
            steer = r.IsAutoSteerEngaged ? r.Guidance?.SteerAngle ?? 0 : 0;
            var rig = sim.Realistic!.Rig!;
            var w = rig.WorkingPoint;
            var wp = _plane.ConvertWgs84ToGeoCoord(sim.Realistic.Plane!.ConvertGeoCoordToWgs84(new GeoCoord(w.N, w.E)));
            if (double.IsNaN(movedAt) && wp.Northing > -60) { _intents.RequestGuidanceSnap(left: true); movedAt = wp.Northing; }
            if (r.LineEntryPath is { Count: > 1 }) { sawS = true; sFixes++; if (_link.View.Steering) steered++; }
            else if (sawS && double.IsNaN(sEndedAt)) sEndedAt = wp.Northing;
            if (!double.IsNaN(movedAt))
            {
                // the drill's west end, half its width left of the working point across its heading
                double westE = wp.Easting - Math.Cos(w.Heading) * ToolWidth / 2;
                worstOut = Math.Max(worstOut, -Half - westE);
                if (wp.Northing > movedAt + 5) off.Add(OffNearestPass(wp.Easting));
                if (wp.Northing > sEndedAt + 10) { after.Add(OffNearestPass(wp.Easting)); if (_link.View.Steering) afterSteered++; }
                endE = wp.Easting;
                if (wp.Northing > movedAt + 160) break;
            }
        }
        off.Sort();
        return new StepRun(off.Count == 0 ? double.NaN : off.Average(),
            off.Count == 0 ? double.NaN : off[(int)(0.95 * (off.Count - 1))], sFixes, steered, sawS, stopped, worstOut, endE,
            after.Count == 0 ? double.NaN : after.Average(), after.Count == 0 ? double.NaN : P95(after), afterSteered);
    }

    [Test]
    public void Moved_onto_the_pass_along_a_hard_fence_the_S_keeps_the_apps_own_steering()
    {
        var tractorOnly = DriveStep(false);
        TearDown(); SetUp();
        var forImplement = DriveStep(true);
        void Say(string name, StepRun r) => TestContext.Out.WriteLine(
            $"{name}: from the move on mean {r.MeanM * 100:F2} cm, p95 {r.P95M * 100:F2} cm off its pass " +
            $"({r.SFixes} fixes on the S, {r.Steered} steered for the implement); S {r.SawS}, west end at most " +
            $"{r.WorstOutM * 100:F2} cm over the fence, ends at E {r.EndE:F2}, stopped: {r.Stopped ?? "no"}; " +
            $"the pass after the S mean {r.AfterMeanM * 100:F2} cm, p95 {r.AfterP95M * 100:F2} cm " +
            $"({r.AfterSteered} fixes steered for the implement)");
        Say("tractor-only", tractorOnly);
        Say("for the implement", forImplement);
        // On this flat pass the two are within a couple of millimetres (p95 2.7 cm against 2.9, the west end 2.8 cm over
        // the fence against 2.9: 23 Dec 2026).
        const double Tie = 0.002;
        Assert.Multiple(() =>
        {
            Assert.That(tractorOnly.SawS && forImplement.SawS, "the S driven both times");
            Assert.That(forImplement.Steered, Is.Zero, "the S keeps the app's own steering");
            Assert.That(forImplement.AfterSteered, Is.GreaterThan(0), "the pass after the S steered for the implement");
            Assert.That(tractorOnly.Stopped, Is.Null);
            Assert.That(forImplement.Stopped, Is.Null);
            Assert.That(forImplement.EndE, Is.EqualTo(-Half + ToolWidth / 2).Within(0.1), "on the pass along the fence");
            Assert.That(forImplement.MeanM, Is.LessThanOrEqualTo(tractorOnly.MeanM + Tie), "mean");
            Assert.That(forImplement.P95M, Is.LessThanOrEqualTo(tractorOnly.P95M + Tie), "p95");
            Assert.That(forImplement.AfterMeanM, Is.LessThanOrEqualTo(tractorOnly.AfterMeanM + Tie), "the pass after: mean");
            Assert.That(forImplement.AfterP95M, Is.LessThanOrEqualTo(tractorOnly.AfterP95M + Tie), "the pass after: p95");
            Assert.That(forImplement.WorstOutM, Is.LessThanOrEqualTo(Math.Max(tractorOnly.WorstOutM, 0) + 0.003),
                "over the fence");
        });
    }

    /// <summary>A line joined from the side with no way planned: how far the drill was off its pass over the first 60 m
    /// (mean), the furthest from 60 to 100 m, how often it went from over 10 cm on one side of the pass to over 10 cm on
    /// the other, how far the wheels were asked to turn in all, and from where on it stayed within 5 cm.</summary>
    private sealed record JoinRun(double MeanM, double LateM, int Swings, double TurnedDeg, double SettledAtM, int Steered, string? Stopped);

    /// <summary>Driven 20 m by hand, slanting <paramref name="headingDeg"/> towards or away from a pass, and AutoSteer put
    /// on <paramref name="offM"/> beside it; or (<paramref name="move"/>) on the pass, and the line moved one pass over.</summary>
    private JoinRun DriveJoin(bool on, double offM, double headingDeg, bool move = false)
    {
        var c = ConfigurationStore.Instance;
        _pipeline.SetYouTurnEnabled(false);
        var chain = ProfileChain.From(c.Vehicle, c.Tool, c.Connections, c.Guidance, c.AutoSteer);
        _link.Settings = new ImplementSteerSettings(on, chain, null, 1, "rig", false, 0, null);
        var sim = new GpsSimulationService(c) { IsRealistic = true };
        const double byHand = 20, onThePass = 60; // metres
        double pass = ToolWidth / 2, h = headingDeg * Math.PI / 180;
        sim.Initialize(_plane.ConvertGeoCoordToWgs84(new GeoCoord(-90 - byHand * Math.Cos(h), pass + offM - byHand * Math.Sin(h))));
        sim.SetHeading(h);
        sim.StepDistance = _kmh / 40.0;
        sim.GpsDataUpdated += (_, e) => Feed(e.Data);
        sim.ImplementSentence += (s, _) =>
        {
            if (ImplementGpsSentence.TryParse(Encoding.ASCII.GetBytes(s), out var fix)) _link.Heard(fix, simulated: true);
        };
        var off = new List<(double At, double Off)>();
        double steer = 0, driven = 0, turned = 0, from = double.NaN, tractorE = 0;
        int steered = 0;
        string? stopped = null;
        for (double t = 0; t < 200 && stopped == null; t += Dt)
        {
            _clock.AdvanceSeconds(Dt);
            int before = _results.Count;
            sim.Tick(steer, Dt);
            if (_results.Count == before) continue;
            var r = _results[^1];
            double last = driven;
            driven += _kmh / 3.6 * 0.1; // ten fixes a second
            if (last < byHand && driven >= byHand)
            {
                _pipeline.SetAutoSteerEngaged(true);
                if (!move) from = r.Northing;
                continue;
            }
            if (move && last < byHand + onThePass && driven >= byHand + onThePass)
            {
                _intents.RequestGuidanceSnap(left: false);
                from = r.Northing;
            }
            if (r.AutoSteerDisengagedThisCycle) stopped = r.DisengageReason;
            double asked = r.IsAutoSteerEngaged ? r.Guidance?.SteerAngle ?? 0 : 0;
            if (double.IsNaN(from)) { steer = asked; continue; }
            turned += Math.Abs(asked - steer);
            steer = asked;
            if (_link.View.Steering) steered++;
            var w = sim.Realistic!.Rig!.WorkingPoint;
            var wp = _plane.ConvertWgs84ToGeoCoord(sim.Realistic.Plane!.ConvertGeoCoordToWgs84(new GeoCoord(w.N, w.E)));
            off.Add((r.Northing - from, wp.Easting - pass));
            tractorE = r.Easting;
            if (r.Northing - from > 100) break;
        }
        // the pass joined: the nearest one to where the tractor ended
        double k = Math.Round((tractorE - pass) / ToolWidth) * ToolWidth;
        int swings = 0, side = 0;
        double mean = 0, late = 0, settled = 0;
        int counted = 0;
        foreach (var (at, o) in off)
        {
            double x = o - k;
            if (at < 60) { mean += Math.Abs(x); counted++; }
            else late = Math.Max(late, Math.Abs(x));
            if (Math.Abs(x) > 0.05) settled = at;
            if (Math.Abs(x) <= 0.1) continue;
            if (side != 0 && Math.Sign(x) != side) swings++;
            side = Math.Sign(x);
        }
        return new JoinRun(counted == 0 ? double.NaN : mean / counted, late, swings, turned, settled, steered, stopped);
    }

    [TestCase(5)]
    [TestCase(8)]
    [TestCase(12)]
    [TestCase(14)]
    public void Joined_from_the_side_the_drill_comes_onto_the_pass_sooner_than_tractor_only_and_does_not_weave(double kmh)
    {
        // T, 23 Dec 2026: no tractor-only steering onto a line because the tractor is off it. The line is steered for the
        // implement from wherever AutoSteer is put on; with the far side of the line dear again after each crossing the
        // drill wove across the pass.
        _kmh = kmh;
        try
        {
            var worse = new List<string>();
            foreach (var (offM, headingDeg, move) in new[]
            {
                (0.3, 0.0, false), (-0.6, 30, false), (1, -30, false), (-1.5, 0, false), (2, 15, false), (-2.7, -30, false),
                (2.7, 0, false), (1, 60, false), (-0.6, -75, false), (0, 0, true),
            })
            {
                TearDown(); SetUp();
                var tractorOnly = DriveJoin(false, offM, headingDeg, move);
                TearDown(); SetUp();
                var forImplement = DriveJoin(true, offM, headingDeg, move);
                string line = (move ? "moved a pass over" : $"{offM} m beside, {headingDeg}°") + ": " + Say("tractor-only", tractorOnly) + "; " +
                    Say("for the implement", forImplement);
                TestContext.Out.WriteLine(line);
                if (forImplement.Stopped != null || forImplement.Steered < 50 || !(forImplement.MeanM <= tractorOnly.MeanM)
                    || !(forImplement.LateM <= tractorOnly.LateM) || forImplement.Swings > Math.Max(2, tractorOnly.Swings) || forImplement.TurnedDeg > 300)
                    worse.Add(line);
            }
            Assert.That(worse, Is.Empty, "worse than tractor-only, or weaving:\n" + string.Join("\n", worse));
        }
        finally { _kmh = 8; }

        static string Say(string name, JoinRun r) =>
            $"{name} mean {r.MeanM * 100:F1} cm, from 60 m at most {r.LateM * 100:F1} cm, within 5 cm from {r.SettledAtM:F0} m, " +
            $"{r.Swings} swings, wheels {r.TurnedDeg:F0}°, stopped: {r.Stopped ?? "no"}";
    }
}
