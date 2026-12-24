// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using AgOpenWeb.Models;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.VehicleToolScenarios.Tests;

/// <summary>One start of the tractor: what AgOpenWeb knew of its heading standing, a metre on,
/// and from where it had forwards and reverse right for good.</summary>
public sealed class StartRow
{
    public string Code = "", What = "", System = "";
    /// <summary>Standing before the first move: how far the heading shown is from the nose (NaN: none yet).</summary>
    public double StandingErrDeg = double.NaN;
    public string StandingBy = "";
    /// <summary>A metre into the first move: the heading's error, and whether forwards / reverse is right.</summary>
    public double At1mErrDeg = double.NaN;
    public bool? At1mWayRight;
    /// <summary>Metres moved since the start when heading and forwards / reverse were right and stayed
    /// right to the end (NaN: still wrong at the end).</summary>
    public double RightFromM = double.NaN;
    public string KnownBy = "";
    public string Outcome = "";
    public List<string> Said = new();
    public List<string> Notes = new();
    public List<Finding> Findings = new();
}

/// <summary>
/// Forwards or reverse at the start with one antenna (fork only): a tractor with one antenna and
/// an IMU whose heading starts from a new zero at every power-up (BNO085, TM171) is started, backed
/// out or driven out, bent, restarted and moved, and the heading AgOpenWeb shows is compared with
/// where the nose really points. What the feature must do is a finding when it does not; what
/// it cannot do (the official app's behaviour, or a stated limit) is a note in the row.
/// </summary>
public static class StartDirection
{
    public const string Name = "start direction";

    private static readonly VehicleSpec V = Machines.Puma;
    private static readonly ToolSpec T = Machines.Sprayer8;
    private static readonly SystemSpec OneAntennaImu = new("x20p", "tm171", "keya");
    private static readonly SystemSpec OneAntennaNoImu = new("f9p", "none", "keya");

    private const string KeptToast = "Heading kept from where the tractor was parked";
    private const string BendReversing = "Heading turned round: the first bend showed the tractor is reversing.";
    private const string BendForwards = "Heading turned round: the first bend showed the tractor is going forwards.";
    private const string WaitsForAutoSteer = "It is turned round when AutoSteer goes off.";
    private const string TravelTurned = "Heading turned round: 100 m driven at over 7 km/h read as reversing.";
    private const string TravelTurnedAfterBend = "A bend had said so: check Invert WAS.";

    private sealed record Scenario(string Code, string What, SystemSpec Sys, Func<StartRun, Task> Body);

    private static readonly Scenario[] All =
    {
        new("S1", "parked, the app closed and opened, backs out", OneAntennaImu, ParkedThenBacksOut),
        new("S2", "parked, the app closed and opened, drives out forwards", OneAntennaImu, ParkedThenDrivesOut),
        new("S3", "nothing kept, backs out, then a bend", OneAntennaImu, NothingKeptBacksOutThenBend),
        new("S4", "wrong way round with AutoSteer on (paused): a bend, then AutoSteer off", OneAntennaImu, WrongWayAutoSteerPaused),
        new("S5", "wrong way round, backing with AutoSteer steering, then AutoSteer off", OneAntennaImu, WrongWayAutoSteerSteering),
        new("S6", "moved with the app off: started somewhere else", OneAntennaImu, MovedWithTheAppOff),
        new("S7", "parked back on the same spot the other way round, with the app off", OneAntennaImu, SameSpotOtherWayRound),
        new("S8", "one antenna and no IMU: parked, the app closed and opened, backs out", OneAntennaNoImu, ParkedThenBacksOutNoImu),
        new("S9", "two antennas: the heading kept where it parks, nothing said, nothing turned", Machines.PumaSys, TwoAntennas),
        new("S10", "the file damaged by a power cut", OneAntennaImu, DamagedFile),
        new("S11", "careless: wheel angle sensor the wrong way round", OneAntennaImu, WheelAngleSignWrong),
        new("S12", "key off and on with the tablet left on", OneAntennaImu, KeyOffTabletOn),
        new("S13", "no steer module: backs out, then drives on", OneAntennaImu, NoSteerModule),
        new("S14", "the Fork Extra switched off: as the official app", OneAntennaImu, ExtraSwitchedOff),
        new("S15", "the app opened with the tractor already backing off the spot", OneAntennaImu, OpenedWhileBacking),
        new("S16", "parked with RTK fixed, started on RTK float: the position reads 2 m off", OneAntennaImu, StartedWithoutRtk),
        new("S17", "moved 2 m with the app off, RTK fixed both times", OneAntennaImu, MovedTwoMetres),
        new("S18", "two antennas: the antennas' heading lost while backing (trees, the second antenna's cable)", Machines.PumaSys, AntennasHeadingLostBacking),
        new("S19", "two antennas: the antennas' heading lost standing, then backs out", Machines.PumaSys, AntennasHeadingLostStanding),
        new("S20", "two antennas: parked, the app closed and opened, backs out before the antennas' heading comes", Machines.PumaSys, TwoAntennasBacksOutBeforeTheHeading),
        new("S21", "Dual GPS on with the second antenna unplugged: backs out, then a bend", Machines.PumaSys, SecondAntennaUnplugged),
    };

    public static async Task RunAsync(Journal journal, string? only)
    {
        foreach (var s in All)
        {
            string label = "start " + s.Code + " " + s.What;
            if (only != null && !label.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
            await RunOneAsync(journal, s);
        }
    }

    private static async Task RunOneAsync(Journal journal, Scenario s)
    {
        var row = new StartRow { Code = s.Code, What = s.What, System = s.Sys.Label };
        journal.Starts.Add(row);
        string dir = Path.Combine(Drive.DataRootBase, "start-" + s.Code + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var ev = new VtEvidence(journal, "start-" + s.Code, s.What);
        var run = new StartRun(journal, row, new TruthMachine(V, T, 0, s.Sys), dir, ev);
        try
        {
            try
            {
                ev.Log("# start direction " + s.Code + ": " + s.What + " (" + V.Name + ", " + s.Sys.Label + ")");
                await s.Body(run);
                await run.SaidAsync();
            }
            catch (Exception ex)
            {
                run.Find("HARNESS", Severity.Bug, "the start threw " + ex.GetType().Name + ": " + ex.Message);
            }
            foreach (var fault in run.Faults)
                run.Find("START-LOG", Severity.Bug, s.What + ": " + fault);
            row.Outcome = row.Findings.Count == 0 ? "as it should" : string.Join(", ", row.Findings.Select(f => f.Code).Distinct());
            await ev.KeepIfNewAsync(run.RigOrNull, null, "at the end of the start", () => Notes(row), end: true);
        }
        finally
        {
            ev.Close();
            await run.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static string Notes(StartRow row)
    {
        var sb = new System.Text.StringBuilder("## The start\n\n");
        sb.Append(row.Code).Append(": ").Append(row.What).Append(" (").Append(row.System).Append(")\n\n");
        foreach (var n in row.Notes) sb.Append("- ").Append(n).Append('\n');
        foreach (var m in row.Said) sb.Append("- said: ").Append(m).Append('\n');
        return sb.ToString();
    }

    // ------------------------------------------------------------------ the scenarios

    /// <summary>Drive far enough for the heading to be trusted (100 m at over 7 km/h read as forwards),
    /// stop, and stand until the heading is on the disk.</summary>
    private static async Task<bool> DriveAndParkAsync(StartRun r)
    {
        await r.StandAsync(0.5);
        await r.DriveAsync(130, 8, 0, paceMs: 3);
        r.Note(Drive.F($"first run: 130 m forwards at 8 km/h, the heading known by {r.KnownBy}"));
        bool kept = await r.ParkAsync();
        if (!kept)
            r.Find("START-NOT-KEPT", Severity.Bug,
                Drive.F($"parked for 6 s after 130 m at 8 km/h (heading known by {r.KnownBy}), and no {StartDirectionService.FileName} was written"));
        return kept;
    }

    /// <summary>Standing at the start: the heading kept must be the one shown, known as parked. Nothing is said yet:
    /// at the start of the app no screen is connected at the first fix, so it is said as the tractor moves off.</summary>
    private static async Task StandsWithTheKeptHeadingAsync(StartRun r, string code)
    {
        var s = await r.StandAtStartAsync(1.5);
        var said = await r.SaidAsync();
        if (s.By != HeadingKnownBy.Parked || double.IsNaN(s.ErrDeg) || s.ErrDeg > 5)
            r.Find(code, Severity.Bug,
                Drive.F($"started on the spot it was parked on, and standing the heading is {Deg(s.ErrDeg)} off the nose, known by {s.By} (the kept heading should be shown)"));
        if (said.Any(m => m.StartsWith(KeptToast, StringComparison.Ordinal)))
            r.Find(code + "-SAID-EARLY", Severity.Improvement,
                "the heading kept from the last stop was told while the tractor still stood: at a real start no screen is connected yet to show it");
    }

    /// <summary>Moved off the spot: the operator is told, once, that the heading was kept from where it was parked.</summary>
    private static async Task ToldAsItMovedOffAsync(StartRun r, string code)
    {
        var said = await r.SaidAsync();
        int times = said.Count(m => m.StartsWith(KeptToast, StringComparison.Ordinal));
        if (times == 0)
            r.Find(code + "-SAID", Severity.Improvement, "the heading kept from the last stop was used, and the operator was not told as the tractor moved off");
        else if (times > 1)
            r.Find(code + "-SAID", Severity.Improvement, Drive.F($"the heading kept from the last stop was told {times} times"));
    }

    private static async Task ParkedThenBacksOut(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        await StandsWithTheKeptHeadingAsync(r, "START-PARKED");
        await r.DriveAsync(8, -4, 0);
        await ToldAsItMovedOffAsync(r, "START-PARKED");
        if (!(r.Row.At1mErrDeg <= 15) || r.Row.At1mWayRight != true)
            r.Find("START-PARKED", Severity.Bug,
                Drive.F($"parked, restarted and backed out: a metre on the heading is {Deg(r.Row.At1mErrDeg)} off the nose and reverse is {(r.Row.At1mWayRight == true ? "shown" : "NOT shown")}"));
        if (!await r.FileGoneAsync())
            r.Find("START-FILE-STAYS", Severity.Bug, "the tractor left the spot it was parked on, and the heading kept for that spot is still on the disk");
    }

    private static async Task ParkedThenDrivesOut(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        await StandsWithTheKeptHeadingAsync(r, "START-PARKED");
        await r.DriveAsync(8, 4, 0);
        await ToldAsItMovedOffAsync(r, "START-PARKED");
        if (!(r.Row.At1mErrDeg <= 15) || r.Row.At1mWayRight != true)
            r.Find("START-PARKED", Severity.Bug,
                Drive.F($"parked, restarted and driven out forwards: a metre on the heading is {Deg(r.Row.At1mErrDeg)} off the nose and forwards is {(r.Row.At1mWayRight == true ? "shown" : "NOT shown")}"));
    }

    private static async Task NothingKeptBacksOutThenBend(StartRun r)
    {
        await r.StartAppAsync();
        await r.StandAtStartAsync(1.0);
        var straight = await r.DriveAsync(6, -4, 0);
        r.Note(Drive.F($"backed out 6 m straight with nothing kept: heading {Deg(straight.ErrDeg)} off the nose, {(straight.WayRight ? "reverse shown" : "shown as forwards")} (the first movement is taken as forwards, as the official app)"));
        await r.DriveAsync(15, -4, 25, until: x => x.Right);
        var said = await r.SaidAsync();
        if (!r.LastRight || !said.Contains(BendReversing))
            r.Find("START-BEND", Severity.Bug,
                Drive.F($"backing out the wrong way round, 15 m of bend with the wheels at 25°: heading {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)}"));
        // And it stays right: on round the bend, then forwards.
        await r.DriveAsync(4, -4, 25);
        await r.StandAsync(0.3);
        await r.DriveAsync(6, 4, 0);
        if (!r.LastRight)
            r.Find("START-BEND", Severity.Bug, Drive.F($"turned round by the bend, the heading did not stay right: {Deg(r.LastErrDeg)} off the nose going forwards afterwards"));
    }

    /// <summary>Field and AB line along E = 0 running north, made with the tractor standing.</summary>
    private static async Task<bool> MakeFieldStandingAsync(StartRun r)
    {
        await r.StandAsync(0.3);
        await r.Rig.SendAsync("field.new", "Scenario");
        var sw = Stopwatch.StartNew();
        bool open = false;
        while (!open && sw.Elapsed.TotalSeconds < 15)
        {
            await r.StandAsync(0.1);
            open = await r.Rig.ReadAsync(() => r.Rig.Vm.IsFieldOpen && !r.Rig.State.UI.IsBusy);
        }
        if (!open) { r.Find("HARNESS", Severity.Bug, "the field did not open with the tractor standing"); return false; }
        var a = r.Wgs(0, -100);
        var b = r.Wgs(0, 200);
        await r.StandAsync(0.1);
        await r.Rig.SendAsync("track.latLonAB", Drive.F($"{a.Latitude:F9},{a.Longitude:F9},{b.Latitude:F9},{b.Longitude:F9}"));
        await r.StandAsync(0.1);
        if (!await r.Rig.ReadAsync(() => r.Rig.Vm.IsAutoSteerAvailable))
            await r.Rig.SendAsync("track.activate", "0");
        await r.StandAsync(0.1);
        if (!await r.Rig.ReadAsync(() => r.Rig.Vm.IsAutoSteerAvailable))
        { r.Find("HARNESS", Severity.Bug, "no active AB line"); return false; }
        return true;
    }

    private static async Task<bool> EngageAsync(StartRun r)
    {
        await r.Rig.SendAsync("autosteer.toggle");
        bool on = await r.Rig.ReadAsync(() => r.Rig.Vm.IsAutoSteerEngaged);
        if (!on) r.Note("AutoSteer did not go on here (said: " + Quote(await r.SaidAsync()) + "): the part with AutoSteer on was not driven");
        return on;
    }

    /// <summary>What must hold from a wrong-way heading found with AutoSteer on: never turned round
    /// while it is on, the operator told, and turned round once it is off.</summary>
    private static async Task JudgeTurnWaitsForAutoSteerAsync(StartRun r, bool engagedAtTheEnd, bool turnedWhileOn, string wanted)
    {
        var said = await r.SaidAsync();
        if (turnedWhileOn)
            r.Find("START-TURNED-ENGAGED", Severity.Safety, "the heading was turned round 180° while AutoSteer was on: the steering would have swung with it");
        if (!engagedAtTheEnd)
        {
            r.Note("AutoSteer went off by itself during the bend (said: " + Quote(said) + ")");
        }
        else
        {
            if (!said.Any(m => m.EndsWith(WaitsForAutoSteer, StringComparison.Ordinal)))
                r.Find("START-WAIT-NOT-SAID", Severity.Bug,
                    "a bend showed the heading the wrong way round with AutoSteer on, and the operator was not told it waits for AutoSteer to go off; said: " + Quote(said));
            await r.Rig.SendAsync("autosteer.toggle");
        }
        await r.DriveAsync(3, r.LastSpeedKmh, 0, until: x => x.Right);
        said = await r.SaidAsync();
        if (!r.LastRight || !said.Contains(wanted))
            r.Find("START-BEND-AFTER-OFF", Severity.Bug,
                Drive.F($"AutoSteer off after a bend had shown the heading the wrong way round: 3 m on the heading is {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)}"));
    }

    private static async Task WrongWayAutoSteerPaused(StartRun r)
    {
        await r.StartAppAsync();
        r.Truth.Place(0.3, 0, 0);
        await r.StandAtStartAsync(0.5);
        if (!await MakeFieldStandingAsync(r)) return;
        await r.DriveAsync(4, -4, 0);
        await r.StandAsync(0.3);
        var fwd = await r.DriveAsync(2, 6, 0);
        r.Note(Drive.F($"backed out 4 m, then forwards: heading {Deg(fwd.ErrDeg)} off the nose, read as {(fwd.Cycle?.IsReverse == true ? "reversing" : "forwards")}"));
        if (!await EngageAsync(r)) return;
        // Read as reversing with Steer in reverse off, AutoSteer is on and paused: the hand makes the bend.
        bool turnedWhileOn = false, engaged = true;
        await r.DriveAsync(12, 6, 25, until: x =>
        {
            engaged = x.Cycle?.IsAutoSteerEngaged == true;
            if (engaged && x.Right) turnedWhileOn = true;
            return !engaged || turnedWhileOn;
        });
        await JudgeTurnWaitsForAutoSteerAsync(r, engaged, turnedWhileOn, BendForwards);
    }

    private static async Task WrongWayAutoSteerSteering(StartRun r)
    {
        await r.StartAppAsync();
        r.Truth.Place(0.3, 0, 0);
        await r.StandAtStartAsync(0.5);
        if (!await MakeFieldStandingAsync(r)) return;
        var back = await r.DriveAsync(3, -4, 0);
        r.Note(Drive.F($"backed out 3 m: heading {Deg(back.ErrDeg)} off the nose, shown as {(back.WayRight ? "reversing" : "forwards")}"));
        if (!await EngageAsync(r)) return;
        // Shown as forwards, so AutoSteer steers, with the tractor really backing: the app's own
        // steering makes the bend (the hand holds the wheels straight where it does not steer).
        bool turnedWhileOn = false, engaged = true;
        double maxWheels = 0;
        await r.DriveAsync(25, -4, 0, until: x =>
        {
            engaged = x.Cycle?.IsAutoSteerEngaged == true;
            maxWheels = Math.Max(maxWheels, Math.Abs(r.Truth.Steer));
            if (engaged && x.Right) turnedWhileOn = true;
            return !engaged || turnedWhileOn || r.WaitingForAutoSteerSaid();
        });
        r.Note(Drive.F($"backing with AutoSteer on: the wheels went to {maxWheels:0}°"));
        if (engaged && !turnedWhileOn && !r.WaitingForAutoSteerSaid())
        {
            r.Note("the steering never bent the tractor enough in 25 m for the bend to be judged: nothing to check");
            await r.Rig.SendAsync("autosteer.toggle");
            return;
        }
        await JudgeTurnWaitsForAutoSteerAsync(r, engaged, turnedWhileOn, BendReversing);
    }

    private static async Task MovedWithTheAppOff(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        r.Truth.Place(r.Truth.E + 30, r.Truth.N + 5, Math.PI / 2);
        var s = await r.StandAtStartAsync(1.5);
        var said = await r.SaidAsync();
        if (s.By != HeadingKnownBy.None || said.Any(m => m.StartsWith(KeptToast, StringComparison.Ordinal)))
            r.Find("START-STALE", Severity.Safety,
                Drive.F($"moved 30 m and turned 90° with the app off, and standing the heading kept for the old spot is shown ({Deg(s.ErrDeg)} off the nose, known by {s.By})"));
        await r.DriveAsync(8, 4, 0);
        if (!r.LastRight)
            r.Find("START-STALE", Severity.Bug, Drive.F($"started somewhere else and driven forwards 8 m: heading {Deg(r.LastErrDeg)} off the nose"));
        if (!await r.FileGoneAsync())
            r.Find("START-FILE-STAYS", Severity.Bug, "the tractor drove off from another place than it was parked on, and the heading kept for the old spot is still on the disk");
    }

    private static async Task SameSpotOtherWayRound(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        // The antenna on the very same place, the tractor the other way round.
        r.Truth.Place(r.Truth.E, r.Truth.N + 2 * V.AntennaPivot, r.Truth.Heading + Math.PI);
        var s = await r.StandAtStartAsync(1.5);
        r.Note(Drive.F($"standing: heading {Deg(s.ErrDeg)} off the nose, known by {s.By} (the stated limit: the position cannot tell which way round the tractor stands)"));
        var straight = await r.DriveAsync(5, 4, 0);
        r.Note(Drive.F($"5 m forwards: heading {Deg(straight.ErrDeg)} off the nose, shown as {(straight.Cycle?.IsReverse == true ? "reversing" : "forwards")}"));
        await r.DriveAsync(15, 4, 25, until: x => x.Right);
        var said = await r.SaidAsync();
        if (!r.LastRight || !said.Contains(BendForwards))
            r.Find("START-TURNED-ROUND-OFF", Severity.Bug,
                Drive.F($"parked back on the same spot the other way round: after 15 m of bend the heading is {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)}"));
    }

    private static async Task ParkedThenBacksOutNoImu(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 0);
        await StandsWithTheKeptHeadingAsync(r, "START-PARKED-NOIMU");
        await r.DriveAsync(8, -4, 0);
        await ToldAsItMovedOffAsync(r, "START-PARKED-NOIMU");
        r.Note("with no IMU, reverse shows only after a few fix-to-fix steps: the heading is held meanwhile");
        if (!(r.Row.At1mErrDeg <= 15) || !(r.Row.RightFromM <= 3))
            r.Find("START-PARKED-NOIMU", Severity.Bug,
                Drive.F($"no IMU, parked, restarted and backed out: a metre on the heading is {Deg(r.Row.At1mErrDeg)} off the nose, and heading and reverse are right only from {Metres(r.Row.RightFromM)}"));
    }

    private static async Task TwoAntennas(StartRun r)
    {
        await r.StartAppAsync();
        var s = await r.StandAtStartAsync(3);
        await r.DriveAsync(20, 6, 0);
        // Kept where it parks, for a start before the antennas' heading comes (S20).
        bool kept = await r.ParkAsync();
        double before = r.Moved;
        await r.DriveAsync(6, -4, 0);
        r.Note(Drive.F($"20 m forwards, a stop, then backing: reverse shown {StartDirection.Metres(r.Row.RightFromM - before)} into the backing (the two antennas' own rule, not changed)"));
        // A bend backing with the wheel angle sensor the wrong way round: with the antennas' heading coming, no
        // bend and no travel is read, so nothing is turned round and nothing said.
        r.WheelSign = -1;
        bool wrong = false;
        await r.DriveAsync(15, -4, 25, until: x => { wrong |= !x.Right; return false; });
        await r.StandAsync(0.5);
        var said = await r.SaidAsync();
        if (!kept)
            r.Find("START-DUAL-NOT-KEPT", Severity.Bug, "with two antennas (Dual GPS on) the heading was not kept where the tractor parked: a start before the antennas' heading comes has nothing to go by");
        if (said.Any(IsOurs))
            r.Find("START-DUAL-SAID", Severity.Bug, "with two antennas (Dual GPS on) and their heading coming, the start direction spoke: " + Quote(said.Where(IsOurs)));
        if (double.IsNaN(s.ErrDeg) || s.ErrDeg > 5 || wrong || !r.LastRight || r.Row.At1mWayRight != true || r.KnownBy != HeadingKnownBy.Dual)
            r.Find("START-DUAL-HEADING", Severity.Bug,
                Drive.F($"two antennas: standing {Deg(s.ErrDeg)} off the nose, at the end {Deg(r.LastErrDeg)} (known by {r.KnownBy}){(wrong ? ", and wrong at some fix of the bend backing" : "")}"));
    }

    /// <summary>Dual GPS on and the antennas' heading stops coming while the tractor backs: the receiver's
    /// position goes on, with the IMU's heading from its own zero. The app works as with one antenna from
    /// there, and it started that from nothing: the first move after it taken as forwards.</summary>
    private static async Task AntennasHeadingLostBacking(StartRun r)
    {
        await r.StartAppAsync();
        await r.StandAsync(0.5);
        await r.DriveAsync(20, 6, 0);
        await r.StandAtStartAsync(1.0);
        await r.DriveAsync(2, -4, 0);
        r.AntennasHeading = false;
        bool wrong = false;
        double worst = 0;
        await r.DriveAsync(10, -4, 0, until: x => { wrong |= !x.Right; if (!double.IsNaN(x.ErrDeg)) worst = Math.Max(worst, x.ErrDeg); return false; });
        r.Note(Drive.F($"the antennas' heading lost 2 m into the backing, 10 m more backed: at worst {Deg(worst)} off the nose, {(wrong ? "shown the WRONG way at some fix" : "reverse shown all the way")}, known by {r.KnownBy}"));
        if (wrong)
            r.Find("START-DUAL-LOST", Severity.Bug,
                Drive.F($"the antennas' heading lost while backing: the tractor was shown the wrong way round (at worst {Deg(worst)} off the nose, at the end {Deg(r.LastErrDeg)}, known by {r.KnownBy})"));
        // A bend backing and forwards again without it (with one antenna a change of direction shows after the
        // first half metre, so the forwards run is judged from a metre on), then the antennas' heading back.
        bool wrongInBend = false, wrongForwards = false;
        await r.DriveAsync(6, -4, 20, until: x => { wrongInBend |= !x.Right; return false; });
        await r.StandAsync(0.3);
        double turned = r.Moved;
        await r.DriveAsync(6, 4, 0, until: x => { if (r.Moved - turned >= 1) wrongForwards |= !x.Right; return false; });
        r.AntennasHeading = true;
        await r.DriveAsync(3, 4, 0);
        var said = await r.SaidAsync();
        if (wrongInBend || wrongForwards || !r.LastRight || r.KnownBy != HeadingKnownBy.Dual)
            r.Find("START-DUAL-LOST", Severity.Bug,
                Drive.F($"after the antennas' heading was lost and came back: {Deg(r.LastErrDeg)} off the nose at the end, known by {r.KnownBy}{(wrongInBend ? ", wrong at some fix of the bend backing" : "")}{(wrongForwards ? ", wrong more than a metre into the forwards run" : "")}"));
        if (said.Any(IsOurs))
            r.Find("START-DUAL-SAID", Severity.Bug, "the antennas' heading lost and back, the heading right all the way, and the start direction spoke: " + Quote(said.Where(IsOurs)));
    }

    private static async Task AntennasHeadingLostStanding(StartRun r)
    {
        await r.StartAppAsync();
        await r.StandAsync(0.5);
        await r.DriveAsync(20, 6, 0);
        await r.StandAsync(1.0);
        r.AntennasHeading = false;
        var s = await r.StandAtStartAsync(1.0);
        if (double.IsNaN(s.ErrDeg) || s.ErrDeg > 5)
            r.Find("START-DUAL-LOST", Severity.Bug,
                Drive.F($"the antennas' heading lost while standing: the heading is {Deg(s.ErrDeg)} off the nose (known by {s.By}); the antennas' last one should go on"));
        // Standing when it was lost, reverse shows after the first half metre, as at any start with one antenna.
        bool wrong = false;
        await r.DriveAsync(8, -4, 0, until: x => { if (r.Moved >= 1) wrong |= !x.Right; return false; });
        if (wrong || !(r.Row.At1mErrDeg <= 15) || r.Row.At1mWayRight != true)
            r.Find("START-DUAL-LOST", Severity.Bug,
                Drive.F($"the antennas' heading lost while standing, then backed out: a metre on {Deg(r.Row.At1mErrDeg)} off the nose and reverse {(r.Row.At1mWayRight == true ? "shown" : "NOT shown")}, at the end {Deg(r.LastErrDeg)} (known by {r.KnownBy})"));
    }

    /// <summary>A receiver finds its position before the heading between its two antennas. Parked with
    /// two antennas, the heading was kept; at the next start the tractor backs out before the antennas'
    /// heading comes.</summary>
    private static async Task TwoAntennasBacksOutBeforeTheHeading(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        r.AntennasHeading = false;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        await StandsWithTheKeptHeadingAsync(r, "START-DUAL-PARKED");
        await r.DriveAsync(4, -4, 0);
        await ToldAsItMovedOffAsync(r, "START-DUAL-PARKED");
        if (!(r.Row.At1mErrDeg <= 15) || r.Row.At1mWayRight != true)
            r.Find("START-DUAL-PARKED", Severity.Bug,
                Drive.F($"two antennas, parked, restarted and backed out before the antennas' heading came: a metre on the heading is {Deg(r.Row.At1mErrDeg)} off the nose and reverse is {(r.Row.At1mWayRight == true ? "shown" : "NOT shown")}"));
        r.AntennasHeading = true;
        await r.DriveAsync(3, -4, 0);
        if (!r.LastRight || r.KnownBy != HeadingKnownBy.Dual)
            r.Find("START-DUAL-PARKED", Severity.Bug,
                Drive.F($"the antennas' heading came while backing out: {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}"));
    }

    /// <summary>Dual GPS left on in the app with the second antenna unplugged: a one-antenna tractor,
    /// so the first bend puts a start taken the wrong way round right.</summary>
    private static async Task SecondAntennaUnplugged(StartRun r)
    {
        r.AntennasHeading = false;
        await NothingKeptBacksOutThenBend(r);
    }

    private static async Task DamagedFile(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.StopAppAsync();
        // A power cut in the middle of a write: half the file, and a stray file beside it.
        string whole = File.ReadAllText(r.FilePath);
        File.WriteAllText(r.FilePath, whole[..(whole.Length / 2)]);
        File.WriteAllText(r.FilePath + ".new", "{ \"format\": ");
        r.Note("the file cut to its first half, and a stray " + StartDirectionService.FileName + ".new written beside it");
        await r.StartAppAsync(newImuZeroDeg: 211);
        var s = await r.StandAtStartAsync(1.5);
        var said = await r.SaidAsync();
        if (s.By != HeadingKnownBy.None || said.Any(m => m.StartsWith(KeptToast, StringComparison.Ordinal)))
            r.Find("START-DAMAGED", Severity.Bug, Drive.F($"a damaged file gave a heading: {Deg(s.ErrDeg)} off the nose, known by {s.By}"));
        var straight = await r.DriveAsync(6, -4, 0);
        r.Note(Drive.F($"backed out 6 m: heading {Deg(straight.ErrDeg)} off the nose (as with nothing kept)"));
        await r.DriveAsync(15, -4, 25, until: x => x.Right);
        said = await r.SaidAsync();
        if (!r.LastRight || !said.Contains(BendReversing))
            r.Find("START-DAMAGED", Severity.Bug,
                Drive.F($"after a damaged file the bend did not put the heading right: {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)}"));
        // The next stop writes a whole file again.
        if (!await r.ParkAsync(whole: true))
            r.Find("START-DAMAGED", Severity.Bug, "after a damaged file, the next stop did not write a whole one");
    }

    private static async Task WheelAngleSignWrong(StartRun r)
    {
        r.WheelSign = -1;
        await r.StartAppAsync();
        await r.StandAtStartAsync(1.0);
        var straight = await r.DriveAsync(3, 4, 0);
        r.Note(Drive.F($"3 m forwards: heading {Deg(straight.ErrDeg)} off the nose (right: the first movement was forwards)"));
        await r.DriveAsync(12, 4, 25, until: x => !x.Right && x.By == HeadingKnownBy.Bend);
        var said = await r.SaidAsync();
        r.Note(Drive.F($"a bend with the wheel angle's sign wrong: heading {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)} (the stated cost of Invert WAS set wrong: a right heading is turned round)"));
        await r.DriveAsync(2, 4, 0);
        await r.DriveAsync(140, 8, 0, paceMs: 3, until: x => x.Right);
        said = await r.SaidAsync();
        if (!r.LastRight || !said.Any(m => m.StartsWith(TravelTurned, StringComparison.Ordinal) && m.EndsWith(TravelTurnedAfterBend, StringComparison.Ordinal)))
            r.Find("START-INVERT-WAS", Severity.Bug,
                Drive.F($"turned round wrongly by a bend (wheel angle sign wrong), then 140 m straight at 8 km/h: heading {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)}"));
        // The wheel angle is not believed again in this run: a second bend leaves the heading alone.
        await r.DriveAsync(4, 8, 0);
        await r.DriveAsync(12, 4, 25);
        said = await r.SaidAsync();
        if (!r.LastRight)
            r.Find("START-INVERT-WAS", Severity.Bug,
                Drive.F($"put right by 100 m at speed, a second bend turned the heading round again: {Deg(r.LastErrDeg)} off the nose; said: {Quote(said)}"));
    }

    private static async Task KeyOffTabletOn(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        // The key off: the module and its IMU lose power, the tablet and the app stay on.
        await Task.Delay(2600);
        r.ImuZeroDeg = 211;
        r.Note("no fixes for 2.6 s, then the IMU's heading from a new zero (174° from the one before)");
        var s = await r.StandAtStartAsync(1.0);
        var said = await r.SaidAsync();
        if (double.IsNaN(s.ErrDeg) || s.ErrDeg > 5)
            r.Find("START-GAP", Severity.Bug,
                Drive.F($"key off and on with the app left running: standing on the same spot the heading is {Deg(s.ErrDeg)} off the nose (known by {s.By}); said: {Quote(said)}"));
        await r.DriveAsync(6, -4, 0);
        if (!(r.Row.At1mErrDeg <= 15) || r.Row.At1mWayRight != true)
            r.Find("START-GAP", Severity.Bug,
                Drive.F($"key off and on with the app left running, then backed out: a metre on the heading is {Deg(r.Row.At1mErrDeg)} off the nose and reverse is {(r.Row.At1mWayRight == true ? "shown" : "NOT shown")}"));
    }

    private static async Task NoSteerModule(StartRun r)
    {
        r.WheelSign = 0;
        await r.StartAppAsync();
        await r.StandAtStartAsync(1.0);
        var back = await r.DriveAsync(6, -4, 0);
        r.Note(Drive.F($"backed out 6 m with nothing kept: heading {Deg(back.ErrDeg)} off the nose"));
        await r.DriveAsync(8, -4, 25);
        r.Note(Drive.F($"8 m of bend with no wheel angle heard: heading {Deg(r.LastErrDeg)} off the nose (no steer module, no bend check)"));
        await r.StandAsync(0.3);
        await r.DriveAsync(140, 8, 0, paceMs: 3, until: x => x.Right);
        var said = await r.SaidAsync();
        if (!r.LastRight || !said.Contains(TravelTurned))
            r.Find("START-TRAVEL", Severity.Bug,
                Drive.F($"wrong way round with no steer module, then 140 m at 8 km/h read as reversing: heading {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)}"));
    }

    private static async Task ExtraSwitchedOff(StartRun r)
    {
        r.ExtraOff = true;
        await r.StartAppAsync();
        await r.StandAsync(0.5);
        await r.DriveAsync(130, 8, 0, paceMs: 3);
        await r.StandAsync(3);
        if (File.Exists(r.FilePath))
            r.Find("START-OFF-ACTS", Severity.Bug, "with the Fork Extra switched off, a heading was kept for the next start");
        await r.RestartAppAsync(newImuZeroDeg: 211);
        var s = await r.StandAtStartAsync(1.5);
        await r.DriveAsync(6, -4, 0);
        await r.DriveAsync(10, -4, 25);
        var said = await r.SaidAsync();
        r.Note(Drive.F($"switched off: standing known by {s.By}; backed out 6 m and round a bend, heading {Deg(r.LastErrDeg)} off the nose (the official app's behaviour)"));
        if (said.Any(IsOurs) || s.By != HeadingKnownBy.None || r.LastRight)
            r.Find("START-OFF-ACTS", Severity.Bug,
                Drive.F($"with the Fork Extra switched off the start direction still acted: standing known by {s.By}, at the end {Deg(r.LastErrDeg)} off the nose; said: {Quote(said)}"));
    }

    private static async Task OpenedWhileBacking(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        // No fix standing: the first one the app hears is already moving.
        r.BeginMeasure();
        var back = await r.DriveAsync(6, -4, 0);
        var said = await r.SaidAsync();
        r.Note(Drive.F($"backed 6 m from the first fix on: heading {Deg(back.ErrDeg)} off the nose, known by {back.By} (already moving, the kept heading is not used: the first movement is taken as forwards, as the official app)"));
        if (back.By == HeadingKnownBy.Parked || said.Any(m => m.StartsWith(KeptToast, StringComparison.Ordinal)))
            r.Find("START-STALE", Severity.Safety, "the heading kept where the tractor was parked was taken with the tractor already moving");
        if (!await r.FileGoneAsync())
            r.Find("START-FILE-STAYS", Severity.Bug, "the tractor left the spot it was parked on without the kept heading being used, and it is still on the disk");
        await r.DriveAsync(15, -4, 25, until: x => x.Right);
        said = await r.SaidAsync();
        if (!r.LastRight || !said.Contains(BendReversing))
            r.Find("START-BEND", Severity.Bug,
                Drive.F($"backing from the first fix on, 15 m of bend: heading {Deg(r.LastErrDeg)} off the nose, known by {r.KnownBy}; said: {Quote(said)}"));
    }

    private static async Task StartedWithoutRtk(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        // Just after the power-up: RTK float, not settled yet, the position 2 m from where it read parked.
        r.Fix = 5;
        r.ShiftE = 1.6; r.ShiftN = 1.2;
        var s = await r.StandAtStartAsync(1.5);
        var said = await r.SaidAsync();
        if (s.By != HeadingKnownBy.Parked || !(s.ErrDeg <= 5))
            r.Find("START-NO-RTK", Severity.Bug,
                Drive.F($"parked with RTK fixed and started on RTK float, the position reading 2 m off (3 m allowed): standing the heading is {Deg(s.ErrDeg)} off the nose, known by {s.By}; said: {Quote(said)}"));
        await r.DriveAsync(8, -4, 0);
        await ToldAsItMovedOffAsync(r, "START-NO-RTK");
        if (!(r.Row.At1mErrDeg <= 15) || r.Row.At1mWayRight != true)
            r.Find("START-NO-RTK", Severity.Bug,
                Drive.F($"started on RTK float on the spot it was parked on and backed out: a metre on the heading is {Deg(r.Row.At1mErrDeg)} off the nose and reverse is {(r.Row.At1mWayRight == true ? "shown" : "NOT shown")}"));
    }

    private static async Task MovedTwoMetres(StartRun r)
    {
        await r.StartAppAsync();
        if (!await DriveAndParkAsync(r)) return;
        await r.RestartAppAsync(newImuZeroDeg: 211);
        // Pushed 2 m sideways and turned a quarter with the app off; RTK fixed, so 1 m is the same spot.
        r.Truth.Place(r.Truth.E + 1.6, r.Truth.N + 1.2, r.Truth.Heading + Math.PI / 2);
        var s = await r.StandAtStartAsync(1.5);
        var said = await r.SaidAsync();
        if (s.By != HeadingKnownBy.None || said.Any(m => m.StartsWith(KeptToast, StringComparison.Ordinal)))
            r.Find("START-STALE", Severity.Safety,
                Drive.F($"moved 2 m and turned 90° with the app off (RTK fixed both times, 1 m is the same spot), and standing the kept heading is shown ({Deg(s.ErrDeg)} off the nose, known by {s.By})"));
        await r.DriveAsync(8, 4, 0);
        if (!r.LastRight)
            r.Find("START-STALE", Severity.Bug, Drive.F($"moved 2 m with the app off and driven forwards 8 m: heading {Deg(r.LastErrDeg)} off the nose"));
    }

    // ------------------------------------------------------------------ words

    /// <summary>A toast of the start direction service (its texts all start so).</summary>
    internal static bool IsOurs(string m) =>
        m.StartsWith("Heading kept", StringComparison.Ordinal) || m.StartsWith("Heading left", StringComparison.Ordinal)
        || m.StartsWith("Heading turned round", StringComparison.Ordinal) || m.StartsWith("The heading looks", StringComparison.Ordinal);

    internal static string Deg(double d) => double.IsNaN(d) ? "none" : d.ToString("0", CultureInfo.InvariantCulture) + "°";
    internal static string Metres(double m) => double.IsNaN(m) ? "never" : m.ToString("0.0", CultureInfo.InvariantCulture) + " m";
    private static string Quote(IEnumerable<string> said)
    {
        var list = said.ToList();
        return list.Count == 0 ? "nothing" : "\"" + string.Join("\"; \"", list) + "\"";
    }
}

/// <summary>What AgOpenWeb showed for one fix, against the real tractor.</summary>
internal readonly record struct StartReading(double ErrDeg, bool WayRight, HeadingKnownBy By, bool Right, GpsCycleResult? Cycle);

/// <summary>
/// One start's driver: the real tractor (<see cref="TruthMachine"/>), its receiver's sentences with
/// the IMU's heading from a zero of its own, the steer module's wheel angle (PGN 253), and the app
/// on a data folder that outlives a restart. Time: the app's rules for standing (2 s), a gap in the
/// fixes (2 s) and a fresh wheel angle (1 s) are in real time, the driving's in metres, so the
/// tractor stands in real time and drives faster than real time.
/// </summary>
internal sealed class StartRun : IAsyncDisposable
{
    public const int PaceMs = 8;
    private const int StandPaceMs = 20;

    private readonly Journal _journal;
    private readonly string _dir;
    private readonly VtEvidence _ev;
    private IGpsHeadingFusionService _fusion = null!;
    private VehicleToolRig? _rig;

    public StartRun(Journal journal, StartRow row, TruthMachine truth, string dir, VtEvidence ev)
    {
        _journal = journal;
        Row = row;
        Truth = truth;
        _dir = dir;
        _ev = ev;
    }

    public StartRow Row { get; }
    public TruthMachine Truth { get; }
    public SystemSpec Sys => Truth.Sys;
    public VehicleToolRig Rig => _rig ?? throw new InvalidOperationException("the app is not running");
    public VehicleToolRig? RigOrNull => _rig;
    /// <summary>The plane the real tractor's metres are in (the app makes its own).</summary>
    public LocalPlane Plane { get; } = new(new Wgs84(41.5012, -5.4987), new SharedFieldProperties());
    /// <summary>Where the IMU's heading reads 0: another one after every power-up.</summary>
    public double ImuZeroDeg = 37;
    /// <summary>1: the wheel angle as it is; -1: its sensor the wrong way round (Invert WAS set
    /// wrong); 0: no steer module heard.</summary>
    public int WheelSign = 1;
    public bool ExtraOff;
    /// <summary>The fix quality the receiver sends (4: RTK fixed; 5: float).</summary>
    public int Fix = 4;
    /// <summary>A two-antenna receiver gives the heading between its antennas. False: it gives its position
    /// only (starting up, trees over one antenna, the second antenna's cable), and the module sends the
    /// IMU's heading, as with one antenna.</summary>
    public bool AntennasHeading = true;
    /// <summary>How far the position the receiver sends is from where the antenna is (m, east and north).</summary>
    public double ShiftE, ShiftN;
    public string FilePath { get; private set; } = "";
    public List<string> Faults { get; } = new();

    public HeadingKnownBy KnownBy => _fusion.KnownBy;
    public bool LastRight { get; private set; }
    public double LastErrDeg { get; private set; } = double.NaN;
    public double LastSpeedKmh { get; private set; }
    /// <summary>Metres moved since the start under test began.</summary>
    public double Moved => _moved;

    // The start measured: from the first move after StandAtStartAsync.
    private bool _measuring, _wasRight;
    private double _moved;
    private readonly List<string> _saidNow = new();

    public Wgs84 Wgs(double e, double n) => Plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));

    public void Note(string text)
    {
        Row.Notes.Add(text);
        _ev.Log("# " + text);
    }

    public void Find(string code, Severity severity, string message)
    {
        var f = new Finding(code, severity, message);
        Row.Findings.Add(f);
        _journal.Add(f, "start " + Row.Code);
        _ev.Log("# FINDING " + code + ": " + message);
    }

    // ------------------------------------------------------------------ the app

    public async Task StartAppAsync(double? newImuZeroDeg = null)
    {
        if (newImuZeroDeg is { } zero) ImuZeroDeg = zero;
        _rig = await VehicleToolRig.StartAsync(_dir);
        _ev.Attach(_rig);
        var service = _rig.Services.GetRequiredService<StartDirectionService>();
        FilePath = Path.Combine(service.Folder, StartDirectionService.FileName);
        _fusion = _rig.Services.GetRequiredService<IGpsHeadingFusionService>();
        // Typed at every start, before the first fix, so each run has the machine's settings
        // whatever the profile on the disk holds.
        _ev.Log("# the operator's settings");
        foreach (var kv in Drive.Careful(Truth.V, Truth.T, Sys)) await _rig.SendAsync("config.set", kv);
        await _rig.SendAsync("profile.save");
        if (ExtraOff)
            await _rig.RunAsync(() => _rig.Store.ForkExtras.Off |= ForkExtra.StartDirection);
        await _rig.WaitForVmAsync();
        _rig.TakeEvents();
    }

    /// <summary>Close the app (the tablet switched off), the data folder kept.</summary>
    public async Task StopAppAsync()
    {
        if (_rig == null) return;
        await SaidAsync();
        var rig = _rig;
        _rig = null;
        _ev.Restarting();
        await rig.DisposeAsync();
    }

    /// <summary>The app closed and opened again, and the module powered up again: its IMU's
    /// heading from another zero.</summary>
    public async Task RestartAppAsync(double newImuZeroDeg)
    {
        await StopAppAsync();
        await StartAppAsync(newImuZeroDeg);
    }

    public async ValueTask DisposeAsync()
    {
        if (_rig != null) await _rig.DisposeAsync();
        _rig = null;
    }

    // ------------------------------------------------------------------ the tractor

    /// <summary>One fix: the real tractor moves a tenth of a second, the steer module and the
    /// receiver say where it is, and the app's answer is read.</summary>
    public async Task<StartReading> FixAsync(double speedKmh, double handWheelsDeg, int paceMs = PaceMs)
    {
        var rig = Rig;
        var before = rig.LastCycle;
        // As a steer module would: the app's angle while AutoSteer steers (not while it is paused
        // for reverse), else the hand's.
        bool appSteers = before is { IsAutoSteerEngaged: true, Guidance: { HasGuidance: true } }
            && !(before.IsReverse && !rig.Store.AutoSteer.SteerInReverse);
        double cmd = appSteers ? before!.Guidance!.SteerAngle : handWheelsDeg;
        if (double.IsNaN(cmd) || double.IsInfinity(cmd)) cmd = 0;

        double e0 = Truth.E, n0 = Truth.N;
        Truth.SpeedKmh = speedKmh;
        Truth.Advance(0.1, cmd);
        double step = Math.Sqrt((Truth.E - e0) * (Truth.E - e0) + (Truth.N - n0) * (Truth.N - n0));
        LastSpeedKmh = speedKmh;

        if (WheelSign != 0 && !await rig.Pgns.InjectAsync(Pgn253(Truth.Steer * WheelSign)) && !Faults.Contains(Pgn253NotHeard))
            Faults.Add(Pgn253NotHeard);
        var (ae, an) = Truth.Antenna;
        var w = Wgs(ae + ShiftE, an + ShiftN);
        double nose = Truth.Heading * 180 / Math.PI;
        bool dual = Sys.Dual && AntennasHeading;
        rig.SendSentence(VehicleToolRig.Sentence(dual, Sys.HasImu, w.Latitude, w.Longitude,
            nose + (dual ? 0 : ImuZeroDeg), 0, Math.Abs(speedKmh), Fix));
        if (paceMs > 0) await Task.Delay(paceMs);

        var c = rig.LastCycle;
        var by = _fusion.KnownBy;
        bool known = c != null && by != HeadingKnownBy.None;
        double err = known ? Math.Abs(((c!.Heading - nose) % 360 + 540) % 360 - 180) : double.NaN;
        bool moving = Math.Abs(speedKmh) > 0.01;
        bool wayRight = known && (!moving || c!.IsReverse == (speedKmh < 0));
        bool right = known && err <= 30 && wayRight;
        LastErrDeg = err;
        LastRight = right;
        Row.KnownBy = by.ToString();

        if (_measuring && moving)
        {
            bool first = _moved < 1.0;
            _moved += step;
            if (first && _moved >= 1.0) { Row.At1mErrDeg = err; Row.At1mWayRight = wayRight; }
            if (!right) Row.RightFromM = double.NaN;
            else if (!_wasRight) Row.RightFromM = _moved;
            _wasRight = right;
        }
        return new StartReading(err, wayRight, by, right, c);
    }

    private const string Pgn253NotHeard = "HARNESS: a PGN 253 (wheel angle) was not heard by the app";

    /// <summary>The steer module's PGN 253 with the wheel angle, its switches as a module with none wired.</summary>
    private static byte[] Pgn253(double wheelDeg)
    {
        short a = (short)Math.Round(wheelDeg * 100);
        var m = new byte[] { 0x80, 0x81, 0x7E, 253, 8, (byte)(a & 0xFF), (byte)((a >> 8) & 0xFF), 0x0F, 0x27, 0xB8, 0x22, 0x03, 0, 0 };
        int sum = 0;
        for (int i = 2; i < m.Length - 1; i++) sum += m[i];
        m[^1] = (byte)sum;
        return m;
    }

    /// <summary>Stand for so many real seconds, the fixes coming.</summary>
    public async Task<StartReading> StandAsync(double seconds)
    {
        var sw = Stopwatch.StartNew();
        StartReading r;
        do { r = await FixAsync(0, 0, StandPaceMs); } while (sw.Elapsed.TotalSeconds < seconds);
        return r;
    }

    /// <summary>Stand at the start under test: what the app knows standing goes in the row, and
    /// the start is measured from the next move.</summary>
    public async Task<StartReading> StandAtStartAsync(double seconds)
    {
        var r = await StandAsync(seconds);
        Row.StandingErrDeg = r.ErrDeg;
        Row.StandingBy = r.By.ToString();
        BeginMeasure();
        return r;
    }

    /// <summary>The start under test begins here: the metres are counted from the next move.</summary>
    public void BeginMeasure()
    {
        _measuring = true;
        _moved = 0;
        _wasRight = false;
        Row.At1mErrDeg = double.NaN;
        Row.At1mWayRight = null;
        Row.RightFromM = double.NaN;
    }

    /// <summary>Stand until the heading is on the disk (a whole file: one that reads), six seconds at most.</summary>
    public async Task<bool> ParkAsync(bool whole = false)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 6)
        {
            await FixAsync(0, 0, StandPaceMs);
            if (!File.Exists(FilePath)) continue;
            if (!whole) return true;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(FilePath));
                if (!File.Exists(FilePath + ".new")) return true;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException) { }
        }
        return false;
    }

    /// <summary>The file gone within a second and a half (it is deleted off the GPS cycle's thread).
    /// No fix is sent meanwhile: standing still would be a stop, and a stop writes it again.</summary>
    public async Task<bool> FileGoneAsync()
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1500)
        {
            if (!File.Exists(FilePath)) return true;
            await Task.Delay(25);
        }
        return !File.Exists(FilePath);
    }

    /// <summary>Drive so many metres at this speed (negative: backing) with the hand's wheels at
    /// this angle (+ right), or until <paramref name="until"/> says so.</summary>
    public async Task<StartReading> DriveAsync(double metres, double speedKmh, double wheelsDeg, int paceMs = PaceMs, Func<StartReading, bool>? until = null)
    {
        _ev.Log(Drive.F($"# drive {metres:0.#} m at {speedKmh:0.#} km/h, wheels {wheelsDeg:0.#}°"));
        double driven = 0;
        StartReading r = default;
        for (int i = 0; i < 20000 && driven < metres; i++)
        {
            double e0 = Truth.E, n0 = Truth.N;
            r = await FixAsync(speedKmh, wheelsDeg, paceMs);
            driven += Math.Sqrt((Truth.E - e0) * (Truth.E - e0) + (Truth.N - n0) * (Truth.N - n0));
            if (until != null && until(r)) break;
        }
        return r;
    }

    // ------------------------------------------------------------------ what the app said

    /// <summary>What the operator was told since the last look (toasts); the faults go in <see cref="Faults"/>.</summary>
    public async Task<List<string>> SaidAsync()
    {
        var now = new List<string>(_saidNow);
        _saidNow.Clear();
        if (_rig == null) return now;
        await _rig.DrainAsync();
        Take(now);
        return now;
    }

    /// <summary>Has the app said, since the last <see cref="SaidAsync"/>, that the heading waits
    /// for AutoSteer to go off? Looked at between two fixes, without waiting for the host loop.</summary>
    public bool WaitingForAutoSteerSaid()
    {
        Take(_saidNow);
        return _saidNow.Any(m => m.EndsWith("It is turned round when AutoSteer goes off.", StringComparison.Ordinal));
    }

    private void Take(List<string> into)
    {
        if (_rig == null) return;
        foreach (var e in _rig.TakeEvents())
        {
            if (e.Kind == RigEventKind.Failure)
            {
                if (!Drive.Spoken(e)) continue;
                into.Add(e.Text);
                if (!Row.Said.Contains(e.Text)) Row.Said.Add(e.Text);
            }
            else if (e.Kind is RigEventKind.Exception or RigEventKind.Error or RigEventKind.Hang)
            {
                string line = e.ToString().Split('\n')[0].Trim();
                if (!Faults.Contains(line)) Faults.Add(line);
            }
        }
    }
}
