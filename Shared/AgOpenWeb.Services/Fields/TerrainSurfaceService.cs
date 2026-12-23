// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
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
/// ground slope, built from its <c>elevation.csv</c> and from the tractor's own fixes as it drives, the tractor's
/// track of the last <see cref="TractorTrack.Length"/> metres (the roll an implement antenna with no roll sensor
/// borrows: <see cref="TryBorrowedRoll"/>), and the live check that takes out the cells where the tractor's IMU
/// disagrees with the map (<see cref="TerrainMapCheck"/>). It steers nothing and changes nothing the app does: later
/// phases read <see cref="Surface"/> and <see cref="TryBorrowedRoll"/>.
///
/// <para><b>A map gone wrong is put right.</b> Where the live check took the map out and the tractor's own readings are
/// proved on this job (<see cref="MapHealing"/>), today's ground takes the old ground's place: in the map, and in the
/// field's <c>elevation.csv</c> (<see cref="ElevationLogService.ReplaceGround"/>, on the worker, at most every
/// <see cref="SaveHealedEverySeconds"/>, and when the field closes or the backend stops), whether elevation recording is
/// on or not, so the next job starts with the ground as it is.</para>
///
/// <para><b>The simulator's ground stays out of the file.</b> The simulator's own fixes
/// (<see cref="GpsCycleResult.Simulated"/>) make their map in memory only: nothing driven in it is written to a field or
/// puts its ground right, and when the simulator is switched on or off the field's map is loaded again from its file, so
/// no made-up ground is left under a real tractor.</para>
///
/// <para><b>Thread.</b> Three threads, each with its own part. <see cref="OnCycle"/> runs on the GPS pipeline's worker
/// (inline on the host loop in the simulator's time-lapse), once per fix, allocating nothing once warm: under
/// <c>_gate</c> it adds to the tractor's track, to the ring of live points waiting <see cref="LiveDelaySeconds"/>, and
/// runs the live check against <see cref="Surface"/>. <see cref="Tick"/> runs on the host loop on its own 1 Hz timer,
/// started and stopped by the backend (<c>WebBackend.StartServices</c>, <c>StopServices</c>); debug and test builds
/// fail a call from another thread. It follows the open field (<see cref="FieldState.ActiveField"/>, the one piece of
/// the application state it is given: a service takes no <c>ApplicationState</c>), moves the live points that have
/// waited into the next build, and starts a build. Builds (and a field's load) run one at a time on the thread pool
/// below the cycle's priority of work: the builder is the build's alone, and a build started for a field closed since
/// (<c>_generation</c>) is dropped. <see cref="Surface"/> is one immutable snapshot replaced whole, read from any
/// thread. Nothing is switched off on a slow host (T, 7 Dec 2026): a build that takes longer than
/// <see cref="SlowBuildSeconds"/> is written in the log.</para>
/// </summary>
public sealed class TerrainSurfaceService
{
    /// <summary>A live point enters the map this long after it was driven, so the live check compares the IMU with
    /// ground mapped before, not with the pass being driven. Simulator-only value.</summary>
    public const double LiveDelaySeconds = 20.0;

    /// <summary>Live points closer than this to the last one kept are not kept (the map's cells are 1 m).</summary>
    public const double LiveSpacingM = 0.25;

    /// <summary>Live points go into the map in a build at most this often: a build costs by the tiles it touches, not
    /// the points, so ten seconds of driving cost about what one second does. Cells taken out by the live check are
    /// left out at the next tick.</summary>
    public const double LiveBuildEverySeconds = 10.0;

    /// <summary>A build that takes longer is written in the log as a slow host.</summary>
    public const double SlowBuildSeconds = 2.0;

    /// <summary>The source byte live points carry: the newest, whose height a cell reports.</summary>
    public const byte LiveSource = 255;

    /// <summary>A row of elevation.csv further than this from the one before starts another run: a session, or logging
    /// paused. Each run is a source of its own, so a day's height offset is not read as a slope.</summary>
    public const double RunBreakM = 20.0;

    /// <summary>Ground put right goes into the field's file at most this often.</summary>
    public const double SaveHealedEverySeconds = 60.0;

    private const int PendingCapacity = 4096;

    private readonly FieldState _field;
    private readonly ConfigurationStore _config;
    private readonly IUiDispatcher _host;
    private readonly ILogger<TerrainSurfaceService> _logger;
    private readonly IUiTimer _timer;
    private readonly object _gate = new();

    // under _gate: the cycle's part
    private TractorTrack _track = new();
    private readonly TerrainPoint[] _pending = new TerrainPoint[PendingCapacity];
    private readonly double[] _pendingTime = new double[PendingCapacity];
    private int _pendingHead, _pendingCount;
    private double _lastKeptE = double.NaN, _lastKeptN = double.NaN;
    private readonly TerrainMapCheck _check = new();
    private readonly HashSet<long> _takeOut = new();
    private readonly MapHealing _healing = new();
    private LocalPlane? _plane;
    private bool _takeOutChanged;
    private int _takeOutsLogged;
    private bool _fieldOpen;
    private bool? _simulated;        // whose ground this map is being driven on; null until the first fix
    private bool _sourceChanged;     // the simulator switched on or off: the map is loaded again at the next tick
    private List<TerrainPoint> _ready = new();

    // host loop
    private object? _followed;
    private int _generation;
    private TerrainSurfaceBuilder? _builder;
    private int _building; // 1 while a build or a load runs
    private double _lastLiveBuild = double.NegativeInfinity;
    private Healed? _healed;

    /// <summary>The ground put right in the open field and not in its file yet. The host loop fills it; the save takes the
    /// points whole.</summary>
    private sealed class Healed(string dir)
    {
        public readonly string Dir = dir;
        public readonly object Gate = new();   // one save at a time, and the lines left from before today
        public int OldLines;
        public List<ElevationLogService.GroundSample> Points = new();
        public double LastSave = double.NegativeInfinity;
    }

    private volatile TerrainSurface _surface = TerrainSurface.Empty;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public TerrainSurfaceService(FieldState field, ConfigurationStore config, IUiDispatcher host,
        IUiTimerFactory timers, ILogger<TerrainSurfaceService> logger)
    {
        _field = field;
        _config = config;
        _host = host;
        _logger = logger;
        _timer = timers.Create();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>The open field's ground map: empty with no field. One snapshot, replaced whole; read from any thread.</summary>
    public TerrainSurface Surface => _surface;

    /// <summary>Seconds on the service's clock; tests set their own.</summary>
    internal Func<double>? Now { get; set; }

    /// <summary>Builds run on the thread pool; tests run them inline.</summary>
    internal bool BuildInline { get; set; }

    /// <summary>The number of live-check spells that took cells out, since the field opened.</summary>
    public int TakeOuts { get { lock (_gate) return _check.TakeOuts; } }

    /// <summary>The live check's last difference between the IMU and the map, degrees (NaN: not checked).</summary>
    public double LastCheckDiffDeg { get { lock (_gate) return _check.LastDiffDeg; } }

    /// <summary>Start the 1 Hz tick. Called once, on the host loop, by the backend.</summary>
    public void Start() => _timer.Start();

    /// <summary>Stop the tick, when the backend stops. A build running ends on its own and is dropped.</summary>
    public void Stop()
    {
        _timer.Stop();
        Interlocked.Increment(ref _generation);
        KeepWhatWaits();
        SaveHealed(_healed, wait: true);
    }

    /// <summary>The field is left: the changed ground still waiting its time, if the readings were proved, goes into its
    /// file too.</summary>
    private void KeepWhatWaits()
    {
        var changed = new List<TerrainPoint>();
        LocalPlane? plane;
        lock (_gate)
        {
            if (_simulated != false) return;
            _healing.Take(double.PositiveInfinity, changed);
            plane = _plane;
        }
        Keep(changed, plane);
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
            if (!_fieldOpen || _sourceChanged) return;
            if (_simulated != r.Simulated)
            {
                if (_simulated != null) { _sourceChanged = true; return; }
                _simulated = r.Simulated;
            }
            _plane = r.Plane ?? _plane;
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
                // a fix whose IMU disagrees with the map is not put in it as it comes: an IMU set up wrong (its roll
                // inverted, a careless operator) or a bump would spoil the ground mapped before it. A stretch of them
                // waits in _healing until the IMU is proved right, and then takes the old ground's place
                double de = ge - _lastKeptE, dn = gn - _lastKeptN;
                bool keep = outcome is TerrainCheckOutcome.Agrees or TerrainCheckOutcome.NotChecked;
                if (!(de * de + dn * dn < LiveSpacingM * LiveSpacingM))
                {
                    _lastKeptE = ge; _lastKeptN = gn;
                    var point = new TerrainPoint(ge, gn, up, headingRad, roll, pitch, LiveSource);
                    if (Math.Abs(r.Speed) >= TerrainMapCheck.MinSpeed) _healing.Look(t, point, outcome, _check.LastMapRollDeg);
                    if (!keep) goto track;
                    _pendingHead = (_pendingHead + 1) % PendingCapacity;
                    _pending[_pendingHead] = point;
                    _pendingTime[_pendingHead] = t;
                    if (_pendingCount < PendingCapacity) _pendingCount++;
                }
            }
        track:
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

    /// <summary>
    /// 1 Hz on the host loop: another field opened (or closed) drops the map and loads the new field's
    /// elevation.csv; the live points that have waited go into the next build, and a build starts when there is
    /// something to build and none runs.
    /// </summary>
    public void Tick()
    {
        OwnerThread.Assert(_host, "The ground map's field");
        var active = _field.ActiveField;
        bool sourceChanged;
        lock (_gate) sourceChanged = _sourceChanged;
        if (sourceChanged || !ReferenceEquals(active, _followed))
        {
            _followed = active;
            KeepWhatWaits();
            SaveHealed(_healed, wait: false);   // the field left keeps what was put right in it
            _healed = active == null ? null : new Healed(active.DirectoryPath);
            int gen = Interlocked.Increment(ref _generation);
            lock (_gate)
            {
                _fieldOpen = active != null;
                _simulated = null;
                _sourceChanged = false;
                _track = new TractorTrack();
                _pendingCount = 0;
                _lastKeptE = _lastKeptN = double.NaN;
                _check.Reset();
                _healing.Reset();
                _plane = null;
                _takeOut.Clear();
                _takeOutChanged = false;
                _takeOutsLogged = _check.TakeOuts;
                _ready = new List<TerrainPoint>();
            }
            _lastLiveBuild = double.NegativeInfinity;
            _surface = TerrainSurface.Empty;
            _builder = active == null ? null : new TerrainSurfaceBuilder();
            if (active != null)
            {
                string dir = active.DirectoryPath;
                double antennaHeight = _config.Vehicle.AntennaHeight;
                var builder = _builder!;
                var healed = _healed!;
                Volatile.Write(ref _building, 1);
                Run(() => Load(builder, dir, antennaHeight, gen, healed));
            }
            return;
        }
        if (_builder == null) return;
        List<TerrainPoint>? batch = null, changed = null;
        LocalPlane? plane = null;
        bool simulated = false;
        HashSet<long>? notUsed = null;
        double t = Seconds();
        lock (_gate)
        {
            // the live points that have waited their time, oldest first
            int start = (_pendingHead - _pendingCount + 1 + PendingCapacity) % PendingCapacity;
            int moved = 0;
            while (moved < _pendingCount)
            {
                int k = (start + moved) % PendingCapacity;
                if (t - _pendingTime[k] < LiveDelaySeconds) break;
                _ready.Add(_pending[k]);
                moved++;
            }
            _pendingCount -= moved;
            bool liveDue = _ready.Count > 0 && t - _lastLiveBuild >= LiveBuildEverySeconds;
            bool building = Volatile.Read(ref _building) != 0;
            if (!building && _healing.Proved && _healing.Waiting > 0 && t - _lastLiveBuild >= LiveBuildEverySeconds)
            {
                changed = new List<TerrainPoint>();
                if (_healing.Take(t - LiveDelaySeconds, changed))
                {   // the ground as it is now: used again once it is in the map
                    foreach (var p in changed) TerrainMapCheck.Unmark(p.E, p.N, _takeOut);
                    _takeOutChanged = true;
                    liveDue = true;
                    plane = _plane;
                    simulated = _simulated != false;
                }
                else changed = null;
            }
            if (!building && (liveDue || _takeOutChanged))
            {
                if (liveDue)
                {
                    batch = _ready;
                    _ready = new List<TerrainPoint>();
                    _lastLiveBuild = t;
                }
                else batch = new List<TerrainPoint>(0);
                if (_takeOutChanged) notUsed = new HashSet<long>(_takeOut);
                _takeOutChanged = false;
            }
        }
        if (_healed is { } h && h.Points.Count > 0 && t - h.LastSave >= SaveHealedEverySeconds)
        {
            h.LastSave = t;
            SaveHealed(h, wait: false);
        }
        if (batch == null) return;
        if (changed != null && !simulated) Keep(changed, plane);
        if (batch.Count == 0 && notUsed != null && changed == null)
        {   // only cells taken out: the same tiles with them left out
            _surface = _surface.WithNotUsed(notUsed);
            return;
        }
        var b = _builder;
        int g = Volatile.Read(ref _generation);
        IReadOnlySet<long> notUsedNow = notUsed ?? CopyTakeOut();
        Volatile.Write(ref _building, 1);
        Run(() => BuildLive(b, batch, changed, notUsedNow, g));
    }

    private HashSet<long> CopyTakeOut()
    {
        lock (_gate) return new HashSet<long>(_takeOut);
    }

    private void Run(Action work)
    {
        if (BuildInline) { work(); return; }
        Task.Run(work);
    }

    private void Load(TerrainSurfaceBuilder builder, string dir, double antennaHeight, int gen, Healed healed)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            if (string.IsNullOrEmpty(dir)) return;
            lock (healed.Gate) healed.OldLines = ElevationLogService.CountLines(dir);
            var rows = ElevationLogService.Read(dir, antennaHeight);
            if (!AddRows(builder, rows, () => gen == Volatile.Read(ref _generation), out int used, out int runs)) return;
            int run = runs - 1;
            var surface = builder.Build();
            if (gen != Volatile.Read(ref _generation)) return;
            _surface = surface;
            _logger.LogInformation(
                "[Terrain] Ground map of the field: {Used} of {Rows} elevation rows (RTK fixed), {Runs} runs, {Cells} cells mapped, in {Ms} ms",
                used, rows.Count, run + 1, surface.DataCells, watch.ElapsedMilliseconds);
            WarnIfSlow(watch);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Terrain] The field's elevation log could not be read: no ground map");
        }
        finally
        {
            if (gen == Volatile.Read(ref _generation)) Volatile.Write(ref _building, 0);
        }
    }

    /// <summary>The elevation log's rows into <paramref name="builder"/> as the field's map takes them: RTK fixed rows
    /// only, a run of rows (a source of its own) broken where a row is further than <see cref="RunBreakM"/> from the one
    /// before, the heading in radians, a pitch only from a row that has one. False when <paramref name="goOn"/> said to
    /// stop. Shared with the slide simulator's gate of AgOpenGPS's elevation files (phase 8).</summary>
    public static bool AddRows(TerrainSurfaceBuilder builder, IReadOnlyList<ElevationLogService.GroundSample> rows,
        Func<bool>? goOn, out int used, out int runs)
    {
        used = 0;
        int run = 0;
        double lastE = double.NaN, lastN = double.NaN;
        foreach (var s in rows)
        {
            if (goOn is not null && !goOn()) { runs = run + 1; return false; }
            double de = s.Easting - lastE, dn = s.Northing - lastN;
            if (double.IsFinite(lastE) && de * de + dn * dn > RunBreakM * RunBreakM) run++;
            lastE = s.Easting; lastN = s.Northing;
            if (s.FixQuality != 4) continue;
            builder.Add(new TerrainPoint(s.Easting, s.Northing, s.Elevation, s.Heading * Math.PI / 180.0,
                s.Roll, s.Older ? double.NaN : s.Pitch, (byte)Math.Min(run + 1, LiveSource - 1)));
            used++;
        }
        runs = run + 1;
        return true;
    }

    private void BuildLive(TerrainSurfaceBuilder builder, List<TerrainPoint> batch, List<TerrainPoint>? changed,
        IReadOnlySet<long> notUsed, int gen)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            if (changed != null)
            {
                int gone = builder.Replace(changed);
                _logger.LogInformation(
                    "[Terrain] The ground has changed since it was mapped, near {E:F1},{N:F1}: {Gone} old points replaced by {New} of today's",
                    changed[0].E, changed[0].N, gone, changed.Count);
            }
            foreach (var p in batch) builder.Add(p);
            var surface = builder.Build(notUsed);
            if (gen != Volatile.Read(ref _generation)) return;
            _surface = surface;
            WarnIfSlow(watch);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Terrain] A ground map build failed: the last map is kept");
        }
        finally
        {
            if (gen == Volatile.Read(ref _generation)) Volatile.Write(ref _building, 0);
        }
    }

    /// <summary>The ground put right, kept for the field's file (host loop).</summary>
    private void Keep(List<TerrainPoint> changed, LocalPlane? plane)
    {
        if (_healed is not { } h) return;
        foreach (var p in changed)
        {
            var at = plane?.ConvertGeoCoordToWgs84(new GeoCoord(p.N, p.E));
            h.Points.Add(new ElevationLogService.GroundSample(at?.Latitude ?? 0, at?.Longitude ?? 0, p.Up, 4, p.E, p.N,
                (p.HeadingRad * 180 / Math.PI + 360) % 360, p.RollDeg, p.PitchDeg, false));
        }
    }

    /// <summary>The ground put right into its field's file, on the worker (<paramref name="wait"/>: before this returns, as
    /// the backend stops). A file that can't be written is said in the log: the map is found wrong again next time.</summary>
    private void SaveHealed(Healed? h, bool wait)
    {
        if (h == null || h.Points.Count == 0) return;
        var points = h.Points;
        h.Points = new();
        void Save()
        {
            try
            {
                lock (h.Gate)
                {
                    var (removed, left) = ElevationLogService.ReplaceGround(h.Dir, points, TerrainSurfaceBuilder.MaxReach, h.OldLines);
                    h.OldLines = left;
                    _logger.LogInformation("[Terrain] The field's elevation log put right: {Removed} old rows replaced", removed);
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "[Terrain] The field's elevation log could not be put right");
            }
        }
        if (wait) Save(); else Run(Save);
    }

    private void WarnIfSlow(Stopwatch watch)
    {
        if (watch.Elapsed.TotalSeconds > SlowBuildSeconds)
            _logger.LogWarning(
                "[Terrain] A ground map build took {Seconds:F1} s: this host is slow for the ground map (it still runs)",
                watch.Elapsed.TotalSeconds);
    }
}
