// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The distance to the corrections' base (fork only; Derek, an installer, 22 Dec 2026): worked out from the base's own
/// position in the NTRIP stream, the last of the Status frame's tail (f32, u8), shown in System Data and on the GPS card.
/// </summary>
[TestFixture]
public class DistanceToBaseTests
{
    /// <summary>The Status frame's tail bytes this adds, last of all.</summary>
    public const int TailBytes = 4 + 1;

    private static readonly RtcmBasePosition Station = new(7, 39.5, -8.0, false);

    private static StatusDto Status(double latitude, double longitude, RtcmBasePosition? station, bool ntrip = true)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings { FieldsDirectory = "" });
        var autoSteer = Substitute.For<IAutoSteerService>();
        autoSteer.LastSteerData.Returns(new SteerModuleData(0, 0, 0, false, false, false, false, 0));
        var persist = Substitute.For<IPersistentStateService>();
        persist.State.Returns(new PersistentAppState());
        var udp = Substitute.For<IUdpCommunicationService>();
        udp.GetLocalIpAddresses().Returns(new[] { "192.168.5.10" });
        var client = Substitute.For<INtripClientService>();
        client.IsActive.Returns(ntrip);
        client.Status.Returns(new NtripSessionStatus(NtripState.Streaming, "", null, "", 0, 0, NtripVersion.V2));
        client.GetRtcmStreamSnapshot().Returns(RtcmStreamSnapshot.Empty with { Base = station });
        var state = new ApplicationState();
        (state.Vehicle.Latitude, state.Vehicle.Longitude) = (latitude, longitude);
        return new SceneProjector(state, Substitute.For<ISectionControlService>(),
            Substitute.For<IToolPositionService>(), new ConfigurationStore(), Substitute.For<ICoverageMapService>(),
            Substitute.For<IJobService>(), Substitute.For<IConfigurationService>(), autoSteer,
            Substitute.For<ISmartWasCalibrationService>(), udp, Substitute.For<INtripProfileService>(),
            Substitute.For<IFieldService>(), settings, Substitute.For<IVehicleProfileService>(), persist, client).BuildStatus();
    }

    [Test]
    public void It_is_from_the_tractor_to_the_base_and_unknown_without_either()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Status(39.6, -8.0, Station).NtripRtcm!.BaseDistanceM, Is.EqualTo(11_120).Within(5), "a tenth of a degree north");
            Assert.That(Status(39.5, -8.0, Station).NtripRtcm!.BaseDistanceM, Is.Zero.Within(0.001), "beside it");
            Assert.That(Status(39.6, -8.0, null).NtripRtcm!.BaseDistanceM, Is.NaN, "the base has not said where it is");
            Assert.That(Status(0, 0, Station).NtripRtcm!.BaseDistanceM, Is.NaN, "no position from the GPS yet");
            Assert.That(Status(39.6, -8.0, Station with { IsVirtual = true }).NtripRtcm!.BaseIsVirtual, Is.True);
            Assert.That(Status(39.6, -8.0, Station, ntrip: false).NtripRtcm, Is.Null, "NTRIP not running");
        });
    }

    [Test]
    public void It_ends_the_Status_frame_and_the_page_reads_it_only_when_it_is_there()
    {
        byte[] near = WireCodec.EncodeStatus(Status(39.6, -8.0, Station)),
            isVirtual = WireCodec.EncodeStatus(Status(39.6, -8.0, Station with { IsVirtual = true })),
            none = WireCodec.EncodeStatus(Status(39.6, -8.0, null)),
            off = WireCodec.EncodeStatus(Status(39.6, -8.0, Station, ntrip: false));
        Assert.Multiple(() =>
        {
            Assert.That(near.Length, Is.EqualTo(none.Length), "always written");
            Assert.That(near[..^TailBytes], Is.EqualTo(none[..^TailBytes]), "every byte before it as before");
            Assert.That(RunTransport(near), Does.Match(@"^111\d\d\.\d+ false$"));
            Assert.That(RunTransport(isVirtual), Does.EndWith(" true"));
            Assert.That(RunTransport(none), Is.EqualTo("NaN false"));
            Assert.That(RunTransport(off), Is.EqualTo("NaN false"), "NTRIP not running");
            Assert.That(RunTransport(near[..^TailBytes]), Is.EqualTo("NaN false"), "a host from before it");
        });
    }

    [TestCase(double.NaN, false, true, "—")]
    [TestCase(0.4, false, true, "0 m")]
    [TestCase(349.6, false, true, "350 m")]
    [TestCase(12_340, false, true, "12.3 km")]
    [TestCase(123_400, false, true, "123 km")]
    [TestCase(2_100, true, true, "2.1 km (virtual)")]
    [TestCase(300, false, false, "984 ft")]
    [TestCase(12_340, false, false, "7.7 mi")]
    public void The_page_writes_it_short(double metres, bool isVirtual, bool metric, string expected)
    {
        var network = File.ReadAllText(Path.Combine(WwwRoot(), "js", "network.js"));
        var core = File.ReadAllText(Path.Combine(WwwRoot(), "js", "core.js"));
        var script = new StringBuilder();
        script.AppendLine($"const statusBar = {{ isMetric: {(metric ? "true" : "false")} }};");
        script.AppendLine("const tr = (s, v) => s.replace(/\\{(\\w+)\\}/g, (_, k) => v[k]);");
        script.AppendLine(Regex.Match(core, @"const UNIT_DEFS = \{.*?\n\};", RegexOptions.Singleline).Value);
        foreach (var name in new[] { "isMetric", "unitLabel", "toDisplayUnit" })
            script.AppendLine(Regex.Match(core, $@"function {name}\(.*").Value);
        script.AppendLine(Regex.Match(core, @"function fmtUnit\(.*?\n\}", RegexOptions.Singleline).Value);
        script.AppendLine(Regex.Match(network, @"function baseDistanceText\(.*?\n\}", RegexOptions.Singleline).Value);
        string value = double.IsNaN(metres) ? "NaN" : metres.ToString(System.Globalization.CultureInfo.InvariantCulture);
        script.AppendLine($"process.stdout.write(baseDistanceText({{ baseDistanceM: {value}, baseIsVirtual: {(isVirtual ? "true" : "false")} }}));");
        Assert.That(Node(script.ToString()), Is.EqualTo(expected));
    }

    private static string RunTransport(byte[] frame)
    {
        string hello = Convert.ToBase64String(WireCodec.EncodeHello("c1", SwitchedFeature.WebCards));
        var script = new StringBuilder("""
            const sockets = [];
            globalThis.window = { addEventListener() {} };
            globalThis.document = { hidden: false, addEventListener() {} };
            globalThis.location = { protocol: 'http:', host: 'host', reload() {} };
            globalThis.setInterval = () => 0;
            globalThis.setTimeout = () => 0;
            class FakeSocket {
              constructor() { this.readyState = 0; sockets.push(this); }
              send() {}
              close() {}
            }
            FakeSocket.CONNECTING = 0; FakeSocket.OPEN = 1;
            globalThis.WebSocket = FakeSocket;

            """);
        script.AppendLine(File.ReadAllText(Path.Combine(WwwRoot(), "transport.js")));
        script.AppendLine($$"""
            const deliver = (s, b64) => { const b = Buffer.from(b64, 'base64'); s.onmessage({ data: b.buffer.slice(b.byteOffset, b.byteOffset + b.length) }); };
            window.RemoteTransport.create({ onStatusBar: s => process.stdout.write(s.baseDistanceM + ' ' + s.baseIsVirtual) }).start();
            sockets[0].readyState = 1; sockets[0].onopen();
            deliver(sockets[0], '{{hello}}');
            deliver(sockets[0], '{{Convert.ToBase64String(frame)}}');
            """);
        return Node(script.ToString());
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-basedistance-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result;
        }
        finally { File.Delete(path); }
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
