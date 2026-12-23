// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// SureTrack (from GeminiSteer): its settings end the Config frame's tail and its rows, row sets and passes end the Scene
/// frame, after every field written before them, so a page from before reads every byte it knows where it was.
/// </summary>
[TestFixture]
public class SureTrackFrameTests
{
    /// <summary>Its bytes at the end of the Config frame: row capture (u8, f64, f64), the row units (i32, f64, f64, f64),
    /// then the cross-width guidance (i32, u8, i32, u8).</summary>
    public const int ConfigTail = 1 + 8 + 8 + 4 + 8 + 8 + 8 + 4 + 1 + 4 + 1;

    /// <summary>Its bytes at the end of the Scene frame with no rows and no tracks: the row paths' count, recording,
    /// the track list's count, the active row set's name (empty), the pass count and number, the passes' count, the
    /// guess rows' count and the row sets' count.</summary>
    public const int SceneTail = 4 + 1 + 4 + 4 + 4 + 4 + 4 + 4 + 4;

    [Test]
    public void Its_settings_end_the_config_frame()
    {
        var config = new ConfigurationStore();
        var p = TramPassFrameTests.Projector(config, new ApplicationState());
        byte[] byDefinition = WireCodec.EncodeConfig(p.BuildConfig());
        long before = p.ConfigFingerprint();
        config.Tool.SureTrackRowCount = 16;
        config.Tool.SureTrackRowPhaseShift = 3;
        Assert.That(p.ConfigFingerprint(), Is.Not.EqualTo(before), "a change sends the frame again");
        byte[] set = WireCodec.EncodeConfig(p.BuildConfig());
        int rows = set.Length - ConfigTail + 1 + 8 + 8;
        int shift = set.Length - 1 - 4;
        Assert.Multiple(() =>
        {
            Assert.That(BitConverter.ToInt32(byDefinition, rows), Is.EqualTo(ToolConfig.DefaultSureTrackRowCount));
            Assert.That(BitConverter.ToInt32(set, rows), Is.EqualTo(16));
            Assert.That(BitConverter.ToInt32(set, shift), Is.EqualTo(3));
            Assert.That(set[..^ConfigTail], Is.EqualTo(byDefinition[..^ConfigTail]), "every byte before them as before");
        });

        var codec = File.ReadAllText(Path.Combine(RepoRoot(), "Shared", "AgOpenWeb.RemoteServer", "WireCodec.cs")).Replace("\r\n", "\n");
        var encode = codec[codec.IndexOf("public static byte[] EncodeConfig(", StringComparison.Ordinal)..];
        encode = encode[..encode.IndexOf("return ms.ToArray();", StringComparison.Ordinal)].TrimEnd();
        Assert.That(encode, Does.EndWith("DB(a.SureTrackShowGuessRows);"), "last in the frame (a setting added later goes after it)");
    }

    [Test]
    public void With_no_rows_the_scene_frame_ends_with_empty_lists()
    {
        var p = TramPassFrameTests.Projector(new ConfigurationStore(), new ApplicationState());
        byte[] scene = WireCodec.EncodeScene(p.BuildScene(1));
        Assert.That(scene[^SceneTail..], Is.EqualTo(new byte[SceneTail]), "nothing recorded, no row set, not guiding");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }
}
