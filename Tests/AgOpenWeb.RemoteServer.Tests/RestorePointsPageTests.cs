// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AgOpenWeb.Models;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Restore Settings on the page (fork only; Derek, an installer, and Renato, 19 Dec 2026): the host's restore points come
/// in a frame of their own (JSON, type 101), the page lists them with the installer's setup first, its buttons send the
/// host's commands after asking, putting a point back and deleting it are hidden while the installer lock holds its
/// Resets part (not the installer's setup, which anyone puts back), the installer's setup is saved only with the lock
/// open, and the Steer Wizard asks first on a steering already set up. <c>js/restore-points.js</c> runs in node.
/// </summary>
[TestFixture]
public class RestorePointsPageTests
{
    private const string State = """
        { "version": 3,
          "installer": { "id": "installer", "kind": "installer", "when": 1766160000000, "vehicle": "Maxxum 135", "tool": "Gaspardo Diretta", "files": 6, "automatic": false, "damaged": false },
          "points": [
            { "id": "20261219-163000-beforeSteerWizard", "kind": "beforeSteerWizard", "when": 1766161800000, "vehicle": "Maxxum 135", "tool": "Gaspardo Diretta", "files": 6, "automatic": true, "damaged": false },
            { "id": "20261219-080000-daily", "kind": "daily", "when": 1766131200000, "vehicle": "Maxxum 135", "tool": "Gaspardo Diretta", "files": 6, "automatic": true, "damaged": true } ],
          "diff": null,
          "kept": { "automatic": 30, "byHand": 20 },
          "steerDefaults": { "wasOffset": 0, "countsPerDegree": 100 } }
        """;

    [Test]
    public void The_frame_carries_the_host_s_JSON_and_the_page_reads_it()
    {
        byte[] frame = WireCodec.EncodeRestorePoints(State);
        Assert.That(frame[0], Is.EqualTo(WireCodec.RestorePoints));
        Assert.That(RunTransport(frame), Is.EqualTo("v=3 installer=installer points=2 kept=30|"));
    }

    [Test]
    public void The_installer_s_setup_comes_first_and_each_point_has_its_buttons()
    {
        var r = Run($$"""
            statusBar = { installerLock: { pinSet: false, locked: false, items: 0 } };
            el('restore').classList.add('open');
            RestorePointsPage.set({{State}});
            out(el('rsp-installer').children.map(row => row.children[0].children[0].textContent).join(';') + '|');
            out(el('rsp-list').children.map(row => buttons(row)).join(';') + '|');
            out(buttons(el('rsp-installer').children[0]) + '|');
            out(el('rsp-saveinstaller').disabled + ' ' + el('rsp-saveinstaller').textContent + ' hint=' + !el('rsp-saveinstaller-hint').hidden + '|');
            out(el('rsp-kept').textContent);
            """);
        Assert.That(r, Does.StartWith("Installer's setup · "));
        var parts = r.Split('|');
        Assert.Multiple(() =>
        {
            Assert.That(parts[1], Is.EqualTo("Differences,Put Back,Delete;Differences,Put Back(off),Delete"),
                "a point changed outside the app is not put back");
            Assert.That(parts[2], Is.EqualTo("Differences,Put Back"), "the installer's setup deleted only with the lock open");
            Assert.That(parts[3], Is.EqualTo("true Replace the Installer's Setup hint=true"));
            Assert.That(parts[4], Is.EqualTo("The newest 30 kept by the app and 20 made by hand are kept."));
        });
    }

    [Test]
    public void While_the_lock_holds_its_Resets_part_only_the_installer_s_setup_is_put_back()
    {
        var r = Run($$"""
            statusBar = { installerLock: { pinSet: true, locked: true, items: 8 } };
            el('restore').classList.add('open');
            RestorePointsPage.set({{State}});
            out(el('rsp-list').children.map(row => buttons(row)).join(';') + '|');
            out(buttons(el('rsp-installer').children[0]) + '|');
            out(el('rsp-saveinstaller').disabled + '|');
            statusBar = { installerLock: { pinSet: true, locked: false, items: 8 } };
            RestorePointsPage.onStatus();
            out(el('rsp-list').children.map(row => buttons(row)).join(';') + '|');
            out(buttons(el('rsp-installer').children[0]) + '|');
            out(el('rsp-saveinstaller').disabled);
            """);
        Assert.That(r, Is.EqualTo(
            "Differences;Differences|Differences,Put Back|true|" +
            "Differences,Put Back,Delete;Differences,Put Back(off),Delete|Differences,Put Back,Delete|false"));
    }

    [Test]
    public void The_buttons_ask_first_then_send_the_host_s_commands()
    {
        var r = Run($$"""
            statusBar = { installerLock: { pinSet: true, locked: false, items: 8 } };
            el('fm-restore').press();
            RestorePointsPage.set({{State}});
            el('rsp-make').press();
            const first = el('rsp-list').children[0].children[1];
            first.children[1].press();                     // Put Back
            first.children[2].press();                     // Delete
            first.children[0].press();                     // Differences
            const looking = el('rsp-diff').hidden + ' ' + el('rsp-diff-more').textContent;
            el('rsp-installer').children[0].children[1].children[1].press();   // the installer's Put Back: closes the differences
            el('rsp-saveinstaller').press();
            out(opened.join(',') + '|' + sent.join(',') + '|' + confirms.length + '|' + looking + '|' + el('rsp-diff').hidden);
            """);
        Assert.That(r, Is.EqualTo(
            "restore|restore.make,restore.apply|20261219-163000-beforeSteerWizard,restore.delete|20261219-163000-beforeSteerWizard," +
            "restore.diff|20261219-163000-beforeSteerWizard,restore.apply|installer,restore.saveInstaller|4|false Looking…|true"));
    }

    [Test]
    public void The_differences_are_shown_when_the_host_sends_them_for_the_point_asked()
    {
        var r = Run($$"""
            statusBar = { installerLock: null };
            el('fm-restore').press();
            const s = {{State}};
            RestorePointsPage.set(s);
            el('rsp-list').children[0].children[1].children[0].press();
            s.diff = { id: '20261219-163000-beforeSteerWizard', more: 2,
                       rows: [ { what: 'AutoSteer Maxxum 135', key: 'WasOffset', now: '3', then: '210' },
                               { what: 'Tool Sprayer', key: '', now: 'made since', then: 'left as it is' } ] };
            RestorePointsPage.set(s);
            out(el('rsp-diff-rows').children.map(tr => tr.children.map(td => td.textContent).join('/')).join(';') + '|' + el('rsp-diff-more').textContent);
            """);
        Assert.That(r, Is.EqualTo("AutoSteer Maxxum 135/WasOffset/3/210;Tool Sprayer/(the whole file)/made since/left as it is|2 more not shown."));
    }

    [Test]
    public void A_steering_is_set_up_when_its_WAS_zero_or_counts_are_not_the_defaults_and_only_with_a_host_that_keeps_points()
    {
        var r = Run($$"""
            config = { autosteer: { wasOffset: 0, countsPerDegree: 100 } };
            out(restoreSteerSetUp());
            RestorePointsPage.set({{State}});
            out(restoreSteerSetUp());
            config.autosteer.wasOffset = 210;
            out(restoreSteerSetUp());
            config.autosteer.wasOffset = 0; config.autosteer.countsPerDegree = 118.5;
            out(restoreSteerSetUp());
            """);
        Assert.That(r, Is.EqualTo("falsefalsetruetrue"));
    }

    [Test]
    public void The_page_has_its_menu_button_panel_and_script_and_the_wizard_and_reset_say_a_point_is_kept()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var wizards = File.ReadAllText(Path.Combine(WwwRoot(), "js", "wizards.js"));
        var menu = File.ReadAllText(Path.Combine(WwwRoot(), "js", "app-menu.js"));
        int lockScript = html.IndexOf("/js/installer-lock.js", StringComparison.Ordinal);
        int restoreScript = html.IndexOf("/js/restore-points.js", StringComparison.Ordinal);
        int frameScript = html.IndexOf("/js/frame.js", StringComparison.Ordinal);
        Assert.Multiple(() =>
        {
            foreach (var id in new[] { "fm-restore", "restore", "rsp-installer", "rsp-saveinstaller", "rsp-saveinstaller-hint", "rsp-make",
                         "rsp-diff", "rsp-diff-title", "rsp-diff-rows", "rsp-diff-more", "rsp-diff-apply", "rsp-diff-close", "rsp-list", "rsp-kept" })
                Assert.That(html, Does.Contain($"id=\"{id}\""), id);
            Assert.That(Regex.IsMatch(html, @"<[^>]*\bid=""fm-restore""[^>]*\bdata-il="), Is.False, "the way to the installer's setup is never locked");
            Assert.That(restoreScript, Is.GreaterThan(lockScript), "after installer-lock.js, whose installerLocked it uses");
            Assert.That(restoreScript, Is.LessThan(frameScript));
            Assert.That(wizards, Does.Contain("restoreSteerSetUp()").And.Contain("openSteerWizard(true)"));
            Assert.That(menu, Does.Contain("They are kept as a restore point first"));
        });
    }

    [Test]
    public void The_lock_names_putting_back_a_restore_point_in_its_Resets_part()
    {
        var resets = InstallerLock.All.Single(i => i.Item == InstallerLockItem.Resets);
        Assert.That(resets.Name, Does.Contain("restore point"));
    }

    // The page was first given the id rp-list, which the Recorded Path panel already had: getElementById found
    // that one, so the points were drawn into the recorded paths' list and Restore Settings showed none.
    [Test]
    public void Every_id_in_the_page_is_given_once()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var twice = Regex.Matches(html, "\\sid=\"([^\"]+)\"").Select(m => m.Groups[1].Value)
            .GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.That(twice, Is.Empty, "ids given more than once in index.html");
    }

    // restore-points.js with the page's elements and helpers stood in for.
    private static string Run(string body)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "restore-points.js"));
        var script = new StringBuilder("""
            let statusBar = null, config = null, connState = 'connected';
            const sent = [], confirms = [], opened = [];
            const transport = { send: c => sent.push(c) };
            const tr = (s, v) => s.replace(/\{(\w+)\}/g, (_, k) => (v && k in v ? String(v[k]) : '{' + k + '}'));
            const showConfirm = (t, m, yes) => { confirms.push(t + ': ' + m); yes(); };
            const LN_NAV_PANELS = [];
            const installerLocked = key => {
              const il = statusBar && statusBar.installerLock;
              return !!(il && il.pinSet && il.locked && key === 'resets' && (il.items & 8));
            };
            class El {
              constructor(id) {
                this.id = id; this.cls = new Set(); this.children = []; this.handlers = {};
                this.hidden = false; this.disabled = false; this.textContent = ''; this.onpointerdown = null;
              }
              get classList() {
                const s = this.cls;
                return { add: c => s.add(c), remove: c => s.delete(c), contains: c => s.has(c) };
              }
              set className(v) { this.cls = new Set(v.split(' ').filter(Boolean)); }
              get className() { return [...this.cls].join(' '); }
              set innerHTML(v) { this.children = []; }
              appendChild(c) { this.children.push(c); return c; }
              append(...cs) { this.children.push(...cs); }
              addEventListener(t, f) { (this.handlers[t] ||= []).push(f); }
              press() {
                const e = { type: 'pointerdown', stopPropagation() {} };
                for (const f of this.handlers.pointerdown || []) f(e);
                if (this.onpointerdown) this.onpointerdown(e);
              }
            }
            const byId = new Map();
            const el = id => { if (!byId.has(id)) byId.set(id, new El(id)); return byId.get(id); };
            const document = { getElementById: el, createElement: () => new El('') };
            const lnOpen = (id, nav, onOpen) => { opened.push(id); el(id).classList.add('open'); if (onOpen) onOpen(); };
            const buttons = row => row.children[1].children.map(b => b.textContent + (b.disabled ? '(off)' : '')).join(',');

            """);
        script.AppendLine(js);
        script.AppendLine("const out = v => process.stdout.write(String(v));");
        script.AppendLine(body);
        return Node(script.ToString());
    }

    private static string RunTransport(byte[] frame)
    {
        string hello = Convert.ToBase64String(WireCodec.EncodeHello("c1", SwitchedFeature.WebCards));
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "transport.js"));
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
        script.AppendLine(js);
        script.AppendLine($$"""
            const out = v => process.stdout.write(String(v));
            const deliver = (s, b64) => { const b = Buffer.from(b64, 'base64'); s.onmessage({ data: b.buffer.slice(b.byteOffset, b.byteOffset + b.length) }); };
            window.RemoteTransport.create({
              onRestorePoints: s => out('v=' + s.version + ' installer=' + s.installer.id + ' points=' + s.points.length + ' kept=' + s.kept.automatic + '|'),
            }).start();
            sockets[0].readyState = 1; sockets[0].onopen();
            deliver(sockets[0], '{{hello}}');
            deliver(sockets[0], '{{Convert.ToBase64String(frame)}}');
            """);
        return Node(script.ToString());
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-restorepoints-" + Guid.NewGuid().ToString("N") + ".js");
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
