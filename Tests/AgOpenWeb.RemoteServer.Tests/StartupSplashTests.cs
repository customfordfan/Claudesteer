// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using SkiaSharp;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// While the app starts, every head shows the app's logo above "Starting AgOpenWeb…" (a tester, 20 Dec
/// 2026: AgOpenGPS's Android app shows its logo while it loads, AgOpenWeb only a line of text, on
/// Android, iOS and the desktop window alike). The logo is the web app's own icon, read from the
/// RemoteServer assembly (<see cref="StartupSplash"/>), so it is the logo the app's icon has.
/// </summary>
[TestFixture]
public class StartupSplashTests
{
    [Test]
    public void The_logo_is_the_apps_own_icon()
    {
        var png = StartupSplash.Logo;
        Assert.That(png, Is.Not.Null, "the logo is read from the assembly");
        var onDisk = File.ReadAllBytes(Path.Combine(RepoRoot(), "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons", "appicon-512.png"));
        Assert.That(png, Is.EqualTo(onDisk), "the web app's icon, as Tools/app-icons.py makes it");
        using var logo = SKBitmap.Decode(png);
        Assert.That(logo, Is.Not.Null, "it decodes");
        Assert.That(logo.Width, Is.GreaterThanOrEqualTo(StartupSplash.LogoSize * 3), "sharp at 3x the size it is shown");
        Assert.That(logo.GetPixel(0, 0).Alpha, Is.EqualTo(0), "the logo cut out, so it sits on the splash's dark blue");
        AppIconTests.AssertIsTheLogo(logo, "the splash's logo");
    }

    [Test]
    public void The_desktop_splash_page_shows_the_logo_above_its_text()
    {
        var html = StartupSplash.Html(StartupSplash.StartingText);
        var img = Regex.Match(html, "<img src=\"data:image/png;base64,([A-Za-z0-9+/=]+)\" alt=\"AgOpenWeb\" width=\"" + StartupSplash.LogoSize + "\" height=\"" + StartupSplash.LogoSize + "\">");
        Assert.That(img.Success, Is.True, "the logo, inline: the page is loaded before any server is up");
        Assert.That(Convert.FromBase64String(img.Groups[1].Value), Is.EqualTo(StartupSplash.Logo), "the app's logo");
        int text = html.IndexOf("<p>Starting AgOpenWeb…</p>", StringComparison.Ordinal);
        Assert.That(text, Is.GreaterThan(img.Index), "the text under the logo");
        Assert.That(html, Does.Contain("background:#0b1020"), "on the page's dark blue, as before");

        var failed = StartupSplash.Html("AgOpenWeb failed to start.\n\n<b>port 5174 in use</b>");
        Assert.That(failed, Does.Contain("&lt;b&gt;port 5174 in use&lt;/b&gt;"), "the text is written as text, never markup");
        Assert.That(failed, Does.Contain("<img src=\"data:image/png;base64,"), "a start that failed still shows the logo");
    }

    [Test]
    public void Every_head_shows_the_logo_while_it_starts()
    {
        var root = RepoRoot();
        var desktop = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Desktop", "Launcher", "LauncherEntry.cs"));
        Assert.That(desktop, Does.Contain("SplashHtml(string text) => AgOpenWeb.RemoteServer.StartupSplash.Html(text)"),
            "the desktop window's page");

        var android = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Android", "MainActivity.cs"));
        Assert.That(android, Does.Contain("AgOpenWeb.RemoteServer.StartupSplash.Logo")
            .And.Contain("BitmapFactory.DecodeByteArray(png, 0, png.Length)")
            .And.Contain("splash.AddView(logo, new LinearLayout.LayoutParams(size, size)"), "Android's splash");
        Assert.That(android.IndexOf("splash.AddView(logo", StringComparison.Ordinal),
            Is.LessThan(android.IndexOf("splash.AddView(splashText", StringComparison.Ordinal)), "Android: the logo above the text");

        var ios = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.iOS", "LauncherViewController.cs"));
        Assert.That(ios, Does.Contain("AgOpenWeb.RemoteServer.StartupSplash.Logo")
            .And.Contain("UIImage.LoadFromData(NSData.FromArray(png))"), "iOS's splash");
        Assert.That(ios.IndexOf("stack.AddArrangedSubview(logo)", StringComparison.Ordinal),
            Is.LessThan(ios.IndexOf("stack.AddArrangedSubview(splashText)", StringComparison.Ordinal)).And.GreaterThan(0),
            "iOS: the logo above the text");

        foreach (var head in new[] { android, ios })
            Assert.That(head, Does.Not.Contain("Text = \"Starting AgOpenWeb…\""), "the text alone, as before, is gone");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln")))
            dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }
}
