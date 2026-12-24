using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldTouchAndMenuTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Smooth_cancel_wins_over_held_fallback_but_not_a_new_direction(bool releaseBlock)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObjects(
            new PalGlobalEventObject { OwnerId = 1, X = 176, Y = 104, State = 2 }).Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var session = main.Dynamic!;
        host.Press(Key.Right);
        host.Press(Key.Up);
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat((session.World.Leader.Direction, session.IsStepping)).IsEqual((2, false));

        // Releasing the blocked direction exposes an already-held, passable one without a new edge.
        if (releaseBlock) host.Release(Key.Up);
        host.Tap(Key.Enter);
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        AssertThat(session.IsStepping).IsFalse();
        AssertThat((session.World.Leader.X, session.World.Leader.Y)).IsEqual(((short)160, (short)112));
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Smooth_menu_wins_over_search_during_the_step_and_opens_only_at_landing()
    {
        using var fixture = LandingCampaign();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        bool sent = false, openedEarly = false;
        void Observe()
        {
            if (world.Leader.X == 160 && main.Menu!.Mode != ExplorationMenuMode.Closed) openedEarly = true;
            if (sent || !session.IsStepping) return;
            sent = true;
            host.Tap(Key.Enter);
            host.Tap(Key.Escape);
        }
        main.UpdateCompleted += Observe;
        try
        {
            host.Press(Key.Right);
            await host.WaitFor(() => world.Leader.X != 160 || openedEarly || world.FrameNumber >= 4, "first step resolved");
        }
        finally
        {
            main.UpdateCompleted -= Observe;
            host.Release(Key.Right);
        }
        AssertThat((sent, openedEarly)).IsEqual((true, false));
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        AssertThat((world.Leader.X, world.Leader.Y, session.IsStepping)).IsEqual(((short)176, (short)120, false));
        AssertThat((main.WorldRenderPlan!.CameraX, main.WorldRenderPlan.CameraY)).IsEqual((16, 8));
        host.Tap(Key.Escape);
        uint landed = world.FrameNumber;
        await host.WaitFor(() => world.FrameNumber > landed, "closed menu returned to exploration");
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat(session.PendingTrigger).IsNull();
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        AssertThat(session.IsStepping).IsFalse();
        host.AssertHealthy();
    }

    [TestCase(true, Timeout = 20000)]
    [TestCase(false, Timeout = 20000)]
    public async Task Smooth_search_after_a_turn_tap_rechecks_the_landing_objects_even_when_none_remain(bool secondChest)
    {
        using var fixture = LandingCampaign(secondChest);
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        int sent = 0;
        (int X, int Y, int Direction, bool Stepping, int State, int? Caller)? landing = null;
        bool earlyTrigger = false;
        void Observe()
        {
            if (world.Leader.X != 160)
            {
                landing ??= (world.Leader.X, world.Leader.Y, world.Leader.Direction, session.IsStepping,
                    world.Objects[0].State, session.PendingTrigger?.Caller);
                return;
            }
            earlyTrigger |= session.PendingTrigger is not null || main.WorldCash!.Cash != 0;
            if (!session.IsStepping || sent >= 2 || world.Objects[0].State != 1) return;
            host.Tap(sent++ == 0 ? Key.Up : Key.Enter);
        }
        main.UpdateCompleted += Observe;
        try
        {
            host.Tap(Key.Right);
            await host.WaitFor(() => world.FrameNumber >= 4 || earlyTrigger, "world advanced beyond the landing");
        }
        finally { main.UpdateCompleted -= Observe; }
        AssertThat((sent, earlyTrigger)).IsEqual((2, false));
        AssertThat(landing!.Value).IsEqual((176, 120, 3, false, 0, secondChest ? (int?)2 : null));
        AssertThat(main.WorldCash!.Cash).IsEqual(secondChest ? 10u : 0u);
        AssertThat(session.PendingTrigger).IsNull();
        AssertThat((world.Leader.X, world.Leader.Y, session.IsStepping)).IsEqual(((short)176, (short)120, false));
        host.AssertHealthy();
    }

    [TestCase(true, Timeout = 20000)]
    [TestCase(false, Timeout = 20000)]
    public async Task Smooth_landing_teleport_preempts_the_buffered_menu_or_search_and_leaves_no_old_input(bool menu) =>
        await ApproachChest(Landing.Teleport, menu);

    [TestCase(false)]
    [TestCase(true)]
    public async Task Buffered_search_opens_the_chest_once_unless_an_auto_script_blocks_the_landing(bool blocked) =>
        await ApproachChest(blocked ? Landing.Blocked : Landing.Open, menu: false);

    private enum Landing { Open, Teleport, Blocked }

    private static async Task ApproachChest(Landing outcome, bool menu)
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithAdditionalScene(new(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 3, SpriteIds: [10, 11]))
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 176, Y = 120, State = 1, TriggerEntry = 1,
                    TriggerMode = outcome == Landing.Open ? 0 : 4, AutoEntry = outcome == Landing.Blocked ? 5 : 0 },
                // Reachable from both A and B so a stray search during the return would also open it.
                new PalGlobalEventObject { OwnerId = 2, X = 192, Y = 128, State = 1, TriggerMode = 2, TriggerEntry = 3 },
                new PalGlobalEventObject { OwnerId = 3, X = 176, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 3 })
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"changeScene","sceneId":2,"next":"L0002","source":{"index":1,"opcode":89,"operands":[2,0,0]}},
                  {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0003","op":"changeCash","amount":10,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[10,0,0]}},
                  {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0006","op":"setState","eventObjectId":1,"state":2,"next":"L0007","source":{"index":6,"opcode":73,"operands":[1,2,0]}},
                  {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(GameSceneConfiguration.Create(fixture.RootUri, titleMenu: false,
            settingsPath: fixture.SettingsPath));
        AssertThat(host.Main.Dynamic!.MovementMode).IsEqual(ExplorationMovementMode.Smooth);
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        var trail = world.PartyTrail.ToArray();
        bool sent = false, opened = false, continued = false, earlyTrigger = false, returning = false, trailChanged = false;
        (uint Frame, int? Caller)? landing = null;
        void Observe()
        {
            opened |= main.Menu!.Mode != ExplorationMenuMode.Closed;
            if (world.Leader.X == 160)
            {
                earlyTrigger |= session.PendingTrigger is not null || main.WorldCash!.Cash != 0;
                trailChanged |= !world.PartyTrail.SequenceEqual(trail);
                returning |= world.FrameNumber == 2 && world.Objects[0].State == 2 && session.IsStepping;
            }
            if (world.Leader.X != 160)
            {
                landing ??= (world.FrameNumber, session.PendingTrigger?.Caller);
                continued |= session.IsStepping;
            }
            if (sent || !session.IsStepping) return;
            sent = true;
            host.Tap(menu ? Key.Escape : Key.Enter);
        }
        main.UpdateCompleted += Observe;
        try
        {
            host.Tap(Key.Right);
            await host.WaitFor(() => opened || world.FrameNumber >= 4, "two free frames after the entrance");
        }
        finally { main.UpdateCompleted -= Observe; }
        AssertThat((sent, opened, continued, earlyTrigger)).IsEqual((true, false, false, false));
        if (outcome == Landing.Blocked)
        {
            AssertThat((returning, trailChanged, landing.HasValue)).IsEqual((true, false, false));
            AssertThat((world.SceneId, world.Leader.X, world.Leader.Y)).IsEqual((1, (short)160, (short)112));
            AssertThat((main.WorldRenderPlan!.CameraX, main.WorldRenderPlan.CameraY)).IsEqual((0, 0));
        }
        else
        {
            bool teleport = outcome == Landing.Teleport;
            AssertThat(landing!.Value).IsEqual((2u, teleport ? (int?)1 : 2));
            AssertThat((world.SceneId, world.Leader.X, world.Leader.Y)).IsEqual((teleport ? 2 : 1, (short)176, (short)120));
        }
        AssertThat(main.WorldCash!.Cash).IsEqual(outcome == Landing.Open ? 10u : 0u);
        AssertThat(session.IsStepping).IsFalse();
        AssertThat(session.BlocksSceneUpdates).IsFalse();
        host.AssertHealthy();
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task Smooth_empty_touch_draws_the_turned_object_on_the_first_landing_update(bool held)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObjects(
            new() { OwnerId = 1, X = 176, Y = 120, State = 1, SpriteId = 10, SpriteFrames = 1, TriggerMode = 4 },
            new() { OwnerId = 2, X = 336, Y = 160, State = 1, AutoEntry = 1 })
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"waitUpdate","frames":3,"runTriggers":0,"updateGestures":0,"next":"L0002","source":{"index":1,"opcode":9,"operands":[3,0,0]}},
                  {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var session = host.Main.Dynamic!;
        var world = session.World;
        StaticScenePlan? landing = null;
        (uint Frame, int Chase, int Auto) clocks = default;
        (int Direction, int Frame, bool Stepping, bool Triggered) contact = default;
        int? previewPhase = null;
        int phase = -1;
        void Observe()
        {
            if (world.Leader.X == 160 && session.IsStepping)
                previewPhase ??= host.Main.WorldRenderPlan!.StepPhase;
            if (landing is not null || world.Leader.X != 176 || world.Leader.Y != 120) return;
            landing = host.Main.WorldRenderPlan;
            clocks = (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[1].AutoIdleCount);
            contact = (world.Objects[0].Direction, world.Objects[0].CurrentFrame, session.IsStepping, session.PendingTrigger is not null);
            phase = world.Leader.StepPhase;
            if (held) host.Release(Key.Right);
        }
        host.Main.UpdateCompleted += Observe;
        try
        {
            if (held) host.Press(Key.Right); else host.Tap(Key.Right);
            await host.WaitFor(() => landing is not null || world.FrameNumber >= 4, "first east landing");
        }
        finally { host.Main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
        AssertThat(clocks).IsEqual((2u, 65534, 2));
        AssertThat(contact).IsEqual((1, 0, held, false));
        AssertThat(previewPhase).IsEqual(phase);
        AssertThat(landing!.Commands.Single(c => c.ObjectId == 1).FrameIndex).IsEqual(1);
    }

    private static SyntheticCampaignFixture LandingCampaign(bool secondChest = true) => SyntheticCampaignFixture.Create()
        .WithEventObjects(
            new PalGlobalEventObject { OwnerId = 1, X = 176, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1 },
            new PalGlobalEventObject { OwnerId = 2, X = 192, Y = 128, State = 1, TriggerMode = secondChest ? 1 : 0,
                TriggerEntry = 3, AutoEntry = 5 })
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeCash","amount":1,"to":"L0000","next":"L0002","source":{"index":1,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"changeCash","amount":10,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[10,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0006","op":"setState","eventObjectId":1,"state":0,"next":"L0007","source":{"index":6,"opcode":73,"operands":[1,0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    private static SyntheticCampaignFixture TouchCampaign(int entry) =>
        SyntheticCampaignFixture.Create().WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0002","op":"end","mode":"advance","next":"L0003","source":{"index":2,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"changeCash","amount":1,"to":"L0000","next":"L0005","source":{"index":4,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0005","op":"changeCash","amount":2,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[2,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0007","op":"changeCash","amount":10,"to":"L0000","next":"L0008","source":{"index":7,"opcode":30,"operands":[10,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
            ]
            """).WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 160, Y = 112, State = 1, TriggerMode = 4, TriggerEntry = entry },
                new PalGlobalEventObject { OwnerId = 2, X = 192, Y = 128, State = 1, TriggerMode = 1, TriggerEntry = 7, AutoEntry = 4 })
            .Build();

    [TestCase]
    public async Task Smooth_held_departure_from_spawn_rearms_the_retained_touch_only_on_return()
    {
        using var fixture = TouchCampaign(1);
        using var host = new WorldBoundaryHost(fixture, ExplorationMovementMode.Smooth);
        var session = host.Main.Dynamic!;
        var world = session.World;
        var contacts = new System.Collections.Generic.HashSet<Guid>();
        void Observe()
        {
            if (session.PendingTrigger is { Caller: 1, SourceAddress: 1 } request) contacts.Add(request.Id);
        }
        host.Main.UpdateCompleted += Observe;
        try
        {
            AssertThat(await host.FirstRightStep(tap: false)).IsEqual((true, 160, 112));
            await host.WaitFor(() => world.FrameNumber >= 3 || contacts.Count > 1, "two auto steps and departure");
            AssertThat(contacts.Count).IsEqual(1);
            AssertThat((world.Leader.X, world.Leader.Y, session.IsStepping)).IsEqual(((short)176, (short)120, false));
            AssertThat(host.Main.WorldCash!.Cash).IsEqual(3u);
            uint frame = world.FrameNumber;
            host.Tap(Key.Left);
            await host.WaitFor(() => contacts.Count > 1 || world.FrameNumber - frame >= 3, "back on the same tile");
            AssertThat(contacts.Count).IsEqual(2);
            AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)160, (short)112));
        }
        finally { host.Main.UpdateCompleted -= Observe; }
        host.AssertHealthy();
    }

    [TestCase(0, 0, Timeout = 20000)]
    [TestCase(1, 1, Timeout = 20000)]
    [TestCase(2, 3, Timeout = 20000)]
    public async Task Touch_allows_two_auto_steps_walking_away_search_and_menu(int entry, int nextEntry)
    {
        using var fixture = TouchCampaign(entry);
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var world = session.World;
            for (int round = 1; round <= 2; round++)
            {
                if (entry != 0)
                {
                    await host.WaitFor(() => session.PendingTrigger != null, "touch before later auto");
                    var request = session.PendingTrigger!;
                    AssertThat((request.Caller, request.SourceAddress)).IsEqual((1, round == 1 ? entry : nextEntry));
                    AssertThat(world.Objects[1].AutoEntry).IsEqual(3 + round);
                }
                if (round == 2) host.Press(Key.Right);
                await host.WaitFor(() => world.FrameNumber >= round || session.Phase == DynamicEventPhase.Returning, "touch return");
                AssertThat(world.FrameNumber).IsEqual((uint)round);
                AssertThat(world.Objects[0].TriggerEntry).IsEqual(nextEntry);
                AssertThat(world.Objects[1].AutoEntry).IsEqual(4 + round);
                AssertThat(main.WorldCash!.Cash).IsEqual(round == 1 ? 1u : 3u);
            }
            host.Release(Key.Right);
            AssertThat(((int)world.Leader.X, (int)world.Leader.Y)).IsEqual((176, 120));
            host.Tap(Key.Enter);
            await host.WaitFor(() => world.FrameNumber >= 3 && !session.BlocksSceneUpdates, "search after stepping off");
            AssertThat(main.WorldCash!.Cash).IsEqual(13u);
            await OpenAndCloseMenu(host);
        });
    }

    [TestCase(1, true, Timeout = 20000)]
    [TestCase(1, false, Timeout = 20000)]
    [TestCase(4, true, Timeout = 20000)]
    [TestCase(4, false, Timeout = 20000)]
    public async Task Auto_pause_owns_the_next_key_not_the_menu_edge_before_it_started(int autoEntry, bool earlyMenu)
    {
        using var fixture = InputCampaign(autoEntry);
        bool movie = autoEntry == 4;
        if (movie) WorldNestedAutoWaitTests.InstallTwoFrameMovie(fixture);
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            if (earlyMenu) host.Tap(Key.Escape);
            await host.AwaitUpdates(1);
            var request = session.PendingAutoTransition!;
            AssertThat(request.Kind).IsEqual(movie ? "playRng" : "waitForAnyKey");
            AssertThat(request.Position.SourceAddress).IsEqual(autoEntry);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            AssertThat(main.WorldCash!.Cash).IsEqual(0u);
            if (movie)
            {
                AssertThat(request.RngPlayback!.RngId).IsEqual(0);
                AssertThat(main.WorldCutscenePlayer!.RngFramesPresented).IsEqual(1);
            }
            else if (earlyMenu)
            {
                host.Tap(Key.Down);
                await host.AwaitUpdates(1);
                AssertThat(session.PendingAutoTransition!.Id).IsEqual(request.Id);
            }
            host.Tap(earlyMenu && !movie ? Key.Enter : Key.Escape);
            await host.AwaitUpdates(1);
            AssertThat(session.PendingAutoTransition).IsNull();
            AssertThat(session.AcknowledgeAutoTransition(request.Id)).IsFalse();
            AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
            if (movie) AssertThat(main.WorldCutscenePlayer!.RngFramesPresented).IsEqual(1);
            await host.WaitFor(() => session.World.FrameNumber > 0, "auto successor after receipt");
            AssertThat(main.WorldCash.Cash).IsEqual(1u);
            AssertThat(session.PendingTrigger).IsNull();
            await OpenAndCloseMenu(host);
        });
    }

    [TestCase(true, true, Timeout = 20000)]
    [TestCase(true, false, Timeout = 20000)]
    [TestCase(false, true, Timeout = 20000)]
    [TestCase(false, false, Timeout = 20000)]
    public async Task Menu_wins_over_search_in_either_order_without_replaying_it_on_close(bool inReach, bool menuFirst)
    {
        using var fixture = InputCampaign(0, inReach);
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            await host.WaitFor(() => session.World.FrameNumber > 0, "first exploration frame");
            host.Tap(menuFirst ? Key.Escape : Key.Enter);
            host.Tap(menuFirst ? Key.Enter : Key.Escape);
            await host.AwaitUpdates(1);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.MainMenu);
            AssertThat(session.PendingTrigger).IsNull();
            AssertThat(main.WorldCash!.Cash).IsEqual(0u);
            host.Tap(Key.Escape);
            await host.AwaitUpdates(1);
            AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
            uint closed = session.World.FrameNumber;
            await host.WaitFor(() => session.World.FrameNumber > closed, "first world frame after closing");
            AssertThat(session.PendingTrigger).IsNull();
            AssertThat(main.WorldCash.Cash).IsEqual(0u);
            uint beforeSearch = session.World.FrameNumber;
            host.Tap(Key.Enter);
            await host.WaitFor(() => session.World.FrameNumber > beforeSearch && !session.BlocksSceneUpdates, "fresh search");
            AssertThat(main.WorldCash.Cash).IsEqual(inReach ? 10u : 0u);
        });
    }

    private static SyntheticCampaignFixture InputCampaign(int autoEntry, bool inReach = true) =>
        SyntheticCampaignFixture.Create().WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"waitForAnyKey","next":"L0002","source":{"index":1,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0002","op":"changeCash","amount":1,"to":"L0000","next":"L0003","source":{"index":2,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"playRng","startFrame":0,"endFrame":1,"speed":1,"next":"L0005","source":{"index":4,"opcode":55,"operands":[0,1,1]}},
              {"label":"L0005","op":"changeCash","amount":1,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0007","op":"changeCash","amount":10,"to":"L0000","next":"L0008","source":{"index":7,"opcode":30,"operands":[10,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
            ]
            """).WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = inReach ? 144 : 224, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 7 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 1, AutoEntry = autoEntry }).Build();

    private static async Task OpenAndCloseMenu(WorldBoundaryHost host)
    {
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
    }

    private static async Task Run(SyntheticCampaignFixture fixture, Func<WorldBoundaryHost, Task> check)
    {
        string saves = $"user://touch-menu-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves));
            AssertThat(host.Main.Dynamic!.MovementMode).IsEqual(ExplorationMovementMode.Classic);
            await check(host);
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }
}
