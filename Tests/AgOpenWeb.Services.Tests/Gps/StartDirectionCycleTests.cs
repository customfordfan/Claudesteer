// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Gps;

/// <summary>
/// Forwards or reverse at the start with one antenna (fork only), through the real GPS cycle: the receiver's fixes
/// (one antenna and an IMU, a <c>$PANDA</c>'s) go in at <see cref="GpsService"/>, and the heading and the reverse
/// state come out in the cycle's result, as the map, the guidance and the sections get them.
/// </summary>
[TestFixture]
[NonParallelizable]
public class StartDirectionCycleTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Path.Combine(Path.GetTempPath(), "aow-parked-cycle-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void Parked_then_started_again_the_tractor_backs_out_of_the_shed_the_right_way_round()
    {
        var tractor = new Tractor();
        using (var day1 = new App(_folder, tractor))
        {
            day1.Stand(1);
            day1.Drive(150, kmh: 8);
            day1.Stand(3);                           // parked in the shed, nose to the wall
            Assert.That(day1.Last.IsReverse, Is.False);
        }
        Assert.That(File.Exists(Path.Combine(_folder, StartDirectionService.FileName)), Is.True);

        tractor.ImuZero = 211;                       // the IMU starts from a new zero
        using var day2 = new App(_folder, tractor);
        day2.Stand(1);
        Assert.That(Off(day2.Last.Heading, tractor.Heading), Is.LessThan(1), "standing: the heading kept");

        double worst = 0;
        day2.Drive(-1, kmh: 2, each: () => worst = Math.Max(worst, Off(day2.Last.Heading, tractor.Heading)));

        Assert.That(day2.Last.IsReverse, Is.True, "a metre back");
        Assert.That(worst, Is.LessThan(2));
        Assert.That(day2.Told, Has.Count.EqualTo(1));
    }

    [Test]
    public void Without_it_the_same_start_draws_the_tractor_the_wrong_way_round()
    {
        var tractor = new Tractor();
        using (var day1 = new App(_folder, tractor, withService: false))
        {
            day1.Stand(1);
            day1.Drive(150, kmh: 8);
            day1.Stand(3);
        }
        tractor.ImuZero = 211;
        using var day2 = new App(_folder, tractor, withService: false);
        day2.Stand(1);
        day2.Drive(-3, kmh: 2);

        Assert.That(day2.Last.IsReverse, Is.False, "the reverse out of the shed is taken as forwards");
        Assert.That(Off(day2.Last.Heading, tractor.Heading), Is.GreaterThan(170));
    }

    [Test]
    public void Backed_out_first_with_nothing_kept_the_first_bend_puts_the_tractor_the_right_way_round()
    {
        var tractor = new Tractor();
        using var app = new App(_folder, tractor);
        app.Stand(1);
        app.Drive(-1.5);
        Assert.That(app.Last.IsReverse, Is.False);

        app.Drive(-6, wheels: 20);

        Assert.That(app.Last.IsReverse, Is.True);
        Assert.That(Off(app.Last.Heading, tractor.Heading), Is.LessThan(3));
        Assert.That(app.Told, Is.EqualTo(new[] { "Heading turned round: the first bend showed the tractor is reversing." }));
    }

    [Test]
    public void The_fix_the_heading_is_turned_round_on_already_carries_the_new_heading_and_reverse_state()
    {
        var tractor = new Tractor();
        using var app = new App(_folder, tractor);
        app.Stand(1);
        app.Drive(-1.5);

        // Fix by fix round the bend: no result with the heading one way and the reverse state the other.
        bool turned = false;
        app.Drive(-6, wheels: 20, each: () =>
        {
            bool wrongWay = Off(app.Last.Heading, tractor.Heading) > 90;
            Assert.That(app.Last.IsReverse, Is.EqualTo(!wrongWay), "heading and reverse state of one fix belong together");
            turned |= !wrongWay;
        });
        Assert.That(turned, Is.True);
    }

    [Test]
    public void With_two_antennas_nothing_changes_fix_for_fix_and_the_heading_is_kept_where_it_parks()
    {
        var tractor = new Tractor { Dual = true };
        double[] Run(bool withService)
        {
            tractor.E = tractor.N = tractor.Heading = 0;
            using var app = new App(_folder, tractor, withService);
            app.Config.Connections.IsDualGps = true;
            var headings = new List<double>();
            app.Stand(1);
            app.Drive(-3, each: () => headings.Add(app.Last.Heading));
            app.Drive(5, wheels: 20, each: () => headings.Add(app.Last.Heading));
            app.Stand(3);
            headings.Add(app.Last.IsReverse ? 1 : 0);
            return headings.ToArray();
        }

        double[] with = Run(withService: true), without = Run(withService: false);

        Assert.That(with, Is.EqualTo(without), "fix for fix the same");
        Assert.That(File.Exists(Path.Combine(_folder, StartDirectionService.FileName)), Is.True,
            "kept for a start before the antennas' heading comes");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void With_two_antennas_the_heading_lost_while_backing_does_not_turn_the_tractor_round(bool withService)
    {
        // The fix is the heading fusion's own: with the start direction service or without.
        var tractor = new Tractor { Dual = true };
        using var app = new App(_folder, tractor, withService);
        app.Config.Connections.IsDualGps = true;
        app.Stand(1);
        app.Drive(5);
        app.Drive(-2);
        Assume.That(app.Last.IsReverse, Is.True);

        tractor.Dual = false;                    // trees, the second antenna's cable: no antennas' heading
        double worst = 0;
        bool forwards = false;
        app.Drive(-5, each: () =>
        {
            worst = Math.Max(worst, Off(app.Last.Heading, tractor.Heading));
            forwards |= !app.Last.IsReverse;
        });

        Assert.That(worst, Is.LessThan(1), "the antennas' last heading goes on");
        Assert.That(forwards, Is.False, "and the tractor backs all the way");
    }

    [TestCase(true, 1)]
    [TestCase(false, 180)]
    public void With_two_antennas_a_start_before_the_antennas_heading_comes(bool withService, double offAtMost)
    {
        var tractor = new Tractor { Dual = true };
        using (var app = new App(_folder, tractor, withService))
        {
            app.Config.Connections.IsDualGps = true;
            app.Stand(1);
            app.Drive(10);
            app.Stand(3);                        // parked
        }

        // The key on again: the receiver's position comes before its heading, and the tractor backs out.
        tractor.Dual = false;
        tractor.ImuZero = 300;
        using (var app = new App(_folder, tractor, withService))
        {
            app.Config.Connections.IsDualGps = true;
            app.Stand(1);
            app.Drive(-3);
            double off = Off(app.Last.Heading, tractor.Heading);
            if (withService)
            {
                Assert.That(off, Is.LessThan(offAtMost), "the heading kept where it was parked");
                Assert.That(app.Last.IsReverse, Is.True);
            }
            else
            {
                Assert.That(off, Is.GreaterThan(offAtMost - 1), "without it: the first move taken as forwards");
                Assert.That(app.Last.IsReverse, Is.False);
            }

            tractor.Dual = true;                 // the antennas' heading comes
            app.Drive(-0.5);
            Assert.That(Off(app.Last.Heading, tractor.Heading), Is.LessThan(0.01));
            Assert.That(app.Last.IsReverse, Is.True);
        }
    }

    [Test]
    public void Another_position_source_s_heading_is_not_the_one_a_receiver_without_its_own_goes_on_from()
    {
        // Dual GPS on. The simulator (it gives a heading with every fix, as two antennas do) drove east; switched
        // off, the receiver's tractor faces west and drives forwards, its fixes with no antennas' heading.
        var tractor = new Tractor { Dual = true, Heading = 90 };
        using var app = new App(_folder, tractor);
        app.Config.Connections.IsDualGps = true;
        app.Simulator(true);
        app.Stand(1);
        app.Drive(5);
        Assume.That(Off(app.Last.Heading, 90), Is.LessThan(0.01));

        app.Simulator(false);
        tractor.Dual = false;
        tractor.Heading = 270;
        app.Stand(1);
        app.Drive(3);

        Assert.That(Off(app.Last.Heading, 270), Is.LessThan(1), "learned from the receiver's own first move");
        Assert.That(app.Last.IsReverse, Is.False);
    }

    private static double Off(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    /// <summary>The tractor itself: it outlives the app.</summary>
    private sealed class Tractor
    {
        public double E, N, Heading;
        public double ImuZero = 123;
        public double Wheels;
        public bool Dual;
    }

    /// <summary>One run of the app: the real GPS service, pipeline and heading fusion round the tractor.</summary>
    private sealed class App : IDisposable
    {
        private const double Lat0 = 38.57, Lon0 = -7.91, Wheelbase = 2.7;
        private static readonly double MetresPerDegree = 6_371_008.8 * Math.PI / 180.0;

        public readonly ConfigurationStore Config;
        public readonly List<string> Told = new();
        public GpsCycleResult Last = null!;
        private readonly Tractor _tractor;
        private readonly GpsService _gps = new();
        private readonly AutoSteerService _autoSteer;
        private readonly GpsPipelineService _pipeline;
        private readonly StartDirectionService? _startDirection;
        private long _nowMs = 9_000_000, _steerTicks = 1;

        public App(string folder, Tractor tractor, bool withService = true)
        {
            _tractor = tractor;
            Config = new ConfigurationStore();
            ConfigurationStore.SetInstance(Config);
            Config.Vehicle.AntennaPivot = 0;
            Config.Vehicle.AntennaOffset = 0;
            Config.Vehicle.AntennaHeight = 0;
            Config.Vehicle.Wheelbase = Wheelbase;
            Config.Connections.IsDualGps = false;
            Config.Connections.AutoDualFix = false;
            Config.Connections.RtkHold = false;
            _gps.Start();
            var toolPosition = new ToolPositionService(Config);
            var coverage = new CoverageMapService(Config);
            var sectionControl = new SectionControlService(toolPosition, coverage, Config);
            _autoSteer = new AutoSteerService(new TrackGuidanceService(), Substitute.For<IUdpCommunicationService>(), _gps, Config);
            _autoSteer.Start();
            var fusion = new GpsHeadingFusionService(Config);
            if (withService)
            {
                // The wheel angle as the steer module sends it (the pipeline's own AutoSteer service hears no module here).
                var steerModule = Substitute.For<IAutoSteerService>();
                steerModule.LastSteerReading.Returns(_ => (new SteerModuleData(_tractor.Wheels, 0, 0, false, false, false, false, 0),
                    DateTime.UtcNow, _steerTicks));
                _startDirection = new StartDirectionService(Config, fusion, steerModule, folder: folder,
                    clockMs: () => _nowMs, runIo: work => work());
                _startDirection.Notice += Told.Add;
                _startDirection.Start();
            }
            _pipeline = new GpsPipelineService(
                _gps, toolPosition, new TrackGuidanceService(),
                sectionControl, coverage, _autoSteer,
                new YouTurnGuidanceService(),
                new YouTurnStateMachine(
                    new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                        Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), Config),
                    new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, Config),
                    NullLogger<YouTurnStateMachine>.Instance, Config),
                Substitute.For<IAudioService>(),
                new PipelineIntents(),
                fusion,
                NullLogger<GpsPipelineService>.Instance,
                Config,
                new PositionEstimator(),
                startDirection: _startDirection);
            _pipeline.CycleCompleted += result => Last = result;
            _pipeline.SetLocalPlane(new LocalPlane(new Wgs84(Lat0, Lon0), new SharedFieldProperties()));
            _pipeline.SynchronousMode = true;
            _pipeline.Start();
        }

        private void Fix(double speedKmh)
        {
            _nowMs += 100;
            _steerTicks++;
            double heading = ((_tractor.Heading % 360) + 360) % 360;
            _gps.UpdateGpsData(new GpsData
            {
                CurrentPosition = new Position
                {
                    Latitude = Lat0 + _tractor.N / MetresPerDegree,
                    Longitude = Lon0 + _tractor.E / (MetresPerDegree * Math.Cos(Lat0 * Math.PI / 180.0)),
                    Heading = _tractor.Dual ? heading : 0,
                    Speed = speedKmh / 3.6,
                },
                FixQuality = 4,
                SatellitesInUse = 20,
                Hdop = 0.6,
                ImuHeading = (((_tractor.Heading + _tractor.ImuZero) % 360) + 360) % 360,
                ImuValid = !_tractor.Dual,
                HasDualHeading = _tractor.Dual,
            });
        }

        /// <summary>The simulator as the position source, or the receiver.</summary>
        public void Simulator(bool on) => _pipeline.SetSimulatorEnabled(on);

        public void Stand(double seconds)
        {
            for (int i = 0; i < (int)Math.Round(seconds * 10); i++) Fix(0);
        }

        public void Drive(double metres, double kmh = 3, double wheels = 0, Action? each = null)
        {
            _tractor.Wheels = wheels;
            double step = kmh / 3.6 * 0.1 * Math.Sign(metres);
            int fixes = (int)Math.Ceiling(Math.Abs(metres / step) - 1e-9);
            for (int i = 0; i < fixes; i++)
            {
                double rad = _tractor.Heading * Math.PI / 180.0;
                _tractor.E += step * Math.Sin(rad);
                _tractor.N += step * Math.Cos(rad);
                _tractor.Heading += step / Wheelbase * Math.Tan(wheels * Math.PI / 180.0) * 180.0 / Math.PI;
                Fix(kmh);
                each?.Invoke();
            }
            _tractor.Wheels = 0;
        }

        public void Dispose()
        {
            _pipeline.Stop();
            _startDirection?.Stop();
            _autoSteer.Stop();
            _gps.Stop();
        }
    }
}
