// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models.GPS;

/// <summary>
/// Forwards or reverse told by a bend (fork only): with the wheels turned to the right a vehicle going forwards turns
/// right, and one going backwards turns left. The wheel angle is the one AutoSteer steers by (+ = right, whatever wheels
/// steer: a rig that steers has it the right way round), the turn is the heading's own change, which follows the body
/// whichever way it moves, so a heading that is the wrong way round (the first metres taken as forwards when they were a
/// reverse) turns as the right one does. Only the side counts, not how far: a wheel angle a few degrees out (a wheel IMU
/// as the sensor, a zero not yet learned) changes nothing, as the wheels are at 10° or more and the vehicle turns 20°.
/// The heading must turn about as much as the wheels say (between <see cref="MinRateShare"/> and
/// <see cref="MaxRateShare"/> times tan(wheels) / wheelbase per metre), so a wheel sensor that reads nothing like the
/// wheels, or a heading's noise on a straight, says nothing: a zero would have to be more than 14° out to read a turn
/// to one side as a turn to the other. Pure; fed once a fix on the GPS cycle's thread.
/// </summary>
public sealed class BendDirection
{
    /// <summary>The wheels must be turned at least this far to one side for the turn to count, degrees: a turn in a
    /// yard or at a headland, not a gentle bend of a line.</summary>
    public const double MinWheelDeg = 10;

    /// <summary>The vehicle must turn this much with its wheels turned before it says, degrees.</summary>
    public const double TurnToDecideDeg = 20;

    /// <summary>This share of the turn must be to the side the wheels say (forwards) or to the other (reverse).</summary>
    public const double Agreement = 0.8;

    /// <summary>Slower than this is standing, km/h: the way may change, so the turn is measured again.</summary>
    public const double MinSpeedKmh = 1.0;

    /// <summary>A step between two fixes longer than this (a jump, another plane), metres, starts again.</summary>
    public const double MaxStepM = 2.0;

    /// <summary>A heading's turn between two fixes wider than this is no turn driven (the heading turned round, set
    /// anew), radians: it starts again.</summary>
    public const double MaxTurnStepRad = 1.0;

    /// <summary>The turn must be at least this share of what the wheels say (tan(wheels) / wheelbase per metre).</summary>
    public const double MinRateShare = 0.4;

    /// <summary>... and at most this many times it.</summary>
    public const double MaxRateShare = 2.5;

    /// <summary>What a bend said.</summary>
    public enum Way : byte
    {
        /// <summary>Nothing (yet).</summary>
        None = 0,
        /// <summary>The vehicle turned to the side its wheels are turned to: forwards.</summary>
        Forwards = 1,
        /// <summary>To the other side: backwards.</summary>
        Reverse = 2,
    }

    private bool _has;
    private double _e, _n, _heading;
    private double _signed, _turned, _expected;

    /// <summary>How far the vehicle has turned with its wheels turned since it last said, degrees (for the log).</summary>
    public double TurnedDeg => _turned * 180 / Math.PI;

    /// <summary>
    /// One fix: the antenna's place (metres in the local plane), the heading (radians, clockwise from north), the wheel
    /// angle (degrees, + = right; no number when none is heard), the speed (km/h, any sign) and the wheelbase (m). Says
    /// <see cref="Way.Forwards"/> or <see cref="Way.Reverse"/> once the vehicle has turned
    /// <see cref="TurnToDecideDeg"/> with its wheels turned, else <see cref="Way.None"/>; after saying (or finding the
    /// turn did not agree) it starts measuring the next bend.
    /// </summary>
    public Way Add(double easting, double northing, double headingRad, double wheelDeg, double speedKmh, double wheelbase)
    {
        if (!double.IsFinite(easting) || !double.IsFinite(northing) || !double.IsFinite(headingRad)
            || !(Math.Abs(speedKmh) >= MinSpeedKmh))
        {
            Clear();
            return Way.None;
        }
        if (!_has)
        {
            Keep(easting, northing, headingRad);
            return Way.None;
        }
        double de = easting - _e, dn = northing - _n;
        double step = Math.Sqrt(de * de + dn * dn);
        double turn = Turn(_heading, headingRad);
        if (!(step <= MaxStepM) || Math.Abs(turn) > MaxTurnStepRad)
        {
            Clear();
            Keep(easting, northing, headingRad);
            return Way.None;
        }
        Keep(easting, northing, headingRad);
        if (!double.IsFinite(wheelDeg) || Math.Abs(wheelDeg) < MinWheelDeg || Math.Abs(wheelDeg) >= 80
            || !(wheelbase > 0) || !double.IsFinite(wheelbase))
            return Way.None;

        _signed += Math.Sign(wheelDeg) * turn;
        _turned += Math.Abs(turn);
        _expected += Math.Abs(Math.Tan(wheelDeg * Math.PI / 180)) / wheelbase * step;
        if (_turned < TurnToDecideDeg * Math.PI / 180) return Way.None;

        bool asMuch = _turned >= MinRateShare * _expected && _turned <= MaxRateShare * _expected;
        var way = !asMuch ? Way.None
            : _signed >= Agreement * _turned ? Way.Forwards
            : _signed <= -Agreement * _turned ? Way.Reverse
            : Way.None;
        _signed = _turned = _expected = 0;
        return way;
    }

    /// <summary>Forget the bend measured so far (a stop, the way changed, the heading set anew).</summary>
    public void Clear()
    {
        _has = false;
        _signed = _turned = _expected = 0;
    }

    private void Keep(double e, double n, double heading)
    {
        _e = e; _n = n; _heading = heading; _has = true;
    }

    /// <summary>The turn from heading <paramref name="from"/> to <paramref name="to"/>, radians within ±π.</summary>
    private static double Turn(double from, double to)
    {
        double d = (to - from) % (2 * Math.PI);
        if (d > Math.PI) d -= 2 * Math.PI;
        else if (d < -Math.PI) d += 2 * Math.PI;
        return d;
    }
}
