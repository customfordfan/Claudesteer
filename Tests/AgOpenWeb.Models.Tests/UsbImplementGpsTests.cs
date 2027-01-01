// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Text;
using AgOpenWeb.Models.GPS;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>TEMPORARY (Docs/USB_IMPLEMENT_GPS.md): plain u-blox lines to the board's sentences.</summary>
[TestFixture]
public class UsbImplementGpsTests
{
    private static string Line(string body)
    {
        int x = 0; foreach (char c in body) x ^= c;
        return "$" + body + "*" + x.ToString("X2", CultureInfo.InvariantCulture) + "\r\n";
    }

    private static string Gga(string time, double lat, double lon, double alt)
    {
        int d = (int)lat; double m = (lat - d) * 60; int dl = (int)lon; double ml = (lon - dl) * 60;
        return Line($"GNGGA,{time},{d:00}{m.ToString("00.0000000", CultureInfo.InvariantCulture)},N,{dl:000}{ml.ToString("00.0000000", CultureInfo.InvariantCulture)},E,4,12,0.8,{alt.ToString("0.000", CultureInfo.InvariantCulture)},M,47.0,M,1.0,0000");
    }

    [Test]
    public void A_plain_GGA_line_read_and_sent_on_as_PANDA_is_read_by_the_implement_parser()
    {
        Assert.That(UsbImplementGps.TryParseGga(Gga("123456.20", 52.5, 13.25, 40.123), out var g));
        Assert.That(g.Lat, Is.EqualTo(52.5).Within(1e-9));
        Assert.That(g.Quality, Is.EqualTo(4));
        string panda = UsbImplementGps.Panda(g, 2.0);
        Assert.That(ImplementGpsSentence.TryParse(Encoding.ASCII.GetBytes(panda), out var fix, out _), Is.True);
        Assert.That(fix.Latitude, Is.EqualTo(52.5).Within(1e-8));
        Assert.That(fix.Longitude, Is.EqualTo(13.25).Within(1e-8));
        Assert.That(fix.FixQuality, Is.EqualTo(4));
        Assert.That(double.IsNaN(fix.Roll), Is.True);
    }

    [Test]
    public void A_damaged_line_is_not_taken()
    {
        string bad = Gga("123456.20", 52.5, 13.25, 40).Replace("4,12", "4,13");
        Assert.That(UsbImplementGps.TryParseGga(bad, out _), Is.False);
        Assert.That(UsbImplementGps.TryParseGga("$GNGGA,1234", out _), Is.False);
    }

    private static byte[] RelPos(int headingE5, int lengthCm, int downCm, uint flags, uint tow)
    {
        var p = new byte[64];
        p[0] = 1;
        void W(int at, int v) { for (int i = 0; i < 4; i++) p[at + i] = (byte)(v >> (8 * i)); }
        W(4, (int)tow); W(16, downCm); W(20, lengthCm); W(24, headingE5); W(60, (int)flags);
        return p;
    }

    [Test]
    public void Two_receivers_give_the_boards_heading_plus_90_and_roll_from_the_down_part()
    {
        // the second receiver lies west of the first (bearing 270), so the implement faces north (270 + 90 = 0)
        // flags: gnssFixOK, diffSoln, relPosValid, carrier fixed (2 << 3), heading valid (0x100)
        uint ok = 1 | 2 | 4 | (2u << 3) | 0x100;
        Assert.That(UsbRelPos.TryParse(RelPos(27_000_000, 300, 5, ok, 36_000_000), out var r), Is.True);
        Assert.That(r.Valid, Is.True);
        Assert.That(Math.Min(r.HeadingDeg, 360 - r.HeadingDeg), Is.EqualTo(0).Within(0.001));
        Assert.That(r.BaselineCm, Is.EqualTo(300));
        Assert.That(r.RollDeg, Is.EqualTo(-Math.Asin(5.0 / 300) * 180 / Math.PI).Within(0.001));   // the second one lower: roll to its side
        Assert.That(r.TimeCs, Is.EqualTo((36_000_000 - 18_000) / 10));
        // float solution, or a flag missing: not used
        Assert.That(UsbRelPos.TryParse(RelPos(0, 300, 0, 1 | 2 | 4 | (1u << 3) | 0x100, 1), out var fl) && fl.Valid, Is.False);
        Assert.That(UsbRelPos.TryParse(RelPos(0, 300, 0, 1 | 2 | 4 | (2u << 3), 1), out var nh) && nh.Valid, Is.False);
    }

    [Test]
    public void A_PAOGI_with_heading_and_roll_is_read_by_the_implement_parser()
    {
        UsbImplementGps.TryParseGga(Gga("100000.00", 52.5, 13.25, 40), out var g);
        string s = UsbImplementGps.Paogi(g, 1.0, 123.4, -0.7);
        Assert.That(ImplementGpsSentence.TryParse(Encoding.ASCII.GetBytes(s), out var fix, out _), Is.True);
        Assert.That(fix.HasDualHeading, Is.True);
        Assert.That(fix.Heading, Is.EqualTo(123.4).Within(0.01));
        Assert.That(fix.Roll, Is.EqualTo(-0.7).Within(0.01));
        string none = UsbImplementGps.Paogi(g, 1.0, double.NaN, double.NaN);
        Assert.That(ImplementGpsSentence.TryParse(Encoding.ASCII.GetBytes(none), out var f2, out _), Is.True);
        Assert.That(double.IsNaN(f2.Heading), Is.True);
    }

    [Test]
    public void The_splitter_separates_NMEA_UBX_and_RTCM_in_pieces_and_drops_a_damaged_frame()
    {
        var rtcm = new byte[] { 0xD3, 0x00, 0x03, 1, 2, 3, 0, 0, 0 };
        int crc = UsbStreamSplitter.Crc24q(rtcm.AsSpan(0, 6));
        rtcm[6] = (byte)(crc >> 16); rtcm[7] = (byte)(crc >> 8); rtcm[8] = (byte)crc;
        var ubx = UsbUbxConfig.ValSet(new[] { (0x10780001u, 1u) });
        var bad = (byte[])rtcm.Clone(); bad[4] ^= 0xFF;
        var all = new System.Collections.Generic.List<byte>();
        all.AddRange(Encoding.ASCII.GetBytes(Gga("100000.00", 52.5, 13.25, 40)));
        all.AddRange(bad); all.AddRange(rtcm); all.AddRange(ubx);
        int nmea = 0, frames = 0, msgs = 0;
        var sp = new UsbStreamSplitter { Nmea = _ => nmea++, Ubx = (_, _, _) => frames++, Rtcm = m => { msgs++; Assert.That(m, Is.EqualTo(rtcm)); } };
        foreach (byte b in all) sp.Feed(new[] { b });   // one byte at a time
        Assert.That((nmea, frames, msgs), Is.EqualTo((1, 1, 1)));
        Assert.That(sp.Dropped, Is.GreaterThan(0));
    }

    [Test]
    public void A_setup_message_sizes_each_value_by_its_key_and_has_a_right_checksum()
    {
        var f = UsbUbxConfig.ValSet(new[] { (0x30210001u, 100u), (0x10780001u, 1u) });
        Assert.That(f[2..4], Is.EqualTo(new byte[] { 0x06, 0x8A }));
        Assert.That(f.Length, Is.EqualTo(8 + 4 + 4 + 2 + 4 + 1));
        var sp = new UsbStreamSplitter(); int n = 0; sp.Ubx = (_, _, _) => n++; sp.Feed(f);
        Assert.That(n, Is.EqualTo(1));
    }
}
