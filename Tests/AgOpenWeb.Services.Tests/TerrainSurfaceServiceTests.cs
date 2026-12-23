// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.ImplementSteer;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Fields;
using AgOpenWeb.Services.Threading;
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
        _service = new TerrainSurfaceService(_field, _config, new InlineUiDispatcher(), new OneTimer(_timer),
            NullLogger<TerrainSurfaceService>.Instance) { BuildInline = true };
        _service.Now = () => _now;
        _now = 0;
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
    }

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
            Assert.That(now.RollDeg, Is.EqualTo(-PlaneRollDeg).Within(0.4), when + ": the ground as it is");
            Assert.That(map.TryAttitude(6, 60, 0, out var same), Is.True, when);
            Assert.That(same.RollDeg, Is.EqualTo(PlaneRollDeg).Within(0.3), when + ": the rest as it was");
        }
        Right("this job");
        Assert.That(File.ReadAllLines(Path.Combine(_dir, ElevationLogService.ReplacedFileName)), Has.Length.GreaterThan(20),
            "the old rows are kept aside");
        _field.ActiveField = null;
        _timer.Fire();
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
        var before = Directory.GetFiles(_dir).ToDictionary(f => f, File.ReadAllText);
        Open();
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n, simulated: true));
        DriveChanged(30, simulated: true);
        Settle();
        Assert.That(_service.Surface.TryAttitude(30, 60, 0, out var simulated), Is.True);
        Assert.That(simulated.RollDeg, Is.EqualTo(-PlaneRollDeg).Within(0.4), "the simulator's own map is its own ground");
        void Unchanged(string when) =>
            Assert.That(Directory.GetFiles(_dir).ToDictionary(f => f, File.ReadAllText), Is.EquivalentTo(before), when);
        Unchanged("while it drives");

        // the receiver again: the field's own ground, nothing of the simulator's
        _service.OnCycle(Fix(30, 60));
        _timer.Fire();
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
        _service.OnCycle(Fix(30, 60, simulated: true));
        _timer.Fire();
        Assert.That(File.Exists(Path.Combine(_dir, ElevationLogService.ReplacedFileName)), Is.True);
    }

    [Test]
    public void A_roll_the_wrong_way_round_never_changes_the_field_s_log()
    {
        WriteElevation();
        string before = File.ReadAllText(Path.Combine(_dir, ElevationLogService.FileName));
        Open();
        for (int pass = 0; pass < 4; pass++)
        {
            for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(3 + pass * 12, n, rollDeg: -PlaneRollDeg));
            _now += 30;
        }
        Settle();
        _field.ActiveField = null;
        _timer.Fire();
        Assert.That(File.ReadAllText(Path.Combine(_dir, ElevationLogService.FileName)), Is.EqualTo(before));
        Assert.That(File.Exists(Path.Combine(_dir, ElevationLogService.ReplacedFileName)), Is.False);
    }

    [Test]
    public void Ground_put_right_just_before_the_backend_stops_is_in_the_log()
    {
        WriteElevation();
        Open();
        for (double n = 0; n <= 116; n += 0.2, _now += 0.1) _service.OnCycle(Fix(6, n));
        DriveChanged(30);
        _service.Stop();
        Assert.That(File.Exists(Path.Combine(_dir, ElevationLogService.ReplacedFileName)), Is.True);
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
        for (int i = 0; i < fixes.Length; i++) fixes[i] = Fix(21.5, (i % 500) * 0.2);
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
