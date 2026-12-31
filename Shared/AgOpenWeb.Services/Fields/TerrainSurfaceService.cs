// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.ImplementSteer;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Fields;

/// <summary>
/// The ground ahead (phase 3 of the plan for steering a passive implement; fork only): a map of the open field's
/// ground slope, built from the field's ground points (<see cref="GroundFile"/>) and from the tractor's own fixes as it
/// drives, the tractor's track of the last <see cref="TractorTrack.Length"/> metres (the roll an implement antenna with no
/// roll sensor borrows: <see cref="TryBorrowedRoll"/>), and the live check that takes out the cells where the tractor's IMU
/// disagrees with the map (<see cref="TerrainMapCheck"/>). It steers nothing: the steering for the implement reads
/// <see cref="Surface"/> and <see cref="TryBorrowedRoll"/>.
///
/// <para><b>The one that logs the ground.</b> A point every <see cref="LiveSpacingM"/> (2 feet), RTK fixed only, each the
/// ground under the tractor's antenna, taken down the tractor's own up axis through its roll and pitch
/// (<see cref="GroundPoint"/>). What becomes of it is <see cref="GroundRepair"/>'s: put in, left out as a spot already
/// known, or taken for ground that has changed, whose old points go. That is on the disk every
/// <see cref="LiveBuildEverySeconds"/>, and when the field closes or the backend stops. With <i>Elevation Log</i> off no
/// new ground is written; ground put right still is, so the next job starts with the ground as it is.</para>
///
/// <para><b>A roll set up wrong changes nothing.</b> A point whose roll and pitch disagree with the map waits until the
/// tractor's readings are proved on this job (<see cref="MapHealing"/>); meanwhile it counts for its height alone, where
/// the tractor stands about level and a wrong roll hardly moves it.</para>
///
/// <para><b>The simulator and the field's file never meet.</b> Its hills are made up, so with it on the field's file is
/// not opened: it is neither read (the steering would look ahead on ground the simulated tractor is not on) nor written.
/// The map starts empty and is made in memory from the simulator's own fixes (<see cref="GpsCycleResult.Simulated"/>).
/// Switched on or off, <see cref="Surface"/> is empty at once and the other map is begun at the next tick: no made-up
/// ground is left under a real tractor, nor real ground under a simulated one.</para>
///
/// <para><b>Thread.</b> Three threads, each with its own part. <see cref="OnCycle"/> runs on the GPS pipeline's worker
/// (inline on the host loop in the simulator's time-lapse), once per fix, allocating nothing once warm: under
/// <c>_gate</c> it adds to the tractor's track, to the ring of live points waiting <see cref="LiveDelaySeconds"/>, and
/// runs the live check against <see cref="Surface"/>. <see cref="Tick"/> runs on the host loop on its own 1 Hz timer,
/// started and stopped by the backend (<c>WebBackend.StartServices</c>, <c>StopServices</c>); debug and test builds
/// fail a call from another thread. It follows the open field (<see cref="FieldState.ActiveField"/>, the one piece of
/// the application state it is given: a service takes no <c>ApplicationState</c>), moves the live points that have
/// waited to the worker, and starts it. The worker (the thread pool, one piece of work after another: a field left is
/// finished before the next one loads) owns the points, the map's builder and the field's file (<c>Ground</c>). The map is made near the tractor only
/// (<see cref="MapRadiusM"/>), a few tiles at a time, the nearest first, each step published; work for a field closed since
/// (<c>_generation</c>) stops. <see cref="Surface"/> is one immutable snapshot replaced whole, read from any thread.
/// Nothing is switched off on a slow host (T, 7 Dec 2026): a step that takes longer than <see cref="SlowBuildSeconds"/> is
/// written in the log.</para>
/// </summary>
public sealed class TerrainSurfaceService
{
    /// <summary>A live point enters the map this long after it was driven, so the live check compares the IMU with
    /// ground mapped before, not with the pass being driven. Simulator-only value.</summary>
    public const double LiveDelaySeconds = 20.0;

    /// <summary>A ground point every 2 feet (T, 23 Dec 2026).</summary>
    public const double LiveSpacingM = 0.61;

    /// <summary>Live points go into the map and the field's file at most this often. Cells taken out by the live check are
    /// left out at the next tick.</summary>
    public const double LiveBuildEverySeconds = 10.0;

    /// <summary>A build step that takes longer is written in the log as a slow host.</summary>
    public const double SlowBuildSeconds = 2.0;

    /// <summary>The map is made this far round the tractor, and moved on once it has driven <see cref="RefocusM"/>.</summary>
    public const double MapRadiusM = 100.0, RefocusM = 40.0;

    private const int TilesAtOnce = 4;
    private const int PendingCapacity = 1024;
    private const double LevelDeg = 2.0;

    private readonly FieldState _field;
    private readonly ConfigurationStore _config;
    private readonly IUiDispatcher _host;
    private readonly ILogger<TerrainSurfaceService> _logger;
    private readonly IUiTimer _timer;
    private readonly Func<bool> _simulatorOn;
    private readonly object _gate = new();

    private readonly record struct LivePoint(TerrainPoint P, double T, bool Trusted);

    // under _gate: the cycle's part
    private TractorTrack _track = new();
    private readonly LivePoint[] _pending = new LivePoint[PendingCapacity];
    private int _pendingHead, _pendingCount;
    private double _lastKeptE = double.NaN, _lastKeptN = double.NaN;
    private double _lastE = double.NaN, _lastN = double.NaN;   // the tractor now
    private readonly TerrainMapCheck _check = new();
    private readonly HashSet<long> _takeOut = new();
    private readonly MapHealing _healing = new();
    private readonly List<TerrainPoint> _waited = new();
    private bool _takeOutChanged;
    private int _takeOutsLogged;
    private bool _fieldOpen;
    private List<LivePoint> _ready = new();

    // host loop
    private object? _followed;
    private int _generation;
    private Ground? _ground;
    private int _building; // 1 while the worker runs
    private double _lastLiveBuild = double.NegativeInfinity;
    private Task _worker = Task.CompletedTask;   // one piece of work after another
    private double _focusE = double.NaN, _focusN = double.NaN;

    /// <summary>One field's ground: the worker's.</summary>
    private sealed class Ground(string dir, int generation)
    {
        public readonly string Dir = dir;
        public readonly int Generation = generation;
        public readonly TerrainSurfaceBuilder Builder = new();
        public GroundRepair? Repair;    // null until loaded
        public GroundFile? File;        // null: not read (the simulator's, or one that does not read), so nothing is written to it
        public ushort Session = 1;
        public int ChangesLogged;
        public double FocusE = double.NaN, FocusN;
    }

    private volatile TerrainSurface _surface = TerrainSurface.Empty;
    // whose ground the map is: the simulator's or the field's. Written by the host loop as a map is begun
    private volatile bool _mapSimulated;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <param name="simulatorOn">Whether the simulator is the GPS source now; asked from any thread.</param>
    public TerrainSurfaceService(FieldState field, Func<bool> simulatorOn, ConfigurationStore config, IUiDispatcher host,
        IUiTimerFactory timers, ILogger<TerrainSurfaceService> logger)
    {
        _field = field;
        _simulatorOn = simulatorOn;
        _config = config;
        _host = host;
        _logger = logger;
        _timer = timers.Create();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>The open field's ground map: empty with no field, and from the simulator being switched on or off until its
    /// own map is begun. One snapshot, replaced whole; read from any thread.</summary>
    public TerrainSurface Surface => _simulatorOn() == _mapSimulated ? _surface : TerrainSurface.Empty;

    /// <summary>Seconds on the service's clock; tests set their own.</summary>
    internal Func<double>? Now { get; set; }

    /// <summary>The worker runs on the thread pool; tests run it inline.</summary>
    internal bool BuildInline { get; set; }

    /// <summary>The number of live-check spells that took cells out, since the field opened.</summary>
    public int TakeOuts { get { lock (_gate) return _check.TakeOuts; } }

    /// <summary>The live check's last difference between the IMU and the map, degrees (NaN: not checked).</summary>
    public double LastCheckDiffDeg { get { lock (_gate) return _check.LastDiffDeg; } }

    /// <summary>Start the 1 Hz tick. Called once, on the host loop, by the backend.</summary>
    public void Start() => _timer.Start();

    /// <summary>Stop the tick, when the backend stops: what was driven is in the field's file when this returns.</summary>
    public void Stop()
    {
        _timer.Stop();
        Interlocked.Increment(ref _generation);
        Leave(wait: true);
        _ground = null;
        lock (_gate) _fieldOpen = false;
    }

    /// <summary>The field is left: every point still waiting its time goes into its file.</summary>
    private void Leave(bool wait)
    {
        if (_ground is not { } ground) return;
        List<LivePoint> last;
        bool real;
        lock (_gate)
        {
            TakePending(double.PositiveInfinity);
            last = _ready;
            _ready = new List<LivePoint>();
            real = !_mapSimulated;
        }
        bool log = _config.Display.ElevationLogEnabled;
        void Finish()
        {
            if (!real || ground.Repair is not { } repair) return;
            foreach (var l in last) repair.Look(l.P, l.Trusted);
            repair.Finish();
            Save(ground, log);
        }
        Run(Finish);
        if (wait) _worker.Wait();
    }

    private double Seconds() => Now != null ? Now() : _clock.Elapsed.TotalSeconds;

    /// <summary>
    /// One fix from the GPS cycle (its worker thread). RTK fixed only: the ground under the antenna into the ring of
    /// live points, the pivot into the tractor's track, and the live check of the IMU against the map.
    /// </summary>
    public void OnCycle(GpsCycleResult r)
    {
        if (r.FixQuality != 4) return;
        double headingRad = r.Heading * Math.PI / 180.0;
        double roll = r.RollValid ? r.RollDegrees : double.NaN;
        double pitch = r.PitchDegrees;
        double t = Seconds();
        lock (_gate)
        {
            if (!_fieldOpen || r.Simulated != _mapSimulated) return;   // another source's ground: its map is begun at the next tick
            var (dE, dN, dUp) = GroundPoint.FromAntenna(headingRad, roll, pitch, _config.Vehicle.AntennaHeight);
            double ae = r.AntennaEasting - r.DriftEasting, an = r.AntennaNorthing - r.DriftNorthing;
            double up = r.Altitude + dUp;
            if (double.IsFinite(ae) && double.IsFinite(an) && double.IsFinite(up) && double.IsFinite(headingRad))
            {
                double ge = ae + dE, gn = an + dN;
                var outcome = _check.Look(_surface, t, ge, gn, headingRad, roll, pitch, r.Speed, _takeOut);
                if (outcome == TerrainCheckOutcome.TakeOut)
                {
                    _takeOutChanged = true;
                    if (_check.TakeOuts != _takeOutsLogged)
                    {
                        _takeOutsLogged = _check.TakeOuts;
                        _logger.LogInformation(
                            "[Terrain] The IMU disagrees with the ground map by {Diff:F1} deg for {Seconds:F1} s at {E:F1},{N:F1}: cells taken out",
                            _check.LastDiffDeg, _check.SpellSeconds, ge, gn);
                    }
                }
                _lastE = ge; _lastN = gn;
                double de = ge - _lastKeptE, dn = gn - _lastKeptN;
                if (!(de * de + dn * dn < LiveSpacingM * LiveSpacingM))
                {
                    _lastKeptE = ge; _lastKeptN = gn;
                    var point = GroundFile.Rounded(new TerrainPoint(ge, gn, up, headingRad, roll, pitch, 0));
                    // an IMU set up wrong (its roll inverted, a careless operator) would spoil the ground mapped before
                    // it: a reading that disagrees with the map is taken as it is only once the IMU is proved right
                    bool agrees = outcome is TerrainCheckOutcome.Agrees or TerrainCheckOutcome.NotChecked;
                    if (!_healing.Proved && Math.Abs(r.Speed) >= TerrainMapCheck.MinSpeed)
                    {
                        _healing.Look(t, point, outcome, _check.ProofRollDeg);
                        if (_healing.Proved && _healing.Take(double.PositiveInfinity, _waited))
                        {
                            foreach (var w in _waited) _ready.Add(new LivePoint(w, t, true));
                            _waited.Clear();
                        }
                    }
                    bool trusted = agrees || _healing.Proved;
                    if (trusted || (Math.Abs(roll) <= LevelDeg && Math.Abs(pitch) <= LevelDeg))
                    {
                        if (_pendingCount == PendingCapacity) TakePending(_pending[(_pendingHead + 1) % PendingCapacity].T);
                        _pendingHead = (_pendingHead + 1) % PendingCapacity;
                        _pending[_pendingHead] = new LivePoint(point, t, trusted);
                        _pendingCount++;
                    }
                }
            }
            _track.Add(r.Easting, r.Northing, up, headingRad, roll, pitch);
        }
    }

    /// <summary>The roll and pitch an implement antenna at (<paramref name="e"/>, <paramref name="n"/>, the cycle's
    /// plane, the Offset Fix added) heading <paramref name="implementHeadingRad"/> borrows from the tractor's track.
    /// Any thread.</summary>
    public bool TryBorrowedRoll(double e, double n, double implementHeadingRad, out BorrowedRollReading reading)
    {
        lock (_gate) return BorrowedRoll.TryAt(_track, e, n, implementHeadingRad, out reading);
    }

    // the live points that have waited until then, oldest first, to the worker's list (under _gate)
    private void TakePending(double upTo)
    {
        int start = (_pendingHead - _pendingCount + 1 + PendingCapacity) % PendingCapacity;
        int moved = 0;
        while (moved < _pendingCount && _pending[(start + moved) % PendingCapacity] is var l && l.T <= upTo)
        {
            _ready.Add(l);
            moved++;
        }
        _pendingCount -= moved;
    }

    /// <summary>
    /// 1 Hz on the host loop: another field opened (or closed) puts the last one's ground on the disk and loads the new
    /// field's; the live points that have waited go to the worker, and it starts when there is something to do and none
    /// runs.
    /// </summary>
    public void Tick()
    {
        OwnerThread.Assert(_host, "The ground map's field");
        var active = _field.ActiveField;
        bool simulator = _simulatorOn();
        if (simulator != _mapSimulated || !ReferenceEquals(active, _followed)) { Follow(active, simulator); return; }
        if (_ground is not { } ground || Volatile.Read(ref _building) != 0) return;

        double t = Seconds(), e, n;
        List<LivePoint>? batch = null;
        HashSet<long>? notUsed = null;
        bool simulated = _mapSimulated;
        lock (_gate)
        {
            TakePending(t - LiveDelaySeconds);
            if (_ready.Count > 0 && t - _lastLiveBuild >= LiveBuildEverySeconds)
            {
                batch = _ready;
                _ready = new List<LivePoint>();
                _lastLiveBuild = t;
            }
            if (_takeOutChanged) notUsed = new HashSet<long>(_takeOut);
            _takeOutChanged = false;
            (e, n) = (_lastE, _lastN);
        }
        bool moved = Moved(e, n, _focusE, _focusN);
        if (moved) (_focusE, _focusN) = (e, n);
        if (batch == null && !moved)
        {
            if (notUsed != null) _surface = _surface.WithNotUsed(notUsed);   // the same tiles with these cells left out
            return;
        }
        bool log = _config.Display.ElevationLogEnabled;
        Volatile.Write(ref _building, 1);
        Run(() => Work(ground, batch, simulated, log));
    }

    private static bool Moved(double e, double n, double fromE, double fromN) =>
        double.IsFinite(e) && !((e - fromE) * (e - fromE) + (n - fromN) * (n - fromN) < RefocusM * RefocusM);

    private void Follow(Field? active, bool simulator)
    {
        Leave(wait: false);   // the field left keeps what was driven in it
        _followed = active;
        int gen = Interlocked.Increment(ref _generation);
        lock (_gate)
        {
            _fieldOpen = active != null;
            _surface = TerrainSurface.Empty;
            _mapSimulated = simulator;
            _track = new TractorTrack();
            _pendingCount = 0;
            _lastKeptE = _lastKeptN = _lastE = _lastN = double.NaN;
            _check.Reset();
            _healing.Reset();
            _takeOut.Clear();
            _takeOutChanged = false;
            _takeOutsLogged = _check.TakeOuts;
            _ready = new List<LivePoint>();
        }
        _lastLiveBuild = double.NegativeInfinity;
        _focusE = _focusN = double.NaN;
        _ground = null;
        if (active == null) return;
        var ground = _ground = new Ground(active.DirectoryPath, gen);
        double antennaHeight = _config.Vehicle.AntennaHeight;
        Volatile.Write(ref _building, 1);
        Run(() => Load(ground, antennaHeight, simulator));
    }

    private void Run(Action work)
    {
        if (BuildInline) { work(); return; }
        _worker = _worker.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private bool IsOpen(Ground ground) => ground.Generation == Volatile.Read(ref _generation);

    private void Load(Ground ground, double antennaHeight, bool simulator)
    {
        if (simulator)
        {   // the field's file is not opened: with none, nothing is written either
            ground.Repair = new GroundRepair(ground.Builder, ground.Session);
            BuildOn(ground);
            return;
        }
        var watch = Stopwatch.StartNew();
        try
        {
            if (string.IsNullOrEmpty(ground.Dir)) throw new DirectoryNotFoundException("The field has no folder");
            var file = GroundFile.Open(ground.Dir, antennaHeight, p => ground.Builder.Add(p), ground.Builder.SetShift);
            ground.File = file;
            ground.Session = (ushort)Math.Min(file.LastSource + 1, ushort.MaxValue);
            _logger.LogInformation("[Terrain] The field's ground: {Points} points of {Sessions} sessions, read in {Ms} ms",
                file.Count, file.LastSource, watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Terrain] The field's ground could not be read: only what is driven now is mapped, and nothing is written");
        }
        finally
        {
            ground.Repair = new GroundRepair(ground.Builder, ground.Session);
        }
        BuildOn(ground);
    }

    /// <summary>One run of the worker: the points driven looked at, what came of them on the disk, and the map made where
    /// it changed and round the tractor.</summary>
    private void Work(Ground ground, List<LivePoint>? batch, bool simulated, bool log)
    {
        try
        {
            if (batch != null && ground.Repair is { } repair)
            {
                foreach (var l in batch) repair.Look(l.P, l.Trusted);
                if (repair.Repaired.Count > 0)
                    lock (_gate)
                    {   // the ground as it is now: used again
                        foreach (var p in repair.Repaired) TerrainMapCheck.Unmark(p.E, p.N, _takeOut);
                        foreach (var p in repair.Removed) TerrainMapCheck.Unmark(p.E, p.N, _takeOut);
                    }
                if (repair.Changes != ground.ChangesLogged)
                {
                    ground.ChangesLogged = repair.Changes;
                    _logger.LogInformation("[Terrain] The ground has changed since it was mapped, near {E:F1},{N:F1}: {Gone} old points taken out",
                        repair.Repaired[^1].E, repair.Repaired[^1].N, repair.Removed.Count);
                }
                if (simulated) Forget(repair); else Save(ground, log);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Terrain] The ground driven could not be put in the map");
        }
        BuildOn(ground);
    }

    // a few tiles at a time, the nearest first, each step published (the worker)
    private void BuildOn(Ground ground)
    {
        try
        {
            do
            {
                if (!IsOpen(ground)) return;
                var watch = Stopwatch.StartNew();
                HashSet<long> notUsed;
                double e, n;
                lock (_gate)
                {
                    notUsed = new HashSet<long>(_takeOut);
                    (e, n) = (_lastE, _lastN);
                }
                if (!IsOpen(ground)) return;
                if (Moved(e, n, ground.FocusE, ground.FocusN))
                {
                    (ground.FocusE, ground.FocusN) = (e, n);
                    ground.Builder.Focus(e, n, MapRadiusM);
                }
                var surface = ground.Builder.Build(notUsed, TilesAtOnce);
                lock (_gate)
                {
                    if (!IsOpen(ground)) return;
                    _surface = surface;
                }
                if (watch.Elapsed.TotalSeconds > SlowBuildSeconds)
                    _logger.LogWarning(
                        "[Terrain] A step of the ground map took {Seconds:F1} s: this host is slow for the ground map (it still runs)",
                        watch.Elapsed.TotalSeconds);
            }
            while (ground.Builder.HasWork);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Terrain] A ground map build failed: the last map is kept");
        }
        finally
        {
            if (IsOpen(ground)) Volatile.Write(ref _building, 0);
        }
    }

    /// <summary>What <see cref="GroundRepair"/> made of the points driven, into the field's file (the worker). A disk that refuses is said in the log, and the same is tried again with the next points.</summary>
    private void Save(Ground ground, bool log)
    {
        if (ground.Repair is not { } repair) return;
        if (ground.File is not { } file) { Forget(repair); return; }
        try
        {
            var points = log ? repair.Added : repair.Repaired;
            bool shift = repair.ShiftChanged && points.Count > 0;
            file.Append(points, repair.Removed, shift ? (ground.Session, repair.Shift!.Value) : null);
            bool waits = repair.ShiftChanged && !shift;
            Forget(repair);
            repair.ShiftChanged = waits;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "[Terrain] The ground driven could not be written to the field: tried again");
        }
    }

    private static void Forget(GroundRepair repair)
    {
        repair.Added.Clear();
        repair.Repaired.Clear();
        repair.Removed.Clear();
        repair.ShiftChanged = false;
    }
}
