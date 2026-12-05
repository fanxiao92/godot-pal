using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A8 (#336) formal --world-manifest + --campaign-data Game integration tests verifying
/// first-class player Magic, Item, and Auto-Battle commands, target selection, resource consumption,
/// effect execution, and battle settlement return.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class WorldBattleCommandsTests
{
#if DEBUG
    [TestCase(Timeout = 20000)]
    public void Battle_export_configuration_rejects_unsafe_path_components_before_any_file_output()
    {
        foreach (string invalid in new[] { ".artifacts/C:/outside", ".artifacts/C:relative", ".artifacts/file:stream",
            ".artifacts/CON", ".artifacts/con.txt", ".artifacts/NUL", ".artifacts/COM1", ".artifacts/LPT9.log",
            ".artifacts/end.", ".artifacts/end ", ".artifacts/a?b", ".artifacts/a*b", ".artifacts/a\"b",
            ".artifacts/a<b", ".artifacts/a>b", ".artifacts/a|b", ".artifacts/a\u0001b", ".artifacts/../outside",
            ".artifacts//outside", "C:/.artifacts/outside", "/.artifacts/outside", "\\server\\.artifacts\\outside" })
        {
            bool rejected = false;
            try
            {
                GameSceneConfiguration.FromArguments("--world-manifest", "res://Tests/WorldManifest.tres",
                    "--campaign-data", "res://Tests/CampaignData.tres", "--battle-export-directory", invalid);
            }
            catch (InvalidDataException) { rejected = true; }
            AssertThat(rejected).OverrideFailureMessage(
                "Battle export must reject unsafe path before file output: " + invalid).IsTrue();
        }
        var valid = GameSceneConfiguration.FromArguments("--world-manifest", "res://Tests/WorldManifest.tres",
            "--campaign-data", "res://Tests/CampaignData.tres", "--battle-export-directory", ".artifacts/422-424/safe_export.1");
        AssertThat(valid.BattleExportDirectory).IsEqual(".artifacts/422-424/safe_export.1");
    }

    [TestCase(Timeout = 60000)]
    public async Task Native_battle_exports_complete_setup_before_play_and_reopens_through_the_same_offline_entry()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":101,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticBattleCommandsFixture(1, commands);
        string artifacts = ".artifacts/422-424/game-export/" + Guid.NewGuid().ToString("N");
        string saves = "user://battle-setup-export-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.FromArguments("--world-manifest", fixture.ManifestUri,
            "--campaign-data", fixture.CampaignDataUri, "--battle-seed", "1", "--save-directory", saves,
            "--battle-export-directory", artifacts);
        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        bool sampled = false;
        BattleSetupExportReceipt? receipt = null;
        BattleSetup? captured = null;
        void SampleOpening()
        {
            if (sampled || !host.Main.WorldBattleActive) return;
            sampled = true;
            receipt = host.Main.LastBattleSetupExport;
            captured = host.Main.LastBattleSetup;
        }
        int previousMaxFps = Engine.MaxFps;
        host.Main.UpdateCompleted += SampleOpening;
        try
        {
            // Bound this fixture's render scheduling without changing the business clock.
            Engine.MaxFps = 60;
            AssertThat(Engine.MaxFps).IsEqual(60);
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => sampled);
            AssertThat(receipt is not null && captured is not null).OverrideFailureMessage(
                "The first battle update must expose its complete setup and separate fixed-data export.").IsTrue();
            string repository = FindRepositoryForExportTest();
            string setupJson = File.ReadAllText(Path.Combine(repository, receipt!.SetupPath));
            string fixedJson = File.ReadAllText(Path.Combine(repository, receipt.FixedDataPath));
            var parsed = BattleSetupJson.Deserialize(setupJson);
            AssertThat(BattleSetupJson.Serialize(parsed)).IsEqual(BattleSetupJson.Serialize(captured!));
            AssertThat(parsed.RandomState).IsEqual(1015568748u);
            AssertThat(parsed.State.Roles.Count).IsEqual(6);
            AssertThat(parsed.State.Equipment.Registers.Count).IsEqual(42);
            AssertThat(parsed.State.Poisons[0].Slots.Count).IsEqual(16);
            AssertThat(parsed.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(2);
            AssertThat(parsed.Configuration.EnemyTeamId).IsEqual(1);
            AssertThat(parsed.Configuration.IsBoss).IsTrue();
            AssertThat(parsed.Configuration.NextAddress).IsEqual(3);
            AssertThat(setupJson.Contains("initialRoles", StringComparison.Ordinal)).IsFalse();
            AssertThat(Path.IsPathRooted(receipt.SetupPath)).IsFalse();
            AssertThat(receipt.SetupPath.StartsWith(artifacts + "/", StringComparison.Ordinal)).IsTrue();
            var offline = BattleSession.FromJson(setupJson, fixedJson);
            AssertThat(offline.Current.Players[0].Hp).IsEqual(host.Main.WorldBattle!.Current.Combat.Players[0].Hp);
            AssertThat(offline.Current.Players[0].Mp).IsEqual(50);
            AssertThat(offline.Current.Enemies[0].Hp).IsEqual(250);
            offline.SelectAutoBattle();
            for (int action = 0; action < 100 && offline.Result is null; action++)
            {
                if (offline.PendingPause is { } pause) offline.Acknowledge(pause.Sequence);
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result is not null).IsTrue();
            AssertThat(offline.Result!.Outcome).IsEqual(ClassicBattlePhase.Won);
            int automaticUpdates = host.Updates;
            host.Tap(Key.A);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement);
            host.Tap(Key.Enter);
            await host.Wait(() => !host.Main.WorldBattleActive);
            AssertThat(host.Updates - automaticUpdates).IsLessEqual(240);
            AssertThat(host.Main.LastWorldBattleOutcome).IsEqual(offline.Result.Outcome);
            AssertThat(offline.Result.State.Script.AutoBattle).IsEqual(host.Main.Dynamic!.World.AutoBattle);
            foreach (var role in offline.Result.State.Roles)
            {
                AssertThat(host.Main.RoleLiveState!.Roles[role.RoleId].Hp).IsEqual(role.Hp);
                AssertThat(host.Main.RoleLiveState.Roles[role.RoleId].Mp).IsEqual(role.Mp);
            }
            AssertThat(BattleSetupJson.Serialize(captured!)).IsEqual(setupJson);
            AssertThat(File.ReadAllText(Path.Combine(repository, receipt.SetupPath))).IsEqual(setupJson);
        }
        finally
        {
            Engine.MaxFps = previousMaxFps;
            host.Main.UpdateCompleted -= SampleOpening;
            CleanupNamespace(saves);
            AssertThat(Engine.MaxFps).IsEqual(previousMaxFps);
        }
    }

    private static string FindRepositoryForExportTest()
    {
        for (var directory = new DirectoryInfo(ProjectSettings.GlobalizePath("res://")); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "pal.ps1"))) return directory.FullName;
        throw new InvalidOperationException("The test repository root was not found.");
    }
#endif

    [TestCase(Timeout = 60000)]
    public async Task World_battle_magic_item_and_auto_battle_commands_consume_resources_execute_and_settle()
    {
        // L0001: addItem item=101 count=2 (0x001F) -> gives player 2 healing herbs
        // L0002: startBattle team=1, boss=false, loss=null, flee=null (0x0007)
        // L0003: setState obj=2, state=5 (post-win marker)
        // L0004: end keep
        // L0005: changeHp scope=0 amount=30 (item 101 healing script!)
        // L0006: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":101,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"setState","eventObjectId":2,"state":5,"next":"L0004","source":{"index":3,"opcode":73,"operands":[2,5,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new SyntheticBattleCommandsFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a8-battle-cmds-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri,
            "--campaign-data", fixture.CampaignDataUri,
            "--story-language", "zh-Hans",
            "--save-directory", saveRoot,
            "--battle-seed", "1");

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            // Trigger battle (gives 2x item 101 then enters battle against 250-HP enemy)
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            int mpBeforeMagic = host.Main.WorldBattle!.Current.Combat.Players[0].Mp;
            int enemyHpBeforeMagic = host.Main.WorldBattle.Current.Combat.Enemies[0].Hp;
            AssertThat(mpBeforeMagic).IsEqual(50);
            AssertThat(enemyHpBeforeMagic).IsEqual(250);

            // 1. Player Magic command: M -> MagicMenu -> Enter (select spell 201, cost 15 MP, baseDamage 60) -> TargetMenu -> Enter
            host.Tap(Key.M);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            AssertThat(host.Main.WorldBattleMagicChoices.Count).IsEqual(1);
            AssertThat(host.Main.WorldBattleMagicChoices[0]).IsEqual(201);

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle.Current.Combat.Round >= 1, maxFrames: 600);

            AssertThat(host.Main.WorldBattle.Current.Combat.Players[0].Mp).IsEqual(35);
            AssertThat(host.Main.WorldBattle.Current.Combat.Enemies[0].Hp).IsLess(enemyHpBeforeMagic);

            // 2. Player Item command: I -> ItemMenu -> Enter (select herb 101) -> AllyTargetMenu -> Enter
            int hpBeforeItem = host.Main.WorldBattle.Current.Combat.Players[0].Hp;
            int itemCountBefore = host.Main.Dynamic!.Trigger!.InventoryLiveState!.GetAmount(101);
            AssertThat(itemCountBefore).IsEqual(2);

            host.Tap(Key.I);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            AssertThat(host.Main.WorldBattleItemChoices.Contains(101)).IsTrue();

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle.Current.Combat.Round >= 2, maxFrames: 600);

            AssertThat(host.Main.Dynamic.Trigger.InventoryLiveState.GetAmount(101)).IsEqual(1);
            // Healing script (+30) kept HP healthy even after enemy's turn
            AssertThat(host.Main.WorldBattle.Current.Combat.Players[0].Hp).IsGreaterEqual(hpBeforeItem);

            // 3. Player Auto-Battle command: A -> auto-attacks until enemy is defeated -> Settlement -> Won!
            host.Tap(Key.A);
            await host.Wait(() => host.Main.WorldBattleAutoBattle || host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, maxFrames: 600);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, maxFrames: 1200);
            if (host.Main.WorldBattleMode == StoryBattlePresentation.Settlement)
            {
                host.Tap(Key.Enter);
                await host.Wait(() => !host.Main.WorldBattleActive, maxFrames: 600);
            }

            // Post-battle trigger script ran and set obj 2 state = 5
            await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 5);
            AssertThat(host.Main.WorldBattlesCompleted).IsEqual(1);
            AssertThat(host.Main.LastWorldBattleOutcome).IsEqual(ClassicBattlePhase.Won);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_hud_renders_independent_party_status_boxes_and_quadrant_menu_without_overlap_in_2v3_formation()
    {
        // Reproduces L4-F02 Team 19 (2 party members vs 3 enemies) through live WorldBattle wiring.
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"addItem","itemId":101,"count":2,"next":"L0003","source":{"index":2,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0003","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0004","source":{"index":3,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new SyntheticBattleCommandsFixture(
            obj1Trigger: 1,
            commandsJson: commandsJson,
            partyRoleIds: [0, 1],
            enemyTeamIds: [1, 1, 1]);
        string saveRoot = "user://m12-8b-battle-hud-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri,
            "--campaign-data", fixture.CampaignDataUri,
            "--story-language", "zh-Hans",
            "--save-directory", saveRoot,
            "--battle-seed", "1");

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            // AttackMenu: 4-quadrant menu (Attack highlighted) + 2 independent party status boxes, zero overlap
            var attackHud = host.Main.WorldBattleView!.HudLayout;
            AssertThat(attackHud is not null).IsTrue();
            AssertThat(attackHud!.CommandMenuVisible).IsTrue();
            AssertThat(attackHud.Quadrants.Count).IsEqual(4);
            AssertThat(attackHud.Quadrants.Single(q => q.Command == BattleHudCommand.Attack).IsHighlighted).IsTrue();
            AssertThat(attackHud.StatusBoxes.Count).IsEqual(2);
            AssertThat(attackHud.StatusBoxes[0].PortraitInitial).IsEqual("李");
            AssertThat(attackHud.StatusBoxes[1].PortraitInitial).IsEqual("赵");
            AssertThat(attackHud.StatusBoxes[0].HpText).IsEqual("100/150");
            AssertThat(attackHud.StatusBoxes[0].MpText).IsEqual("50/50");
            AssertThat(attackHud.StatusBoxes[0].IsSelecting).IsTrue();
            AssertThat(attackHud.StatusBoxes[1].IsSelecting).IsFalse();
            AssertThat(attackHud.CommandMenuBounds.Intersects(attackHud.StatusBoxes[0].BoxBounds)).IsFalse();
            AssertThat(attackHud.CommandMenuBounds.Intersects(attackHud.StatusBoxes[1].BoxBounds)).IsFalse();
            AssertThat(attackHud.StatusBoxes[0].BoxBounds.Intersects(attackHud.StatusBoxes[1].BoxBounds)).IsFalse();

            // MagicMenu: Magic quadrant highlighted + SubmenuBanner disjoint from command menu and status boxes
            host.Tap(Key.M);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            var magicHud = host.Main.WorldBattleView!.HudLayout!;
            AssertThat(magicHud.Quadrants.Single(q => q.Command == BattleHudCommand.Magic).IsHighlighted).IsTrue();
            AssertThat(magicHud.SubmenuBanner is not null).IsTrue();
            AssertThat(magicHud.SubmenuBanner!.Bounds.Intersects(magicHud.CommandMenuBounds)).IsFalse();
            AssertThat(magicHud.SubmenuBanner.Bounds.Intersects(magicHud.StatusBoxes[0].BoxBounds)).IsFalse();
            AssertThat(magicHud.SubmenuBanner.Bounds.Intersects(magicHud.StatusBoxes[1].BoxBounds)).IsFalse();

            // TargetMenu from Magic: Magic quadrant stays highlighted + target banner disjoint
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            var targetHud = host.Main.WorldBattleView!.HudLayout!;
            AssertThat(targetHud.Quadrants.Single(q => q.Command == BattleHudCommand.Magic).IsHighlighted).IsTrue();
            AssertThat(targetHud.SubmenuBanner is not null).IsTrue();
            AssertThat(targetHud.SubmenuBanner!.Bounds.Intersects(targetHud.StatusBoxes[0].BoxBounds)).IsFalse();

            // Escape -> back to MagicMenu -> Escape -> back to AttackMenu -> open ItemMenu -> Item quadrant highlighted
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.I);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            var itemHud = host.Main.WorldBattleView!.HudLayout!;
            AssertThat(itemHud.Quadrants.Single(q => q.Command == BattleHudCommand.Item).IsHighlighted).IsTrue();
            AssertThat(itemHud.SubmenuBanner is not null).IsTrue();
            AssertThat(itemHud.SubmenuBanner!.Bounds.Intersects(itemHud.CommandMenuBounds)).IsFalse();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    private const string CatalogRouteCommands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":101,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

    [TestCase(Timeout = 60000)]
    public async Task Catalog_choices_drive_affordable_magic_dual_item_throw_and_cooperative_real_menu_routes()
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands, catalogRoutes: true);
        string saves = "user://catalog-routes-" + Guid.NewGuid().ToString("N");
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri, "--campaign-data", fixture.CampaignDataUri,
            "--battle-seed", "1", "--save-directory", saves));
        int maxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.M);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            AssertThat(host.Main.WorldBattleMagicChoices.SequenceEqual(new[] { 201 })).OverrideFailureMessage(
                "Real magic menu must list only the affordable catalog spell, excluding learned spell202 with cost51 and MP50.").IsTrue();
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.I);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.T);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            AssertThat(host.Main.WorldBattleItemChoices.SequenceEqual(new[] { 101 })).IsTrue();
            AssertThat(host.Main.WorldBattleView!.CommandMenuLabel!.StartsWith("THR:", StringComparison.Ordinal)).IsTrue();
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Combat.Round == 1, maxFrames: 600);
            AssertThat(host.Main.Dynamic!.Trigger!.InventoryLiveState!.GetAmount(101)).IsEqual(1);
            AssertThat(host.Main.WorldBattle!.Current.Combat.Players[0].Mp).IsEqual(50);
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Combat.Round == 2, maxFrames: 600);
            AssertThat(host.Main.WorldBattle!.Current.Combat.LastCooperativeMagic!.MagicObjectId).IsEqual(201);
            AssertThat(host.Main.WorldBattle.Current.Combat.Players[0].Mp).IsEqual(50);
            AssertThat(host.Main.WorldBattle.Current.Combat.Players[0].Hp).IsLessEqual(85);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = maxFps; CleanupNamespace(saves); }
    }

    [TestCase(Timeout = 60000)]
    public async Task Existing_item_menu_keeps_throw_only_items_and_submits_their_catalog_enemy_target()
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands, catalogRoutes: true, throwOnly: true);
        string saves = "user://catalog-throw-only-" + Guid.NewGuid().ToString("N");
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri, "--campaign-data", fixture.CampaignDataUri,
            "--battle-seed", "1", "--save-directory", saves));
        int maxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            int before = host.Updates;
            host.Tap(Key.I);
            await host.Wait(() => host.Updates > before);
            AssertThat(host.Main.WorldBattleItemChoices.SequenceEqual(new[] { 101 })).OverrideFailureMessage(
                "Existing I menu must retain the throw-only catalog item without requiring the new T shortcut.").IsTrue();
            AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.ItemMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Combat.Round == 1, maxFrames: 600);
            AssertThat(host.Main.Dynamic!.Trigger!.InventoryLiveState!.GetAmount(101)).IsEqual(1);
            AssertThat(host.Main.WorldBattle!.Current.Combat.Players[0].Mp).IsEqual(50);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = maxFps; CleanupNamespace(saves); }
    }

    private static void CleanupNamespace(string saveRoot)
    {
        string path = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private sealed class SyntheticBattleCommandsFixture : IDisposable
    {
        private const string FakeSha = "3333333333333333333333333333333333333333333333333333333333333333";
        public string RootUri { get; } = "res://Assets/RuntimeTests/WorldBattleCmds-" + Guid.NewGuid().ToString("N");
        public string ManifestUri => RootUri + "/WorldManifest.tres";
        public string CampaignDataUri => RootUri + "/PalCampaignData.tres";

        public SyntheticBattleCommandsFixture(
            int obj1Trigger,
            string commandsJson,
            int[]? partyRoleIds = null,
            int[]? enemyTeamIds = null,
            bool catalogRoutes = false,
            bool throwOnly = false)
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            byte[] dayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i * 3) & 255), (byte)40, (byte)80 }).ToArray();
            var palDay = Save(new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = dayRgb }, "Palettes/Palette-0.tres");
            Save(new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = dayRgb }, "Palettes/Palette-0-night.tres");

            var map1 = SaveMap(1);
            int[] allSpriteIds = [1, 2, 3, 4, 5, 6, 10, 11];
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in allSpriteIds)
            {
                string rel = $"Sprites/Sprite-{sid}.tres";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 2, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 },
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive { FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = instructionCount, IndexText = indexText };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.tres");

            var scene1Data = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 2, BundleSha256 = FakeSha,
                SpriteIds = [10, 11], Map = map1, Palette = palDay,
            };
            scene1Data.Sprites.Add(sprites[10]);
            scene1Data.Sprites.Add(sprites[11]);
            Save(scene1Data, "Scenes/Scene-1.tres");

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = partyRoleIds ?? [0],
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = 201; // Offensive fire spell
                if (catalogRoutes) learned[1] = 202;
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6],
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3, Magic = learned,
                    CooperativeMagic = catalogRoutes ? 201 : 0,
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1, BundleSha256 = FakeSha, ScenesSelection = "1",
                TotalSceneCount = 1, SelectedSceneIds = [1], DefaultPaletteId = 0, DefaultLighting = "day",
                SpriteUris = spriteUris, PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3], PartyRoleNameWords = [0, 0, 0, 0, 0, 0],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.tres",
                EventArchiveUri = RootUri + "/EventArchive.tres",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.tres";
            manifest.NightPaletteUris[0] = RootUri + "/Palettes/Palette-0-night.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 2, Selected = true, SpriteIds = [10, 11], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            Save(manifest, "WorldManifest.tres");

            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = FakeSha,
                LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = 201;
                if (catalogRoutes) learned[1] = 202;
                campaign.Roles.Add(new PalCampaignRole
                {
                    RoleId = r, BattleSprite = r, SpriteNum = r + 1, NameWord = 36 + r, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], Magics = learned, ElementalResistance = [20, 0, 0, 0, 0],
                    PoisonResistance = 10,
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3,
                    CooperativeMagic = catalogRoutes ? 201 : 0,
                });
            }
            campaign.Enemies.Add(new PalCampaignEnemy
            {
                EnemyId = 1, IdleFrames = 1, IdleAnimSpeed = 1, AttackFrames = 1,
                Health = 250, Exp = 80, Cash = 150, Level = 1,
                AttackStrength = 5, Defense = 5, Dexterity = 5, FleeRate = 1,
                ElementalResistance = new int[5],
            });
            campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 1, Enemies = enemyTeamIds ?? [1] });
            campaign.Magics.Add(new PalCampaignMagic
            {
                MagicId = 10, BaseDamage = 60, Elemental = 0, CostMp = 15,
                Type = (int)BattleMagicType.Normal, Sound = 0, Effect = 0
            });
            // Item 101: usable + consuming (flags = (1<<0)|(1<<3) = 9), scriptOnUse = 5 (L0005: +30 HP)
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 101, View = "item", RawWords = [0, 50, 5, 0, 0, 0, 9] });
            // Magic 201: magicNumber = 10, usableInBattle | usableToEnemy (flags = (1<<1)|(1<<3) = 10)
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 201, View = "magic", RawWords = [10, 0, 0, 0, 0, 0, 10] });
            if (catalogRoutes)
            {
                campaign.Objects.Single(o => o.ObjectId == 101).RawWords = [0, 50, 5, 0, 0, 0, throwOnly ? 12 : 13];
                campaign.Magics.Add(new PalCampaignMagic { MagicId = 11, BaseDamage = 60, CostMp = 51, Type = 0 });
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 202, View = "magic", RawWords = [11, 0, 0, 0, 0, 0, 10] });
            }
            campaign.WordsZhHans[36] = "李逍遥";
            campaign.WordsZhHans[37] = "赵灵儿";
            campaign.WordsZhHans[38] = "林月如";
            campaign.WordsZhHans[101] = "止血草";
            campaign.WordsZhHans[201] = "御剑术";
            Save(campaign, "PalCampaignData.tres");
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(0.2f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame { Index = f, Width = 32, Height = 15, Indices = new byte[32 * 15], Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.tres");
            const int cells = 16384;
            var topFrames = new int[cells];
            Array.Fill(topFrames, -1);
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2, DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                Tiles = tiles, RawCells = new long[cells], BottomFrames = new int[cells], TopFrames = topFrames,
                BottomHeights = new int[cells], TopHeights = new int[cells], Blocked = new byte[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.tres");
        }

        private PalSprite SaveSprite(int spriteId, string rel)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color((spriteId * 17 % 255) / 255f, 0.5f, 0.5f, 1f));
                sprite.Frames.Add(new PalFrame { Index = f, SourceOffset = f * 16, Width = 16, Height = 24, Indices = new byte[16 * 24], Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            return Save(sprite, rel);
        }

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri);
            if (err != Error.Ok) throw new InvalidOperationException($"Failed to save {uri}: {err}");
            resource.TakeOverPath(uri);
            return resource;
        }

        public void Dispose()
        {
            string full = ProjectSettings.GlobalizePath(RootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
