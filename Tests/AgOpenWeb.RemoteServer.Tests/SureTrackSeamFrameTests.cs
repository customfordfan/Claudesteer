// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Track;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Where a row broken by a stop was healed back together ends the Scene frame, after the jobs with lines, and the map
/// marks it in pink so the operator can see what the app joined (T, 31 Dec 2026). A page from before it reads nothing
/// there, and only the seams on the screen are drawn.
/// </summary>
[TestFixture]
public class SureTrackSeamFrameTests
{
    [Test]
    public void The_seams_end_the_scene_frame_and_the_page_reads_them()
    {
        var p = TramPassFrameTests.Projector(new ConfigurationStore(), new ApplicationState());
        p.SureTrackGuidanceProvider = () => new SureTrackGuidanceSceneDto("Planting", 1, 1,
            Array.Empty<IReadOnlyList<Vec2Dto>>(), Array.Empty<SureTrackJobDto>(),
            new[] { new SureTrackSeam(10, 20, 11, 32), new SureTrackSeam(-5, 0, -5, 9) });

        string read = TramPassFrameTests.RunTransport(WireCodec.EncodeScene(p.BuildScene(1)), scene: true,
            show: "s.sureTrackSeams.map(x => [x.fromE, x.fromN, x.toE, x.toN].join(',')).join(' ')");

        Assert.That(read, Is.EqualTo("10,20,11,32 -5,0,-5,9"));
    }

    [Test]
    public void With_nothing_healed_the_frame_says_so()
    {
        var p = TramPassFrameTests.Projector(new ConfigurationStore(), new ApplicationState());
        byte[] scene = WireCodec.EncodeScene(p.BuildScene(1));

        Assert.That(scene[^4..], Is.EqualTo(new byte[4]), "the count is the frame's last field");
        Assert.That(TramPassFrameTests.RunTransport(scene, scene: true, show: "String(s.sureTrackSeams.length)"), Is.EqualTo("0"));
    }

    [Test]
    public void The_map_marks_the_seams_on_the_screen_and_leaves_out_the_ones_far_away()
    {
        // The camera at 0,0 seeing 100 m across: the seam beside it is drawn, the one a kilometre away is not.
        string drawn = RunDraw("scene.sureTrackSeams = [{fromE:5,fromN:0,toE:5,toN:12},{fromE:1500,fromN:0,toE:1500,toN:12}];"
            + "drawSureTrackSeamsSk(canvas); out(JSON.stringify(drawn));");

        Assert.That(drawn, Is.EqualTo("[[5,0],[5,12]]"), "one seam, in the pink the map keeps for them");
    }

    [Test]
    public void Nothing_healed_draws_nothing()
    {
        Assert.That(RunDraw("scene.sureTrackSeams = []; drawSureTrackSeamsSk(canvas); out(JSON.stringify(drawn));"),
            Is.EqualTo("[]"));
    }

    [Test]
    public void The_seams_are_drawn_with_the_rows_and_only_at_their_own_zoom()
    {
        // T, 31 Dec 2026: zoomed out the pink is to be away, like every row; zoomed in it is a line like the rest.
        const string seams = "scene.sureTrackSeams = [{fromE:5,fromN:0,toE:5,toN:12}];"
            + "setSureTrackRows({ spacing: 0.76, rows: [[{e:0,n:0},{e:0,n:12}]] });";

        Assert.That(RunRowsDraw(20, seams + "drawSureTrackRowsSk(canvas); out(JSON.stringify(drawn));"),
            Is.EqualTo("[[\"row\",[[0,0],[0,12]]],[\"pink\",[[5,0],[5,12]]]]"),
            "zoomed in: the row and its healed part, each as a line of its own paint");
        Assert.That(RunRowsDraw(2, seams + "drawSureTrackRowsSk(canvas); out(JSON.stringify(drawn));"),
            Is.EqualTo("[]"), "zoomed out: neither the rows nor the pink");
    }

    /// <summary>The page's own drawing of the seams, run in node over stubs of what the map gives it.</summary>
    private static string RunDraw(string body)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-draw.js"));
        var script = new StringBuilder();
        script.AppendLine("let drawn = []; const canvas = {};");
        script.AppendLine("const SKP = { sureTrackSeam: 'pink' };");
        script.AppendLine("const vw = 100, vh = 100, pxPerM = 1, camE = 0, camN = 0;");
        script.AppendLine("const scene = { sureTrackSeams: [] };");
        script.AppendLine("const drawnPts = ps => ps;");
        script.AppendLine("const lineCmds = (ps, closed, into) => { for (const p of ps) into.push([p.e, p.n]); };");
        script.AppendLine("const strokeCmdsSk = (c, cs, paint) => { if (paint[0] !== 'pink') throw new Error('not the seam paint'); drawn = cs; };");
        script.AppendLine(Definition(js, "drawSureTrackSeamsSk"));
        script.AppendLine("const out = v => process.stdout.write(String(v));");
        script.AppendLine(body);
        return RunNode(script.ToString());
    }

    private static string RunNode(string script)
    {
        var file = Path.Combine(Path.GetTempPath(), "aow-seams-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(file, script);
        try
        {
            var start = new ProcessStartInfo("node", file) { RedirectStandardOutput = true, RedirectStandardError = true };
            Process proc;
            try { proc = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = proc.StandardOutput.ReadToEndAsync();
            string stderr = proc.StandardError.ReadToEnd();
            Assert.That(proc.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(proc.ExitCode, Is.Zero, stderr);
            return stdout.Result;
        }
        finally { File.Delete(file); }
    }

    /// <summary>The rows' own draw at a given zoom (pixels per metre), which is what brings the seams with it.</summary>
    private static string RunRowsDraw(double pxPerM, string body)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-draw.js"));
        var script = new StringBuilder();
        script.AppendLine("let drawn = []; const canvas = {};");
        script.AppendLine("const SKP = { sureTrackSeam: 'pink', sureTrackRow: 'row' };");
        script.AppendLine("const vw = 100, vh = 100, camE = 0, camN = 0;");
        script.AppendLine("const pxPerM = " + pxPerM.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";");
        script.AppendLine("const scene = { hasField: true, sureTrackSeams: [] };");
        script.AppendLine("const drawnPts = ps => ps;");
        script.AppendLine("const lineCmds = (ps, closed, into) => { for (const p of ps) into.push([p.e, p.n]); };");
        script.AppendLine("const strokeCmdsSk = (c, cs, paint) => { if (cs.length) drawn.push([Array.isArray(paint) ? paint[0] : paint, cs]); };");
        script.AppendLine(Regex.Match(js, @"^const ROWS_APART_PX = .*$", RegexOptions.Multiline).Value);
        script.AppendLine("let sureTrackRows = null;");
        script.AppendLine(Definition(js, "setSureTrackRows"));
        script.AppendLine(Definition(js, "drawSureTrackRowsSk"));
        script.AppendLine(Definition(js, "drawSureTrackSeamsSk"));
        script.AppendLine("const out = v => process.stdout.write(String(v));");
        script.AppendLine(body);
        return RunNode(script.ToString());
    }

    private static string Definition(string js, string name)
    {
        var f = Regex.Match(js, @"^function " + Regex.Escape(name) + @"\(", RegexOptions.Multiline);
        Assert.That(f.Success, Is.True, $"map-draw.js has no {name}");
        int i = js.IndexOf('{', f.Index), depth = 0;
        for (; i < js.Length; i++)
        {
            if (js[i] == '{') depth++;
            else if (js[i] == '}' && --depth == 0) break;
        }
        return js[f.Index..(i + 1)];
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
