// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>The screens are given every row of the job SureTrack steers along, and none without one.</summary>
[TestFixture, NonParallelizable] // the data folder and the static configuration store
public class SureTrackRowsWiringTests : SureTrackOnBackend
{
    protected override void AddTracks() { }

    [Test]
    public void The_job_chosen_gives_the_screens_every_one_of_its_rows()
    {
        var before = _server.SureTrackRowsProvider!()!.Value;
        Assert.That(before.Rows, Is.Empty);

        // Two passes of four rows.
        UseJob("Planting", Enumerable.Range(0, 8).Select(r => Track.FromRow("R" + r,
            new List<Vec3> { new(r * 0.762, 0, 0), new(r * 0.762, 100, 0) }, new RowMetadata("s", "S", 0.762, 1 + r / 4, r % 4, 4))).ToArray());

        var rows = _server.SureTrackRowsProvider!()!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(rows.Version, Is.Not.EqualTo(before.Version), "sent again");
            Assert.That(rows.Spacing, Is.EqualTo(0.762).Within(1e-9));
            Assert.That(rows.Rows.Select(r => Math.Round(r[0].Easting, 3)).Order(), Is.EqualTo(Enumerable.Range(0, 8).Select(r => Math.Round(r * 0.762, 3))));
            Assert.That(_server.SureTrackRowsProvider!()!.Value.Version, Is.EqualTo(rows.Version), "and only when they change");
        });
    }
}
