// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// Soft spots on a slope (a sandy strip across a terraced side hill): ground where the tractor's rear axle slides
/// clearly more, downhill, than on the ground before it. How much more an implement slides there than the tractor takes
/// some 30 s of replays to learn (<see cref="MemoryGainLearner"/>); the first strip of a field is crossed long before, and
/// a trailed implement comes onto it a hitch length behind the tractor with nothing told of it (the drawbar planter on
/// the SW Iowa terraces at 12 mph: 15.8 cm off at its 95th percentile, nearly all of it at the strip).
///
/// <para>So a strong reading is used at once. The slip is read over <see cref="WindowM"/> metres of travel, less its slow
/// part, and counts only when it is past what a receiver's noise and a line's own wander read
/// (<see cref="NothingUnderRad"/>, whole from <see cref="WholeFromRad"/>), on a path nearly straight
/// (<see cref="StraightUnder"/>) and downhill: soft ground on a slope lets the tractor slide down, never up. It is kept
/// where it was (<see cref="Memory"/>) and given to the implement with a gain that starts at <see cref="Gain"/> and is
/// learned from there, less where the line ahead bends (<see cref="BendShare"/>). Beside such ground the live biases are followed quicker too
/// (<see cref="QuickShare"/>): the tractor's rear bias walks <see cref="QuickWalk"/> times as fast in the estimator and
/// the plan smooths its biases over <see cref="QuickSeconds"/>.</para>
///
/// <para><b>Never while the tractor swings.</b> A tractor swinging from side to side across its line reads a strong slip
/// downhill, then one uphill; quick biases would feed that swing (the tow-between seeder on the terraces at 6 mph went
/// from 11 to 18 cm off). A strong reading uphill that lasts (<see cref="SwingLastsM"/>) is no soft spot: for
/// <see cref="CalmM"/> metres after one the biases are followed as everywhere else, and for <see cref="SwingingCalmM"/> once it has swung back uphill
/// <see cref="SwingsToTell"/> times (one swing or two come with the sand itself).</para>
///
/// <para>Every number here comes from the slide simulator, none from a tractor. Nothing allocated per fix (a tile of the
/// memory the first time new ground is driven). One thread: its owner's (<see cref="GroundLearning"/>).</para>
/// </summary>
public sealed class SoftSpots
{
    /// <summary>The way the slip is read over (metres), never over less than 0.3 s nor more than 2 s: half of
    /// <see cref="TractorSlipReader"/>'s second at 12 mph.</summary>
    public const double WindowM = 2.7;
    /// <summary>An extra slip under this is none (radians, 0.29°).</summary>
    public const double NothingUnderRad = 0.005;
    /// <summary>An extra slip from this on counts whole, and uphill is a swing (radians, 0.52°).</summary>
    public const double WholeFromRad = 0.009;
    /// <summary>On a path that bends more than this nothing is read as soft (1/m, an 80 m curve).</summary>
    public const double StraightUnder = 0.0125;
    /// <summary>How much more a trailed implement slides there than the tractor, until learned: between what the slide
    /// simulator's implements do (2 to 3).</summary>
    public const double Gain = 2.5;
    /// <summary>A line ahead that bends this much is given nothing (1/m, a 50 m curve), one of half of it all: in a curve
    /// the implement's slip is the curve's.</summary>
    public const double BendNothingFrom = 0.02;
    /// <summary>A soft spot lasts this far past its last strong reading (metres).</summary>
    public const double LastsM = 20;
    /// <summary>After a strong reading uphill the biases are not followed quicker for this far (metres).</summary>
    public const double CalmM = 30;
    /// <summary>...and for this far while it goes on swinging (metres).</summary>
    public const double SwingingCalmM = 60;
    /// <summary>Strong readings uphill, each after one downhill and within the calm of the last, that tell a swing.</summary>
    public const int SwingsToTell = 3;
    /// <summary>A reading over less than a second (over 6 mph) is rougher: a strong one uphill tells a swing only once it
    /// has gone on this far for each second less (metres: 1.4 m at 12 mph, a single reading up to 6 mph). A lone reading
    /// just before the sand kept the biases from being followed quicker on it.</summary>
    public const double SwingLastsM = 2.8;
    /// <summary>The estimator's tractor rear bias walks this many times as fast beside a soft spot.</summary>
    public const double QuickWalk = 5;
    /// <summary>The plan's biases are smoothed over no more than this beside a soft spot (seconds).</summary>
    public const double QuickSeconds = 0.3;
    /// <summary>The slow part is the plain mean of its first seconds, then moved by no more than
    /// <see cref="NothingUnderRad"/> a reading, so a soft spot stays out of it.</summary>
    private const double StartSeconds = 5;

    private readonly TractorSlipReader _reader = new();
    private double _slow, _readFor, _way, _seenAt = double.NegativeInfinity, _uphillAt = double.NegativeInfinity;
    private double _uphillFor;
    private int _swings;
    private bool _wentDownhill;

    /// <summary>The soft ground read, kept where it was.</summary>
    public SlipMemory Memory { get; } = new();

    /// <summary>How much of <see cref="Gain"/> the line ahead leaves: 1 straight, 0 in a bend.</summary>
    public double BendShare { get; private set; } = 1;

    private double Calm => _swings < SwingsToTell ? CalmM : SwingingCalmM;

    /// <summary>How far the biases are followed quicker now (0 as everywhere, 1 beside a soft spot).</summary>
    public double QuickShare => _way - _seenAt < LastsM && _way - _uphillAt > Calm ? BendShare : 0;

    /// <summary>What an extra slip counts as: nothing under <see cref="NothingUnderRad"/>, itself from
    /// <see cref="WholeFromRad"/> on.</summary>
    public static double Strong(double extraRad) =>
        extraRad * Math.Clamp((Math.Abs(extraRad) - NothingUnderRad) / (WholeFromRad - NothingUnderRad), 0, 1);

    public void Clear()
    {
        Memory.Clear();
        _reader.Reset();
        _slow = 0; _readFor = 0; _way = 0; BendShare = 1;
        _seenAt = _uphillAt = double.NegativeInfinity;
        _swings = 0; _wentDownhill = false; _uphillFor = 0;
    }

    /// <summary>A tractor fix, as <see cref="GroundLearning.AddTractor"/>'s, <paramref name="dt"/> seconds after the one
    /// before. <paramref name="taken"/>: the fix good enough and the wheels off their lock. <paramref name="curvature"/>:
    /// the path's as last read over a second (NaN: this reading's own). <paramref name="joint"/>: the angle from the body
    /// behind to the tractor (radians).</summary>
    public void Add(double t, double e, double n, double headingRad, double rollDeg, double pitchDeg, double speed,
        bool taken, SlipCoefficients tractor, double learnsFrom, double dt, double curvature,
        double joint = 0)
    {
        if (speed > 0) _way += speed * dt;
        _reader.WindowSeconds = Math.Clamp(WindowM / Math.Max(0.1, speed), 0.3, 2);
        if (!_reader.Add(t, e, n, headingRad, rollDeg, pitchDeg, speed, out var rd) || !taken || !(rd.T >= learnsFrom)) return;
        double k = double.IsFinite(curvature) ? curvature : rd.Curvature;
        double extra = rd.SlipRad - tractor.Rate * k - tractor.PullSlip(joint, rd.PitchDeg) - tractor.Slip(rd.RollDeg, rd.PitchDeg, rd.Speed, k) - _slow;
        if (!double.IsFinite(extra)) return;
        if (dt > 0)
        {
            _readFor += dt;
            double step = _readFor < StartSeconds ? extra : Math.Clamp(extra, -NothingUnderRad, NothingUnderRad);
            _slow += step * Math.Min(1, dt / Math.Min(GroundLearning.BaselineSeconds, _readFor));
        }
        double soft = Math.Abs(k) > StraightUnder ? 0 : Strong(extra);
        bool uphill = extra * rd.RollDeg < 0;
        if (uphill) soft = 0;
        if (!uphill || Math.Abs(extra) <= WholeFromRad) _uphillFor = 0;
        else _uphillFor += speed * dt;
        if (Math.Abs(extra) > WholeFromRad && (!uphill || _uphillFor >= SwingLastsM * (1 - _reader.WindowSeconds))) Swing(uphill);
        if (soft != 0) _seenAt = _way;
        Memory.Add(rd.E, rd.N, rd.HeadingRad, soft, rd.T);
    }

    /// <summary>A strong reading: one uphill starts the calm again, and counts as a swing after one downhill.</summary>
    private void Swing(bool uphill)
    {
        if (!uphill) { _wentDownhill = true; return; }
        if (_way - _uphillAt > Calm) _swings = 0;
        else if (_wentDownhill) _swings++;
        _wentDownhill = false;
        _uphillAt = _way;
    }

    /// <summary>The line ahead, for <see cref="BendShare"/>.</summary>
    public void LookAhead(LinePreview line)
    {
        double most = 0;
        for (int i = 0; i < line.Count; i++) most = Math.Max(most, Math.Abs(line.Curvature(i)));
        BendShare = 1 - Math.Clamp(2 * most / BendNothingFrom - 1, 0, 1);
    }
}
