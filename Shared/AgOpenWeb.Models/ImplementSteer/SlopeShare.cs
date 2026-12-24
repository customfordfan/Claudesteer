// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// How much of a slip bias is the hill's. A bias is what the ground does beyond physics, read along one pass; after a
/// U-turn the hill leans the other way, and the part the hill makes pulls to the other side, while the part of the
/// machine itself (an implement that pulls to one side, an antenna measured a little off) stays. The two are told apart
/// as they come: the bias is fitted as a part that stays plus a part for each degree of roll, starting from what each
/// is likely to be, so on level ground a bias is taken as the machine's and on a hillside most of it as the hill's, and
/// after a pass each way they are known. On a gentle slope one pass does not tell the two: the bias after the first turn
/// is then near none. Used only where the biases are held (<see cref="ChainEstimator.OnPlannedPath"/>).
///
/// <para>One thread (its caller's); nothing allocated.</para>
/// </summary>
public struct SlopeShare
{
    /// <summary>What the machine's own part is likely to be, degrees of slip (standard deviation). Simulator-only value.</summary>
    public const double OwnDeg = 0.3;
    /// <summary>What the hill's part is likely to be, degrees of slip for each degree of roll. Simulator-only value.</summary>
    public const double PerRollDeg = 0.2;
    /// <summary>How well a second of a bias tells the two, degrees: loosely, as a bias swings for seconds at a time with
    /// the soil and the receivers. At 0.5 one pass's swings told an axle's from the implement's, one was moved with the
    /// hill and the other not, and the drill ran 1.4 cm further off after a turn on rolling ground. Simulator-only
    /// value.</summary>
    public const double ReadingDeg = 2;
    /// <summary>How fast either may change unseen, a share of what it is likely to be per √second (another field, soil
    /// drying out over the hours). Simulator-only value.</summary>
    public const double WalkShare = 0.02;

    // the part that stays and the part per degree of roll, in the bias's own unit, and their uncertainty
    private double _own, _perDeg, _pOwn, _pBoth, _pPer, _unit;

    /// <summary>Starts again. <paramref name="unit"/>: one degree of slip in the bias's unit.</summary>
    public void Reset(double unit)
    {
        _unit = unit;
        _own = _perDeg = _pBoth = 0;
        _pOwn = OwnDeg * OwnDeg;
        _pPer = PerRollDeg * PerRollDeg;
    }

    /// <summary>A bias read for <paramref name="dt"/> seconds at a roll (degrees).</summary>
    public void Add(double bias, double rollDeg, double dt)
    {
        if (!(dt > 0) || !double.IsFinite(bias) || !double.IsFinite(rollDeg)) return;
        dt = Math.Min(dt, 1);
        double walk = WalkShare * WalkShare * dt;
        // never less sure than at the start
        _pOwn = Math.Min(_pOwn + walk * OwnDeg * OwnDeg, OwnDeg * OwnDeg);
        _pPer = Math.Min(_pPer + walk * PerRollDeg * PerRollDeg, PerRollDeg * PerRollDeg);
        double gOwn = _pOwn + _pBoth * rollDeg, gPer = _pBoth + _pPer * rollDeg;
        double s = gOwn + gPer * rollDeg + ReadingDeg * ReadingDeg / dt;
        double miss = bias / _unit - _own - _perDeg * rollDeg;
        _own += gOwn / s * miss;
        _perDeg += gPer / s * miss;
        _pOwn -= gOwn * gOwn / s;
        _pPer -= gPer * gPer / s;
        _pBoth -= gOwn * gPer / s;
    }

    /// <summary>The hill's part for each degree of roll, in the bias's unit.</summary>
    public readonly double PerDegree => _perDeg * _unit;
}
