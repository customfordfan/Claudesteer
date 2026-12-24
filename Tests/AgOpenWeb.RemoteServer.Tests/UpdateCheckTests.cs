// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using AgOpenWeb.Models;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Help › Check for Updates (fork only; an installer asked the app to say whether there is a newer one, 24 Dec 2026):
/// on the press the page asks GitHub about the fork's own beta, says whether it is newer than the build the host runs,
/// and offers its file for the host's system, on the device the host runs on. <c>js/update-check.js</c> runs in node,
/// GitHub and the page's elements stood in for, and <c>transport.js</c> reads the host's system from the App Info frame.
/// </summary>
[TestFixture]
public class UpdateCheckTests
{
    private const string Apk = "https://github.com/renatorgr/AgOpenWeb/releases/download/beta/agopenweb-android.apk";
    private const string Zip = "https://github.com/renatorgr/AgOpenWeb/releases/download/beta/agopenweb-win-x64.zip";

    [TestCase("android", Apk, "Open the downloaded file and tap Update. Your fields and settings stay.")]
    [TestCase("windows", Zip, "Close AgOpenWeb, then extract the zip over the folder it runs from. Your fields and settings stay.")]
    public void A_newer_beta_is_told_with_the_file_for_the_hosts_system(string platform, string url, string how)
    {
        var r = Run(platform, "ahead", """
            await UpdateCheck.press();
            out(shown() + '|' + asked.join(' '));
            download.fire();
            out(opened.join(' '));
            """);
        Assert.That(r, Is.EqualTo(new[]
        {
            "There is a newer beta: DATE.|" + how + "|download"
            + "|https://api.github.com/repos/renatorgr/AgOpenWeb/releases/tags/beta"
            + " https://api.github.com/repos/renatorgr/AgOpenWeb/compare/2f47855...beta?per_page=1&page=2",
            url,
        }));
    }

    [TestCase("identical", "You have the latest beta (DATE).")]
    [TestCase("behind", "This build is newer than the beta (DATE).")]
    public void With_nothing_newer_no_file_is_offered(string status, string line)
    {
        var r = Run("android", status, "await UpdateCheck.press(); out(shown()); download.fire(); page.fire(); out(opened.join(' '));");
        Assert.That(r, Is.EqualTo(new[] { line + "||", "https://github.com/renatorgr/AgOpenWeb/releases/tag/beta" }));
    }

    [TestCase("'2f47855'", "404", 2)]       // a commit GitHub does not know: a build of one's own
    [TestCase("'2f47855'", "diverged", 2)]  // one on another line of work
    [TestCase("'2f47855'", "offline", 2)]   // only that question went unanswered
    [TestCase("''", "ahead", 1)]            // a build with no commit is not asked about
    [TestCase("'../../x'", "ahead", 1)]
    public void A_build_that_cant_be_compared_is_told_the_beta_there_is(string hash, string compared, int questions)
    {
        var r = Run("android", compared, $"appInfo.gitHash = {hash}; await UpdateCheck.press(); out(shown()); out(asked.length);");
        Assert.That(r, Is.EqualTo(new[]
        {
            "The latest beta is from DATE. This build could not be compared with it."
            + "|Open the downloaded file and tap Update. Your fields and settings stay.|download",
            questions.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }));
    }

    [Test]
    public void With_no_internet_it_says_so_and_the_betas_page_can_still_be_opened()
    {
        var r = Run("android", "ahead", "offline = true; await UpdateCheck.press(); out(shown()); page.fire(); out(opened.join(' '));");
        Assert.That(r, Is.EqualTo(new[]
        {
            "GitHub did not answer. Is this device connected to the internet?||",
            "https://github.com/renatorgr/AgOpenWeb/releases/tag/beta",
        }));
    }

    [Test]
    public void On_another_device_or_with_no_file_for_the_system_none_is_offered()
    {
        var other = Run("android", "ahead", "location.hostname = '192.168.5.20'; await UpdateCheck.press(); out(shown());");
        var linux = Run("linux", "ahead", "await UpdateCheck.press(); out(shown());");
        var gone = Run("windows", "ahead", "files = ['agopenweb-android.apk']; await UpdateCheck.press(); out(shown());");
        Assert.Multiple(() =>
        {
            Assert.That(other, Is.EqualTo(new[] { "There is a newer beta: DATE.|Download it on the device AgOpenWeb runs on, not on this one.|" }));
            Assert.That(linux, Is.EqualTo(new[] { "There is a newer beta: DATE.|Open the beta page and take the file for this device.|" }));
            Assert.That(gone, Is.EqualTo(linux), "a beta still being published");
        });
    }

    [Test]
    public void An_answer_that_comes_after_the_panel_was_opened_again_is_not_shown()
    {
        var r = Run("android", "ahead", """
            const first = UpdateCheck.press();
            out(shown());
            menu.fire();                    // Help opened again
            await first;
            out(box.hidden + ' ' + shown());
            """);
        Assert.That(r, Is.EqualTo(new[] { "Asking GitHub…||", "true Asking GitHub…||" }));
    }

    [Test]
    public void Nothing_is_asked_before_the_press()
    {
        Assert.That(Run("android", "ahead", "menu.fire(); out(asked.length + ' ' + box.hidden);"), Is.EqualTo(new[] { "0 true" }));
    }

    [Test]
    public void The_hosts_system_ends_the_App_Info_frame_and_the_page_reads_it_only_when_it_is_there()
    {
        var info = new AppInfoDto("26.8.1", "2f47855", "en", [], [], [], [], "", "sent") { Platform = "windows" };
        byte[] frame = WireCodec.EncodeAppInfo(info), other = WireCodec.EncodeAppInfo(info with { Platform = "android" });
        int tail = 4 + "windows".Length; // the string's length (i32) and its bytes
        Assert.Multiple(() =>
        {
            Assert.That(Read(frame), Is.EqualTo("2f47855 sent [windows]"));
            Assert.That(Read(other), Is.EqualTo("2f47855 sent [android]"));
            Assert.That(Read(frame[..^tail]), Is.EqualTo("2f47855 sent []"), "a host from before it");
            Assert.That(new AppInfoDto("", "", "en", [], [], [], [], "", "").Platform,
                Is.EqualTo(OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux"), "this computer's");
        });
    }

    /// <summary>Runs <c>js/update-check.js</c> with GitHub answering <paramref name="compared"/> (a comparison's status, a
    /// 404, or "offline"), then <paramref name="body"/>; the lines it gave to <c>out</c>.</summary>
    private static string[] Run(string platform, string compared, string body)
    {
        var script = new StringBuilder($$"""
            class El {
              constructor() { this.on = []; this.textContent = ''; this.hidden = true; }
              addEventListener(type, f) { if (type === 'pointerdown') this.on.push(f); }
              fire() { for (const f of this.on) f({ stopPropagation() {} }); }
            }
            const button = new El(), box = new El(), line = new El(), how = new El(), download = new El(), page = new El(), menu = new El();
            const document = { getElementById: id => ({ 'hp-updates': button, 'hu-box': box, 'hu-line': line, 'hu-how': how,
              'hu-download': download, 'hu-page': page, 'fm-help': menu })[id] };
            const location = { hostname: 'localhost' };
            const appInfo = { gitHash: '2f47855', platform: '{{platform}}' };
            const opened = [], asked = [], lines = [];
            const openExternal = url => opened.push(url);
            const tr = (s, v) => s.replace(/\{(\w+)\}/g, (_, k) => k === 'date' && v.date ? 'DATE' : String(v[k]));
            const out = v => lines.push(String(v));
            const shown = () => line.textContent + '|' + how.textContent + '|' + (download.hidden ? '' : 'download');
            let offline = false, files = ['agopenweb-android.apk', 'agopenweb-linux-x64.tar.gz', 'agopenweb-win-x64.zip'];
            globalThis.fetch = async url => {
              asked.push(url);
              if (offline) throw new TypeError('Failed to fetch');
              if (url.endsWith('/releases/tags/beta'))
                return { ok: true, status: 200, json: async () => ({ published_at: '2026-12-22T17:30:20Z', assets: files.map(name => ({ name })) }) };
              const answer = '{{compared}}';
              if (answer === 'offline') throw new TypeError('Failed to fetch');
              return answer === '404' ? { ok: false, status: 404 } : { ok: true, status: 200, json: async () => ({ status: answer }) };
            };

            """);
        script.AppendLine(File.ReadAllText(Path.Combine(WwwRoot(), "js", "update-check.js")));
        script.AppendLine("(async () => {").AppendLine(body);
        script.AppendLine("process.stdout.write(JSON.stringify(lines));\n})().catch(e => { console.error(e); process.exit(1); });");
        return System.Text.Json.JsonSerializer.Deserialize<string[]>(Node(script.ToString()))!;
    }

    private static string Read(byte[] frame)
    {
        var script = new StringBuilder("""
            const sockets = [];
            globalThis.window = { addEventListener() {} };
            globalThis.document = { hidden: false, addEventListener() {} };
            globalThis.location = { protocol: 'http:', host: 'host', reload() {} };
            globalThis.setInterval = () => 0;
            globalThis.setTimeout = () => 0;
            class FakeSocket { constructor() { this.readyState = 0; sockets.push(this); } send() {} close() {} }
            FakeSocket.CONNECTING = 0; FakeSocket.OPEN = 1;
            globalThis.WebSocket = FakeSocket;

            """);
        script.AppendLine(File.ReadAllText(Path.Combine(WwwRoot(), "transport.js")));
        script.AppendLine($$"""
            const deliver = b64 => { const b = Buffer.from(b64, 'base64'); sockets[0].onmessage({ data: b.buffer.slice(b.byteOffset, b.byteOffset + b.length) }); };
            window.RemoteTransport.create({ onAppInfo: a => process.stdout.write(a.gitHash + ' ' + a.bugReportSendStatus + ' [' + a.platform + ']') }).start();
            sockets[0].readyState = 1; sockets[0].onopen();
            deliver('{{Convert.ToBase64String(WireCodec.EncodeHello("c1", SwitchedFeature.WebCards))}}');
            deliver('{{Convert.ToBase64String(frame)}}');
            """);
        return Node(script.ToString());
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-updatecheck-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.StandardOutputEncoding = Encoding.UTF8;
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
