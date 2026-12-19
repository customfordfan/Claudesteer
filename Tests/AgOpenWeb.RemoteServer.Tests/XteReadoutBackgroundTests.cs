// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A background behind the light bar's distance from the line (fork only, Fork Extras › xteBackground): in the heading-up
/// and 3D views the guidance line runs up the middle of the screen, through the digits, and in day mode the dark digits
/// were lost on it (an installer, 19 Dec 2026). The background is drawn by <c>::after</c>, so the readout's own width,
/// which places the light bar's cells (<c>updateLightbarText</c> measures <c>.lb-core</c>), stays as it was.
/// </summary>
[TestFixture]
public class XteReadoutBackgroundTests
{
    private static string Css() => File.ReadAllText(Path.Combine(WwwRoot(), "css", "fork-extras.css")).Replace("\r\n", "\n");

    [Test]
    public void The_readout_gets_a_panel_coloured_background_behind_it_while_the_extra_is_on()
    {
        var css = Css();
        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain("body:not(.fx-off-xteBackground) #lb .lb-core::after {"));
            Assert.That(css, Does.Contain("background: var(--panel);"), "the panel's colour, day and night");
            Assert.That(css, Does.Contain("z-index: -1; pointer-events: none;"), "behind the digits, never in the way of a tap");
            Assert.That(css, Does.Contain("body:not(.fx-off-xteBackground) #lb .lb-core { isolation: isolate; text-shadow: none; }"),
                "the background stays behind the readout's own digits, not behind the map");
            Assert.That(css, Does.Contain("body:not(.fx-off-xteBackground) #lb .lb-avg { text-shadow: 0 1px 2px #000; }"),
                "the yellow average beside it keeps its shadow");
        });
    }

    [Test]
    public void The_readouts_width_that_places_the_light_bars_cells_is_not_changed()
    {
        // A padding or a border on .lb-core would widen what updateLightbarText measures and move the cells.
        var css = System.Text.RegularExpressions.Regex.Replace(Css(), @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        var rules = css.Split('}')
            .Where(r => r.Contains("xteBackground") && r.Contains(".lb-core") && !r.Contains("::after"))
            .ToList();
        Assert.That(rules, Is.Not.Empty);
        foreach (var r in rules)
            Assert.That(r, Does.Not.Contain("padding").And.Not.Contain("border").And.Not.Contain("width"), r);
    }

    [Test]
    public void It_is_on_by_definition_and_switched_from_the_Fork_Extras_page()
    {
        var info = ForkExtras.Find("xteBackground");
        Assert.That(info, Is.Not.Null);
        Assert.That(info!.OffByDefault, Is.False, "on: the digits were hard to read");
        var page = File.ReadAllText(Path.Combine(WwwRoot(), "js", "fork-extras.js"));
        Assert.That(page, Does.Contain("{ key: 'xteBackground', bit: FX.XTE_BACKGROUND, group: 'map',"));
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
