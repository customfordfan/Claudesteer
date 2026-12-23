// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.YouTurn.Planner;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Automatic U-turns switched off (the U-turn button, a screen) while a U-turn is driven. The switch drops the turn,
/// and the pass worked moves on only when a turn completes (#588), so the line goes back to the pass the turn left: the
/// beta robot (Quinta Torta, 22 Dec 2026) pressed the button in two planner turns to passes 15 and 19 passes over, and
/// AutoSteer steered the tractor back 83 m and 125 m to the pass it had left. With the tractor off that pass AutoSteer
/// goes off with the alarm instead, and the operator finishes the turn by hand; still on it (the turn's way in) the line
/// goes on. A turn only planned, not yet driven, is dropped as before with AutoSteer left on. Through the app's GPS
/// pipeline with the planner (<see cref="PlannedTurnRig"/>). Fork only.
/// </summary>
[TestFixture]
public class UTurnSwitchedOffInTurnTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    private const string Olival = "Olival|AB 159 deg|6m-r6|soft|normal";

    private static PlannedTurnRig OnPassBeforeItsEnd()
    {
        var rig = new PlannedTurnRig(Case(Olival));
        var start = rig.Planner!.Stretches(-6)[^1];
        Assume.That(start.EndAhead(Along.WithTrack).Cause, Is.EqualTo(EndCause.Fence));
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        return rig;
    }

    [Test]
    public void Switched_off_in_a_turn_being_driven_AutoSteer_goes_off_with_the_alarm()
    {
        using var rig = OnPassBeforeItsEnd();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 4000), Is.True, "the turn is driven");
        // Some 10 m into the turn: the tractor has left its pass.
        for (int i = 0; i < 40 && rig.Last!.YouTurn?.IsExecuting == true; i++) rig.Fix();
        Assume.That(rig.Last!.YouTurn?.IsExecuting, Is.True, "still in the turn");
        Assume.That(rig.AutoSteerOn, Is.True);
        rig.Audio.ClearReceivedCalls();

        rig.Pipeline.SetYouTurnEnabled(false);
        var r = rig.Fix();

        Assert.Multiple(() =>
        {
            Assert.That(r.YouTurn?.IsExecuting, Is.Not.True, "the turn is dropped");
            Assert.That(Math.Abs(r.Guidance!.CrossTrackError), Is.GreaterThan(GpsPipelineService.DroppedTurnOnPassM),
                "the tractor has left its pass");
            Assert.That(rig.AutoSteerOn, Is.False, "AutoSteer off");
            Assert.That(r.AutoSteerDisengagedThisCycle, Is.True);
            Assert.That(r.DisengageReason, Is.EqualTo(GpsPipelineService.TurnDroppedBySwitchReason));
        });
        rig.Audio.Received().Play(SoundEffect.UTurnTooClose);
    }

    [Test]
    public void Switched_off_as_the_turn_starts_with_the_tractor_still_on_its_pass_AutoSteer_stays_on()
    {
        using var rig = OnPassBeforeItsEnd();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 4000), Is.True, "the turn is driven");
        rig.Audio.ClearReceivedCalls();

        rig.Pipeline.SetYouTurnEnabled(false);
        var r = rig.Fix();
        Assume.That(Math.Abs(r.Guidance!.CrossTrackError), Is.LessThanOrEqualTo(GpsPipelineService.DroppedTurnOnPassM),
            "the scenario: the tractor is still on the pass the turn leaves");

        Assert.Multiple(() =>
        {
            Assert.That(r.YouTurn?.IsExecuting, Is.Not.True, "the turn is dropped");
            Assert.That(r.Guidance!.HowManyPathsAway, Is.EqualTo(-6), "the line is the pass the turn was leaving");
            Assert.That(rig.AutoSteerOn, Is.True, "AutoSteer goes on along the pass: its end is looked at as with U-turns off");
            Assert.That(r.DisengageReason, Is.Not.EqualTo(GpsPipelineService.TurnDroppedBySwitchReason));
        });
        rig.Audio.DidNotReceive().Play(SoundEffect.UTurnTooClose);
    }

    [Test]
    public void Switched_off_with_a_turn_only_planned_AutoSteer_stays_on()
    {
        using var rig = OnPassBeforeItsEnd();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 4000), Is.True, "a turn is planned");
        Assume.That(rig.Last!.YouTurn!.IsExecuting, Is.False, "not yet driven");

        rig.Pipeline.SetYouTurnEnabled(false);
        var r = rig.Fix();

        Assert.Multiple(() =>
        {
            Assert.That(r.YouTurn?.TurnPath, Is.Null, "the turn planned is dropped");
            Assert.That(rig.AutoSteerOn, Is.True, "AutoSteer stays on: the tractor is still on its pass");
            Assert.That(r.DisengageReason, Is.Not.EqualTo(GpsPipelineService.TurnDroppedBySwitchReason));
        });
    }

    [Test]
    public void Switched_off_in_a_turn_driven_with_AutoSteer_off_switches_nothing()
    {
        using var rig = OnPassBeforeItsEnd();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 4000), Is.True, "the turn is driven");
        rig.Pipeline.SetAutoSteerEngaged(false);
        rig.Audio.ClearReceivedCalls();

        rig.Pipeline.SetYouTurnEnabled(false);
        var r = rig.Fix();

        Assert.Multiple(() =>
        {
            Assert.That(rig.AutoSteerOn, Is.False);
            Assert.That(r.DisengageReason, Is.Not.EqualTo(GpsPipelineService.TurnDroppedBySwitchReason), "not told: the operator steers");
        });
        rig.Audio.DidNotReceive().Play(SoundEffect.UTurnTooClose);
    }
}
