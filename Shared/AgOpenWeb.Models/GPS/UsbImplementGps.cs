// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Text;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Models.GPS;

// TEMPORARY (Docs/USB_IMPLEMENT_GPS.md): one or two plain u-blox receivers on USB as the implement's GPS, for testing.
// Delete this file with the rest (the list is in that doc).

/// <summary>A position read from a plain GGA line.</summary>
public readonly record struct UsbGga(int TimeCs, double Lat, double Lon, int Quality, int Sats, double Hdop, double Alt, double AgeS);

/// <summary>Reads the plain lines a u-blox prints, and builds the board's sentences from them (<c>$PANDA</c> for one
/// receiver, <c>$PAOGI</c> for two).</summary>
public static class UsbImplementGps
{
    /// <summary>Whole line with a right checksum (or none). Returns the text between $ and *.</summary>
    public static bool TryBody(string line, out string body)
    {
        body = "";
        line = line.Trim();
        if (line.Length < 8 || line[0] != '$') return false;
        int star = line.IndexOf('*');
        if (star < 0) { body = line[1..]; return false; }   // no checksum: a half line, not taken
        body = line[1..star];
        if (line.Length < star + 3) return false;
        if (!byte.TryParse(line.AsSpan(star + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var sum)) return false;
        int x = 0;
        foreach (char c in body) x ^= c;
        return x == sum;
    }

    /// <summary>A GGA line (any talker). False for any other line, a bad checksum or no position.</summary>
    public static bool TryParseGga(string line, out UsbGga gga)
    {
        gga = default;
        if (!TryBody(line, out var body)) return false;
        var f = body.Split(',');
        if (f.Length < 11 || f[0].Length != 5 || !f[0].EndsWith("GGA", StringComparison.Ordinal)) return false;
        int time = Time(f[1]);
        double lat = LatLon(f[2], 2), lon = LatLon(f[4], 3);
        if (time < 0 || double.IsNaN(lat) || double.IsNaN(lon)) return false;
        if (f[3] == "S") lat = -lat;
        if (f[5] == "W") lon = -lon;
        int.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int q);
        int.TryParse(f[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sats);
        gga = new UsbGga(time, lat, lon, q, sats, Num(f[8]), Num(f[9]), Num(f[13 < f.Length ? 13 : 0]));
        return true;
    }

    /// <summary>Speed in knots from an RMC or VTG line; NaN for any other line.</summary>
    public static double SpeedKnots(string line)
    {
        if (!TryBody(line, out var body)) return double.NaN;
        var f = body.Split(',');
        if (f[0].Length == 5 && f[0].EndsWith("RMC", StringComparison.Ordinal) && f.Length > 7) return Num(f[7]);
        if (f[0].Length == 5 && f[0].EndsWith("VTG", StringComparison.Ordinal) && f.Length > 5) return Num(f[5]);
        return double.NaN;
    }

    /// <summary>The board's <c>$PANDA</c> for one receiver: no IMU, so no heading or roll.</summary>
    public static string Panda(UsbGga g, double knots) =>
        Wrap(string.Join(',', "PANDA", TimeText(g.TimeCs), LatText(g.Lat), g.Lat < 0 ? "S" : "N", LonText(g.Lon),
            g.Lon < 0 ? "W" : "E", g.Quality.ToString(CultureInfo.InvariantCulture), g.Sats.ToString(CultureInfo.InvariantCulture),
            N(g.Hdop, "0.0#"), N(g.Alt, "0.000"), N(g.AgeS, "0.0"), N(double.IsNaN(knots) ? 0 : knots, "0.000"),
            "65535", "", "", ""));

    /// <summary>The board's <c>$PAOGI</c>: the first receiver's place, the antennas' heading and the roll from the
    /// second one's <see cref="UsbRelPos"/>. Heading and roll empty when none is given (NaN).</summary>
    public static string Paogi(UsbGga g, double knots, double headingDeg, double rollDeg) =>
        Wrap(string.Join(',', "PAOGI", TimeText(g.TimeCs), LatText(g.Lat), g.Lat < 0 ? "S" : "N", LonText(g.Lon),
            g.Lon < 0 ? "W" : "E", g.Quality.ToString(CultureInfo.InvariantCulture), g.Sats.ToString(CultureInfo.InvariantCulture),
            N(g.Hdop, "0.0#"), N(g.Alt, "0.000"), N(g.AgeS, "0.0"), N(double.IsNaN(knots) ? 0 : knots, "0.000"),
            double.IsNaN(headingDeg) ? "" : N(headingDeg, "0.0"), double.IsNaN(rollDeg) ? "" : N(rollDeg, "0.0"), "", ""));

    private static string Wrap(string body)
    {
        int x = 0;
        foreach (char c in body) x ^= c;
        return "$" + body + "*" + x.ToString("X2", CultureInfo.InvariantCulture) + "\r\n";
    }

    private static string N(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
    private static double Num(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

    private static string TimeText(int cs)
    {
        int h = cs / 360000, m = cs / 6000 % 60, s = cs / 100 % 60, c = cs % 100;
        return h.ToString("00", CultureInfo.InvariantCulture) + m.ToString("00", CultureInfo.InvariantCulture)
            + s.ToString("00", CultureInfo.InvariantCulture) + "." + c.ToString("00", CultureInfo.InvariantCulture);
    }

    private static string LatText(double lat) => Deg(Math.Abs(lat), 2);
    private static string LonText(double lon) => Deg(Math.Abs(lon), 3);
    private static string Deg(double d, int digits)
    {
        int deg = (int)Math.Floor(d);
        double min = (d - deg) * 60;
        return deg.ToString(new string('0', digits), CultureInfo.InvariantCulture) + min.ToString("00.0000000", CultureInfo.InvariantCulture);
    }

    private static int Time(string f)
    {
        if (f.Length < 6 || !double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return -1;
        int hh = (int)(v / 10000), mm = (int)(v / 100) % 100;
        double ss = v - hh * 10000 - mm * 100;
        if (hh > 23 || mm > 59 || ss < 0 || ss >= 61) return -1;
        return hh * 360000 + mm * 6000 + (int)Math.Round(ss * 100);
    }

    private static double LatLon(string f, int degDigits)
    {
        if (f.Length < degDigits + 2 || !double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return double.NaN;
        double deg = Math.Floor(v / 100);
        return deg + (v - deg * 100) / 60.0;
    }
}

/// <summary>UBX-NAV-RELPOSNED read as the AiO board firmware reads it (renatorgr/Boards, zDualF9P.ino, which takes it from
/// the AgOpenGPS AiO v4 firmware): the first F9P is the moving base (it sends its corrections to the second), the second
/// sends the vector to it. Heading = the vector's heading + 90° (the base on the right, the second receiver on the left of
/// the implement), roll = -asin(down / length). Used only with an RTK fixed carrier solution and every flag set.</summary>
public readonly record struct UsbRelPos(uint ITow, double HeadingDeg, double BaselineCm, double DownCm, double RollDeg,
    int Carrier, bool Valid, bool RefMissing)
{
    /// <summary>GPS minus UTC, seconds, as the board's firmware takes it.</summary>
    public const int LeapSeconds = 18;

    /// <summary>The time of day (UTC) in hundredths of a second, as a GGA's time is read.</summary>
    public int TimeCs => (int)(((ITow % 86_400_000UL) + 86_400_000UL - LeapSeconds * 1000UL) % 86_400_000UL / 10);

    public static bool TryParse(ReadOnlySpan<byte> p, out UsbRelPos r)
    {
        r = default;
        if (p.Length < 64 || p[0] != 1) return false;
        uint tow = (uint)L32(p, 4);
        double heading = (L32(p, 24) / 1e5 + 90.0) % 360.0;
        if (heading < 0) heading += 360.0;
        double baseline = L32(p, 20) + (sbyte)p[35] * 0.01;
        double down = L32(p, 16) + (sbyte)p[34] * 0.01;
        uint flags = (uint)L32(p, 60);
        bool fixOk = (flags & 1) != 0, diff = (flags & 2) != 0, relValid = (flags & 4) != 0;
        int carr = (int)((flags >> 3) & 3);
        bool refMiss = (flags & 0xC0) != 0, headingValid = (flags & 0x100) != 0;
        double roll = baseline > 0.5 && Math.Abs(down) <= baseline ? Math.Asin(down / baseline) * -180.0 / Math.PI : 0;
        // as the firmware: a float heading is never used with the F9P
        bool valid = fixOk && diff && relValid && headingValid && carr == 2;
        r = new UsbRelPos(tow, heading, baseline, down, roll, carr, valid, refMiss);
        return true;
    }

    private static int L32(ReadOnlySpan<byte> p, int i) => p[i] | p[i + 1] << 8 | p[i + 2] << 16 | p[i + 3] << 24;
}

/// <summary>Splits what a u-blox sends on USB into its three kinds: NMEA lines, UBX frames and RTCM 3 messages (each kept
/// only with a right checksum / CRC).</summary>
public sealed class UsbStreamSplitter
{
    private byte[] _buf = new byte[4096];
    private int _n;
    public Action<string>? Nmea;
    public Action<byte, byte, byte[]>? Ubx;
    public Action<byte[]>? Rtcm;
    /// <summary>Bytes thrown away (noise, a line cut, a wrong checksum).</summary>
    public long Dropped { get; private set; }

    public void Feed(ReadOnlySpan<byte> data)
    {
        if (_n + data.Length > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _n + data.Length));
        data.CopyTo(_buf.AsSpan(_n));
        _n += data.Length;
        int i = 0;
        while (i < _n)
        {
            int left = _n - i;
            byte b = _buf[i];
            if (b == (byte)'$')
            {
                int nl = Array.IndexOf(_buf, (byte)'\n', i, left);
                if (nl < 0) { if (left > 300) { i++; Dropped++; continue; } break; }
                Nmea?.Invoke(System.Text.Encoding.ASCII.GetString(_buf, i, nl - i + 1));
                i = nl + 1;
            }
            else if (b == 0xB5)
            {
                if (left < 6) break;
                if (_buf[i + 1] != 0x62) { i++; Dropped++; continue; }
                int len = _buf[i + 4] | _buf[i + 5] << 8;
                if (len > 1500) { i++; Dropped++; continue; }
                if (left < len + 8) break;
                byte a = 0, c = 0;
                for (int k = i + 2; k < i + 6 + len; k++) { a += _buf[k]; c += a; }
                if (a == _buf[i + 6 + len] && c == _buf[i + 7 + len])
                {
                    Ubx?.Invoke(_buf[i + 2], _buf[i + 3], _buf.AsSpan(i + 6, len).ToArray());
                    i += len + 8;
                }
                else { i++; Dropped++; }
            }
            else if (b == 0xD3)
            {
                if (left < 3) break;
                if ((_buf[i + 1] & 0xFC) != 0) { i++; Dropped++; continue; }
                int len = (_buf[i + 1] & 3) << 8 | _buf[i + 2];
                if (left < len + 6) break;
                if (Crc24q(_buf.AsSpan(i, len + 3)) == (_buf[i + 3 + len] << 16 | _buf[i + 4 + len] << 8 | _buf[i + 5 + len]))
                {
                    Rtcm?.Invoke(_buf.AsSpan(i, len + 6).ToArray());
                    i += len + 6;
                }
                else { i++; Dropped++; }
            }
            else { i++; if (b != 0x0A && b != 0x0D) Dropped++; }
        }
        if (i > 0) { Buffer.BlockCopy(_buf, i, _buf, 0, _n - i); _n -= i; }
    }

    public static int Crc24q(ReadOnlySpan<byte> d)
    {
        int crc = 0;
        foreach (byte x in d)
        {
            crc ^= x << 16;
            for (int k = 0; k < 8; k++) { crc <<= 1; if ((crc & 0x1000000) != 0) crc ^= 0x1864CFB; }
        }
        return crc & 0xFFFFFF;
    }
}

/// <summary>UBX-CFG-VALSET messages that set the two receivers up (in RAM only, so a power cycle puts the receiver back and
/// the next connect sets it again). The keys are the F9P's own (u-blox ZED-F9P interface description), in the order
/// I2C, UART1, UART2, USB, SPI as the board firmware's keys (zRxCheck.ino) follow. NOT tested on a receiver yet.</summary>
public static class UsbUbxConfig
{
    /// <summary>The first F9P (the moving base): GGA and RMC, the RTCM the second one needs, nothing else.</summary>
    public static byte[] Base(int rateMs) => ValSet(Common(rateMs).Concat(new (uint, uint)[]
    {
        (0x209100BD, 1), (0x209100AE, 1),            // GGA, RMC on USB
        (0x20910301, 1), (0x20910384, 1),            // RTCM 4072.0, 4072.1 on USB (the moving base's own messages)
        (0x20910361, 1), (0x20910366, 1), (0x2091036B, 1), (0x20910370, 1), (0x20910306, 1),   // 1074 1084 1094 1124 1230
        (0x20910090, 0),                             // no RELPOSNED (it is the base)
    }));

    /// <summary>A single receiver on its own: GGA and RMC only.</summary>
    public static byte[] Single(int rateMs) => ValSet(Common(rateMs).Concat(new (uint, uint)[]
    {
        (0x209100BD, 1), (0x209100AE, 1), (0x20910090, 0),
    }));

    /// <summary>The second F9P (the rover of the moving base): UBX-NAV-RELPOSNED every epoch, no NMEA.</summary>
    public static byte[] Rover(int rateMs) => ValSet(Common(rateMs).Concat(new (uint, uint)[]
    {
        (0x209100BD, 0), (0x209100AE, 0), (0x20910090, 1),
    }));

    private static (uint, uint)[] Common(int rateMs) => new (uint, uint)[]
    {
        (0x10780001, 1), (0x10780002, 1), (0x10780004, 1),   // USB out: UBX, NMEA, RTCM3X
        (0x10770001, 1), (0x10770002, 1), (0x10770004, 1),   // USB in:  UBX, NMEA, RTCM3X
        (0x30210001, (uint)rateMs),                          // CFG-RATE-MEAS
        (0x209100C7, 0), (0x209100CC, 0), (0x209100C2, 0), (0x209100B3, 0),   // GSV GLL GSA VTG off on USB
    };

    /// <summary>One frame, RAM layer; the value's size from the key's size bits (0x1.. 1 byte, 0x2.. 1, 0x3.. 2, 0x4.. 4).</summary>
    public static byte[] ValSet(IEnumerable<(uint Key, uint Value)> items)
    {
        var payload = new List<byte> { 0, 0x01, 0, 0 };
        foreach (var (key, value) in items)
        {
            for (int i = 0; i < 4; i++) payload.Add((byte)(key >> (8 * i)));
            int size = (key >> 28) switch { 3 => 2, 4 => 4, _ => 1 };
            for (int i = 0; i < size; i++) payload.Add((byte)(value >> (8 * i)));
        }
        var f = new List<byte> { 0xB5, 0x62, 0x06, 0x8A, (byte)payload.Count, (byte)(payload.Count >> 8) };
        f.AddRange(payload);
        byte a = 0, c = 0;
        for (int i = 2; i < f.Count; i++) { a += f[i]; c += a; }
        f.Add(a); f.Add(c);
        return f.ToArray();
    }
}
