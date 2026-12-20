using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Extract;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldImmediateMapReloadTests
{
    // The party faces south at (160,112); 0084 checks terrain only, at (144,120).
    private const int SouthCell = (7 * 64 + 4) * 2 + 1;

    [TestCase(65535, 1, true, Timeout = 20000)]
    [TestCase(65535, 2, false, Timeout = 20000)]
    [TestCase(1, 1, false, Timeout = 20000)]
    [TestCase(1, 2, true, Timeout = 20000)]
    [TestCase(0, 1, false, Timeout = 20000)]
    public async Task Search_places_and_branches_on_the_map_loaded_by_the_previous_instruction(
        int scene, int blockedMap, bool placed)
    {
        // No second scene can supply map 2: only the selected-scene exporter sees this instruction.
        byte[] reload = [0x99, 0, (byte)scene, (byte)(scene >> 8), 2, 0, 0, 0];
        var maps = WorldBundleExporter.CollectDynamicMapIds(reload, new HashSet<int> { 1 });
        using var fixture = SyntheticCampaignFixture.Create().WithDynamicMaps(maps).WithBlockedCell(blockedMap, SouthCell)
            .WithEventObject1Trigger(1).WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeSceneMap","sceneId":{{{scene}}},"mapNum":2,"next":"L0002","source":{"index":1,"opcode":153,"operands":[{{{scene}}},2,0]}},
              {"label":"L0002","op":"placeUsedItem","eventObjectId":2,"state":3,"to":"L0005","next":"L0003","source":{"index":2,"opcode":132,"operands":[2,3,5]}},
              {"label":"L0003","op":"changeCash","amount":1,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeCash","amount":10,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[10,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var host = Start(fixture);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.WaitFor(() => world.FrameNumber > 0, "first exploration frame");
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Failure is not null || main.WorldCash!.Cash > 0, "0084 success or failure branch");
        host.AssertHealthy();
        AssertThat(world.Scenes[1].MapId).IsEqual(scene == 0 ? 1 : 2);
        AssertThat(main.WorldMapReloads).IsEqual(scene == 65535 ? 1 : 0);
        AssertThat(main.ActiveScene!.MapId).IsEqual(scene == 65535 ? 2 : 1);
        var item = world.Objects[1];
        AssertThat((item.X, item.Y, item.State, main.WorldCash!.Cash))
            .IsEqual(placed ? (144, 120, 3, 1u) : (224, 160, 2, 10u));
        host.AssertHealthy();
    }

    [TestCase(true, 1, true, Timeout = 20000)]
    [TestCase(true, 2, false, Timeout = 20000)]
    [TestCase(false, 1, false, Timeout = 20000)]
    [TestCase(false, 2, true, Timeout = 20000)]
    public async Task Auto_placement_uses_only_preceding_reloads(bool reloadFirst, int blockedMap, bool placed)
    {
        using var fixture = Autos(blockedMap, reloadFirst ? 1 : 3, reloadFirst ? 3 : 1);
        using var host = Start(fixture);
        var main = host.Main;
        var world = main.Dynamic!.World;
        var item = world.Objects[1];
        var placer = world.Objects[reloadFirst ? 1 : 0];
        (int X, int Y, int State, int Entry, uint Cash, int Reloads)? first = null, second = null;
        void Capture()
        {
            var sample = (item.X, item.Y, item.State, placer.AutoEntry, main.WorldCash!.Cash, main.WorldMapReloads);
            if (first is null) first = sample;
            else if (placer.AutoEntry != first.Value.Entry) second ??= sample;
        }
        main.UpdateCompleted += Capture;
        try { await host.WaitFor(() => second.HasValue, "next auto instruction"); }
        finally { main.UpdateCompleted -= Capture; }
        AssertThat(first.HasValue && second.HasValue).IsTrue();
        var start = first!.Value;
        AssertThat(start.Reloads).IsEqual(1);
        AssertThat((start.X, start.Y, start.State, start.Entry))
            .IsEqual(placed ? (144, 120, 3, 4) : (224, 160, 1, 6));
        AssertThat(start.Cash).IsEqual(0u);
        AssertThat(second!.Value.Cash).IsEqual(placed ? 1u : 10u);
        AssertThat(second.Value.Reloads).IsEqual(1);
        host.AssertHealthy();
    }

    [TestCase(1, false, 160, 112, Timeout = 20000)]
    [TestCase(1, true, 176, 120, Timeout = 20000)]
    [TestCase(2, true, 160, 112, Timeout = 20000)]
    public async Task Auto_reload_finishes_the_same_frame_after_a_non_spatial_instruction(
        int blockedMap, bool held, int x, int y)
    {
        // Unlike 0084, walking also checks the viewport bounds: south is outside them.
        const int EastCell = (7 * 64 + 5) * 2 + 1;
        using var fixture = Autos(blockedMap, 1, 8, EastCell);
        using var host = Start(fixture);
        var world = host.Main.Dynamic!.World;
        (int Entry, uint Frame, int Cycles, int Range, int X, int Y, int Facing, int Reloads)? first = null, second = null;
        void Capture()
        {
            var sample = (world.Objects[1].AutoEntry, world.FrameNumber, world.ChaseSpeedChangeCycles,
                world.ChaseRange, (int)world.Leader.X, (int)world.Leader.Y, world.Leader.Direction, host.Main.WorldMapReloads);
            if (first is null) first = sample;
            else if (world.FrameNumber != first.Value.Frame) second ??= sample;
        }
        host.Main.UpdateCompleted += Capture;
        try
        {
            if (held) host.Press(Key.Right);
            await host.WaitFor(() => second.HasValue, "second exploration frame");
        }
        finally
        {
            host.Main.UpdateCompleted -= Capture;
            if (held) host.Release(Key.Right);
        }
        AssertThat(first.HasValue && second.HasValue).IsTrue();
        var start = first!.Value;
        var next = second!.Value;
        AssertThat(start.Entry).IsEqual(9);
        AssertThat(start.Facing).IsEqual(held ? 3 : 0);
        AssertThat((start.Frame, start.Cycles, start.X, start.Y)).IsEqual((1u, 1, x, y));
        AssertThat((next.Frame, next.Cycles, next.Range)).IsEqual((2u, 0, 1));
        AssertThat((start.Reloads, next.Reloads)).IsEqual((1, 1));
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture Autos(int blockedMap, int first, int second, int cell = SouthCell) =>
        TwoMaps(blockedMap, cell)
        .WithEventObjects(
            new PalGlobalEventObject { OwnerId = 1, X = 256, Y = 160, State = 1, AutoEntry = first },
            new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 1, AutoEntry = second })
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeSceneMap","sceneId":65535,"mapNum":2,"next":"L0002","source":{"index":1,"opcode":153,"operands":[65535,2,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"placeUsedItem","eventObjectId":2,"state":3,"to":"L0006","next":"L0004","source":{"index":3,"opcode":132,"operands":[2,3,6]}},
              {"label":"L0004","op":"changeCash","amount":1,"to":"L0000","next":"L0005","source":{"index":4,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":"L0006","source":{"index":5,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0006","op":"changeCash","amount":10,"to":"L0000","next":"L0007","source":{"index":6,"opcode":30,"operands":[10,0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":"L0008","source":{"index":7,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0008","op":"pauseEnemyChasing","cycles":2,"next":"L0009","source":{"index":8,"opcode":98,"operands":[2,0,0]}},
              {"label":"L0009","op":"end","mode":"keep","next":null,"source":{"index":9,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    [TestCase(2, Timeout = 20000)]
    [TestCase(3, Timeout = 20000)]
    public async Task Consecutive_reloads_consume_the_intermediate_map_before_continuing(int intermediate)
    {
        using var fixture = TwoMaps(1).WithScenes(s => s[0] = s[0] with { WScriptOnEnter = 1 })
            .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeSceneMap","sceneId":65535,"mapNum":{{{intermediate}}},"next":"L0002","source":{"index":1,"opcode":153,"operands":[65535,{{{intermediate}}},0]}},
              {"label":"L0002","op":"changeSceneMap","sceneId":65535,"mapNum":1,"next":"L0003","source":{"index":2,"opcode":153,"operands":[65535,1,0]}},
              {"label":"L0003","op":"changeCash","amount":1,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var host = Start(fixture);
        var main = host.Main;
        var world = main.Dynamic!.World;
        var cash = main.WorldCash!;
        var maps = new List<int> { 1 };
        void Observe()
        {
            int map = world.ActiveRules!.MapId;
            if (map != maps[^1]) maps.Add(map);
        }
        world.WorldChanged += Observe;
        try { await host.WaitFor(() => main.Failure is not null || cash.Cash != 0, "first map or continuation"); }
        finally { world.WorldChanged -= Observe; }
        if (intermediate == 3)
        {
            AssertThat(main.Failure).IsEqual("Exploration update failed: Map 3 for scene 1 is not in world manifest");
            AssertThat((main.WorldMapReloads, cash.Cash, world.Scenes[1].MapId)).IsEqual((0, 0u, 3));
            AssertThat(maps.Count).IsEqual(1);
            return;
        }
        host.AssertHealthy();
        AssertThat(string.Join(",", maps)).IsEqual("1,2,1");
        AssertThat((main.WorldMapReloads, cash.Cash, main.ActiveScene!.MapId)).IsEqual((2, 1u, 1));
    }

    [TestCase(Timeout = 25000)]
    public async Task Battle_result_publishes_once_and_ordinary_notifications_leave_its_reload_to_the_host()
    {
        using var fixture = TwoMaps(1).WithEventObject1Trigger(1)
            .WithObjects(objects => objects.Add(new PalCampaignObject
                { ObjectId = 301, View = "enemy", RawWords = [1, 0, 0, 4, 0, 0, 0] }))
            .WithEnemyTeams(teams => teams[0].Enemies = [301])
            .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"useNightPalette","next":"L0003","source":{"index":2,"opcode":84,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"changeSceneMap","sceneId":65535,"mapNum":2,"next":"L0005","source":{"index":4,"opcode":153,"operands":[65535,2,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var host = Start(fixture);
        var main = host.Main;
        var world = main.Dynamic!.World;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu && main.WorldBattleActive,
            "battle ready");
        int publications = 0;
        int? resultMap = null, continuationMap = null;
        void Observe()
        {
            if (main.ActiveWorldTriggerScript?.PendingBattle is not null)
            {
                publications++;
                resultMap = world.PendingMapReload?.NewMapId;
            }
            if (world.NightPalette) continuationMap ??= world.ActiveRules!.MapId;
        }
        world.WorldChanged += Observe;
        try
        {
            host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            AssertThat(main.WorldBattleMode).IsEqual(StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            while (main.WorldBattleActive)
            {
                if (main.WorldBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
                await host.AwaitUpdates(1);
            }
            await host.WaitFor(() => !main.Dynamic!.BlocksSceneUpdates, "return from battle");
        }
        finally { world.WorldChanged -= Observe; }
        host.AssertHealthy();
        AssertThat((publications, resultMap ?? 0, continuationMap ?? 0)).IsEqual((1, 2, 1));
        AssertThat((main.WorldBattlesCompleted, main.WorldMapReloads, main.ActiveScene!.MapId)).IsEqual((1, 1, 2));
    }

    [TestCase(Timeout = 25000)]
    public async Task Title_load_moves_immediate_reload_ownership_to_the_restored_world()
    {
        using var fixture = TwoMaps(1).Build();
        string saves = $"user://map-load-{fixture.Guid}";
        try
        {
            using (var initial = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves)))
            {
                await initial.AwaitUpdates(1);
                await WorldScriptWordSaveTests.Save(initial, fixture);
            }
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true));
            var main = host.Main;
            var old = main.Dynamic!.World;
            await WorldScriptWordSaveTests.LoadFromTitle(host);
            var current = main.Dynamic!.World;
            old.ChangeSceneMap(65535, 2);
            current.SetNightPalette(true);
            AssertThat(old.PendingMapReload).IsNotNull();
            AssertThat((main.WorldMapReloads, main.ActiveScene!.MapId)).IsEqual((0, 1));
            current.ChangeSceneMap(65535, 2);
            AssertThat((main.WorldMapReloads, main.ActiveScene!.MapId)).IsEqual((1, 2));
            AssertThat(current.PendingMapReload).IsNull();
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static SyntheticCampaignBuilder TwoMaps(int blockedMap, int cell = SouthCell) => SyntheticCampaignFixture.Create()
        .WithAdditionalScene(new SyntheticSceneSpec(2, 2, WEventObjectIndex: 2))
        .WithBlockedCell(blockedMap, cell);

    private static WorldBoundaryHost Start(SyntheticCampaignFixture fixture) => new(
        fixture.CreateConfiguration(language: "en", saveDirectory: $"user://map-reload-{fixture.Guid}"));
}
