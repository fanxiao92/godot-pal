using System;
using System.IO;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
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
    [TestCase(0, 0, Timeout = 20000)]
    [TestCase(1, 1, Timeout = 20000)]
    [TestCase(2, 3, Timeout = 20000)]
    public async Task Touch_allows_two_auto_steps_walking_away_search_and_menu(int entry, int nextEntry)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithCommandsJson("""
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
