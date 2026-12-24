using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldNestedAutoWaitTests
{
    [TestCase(2, "dialogue", Timeout = 25000)]
    [TestCase(1, "dialogue", Timeout = 25000)]
    [TestCase(2, "shop", Timeout = 25000)]
    [TestCase(1, "shop", Timeout = 25000)]
    [TestCase(2, "rng", Timeout = 25000)]
    [TestCase(1, "rng", Timeout = 25000)]
    public async Task Two_auto_calls_finish_in_object_order_before_the_parent_opens_its_shop(int frames, string pause)
    {
        using var fixture = Campaign(frames, pause).Build();
        if (pause == "rng") InstallTwoFrameMovie(fixture);
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var world = session.World;
            var npc = world.Objects[0];
            var owner = world.Objects[1];
            var later = world.Objects[2];
            var bag = main.WorldInventory!;
            int? firstWait = null;
            void ObserveWait()
            {
                if (session.Trigger?.PendingSceneWait is not null) firstWait ??= host.UpdateCount;
            }
            main.UpdateCompleted += ObserveWait;
            try
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => session.Trigger?.PendingSceneWait is not null, "searched object's wait");
            }
            finally { main.UpdateCompleted -= ObserveWait; }
            AssertThat(firstWait).IsEqual(host.UpdateCount);
            var parent = session.Trigger!;
            var request = session.PendingTrigger!;
            var wait = parent.PendingSceneWait!;
            uint start = world.FrameNumber;
            AssertThat((parent.Caller, parent.ReturnEntry, wait.Position.SourceAddress)).IsEqual((1, 1, 3));
            await host.WaitFor(() => session.Trigger != parent, "first automatic call");
            var child = session.Trigger!;
            AssertThat((child.Caller, child.ReturnEntry, owner.AutoEntry, later.AutoEntry)).IsEqual((2, 12, 9, 16));
            AssertThat(wait.FramesRemaining).IsEqual(frames);
            AssertThat(world.FrameNumber).IsEqual(start);
            AssertThat(bag.GetAmount(201)).IsEqual(0);
            Func<bool> repeatReceipt;
            if (pause == "dialogue")
            {
                var id = child.PendingDisplay!.Id;
                repeatReceipt = () => child.AcknowledgeDisplay(id);
                await host.WaitFor(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "child dialogue");
                host.Tap(Key.Enter);
            }
            else if (pause == "shop")
            {
                var id = child.PendingShopRequest!.Id;
                repeatReceipt = () => child.AcknowledgeShop(id);
                AssertThat(main.Shop!.Mode).IsEqual(ExplorationShopMode.BuyList);
                AssertThat(main.ShopView).IsNotNull();
                host.Tap(Key.Escape);
            }
            else
            {
                var id = child.PendingTransition!.Id;
                repeatReceipt = () => child.AcknowledgeTransition(id);
                AssertThat(child.PendingTransition.Kind).IsEqual("playRng");
                AssertThat(main.WorldCutscenePlayer!.RngFramesPresented).IsEqual(1);
            }

            await host.WaitFor(() => session.Trigger?.PendingTransition?.Kind == "waitForAnyKey", "later object's call");
            var second = session.Trigger!;
            AssertThat(repeatReceipt()).IsFalse();
            AssertThat((child.ReturnEntry, second.Caller, owner.AutoEntry, later.AutoEntry)).IsEqual((16, 3, 10, 16));
            AssertThat(world.FrameNumber).IsEqual(start);
            AssertThat(wait.FramesRemaining).IsEqual(frames);
            AssertThat(bag.GetAmount(201)).IsEqual(1);
            AssertThat(bag.GetAmount(101)).IsEqual(0);
            if (pause == "rng") AssertThat(main.WorldCutscenePlayer!.RngFramesPresented).IsEqual(2);
            var key = second.PendingTransition!.Id;
            host.Tap(Key.Down);
            await host.AwaitUpdates(1);
            AssertThat(second.PendingTransition!.Id).IsEqual(key);
            host.Tap(Key.Enter);
            await host.WaitFor(() => session.Trigger == parent, "resume the searched object");
            AssertThat(second.AcknowledgeTransition(key)).IsFalse();
            AssertThat(ReferenceEquals(session.PendingTrigger, request)).IsTrue();
            AssertThat(wait.FramesRemaining).IsEqual(frames - 1);
            AssertThat((owner.AutoEntry, later.AutoEntry)).IsEqual((10, 17));
            AssertThat(world.FrameNumber).IsEqual(start + 1);
            AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0, 1);
            await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "parent shop");
            AssertThat((parent.Caller, parent.PendingShopRequest!.Position.SourceAddress)).IsEqual((1, 5));
            AssertThat(world.FrameNumber).IsEqual(start + (uint)frames);
            AssertThat(main.WorldCash!.Cash).IsEqual(frames == 2 ? 1u : 0u);
            AssertThat((npc.TriggerEntry, owner.TriggerEntry, later.TriggerEntry)).IsEqual((1, 0, 0));
            host.Tap(Key.Escape);
            await host.WaitFor(() => !session.BlocksSceneUpdates, "parent writeback and exploration");
            AssertThat((parent.ReturnEntry, npc.TriggerEntry)).IsEqual((7, 7));
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldCash.Cash >= 100 && !session.BlocksSceneUpdates, "next search at entry 7");
            AssertThat(main.WorldCash.Cash).IsEqual(101u);
            AssertThat((owner.AutoEntry, later.AutoEntry)).IsEqual((11, 17));
            AssertThat((bag.GetAmount(101), bag.GetAmount(201), bag.GetAmount(202))).IsEqual((1, 1, 1));
        });
    }

    [TestCase(Timeout = 25000)]
    public async Task Child_scene_change_stops_the_old_object_pass_but_keeps_the_parent_return()
    {
        using var fixture = Campaign(1, "scene")
            .WithAdditionalScene(new SyntheticSceneSpec(2, 2, WScriptOnEnter: 7, WEventObjectIndex: 3, NextEventObjectIndex: 3))
            .Build();
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var world = session.World;
            var npc = world.Objects[0];
            var owner = world.Objects[1];
            var later = world.Objects[2];
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "child shop before scene change");
            var child = session.Trigger!;
            var id = child.PendingShopRequest!.Id;
            AssertThat(child.Caller).IsEqual(2);
            host.Tap(Key.Escape);
            await host.WaitFor(() => session.Trigger != child && main.Shop?.Mode == ExplorationShopMode.BuyList, "parent shop");
            AssertThat(session.Trigger!.Caller).IsEqual(1);
            AssertThat(world.EffectiveSceneId).IsEqual(2);
            AssertThat((owner.AutoEntry, later.AutoEntry)).IsEqual((10, 16));
            host.Tap(Key.Escape);
            await host.WaitFor(() => main.ActiveScene?.SceneId == 2 && !world.EnteringScene && !session.BlocksSceneUpdates,
                "destination entry");
            AssertThat(child.AcknowledgeShop(id)).IsFalse();
            AssertThat((npc.TriggerEntry, owner.AutoEntry, later.AutoEntry)).IsEqual((7, 10, 16));
            AssertThat(main.WorldCash!.Cash).IsEqual(100u);
            var bag = main.WorldInventory!;
            AssertThat((bag.GetAmount(101), bag.GetAmount(201), bag.GetAmount(202))).IsEqual((1, 1, 0));
        });
    }

    [TestCase(Timeout = 25000)]
    public async Task Defeat_in_the_child_restores_the_slot_without_returning_to_the_old_wait()
    {
        using var fixture = Campaign(2, "battle")
            .WithRoles(roles =>
            {
                roles[0].Hp = 1;
                roles[0].MaxHp = 10;
                roles[0].AttackStrength = roles[0].Dexterity = 1;
                roles[0].Defense = 0;
            })
            .WithEnemies(enemies =>
            {
                enemies[0].Health = 999;
                enemies[0].AttackStrength = enemies[0].Dexterity = 200;
            }).Build();
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var original = main.Dynamic!;
            foreach (var key in new[] { Key.Escape, Key.Up, Key.Enter, Key.Enter, Key.Enter, Key.Escape, Key.Escape, Key.Escape })
            {
                host.Tap(key);
                await host.AwaitUpdates(1);
            }
            AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            host.Tap(Key.Enter);
            await host.WaitFor(() => original.Trigger?.PendingSceneWait is not null, "parent wait");
            var wait = original.Trigger!.PendingSceneWait!;
            await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "child shop before battle");
            var child = original.Trigger!;
            var id = child.PendingShopRequest!.Id;
            host.Tap(Key.Escape);
            await host.WaitFor(() => main.WorldBattle is not null, "child battle");
            ulong deadline = Time.GetTicksMsec() + 15000u;
            while (main.WorldLostReloadCompletions == 0)
            {
                host.AssertHealthy();
                AssertThat(main.WorldLoadFailureTerminal).IsFalse();
                AssertThat(Time.GetTicksMsec() < deadline).IsTrue();
                if (main.WorldBattleMode == Pal.Game.Battle.StoryBattlePresentation.AttackMenu)
                    main.WorldBattle!.SelectDefend(0);
                await host.AwaitUpdates(1);
            }
            AssertThat(main.Dynamic != original).IsTrue();
            AssertThat(child.AcknowledgeShop(id)).IsFalse();
            var restored = main.Dynamic!;
            uint start = restored.World.FrameNumber;
            await host.WaitFor(() => restored.World.FrameNumber > start && !restored.BlocksSceneUpdates, "restored exploration");
            AssertThat((main.WorldLostReloadDiagnostics, main.WorldLostReloadCompletions)).IsEqual((1, 1));
            AssertThat(wait.FramesRemaining).IsEqual(2);
            AssertThat(original.World.Objects[1].AutoEntry).IsEqual(9);
            AssertThat(restored.World.Objects.Select(obj => obj.AutoEntry).ToArray()).ContainsExactly(0, 0, 0);
            AssertThat(restored.World.Objects[0].TriggerEntry).IsEqual(1);
            var bag = main.WorldInventory!;
            AssertThat((bag.GetAmount(101), bag.GetAmount(201), bag.GetAmount(202))).IsEqual((0, 0, 0));
            host.Tap(Key.Escape);
            await host.WaitFor(() => main.Menu?.Mode == ExplorationMenuMode.MainMenu, "restored menu");
        });
    }

    private static SyntheticCampaignBuilder Campaign(int frames, string pause)
    {
        var commands = new JsonArray();
        void Add(int opcode, string body, bool last = false)
        {
            var index = commands.Count;
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = last ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""");
            commands.Add(node);
        }
        const string keep = """{"op":"end","mode":"keep"}""";
        const string advance = """{"op":"end","mode":"advance"}""";
        const string shop = """{"op":"showBuyMenu","storeId":1}""";
        Add(0, keep);
        // 1: search arms two dormant auto entries. 7: next search does not repeat the grants.
        Add(0x0024, """{"op":"setAutoEntry","eventObjectId":2,"entry":9}""");
        Add(0x0024, """{"op":"setAutoEntry","eventObjectId":3,"entry":16}""");
        Add(0x0009, $$"""{"op":"waitUpdate","frames":{{frames}},"runTriggers":0,"updateGestures":0}""");
        Add(0x001F, """{"op":"addItem","itemId":101,"count":1}""");
        Add(0x0026, shop);
        Add(1, advance);
        Add(0x001E, """{"op":"changeCash","amount":100,"to":"L0000"}""");
        Add(0, keep);
        // 9: only a returned call can replace the child's 0024 with 10 and pay one coin.
        Add(0x0004, """{"op":"call","to":"L0012","eventObjectId":0}""");
        Add(0x001E, """{"op":"changeCash","amount":1,"to":"L0000"}""");
        Add(0, keep);
        switch (pause)
        {
            case "dialogue": Add(0xFFFF, """{"op":"showDialog","messageId":1,"descriptionLineWord":0}"""); break;
            case "shop" or "scene" or "battle": Add(0x0026, shop); break;
            case "rng": Add(0x0037, """{"op":"playRng","startFrame":0,"endFrame":1,"speed":16}"""); break;
            default: throw new ArgumentOutOfRangeException(nameof(pause));
        }
        if (pause == "scene") Add(0x0059, """{"op":"changeScene","sceneId":2}""");
        else if (pause == "battle") Add(0x0007, """{"op":"startBattle","enemyTeamId":1,"lossTarget":"L0022","isBoss":true,"fleeTarget":null}""");
        else Add(0x0024, """{"op":"setAutoEntry","eventObjectId":2,"entry":11}""");
        Add(0x001F, """{"op":"addItem","itemId":201,"count":1}""");
        Add(1, advance);
        // 16: later object interrupts the very same wait frame, not the next one.
        Add(0x0004, """{"op":"call","to":"L0018","eventObjectId":0}""");
        Add(0, keep);
        Add(0x004D, """{"op":"waitForAnyKey"}""");
        Add(0x001F, """{"op":"addItem","itemId":202,"count":1}""");
        Add(0x0075, """{"op":"setParty","roleId0":1,"roleId1":1,"roleId2":2}""");
        Add(1, advance);
        if (pause == "battle") Add(0x004E, """{"op":"requestReload"}""");
        Add(0, keep, last: true);
        return SyntheticCampaignFixture.Create().WithCommandsJson(commands.ToJsonString())
            .WithScenes(scenes => scenes[0] = scenes[0] with { NextEventObjectIndex = 3 })
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 1 },
                new PalGlobalEventObject { OwnerId = 3, X = 240, Y = 168, State = 1 });
    }

    internal static void InstallTwoFrameMovie(SyntheticCampaignFixture fixture)
    {
        var manifest = ResourceLoader.Load<PalCutsceneManifest>(fixture.CutsceneManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        string uri = manifest.RngMovieUris[0];
        var movie = ResourceLoader.Load<PalRngMovie>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        movie.FrameCount = manifest.RngFrameCounts[0] = 2;
        movie.FrameOffsets = [0, 4, 8];
        movie.FrameBytecodeBlob = [0x06, 1, 2, 0, 0x06, 3, 4, 0];
        AssertThat(ResourceSaver.Save(movie, uri)).IsEqual(Error.Ok);
        AssertThat(ResourceSaver.Save(manifest, fixture.CutsceneManifestUri)).IsEqual(Error.Ok);
    }

    internal static async Task Run(SyntheticCampaignFixture fixture, Func<WorldBoundaryHost, Task> check)
    {
        string saves = $"user://nested-auto-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves));
            await host.AwaitUpdates(1);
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
