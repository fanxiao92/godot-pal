using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldSceneRevisitTests
{
    [TestCase(0, Timeout = 25000)]
    [TestCase(1, Timeout = 25000)]
    public async Task Loaded_equipment_installs_a_remote_auto_checked_only_on_the_next_search(int store)
    {
        using var fixture = Campaign(store);
        string saves = $"user://world-revisit-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves));
            var main = host.Main;
            await RedirectEquipment(host, fixture);
            await SaveAndLoad(host);

            var world = main.Dynamic!.World;
            var original = main.ActiveScene!;
            int disposed = main.ActiveSceneDisposedCount;
            AssertThat((world.SceneId, original.MapId)).IsEqual((1, 1));
            AssertThat(world.AllObjects.Single(o => o.Id == 3).AutoEntry).IsEqual(9);
            AssertThat(main.WorldSceneSwitches).IsEqual(0);
            AssertThat(main.Shop).IsNull();

            int? firstMap = null;
            void ObserveFirstDraw()
            {
                int map = main.WorldRenderPlan!.Commands.First(c => c.Source == SceneDrawSource.Background).ResourceId;
                if (map != 1) firstMap ??= map;
            }
            main.UpdateCompleted += ObserveFirstDraw;
            try
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => main.Failure is not null || main.WorldSceneSwitches != 0,
                    "separate search requests scene 2");
            }
            finally { main.UpdateCompleted -= ObserveFirstDraw; }

            if (store == 0)
            {
                AssertThat(main.Failure!).Contains("showBuyMenu store 0 is not authored");
                AssertThat(main.WorldLoadFailureTerminal).IsFalse();
                AssertThat(main.WorldSceneSwitches).IsEqual(0);
                AssertThat(firstMap).IsNull();
                AssertThat(world.SceneId).IsEqual(1);
                AssertThat(world.ActiveRules!.MapId).IsEqual(1);
                AssertThat(world.Objects.Select(o => o.Id).ToArray()).ContainsExactly(1, 2);
                // Main.Fail tears down the one active scope. A premature swap would release two.
                AssertThat(main.ActiveSceneDisposedCount - disposed).IsEqual(1);
                AssertThat(original.IsDisposed).IsTrue();
                AssertThat(main.ActiveScene).IsNull();
                return;
            }

            host.AssertHealthy();
            AssertThat(firstMap).IsEqual(2);
            AssertThat(original.IsDisposed).IsTrue();
            AssertThat(main.ActiveSceneDisposedCount - disposed).IsEqual(1);
            AssertThat((world.SceneId, world.ActiveRules!.MapId, main.ActiveScene!.MapId)).IsEqual((2, 2, 2));
            await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "scene 2 auto opens store 1");
            await Press(host, Key.Escape);
            await host.WaitFor(() => !main.Dynamic.BlocksSceneUpdates, "shop returns to exploration");
            AssertThat(world.Objects.Single().AutoEntry).IsEqual(10);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldSceneSwitches == 2 && !world.EnteringScene
                && !main.Dynamic.BlocksSceneUpdates && main.ActiveWorldTransition is null, "return to scene 1");
            AssertThat((world.SceneId, main.ActiveScene!.MapId)).IsEqual((1, 1));
            await SaveAndLoad(host);
            AssertThat(main.Dynamic.World.AllObjects.Single(o => o.Id == 3).AutoEntry).IsEqual(10);
            host.Press(Key.Right);
            await host.WaitFor(() => main.Exploration!.Leader.X > 160, "move after reopening scene 1");
            host.Release(Key.Right);
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase(2, 9, Timeout = 25000)]
    [TestCase(2, 15, Timeout = 25000)]
    [TestCase(2, 65534, Timeout = 25000)]
    [TestCase(3, 9, Timeout = 25000)]
    [TestCase(3, 15, Timeout = 25000)]
    [TestCase(3, 65534, Timeout = 25000)]
    public async Task Dormant_auto_is_checked_when_its_scene_is_selected_but_never_runs(int owner, int entry)
    {
        using var fixture = Campaign(1, owner, entry, remoteState: 0);
        string saves = $"user://world-dormant-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves));
            var main = host.Main;
            await RedirectEquipment(host, fixture);
            var original = main.ActiveScene!;
            var previous = main.Dynamic!;
            await SaveAndRequestLoad(host);
            string diagnostic = entry == 15 ? "@000F" : owner == 2 ? "@FFFE for scene 1 object 2" : "@FFFE for scene 2 object 3";
            if (owner == 2 && entry != 9)
            {
                AssertThat(main.WorldLoadFailureTerminal).IsTrue();
                AssertThat(main.WorldLoadFailure!).Contains(diagnostic);
                AssertThat(original.IsDisposed).IsFalse();
                AssertThat(ReferenceEquals(previous, main.Dynamic)).IsTrue();
                AssertThat(previous.World.Objects.Single(o => o.Id == 2).AutoEntry).IsEqual(0);
                await Press(host, Key.Enter);
                AssertThat(main.WorldLoadFailureTerminal).IsFalse();
                await Press(host, Key.Escape);
                await Press(host, Key.Escape);
                await Press(host, Key.Escape);
                AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            }
            else
            {
                AssertThat(main.WorldLoadFailureTerminal).IsFalse();
                AssertThat(original.IsDisposed).IsTrue();
                var world = main.Dynamic!.World;
                AssertThat(world.SceneId).IsEqual(1);
                var obj = world.AllObjects.Single(o => o.Id == owner);
                AssertThat((obj.State, obj.AutoEntry)).IsEqual((0, entry));
                if (owner == 3)
                {
                    int disposed = main.ActiveSceneDisposedCount;
                    host.Tap(Key.Enter);
                    await host.WaitFor(() => main.Failure is not null || main.WorldSceneSwitches != 0,
                        "check dormant object on scene 2 entry");
                    if (entry != 9)
                    {
                        AssertThat(main.Failure!).Contains(diagnostic);
                        AssertThat(main.WorldSceneSwitches).IsEqual(0);
                        AssertThat(main.ActiveSceneDisposedCount - disposed).IsEqual(1);
                        AssertThat((world.SceneId, world.ActiveRules!.MapId)).IsEqual((1, 1));
                        return;
                    }
                    AssertThat((world.SceneId, main.ActiveScene!.MapId)).IsEqual((2, 2));
                }
                uint frame = world.FrameNumber;
                await host.WaitFor(() => world.FrameNumber != frame || main.Shop is not null, "first exploration tick");
                AssertThat(main.Shop).IsNull();
                AssertThat(obj.AutoEntry).IsEqual(9);
            }
            host.Press(Key.Right);
            await host.WaitFor(() => main.Exploration!.Leader.X > 160, "movement with a dormant object");
            host.Release(Key.Right);
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static async Task RedirectEquipment(WorldBoundaryHost host, SyntheticCampaignFixture fixture)
    {
        var main = host.Main;
        await host.AwaitUpdates(1);
        AssertThat(main.WorldManifest!.SaveContentIdentity).IsEqual(fixture.SourceIdentity);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Dynamic!.World.Objects.First().TriggerEntry == 4 && !main.Dynamic.BlocksSceneUpdates,
            "search redirects equipment replay and returns to exploration");
        AssertThat(main.Dynamic!.World.AllObjects.All(o => o.AutoEntry == 0)).IsTrue();
    }

    private static async Task Press(WorldBoundaryHost host, Key key)
    {
        host.Tap(key);
        await host.AwaitUpdates(1);
        host.AssertHealthy();
    }

    private static async Task SaveAndLoad(WorldBoundaryHost host)
    {
        var main = host.Main;
        var scope = main.ActiveScene!;
        await SaveAndRequestLoad(host);
        AssertThat(main.WorldLoadFailureTerminal).IsFalse();
        AssertThat(scope.IsDisposed).IsTrue();
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
    }

    private static async Task SaveAndRequestLoad(WorldBoundaryHost host)
    {
        var main = host.Main;
        await Press(host, Key.Escape);
        await Press(host, Key.Up);
        await Press(host, Key.Enter);
        await Press(host, Key.Enter);
        AssertThat(main.Menu!.SystemIntent).IsEqual(ExplorationSystemIntent.Save);
        await Press(host, Key.Enter);
        AssertThat(main.CurrentRecoverySlot).IsEqual(1);
        await Press(host, Key.Escape);
        await Press(host, Key.Down);
        await Press(host, Key.Enter);
        AssertThat(main.Menu.SystemIntent).IsEqual(ExplorationSystemIntent.Load);
        AssertThat(main.Menu.SelectedSaveSlot).IsEqual(1);
        await Press(host, Key.Enter);
    }

    private static SyntheticCampaignFixture Campaign(int store, int owner = 3, int entry = 9, int remoteState = 1) =>
        SyntheticCampaignFixture.Create()
        .WithStores(stores => { if (store == 0) stores.RemoveAll(row => row.StoreId == 0); })
        .WithObjects(items => items.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 1, 0, 0, 66] }))
        .WithWords("en", words => words[160] = "Cap")
        .WithRoles(roles => roles[0].Equipment[0] = 160)
        .WithAdditionalScene(new(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 3, SpriteIds: [11]))
        .WithEventObjects(
            new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 2, SpriteId = 10, SpriteFrames = 1 },
            new() { OwnerId = 2, X = 224, Y = 160, State = 0 },
            new() { OwnerId = 3, X = 144, Y = 120, State = remoteState, TriggerMode = 1, TriggerEntry = 13, SpriteId = 11, SpriteFrames = 1 })
        // First search redirects equipment to 6. Only restore installs the selected auto;
        // subsequent searches use 4 (leave) and 13 (return). Replay advances to a safe end.
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0002","op":"setObjectScript","objectId":160,"value":6,"slotIndex":1,"next":"L0003","source":{"index":2,"opcode":144,"operands":[160,6,1]}},
              {"label":"L0003","op":"end","mode":"advance","next":"L0004","source":{"index":3,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0004","op":"changeScene","sceneId":2,"next":"L0005","source":{"index":4,"opcode":89,"operands":[2,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":"L0006","source":{"index":5,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0006","op":"setAutoEntry","eventObjectId":{{{owner}}},"entry":{{{entry}}},"next":"L0007","source":{"index":6,"opcode":36,"operands":[{{{owner}}},{{{entry}}},0]}},
              {"label":"L0007","op":"end","mode":"advance","next":"L0008","source":{"index":7,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"call","to":"L000B","eventObjectId":0,"next":"L000A","source":{"index":9,"opcode":4,"operands":[11,0,0]}},
              {"label":"L000A","op":"end","mode":"keep","next":"L000B","source":{"index":10,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000B","op":"showBuyMenu","storeId":{{{store}}},"next":"L000C","source":{"index":11,"opcode":38,"operands":[{{{store}}},0,0]}},
              {"label":"L000C","op":"end","mode":"keep","next":"L000D","source":{"index":12,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000D","op":"changeScene","sceneId":1,"next":"L000E","source":{"index":13,"opcode":89,"operands":[1,0,0]}},
              {"label":"L000E","op":"end","mode":"keep","next":"L000F","source":{"index":14,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000F","op":"raw","next":null,"source":{"index":15,"opcode":50,"operands":[0,0,0]}}
            ]
            """)
        .Build();
}
