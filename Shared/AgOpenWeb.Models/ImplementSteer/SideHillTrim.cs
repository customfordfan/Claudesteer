// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// The steady miss on a straight side hill, taken back (fork only, 22 Dec 2026). Along a straight line on a steady side
/// slope the planner's model leaves the working point a few centimetres to one side. That miss grows with the slope, so
/// it is learned as a share of the tractor's side tilt (the sine of its roll, <see cref="Gain"/>), and the aim is shifted
/// by the gain times the tilt (<see cref="LinePreview.SideShift"/>).
/// <para>Made to touch nothing else: it learns and acts only where the line is straight (<see cref="Straightness"/>, a
/// bend is <see cref="AimTrim"/>'s) and the tilt is steady (<see cref="Follow"/>: a terrace's ridge or a slope that
/// changes is not a side hill), it learns only from a small, steady miss (a miss that swings or is large is the planner
/// still settling, as on a terrace), at half <see cref="AimTrim"/>'s pace, it moves the aim by at most
/// <see cref="CapM"/>, and only once a steady miss over <see cref="OnM"/> is measured: where today's steering is
/// already within the receivers' noise it changes nothing. On
/// level ground the tilt is under <see cref="MinTilt"/> and none of it runs. One thread: its owner's.</para>
/// </summary>
public sealed class SideHillTrim
{
    /// <summary>The roll is followed over this many metres of travel.</summary>
    public const double FollowMetres = 25;
    /// <summary>A tilt further than this (sine of the roll) from its followed value is not steady.</summary>
    public const double SteadyBand = 0.02;
    /// <summary>Under this tilt (sine of the roll: 1.5°) nothing is learned.</summary>
    public const double MinTilt = 0.026;
    /// <summary>A miss bigger than this is the planner still settling: not learned from.</summary>
    public const double MissGateM = 0.08;
    /// <summary>A miss changing faster than this (m/s) is a swing: not learned from.</summary>
    public const double MissRateGate = 0.01;
    /// <summary>A steady miss held over this many metres of travel is taken back whole.</summary>
    public const double IntegralMetres = 50;
    /// <summary>The largest gain (metres per unit of tilt).</summary>
    public const double MaxGain = 2;
    /// <summary>The most the aim is shifted, metres.</summary>
    public const double CapM = 0.08;
    /// <summary>The line is straight where its curvature stays under 1/2000 (full) to 1/500 (none) within 20 m.</summary>
    public const double StraightFull = 1.0 / 2000, StraightNone = 1.0 / 500;
    /// <summary>Learned only where the line is at least this straight and the tilt this steady.</summary>
    public const double LearnWeight = 0.9;

    /// <summary>The trim acts only once the miss it would take back, averaged over ~100 m of steady straight line, is
    /// over <see cref="OnM"/> (1 cm, above the receivers' noise); it stops again under <see cref="OffM"/>.</summary>
    public const double OnM = 0.01;
    /// <summary>See <see cref="OnM"/>.</summary>
    public const double OffM = 0.005;
    private double _avgRaw;
    private double _lastShift;
    /// <summary>True while the trim acts.</summary>
    public bool Active { get; private set; }

    private double _tiltFollowed = double.NaN;

    /// <summary>Metres of aim per unit of tilt, learned.</summary>
    public double Gain { get; private set; }

    public void Reset() { Gain = 0; _tiltFollowed = double.NaN; _avgRaw = 0; Active = false; _lastShift = 0; }

    /// <summary>How straight the line is (1 straight, 0 bent) from its largest curvature within 20 m.</summary>
    public static double Straightness(double maxCurvature) =>
        Math.Clamp((StraightNone - Math.Abs(maxCurvature)) / (StraightNone - StraightFull), 0, 1);

    /// <summary>Follows <paramref name="tilt"/> over <see cref="FollowMetres"/>; returns the followed tilt and how
    /// steady the tilt is (1 steady, 0 not).</summary>
    public (double Tilt, double Steady) Follow(double tilt, double speedMs, double dt)
    {
        if (!double.IsFinite(tilt)) return (0, 0);
        if (!double.IsFinite(_tiltFollowed)) _tiltFollowed = tilt;
        else if (dt > 0) _tiltFollowed += Math.Min(1, Math.Max(speedMs, 0) * dt / FollowMetres) * (tilt - _tiltFollowed);
        return (_tiltFollowed, Math.Clamp(1 - Math.Abs(tilt - _tiltFollowed) / SteadyBand, 0, 1));
    }

    /// <summary>One fix: <paramref name="miss"/> the working point's distance right of its target, <paramref name="tilt"/>
    /// the followed tilt, <paramref name="weight"/> straightness times steadiness, <paramref name="missRate"/> the
    /// miss's change (m/s).</summary>
    public void Update(double miss, double tilt, double weight, double dt, double speedMs, double missRate)
    {
        if (!(dt > 0) || dt > 1 || speedMs < 0.5 || !double.IsFinite(miss) || Math.Abs(miss) > MissGateM) return;
        if (Math.Abs(tilt) <= MinTilt || weight < LearnWeight || Math.Abs(missRate) >= MissRateGate) return;
        double rate = speedMs * dt / IntegralMetres * Math.Min(1, tilt * tilt / (0.1 * 0.1));
        Gain = Math.Clamp(Gain - miss / tilt * rate, -MaxGain, MaxGain);
        _avgRaw += Math.Min(1, speedMs * dt / 100) * ((miss - _lastShift) - _avgRaw);
        if (Math.Abs(_avgRaw) > OnM) Active = true; else if (Math.Abs(_avgRaw) < OffM) Active = false;
    }

    /// <summary>The shift of the aim, metres right of its target.</summary>
    public double Shift(double tilt, double weight)
    {
        if (!Active) return _lastShift = 0;
        double raw = Math.Clamp(Gain * tilt * weight, -CapM, CapM);
        return _lastShift = Math.Sign(raw) * Math.Abs(raw);
    }
}
