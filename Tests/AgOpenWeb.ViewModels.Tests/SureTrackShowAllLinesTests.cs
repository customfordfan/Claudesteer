// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.ViewModels.SureTrack;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// SureTrack in the "show all lines" view (fork only, <see cref="SureTrackLineList"/>): the passes driven in place of
/// every planted row, whether the guidance is on or not, and one picked is the one steered.
/// </summary>
[TestFixture, NonParallelizable] // the backend's state lease sets the statics (ConfigurationStore.Instance)
public class SureTrackShowAllLinesTests : SureTrackOnBackend
{
    private const int RowsInPass = 8;
    private const double Spacing = 0.75;

    private SureTrackLineList List => _sp.GetRequiredService<SureTrackLineList>();
    private ISureTrackGuidanceService Guidance => _sp.GetRequiredService<ISureTrackGuidanceService>();

    // Place 0: an AB line. 1 to 24: three passes of eight rows planted side by side. 25: a row recorded by hand.
    protected override void AddTracks()
    {
        var tool = _sp.GetRequiredService<Models.Configuration.ConfigurationStore>();
        tool.NumSections = 1;
        tool.Tool.SetSectionWidth(0, RowsInPass * Spacing * 100);
        _vm.SavedTracks.Add(new Track { Name = "AB", Type = TrackType.ABLine, Points = new List<Vec3> { new(-50, 0, 0), new(-50, 200, 0) } });
        AddPasses("a", "Corn", 0);
        _vm.SavedTracks.Add(Row("Row 1", 100, null));
    }

    private void AddPasses(string id, string name, double e0)
    {
        for (int pass = 0; pass < 3; pass++)
            for (int row = 0; row < RowsInPass; row++)
                _vm.SavedTracks.Add(Row($"{name} {pass}.{row}", e0 + (pass * RowsInPass + row) * Spacing,
                    new RowMetadata(id, name, Spacing, pass + 1, row, RowsInPass)));
    }

    private static Track Row(string name, double e, RowMetadata? meta) =>
        Track.FromRow(name, new List<Vec3> { new(e, 0, 0), new(e, 100, 0), new(e, 200, 0) }, meta);

    private static double MiddleOfPass(int pass) => (pass * RowsInPass + (RowsInPass - 1) / 2.0) * Spacing;

    private SureTrackLineList.Lines Build()
    {
        SureTrackLineList.Lines made = null!;
        OnHost(() => made = List.Build());
        return made;
    }

    private static SureTrackLineList.Line At(SureTrackLineList.Lines lines, double e) =>
        lines.Passes.Single(l => Math.Abs(l.Track.Points[0].Easting - e) < 0.1);

    private static string Index(SureTrackLineList.Line line) => line.Index.ToString(CultureInfo.InvariantCulture);

    [Test]
    public void The_passes_stand_for_the_planted_rows_with_the_guidance_off()
    {
        var lines = Build();
        Assert.Multiple(() =>
        {
            Assert.That(lines.Passes.Select(l => l.Track.Points[0].Easting).OrderBy(e => e),
                Is.EqualTo(new[] { MiddleOfPass(0), MiddleOfPass(1), MiddleOfPass(2) }).Within(0.05));
            Assert.That(lines.Passes.All(l => l.Index < 0 && l.Visible && !l.Active), Is.True);
            Assert.That(lines.RowsCovered.OrderBy(i => i), Is.EqualTo(Enumerable.Range(1, 24)), "the row recorded by hand is a line of its own");
            Assert.That(Guidance.IsEnabled, Is.False, "looking turns nothing on");
            Assert.That(lines.Only, Is.False, "AB lines and curves are still listed");
            Assert.That(_vm.SelectedTrack, Is.Null);
        });
    }

    [Test]
    public void One_picked_turns_the_guidance_on_and_is_the_pass_chosen()
    {
        Press("track.pickAny", Index(At(Build(), MiddleOfPass(2))));
        Assert.Multiple(() =>
        {
            Assert.That(Guidance.OwnsTrack(_vm.SelectedTrack), Is.True);
            Assert.That(_vm.SelectedTrack!.Points[0].Easting, Is.EqualTo(MiddleOfPass(2)).Within(0.05));
            Assert.That(_told, Is.Empty);
        });
        Assert.That(At(Build(), MiddleOfPass(2)).Active, Is.True, "the view shows it in use");
    }

    [Test]
    public void One_picked_while_guiding_is_chosen_and_kept_until_the_tractor_is_on_it()
    {
        OnHost(() => _sp.GetRequiredService<SureTrackController>().Start()); // as the backend does: it looks after each fix
        Press("suretrack.guideEnable");
        var lines = Build();
        Assert.That(lines.RowsCovered.OrderBy(i => i), Is.EqualTo(Enumerable.Range(1, 25)), "every row shown is guided over");
        Assert.That(lines.Only, Is.True, "while the passes steer only SureTrack lines are listed");
        var far = At(lines, MiddleOfPass(2));

        Drive(MiddleOfPass(0));
        Press("track.pickAny", Index(far));
        Drive(MiddleOfPass(0));
        Assert.That(_vm.SelectedTrack, Is.SameAs(far.Track), "the pass under the tractor does not take its place");
        Drive(MiddleOfPass(2));
        Drive(MiddleOfPass(1));
        Assert.That(_vm.SelectedTrack!.Points[0].Easting, Is.EqualTo(MiddleOfPass(1)).Within(0.05), "got there, the nearest is followed again");
    }

    [Test]
    public void The_pass_the_tractor_is_heading_for_is_chosen_two_tractor_lengths_ahead_and_engaged()
    {
        var controller = _sp.GetRequiredService<SureTrackController>();
        OnHost(controller.Start); // as the backend does: it looks after each fix
        Press("suretrack.guideEnable");
        Drive(MiddleOfPass(0));
        Assert.That(_vm.SelectedTrack!.Points[0].Easting, Is.EqualTo(MiddleOfPass(0)).Within(0.05));

        // Turned 25 degrees towards the next pass, 6 m over: 8.75 m on (two lengths of a 2.5 m wheelbase) it is 3.7 m over.
        var vehicle = _sp.GetRequiredService<ConfigurationStore>().Vehicle;
        double wheelbase = vehicle.Wheelbase;
        try
        {
            vehicle.Wheelbase = 2.5;
            Drive(MiddleOfPass(0), heading: 25);
            Assert.That(_vm.SelectedTrack!.Points[0].Easting, Is.EqualTo(MiddleOfPass(1)).Within(0.05), "the pass ahead");
            bool goes = false;
            OnHost(() => goes = controller.PrepareEngage());
            Assert.Multiple(() =>
            {
                Assert.That(goes, Is.True);
                Assert.That(_vm.SelectedTrack!.Points[0].Easting, Is.EqualTo(MiddleOfPass(1)).Within(0.05),
                    "AutoSteer takes the pass shown");
            });
        }
        finally { vehicle.Wheelbase = wheelbase; }
    }

    [Test]
    public void Hidden_rows_come_as_hidden_passes_and_one_picked_shows_them()
    {
        Press("suretrack.setVisible", "a,0");
        var lines = Build();
        Assert.That(lines.Passes.Select(l => l.Visible), Is.EqualTo(new[] { false, false, false }));
        Press("track.pickAny", Index(At(lines, MiddleOfPass(1))) + ",1");
        Assert.Multiple(() =>
        {
            Assert.That(_vm.SavedTracks.Skip(1).Take(24).All(t => t.IsVisible), Is.True);
            Assert.That(_vm.SelectedTrack!.Points[0].Easting, Is.EqualTo(MiddleOfPass(1)).Within(0.05));
        });
    }

    [Test]
    public void Unhide_alone_chooses_nothing()
    {
        Press("suretrack.setVisible", "a,0");
        Press("track.setVisible", Index(Build().Passes[0]) + ",1");
        Assert.Multiple(() =>
        {
            Assert.That(_vm.SavedTracks[1].IsVisible, Is.True);
            Assert.That(_vm.SelectedTrack, Is.Null);
        });
    }

    [Test]
    public void Another_set_than_the_one_guided_is_shown_and_can_be_picked()
    {
        OnHost(() => AddPasses("b", "Beans", 30));
        Press("suretrack.guideEnable", "a");
        var lines = Build();
        Assert.That(lines.Passes, Has.Count.EqualTo(7), "three each, and the row recorded by hand");
        Press("track.pickAny", Index(At(lines, 30 + MiddleOfPass(1))));
        Assert.That(_vm.SelectedTrack!.Points[0].Easting, Is.EqualTo(30 + MiddleOfPass(1)).Within(0.05));
    }

    [Test]
    public void A_line_no_longer_there_is_told_and_nothing_is_chosen()
    {
        var gone = Build().Passes[0];
        Press("suretrack.deleteSet", "a");
        Press("track.pickAny", Index(gone));
        Press("track.pickAny", "-99");
        Assert.Multiple(() =>
        {
            Assert.That(_told, Is.Not.Empty);
            Assert.That(_told.Last(), Does.Contain("Show all lines"));
            Assert.That(Guidance.OwnsTrack(_vm.SelectedTrack) && _vm.SelectedTrack!.Points[0].Easting < 90, Is.False);
        });
    }

    [Test]
    public void AutoSteer_goes_on_from_far_off_with_the_line_shown_kept()
    {
        var controller = _sp.GetRequiredService<SureTrackController>();
        Press("suretrack.guideEnable");
        Drive(MiddleOfPass(2));
        var shown = _vm.SelectedTrack;
        bool goes = false;
        OnHost(() =>
        {
            _vm.State.Vehicle.Easting = -30; // far beyond the capture distance of every pass
            goes = controller.PrepareEngage();
        });
        Assert.Multiple(() =>
        {
            Assert.That(goes, Is.True);
            Assert.That(_vm.SelectedTrack, Is.SameAs(shown));
            Assert.That(_told, Is.Empty);
        });
    }

    [Test]
    public void AutoSteer_goes_on_from_far_off_with_no_line_chosen()
    {
        var controller = _sp.GetRequiredService<SureTrackController>();
        bool goes = false;
        OnHost(() =>
        {
            _vm.State.Vehicle.Easting = 130; // 30 m beside the row recorded by hand
            _vm.State.Vehicle.Northing = 100;
            _vm.State.Vehicle.Heading = 0;
            goes = controller.PrepareEngage();
        });
        Assert.Multiple(() =>
        {
            Assert.That(goes, Is.True);
            Assert.That(_vm.SelectedTrack?.Name, Is.EqualTo("Row 1"));
        });
    }

    // The tractor at an easting, heading north unless told, and the look the controller takes after a fix.
    private void Drive(double e, double heading = 0) => OnHost(() =>
    {
        _vm.State.Vehicle.Easting = e;
        _vm.State.Vehicle.Northing = 100;
        _vm.State.Vehicle.Heading = heading;
        typeof(SureTrackController).GetMethod("AfterCycle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(_sp.GetRequiredService<SureTrackController>(), null);
    });
}
