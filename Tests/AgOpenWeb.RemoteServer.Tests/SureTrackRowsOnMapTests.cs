// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Base;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Every row of the job SureTrack steers along, on the map: its own frame, sent when the job changes, and drawn thin and
/// faint once the rows stand apart on the screen. The orange lines between two planter passes, guessed by the app, are gone.
/// </summary>
[TestFixture]
public class SureTrackRowsOnMapTests
{
    [Test]
    public void The_page_reads_every_row_of_the_frame()
    {
        var rows = new IReadOnlyList<Vec2>[] { new[] { new Vec2(0, 0), new Vec2(0, 100) }, new[] { new Vec2(0.75, 0), new Vec2(1, 50), new Vec2(0.75, 100) } };
        Assert.That(TramPassFrameTests.RunTransport(WireCodec.EncodeSureTrackRows(0.75, rows), scene: false, show: "JSON.stringify(s)", on: "onSureTrackRows"),
            Is.EqualTo("{\"spacing\":0.75,\"rows\":[[{\"e\":0,\"n\":0},{\"e\":0,\"n\":100}],[{\"e\":0.75,\"n\":0},{\"e\":1,\"n\":50},{\"e\":0.75,\"n\":100}]]}"));
        Assert.That(TramPassFrameTests.RunTransport(WireCodec.EncodeSureTrackRows(0.75, Array.Empty<IReadOnlyList<Vec2>>()), scene: false,
            show: "String(s.rows.length)", on: "onSureTrackRows"), Is.EqualTo("0"), "switched off, none is left");
    }

    [Test]
    public void Zoomed_in_the_rows_near_the_view_are_drawn_and_zoomed_out_none()
    {
        const string rows = "setSureTrackRows({ spacing: 0.762, rows: [[{e:0,n:0},{e:0,n:100}],[{e:0.762,n:0},{e:0.762,n:100}],[{e:900,n:0},{e:900,n:100}]] });";
        Assert.Multiple(() =>
        {
            Assert.That(Draw(rows, pxPerM: 20), Is.EqualTo("0 0.762 | one path, sureTrackRow"), "the two in view, not the one 900 m off");
            Assert.That(Draw(rows, pxPerM: 6), Is.EqualTo("0 0.762 | one path, sureTrackRow"),
                "T, 31 Dec 2026: the rows show sooner, 4 px apart");
            Assert.That(Draw(rows, pxPerM: 4), Is.EqualTo(" | nothing"), "3 px apart they would run together");
            Assert.That(Draw(rows + " setSureTrackRows({ spacing: 0.762, rows: [] });", pxPerM: 20), Is.EqualTo(" | nothing"));
            Assert.That(Draw("", pxPerM: 20), Is.EqualTo(" | nothing"), "no frame yet");
            Assert.That(Draw(rows + " scene.hasField = false;", pxPerM: 20), Is.EqualTo(" | nothing"), "the field closed");
        });
    }

    [Test]
    public void No_orange_line_is_drawn_between_two_planter_passes()
    {
        foreach (var file in new[] { "map-draw.js", "skia-setup.js", "frame.js" })
            Assert.That(File.ReadAllText(Path.Combine(WwwRoot(), "js", file)), Does.Not.Contain("guessRow"), file);
        var frame = File.ReadAllText(Path.Combine(WwwRoot(), "js", "frame.js"));
        Assert.That(frame.IndexOf("drawSureTrackRowsSk(canvas)", StringComparison.Ordinal),
            Is.GreaterThan(0).And.LessThan(frame.IndexOf("drawSureTrackGuidanceSk(canvas)", StringComparison.Ordinal)), "under the passes");
    }

    // The page's own functions in node: the rows drawn, by their easting, and the paint.
    private static string Draw(string body, double pxPerM)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-draw.js")).Replace("\r\n", "\n");
        var part = Regex.Match(js, @"^const ROWS_APART_PX.*?(?=^// SureTrack's guidance passes)", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.That(part.Success, Is.True, "map-draw.js draws the rows");
        return Node($$"""
            const scene = { hasField: true, sureTrackSeams: [] }, vw = 1280, vh = 800, camE = 0, camN = 50, pxPerM = {{pxPerM}}, canvas = {}, SKP = { sureTrackRow: 'sureTrackRow' };
            const drawn = []; let how = 'nothing', paths = 0;
            function lineCmds(pts, close, cmds) { drawn.push(pts[0].e); cmds.push(1); }
            function strokeCmdsSk(c, cmds, paint) { if (cmds.length) how = (++paths === 1 ? 'one path, ' : 'more paths, ') + paint; }
            {{part.Value}}
            {{body}}
            drawSureTrackRowsSk(canvas);
            process.stdout.write(drawn.join(' ') + ' | ' + how);
            """);
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-st-rows-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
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
        Assert.That(dir, Is.Not.Null, "the repo root (AgOpenWeb.sln) above the test's folder");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
