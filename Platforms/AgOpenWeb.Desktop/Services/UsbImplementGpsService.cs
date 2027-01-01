// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Implement;

namespace AgOpenWeb.Desktop.Services;

// TEMPORARY (Docs/USB_IMPLEMENT_GPS.md): delete this file, its line in ServiceCollectionExtensions, Shared's
// IUsbImplementGps, UsbImplementGps.cs (Models), the two routes in RemoteServerHost, the wiring block, the page's
// usb-implement-gps.js / .css / panel and the tests.

/// <summary>
/// One or two plain u-blox receivers on USB as the implement's GPS, for testing. It reads the receivers' own lines, makes
/// the board's <c>$PANDA</c> (one receiver) or <c>$PAOGI</c> (two) and sends each to UDP 9990 on this computer, where the
/// implement's listener already is. With two it does what the AiO board does (renatorgr/Boards, zDualF9P.ino): the first
/// F9P is the moving base, its RTCM 4072 goes to the second, the second's UBX-NAV-RELPOSNED gives heading and roll.
/// The app's corrections (UDP 2233) go to the first receiver only.
/// <para>Threads: one read loop per port (its own thread); a lock serialises writes to a port and the shared state;
/// <see cref="Command"/> is called from the web server's threads.</para>
/// </summary>
public sealed class UsbImplementGpsService : IUsbImplementGps, IDisposable
{
    private static readonly int[] Bauds = { 115200, 38400, 460800, 9600, 921600 };
    private const int RateMs = 100;
    private const int RtcmPort = 2233, ImplementPort = 9990;

    private sealed class Rx
    {
        public string Name = "";
        public SerialPort? Port;
        public int Baud;
        public readonly object WriteGate = new();
        public Thread? Thread;
        public volatile bool Stop;
        public long Bytes, Lines, Dropped, RtcmIn, RtcmOut;
        public long LastMs;
        public UsbGga Gga;
        public long GgaMs;
        public double Knots = double.NaN;
        public UsbRelPos Rel;
        public long RelMs;
        public string? Error;
    }

    private readonly object _gate = new();
    private Rx? _a, _b;
    private UdpClient? _send, _corr;
    private CancellationTokenSource? _stop;
    private string _message = "";
    private long _sent, _corrBytes;
    private long _sentPaogi;
    private readonly string _settingsFile = Path.Combine(AppDataRoot.Documents, "UsbImplementGps.json");
    private string _savedA = "", _savedB = "";

    public UsbImplementGpsService()
    {
        try
        {
            if (File.Exists(_settingsFile))
            {
                using var d = JsonDocument.Parse(File.ReadAllText(_settingsFile));
                _savedA = d.RootElement.TryGetProperty("a", out var a) ? a.GetString() ?? "" : "";
                _savedB = d.RootElement.TryGetProperty("b", out var b) ? b.GetString() ?? "" : "";
            }
        }
        catch { /* a file that does not read is no saved port */ }
    }

    public string Command(string command, string argument)
    {
        switch (command)
        {
            case "connect":
                var p = argument.Split('|');
                return Connect(p.Length > 0 ? p[0] : "", p.Length > 1 ? p[1] : "");
            case "disconnect": Disconnect("Disconnected."); return "";
            default: return "";
        }
    }

    private string Connect(string a, string b)
    {
        if (a.Length == 0) return "Choose the receiver's port first.";
        if (b.Length > 0 && b == a) return "The two receivers need two different ports.";
        var known = SerialPort.GetPortNames();
        if (!known.Contains(a) || (b.Length > 0 && !known.Contains(b))) return "That port is not there any more. Press Refresh.";
        Disconnect(null);
        try { File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new { a, b })); _savedA = a; _savedB = b; } catch { }
        lock (_gate)
        {
            _message = "Connecting…";
            _stop = new CancellationTokenSource();
            _send = new UdpClient();
            _sent = _sentPaogi = _corrBytes = 0;
            _a = new Rx { Name = a };
            _b = b.Length > 0 ? new Rx { Name = b } : null;
        }
        var stop = _stop!;
        var rxA = _a!; var rxB = _b;
        Task.Run(() => Start(rxA, rxB, stop.Token));
        return "";
    }

    private void Start(Rx a, Rx? b, CancellationToken stop)
    {
        // A one receiver is a base only when a second is there to hear its corrections
        bool okA = Open(a, b == null ? UsbUbxConfig.Single(RateMs) : UsbUbxConfig.Base(RateMs), stop);
        bool okB = b == null || Open(b, UsbUbxConfig.Rover(RateMs), stop);
        lock (_gate)
        {
            if (stop.IsCancellationRequested) return;
            _message = okA && okB ? "" : (a.Error ?? b?.Error ?? "Could not connect.");
            if (!(okA && okB)) { CloseRx(a); CloseRx(b); return; }
            try
            {
                _corr = new UdpClient(AddressFamily.InterNetwork);
                _corr.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _corr.Client.Bind(new IPEndPoint(IPAddress.Any, RtcmPort));
                _ = Task.Run(() => CorrectionsLoop(_corr, a, stop));
            }
            catch (Exception e) { _message = "Corrections port " + RtcmPort + " could not be opened (" + e.Message + "): no RTK from the app."; }
        }
        StartReader(a, b, stop);
        if (b != null) StartReader(b, a, stop);
    }

    // open, find the speed by asking each in turn for a valid line or frame, then set the receiver up
    private bool Open(Rx rx, byte[] setup, CancellationToken stop)
    {
        foreach (int baud in Bauds)
        {
            if (stop.IsCancellationRequested) return false;
            SerialPort? sp = null;
            try
            {
                sp = new SerialPort(rx.Name, baud, Parity.None, 8, StopBits.One) { ReadTimeout = 200, WriteTimeout = 1000 };
                sp.Open();
                sp.Write(setup, 0, setup.Length);
                var probe = new UsbStreamSplitter();
                bool good = false;
                probe.Nmea = l => { if (UsbImplementGps.TryBody(l, out _)) good = true; };
                probe.Ubx = (_, _, _) => good = true;
                var end = Environment.TickCount64 + 1500;
                var buf = new byte[1024];
                while (!good && Environment.TickCount64 < end && !stop.IsCancellationRequested)
                {
                    int n;
                    try { n = sp.Read(buf, 0, buf.Length); } catch (TimeoutException) { continue; }
                    probe.Feed(buf.AsSpan(0, n));
                }
                if (good) { rx.Port = sp; rx.Baud = baud; return true; }
                sp.Dispose();
            }
            catch (UnauthorizedAccessException) { sp?.Dispose(); rx.Error = rx.Name + " is in use by another program."; return false; }
            catch (Exception e) { sp?.Dispose(); rx.Error = rx.Name + ": " + e.Message; return false; }
        }
        rx.Error = "Nothing readable from " + rx.Name + ". Is it a u-blox receiver, and is it the right port?";
        return false;
    }

    private void StartReader(Rx rx, Rx? other, CancellationToken stop)
    {
        bool isBase = rx == _a;
        rx.Thread = new Thread(() => ReadLoop(rx, isBase, stop)) { IsBackground = true, Name = "UsbImplementGps " + rx.Name };
        rx.Thread.Start();
    }

    private void ReadLoop(Rx rx, bool isBase, CancellationToken stop)
    {
        var split = new UsbStreamSplitter();
        bool dual = _b != null;
        split.Nmea = line =>
        {
            rx.Lines++;
            if (!isBase) return;
            double kn = UsbImplementGps.SpeedKnots(line);
            if (!double.IsNaN(kn)) { rx.Knots = kn; return; }
            if (UsbImplementGps.TryParseGga(line, out var g)) { rx.Gga = g; rx.GgaMs = Environment.TickCount64; Emit(rx); }
        };
        split.Ubx = (cls, id, payload) =>
        {
            if (cls == 0x01 && id == 0x3C && UsbRelPos.TryParse(payload, out var r)) { rx.Rel = r; rx.RelMs = Environment.TickCount64; }
        };
        split.Rtcm = msg =>
        {
            // the first receiver's corrections for the second one (its 4072 and the rest), never the other way
            if (isBase && _b is { Port: { IsOpen: true } } b) { Write(b, msg); rx.RtcmOut++; }
        };
        var buf = new byte[2048];
        while (!stop.IsCancellationRequested)
        {
            try
            {
                int n = rx.Port!.Read(buf, 0, buf.Length);
                rx.Bytes += n; rx.LastMs = Environment.TickCount64;
                split.Feed(buf.AsSpan(0, n));
                rx.Dropped = split.Dropped;
            }
            catch (TimeoutException) { }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (stop.IsCancellationRequested) return;
                rx.Error = rx.Name + " was unplugged or stopped answering.";
                lock (_gate) { _message = rx.Error; }
                Disconnect(rx.Error);
                return;
            }
        }
    }

    // the first receiver's fix goes out with the second's vector when that is of the same instant
    private void Emit(Rx a)
    {
        var b = _b;
        string s;
        if (b == null) s = UsbImplementGps.Panda(a.Gga, a.Knots);
        else
        {
            var rel = b.Rel;
            bool fresh = b.RelMs != 0 && Environment.TickCount64 - b.RelMs < 1000 && rel.Valid
                && Math.Abs(rel.TimeCs - a.Gga.TimeCs) <= 25;
            s = UsbImplementGps.Paogi(a.Gga, a.Knots, fresh ? rel.HeadingDeg : double.NaN, fresh ? rel.RollDeg : double.NaN);
            if (fresh) Interlocked.Increment(ref _sentPaogi);
        }
        try
        {
            var bytes = Encoding.ASCII.GetBytes(s);
            _send?.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Loopback, ImplementPort));
            Interlocked.Increment(ref _sent);
        }
        catch { /* the next fix tries again */ }
    }

    private async Task CorrectionsLoop(UdpClient u, Rx a, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var r = await u.ReceiveAsync(stop).ConfigureAwait(false);
                if (a.Port is { IsOpen: true }) { Write(a, r.Buffer); a.RtcmIn++; Interlocked.Add(ref _corrBytes, r.Buffer.Length); }
            }
            catch (OperationCanceledException) { return; }
            catch { if (stop.IsCancellationRequested) return; await Task.Delay(200).ConfigureAwait(false); }
        }
    }

    private static void Write(Rx rx, byte[] data)
    {
        try { lock (rx.WriteGate) rx.Port?.Write(data, 0, data.Length); } catch { /* the read loop notices a lost port */ }
    }

    private void Disconnect(string? message)
    {
        Rx? a, b; CancellationTokenSource? stop; UdpClient? corr, send;
        lock (_gate)
        {
            a = _a; b = _b; stop = _stop; corr = _corr; send = _send;
            _a = _b = null; _stop = null; _corr = null; _send = null;
            if (message != null) _message = message;
        }
        stop?.Cancel();
        corr?.Dispose(); send?.Dispose();
        CloseRx(a); CloseRx(b);
    }

    private static void CloseRx(Rx? rx)
    {
        if (rx == null) return;
        rx.Stop = true;
        try { rx.Port?.Close(); rx.Port?.Dispose(); } catch { }
    }

    public string Json
    {
        get
        {
            string[] ports;
            try { ports = SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(); } catch { ports = Array.Empty<string>(); }
            Rx? a, b; string msg;
            lock (_gate) { a = _a; b = _b; msg = _message; }
            long now = Environment.TickCount64;
            object? One(Rx? r) => r == null ? null : new
            {
                port = r.Name, baud = r.Baud, open = r.Port?.IsOpen == true,
                ageMs = r.LastMs == 0 ? -1 : now - r.LastMs, bytes = r.Bytes, dropped = r.Dropped,
                quality = r.GgaMs == 0 ? -1 : r.Gga.Quality, sats = r.Gga.Sats, hdop = r.Gga.Hdop,
                fixAgeMs = r.GgaMs == 0 ? -1 : now - r.GgaMs,
                heading = r.RelMs == 0 ? (double?)null : r.Rel.HeadingDeg, baselineCm = r.RelMs == 0 ? (double?)null : r.Rel.BaselineCm,
                roll = r.RelMs == 0 ? (double?)null : r.Rel.RollDeg, carrier = r.RelMs == 0 ? -1 : r.Rel.Carrier,
                relValid = r.RelMs != 0 && r.Rel.Valid, refMissing = r.RelMs != 0 && r.Rel.RefMissing,
                rtcmIn = r.RtcmIn, rtcmOut = r.RtcmOut,
            };
            return JsonSerializer.Serialize(new
            {
                available = true, ports, savedA = _savedA, savedB = _savedB,
                connected = a != null && a.Port?.IsOpen == true, message = msg,
                a = One(a), b = One(b), sent = Interlocked.Read(ref _sent), sentWithHeading = Interlocked.Read(ref _sentPaogi),
                corrBytes = Interlocked.Read(ref _corrBytes),
            });
        }
    }

    public void Dispose() => Disconnect(null);
}
