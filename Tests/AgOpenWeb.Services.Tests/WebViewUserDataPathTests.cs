// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using AgOpenWeb.Services;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

[TestFixture]
public class WebViewUserDataPathTests
{
    [Test]
    public void Normal_user_uses_WebView2_folder_under_LocalAppData()
    {
        var path = WebViewUserDataPath.Resolve(@"C:\Users\Farmer\AppData\Local", @"C:\Temp", isElevated: false);
        Assert.That(path, Is.EqualTo(Path.Combine(@"C:\Users\Farmer\AppData\Local", "AgOpenWeb", "WebView2")));
    }

    [Test]
    public void Elevated_launch_uses_separate_WebView2_Admin_folder()
    {
        var normal = WebViewUserDataPath.Resolve(@"C:\Users\Farmer\AppData\Local", @"C:\Temp", isElevated: false);
        var admin = WebViewUserDataPath.Resolve(@"C:\Users\Farmer\AppData\Local", @"C:\Temp", isElevated: true);
        Assert.That(admin, Is.EqualTo(Path.Combine(@"C:\Users\Farmer\AppData\Local", "AgOpenWeb", "WebView2-Admin")));
        Assert.That(admin, Is.Not.EqualTo(normal));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Blank_LocalAppData_falls_back_to_temp_path(string? localAppData)
    {
        var normal = WebViewUserDataPath.Resolve(localAppData, @"C:\Temp", isElevated: false);
        var admin = WebViewUserDataPath.Resolve(localAppData, @"C:\Temp", isElevated: true);
        Assert.That(normal, Is.EqualTo(Path.Combine(@"C:\Temp", "AgOpenWeb", "WebView2")));
        Assert.That(admin, Is.EqualTo(Path.Combine(@"C:\Temp", "AgOpenWeb", "WebView2-Admin")));
    }

    [Test]
    public void The_screens_choices_are_carried_over_once_and_the_old_ones_kept()
    {
        var root = Path.Combine(Path.GetTempPath(), "webview-" + Path.GetRandomFileName());
        const string part = "EBWebView/Default/Local Storage/leveldb";
        string old = Path.Combine(root, "old"), now = Path.Combine(root, "new");
        try
        {
            Assert.DoesNotThrow(() => WebViewUserDataPath.CarryOverPageStorage(old, now), "nothing to carry");
            Directory.CreateDirectory(Path.Combine(old, part));
            File.WriteAllText(Path.Combine(old, part, "000003.log"), "folded");
            File.WriteAllText(Path.Combine(old, part, "LOCK"), "");
            WebViewUserDataPath.CarryOverPageStorage(old, now);
            Assert.That(File.ReadAllText(Path.Combine(now, part, "000003.log")), Is.EqualTo("folded"));
            Assert.That(File.Exists(Path.Combine(now, part, "LOCK")), Is.False);
            Assert.That(File.Exists(Path.Combine(old, part, "000003.log")), Is.True);

            File.WriteAllText(Path.Combine(now, part, "000003.log"), "unfolded since");
            WebViewUserDataPath.CarryOverPageStorage(old, now);
            Assert.That(File.ReadAllText(Path.Combine(now, part, "000003.log")), Is.EqualTo("unfolded since"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
