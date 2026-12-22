// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.ImplementSteer;

/// <summary>
/// The ground where the terrain map has been checked on this job: only there does the map preview use what the map says
/// lies ahead. A map is a record of the ground as it was logged; where the ground was changed since (a stretch regraded, a
/// terrace rebuilt) nothing tells before the tractor stands on it, and coming to it the plan was made for the ground the
/// map promised: worse than no map. So a pass is steered with no map ahead until the pass beside it has been driven with
/// the tractor's own roll and pitch agreeing with the map (<see cref="MapPreviewTrust"/>): the ground
/// <see cref="AcrossM"/> either side of where it drove is then checked. Where a later look disagrees the ground is
/// unchecked again: the last look counts.
///
/// <para>Kept on cells of <see cref="CellM"/> for as long as the job goes on, never saved: another day checks again, which
/// costs the first pass's preview only. One thread (the GPS cycle's). Allocates one small tile for each 64 m square come to.</para>
/// </summary>
public sealed class CheckedGround
{
    public const double CellM = 2.0;
    /// <summary>How far either side of the tractor's way a look counts, metres: the pass beside it, up to a 60 ft
    /// implement's.</summary>
    public const double AcrossM = 20.0;
    /// <summary>Turning tighter than this radius, metres, nothing is checked: the ground either side sweeps round, over
    /// ground ahead the tractor has not been near.</summary>
    public const double MinRadiusM = 15.0;
    /// <summary>The trust (<see cref="MapPreviewTrust.Trust"/>) from which a look agrees.</summary>
    public const double AgreesFrom = 0.5;

    private const int Bits = 5, Size = 1 << Bits;
    private readonly Dictionary<long, uint[]> _tiles = new();
    private double _lastE = double.NaN, _lastN, _lastHeading;

    /// <summary>Cells checked now.</summary>
    public int Cells { get; private set; }

    public void Clear()
    {
        _tiles.Clear();
        Cells = 0;
        _lastE = double.NaN;
    }

    /// <summary>One fix: the middle of the tractor (the map's frame), its heading, and whether the map agrees with it
    /// there. Looked at once for each half cell driven.</summary>
    public void Look(double e, double n, double headingRad, bool agrees)
    {
        if (!double.IsFinite(e) || !double.IsFinite(n) || !double.IsFinite(headingRad)) return;
        double de = e - _lastE, dn = n - _lastN, ds = Math.Sqrt(de * de + dn * dn);
        bool first = double.IsNaN(_lastE);
        if (!first && ds < CellM / 2) return;
        double turned = first ? 0 : Math.Abs(Math.IEEERemainder(headingRad - _lastHeading, 2 * Math.PI));
        _lastE = e; _lastN = n; _lastHeading = headingRad;
        if (first || ds > 5) return;
        // what disagrees is taken back however the tractor turns; only what agrees needs a pass driven along it
        if (agrees && turned * MinRadiusM > ds) return;
        double re = Math.Cos(headingRad), rn = -Math.Sin(headingRad);
        for (double x = -AcrossM; x <= AcrossM; x += CellM / 2) Set(e + re * x, n + rn * x, agrees);
    }

    /// <summary>The map has been checked at the point.</summary>
    public bool Contains(double e, double n)
    {
        int i = Index(e), j = Index(n);
        return _tiles.TryGetValue(Key(i, j), out var t) && (t[j & (Size - 1)] >> (i & (Size - 1)) & 1) != 0;
    }

    private void Set(double e, double n, bool on)
    {
        int i = Index(e), j = Index(n);
        long key = Key(i, j);
        if (!_tiles.TryGetValue(key, out var t))
        {
            if (!on) return;
            _tiles[key] = t = new uint[Size];
        }
        ref uint row = ref t[j & (Size - 1)];
        uint bit = 1u << (i & (Size - 1));
        if ((row & bit) != 0 == on) return;
        row ^= bit;
        Cells += on ? 1 : -1;
    }

    private static int Index(double metres) => (int)Math.Floor(metres / CellM);

    private static long Key(int i, int j) => TerrainSurface.CellKey(i >> Bits, j >> Bits);
}
