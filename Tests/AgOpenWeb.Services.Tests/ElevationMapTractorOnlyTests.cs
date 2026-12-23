// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The elevation map (elevation.bin and the live ground points) is built only from the tractor's own receiver.
/// The implement's receiver moves with the working height, so its height is not ground. This holds the wiring:
/// the only code that writes ground points or feeds the ground map is the tractor's GPS cycle path.
/// </summary>
[TestFixture]
public class ElevationMapTractorOnlyTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln")))
            dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }

    private static string[] FilesCalling(string root, string call) =>
        Directory.EnumerateFiles(Path.Combine(root, "Shared"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(f => File.ReadAllText(f).Contains(call))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(f => f)
            .ToArray();

    [Test]
    public void The_ground_file_is_written_only_by_the_ground_map()
    {
        var files = FilesCalling(RepoRoot(), "GroundFile.Open(");
        Assert.That(files, Is.EqualTo(new[] { "Shared/AgOpenWeb.Services/Fields/GroundExport.cs", "Shared/AgOpenWeb.Services/Fields/TerrainSurfaceService.cs" }),
            "The ground file's points must come from the tractor's position only (the export only reads); check what now opens it.");
    }

    [Test]
    public void The_ground_map_is_fed_only_from_the_tractor_cycle_result()
    {
        var files = FilesCalling(RepoRoot(), "CycleCompleted += terrain.OnCycle");
        Assert.That(files, Is.EqualTo(new[] { "Shared/AgOpenWeb.RemoteWiring/WebBackend.cs" }),
            "The ground map must be fed only from the tractor's GPS cycle result.");
    }

    [Test]
    public void The_implement_GPS_service_never_writes_to_the_ground_map()
    {
        var root = RepoRoot();
        var implementDir = Path.Combine(root, "Shared", "AgOpenWeb.Services", "Implement");
        foreach (var file in Directory.EnumerateFiles(implementDir, "*.cs"))
        {
            var src = File.ReadAllText(file);
            Assert.That(src.Contains("TerrainSurfaceService") || src.Contains("GroundFile"), Is.False,
                $"{Path.GetFileName(file)} must not touch the elevation log or the ground map.");
        }
    }
}
