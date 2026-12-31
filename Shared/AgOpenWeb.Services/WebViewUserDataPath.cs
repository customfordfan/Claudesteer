// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;

namespace AgOpenWeb.Services;

/// <summary>
/// Resolves the per-user folder where the desktop launcher stores its WebView2 user data
/// (<c>EBWebView</c>) so WebView2 never writes into the program folder. Standard and elevated
/// (Administrator) launches use separate subfolders so an accidental "Run as administrator"
/// cannot leave admin-owned files that block later normal launches.
/// </summary>
public static class WebViewUserDataPath
{
    public static string Resolve(string? localAppData, string? tempPath, bool isElevated)
    {
        var root = !string.IsNullOrWhiteSpace(localAppData)
            ? localAppData
            : !string.IsNullOrWhiteSpace(tempPath)
                ? tempPath
                : Path.GetTempPath();
        return Path.Combine(root, "AgOpenWeb", isElevated ? "WebView2-Admin" : "WebView2");
    }

    public static string ForCurrentUser(bool isElevated) =>
        Resolve(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.GetTempPath(),
            isElevated);

    /// <summary>
    /// Copies what the page keeps of its own (its local storage: folded bars, language) from the window's folder of
    /// before this one (<paramref name="oldFolder"/>, Photino's default) into <paramref name="newFolder"/>, once: only
    /// while the new one has none. The old folder is left as it is. Never throws: without it the page starts with its
    /// defaults.
    /// </summary>
    public static void CarryOverPageStorage(string oldFolder, string newFolder)
    {
        var part = Path.Combine("EBWebView", "Default", "Local Storage", "leveldb");
        var from = Path.Combine(oldFolder, part);
        var to = Path.Combine(newFolder, part);
        var copying = to + ".copying";
        try
        {
            if (!Directory.Exists(from) || Directory.Exists(to)) return;
            if (Directory.Exists(copying)) Directory.Delete(copying, true);
            Directory.CreateDirectory(copying);
            foreach (var file in Directory.EnumerateFiles(from))
                if (Path.GetFileName(file) != "LOCK") // the browser's own lock, made again by the new one
                    File.Copy(file, Path.Combine(copying, Path.GetFileName(file)));
            Directory.Move(copying, to); // whole or not at all
        }
        catch (Exception)
        {
            try { if (Directory.Exists(copying)) Directory.Delete(copying, true); } catch { /* left behind, harmless */ }
        }
    }
}
