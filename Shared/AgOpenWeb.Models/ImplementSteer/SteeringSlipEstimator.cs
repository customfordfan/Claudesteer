// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// The tractor's steering slip η: does it turn as much as its wheels say? The measured yaw rate (the IMU's or the dual
/// antennas') against what the measured wheel angle (the sensor's, never the command, so a slow valve is not taken for
/// loose ground) gives on the kinematic bicycle: η = r / (v tan δ / L). 1 turns as the wheels say; 0.8 a fifth less
/// (loose ground). The tractor's yaw answers its wheels over the tyres' relaxation length, so the wheels' yaw is taken
/// late by as much (<see cref="YawLagMetres"/> of travel, a first-order lag) and a turn being steered into or out of
/// reads as a steady one: the wheels need not be held, and a tractor steered all the time (the implement planner's)
/// is read too. Read where the lagged wheels ask at least <see cref="MinKinematicYawDegS"/> and the tractor turns that
/// fast, at <see cref="MinSpeed"/> or faster (on a side hill the wheels hold a straight line turned a little uphill,
/// and that is no steering slip), as a regression over <see cref="SmoothSeconds"/> of the receiver's own time (the
/// sum of yaw times wheels' yaw over the sum of the wheels' yaw squared: a big turn counts more than a small one, whose
/// noise is more of it). Held on straights. One thread (its caller's); nothing allocated.
/// </summary>
public sealed class SteeringSlipEstimator
{
    /// <summary>A turn slower than this, by the wheels, is not read (the yaw rate's noise would be most of it).</summary>
    public const double MinKinematicYawDegS = 1.5;
    public const double MinSpeed = 0.5;
    /// <summary>The smoothing's time constant. Simulator-only value.</summary>
    public const double SmoothSeconds = 1.5;
    /// <summary>A reading outside these is no reading (a wheel angle sensor gone wrong is reported elsewhere).</summary>
    public const double MinEta = 0.3, MaxEta = 1.5;
    /// <summary>A gap longer than this between two readings starts the smoothing afresh from the value held.</summary>
    public const double MaxGapSeconds = 1.0;

    /// <summary>How far the tractor goes before its yaw answers its wheels (the tyres' relaxation length).
    /// Simulator-only value.</summary>
    public const double YawLagMetres = 0.6;

    /// <summary>Off its line (<see cref="OnLine"/>), no reading is taken where the wheels ask this share more or less than
    /// the lagged yaw: in a turn being steered into or out of the lag is the tyres' only, and what is read is the lag's
    /// error. Simulator-only value.</summary>
    public const double TransitionShare = 0.1;

    /// <summary>On its line a reading counts half where the wheels ask this share more or less than the lagged yaw: there
    /// they move most of the time, and left out too little of a bend was left to read. Simulator-only value.</summary>
    public const double HalfAtShareOnLine = 0.25;

    /// <summary>Off its line, no reading is taken where the turn pushes the tractor sideways harder than this (m/s²): the
    /// tyres give way in a hard, fast turn on any ground (η 0.77 in a headland turn at 14 km/h), and held on the pass
    /// after it the planner asked the wheels for a quarter too much. On a curve that is its line it is read however hard
    /// (<see cref="OnLine"/>): the planner needs it there, and without it a 25 m S-curve at 12 mph had the tow-between
    /// seeder's worst moments 21 cm off, not 16. Simulator-only value.</summary>
    public const double MaxSideAcceleration = 0.7;

    /// <summary>What the 1 it starts from counts for, in the wheels' yaw squared times seconds ((°/s)²·s): the tenths of a
    /// second a tractor joining a pass turns at 2°/s weigh little against it, a turn at 10°/s outweighs it in a twentieth
    /// of a second. Counted for nothing, a drill's tractor read η 1.13 from such moments, and wove 7 cm off a straight
    /// 150 m on. Nothing once a curve that is its line has been read: with it, round a 40 m terrace curve at 12 mph the
    /// tow-between seeder's worst moments were 10 cm off, not 7.6. Simulator-only value.</summary>
    public const double FirstWeight = 5;

    /// <summary>The 1 it starts from counts for less with every reading, and for nothing once this much has been read (the
    /// same measure; a second or two of a slow turn): it is no reading, and kept it left η 6.6 % off after 2 s of a turn
    /// in sand. Simulator-only value.</summary>
    public const double FirstGoneAfter = 20;

    private double _lastT = double.NaN, _kinLag = double.NaN, _sumYK, _sumKK, _read;
    private double _readSeconds;
    private bool _readOnLine;

    /// <summary>The steering slip: 1 until the first readable turn, then the last one's, held on straights.</summary>
    public double Eta { get; private set; } = 1.0;

    /// <summary>The implement is steered on its line, set each fix by the estimator: a turn read then is a curve of the line
    /// itself. Otherwise the turn is a U-turn, one by hand or the way onto a line and its first metres, which says little of the pass after
    /// it, and is read with more care (<see cref="TransitionShare"/>, <see cref="MaxSideAcceleration"/>,
    /// <see cref="FirstWeight"/>).</summary>
    public bool OnLine { get; set; }

    /// <summary>Whether the last fix was read (a turn), not held.</summary>
    public bool Measuring { get; private set; }

    /// <summary>Seconds of readable turns so far.</summary>
    public double SecondsRead => _readSeconds;

    public void Reset()
    {
        Eta = 1.0;
        Measuring = false;
        _lastT = _kinLag = double.NaN;
        _sumYK = _sumKK = _read = 0;
        _readSeconds = 0;
        _readOnLine = false;
    }

    /// <summary>One tractor fix: its receiver time (s), speed (m/s), the wheel angle sensor's reading (degrees, NaN with
    /// none), the measured yaw rate (degrees a second, + right) and the wheelbase.</summary>
    public void Add(double t, double speed, double wheelDeg, double yawRateDegS, double wheelbase)
    {
        double dt = t - _lastT;
        bool gap = !(dt > 0) || dt > MaxGapSeconds;
        _lastT = t;
        Measuring = false;
        if (!double.IsFinite(wheelDeg) || !double.IsFinite(speed) || !(wheelbase > 0) || speed < MinSpeed)
        {
            _kinLag = double.NaN;
            return;
        }
        // the yaw the wheels ask for, taken late as the tractor's yaw answers them
        double kin = speed * Math.Tan(wheelDeg * Math.PI / 180) / wheelbase * 180 / Math.PI;
        if (gap || !double.IsFinite(_kinLag)) _kinLag = kin;
        else _kinLag += (kin - _kinLag) * (1 - Math.Exp(-dt * speed / YawLagMetres));
        if (!double.IsFinite(yawRateDegS)) return;
        // the tractor turning too, not only its wheels: on a side hill the wheels hold a straight line turned uphill
        // (the front axle crabs), and that is no steering slip
        if (Math.Abs(_kinLag) < MinKinematicYawDegS || Math.Abs(yawRateDegS) < MinKinematicYawDegS) return;
        // nor, off its line, a turn being steered into or out of, or one hard enough for the tyres to give way
        double moving = Math.Abs(kin - _kinLag) / Math.Abs(_kinLag);
        if (!OnLine && (moving > TransitionShare || speed * Math.Abs(yawRateDegS) * Math.PI / 180 > MaxSideAcceleration)) return;
        double ratio = yawRateDegS / _kinLag;
        if (!(ratio >= MinEta && ratio <= MaxEta)) return;
        Measuring = true;
        if (gap) dt = 0.1;
        _readSeconds += dt;
        double reading = _kinLag * _kinLag * dt;
        if (OnLine)
        {
            // the less the wheels have moved within the lag the surer the reading
            double share = moving / HalfAtShareOnLine;
            reading /= 1 + share * share;
            _readOnLine = true;
        }
        _read += reading;
        // the first seconds of reading are their sums, then a time constant; the 1 it starts from gives way to them
        double keep = _readSeconds <= SmoothSeconds ? 1 : Math.Exp(-dt / SmoothSeconds);
        _sumYK = _sumYK * keep + ratio * reading;
        _sumKK = _sumKK * keep + reading;
        double first = _readOnLine ? 0 : FirstWeight * Math.Max(0, 1 - _read / FirstGoneAfter);
        Eta = (first + _sumYK) / (first + _sumKK);   // a mean of values within MinEta and MaxEta, so it stays there
    }
}
