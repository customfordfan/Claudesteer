// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Pipeline;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// The guard that takes AutoSteer off with the tractor's pivot in an obstacle that is not driven through
/// (<see cref="GpsPipelineService.TractorInObstacle"/>, fork only): any level, any choice but Drive through, more than
/// <see cref="HardFenceGuard.ObstacleMargin"/> in. The cycle through the planner: <c>PlannedGoAroundTests</c>.
/// </summary>
[TestFixture]
public class TractorInObstacleTests
{
    private static BoundaryPolygon Square(double e0, double n0, ObstacleLevel level = ObstacleLevel.Soft,
        ObstacleAction at = ObstacleAction.GoRound) => new()
    {
        Points = new[] { (e0, n0), (e0 + 10, n0), (e0 + 10, n0 + 10), (e0, n0 + 10) }
            .Select(p => new BoundaryPoint(p.Item1, p.Item2, 0)).ToList(),
        Level = level,
        AtObstacle = at,
    };

    private static Boundary With(params BoundaryPolygon[] obstacles)
    {
        var b = new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = new[] { (-100.0, -100.0), (100.0, -100.0), (100.0, 100.0), (-100.0, 100.0) }
                    .Select(p => new BoundaryPoint(p.Item1, p.Item2, 0)).ToList(),
            },
        };
        foreach (var o in obstacles) b.InnerBoundaries.Add(o);
        return b;
    }

    [TestCase(0.29, -1)]
    [TestCase(0.31, 0)]
    [TestCase(5.0, 0)]
    [TestCase(-1.0, -1)]
    public void The_pivot_counts_only_more_than_the_margin_in(double inBy, int expected)
    {
        // The square's south edge on N 0: a point inBy north of it, in the middle of the edge.
        Assert.That(GpsPipelineService.TractorInObstacle(With(Square(0, 0)), 5, inBy), Is.EqualTo(expected));
    }

    [TestCase(ObstacleLevel.Soft, ObstacleAction.GoRound, 0)]
    [TestCase(ObstacleLevel.Soft, ObstacleAction.Turn, 0)]
    [TestCase(ObstacleLevel.Hard, ObstacleAction.GoRound, 0)]
    [TestCase(ObstacleLevel.Hard, ObstacleAction.Turn, 0)]
    [TestCase(ObstacleLevel.Low, ObstacleAction.GoRound, 0)]
    [TestCase(ObstacleLevel.Soft, ObstacleAction.DriveThrough, -1)]
    [TestCase(ObstacleLevel.Hard, ObstacleAction.DriveThrough, -1)]
    public void Every_obstacle_counts_but_one_driven_through(ObstacleLevel level, ObstacleAction at, int expected)
    {
        Assert.That(GpsPipelineService.TractorInObstacle(With(Square(0, 0, level, at)), 5, 5), Is.EqualTo(expected));
    }

    [Test]
    public void The_obstacle_the_tractor_is_in_is_named()
    {
        var boundary = With(Square(-50, -50), Square(20, 20), Square(0, 0));
        Assert.Multiple(() =>
        {
            Assert.That(GpsPipelineService.TractorInObstacle(boundary, 5, 5), Is.EqualTo(2));
            Assert.That(GpsPipelineService.TractorInObstacleReason(2), Is.EqualTo("AutoSteer off: the tractor is in Inner 3. Steer by hand."));
        });
    }

    [Test]
    public void An_outline_of_fewer_than_three_corners_and_a_point_that_is_no_number_are_in_none()
    {
        var line = new BoundaryPolygon { Points = { new BoundaryPoint(0, 0, 0), new BoundaryPoint(10, 10, 0) } };
        Assert.Multiple(() =>
        {
            Assert.That(GpsPipelineService.TractorInObstacle(With(line), 5, 5), Is.EqualTo(-1));
            Assert.That(GpsPipelineService.TractorInObstacle(With(Square(0, 0)), double.NaN, 5), Is.EqualTo(-1));
        });
    }
}
