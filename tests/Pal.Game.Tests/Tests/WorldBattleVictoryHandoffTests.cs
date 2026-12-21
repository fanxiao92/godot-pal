using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;
using static Pal.Game.Tests.WorldScriptWordSaveTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleVictoryHandoffTests
{
    [TestCase(false, Timeout = 25000)]
    [TestCase(true, Timeout = 25000)]
    public async Task Victory_returns_after_movie_then_alchemy_and_cold_load_do_not_repeat_rewards(bool writeLoss)
    {
        using var fixture = Campaign(writeLoss);
        WorldNestedAutoWaitTests.InstallTwoFrameMovie(fixture);
        // The synthetic world baseline is authored separately from the campaign's named roles.
        var manifest = ResourceLoader.Load<PalWorldManifest>(fixture.WorldManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        foreach (var role in manifest.NewGameBaseline.Roles) role.NameWord = 36 + role.RoleId;
        manifest.PartyRoleNameWords = [36, 37, 38, 39, 40, 41];
        AssertThat(ResourceSaver.Save(manifest, fixture.WorldManifestUri)).IsEqual(Error.Ok);
        string saves = $"user://victory-handoff-{fixture.Guid}";
        try
        {
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, battleSeed: 1)))
            {
                await host.AwaitUpdates(1);
                await FightAndRefine(host, writeLoss);
                var save = await Save(host, fixture);
                AssertThat(save.SavedTimes).IsEqual(1);
                AssertThat(save.Cash).IsEqual(33u);
                AssertThat(save.World.CollectValue).IsEqual(0);
                AssertThat(save.Inventory.Select(s => (s.ItemId, s.Amount)).ToArray()).ContainsExactly((101, 1), (201, 1));
                var role = save.Roles[0];
                AssertThat((role.Hp, role.Mp, role.PrimaryExperience.Value)).IsEqual((79, 32, 17));
                host.AssertHealthy();
            }

            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true, battleSeed: 1));
            await LoadFromTitle(cold);
            CheckProgress(cold, 33u);
            await CheckEmptyAlchemy(cold);
            CheckProgress(cold, 34u);
            AssertThat(cold.Main.WorldBattlesCompleted).IsEqual(0);
            int x = cold.Main.Exploration!.Leader.X;
            cold.Press(Key.Right);
            await cold.WaitFor(() => cold.Main.Exploration.Leader.X > x, "walk after reloading the victory");
            cold.Release(Key.Right);
            cold.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static async Task CheckEmptyAlchemy(WorldBoundaryHost cold)
    {
        var main = cold.Main;
        var session = main.Dynamic!;
        var lastPlan = main.WorldRenderPlan;
        var samples = new List<(Guid? Id, int? Address, bool Redrawn, uint Cash)>();
        void Observe()
        {
            var request = session.Trigger?.PendingTransition;
            samples.Add((request?.Id, request?.Position.SourceAddress,
                !ReferenceEquals(lastPlan, main.WorldRenderPlan), main.WorldCash!.Cash));
            lastPlan = main.WorldRenderPlan;
        }
        main.UpdateCompleted += Observe;
        try
        {
            cold.Tap(Key.Enter);
            // A headless search starts the trigger AFTER CompleteWorldTransition. Only the
            // subsequent redraw of the same parked 004D has cleared the search key.
            await cold.WaitFor(() => session.Trigger?.PendingTransition is { } pending
                && samples.Zip(samples.Skip(1)).Any(pair => pair.First.Id == pending.Id && pair.Second.Id == pending.Id
                    && pair.Second.Address == 8 && pair.Second.Redrawn), "empty alchemy wait owns its redraw");
            var trigger = session.Trigger!;
            var wait = trigger.PendingTransition!;
            AssertThat(wait.Kind).IsEqual("waitForAnyKey");
            AssertThat(samples.All(s => s.Cash == 33u)).IsTrue();
            // PAL_LoadGame_Common clears the whole row, including the level-four poison kept on victory.
            AssertThat(trigger.PartyPoisons!.Slots(0).All(p => p == new PoisonSlot(0, 0))).IsTrue();
            cold.Tap(Key.Space);
            await cold.WaitFor(() => session.Phase == DynamicEventPhase.Exploring, "continue after empty alchemy");
            AssertThat(trigger.PendingTransition is null && trigger.Phase == TriggerScriptPhase.Completed).IsTrue();
            AssertThat(samples.Any(s => s.Id is null && s.Cash == 34u)).IsTrue();
        }
        finally { main.UpdateCompleted -= Observe; }
    }

    [TestCase("showBuyMenu", 0x26, Timeout = 20000)]
    [TestCase("showSellMenu", 0x27, Timeout = 20000)]
    [TestCase("requestReload", 0x4E, Timeout = 20000)]
    [TestCase("quitGame", 0xA0, Timeout = 20000)]
    [TestCase("waitForAnyKey", 0x4D, Timeout = 20000)]
    public async Task Private_preflight_and_movie_load_fail_at_distinct_boundaries_without_publishing(string op, int opcode)
    {
        bool badMovie = op == "waitForAnyKey";
        using var fixture = Campaign(writeLoss: false, op, opcode);
        if (badMovie)
        {
            var manifest = ResourceLoader.Load<PalCutsceneManifest>(fixture.CutsceneManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            manifest.RngFrameCounts[0] = 2; // registered movie has only one frame
            AssertThat(ResourceSaver.Save(manifest, fixture.CutsceneManifestUri)).IsEqual(Error.Ok);
        }
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://victory-rejection-{fixture.Guid}", battleSeed: 1));
        await host.AwaitUpdates(1);
        var main = host.Main;
        var world = main.Dynamic!.World;
        var cash = main.WorldCash!;
        var inventory = main.WorldInventory!;
        var roles = main.RoleLiveState!;
        var trigger = await AttackToSettlement(host);
        var request = trigger.PendingBattle!;
        var battle = request.Session;
        AssertThat(battle.PendingPause!.Kind).IsEqual("battleEnd");
        AssertThat(battle.State.Cash!.Value).IsEqual(23u);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Failure is not null || !main.WorldBattleActive || battle.PendingPause?.Kind == "waitForAnyKey",
            "rejection before private battle publication");
        string category = opcode is 0x26 or 0x27 ? "interactive" : "terminal";
        AssertThat(main.Failure ?? "").Contains(badMovie ? "FrameCount mismatch" : $"unsupported {category} input '{op}' (0x{opcode:X4})");
        AssertThat(battle.PendingPause!.Kind).IsEqual(badMovie ? "playRng" : "battleEnd");
        AssertThat(battle.State.Inventory!.Any(s => s.ItemId == 101)).IsEqual(badMovie);
        AssertThat(battle.Result is null).IsTrue();
        AssertThat(trigger.PendingShopRequest is null && trigger.PendingLostReload is null && trigger.PendingEnding is null).IsTrue();
        AssertThat(trigger.AcknowledgeBattle(request.Id, null)).IsFalse();
        AssertThat(main.WorldBattlesCompleted).IsEqual(0);
        AssertThat((cash.Cash, inventory.GetAmount(101), roles.Roles[0].PrimaryExperience.Value)).IsEqual((0u, 0, 0));
        AssertThat((world.CollectValue, world.Objects[0].TriggerEntry)).IsEqual((0, 1));
    }

    private static async Task<TriggerScriptSession> AttackToSettlement(WorldBoundaryHost host)
    {
        var main = host.Main;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleActive && main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "story battle");
        var trigger = main.Dynamic!.Trigger!;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "attack target");
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement, "KO settlement");
        return trigger;
    }

    private static async Task FightAndRefine(WorldBoundaryHost host, bool writeLoss)
    {
        var main = host.Main;
        var samples = new List<(string? Pause, int Frames, uint Cash, string? Box, string? Text)>();
        void Observe() => samples.Add((main.WorldBattle?.PendingPause?.Kind,
            main.ActiveBattleCutscenePlayer?.RngFramesPresented ?? 0, main.WorldCash!.Cash,
            main.Display?.DisplayBox, main.Display?.Current?.VisibleText));
        main.UpdateCompleted += Observe;
        try
        {
            var trigger = await AttackToSettlement(host);
            var request = trigger.PendingBattle!;
            var battle = request.Session;
            AssertThat(request.Setup.State.Poisons[0].Slots.Take(2).Select(p => p.PoisonId).ToArray()).ContainsExactly(161, 162);
            AssertThat(battle.State.Script.CollectValue).IsEqual(1);
            AssertThat(battle.State.Cash!.Value).IsEqual(23u);
            AssertThat(battle.State.Roles[0].PrimaryExperience.Value).IsEqual(17);
            host.Tap(Key.Enter);
            await host.WaitFor(() => battle.PendingPause?.Kind == "waitForAnyKey", "battle movie returned to end script");
            AssertThat(samples.Any(s => s.Pause == "playRng" && s.Frames == 1)).IsTrue();
            AssertThat(main.ActiveBattleCutscenePlayer!.RngFramesPresented).IsEqual(2);
            AssertThat(samples.All(s => s.Cash == 0)).IsTrue();
            AssertThat(main.WorldInventory!.GetAmount(101)).IsEqual(0);
            AssertThat(battle.Result is null).IsTrue();
            host.Tap(Key.Space);
            await host.WaitFor(() => !main.WorldBattleActive && main.Dynamic!.Phase == DynamicEventPhase.Exploring, "victory continuation");
            var result = battle.Result!;
            AssertThat(result.Outcome).IsEqual(ClassicBattlePhase.Won);
            AssertThat(result.BranchAddress).IsEqual(4);
            AssertThat(result.ScriptResultWord ?? -1).IsEqual(writeLoss ? 1 : -1);
            AssertThat(result.State.Script.AutoBattle).IsTrue();
            AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsFalse();
            AssertThat(trigger.PartyPoisons!.Slots(0).Take(2).Select(p => p.PoisonId).ToArray()).ContainsExactly(0, 162);
            AssertThat(main.Dynamic!.World.AutoBattle).IsFalse();
            AssertThat(main.Dynamic.World.CollectValue).IsEqual(1);
            AssertThat(main.WorldCash!.Cash).IsEqual(33u);
            AssertThat(main.WorldInventory.GetAmount(101)).IsEqual(1);
            AssertThat(main.WorldInventory.GetAmount(201)).IsEqual(0);
            AssertThat(main.Dynamic.World.Objects[0].TriggerEntry).IsEqual(6);
            host.Tap(Key.Enter);
            await host.WaitFor(() => samples.Any(s => s.Box == "centerWindow") || main.WorldInventory.GetAmount(201) > 0 && main.Dynamic.Trigger is null,
                "alchemy prompt or completed refinement");
            AssertThat(samples.Any(s => s.Box == "centerWindow" && s.Text == "Obtained Berry")).IsTrue();
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.Dynamic.Phase == DynamicEventPhase.Exploring, "exploration after alchemy");
            CheckProgress(host, 33u);
            AssertThat(main.WorldBattlesCompleted).IsEqual(1);
            AssertThat((main.StoryCashGranted, main.StoryExperienceGranted)).IsEqual((23, 17));
        }
        finally { main.UpdateCompleted -= Observe; }
    }

    private static void CheckProgress(WorldBoundaryHost host, uint cash)
    {
        var main = host.Main;
        var role = main.RoleLiveState!.Roles[0];
        AssertThat(role.NameWord).IsEqual(36);
        AssertThat((role.Hp, role.Mp, role.PrimaryExperience.Value)).IsEqual((79, 32, 17));
        AssertThat(main.WorldCash!.Cash).IsEqual(cash);
        AssertThat(main.WorldInventory!.Slots.Where(s => s.ItemId != 0).ToArray())
            .ContainsExactly(new InventorySlot(101, 1, 0), new InventorySlot(201, 1, 0));
        AssertThat(main.Dynamic!.World.Objects[0].TriggerEntry).IsEqual(6);
        AssertThat(main.Dynamic.World.CollectValue).IsEqual(0);
        AssertThat(main.Dynamic.World.AutoBattle).IsFalse();
    }

    private static SyntheticCampaignFixture Campaign(bool writeLoss, string op = "waitForAnyKey", int opcode = 0x4D) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(1)
        .WithRoles(roles =>
        {
            foreach (var role in roles) role.NameWord = 36 + role.RoleId;
            roles[0].Hp = 59;
            roles[0].Mp = 15;
        })
        .WithWords("en", words =>
        {
            for (int i = 0; i < 6; i++) words[36 + i] = ((char)('A' + i)).ToString();
        })
        .WithEnemies(enemies =>
        {
            enemies[0].Health = 1;
            enemies[0].Exp = 17;
            enemies[0].Cash = 23;
            enemies[0].CollectValue = 1;
        })
        .WithEnemyTeams(teams => teams[0].Enemies = [301])
        .WithObjects(objects =>
        {
            for (int i = 0; i < 6; i++) objects.Add(new() { ObjectId = 36 + i, View = "player", RawWords = new int[7] });
            objects.Add(new() { ObjectId = 161, View = "poison", RawWords = [3, 0, 0, 0, 0, 0, 0] });
            objects.Add(new() { ObjectId = 162, View = "poison", RawWords = [4, 0, 0, 0, 0, 0, 0] });
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, 15, 17, 0, 0, 0] });
        })
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"applyPoisonToPlayer","scope":1,"objectId":161,"next":"L0002","source":{"index":1,"opcode":41,"operands":[1,161,0]}},
              {"label":"L0002","op":"applyPoisonToPlayer","scope":1,"objectId":162,"next":"L0003","source":{"index":2,"opcode":41,"operands":[1,162,0]}},
              {"label":"L0003","op":"startBattle","enemyTeamId":1,"lossTarget":"L000B","isBoss":false,"fleeTarget":"L000D","next":"L0004","source":{"index":3,"opcode":7,"operands":[1,11,13]}},
              {"label":"L0004","op":"changeCash","amount":10,"to":"L0005","next":"L0005","source":{"index":4,"opcode":30,"operands":[10,5,0]}},
              {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0006","op":"transformCollectedEnemies","to":"L0008","next":"L0007","source":{"index":6,"opcode":52,"operands":[8,0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":"L0008","source":{"index":7,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0008","op":"waitForAnyKey","next":"L0009","source":{"index":8,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0009","op":"changeCash","amount":1,"to":"L000A","next":"L000A","source":{"index":9,"opcode":30,"operands":[1,10,0]}},
              {"label":"L000A","op":"end","mode":"keep","next":"L000B","source":{"index":10,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000B","op":"changeCash","amount":100,"to":"L000C","next":"L000C","source":{"index":11,"opcode":30,"operands":[100,12,0]}},
              {"label":"L000C","op":"end","mode":"keep","next":"L000D","source":{"index":12,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000D","op":"changeCash","amount":200,"to":"L000E","next":"L000E","source":{"index":13,"opcode":30,"operands":[200,14,0]}},
              {"label":"L000E","op":"end","mode":"keep","next":"L000F","source":{"index":14,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000F","op":"collectEnemyForItems","to":"L0010","next":"L0010","source":{"index":15,"opcode":51,"operands":[16,0,0]}},
              {"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":16,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0011","op":"addItem","itemId":101,"count":1,"next":"L0012","source":{"index":17,"opcode":31,"operands":[101,1,0]}},
              {"label":"L0012","op":"playRng","startFrame":0,"endFrame":1,"speed":1,"next":"L0013","source":{"index":18,"opcode":55,"operands":[0,1,1]}},
              {"label":"L0013","op":"{{{op}}}",{{{(op == "showBuyMenu" ? "\"storeId\":0," : "")}}}"next":"L0014","source":{"index":19,"opcode":{{{opcode}}},"operands":[0,0,0]}},
              {"label":"L0014","op":"enableAutoBattle","next":"L0015","source":{"index":20,"opcode":138,"operands":[0,0,0]}},
              {{{(writeLoss ? Loss : Keep)}}},
              {"label":"L0016","op":"end","mode":"keep","next":null,"source":{"index":22,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    private const string Loss = """{"label":"L0015","op":"setBattleResult","result":1,"next":"L0016","source":{"index":21,"opcode":137,"operands":[1,0,0]}}""";
    private const string Keep = """{"label":"L0015","op":"end","mode":"keep","next":"L0016","source":{"index":21,"opcode":0,"operands":[0,0,0]}}""";
}
