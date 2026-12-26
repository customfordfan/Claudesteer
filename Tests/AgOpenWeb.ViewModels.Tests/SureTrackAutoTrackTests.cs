// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.ViewModels.SureTrack;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The Auto Track button while the SureTrack passes steer: refused, and the operator told why (fork only,
/// <see cref="SureTrackController.RefusesAutoTrack"/>). Pressed as a screen presses it.
/// </summary>
[TestFixture, NonParallelizable] // the backend's state lease sets the statics (ConfigurationStore.Instance)
public class SureTrackAutoTrackTests : SureTrackOnBackend
{
    private const string Refusal = "Not available while \"Guide With SureTrack\" is active";

    private Track _line = null!;

    protected override void AddTracks()
    {
        _line = new Track { Name = "AB", Type = TrackType.ABLine, Points = new List<Vec3> { new(20, 0, 0), new(20, 100, 0) } };
        _vm.SavedTracks.Add(_line);
        for (int i = 0; i < 4; i++)
            _vm.SavedTracks.Add(Track.FromRow($"Row {i + 1}", new List<Vec3> { new(i, 0, 0), new(i, 50, 0), new(i, 100, 0) }));
    }

    [Test]
    public void While_the_passes_steer_a_press_is_refused_and_told()
    {
        Press("suretrack.guideEnable");
        Assert.That(_sp.GetRequiredService<SureTrackController>().OwnsSteering, Is.True, "guiding");
        Press("track.autoTrack");
        Assert.Multiple(() =>
        {
            Assert.That(_told, Is.EqualTo(new[] { Refusal }));
            Assert.That(_vm.IsAutoTrackEnabled, Is.False);
        });
    }

    [Test]
    public void Without_them_it_goes_on_as_always()
    {
        Press("track.autoTrack");
        Assert.That(_vm.IsAutoTrackEnabled, Is.True);
        Press("track.autoTrack");
        Press("suretrack.guideEnable");
        OnHost(() => _vm.SelectedTrack = _line); // another line chosen over the passes
        Press("track.autoTrack");
        Assert.Multiple(() =>
        {
            Assert.That(_vm.IsAutoTrackEnabled, Is.True, "the operator's own line steers, not the passes");
            Assert.That(_told, Is.Empty);
        });
    }
}
