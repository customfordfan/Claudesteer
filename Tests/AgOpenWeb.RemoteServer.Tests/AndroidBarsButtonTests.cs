// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using AgOpenWeb.Models;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The status bar's full screen button (⛶) in the Android app (fork only, Fork Extras › androidBars). The app is full
/// screen from the start, Android's bars hidden, and its web view ignores the browser's Fullscreen API, so the button
/// did nothing there (an installer, 19 Dec 2026). With the extra on it shows and hides Android's bars through the app's
/// <c>window.agscreen</c> (<c>WebScreenBridge</c>); off, as official, and in a browser or the desktop window, it is as
/// before. The page's own code from <c>js/overlays.js</c> runs in node over stand-in elements.
/// </summary>
[TestFixture]
public class AndroidBarsButtonTests
{
    [Test]
    public void In_the_Android_app_the_button_shows_and_hides_Androids_bars_and_its_icon_follows()
    {
        var r = RunButton(android: true, """
            const lines = [];
            const state = () => fs.textContent + ' bars=' + bars + ' asked=' + asked.join(',') + ' fs=' + fsRequests;
            lines.push('start ' + state());
            document.fire('click');                               // the first tap anywhere: no Start Fullscreen here
            fs.fire('click'); lines.push('press ' + state());
            fs.fire('click'); lines.push('again ' + state());
            out(lines.join('|'));
            """);
        Assert.That(r.Split('|'), Is.EqualTo(new[]
        {
            "start 🗗 bars=false asked= fs=0",       // full screen as the app opens: the icon to leave it
            "press ⛶ bars=true asked=true fs=0",     // the bars shown, the page between them
            "again 🗗 bars=false asked=true,false fs=0",
        }));
    }

    [Test]
    public void Switched_off_the_bars_go_back_to_hidden_and_the_button_is_the_official_one()
    {
        var r = RunButton(android: true, """
            const lines = [];
            fs.fire('click');                                     // bars shown
            config = { forkExtrasOff: FX.ANDROID_BARS, display: {} };
            applyAndroidBars();                                   // the Config frame's call (js/core.js)
            lines.push('off ' + fs.textContent + ' bars=' + bars + ' asked=' + asked.join(','));
            fs.fire('click');                                     // official: the Fullscreen API, which does nothing here
            lines.push('press ' + fs.textContent + ' bars=' + bars + ' fs=' + fsRequests);
            config = { forkExtrasOff: 0, display: {} };
            applyAndroidBars();
            lines.push('on ' + fs.textContent + ' bars=' + bars);
            out(lines.join('|'));
            """);
        Assert.That(r.Split('|'), Is.EqualTo(new[]
        {
            "off ⛶ bars=false asked=true,false",
            "press ⛶ bars=false fs=1",
            "on 🗗 bars=false",
        }));
    }

    [Test]
    public void In_a_browser_the_button_asks_for_full_screen_as_before()
    {
        var r = RunButton(android: false, """
            const lines = [];
            config = { forkExtrasOff: 0, display: { startFullscreen: true } };
            lines.push('start ' + fs.textContent);
            document.fire('click');                               // Start Fullscreen on the first tap
            lines.push('first tap fs=' + fsRequests);
            fs.fire('click');
            lines.push('press fs=' + fsRequests);
            applyAndroidBars();
            lines.push('config ' + fs.textContent);
            out(lines.join('|'));
            """);
        Assert.That(r.Split('|'), Is.EqualTo(new[] { "start ⛶", "first tap fs=1", "press fs=2", "config ⛶" }));
    }

    [Test]
    public void The_Android_app_offers_the_bridge_from_Android_11_and_keeps_the_bars_hidden_unless_asked()
    {
        var root = RepoRoot();
        var activity = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Android", "MainActivity.cs")).Replace("\r\n", "\n");
        var bridge = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Android", "WebScreenBridge.cs"));
        var core = File.ReadAllText(Path.Combine(WwwRoot(), "js", "core.js"));
        Assert.Multiple(() =>
        {
            Assert.That(activity, Does.Contain("""
                        if (OperatingSystem.IsAndroidVersionAtLeast(30))
                            web.AddJavascriptInterface(new WebScreenBridge(), "agscreen");
                """), "before Android 11 the app does not hide the bars, so the page keeps the official button");
            Assert.That(activity, Does.Contain("_barsShown = false; // each start of the window opens full screen"));
            Assert.That(activity, Does.Contain("root.SetOnApplyWindowInsetsListener(new BarsInsetsListener());"),
                "the page between the bars while they are shown (edge to edge from Android 15)");
            Assert.That(bridge, Does.Contain("[Export(\"barsShown\")]").And.Contain("[Export(\"showBars\")]"));
            Assert.That(core, Does.Contain("applyAndroidBars();"), "every Config frame: the bars hidden again with the extra off");
            Assert.That(ForkExtras.Find("androidBars")!.OffByDefault, Is.False, "on by definition: the button did nothing");
        });
    }

    /// <summary>Runs the full screen button's code from <c>js/overlays.js</c> (from its comment to
    /// <c>applyAndroidBars();</c>) over stand-in elements, then <paramref name="body"/>. <c>android</c> gives the page the
    /// app's <c>window.agscreen</c>; <c>bars</c> is what it was told, <c>asked</c> each <c>showBars</c>, <c>fsRequests</c>
    /// the Fullscreen API's requests.</summary>
    private static string RunButton(bool android, string body)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "overlays.js")).Replace("\r\n", "\n");
        int from = js.IndexOf("// Fullscreen toggle", StringComparison.Ordinal);
        const string end = "applyAndroidBars();\n";
        int to = js.IndexOf(end, from, StringComparison.Ordinal);
        Assert.That(from, Is.GreaterThan(0), "the full screen button's code");
        Assert.That(to, Is.GreaterThan(from), "applyAndroidBars() called as the page loads");
        var script = new StringBuilder($$"""
            class El {
              constructor() { this.on = {}; this.textContent = ''; this.classList = { toggle() {} }; }
              addEventListener(type, f, capture) { (this.on[type] = this.on[type] || []).push(f); }
              removeEventListener(type, f) { this.on[type] = (this.on[type] || []).filter(g => g !== f); }
              fire(type) { for (const f of [...(this.on[type] || [])]) f({ type, stopPropagation() {} }); }
            }
            let fsRequests = 0, bars = false;
            const asked = [];
            const fs = new El();
            fs.textContent = '⛶';
            const document = new El();
            document.getElementById = id => id === 'sb-fs' ? fs : null;
            document.documentElement = { requestFullscreen() { fsRequests++; return Promise.resolve(); } };
            document.body = new El();
            const window = { external: undefined };
            if ({{(android ? "true" : "false")}}) window.agscreen = { barsShown: () => bars, showBars: b => { asked.push(b); bars = b; } };
            const FX = { ANDROID_BARS: {{(uint)ForkExtra.AndroidBars}} };
            let config = null;
            const extraOn = bit => config ? !((config.forkExtrasOff >>> 0) & bit) : true;
            const out = v => process.stdout.write(String(v));

            """);
        script.AppendLine(js[from..(to + end.Length)]);
        script.AppendLine(body);
        return Node(script.ToString());
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-androidbars-" + Guid.NewGuid().ToString("N") + ".js");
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

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }

    private static string WwwRoot() => Path.Combine(RepoRoot(), "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
}
