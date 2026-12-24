using System.Text.Json.Nodes;
using Pal.Core;
using Xunit;
using Pal.Core.Exploration;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Save;
using CampaignFixture = Pal.Core.Tests.PlayerSaveWorldRestorePlanTests.CampaignFixture;

namespace Pal.Core.Tests;

public class DynamicEventSessionTests
{
    // Fixture layout (19 words): 0 raw | 1-9 trigger chain (5-8 flexible slots, 9 end keep)
    // | 10-14 raw fillers | 15-18 auto chain (face, counted walkTo, hide, end keep).
    // The auto object 6 starts hidden (state 0); the event's setState activates it.
    [Fact]
    public void Complete_chain_dialogue_wait_auto_counted_movement_hide_and_retained_exploration()
    {
        var fixture = new DynamicFixture();
        var session = NewSession(fixture);
        var obj5 = session.World.Objects.Single(o => o.Id == 5);
        var obj6 = session.World.Objects.Single(o => o.Id == 6);
        Assert.Equal(0, obj6.State);

        // Real search input starts the event (sample 1 hits owner 5).
        session.PressSearch();
        Assert.True(session.Update(100));
        var request = session.PendingTrigger!;
        Assert.NotNull(request);
        Assert.Equal(5, request.Caller);
        Assert.Equal(1, request.SourceAddress);

        // The dialogue parks the call; the world stays frozen until its display completes.
        var trigger = session.StartTrigger(request.Id);
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, trigger.Phase);
        var display = trigger.PendingDisplay!;
        Assert.NotNull(display);
        Assert.False(session.Update(200));
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        Assert.True(trigger.AcknowledgeDisplay(display.Id));
        Assert.Equal(TriggerScriptPhase.WaitingForSceneWait, trigger.Phase);
        Assert.Equal(1, obj6.State);
        Assert.Equal(3, trigger.PendingSceneWait!.FramesRemaining);

        // Wait tick 1: the auto script runs one instruction (0x000F face west).
        Assert.True(session.Update(300));
        Assert.Equal(1, obj6.Direction);
        Assert.Equal(0, obj6.CurrentFrame);
        Assert.Equal(16, obj6.AutoEntry);
        Assert.Equal(2, trigger.PendingSceneWait!.FramesRemaining);
        // Wait tick 2: first counted West step (-6,-3) with the walking frame cycle.
        Assert.True(session.Update(400));
        Assert.Equal((346, 317), (obj6.X, obj6.Y));
        Assert.Equal(1, obj6.CurrentFrame);
        Assert.Equal(16, obj6.AutoEntry);
        // Wait tick 3: second step; the wait ends and the event's own walkTo parks as a movement.
        Assert.True(session.Update(500));
        Assert.Equal((340, 314), (obj6.X, obj6.Y));
        Assert.Equal(TriggerScriptPhase.WaitingForMovement, trigger.Phase);
        var movement = trigger.PendingMovement!;
        Assert.NotNull(movement);
        Assert.Equal((288, 336), (movement.TargetX, movement.TargetY));
        // Movement tick 1: South step (-6,+3) toward the tile; the auto object stays frozen.
        Assert.True(session.Update(600));
        Assert.Equal((298, 331), (obj5.X, obj5.Y));
        Assert.Equal((340, 314), (obj6.X, obj6.Y));
        Assert.Equal(TriggerScriptPhase.WaitingForMovement, trigger.Phase);
        // Movement tick 2: near-target snap completes the counted movement, then face + end keep.
        Assert.True(session.Update(700));
        Assert.Equal((288, 336), (obj5.X, obj5.Y));
        Assert.Equal(0, obj5.Direction);
        Assert.Equal(0, obj5.CurrentFrame);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        // Completion tick: the saved return entry and success flag, then exploration resumes.
        Assert.True(session.Update(800));
        Assert.Null(session.Trigger);
        Assert.Equal(1, obj5.TriggerEntry);
        Assert.True(session.LastScriptSuccess);
        // Exploration ticks keep driving the auto walk one step per due tick (steps 3..8).
        Assert.True(session.Update(900));
        Assert.Equal((334, 311), (obj6.X, obj6.Y));
        for (uint tick = 1000; tick <= 1400; tick += 100) Assert.True(session.Update(tick));
        Assert.Equal((304, 296), (obj6.X, obj6.Y));
        Assert.Equal(16, obj6.AutoEntry);
        // Step 9 then the near-target snap; arrival resets the standing frame.
        Assert.True(session.Update(1500));
        Assert.Equal((298, 293), (obj6.X, obj6.Y));
        Assert.True(session.Update(1600));
        Assert.Equal((288, 288), (obj6.X, obj6.Y));
        Assert.Equal(0, obj6.CurrentFrame);
        Assert.Equal(17, obj6.AutoEntry);
        // Hide: state flips negative and the vanish word starts counting down from 800.
        Assert.True(session.Update(1700));
        Assert.Equal(-1, obj6.State);
        Assert.Equal(800, obj6.VanishTime);
        Assert.Equal(18, obj6.AutoEntry);
        // The retained exploration keeps counting the vanish word once per due tick.
        Assert.True(session.Update(1800));
        Assert.Equal(799, obj6.VanishTime);
        // A single late update advances exactly one tick; it never catches up.
        Assert.True(session.Update(9000));
        Assert.Equal(798, obj6.VanishTime);
        // Retention: the hidden object disappears from the plan; the searched object remains.
        Assert.False(session.Current.Plan.Commands.Any(c => c.Source == SceneDrawSource.Object && c.ObjectId == 6));
        Assert.Contains(session.Current.Plan.Commands, c => c.Source == SceneDrawSource.Object && c.ObjectId == 5);
    }

    [Fact]
    public void Scene_wait_gates_vanish_countdown_by_runTriggers_and_autos_always_run()
    {
        // The auto object hides itself first (vanish 5), so the second wait tick observes the
        // countdown: runTriggers=1 counts it (play.c PAL_GameUpdate(TRUE)).
        var counting = new DynamicFixture();
        counting.Commands[4] = Command(4, """{"op":"waitUpdate","frames":2,"runTriggers":1,"updateGestures":0}""");
        counting.Commands[5] = Command(5, """{"op":"face","direction":2,"frame":0}""");
        counting.Commands[15] = Command(15, """{"op":"hide","frames":5}""");
        counting.Commands[16] = Command(16, """{"op":"end","mode":"keep"}""");
        var session = NewSession(counting);
        var obj6 = session.World.Objects.Single(o => o.Id == 6);
        StartAndCompleteDialogue(session);
        Assert.True(session.Update(300)); // tick 1: auto hides (vanish 5), wait 2 -> 1
        Assert.Equal(5, obj6.VanishTime);
        Assert.True(session.Update(400)); // tick 2: the trigger-enabled countdown moves the word
        Assert.Equal(4, obj6.VanishTime);
        Assert.Equal(TriggerScriptPhase.Completed, session.Trigger!.Phase);

        // runTriggers=0 keeps PAL_GameUpdate(FALSE): autos still run, the vanish word does not.
        var frozenFixture = new DynamicFixture();
        frozenFixture.Commands[4] = Command(4, """{"op":"waitUpdate","frames":2,"runTriggers":0,"updateGestures":0}""");
        frozenFixture.Commands[5] = Command(5, """{"op":"face","direction":2,"frame":0}""");
        frozenFixture.Commands[15] = Command(15, """{"op":"hide","frames":5}""");
        frozenFixture.Commands[16] = Command(16, """{"op":"end","mode":"keep"}""");
        var frozen = NewSession(frozenFixture);
        var frozenObject = frozen.World.Objects.Single(o => o.Id == 6);
        StartAndCompleteDialogue(frozen);
        Assert.True(frozen.Update(300));
        Assert.Equal(5, frozenObject.VanishTime);
        Assert.True(frozen.Update(400));
        Assert.Equal(5, frozenObject.VanishTime); // frozen countdown, auto already parked
    }

    [Fact]
    public void Scene_wait_updateGestures_resets_party_gestures_to_standing_and_clears_explicit_frames()
    {
        // script.c 0x0009 (lines 3362-3365): operand2 != 0 calls PAL_UpdatePartyGestures(FALSE),
        // which clears explicit 0x0015 frames and toggles s_iThisStepFrame (& 2 ^ 2).
        var resetting = new DynamicFixture();
        resetting.Commands[4] = Command(4, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}""");
        resetting.Commands[5] = Command(5, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":1}""");
        resetting.Commands[6] = Command(6, """{"op":"face","direction":2,"frame":0}""");
        var session = NewSession(resetting);
        StartAndCompleteDialogue(session);
        Assert.Equal(9, session.World.ResolveLeaderFrame(3));
        int beforeWait = session.Current.Leader.StepPhase;
        Assert.True(session.Update(300));
        Assert.Empty(session.World.ExplicitPartyFrames);
        Assert.Equal(0, session.World.ResolveLeaderFrame(3));
        Assert.Equal((beforeWait & 2) ^ 2, session.Current.Leader.StepPhase);

        var keeping = new DynamicFixture();
        keeping.Commands[4] = Command(4, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}""");
        keeping.Commands[5] = Command(5, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""");
        keeping.Commands[6] = Command(6, """{"op":"face","direction":2,"frame":0}""");
        var frozen = NewSession(keeping);
        StartAndCompleteDialogue(frozen);
        int baseline = frozen.Current.Leader.StepPhase;
        Assert.Equal(9, frozen.World.ResolveLeaderFrame(3));
        Assert.True(frozen.Update(300)); // operand2 == 0: explicit 0x0015 pose and step phase stay intact
        Assert.Equal(9, frozen.World.ResolveLeaderFrame(3));
        Assert.Equal(baseline, frozen.Current.Leader.StepPhase);
    }

    [Fact]
    public void SetPartyFacing_0x0015_sets_explicit_frames_and_redraw_updateGestures_clears_them()
    {
        // Reproduces scene 2 secret-passage opening (Script 3676..3677):
        // 0x0015(direction=0, gesture=9, memberIndex=0) + 0x0005 redraw(updateGestures=0) keeps frame 9;
        // a later 0x0015 for member 1 sets slot 1 to dir*3+gesture;
        // 0x0005 redraw(updateGestures=1) calls PAL_UpdatePartyGestures(FALSE) and clears explicit frames.
        var fixture = new DynamicFixture();
        fixture.Commands[4] = Command(4, """{"op":"setPartyFacing","direction":0,"gesture":9,"memberIndex":0}""");
        fixture.Commands[5] = Command(5, """{"op":"redraw","delayUnits":0,"updateGestures":0}""");
        fixture.Commands[6] = Command(6, """{"op":"setPartyFacing","direction":1,"gesture":4,"memberIndex":1}""");
        fixture.Commands[7] = Command(7, """{"op":"moveParty","xOffset":0,"yOffset":0,"layerUnits":0}""");
        fixture.Commands[8] = Command(8, """{"op":"redraw","delayUnits":0,"updateGestures":0}""");
        fixture.Commands[9] = Command(9, """{"op":"redraw","delayUnits":0,"updateGestures":1}""");
        fixture.Commands[10] = Command(10, """{"op":"setPartyFacing","direction":2,"gesture":5,"memberIndex":0}""");
        fixture.Commands[11] = Command(11, """{"op":"moveParty","xOffset":0,"yOffset":8,"layerUnits":0}""");
        fixture.Commands[12] = Command(12, """{"op":"end","mode":"keep"}""");
        var session = NewSession(fixture);
        StartAndCompleteDialogue(session);

        // Parked at first redraw(updateGestures=0): leader must render frame 9 (crouching), not frame 0 (lying down).
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Trigger!.Phase);
        Assert.Equal(9, session.World.ResolveLeaderFrame(3));
        Assert.Equal(9, session.World.ResolvePartyMemberFrame(0, fallbackFrame: 0));

        // Acknowledge first redraw -> runs member 1 setPartyFacing + zero-offset moveParty + redraw(updateGestures=0).
        session.Trigger.AcknowledgeTransition(session.Trigger.PendingTransition!.Id);
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Trigger.Phase);
        Assert.Equal(9, session.World.ResolveLeaderFrame(3));
        Assert.Equal(7, session.World.ResolvePartyMemberFrame(1, fallbackFrame: 3)); // 1*3+4=7

        // Acknowledge second redraw -> runs redraw(updateGestures=1), clearing explicit frames for all slots.
        session.Trigger.AcknowledgeTransition(session.Trigger.PendingTransition!.Id);
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Trigger.Phase);
        Assert.Empty(session.World.ExplicitPartyFrames);
        Assert.Equal(3, session.World.ResolveLeaderFrame(3)); // direction=1 standing frame
        Assert.Equal(6, session.World.ResolvePartyMemberFrame(1, fallbackFrame: 6));

        // Acknowledge third redraw -> runs setPartyFacing(2, 5, 0) + non-zero moveParty(0, 8, 0), which clears explicit frames.
        session.Trigger.AcknowledgeTransition(session.Trigger.PendingTransition!.Id);
        Assert.Empty(session.World.ExplicitPartyFrames);
    }

    [Theory]
    [InlineData(ExplorationMovementMode.Classic)]
    [InlineData(ExplorationMovementMode.Smooth)]
    public void Party_scene_and_cross_scene_rewrites_are_retained_after_the_event(ExplorationMovementMode mode)
    {
        var fixture = new DynamicFixture();
        fixture.Commands[5] = Command(5, """{"op":"setPartyPos","x":11,"y":10,"h":1}""");
        fixture.Commands[6] = Command(6, """{"op":"setPartyFacing","direction":3,"gesture":2,"memberIndex":0}""");
        fixture.Commands[7] = Command(7, """{"op":"setSceneScripts","sceneId":2,"onEnter":7,"onTeleport":0}""");
        fixture.Commands[8] = Command(8, """{"op":"setObjectScript","objectId":777,"value":13,"slotIndex":4}""");
        var session = NewSession(fixture, mode);
        StartAndCompleteDialogue(session);
        for (uint tick = 300; tick <= 900; tick += 100)
        {
            Assert.True(session.Update(tick));
            if (tick == 500) Assert.Equal(11, session.World.ResolveLeaderFrame(3));
        }
        Assert.Null(session.Trigger);
        // script.c 0x0046: party world position = x*32+h*16, y*16+h*8.
        Assert.Equal((368, 168), (session.World.Leader.X, session.World.Leader.Y));
        Assert.Equal((368, 168), (session.Current.Leader.X, session.Current.Leader.Y));
        Assert.Equal(3, session.Current.Leader.Direction);
        Assert.Equal(9, session.World.ResolveLeaderFrame(3)); // after returning to exploration idle ticks, PAL_UpdatePartyGestures(FALSE) resets to standing frame 3*3+0
        // Cross-scene rewrites are saved data; scene 2 enter/teleport words and object 777 slot 4.
        Assert.Equal((7, 0), (session.World.SceneScripts[2].Item1, session.World.SceneScripts[2].Item2));
        Assert.Equal(13, session.World.ObjectScripts[(777, 4)]);
    }

    [Fact]
    public void markFailed_clears_the_saved_success_flag_and_trigger_mode_state_is_kept()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[5] = Command(5, """{"op":"setTriggerMode","eventObjectId":6,"mode":2}""");
        fixture.Commands[6] = Command(6, """{"op":"markFailed"}""");
        var session = NewSession(fixture);
        StartAndCompleteDialogue(session);
        for (uint tick = 300; tick <= 900; tick += 100) Assert.True(session.Update(tick));
        Assert.Null(session.Trigger);
        Assert.False(session.LastScriptSuccess);
        Assert.Equal(2, session.World.Objects.Single(o => o.Id == 6).TriggerMode);
    }

    [Fact]
    public void Wait_movement_and_transition_receipts_reject_premature_stale_and_duplicate()
    {
        var fixture = new DynamicFixture();
        var session = NewSession(fixture);
        var trigger = StartAndCompleteDialogue(session);
        // The wait parks; premature/stale scene-wait receipts are inert.
        Assert.False(trigger.AcknowledgeSceneWait(Guid.NewGuid()));
        Assert.Equal(3, trigger.PendingSceneWait!.FramesRemaining);
        Assert.True(session.Update(300));
        Assert.Equal(2, trigger.PendingSceneWait!.FramesRemaining);
        for (uint tick = 400; tick <= 500; tick += 100) Assert.True(session.Update(tick));
        var movement = trigger.PendingMovement!;
        Assert.NotNull(movement);
        Assert.False(trigger.AcknowledgeMovement(movement.Id, false));
        Assert.True(session.Update(600)); // first step only
        // A claimed arrival before the object reaches the target words is rejected.
        Assert.False(trigger.AcknowledgeMovement(movement.Id, true));
        Assert.Equal(TriggerScriptPhase.WaitingForMovement, trigger.Phase);
        Assert.True(session.Update(700)); // snap arrival acknowledges the movement internally
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.False(trigger.AcknowledgeMovement(movement.Id, true)); // stale after completion
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Returning_from_call_or_teleport_ends_child_dialog_before_parent_text(bool teleport)
    {
        var fixture = new DynamicFixture();
        fixture.Commands[1] = Command(1, teleport
            ? """{"op":"teleportParty","to":"L0009"}"""
            : """{"op":"call","to":"L0010","eventObjectId":6}""");
        fixture.Commands[10] = Command(10, """{"op":"setDialog","box":"lower","portraitId":12,"color":9,"rngWord":1}""");
        fixture.Commands[11] = Command(11, """{"op":"end","mode":"keep"}""");
        var session = new DynamicEventSession(fixture.Rules(), DynamicFixture.Leader(), fixture.Load(), Language(), 1, 0, 10);
        session.PressSearch();
        session.Update(100);
        var parent = session.StartTrigger(session.PendingTrigger!.Id);
        Assert.True(parent.ScriptSuccess);
        Assert.Equal(5, parent.Caller);
        Assert.Equal(new TriggerDialogueContext("upper", 0, 0x4F, false, 24), parent.PendingDisplay!.Context);
    }

    [Fact]
    public void Blocking_auto_call_resumes_the_parked_wait_before_running_its_continuation()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[4] = Command(4, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""");
        fixture.Commands[5] = Command(5, """{"op":"setState","eventObjectId":6,"state":2}""");
        fixture.Commands[10] = Command(10, """{"op":"showDialog","messageId":61,"descriptionLineWord":0}""");
        fixture.Commands[11] = Command(11, """{"op":"end","mode":"keep"}""");
        fixture.Commands[15] = Command(15, """{"op":"call","to":"L0010","eventObjectId":0}""");
        var session = NewSession(fixture);
        var walker = session.World.Objects.Single(o => o.Id == 6);
        var outer = StartAndCompleteDialogue(session);
        session.Update(300);
        var child = session.Trigger!;
        Assert.Equal(6, child.Caller);
        Assert.Equal(TriggerScriptPhase.WaitingForSceneWait, outer.Phase);
        Assert.Equal(1, walker.State);
        var display = child.PendingDisplay!;
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        Assert.True(child.AcknowledgeDisplay(display.Id));
        session.Update(400);
        Assert.Same(outer, session.Trigger);
        Assert.Equal(TriggerScriptPhase.Completed, outer.Phase);
        Assert.Equal((2, 16, 0), (walker.State, walker.AutoEntry, walker.TriggerEntry));
        session.Update(500);
        Assert.Null(session.Trigger);
        Assert.Equal(1, session.World.Objects.Single(o => o.Id == 5).TriggerEntry);
    }

    [Fact]
    public void Implicit_caller_survives_a_new_trigger_session_but_not_a_new_world()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = Command(16, """{"op":"end","mode":"keep"}""");
        var world = NewSession(fixture).World;
        var events = fixture.Load();
        new TriggerScriptSession(events, Language(), world).StartAtAddress(9, 6);
        var next = new TriggerScriptSession(events, Language(), world);
        next.StartAtAddress(15, 0xFFFF);
        Assert.Equal(6, next.Caller);
        Assert.Equal(1, world.Objects.Single(o => o.Id == 6).Direction);
        var other = new TriggerScriptSession(events, Language(), NewSession(fixture).World);
        other.StartAtAddress(9, 0xFFFF);
        Assert.Equal(0, other.Caller);
    }

    [Theory]
    [InlineData(0, 3, 1, 2, 0)]
    [InlineData(3, 2, 1, 2, 3)]
    [InlineData(0, 0, 0, 0, 0)]
    public void Auto_steps_use_decoration_frames_only_without_directional_frames(
        int directional, int automatic, int first, int second, int third)
    {
        var fixture = new DynamicFixture { DirectionalFrames = (ushort)directional, AutoFrames = (ushort)automatic };
        for (int i = 15; i <= 17; i++)
            fixture.Commands[i] = Command(i, """{"op":"walkStep","direction":1}""");
        var session = NewSession(fixture);
        var walker = session.World.Objects.Single(o => o.Id == 6);
        StartAndCompleteDialogue(session);
        session.Update(300);
        Assert.Equal(first, walker.CurrentFrame);
        session.Update(400);
        Assert.Equal(second, walker.CurrentFrame);
        session.Update(500);
        Assert.Equal(third, walker.CurrentFrame);
    }

    [Fact]
    public void Legacy_direction_method_groups_still_drive_classic_whole_steps()
    {
        var rules = SceneSearchTests.Rules([]);
        var leader = DynamicFixture.Leader();
        var input = new ExplorationInput(new ExplorationSession(rules, leader));
        var session = new DynamicEventSession(rules, leader, new DynamicFixture().Load(), Language(), 1, 0, 0);
        Action<int?> setInput = input.SetDirection;
        Action<int?> setSession = session.SetDirection;
        setInput(3);
        setSession(3);
        input.Update(0);
        session.Update(0);
        setInput(null);
        setSession(null);
        input.Update(100);
        session.Update(100);
        Assert.Equal((336, 328), (input.Current.Leader.X, input.Current.Leader.Y));
        Assert.Equal(input.Current.Leader, session.Current.Leader);
        Assert.False(session.IsStepping);
    }

    private static DynamicEventSession SmoothSessionOnOpenMap() =>
        new(SceneSearchTests.Rules([]), DynamicFixture.Leader(), new DynamicFixture().Load(), Language(), 1, 0, 0)
            { MovementMode = ExplorationMovementMode.Smooth };

    [Theory]
    [InlineData(30, 30)]
    [InlineData(60, 60)]
    [InlineData(120, 120)]
    [InlineData(120, 60)]
    public void Smooth_hold_walks_ten_steps_in_one_second_even_when_sampling_changes_mid_step(int initialFps, int finalFps)
    {
        var session = SmoothSessionOnOpenMap();
        var world = session.World;
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        // Switch cadence at 450 ms. Deliver alternate landings 1 ms late, not a full frame late.
        for (int tick = 120 / initialFps; tick < 120; tick += 120 / (tick < 54 ? initialFps : finalFps))
        {
            uint now = (uint)(tick * 1000 / 120);
            if (now % 200 == 100) now++;
            session.Update(now);
            if (now == 400) Assert.Equal((384, 352), (world.Leader.X, world.Leader.Y));
            if (now == 600) Assert.Equal((416, 368), (world.Leader.X, world.Leader.Y));
            uint frame = world.FrameNumber;
            session.SampleLeader(now);
            session.SampleLeader(now + 1);
            Assert.Equal(frame, world.FrameNumber);
        }
        session.Release(ExplorationKey.EastPrimary);
        session.Update(1000);
        Assert.Equal((480, 400, 2), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.False(session.IsStepping);
        session.Update(1100);
        Assert.Equal((480, 400), (world.Leader.X, world.Leader.Y));
    }

    [Fact]
    public void Smooth_hold_resumes_after_a_300_ms_stall_without_catching_up_missed_steps()
    {
        var session = SmoothSessionOnOpenMap();
        session.Press(ExplorationKey.EastPrimary);
        session.Update(unchecked((uint)-50));
        session.Update(250);
        Assert.Equal((336, 328, 2u), (session.World.Leader.X, session.World.Leader.Y, session.World.FrameNumber));
        Assert.Equal((336, 328), (session.SampleLeader(250).X, session.SampleLeader(250).Y));
        session.Update(251);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(349);
        Assert.Equal((336, 328), (session.Current.Leader.X, session.Current.Leader.Y));
        session.Update(350);
        Assert.Equal((352, 336, 3u), (session.World.Leader.X, session.World.Leader.Y, session.World.FrameNumber));
        Assert.False(session.IsStepping);
    }

    [Theory]
    [InlineData(ExplorationKey.EastPrimary, 3, 352, 336)]
    [InlineData(ExplorationKey.NorthPrimary, 2, 352, 320)]
    [InlineData(ExplorationKey.WestPrimary, 1, 320, 320)]
    public void Smooth_two_taps_50_ms_apart_turn_only_at_landing_and_stop_after_two_steps(
        ExplorationKey next, int direction, int x, int y)
    {
        var session = SmoothSessionOnOpenMap();
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(30);
        session.Press(next);
        session.Update(50);
        session.Release(next);
        session.Update(70);
        Assert.Equal((320, 320, 3), (session.Current.Leader.X, session.Current.Leader.Y, session.Current.Leader.Direction));
        Assert.Equal((328, 324), (session.SampleLeader(50).X, session.SampleLeader(50).Y));
        session.Update(100);
        Assert.Equal((336, 328, direction), (session.Current.Leader.X, session.Current.Leader.Y, session.Current.Leader.Direction));
        Assert.True(session.IsStepping);
        session.Update(200);
        Assert.Equal((x, y, 2), (session.World.Leader.X, session.World.Leader.Y, session.World.Leader.StepPhase));
        Assert.False(session.IsStepping);
        session.Update(300);
        Assert.Equal((x, y, 2), (session.World.Leader.X, session.World.Leader.Y, session.World.Leader.StepPhase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Smooth_blocked_turn_retries_only_while_held_when_the_auto_script_opens_the_way(bool hold)
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = Command(16, """{"op":"setState","eventObjectId":6,"state":2}""");
        fixture.Commands[17] = Command(17, """{"op":"setState","eventObjectId":6,"state":1}""");
        var gate = fixture.Rules().Objects.Single(o => o.Id == 6) with { State = 2 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([gate]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        session.Release(ExplorationKey.EastPrimary);
        session.Press(ExplorationKey.NorthPrimary);
        session.Update(50);
        session.Update(100);
        Assert.Equal((336, 328, 2, 1), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        Assert.False(session.IsStepping);
        Assert.False(world.IsPartyWalking);
        var trail = world.PartyTrail.ToArray();
        if (!hold) session.Release(ExplorationKey.NorthPrimary);
        session.Update(199);
        session.Update(200);
        Assert.Equal(1, world.Objects[0].State);
        Assert.Equal(hold, session.IsStepping);
        Assert.Equal(trail, world.PartyTrail);
        session.Release(ExplorationKey.NorthPrimary);
        session.Update(300);
        Assert.Equal(hold ? (352, 320, 2) : (336, 328, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.False(session.IsStepping);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Smooth_idle_menu_wins_over_held_direction_when_the_gate_updates(int state)
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = Command(16, $$"""{"op":"setState","eventObjectId":6,"state":{{state}}}""");
        var gate = fixture.Rules().Objects[1] with { X = 336, Y = 328, State = 2 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([gate]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.SetDirection(3, pressed: 3);
        session.Update(0);
        Assert.False(session.IsStepping);
        session.Update(100, menuPressed: true, out bool openMenu);
        Assert.Equal((2u, state), (session.World.FrameNumber, session.World.Objects[0].State));
        Assert.True(openMenu);
        Assert.False(session.IsStepping);
        Assert.Equal((320, 320, 0), (session.Current.Leader.X, session.Current.Leader.Y, session.Current.Leader.StepPhase));
    }

    [Fact]
    public void Smooth_rapid_taps_keep_only_the_last_new_direction_and_ignore_repeats()
    {
        var session = SmoothSessionOnOpenMap();
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        session.Release(ExplorationKey.EastPrimary);
        session.Press(ExplorationKey.WestPrimary);
        session.Release(ExplorationKey.WestPrimary);
        session.Update(20);
        session.Press(ExplorationKey.SouthPrimary);
        session.Release(ExplorationKey.SouthPrimary);
        session.Update(40);
        session.Press(ExplorationKey.NorthPrimary);
        session.Release(ExplorationKey.NorthPrimary);
        session.Update(60);
        session.Press(ExplorationKey.WestPrimary, repeat: true);
        session.Update(100);
        Assert.Equal((336, 328, 2), (session.Current.Leader.X, session.Current.Leader.Y, session.Current.Leader.Direction));
        session.Press(ExplorationKey.NorthPrimary, repeat: true);
        session.Update(200);
        Assert.False(session.IsStepping);
        session.Update(300);
        session.Update(400);
        Assert.Equal((352, 320, 2), (session.World.Leader.X, session.World.Leader.Y, session.World.Leader.StepPhase));
    }

    [Fact]
    public void Smooth_host_coordinate_correction_before_the_next_tick_supersedes_the_step()
    {
        var session = NewSession(new DynamicFixture(), ExplorationMovementMode.Smooth);
        session.Update(0);
        session.Press(ExplorationKey.EastPrimary);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(10);
        Assert.True(session.IsStepping);
        var corrected = session.World.Leader with { X = 384, Y = 352 };
        session.World.PublishLeader(corrected);
        Assert.True(session.Update(50));
        Assert.Equal(corrected, session.SampleLeader(50));
        Assert.Equal(1u, session.World.FrameNumber);
        session.Update(110);
        Assert.Equal(corrected, session.Current.Leader);
        Assert.False(session.IsStepping);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Smooth_scene_or_map_commit_between_ticks_drops_the_old_pose_and_tap(bool reload)
    {
        var fixture = new DynamicFixture();
        var session = NewSession(fixture, ExplorationMovementMode.Smooth);
        var world = session.World;
        session.Press(ExplorationKey.EastPrimary);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(0);
        Assert.Equal((328, 324), (session.SampleLeader(50).X, session.SampleLeader(50).Y));
        session.Press(ExplorationKey.NorthPrimary);
        session.Release(ExplorationKey.NorthPrimary);
        if (reload)
        {
            world.ChangeSceneMap(0xFFFF, 2);
            Assert.True(session.CommitMapReload(fixture.Rules()));
        }
        else
        {
            Assert.True(world.RequestSceneChange(2));
            Assert.True(session.CommitSceneChange(fixture.Rules()));
        }
        Assert.Equal(world.Leader, session.SampleLeader(50));
        Assert.False(session.IsStepping);
        session.Update(100);
        session.Update(200);
        Assert.Equal((320, 320, 3u), (world.Leader.X, world.Leader.Y, world.FrameNumber));
        Assert.False(session.IsStepping);
    }

    [Theory]
    [InlineData(0u)] // landing and world tick coincide
    [InlineData(50u)] // push halfway through the step
    public void Smooth_blocker_push_owns_the_pose_and_discards_the_old_search(uint start)
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = Command(16, """{"op":"setState","eventObjectId":6,"state":2}""");
        fixture.Commands[17] = Command(17, """{"op":"end","mode":"keep"}""");
        var objects = fixture.Rules().Objects;
        var searchable = objects[0] with { X = 352, Y = 320 };
        var blocker = objects[1] with { State = 1, X = 320, Y = 320 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([searchable, blocker]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        if (start != 0) session.Update(0);
        session.Press(ExplorationKey.EastPrimary);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(start);
        Assert.True(session.IsStepping);
        var trail = world.PartyTrail.ToArray();
        session.PressSearch();
        session.Update(100);
        Assert.Equal((336, 312), (world.Leader.X, world.Leader.Y));
        Assert.Equal(world.Leader, session.SampleLeader(100));
        Assert.False(session.IsStepping);
        Assert.Equal((2u, 65534, 17), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[1].AutoEntry));
        Assert.Equal(5, session.PeekSearchTarget()?.ObjectId);
        session.Update(150);
        session.Update(200);
        Assert.Equal(DynamicEventPhase.Exploring, session.Phase);
        Assert.Equal((336, 312, 3u), (world.Leader.X, world.Leader.Y, world.FrameNumber));
        Assert.Equal(trail, world.PartyTrail);
    }

    [Fact]
    public void Smooth_landing_commits_once_when_the_obstacle_clears_before_the_deadline()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = Command(16, """{"op":"setState","eventObjectId":6,"state":2}""");
        fixture.Commands[17] = Command(17, """{"op":"setState","eventObjectId":6,"state":1}""");
        var gate = fixture.Rules().Objects.Single(o => o.Id == 6) with { X = 336, Y = 328, State = 1 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([gate]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        session.Update(0);
        var trail = world.PartyTrail.ToArray();
        session.SetDirection(3);
        session.Update(25);
        session.SetDirection(null);
        session.Update(100);
        Assert.Equal(2, world.Objects[0].State);
        Assert.True(session.IsStepping);
        session.CreateScriptSession().StartAtAddress(17, 6);
        session.Update(124);
        Assert.Equal(1, world.Objects[0].State);
        Assert.Equal(trail, world.PartyTrail);
        session.Update(125);
        Assert.Equal((336, 328, 1, 2u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
        Assert.False(session.IsStepping);
        session.Update(200);
        Assert.Equal(new PartyTrailSlot(320, 320, 3), world.PartyTrail[0]);
        Assert.Equal(trail.Take(4), world.PartyTrail.Skip(1));
        Assert.Equal((336, 328, 1, 3u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
    }

    [Fact]
    public void Smooth_failed_landing_discards_the_search_even_when_the_target_is_in_reach_from_the_start()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = Command(16, """{"op":"setState","eventObjectId":6,"state":2}""");
        fixture.Commands[17] = Command(17, """{"op":"end","mode":"keep"}""");
        var objects = fixture.Rules().Objects;
        var searchable = objects[0] with { X = 336, Y = 328, State = 1 };
        var blocker = objects[1] with { X = 336, Y = 328, State = 1 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([searchable, blocker]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(30);
        Assert.Equal(5, session.PeekSearchTarget()?.ObjectId);
        session.PressSearch();
        session.Update(70);
        session.Update(100);
        Assert.True(session.IsStepping);
        Assert.Null(session.PendingTrigger);
        session.Update(150);
        session.Update(200);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((320, 320, 3u), (session.World.Leader.X, session.World.Leader.Y, session.World.FrameNumber));
        session.PressSearch();
        session.Update(300);
        Assert.Equal(5, session.PendingTrigger?.Caller);
    }

    [Fact]
    public void Smooth_press_released_before_the_next_update_still_takes_one_step()
    {
        var session = NewSession(new DynamicFixture(), ExplorationMovementMode.Smooth);
        session.Update(0);
        session.Press(ExplorationKey.EastPrimary);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(1);
        Assert.True(session.IsStepping);
        session.Update(101);
        session.Update(201);
        Assert.False(session.IsStepping);
        Assert.Equal((336, 328, 1), (session.World.Leader.X, session.World.Leader.Y, session.World.Leader.StepPhase));
    }

    [Fact]
    public void Smooth_blocked_turn_after_landing_stands_without_changing_the_trail_or_step_phase()
    {
        var blocker = SceneSearchTests.Object(5, 352, 320) with { State = 2 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([blocker]), DynamicFixture.Leader(),
            new DynamicFixture().Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.SetDirection(3);
        session.Update(0);
        session.SetDirection(null);
        session.Update(100);
        var world = session.World;
        var trail = world.PartyTrail.ToArray();
        session.SetDirection(2);
        session.Update(110);
        Assert.Equal((336, 328, 2, 1), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        Assert.False(world.IsPartyWalking);
        Assert.Equal(6, world.ResolveLeaderFrame(3));
        Assert.Equal(world.Leader, session.SampleLeader(160));
        session.Update(210);
        Assert.Equal(trail, world.PartyTrail);
        Assert.Equal((336, 328, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
    }

    [Theory]
    [InlineData(0, 312, 324, 304, 328)]
    [InlineData(1, 312, 316, 304, 312)]
    [InlineData(2, 328, 316, 336, 312)]
    [InlineData(3, 328, 324, 336, 328)]
    public void Smooth_display_samples_each_direction_from_the_endpoints_without_advancing_the_world(
        int direction, int midX, int midY, int endX, int endY)
    {
        var session = SmoothSessionOnOpenMap();
        session.SetDirection(direction);
        session.Update(unchecked((uint)-50));
        session.SetDirection(null);
        for (int ms = -49; ms < 0; ms++) session.SampleLeader(unchecked((uint)ms));
        var half = session.SampleLeader(0);
        Assert.Equal((midX, midY), ((int)half.X, (int)half.Y));
        var pastEnd = session.SampleLeader(250);
        Assert.Equal((endX, endY), ((int)pastEnd.X, (int)pastEnd.Y));
        Assert.Equal(half, session.SampleLeader(0));
        Assert.Equal((320, 320, 0, 1u), (session.World.Leader.X, session.World.Leader.Y,
            session.World.Leader.StepPhase, session.World.FrameNumber));
        session.Update(50);
        Assert.Equal((endX, endY), ((int)session.Current.Leader.X, (int)session.Current.Leader.Y));
        Assert.Equal(session.Current.Leader, session.SampleLeader(51));
    }

    [Theory]
    [InlineData(false, 160, 112)]
    [InlineData(true, 320, 240)]
    public void Smooth_retained_touch_allows_held_departure_and_rearms_on_return(bool restore, ushort x, ushort y)
    {
        var map = new StaticSceneRules(CampaignFixture.Map(1));
        var leader = DynamicFixture.Leader();
        var touch = new SceneObject(1, x, y, 1, 0, 0, 0, 0, 0, 0) { TriggerMode = 4, TriggerEntry = 9 };
        var campaign = new CampaignWorldDefinition([new(1, 1, 0, 0, 0, 2)],
            [touch, touch with { Id = 2, VanishTime = 8 }], CampaignFixture.Definition().InitialRoles, leader.Sprite, map);
        var save = CampaignFixture.Save(1, [], [], []);
        var world = restore
            ? PlayerSaveWorldRestorePlan.BuildCampaignWorld(save,
                new(campaign, map, leader, new HashSet<int> { 1 }, new HashSet<int>()),
                PlayerSaveRestorePlan.Build(save, CampaignFixture.RoleContent())).World
            : DynamicEventWorld.CreateNewGame(campaign).World;
        var session = new DynamicEventSession(world, map, new DynamicFixture().Load(), Language())
            { MovementMode = ExplorationMovementMode.Smooth };
        session.Update(0);
        var request = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal((1, 9), (request.Caller, request.SourceAddress));
        Assert.Equal((0u, 8), (world.FrameNumber, world.Objects[1].VanishTime));
        session.StartTrigger(request.Id);
        session.SetDirection(3);
        session.Update(100);
        Assert.True(session.IsStepping);
        Assert.Equal((1u, 7), (world.FrameNumber, world.Objects[1].VanishTime));
        session.Update(200);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((x + 16, y + 8, 2u, 6), (world.Leader.X, world.Leader.Y, world.FrameNumber, world.Objects[1].VanishTime));
        session.SetDirection(null, pressed: 1);
        session.Update(300);
        session.Update(400);
        session.SetDirection(null, pressed: 1);
        session.Update(401);
        session.Update(501);
        Assert.Equal((int)x, (int)world.Leader.X);
        Assert.Equal((int)y, (int)world.Leader.Y);
        Assert.Equal(1, Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger).Caller);
    }

    [Theory]
    [InlineData(ExplorationMovementMode.Smooth, 2)]
    [InlineData(ExplorationMovementMode.Classic, 1)]
    public void Retained_touch_does_not_mask_a_new_contact_or_change_classic_rescans(ExplorationMovementMode mode, int caller)
    {
        var touch = new SceneObject(1, 320, 320, 1, 0, 0, 0, 0, 0, 0) { TriggerMode = 4, TriggerEntry = 9 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([touch, touch with { Id = 2, VanishTime = 1 }]),
            DynamicFixture.Leader(), new DynamicFixture().Load(), Language(), 1, 0, 0) { MovementMode = mode };
        var world = session.World;
        session.Update(0);
        var first = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(1, first.Caller);
        Assert.Equal(1, world.Objects[1].VanishTime);
        session.StartTrigger(first.Id);
        session.Update(100);
        Assert.Equal((1u, 0), (world.FrameNumber, world.Objects[1].VanishTime));
        if (mode == ExplorationMovementMode.Smooth)
        {
            session.SetDirection(null, pressed: 3);
            session.Update(150);
            Assert.True(session.IsStepping);
        }
        session.Update(200);
        Assert.Equal(caller, Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger).Caller);
        Assert.False(session.IsStepping);
        Assert.Equal((320, 320, 1u), (world.Leader.X, world.Leader.Y, world.FrameNumber));
    }

    [Fact]
    public void Switching_to_classic_rescans_a_retained_smooth_landing_touch_on_the_next_due_tick()
    {
        var touch = new SceneObject(1, 336, 328, 1, 0, 0, 0, 0, 0, 0) { TriggerMode = 4, TriggerEntry = 9 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([touch]), DynamicFixture.Leader(),
            new DynamicFixture().Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        session.SetDirection(null, pressed: 3);
        session.Update(0);
        session.Update(100);
        var first = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal((1, 9), (first.Caller, first.SourceAddress));
        session.StartTrigger(first.Id);
        session.Update(200);
        session.Update(300);
        Assert.Equal(DynamicEventPhase.Exploring, session.Phase);
        Assert.Null(session.PendingTrigger);
        Assert.Equal(9, world.Objects[0].TriggerEntry);

        session.MovementMode = ExplorationMovementMode.Smooth;
        session.Update(400);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((336, 328, 4u), (world.Leader.X, world.Leader.Y, world.FrameNumber));

        session.MovementMode = ExplorationMovementMode.Classic;
        Assert.Null(session.PendingTrigger);
        Assert.False(session.Update(499));
        Assert.Null(session.PendingTrigger);
        session.Update(500);
        var next = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal((1, 9), (next.Caller, next.SourceAddress));
        Assert.Equal((336, 328, 4u), (world.Leader.X, world.Leader.Y, world.FrameNumber));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Smooth_landing_retriggers_touch_after_the_object_moves_away(bool menu)
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = JsonNode.Parse("""
            {"label":"L0016","op":"moveObject","eventObjectId":0,"xOffset":16,"yOffset":8,
             "next":"L0017","source":{"index":16,"opcode":125,"operands":[0,16,8]}}
            """);
        fixture.Commands[17] = Command(17, """{"op":"end","mode":"keep"}""");
        var touch = new SceneObject(6, 320, 320, 1, 0, 0, 0, 0, 0, 0)
            { TriggerMode = 4, TriggerEntry = 9, AutoEntry = 15 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([touch]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        var obj = world.Objects[0];
        session.Update(0);
        var first = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal((6, 9), (first.Caller, first.SourceAddress));
        session.StartTrigger(first.Id);
        session.Update(100);
        Assert.Equal((1u, 65535, 16), (world.FrameNumber, world.ChaseSpeedChangeCycles, obj.AutoEntry));
        session.SetDirection(null, pressed: 3);
        session.Update(150);
        Assert.True(session.IsStepping);
        session.SetDirection(null, pressed: 2);
        session.Update(200, menu, out bool opened);
        Assert.False(opened);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((320, 320, 336, 328), (world.Leader.X, world.Leader.Y, obj.X, obj.Y));
        Assert.Equal((2u, 65534, 17), (world.FrameNumber, world.ChaseSpeedChangeCycles, obj.AutoEntry));
        session.Update(250, false, out opened);
        Assert.Equal((336, 328), (world.Leader.X, world.Leader.Y));
        var second = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal((6, 9), (second.Caller, second.SourceAddress));
        Assert.False(opened);
        Assert.False(session.IsStepping);
        Assert.Equal((2u, 65534, 17), (world.FrameNumber, world.ChaseSpeedChangeCycles, obj.AutoEntry));
        session.StartTrigger(second.Id);
        session.Update(300);
        session.Update(400);
        Assert.Null(session.PendingTrigger);
        Assert.False(session.IsStepping);
        Assert.Equal((3u, 65533, 17), (world.FrameNumber, world.ChaseSpeedChangeCycles, obj.AutoEntry));
    }

    [Fact]
    public void Smooth_landing_touch_preempts_search_without_repeating_the_world_pass_or_the_contact()
    {
        var fixture = new DynamicFixture();
        var touch = fixture.Rules().Objects[0] with { X = 336, State = 1, TriggerMode = 4, TriggerEntry = 9 };
        var walker = fixture.Rules().Objects[1] with { State = 1 };
        var hidden = SceneSearchTests.Object(7, 416, 384) with { VanishTime = 9 };
        var chest = SceneSearchTests.Object(8, 352, 336) with { TriggerMode = 1, TriggerEntry = 1 };
        var rules = SceneSearchTests.Rules([touch, walker, hidden, chest]);
        var session = new DynamicEventSession(rules, DynamicFixture.Leader(), fixture.Load(), Language(), 1, 0, 0)
            { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        session.SetDirection(null, pressed: 3);
        session.Update(0);
        session.PressSearch();
        session.SetDirection(null, pressed: 2);
        session.Update(70);
        session.Update(100);
        var request = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(5, request.Caller);
        Assert.False(session.IsStepping);
        Assert.Equal((336, 328, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(new PartyTrailSlot(320, 320, 3), world.PartyTrail[0]);
        Assert.Equal((2u, 65534, 7, 346), (world.FrameNumber, world.ChaseSpeedChangeCycles,
            world.Objects[2].VanishTime, world.Objects[1].X));
        session.StartTrigger(request.Id);
        session.Update(200);
        Assert.Equal((2u, 65534, 7, 346), (world.FrameNumber, world.ChaseSpeedChangeCycles,
            world.Objects[2].VanishTime, world.Objects[1].X));
        session.Update(300);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((3u, 65533, 6, 340), (world.FrameNumber, world.ChaseSpeedChangeCycles,
            world.Objects[2].VanishTime, world.Objects[1].X));

        session.SetDirection(null, pressed: 1);
        session.Update(301);
        session.Update(401);
        session.SetDirection(null, pressed: 3);
        session.Update(402);
        session.Update(502);
        Assert.Equal(5, Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger).Caller);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Smooth_directional_empty_touch_preserves_the_departing_step_phase(bool blocked)
    {
        var fixture = new DynamicFixture();
        if (blocked) fixture.Commands[16] = Command(16, """{"op":"setState","eventObjectId":6,"state":2}""");
        var objects = fixture.Rules().Objects;
        var empty = objects[0] with { X = 320, Y = 320, State = 1, TriggerMode = 4, TriggerEntry = 0 };
        var gate = objects[1] with { X = 336, Y = 328, State = 1, AutoEntry = (ushort)(blocked ? 15 : 0) };
        var session = new DynamicEventSession(SceneSearchTests.Rules([empty, gate]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        session.Update(0);
        var trail = world.PartyTrail.ToArray();
        int phase = world.Leader.StepPhase;
        session.SetDirection(null, pressed: 3);
        session.Update(10);
        int preview = session.SampleLeader(10).StepPhase;
        Assert.Equal((phase + 1) % 4, preview);
        session.Update(100);
        Assert.Equal((1, 0), (world.Objects[0].Direction, world.Objects[0].CurrentFrame));
        Assert.Null(session.PendingTrigger);
        Assert.Equal(phase, world.Leader.StepPhase);
        Assert.Equal(trail, world.PartyTrail);
        session.Update(110);
        Assert.Equal(blocked, session.IsStepping);
        session.Update(160);
        Assert.False(session.IsStepping);
        Assert.Equal(blocked ? (320, 320, phase) : (336, 328, preview), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        if (blocked) Assert.Equal(trail, world.PartyTrail);
        else Assert.Equal(new PartyTrailSlot(320, 320, 3), world.PartyTrail[0]);
        Assert.Equal(2u, world.FrameNumber);
    }

    [Fact]
    public void Smooth_search_survives_an_empty_touch_at_the_departure_on_a_due_world_tick()
    {
        var empty = SceneSearchTests.Object(5, 320, 320) with { State = 1, TriggerMode = 4, TriggerEntry = 0 };
        var chest = SceneSearchTests.Object(6, 352, 336) with { TriggerMode = 1, TriggerEntry = 9 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([empty, chest]), DynamicFixture.Leader(),
            new DynamicFixture().Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.Update(0);
        session.SetDirection(null, pressed: 3);
        session.Update(10);
        session.PressSearch();
        session.Update(100);
        Assert.Null(session.PendingTrigger);
        session.Update(110);
        Assert.Equal(6, Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger).Caller);
        Assert.Equal(2u, session.World.FrameNumber);
    }

    [Fact]
    public void Smooth_search_at_70_ms_opens_the_chest_once_from_the_landing_and_cancels_the_turn()
    {
        var chest = SceneSearchTests.Object(5, 352, 336) with { TriggerMode = 1, TriggerEntry = 9 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([chest]), DynamicFixture.Leader(),
            new DynamicFixture().Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(30);
        var half = session.SampleLeader(50);
        Assert.Equal((328, 324), (half.X, half.Y));
        Assert.Equal((320, 320), (world.Leader.X, world.Leader.Y));
        session.SetDirection(null, pressed: 2);
        session.Update(60);
        session.PressSearch();
        session.Update(70);
        session.Update(99);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((320, 320, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));

        session.Update(100);
        var request = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(5, request.Caller);
        Assert.Equal((336, 328, 3, 1), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        Assert.False(session.IsStepping);
        session.StartTrigger(request.Id);
        session.Update(200);
        session.Update(300);
        Assert.Null(session.PendingTrigger);
        Assert.False(session.IsStepping);
        Assert.Equal((336, 328), (world.Leader.X, world.Leader.Y));
    }

    [Fact]
    public void Smooth_tap_just_after_a_world_frame_commits_only_at_100_ms_without_an_extra_auto_tick()
    {
        var fixture = new DynamicFixture();
        var walker = fixture.Rules().Objects.Single(o => o.Id == 6) with { State = 1 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([walker]), DynamicFixture.Leader(),
            fixture.Load(), Language(), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        var world = session.World;
        session.Update(unchecked((uint)-10)); // World ticks fall at -10 and +90 relative to the tap.
        var trail = world.PartyTrail.ToArray();
        session.Press(ExplorationKey.EastPrimary);
        Assert.True(session.Update(0));
        Assert.Equal((320, 320, 3, 0), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        session.Release(ExplorationKey.EastPrimary);
        session.Update(30);
        session.Update(50);
        Assert.Equal((1u, 65535, 16), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry));
        Assert.Equal((320, 320), (session.Current.Leader.X, session.Current.Leader.Y));
        session.Update(90);
        session.Update(99);
        Assert.Equal((320, 320, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(trail, world.PartyTrail);
        var autoPosition = (world.Objects[0].X, world.Objects[0].Y);
        Assert.True(session.Update(100));
        Assert.Equal((336, 328, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.False(world.IsPartyWalking);
        Assert.False(session.Current.IsWalking);
        Assert.Equal(world.Leader, session.Current.Leader);
        Assert.Equal(new PartyTrailSlot(320, 320, 3), world.PartyTrail[0]);
        Assert.Equal(trail[0], world.PartyTrail[1]);
        Assert.Equal((2u, 65534), (world.FrameNumber, world.ChaseSpeedChangeCycles));
        Assert.Equal(autoPosition, (world.Objects[0].X, world.Objects[0].Y));
        session.Update(200);
        Assert.Equal((336, 328, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(trail[0], world.PartyTrail[1]);
    }

    [Theory]
    [InlineData(0u, 99u, 100u, 350u, 449u, 450u)]
    [InlineData(4294967246u, 49u, 50u, 300u, 399u, 400u)]
    public void Classic_direction_is_sampled_once_per_due_world_frame_even_after_a_stall(
        uint start, uint early, uint due, uint late, uint beforeNext, uint next)
    {
        var session = NewSession(new DynamicFixture(), ExplorationMovementMode.Classic);
        var world = session.World;
        session.SetDirection(3);
        Assert.True(session.Update(start));
        Assert.Equal((336, 328, 1, 1u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));

        session.SetDirection(1);
        Assert.False(session.Update(early));
        Assert.Equal((336, 328, 3, 1u), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.FrameNumber));
        session.SetDirection(2);
        Assert.True(session.Update(due));
        Assert.Equal((352, 320, 2, 2u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
        Assert.True(session.Update(late));
        Assert.Equal((368, 312, 3, 3u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
        Assert.False(session.Update(beforeNext));
        Assert.True(session.Update(next));
        Assert.Equal((384, 304, 0, 4u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
        Assert.Equal(new PartyTrailSlot(368, 312, 2), world.PartyTrail[0]);
        Assert.Equal(new PartyTrailSlot(320, 320, 3), world.PartyTrail[3]);
        Assert.Equal(world.Leader, session.Current.Leader);
    }

    [Fact]
    public void Touch_suspends_object_upkeep_and_resumes_once_before_auto_and_held_movement()
    {
        var vanishing = new SceneObject(6, 320, 320, 1, 1, 0, 0, 0, 0, 0)
            { TriggerMode = 4, TriggerEntry = 9, AutoEntry = 15 };
        var touch = vanishing with { Id = 7, VanishTime = 0, AutoEntry = 0 };
        // Outside the viewport but within mode 10 range: restoration must skip Touch this tick.
        var hidden = touch with { Id = 8, X = 512, State = -1, TriggerMode = 10 };
        var session = new DynamicEventSession(SceneSearchTests.Rules([vanishing, touch, hidden]),
            DynamicFixture.Leader(), new DynamicFixture().Load(), Language(), 1, 0, 0);
        var world = session.World;
        var objects = world.Objects;
        session.Press(ExplorationKey.EastPrimary);
        session.PressSearch();
        Assert.True(session.Update(0));
        var request = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(7, request.Caller);
        Assert.False(session.Update(100));
        Assert.Equal((0, 15, -1), (objects[0].VanishTime, objects[0].AutoEntry, objects[2].State));
        Assert.Equal((0u, 0, 320, 320), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Leader.X, world.Leader.Y));

        session.StartTrigger(request.Id);
        Assert.True(session.Update(200));
        Assert.Null(session.PendingTrigger);
        Assert.Equal((0, 16, 1), (objects[0].VanishTime, objects[0].AutoEntry, objects[2].State));
        Assert.Equal((1u, 65535, 336, 328), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Leader.X, world.Leader.Y));
        Assert.True(session.Update(300));
        Assert.Equal(8, Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger).Caller);
        Assert.Equal((1u, 65535), (world.FrameNumber, world.ChaseSpeedChangeCycles));
    }

    [Fact]
    public void Classic_auto_opens_the_step_before_search_and_landing_touch_waits_for_the_next_frame()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[15] = Command(15, """{"op":"setState","eventObjectId":6,"state":1}""");
        var origin = SceneSearchTests.Object(5, 320, 320) with { State = 1, TriggerEntry = 1 };
        var gate = SceneSearchTests.Object(6, 336, 328) with { TriggerMode = 4, TriggerEntry = 9, AutoEntry = 15 };
        var target = SceneSearchTests.Object(7, 352, 336) with { TriggerMode = 1, TriggerEntry = 9 };
        var rules = SceneSearchTests.Rules([origin, gate, target]);
        var session = new DynamicEventSession(rules, DynamicFixture.Leader(), fixture.Load(), Language(), 1, 0, 0);
        Assert.Equal(new SceneSearchMatch(5, 0), rules.FindSearchTarget(session.Current.Leader));
        Assert.True(rules.IsBlocked(336, 328));

        session.SetDirection(3);
        session.PressSearch();
        Assert.True(session.Update(0));
        var world = session.World;
        Assert.Equal((1, 16), (world.Objects[1].State, world.Objects[1].AutoEntry));
        Assert.Equal((336, 328, 3), (world.Leader.X, world.Leader.Y, world.Leader.Direction));
        var search = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(7, search.Caller);
        session.StartTrigger(search.Id);
        Assert.True(session.Update(100));
        Assert.Equal(DynamicEventPhase.Returning, session.Phase);
        Assert.True(session.Update(200));
        Assert.Equal(6, Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger).Caller);
        Assert.Equal((1u, 65535), (world.FrameNumber, world.ChaseSpeedChangeCycles));
    }

    [Fact]
    public void Entering_without_a_script_clears_stale_search_but_advances_the_first_world_frame()
    {
        var session = NewSession(new DynamicFixture());
        session.World.EnteringScene = true;
        session.PressSearch();
        session.Update(100);
        Assert.False(session.World.EnteringScene);
        Assert.Null(session.PendingTrigger);
        Assert.Equal(1u, session.World.FrameNumber);
        session.PressSearch();
        Assert.True(session.Update(200));
        Assert.Equal(5, session.PendingTrigger!.Caller);
    }

    [Theory]
    [InlineData("end")]
    [InlineData("goto")]
    public void Auto_counted_loop_restarts_after_reaching_its_limit(string op)
    {
        var fixture = new DynamicFixture();
        fixture.Commands[4] = Command(4, """{"op":"waitUpdate","frames":6,"runTriggers":0,"updateGestures":0}""");
        fixture.Commands[15] = Command(15, op == "end"
            ? """{"op":"end","mode":"redirect","to":"L0015","limit":2}"""
            : """{"op":"goto","to":"L0015","limit":2}""");
        fixture.Commands[16] = Command(16, """{"op":"end","mode":"redirect","to":"L0015","limit":0}""");
        var session = NewSession(fixture);
        var walker = session.World.Objects.Single(o => o.Id == 6);
        StartAndCompleteDialogue(session);
        uint now = 300;
        for (int cycle = 0; cycle < 2; cycle++)
        {
            if (op == "end") // goto executes the jump in the same tick.
            {
                Assert.True(session.Update(now));
                now += 100;
                Assert.Equal((15, 1), (walker.AutoEntry, walker.AutoIdleCount));
            }
            Assert.True(session.Update(now));
            now += 100;
            Assert.Equal((16, 0), (walker.AutoEntry, walker.AutoIdleCount));
            Assert.True(session.Update(now));
            now += 100;
            Assert.Equal((15, 0), (walker.AutoEntry, walker.AutoIdleCount));
        }
    }

    [Fact]
    public void Auto_idle_counters_gate_goto_redirect_and_wait_fallthrough_per_reference()
    {
        // The trigger chain activates the auto object and ends after a one-frame wait, so the
        // wait tick itself is the first auto tick. goto limit 0 executes the jump and continues
        // in the same tick: the West walk step (-4,-2 at speed 2) runs immediately.
        var jump = new DynamicFixture();
        jump.Commands[4] = Command(4, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""");
        jump.Commands[5] = Command(5, """{"op":"face","direction":2,"frame":0}""");
        jump.Commands[15] = Command(15, """{"op":"goto","to":"L0016","limit":0}""");
        jump.Commands[16] = Command(16, """{"op":"walkStep","direction":1}""");
        jump.Commands[17] = Command(17, """{"op":"end","mode":"keep"}""");
        var session = NewSession(jump);
        var obj6 = session.World.Objects.Single(o => o.Id == 6);
        StartAndCompleteDialogue(session);
        Assert.True(session.Update(300)); // wait tick: the goto jump + walkStep in one tick
        Assert.Equal((348, 318), (obj6.X, obj6.Y));
        Assert.Equal(17, obj6.AutoEntry);
        Assert.Equal(TriggerScriptPhase.Completed, session.Trigger!.Phase);
        Assert.True(session.Update(400)); // the next due tick completes the trigger call
        Assert.Null(session.Trigger);

        // end redirect limit 2 sends the entry to the target on the first auto tick.
        var redirect = new DynamicFixture();
        redirect.Commands[4] = Command(4, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""");
        redirect.Commands[5] = Command(5, """{"op":"face","direction":2,"frame":0}""");
        redirect.Commands[15] = Command(15, """{"op":"end","mode":"redirect","to":"L0017","limit":2}""");
        redirect.Commands[16] = Command(16, """{"op":"walkStep","direction":1}""");
        redirect.Commands[17] = Command(17, """{"op":"end","mode":"keep"}""");
        var second = NewSession(redirect);
        var target = second.World.Objects.Single(o => o.Id == 6);
        StartAndCompleteDialogue(second);
        Assert.True(second.Update(300));
        Assert.Equal(17, target.AutoEntry);
        Assert.Equal(1, target.AutoIdleCount);
        Assert.Equal((352, 320), (target.X, target.Y)); // the redirect itself moves nothing

        // The auto frame wait holds its entry for frames-1 ticks, then falls through and resets.
        var waiting = new DynamicFixture();
        waiting.Commands[4] = Command(4, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""");
        waiting.Commands[5] = Command(5, """{"op":"face","direction":2,"frame":0}""");
        waiting.Commands[15] = Command(15, """{"op":"waitUpdate","frames":3,"runTriggers":0,"updateGestures":0}""");
        waiting.Commands[16] = Command(16, """{"op":"walkStep","direction":1}""");
        waiting.Commands[17] = Command(17, """{"op":"end","mode":"keep"}""");
        var third = NewSession(waiting);
        var waiter = third.World.Objects.Single(o => o.Id == 6);
        StartAndCompleteDialogue(third);
        Assert.True(third.Update(300)); // wait tick: auto holds its entry, counts to 1
        Assert.Equal(15, waiter.AutoEntry);
        Assert.True(third.Update(400)); // the completion tick ends the trigger call
        Assert.True(third.Update(500)); // exploring: second count still holds the entry
        Assert.Equal(15, waiter.AutoEntry);
        Assert.True(third.Update(600)); // third count reaches the frames word: fall through
        Assert.Equal(16, waiter.AutoEntry);
        Assert.Equal(0, waiter.AutoIdleCount);
    }

    [Fact]
    public void Content_only_named_auto_rejects_during_construction_before_world_updates()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[16] = JsonNode.Parse("""
            {"label":"L0016","op":"advanceEntry","next":"L0017",
             "source":{"index":16,"opcode":8,"operands":[0,0,0]}}
            """);
        var events = fixture.Load();
        var rules = fixture.Rules();
        var error = Assert.Throws<InvalidDataException>(() => new DynamicEventSession(rules, DynamicFixture.Leader(),
            events, Language(), events.GetEntry("scene", "npc"), 1, 0, 0));
        Assert.Contains("auto", error.Message);
        Assert.Contains("advanceEntry", error.Message);
        Assert.Contains("scene.json#L0016 @0010", error.Message);
        Assert.Equal(352, rules.Objects.Single(o => o.Id == 6).X);
        Assert.Equal(15, rules.Objects.Single(o => o.Id == 6).AutoEntry);
    }

    [Fact]
    public void Touch_objects_and_unsupported_auto_commands_reject_before_any_side_effect()
    {
        var fixture = new DynamicFixture();
        fixture.Commands[15] = Command(15, """{"op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0}""");
        Assert.Throws<InvalidDataException>(() => NewSession(fixture));

        // M8-2 (#286): touch-trigger objects (triggerMode >= 4) are now supported in DynamicEventSession.
        var touching = new DynamicFixture();
        var rules = touching.Rules(touchingObject: true);
        var session = new DynamicEventSession(rules, DynamicFixture.Leader(),
            touching.Load(), Language(), touching.Load().GetEntry("scene", "npc"), 1, 0, 0);
        Assert.Equal(6, session.World.Objects.Single(o => o.Id == 5).TriggerMode);
    }

    private static DynamicEventSession NewSession(DynamicFixture fixture,
        ExplorationMovementMode mode = ExplorationMovementMode.Classic) =>
        new(fixture.Rules(), DynamicFixture.Leader(), fixture.Load(), Language(), fixture.Load().GetEntry("scene", "npc"), 1, 0, 0)
            { MovementMode = mode };

    private static TriggerScriptSession StartAndCompleteDialogue(DynamicEventSession session)
    {
        session.PressSearch();
        Assert.True(session.Update(100));
        var pending = session.PendingTrigger!;
        Assert.NotNull(pending);
        var trigger = session.StartTrigger(pending.Id);
        var display = trigger.PendingDisplay!;
        Assert.NotNull(display);
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        Assert.True(trigger.AcknowledgeDisplay(display.Id));
        return trigger;
    }

    private static DialogueLanguagePackage Language() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]);

    private static JsonObject Command(int index, string body)
    {
        var command = JsonNode.Parse(body)!.AsObject();
        command["label"] = $"L{index:D4}";
        // The faithful format pins every next to its WORD-order successor.
        command["next"] = index >= 18 ? null : $"L{index + 1:D4}";
        int opcode = command["op"]!.GetValue<string>() switch
        {
            "end" => command["mode"]!.GetValue<string>() == "keep" ? 0 : 2,
            "goto" => 3, "call" => 4, "redraw" => 5, "showDialog" => 65535, "waitUpdate" => 9,
            "teleportParty" => 0x38, "setDialog" => command["box"]!.GetValue<string>() == "lower" ? 0x3D : 0x3C,
            "walkStep" => 11 + (int)command["direction"]!,
            "face" => 15, "walkTo" => 16, "setPartyFacing" => 21, "setPartyPos" => 70,
            "setTriggerMode" => 64, "setState" => 73, "hide" => 82, "setSceneScripts" => 109,
            "moveParty" => 110, "setObjectScript" => 144, "markFailed" => 65,
            _ => throw new InvalidOperationException("test command opcode unmapped"),
        };
        command["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""");
        return command;
    }

    internal sealed class DynamicFixture
    {
        public JsonObject Index { get; } = JsonNode.Parse("""
            {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":19,"byteLength":152,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["scene"]}
            """)!.AsObject();
        public Dictionary<string, JsonObject> Files { get; } = new()
        {
            ["scene"] = JsonNode.Parse("""
            {"formatVersion":1,"profile":"faithful","fileId":"scene","entries":[
              {"id":"npc","owner":{"type":"eventObject","id":5},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1},
              {"id":"walker","owner":{"type":"eventObject","id":6},"slot":"wAutoScript","kind":"auto","target":"L0015","sourceAddress":15}],
            "commands":[
              {"label":"L0000","op":"raw","next":"L0001","source":{"index":0,"opcode":134,"operands":[0,65535,8]}},
              {"label":"L0001","op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":60,"operands":[0,0,0]}},
              {"label":"L0002","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[61,0,0]}},
              {"label":"L0003","op":"setState","eventObjectId":6,"state":1,"next":"L0004","source":{"index":3,"opcode":73,"operands":[6,1,0]}},
              {"label":"L0004","op":"waitUpdate","frames":3,"runTriggers":0,"updateGestures":0,"next":"L0005","source":{"index":4,"opcode":9,"operands":[3,0,0]}},
              {"label":"L0005","op":"walkTo","x":9,"y":21,"h":0,"next":"L0006","source":{"index":5,"opcode":16,"operands":[9,21,0]}},
              {"label":"L0006","op":"face","direction":0,"frame":0,"next":"L0007","source":{"index":6,"opcode":15,"operands":[0,0,0]}},
              {"label":"L0007","op":"face","direction":0,"frame":0,"next":"L0008","source":{"index":7,"opcode":15,"operands":[0,0,0]}},
              {"label":"L0008","op":"face","direction":0,"frame":0,"next":"L0009","source":{"index":8,"opcode":15,"operands":[0,0,0]}},
              {"label":"L0009","op":"end","mode":"keep","next":"L0010","source":{"index":9,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0010","op":"raw","next":"L0011","source":{"index":10,"opcode":139,"operands":[0,0,0]}},
              {"label":"L0011","op":"raw","next":"L0012","source":{"index":11,"opcode":140,"operands":[0,0,0]}},
              {"label":"L0012","op":"raw","next":"L0013","source":{"index":12,"opcode":141,"operands":[0,0,0]}},
              {"label":"L0013","op":"raw","next":"L0014","source":{"index":13,"opcode":142,"operands":[0,0,0]}},
              {"label":"L0014","op":"raw","next":"L0015","source":{"index":14,"opcode":143,"operands":[0,0,0]}},
              {"label":"L0015","op":"face","direction":1,"frame":0,"next":"L0016","source":{"index":15,"opcode":15,"operands":[1,0,0]}},
              {"label":"L0016","op":"walkTo","x":9,"y":18,"h":0,"next":"L0017","source":{"index":16,"opcode":16,"operands":[9,18,0]}},
              {"label":"L0017","op":"hide","frames":0,"next":"L0018","source":{"index":17,"opcode":82,"operands":[0,0,0]}},
              {"label":"L0018","op":"end","mode":"keep","next":null,"source":{"index":18,"opcode":0,"operands":[0,0,0]}}]}
            """)!.AsObject()
        };
        public JsonArray Commands => Files["scene"]["commands"]!.AsArray();
        public TriggerEventCollection Load() => TriggerEventCollection.Parse(Index.ToJsonString(), Files.ToDictionary(p => p.Key, p => p.Value.ToJsonString()));

        private static readonly SceneSprite ObjectSprite = new(42, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

        public ushort DirectionalFrames { get; init; } = 3;
        public ushort AutoFrames { get; init; }

        public StaticSceneRules Rules(bool touchingObject = false) => new(
            new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]),
        [
            new SceneObject(5, 304, 328, 2, 0, 0, 42, 3, 0, 0, ObjectSprite) { TriggerMode = touchingObject ? (ushort)6 : (ushort)1, TriggerEntry = 1 },
            new SceneObject(6, 352, 320, 0, 0, 0, 42, DirectionalFrames, 0, 0, ObjectSprite)
                { TriggerMode = 0, AutoEntry = 15, SpriteFramesAuto = AutoFrames },
        ]);

        internal static StaticLeader Leader() => new(320, 320, 0, 0, 0, 3,
            new SceneSprite(41, Enumerable.Range(0, 16).Select(i => new SceneFrame(i, 20, 30))));
    }
}
