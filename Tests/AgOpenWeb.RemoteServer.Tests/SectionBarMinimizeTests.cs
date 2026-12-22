// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The section strip folds down to a dotted line (js/overlays.js, js/bars.js): a view change only, kept in the browser,
/// that needs no control and sends nothing, so the master Auto / On buttons on the right bar are untouched.
/// </summary>
[TestFixture]
public class SectionBarMinimizeTests
{
    [Test]
    public void The_strip_has_a_handle_that_folds_it_without_sending_a_command()
    {
        var overlays = Read("js", "overlays.js");
        var bars = Read("js", "bars.js");
        var css = Read("css", "map-hud.css");
        Assert.That(overlays, Does.Contain("sec-handle"));
        Assert.That(overlays, Does.Contain("localStorage.setItem(SEC_MIN_KEY"));
        Assert.That(css, Does.Contain("#sectionbar.minimized .sec-row"));
        Assert.That(css, Does.Not.Contain("dotted"), "a collapse arrow, not a dotted line");
        var handler = bars.Substring(bars.IndexOf("closest('.sec-handle')", StringComparison.Ordinal));
        handler = handler.Substring(0, handler.IndexOf('\n'));
        Assert.That(handler, Does.Contain("setSectionBarMinimized"));
        Assert.That(handler, Does.Not.Contain("transport.send"));
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { WwwRoot() }.Concat(parts).ToArray()));

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null);
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
