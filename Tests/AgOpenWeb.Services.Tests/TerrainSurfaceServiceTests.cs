// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.ImplementSteer;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Fields;
using AgOpenWeb.Services.Threading;
using AgOpenWeb.SlideSimulator;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The ground ahead (phase 3 of the plan for steering a passive implement; fork only): the service that keeps the open
/// field's ground map and the tractor's track, fed by the GPS cycle. The map's own rules are in
/// <c>TerrainSurfaceTests</c> (Models) and the phase's gate in <c>GroundAheadGateTests</c> (slide simulator).
/// The ground is a plane rising 5 % to the east: a tractor heading north has its right side up, roll -2.86°.
/// </summary>
[TestFixture]
public class TerrainSurfaceServiceTests
{
    private const double Rise = 0.05;
    private static readonly double PlaneRollDeg = -Math.Atan(Rise) * 180 / Math.PI;

    private string _dir = null!;
    private FieldState _field = null!;
    private ConfigurationStore _config = null!;
    private ManualUiTimer _timer = null!;
    private TerrainSurfaceService _service = null!;
    private double _now;
    private bool _simulatorOn;

    private sealed class OneTimer(ManualUiTimer timer) : AgOpenWeb.Services.Interfaces.IUiTimerFactory
    {
        public AgOpenWeb.Services.Interfaces.IUiTimer Create() => timer;
    }

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "aow-terrain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _field = new FieldState();
        _config = new ConfigurationStore();
        _config.Vehicle.AntennaHeight = 3.0;
        _timer = new ManualUiTimer();
        _service = new TerrainSurfaceService(_field, () => _simulatorOn, _config, new InlineUiDispatcher(), new OneTimer(_timer),
            NullLogger<TerrainSurfaceService>.Instance) { BuildInline = true };
        _service.Now = () => _now;
        _now = 0;
        _simulatorOn = false;
    }

    // the simulator switched on or off, seen at the next tick
    private void Simulator(bool on)
    {
        _simulatorOn = on;
        _timer.Fire();
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void Open()
    {
        _field.ActiveField = new Field { Name = "Plane", DirectoryPath = _dir };
        _timer.Fire();
    }

    // elevation.csv of passes north and south across the plane, the ground under the tractor with its roll
    private void WriteElevation(int quality = 4, double rollDeg = double.NaN)
    {
        var sb = new StringBuilder(ElevationLogService.Header).Append('\n');
        var inv = CultureInfo.InvariantCulture;
        for (int pass = 0; pass < 8; pass++)
        {
            double e = pass * 6.0;
            bool north = pass % 2 == 0;
            double heading = north ? 0 : 180;
            double roll = double.IsFinite(rollDeg) ? rollDeg : (north ? PlaneRollDeg : -PlaneRollDeg);
            for (int k = 0; k <= 40; k++)
            {
                double n = north ? k * 2.9 : 116 - k * 2.9;
                sb.AppendLine(string.Format(inv, "38.0,-8.0,{0:F3},{1},{2:F3},{3:F3},{4:F1},{5:F3},0.000",
                    Rise * e, quality, e, n, heading, roll));
            }
        }
        File.WriteAllText(Path.Combine(_dir, ElevationLogService.FileName), sb.ToString());
        _oldSources = GroundFile.FromRows(ElevationLogService.Read(_dir, 3)).Select(p => (int)p.Source).DefaultIfEmpty().Max();
    }

    private int _oldSources;

    // a fix of the cycle: the tractor heading north on the plane, its antenna 3 m above the ground under it
    private GpsCycleResult Fix(double e, double n, double rollDeg = double.NaN, int quality = 4, double speed = 2.0, bool simulated = false)
    {
        double roll = double.IsFinite(rollDeg) ? rollDeg : PlaneRollDeg;
        // the antenna leans with the roll: up axis tilted to the right by the roll (right side down positive)
        double r = roll * Math.PI / 180;
        double ae = e + 3.0 * Math.Sin(r), up = Rise * e + 3.0 * Math.Cos(r);
        return new GpsCycleResult
        {
            Easting = e, Northing = n, Heading = 0, Speed = speed, FixQuality = quality,
            AntennaEasting = ae, AntennaNorthing = n, Altitude = up,
            RollDegrees = roll, RollValid = true, PitchDegrees = 0, Simulated = simulated,
        };
    }

    [Test]
    public void A_field_opened_is_mapped_from_its_elevation_log()
    {
        WriteElevation();
        Open();
        var map = _service.Surface;
        Assert.That(map.DataCells, Is.GreaterThan(1000));
        Assert.That(map.TryAttitude(21.5, 60.5, 0, out var at), Is.True);
        Assert.That(at.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.2));
        Assert.That(at.PitchDeg, Is.EqualTo(0).Within(0.2));
        Assert.That(map.TryAttitude(200, 60, 0, out _), Is.False, "nothing past the log's reach");
    }

    [Test]
    public void Rows_not_RTK_fixed_are_left_out()
    {
        WriteElevation(quality: 5);
        Open();
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0));
    }

    [Test]
    public void A_field_with_no_elevation_log_has_an_empty_map()
    {
        Open();
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0));
    }

    [Test]
    public void Points_driven_enter_the_map_only_after_their_wait()
    {
        Open();
        for (int i = 0; i <= 300; i++)
        {
            _now = i * 0.1;
            _service.OnCycle(Fix(10, i * 0.2));
        }
        _now = 10;
        _timer.Fire();
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0), "the pass being driven is not in the map yet");
        _now = 30;
        _timer.Fire();
        var map = _service.Surface;
        Assert.That(map.DataCells, Is.GreaterThan(10), "after their 20 s the first 10 s are");
        Assert.That(map.TryAttitude(10, 10, 0, out var at), Is.True);
        Assert.That(at.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.3));
        Assert.That(map.TryAttitude(10, 55, 0, out _), Is.False, "the last 10 s still wait");
    }

    [Test]
    public void Fixes_not_RTK_fixed_add_nothing()
    {
        Open();
        for (int i = 0; i <= 300; i++)
        {
            _now = i * 0.1;
            _service.OnCycle(Fix(10, i * 0.2, quality: 5));
        }
        _now = 60;
        _timer.Fire();
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0));
        Assert.That(_service.TryBorrowedRoll(10, 20, 0, out _), Is.False);
    }

    [Test]
    public void An_implement_antenna_borrows_the_roll_from_the_tractor_s_track()
    {
        Open();
        for (int i = 0; i <= 200; i++)
        {
            _now = i * 0.1;
            _service.OnCycle(Fix(10, i * 0.2));
        }
        Assert.That(_service.TryBorrowedRoll(10.5, 30, 0, out var r), Is.True);
        Assert.That(r.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.01));
        Assert.That(r.IsNear, Is.True);
        Assert.That(r.BackM, Is.EqualTo(10).Within(0.5));
        Assert.That(_service.TryBorrowedRoll(10.5, 30, Math.PI, out var back), Is.True);
        Assert.That(back.RollDeg, Is.EqualTo(-PlaneRollDeg).Within(0.01), "read at the implement's own heading");
    }

    [Test]
    public void A_field_closed_drops_the_map_and_the_track()
    {
        WriteElevation();
        Open();
        for (int i = 0; i <= 50; i++) _service.OnCycle(Fix(10, i * 0.2));
        _field.ActiveField = null;
        _timer.Fire();
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0));
        Assert.That(_service.TryBorrowedRoll(10, 5, 0, out _), Is.False);
        _service.OnCycle(Fix(10, 20));
        Assert.That(_service.TryBorrowedRoll(10, 20, 0, out _), Is.False, "no field: nothing kept");
    }

    [Test]
    public void An_IMU_that_disagrees_with_the_map_for_3_s_takes_its_cells_out()
    {
        WriteElevation();
        Open();
        // the IMU reads 5° right side down where the map says 2.9° left side down
        for (int i = 0; i <= 40; i++)
        {
            _now = i * 0.1;
            _service.OnCycle(Fix(21.5, 40 + i * 0.2, rollDeg: 5));
        }
        Assert.That(_service.TakeOuts, Is.EqualTo(1));
        _timer.Fire();
        var map = _service.Surface;
        Assert.That(map.NotUsedCells, Is.GreaterThan(0));
        Assert.That(map.TryAttitude(21.5, 44, 0, out _), Is.False, "the cells driven over are taken out");
        Assert.That(map.TryAttitude(21.5, 100, 0, out _), Is.True, "and no others");
    }

    [Test]
    public void An_IMU_with_its_roll_inverted_is_taken_out_where_driven_and_spoils_nothing_beside_it()
    {
        // a careless operator: Invert roll set wrong, so the IMU reads +2.86° where the ground gives -2.86°
        WriteElevation();
        Open();
        for (int i = 0; i <= 400; i++)
        {
            _now = i * 0.1;
            _service.OnCycle(Fix(21.5, 20 + i * 0.2, rollDeg: -PlaneRollDeg));
        }
        Assert.That(_service.TakeOuts, Is.EqualTo(1));
        _now = 100;
        _timer.Fire();
        _now = 200;
        _timer.Fire();
        var map = _service.Surface;
        Assert.That(map.TryAttitude(21.5, 60, 0, out _), Is.False, "the cells driven are taken out");
        Assert.That(map.TryAttitude(26.5, 60, 0, out var beside), Is.True);
        Assert.That(beside.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.2), "the fixes that disagree were not mapped");
    }

    // the pass at e, the ground from 30 to 90 m north cut since the log was made: it now falls to the east there
    private void DriveChanged(double e, double sign = 1, bool simulated = false)
    {
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1)
            _service.OnCycle(Fix(e, n, rollDeg: sign * (n is >= 30 and <= 90 ? -PlaneRollDeg : PlaneRollDeg), simulated: simulated));
    }

    private List<TerrainPoint> Points()
    {
        var all = new List<TerrainPoint>();
        GroundFile.Open(_dir, 3, all.Add, (_, _) => { }, readOnly: true);
        return all;
    }

    // points of the log written before this job, on the line driven at (e, n)
    private int OldPointsAt(double e, double n) =>
        Points().Count(p => p.Source <= _oldSources && Math.Abs(p.E - e) < 1 && Math.Abs(p.N - n) < 15);

    private void Settle()
    {
        for (int i = 0; i < 90; i++) { _now += 1; _timer.Fire(); }
    }

    [Test]
    public void Ground_changed_since_the_log_is_put_right_in_the_map_and_for_the_next_job()
    {
        WriteElevation();
        Open();
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n));   // proves the roll
        DriveChanged(30);
        Settle();
        void Right(string when)
        {
            var map = _service.Surface;
            Assert.That(map.TryAttitude(30, 60, 0, out var now), Is.True, when);
            Assert.That(now.RollDeg, Is.EqualTo(-PlaneRollDeg).Within(1.0), when + ": the ground as it is, its neighbours 6 m off still rising");
            Assert.That(map.TryAttitude(6, 60, 0, out var same), Is.True, when);
            Assert.That(same.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.3), when + ": the rest as it was");
        }
        Right("this job");
        _field.ActiveField = null;
        _timer.Fire();
        Assert.That(OldPointsAt(30, 60), Is.EqualTo(0), "the old points are out of the file");
        Open();
        Right("the next job");
        int takeOuts = _service.TakeOuts;
        DriveChanged(30);
        Assert.That(_service.TakeOuts, Is.EqualTo(takeOuts), "and the map agrees with the tractor there");
    }

    [Test]
    public void The_simulator_driven_on_a_field_leaves_its_file_as_it_was()
    {
        // the simulator's ground is not the field's: driven as real ground, its slopes were proved and took the field's
        WriteElevation();
        Open();
        var before = Directory.GetFiles(_dir).ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(f)));
        Simulator(true);
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n, simulated: true));
        DriveChanged(30, simulated: true);
        Settle();
        Assert.That(_service.Surface.TryAttitude(30, 60, 0, out var simulated), Is.True);
        Assert.That(simulated.RollDeg, Is.EqualTo(-PlaneRollDeg).Within(1.0), "the simulator's own map is its own ground");
        void Unchanged(string when) =>
            Assert.That(Directory.GetFiles(_dir).ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(f))), Is.EquivalentTo(before), when);
        Unchanged("while it drives");

        // the receiver again: the field's own ground, nothing of the simulator's
        Simulator(false);
        Assert.That(_service.Surface.TryAttitude(30, 60, 0, out var real), Is.True);
        Assert.That(real.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.2), "the simulator switched off");
        _service.Stop();
        Unchanged("the backend stopped");
    }

    [Test]
    public void The_simulator_switched_on_keeps_the_ground_put_right_before_it()
    {
        WriteElevation();
        Open();
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n));
        DriveChanged(30);
        Simulator(true);
        _service.OnCycle(Fix(30, 60, simulated: true));
        _timer.Fire();
        Assert.That(OldPointsAt(30, 60), Is.EqualTo(0));
    }

    [Test]
    public void A_field_opened_with_the_simulator_on_does_not_touch_its_ground_file()
    {
        // T, 31 Dec 2026: the simulated tractor rolls on made-up hills, and the steering looked ahead on the field's real ones
        WriteElevation();
        _simulatorOn = true;
        Open();
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0), "the field's own ground is not under a simulated tractor");
        Assert.That(File.Exists(Path.Combine(_dir, GroundFile.FileName)), Is.False, "the older log is not taken in");
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n, rollDeg: -PlaneRollDeg, simulated: true));
        Settle();
        Assert.That(_service.Surface.TryAttitude(6, 60, 0, out var driven), Is.True, "what it drove is its map");
        Assert.That(driven.RollDeg, Is.EqualTo(-PlaneRollDeg).Within(0.3));
        Assert.That(_service.Surface.TryAttitude(36, 60, 0, out _), Is.False, "and nothing else");
        Assert.That(_service.TakeOuts, Is.EqualTo(0), "no ground of the field's for its roll to disagree with");
        _service.Stop();
        Assert.That(Directory.GetFiles(_dir).Select(Path.GetFileName), Is.EquivalentTo(new[] { ElevationLogService.FileName }));
    }

    [Test]
    public void The_simulator_switched_on_or_off_takes_the_other_ground_away_at_once()
    {
        WriteElevation();
        Open();
        Assert.That(_service.Surface.DataCells, Is.GreaterThan(1000));
        _simulatorOn = true;
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0), "before the next tick too");
        _timer.Fire();
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0));
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n, rollDeg: -PlaneRollDeg, simulated: true));
        Settle();
        Assert.That(_service.Surface.DataCells, Is.GreaterThan(10));
        _simulatorOn = false;
        Assert.That(_service.Surface.DataCells, Is.EqualTo(0), "no made-up ground under a real tractor");
        _timer.Fire();
        Assert.That(_service.Surface.TryAttitude(21.5, 60.5, 0, out var real), Is.True);
        Assert.That(real.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.2));
    }

    [Test]
    public void A_roll_the_wrong_way_round_never_changes_the_field_s_log()
    {
        WriteElevation();
        Open();
        var before = Points();
        for (int pass = 0; pass < 4; pass++)
        {
            for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(3 + pass * 12, n, rollDeg: -PlaneRollDeg));
            _now += 30;
        }
        Settle();
        _field.ActiveField = null;
        _timer.Fire();
        Assert.That(Points(), Is.EqualTo(before));
    }

    [Test]
    public void Ground_put_right_just_before_the_backend_stops_is_in_the_log()
    {
        WriteElevation();
        Open();
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n));
        DriveChanged(30);
        _service.Stop();
        Assert.That(OldPointsAt(30, 60), Is.EqualTo(0));
    }

    // --- the ground logged (T, 23 Dec 2026) ---

    private readonly TerraceField _terraces = new();
    private const double FirstRidgeE = 21.7;   // the first terrace's line, east of the ridge

    // a fix on any ground, an antenna 3 m up a tractor heading north, with an RTK receiver's and an IMU's noise
    private GpsCycleResult On(Func<double, double, double> height, double e, double n, Random noise, double dayUp = 0)
    {
        double east = (height(e + 0.9, n) - height(e - 0.9, n)) / 1.8, north = (height(e, n + 0.9) - height(e, n - 0.9)) / 1.8;
        var g = new GroundGradient(east, north);
        double roll = g.RollDeg(0) + Gauss(noise) * 0.15, pitch = g.PitchDeg(0) + Gauss(noise) * 0.15;
        var (dE, dN, dUp) = GroundPoint.FromAntenna(0, g.RollDeg(0), g.PitchDeg(0), 3.0);
        return new GpsCycleResult
        {
            Easting = e, Northing = n, Heading = 0, Speed = 2.5, FixQuality = 4,
            AntennaEasting = e - dE + Gauss(noise) * 0.008, AntennaNorthing = n - dN + Gauss(noise) * 0.008,
            Altitude = height(e, n) - dUp + dayUp + Gauss(noise) * 0.012,
            RollDegrees = roll, RollValid = true, PitchDegrees = pitch,
        };
    }

    private static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    private void Drive(Func<double, double, double> height, double e, Random noise, double from = 20, double to = 120, double dayUp = 0)
    {
        int k = 0;
        for (double n = from; n <= to; n += 0.25, _now += 0.1)
        {
            _service.OnCycle(On(height, e, n, noise, dayUp));
            if (++k % 10 == 0) _timer.Fire();
        }
    }

    // the next job, another day
    private void Reopen()
    {
        _field.ActiveField = null;
        _timer.Fire();
        _now += 1000;
        Open();
    }

    private static double RollAt(Func<double, double, double> height, double e, double n) =>
        new GroundGradient((height(e + 0.9, n) - height(e - 0.9, n)) / 1.8, 0).RollDeg(0);

    [Test]
    public void A_drive_is_logged_with_a_point_every_2_feet_and_the_same_line_again_adds_next_to_nothing()
    {
        var noise = new Random(3);
        Open();
        Drive(_terraces.Height, 60, noise);
        Reopen();
        var first = Points();
        Assert.That(first, Has.Count.InRange(125, 140), "0.61 m, at fixes 0.25 m apart");
        Assert.That(first.All(p => p.Source == 1), Is.True);
        for (int year = 0; year < 4; year++) { Drive(_terraces.Height, 60, noise); Reopen(); }
        Assert.That(Points(), Has.Count.LessThan(first.Count * 1.5), "four years on the same line");
    }

    [Test]
    public void Two_passes_5_feet_apart_across_a_terrace_both_stay_and_both_give_their_own_roll()
    {
        // the pass beside an old one took its rows out in 7 places of 8, and the map was up to 11 degrees wrong
        // where the bank lies between them
        double known = 76;   // the slope between two terraces
        for (double at = -6; at <= 6; at += 1.5)
        {
            TearDown();
            SetUp();
            var noise = new Random(7);
            double a = FirstRidgeE + 36.6 + at, b = a + 1.524;
            Open();
            Drive(_terraces.Height, known, noise, 0, 130);
            Drive(_terraces.Height, a, noise);
            Reopen();
            int before = Points().Count(p => Math.Abs(p.E - a) < 0.4);
            Drive(_terraces.Height, known, noise, 0, 130);   // a line driven before, as any job begins
            Drive(_terraces.Height, b, noise);
            Reopen();
            var points = Points();
            Assert.That(points.Count(p => Math.Abs(p.E - a) < 0.4 && p.Source == 1), Is.EqualTo(before), $"{at}: the old pass");
            Assert.That(points.Count(p => Math.Abs(p.E - b) < 0.4 && p.Source == 2), Is.GreaterThan(100), $"{at}: the new pass");
            foreach (double e in new[] { a, b })
                for (double n = 40; n <= 100; n += 10)
                {
                    Assert.That(_service.Surface.TryAttitude(e, n, 0, out var t), Is.True, $"{at}: {e},{n}");
                    Assert.That(t.RollDeg, Is.EqualTo(RollAt(_terraces.Height, e, n)).Within(at == 0 ? 2.5 : 1.5),
                        $"{at}: {e},{n}");   // at the ridge itself the roll turns 5 degrees a metre
                }
        }
    }

    // a hollow 8 m wide cut 0.4 m deep with a flat middle, from 50 to 90 m north, round 60 m east
    private double Cut(double e, double n)
    {
        double x = Math.Clamp((5 - Math.Abs(e - 60)) / 2, 0, 1), y = Math.Clamp(Math.Min(n - 50, 90 - n) / 3, 0, 1);
        return Plain(e, n) - 0.4 * x * x * (3 - 2 * x) * y * y * (3 - 2 * y);
    }

    private static double Plain(double e, double n) => 0.05 * e + 0.01 * n;

    [TestCase(0.0)]
    [TestCase(0.04)]
    public void A_cut_gets_its_new_height_all_the_way_across_its_flat_middle_too(double dayUp)
    {
        var noise = new Random(5);
        Open();
        for (double e = 48; e <= 72; e += 3) Drive(Plain, e, noise);
        Reopen();
        for (double e = 48; e <= 72; e += 3) Drive(Cut, e, noise, dayUp: dayUp);
        Reopen();
        var points = Points();
        // in the flat middle no slope tells the change: only the height does
        var middle = points.Where(p => Math.Abs(p.E - 60) < 2.5 && p.N is > 55 and < 85).ToList();
        Assert.That(middle, Has.Count.GreaterThan(20));
        Assert.That(middle.Count(p => p.Source == 1), Is.EqualTo(0), "none of the old ground left");
        Assert.That(points.Count(p => p.Source == 1 && Math.Abs(p.E - 60) > 8), Is.GreaterThan(530), "beside it nothing went");
        foreach (double e in new[] { 57.0, 58.5, 60, 61.5, 63 })
        {
            Assert.That(_service.Surface.TryAttitude(e, 70, 0, out var t), Is.True);
            Assert.That(t.RollDeg, Is.EqualTo(RollAt(Cut, e, 70)).Within(1.5), $"{e}");
        }
    }

    [TestCase(0.05)]
    [TestCase(-0.05)]
    public void A_day_whose_RTK_reads_a_few_centimetres_off_changes_nothing(double dayUp)
    {
        var noise = new Random(9);
        Open();
        for (double e = 48; e <= 72; e += 3) Drive(_terraces.Height, e, noise);
        Reopen();
        var before = Points();
        for (double e = 48; e <= 72; e += 3) Drive(_terraces.Height, e + 0.5, noise, dayUp: dayUp);
        Reopen();
        var kept = Points().Where(p => p.Source == 1).ToList();
        Assert.That(kept, Has.Count.EqualTo(before.Count));
    }

    [Test]
    public void One_bad_reading_changes_nothing()
    {
        var noise = new Random(11);
        Open();
        for (double e = 48; e <= 60; e += 3) Drive(Plain, e, noise);
        Reopen();
        int before = Points().Count;
        for (double e = 48; e <= 60; e += 3)
            Drive((x, n) => Plain(x, n) + (n is > 69.8 and < 70.9 ? 0.5 : 0), e, noise);
        Reopen();
        Assert.That(Points().Count(p => p.Source == 1), Is.EqualTo(before));
    }

    [Test]
    public void With_the_log_off_new_ground_is_not_written_but_ground_put_right_is()
    {
        var noise = new Random(5);
        Open();
        for (double e = 48; e <= 72; e += 3) Drive(Plain, e, noise);
        Reopen();
        _config.Display.ElevationLogEnabled = false;
        Drive(Plain, 90, noise);
        for (double e = 48; e <= 72; e += 3) Drive(Cut, e, noise);
        Reopen();
        var points = Points();
        Assert.That(points.Any(p => p.E > 80), Is.False);
        Assert.That(points.Where(p => Math.Abs(p.E - 60) < 2 && p.N is > 55 and < 85).All(p => p.Source == 2), Is.True);
        Assert.That(points.Any(p => p.Source == 2), Is.True);
    }

    [Test]
    public void What_is_driven_is_on_the_disk_within_half_a_minute()
    {
        Open();
        Drive(Plain, 60, new Random(1), 0, 100);   // 40 s, no stop and no field closed: the power goes
        Assert.That(Points().Max(p => p.N), Is.GreaterThan(100 - 2.5 * 31));
    }

    [Test]
    public void An_IMU_that_agrees_takes_nothing_out()
    {
        WriteElevation();
        Open();
        for (int i = 0; i <= 100; i++)
        {
            _now = i * 0.1;
            _service.OnCycle(Fix(21.5, 40 + i * 0.2));
        }
        Assert.That(_service.TakeOuts, Is.EqualTo(0));
        Assert.That(_service.LastCheckDiffDeg, Is.LessThan(0.5));
    }

    /// <summary>The per-fix budget (T, 7 Dec 2026): the cycle's new work allocates nothing once warm, so a fix costs
    /// no garbage on any host.</summary>
    [Test, Category("HotPath")]
    public void A_fix_allocates_nothing_once_warm()
    {
        WriteElevation();
        Open();
        var fixes = new GpsCycleResult[3000];
        for (int i = 0; i < fixes.Length; i++) fixes[i] = Fix(24, (i % 500) * 0.2);
        for (int i = 0; i < 1000; i++) { _now = i * 0.1; _service.OnCycle(fixes[i]); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1000; i < fixes.Length; i++) { _now = i * 0.1; _service.OnCycle(fixes[i]); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(bytes, Is.EqualTo(0), "bytes allocated in 2000 fixes");
    }

    /// <summary>What a fix and a build cost on this machine: run it on the host (a Pi 4B, an Uno Q) to see the budget
    /// held, 1 ms a fix on a PC (about 12 ms on the slowest host chriskinal tests on). Nothing is switched off when it
    /// is slower (T, 7 Dec 2026).</summary>
    [Test, Explicit("a timing on this machine, not a gate")]
    public void Timing()
    {
        WriteElevation();
        var load = Stopwatch.StartNew();
        Open();
        load.Stop();
        var fixes = new GpsCycleResult[10000];
        for (int i = 0; i < fixes.Length; i++) fixes[i] = Fix(21.5, (i % 500) * 0.2);
        for (int i = 0; i < 1000; i++) { _now = i * 0.1; _service.OnCycle(fixes[i]); }
        var cycle = Stopwatch.StartNew();
        for (int i = 1000; i < fixes.Length; i++) { _now = i * 0.1; _service.OnCycle(fixes[i]); }
        cycle.Stop();
        // a live build: 10 s of driving at 7 km/h on the mapped field, the field opened afresh
        _field.ActiveField = null; _timer.Fire();
        Open();
        for (int i = 0; i < 100; i++) { _now = i * 0.1; _service.OnCycle(Fix(21.5, 30 + i * 0.2)); }
        _now = 40;
        var build = Stopwatch.StartNew();
        _timer.Fire();
        build.Stop();
        TestContext.Out.WriteLine($"load {load.Elapsed.TotalMilliseconds:F0} ms ({_service.Surface.DataCells} cells), " +
            $"a fix {cycle.Elapsed.TotalMilliseconds * 1000 / 9000:F1} µs, a live build of 10 s driven {build.Elapsed.TotalMilliseconds:F0} ms");
    }
}
