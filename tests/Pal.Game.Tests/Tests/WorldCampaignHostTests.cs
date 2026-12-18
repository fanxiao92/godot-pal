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
using Pal.Core.Menu;
using Pal.Game.Battle;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A4 (#332) formal world + campaign-data integration tests:
/// - CLI validation &amp; backward compatibility
/// - 0x0007 battle trigger -> win/flee -> resumes post-battle script
/// - 0x0026/0x0027 shop buy/sell &amp; cancel -> updates cash/inventory &amp; resumes script
/// - 0x004E lost reload -> restores CurrentRecoverySlot state
/// - 0x0034 alchemy (transformCollectedEnemies) with injected Store[0] items.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class WorldCampaignHostTests
{
    [TestCase]
    public void World_campaign_configuration_derives_all_domains_from_single_asset_root()
    {
        var config = GameSceneConfiguration.Create(
            assetRootUri: "res://Assets/TestWorld",
            titleMenu: false,
            language: "zh-Hans",
            battleSeed: 42);
        AssertThat(config.WorldManifest).IsEqual("res://Assets/TestWorld/World/WorldManifest.tres");
        AssertThat(config.CampaignData).IsEqual("res://Assets/TestWorld/CampaignData/PalCampaignData.tres");
        AssertThat(config.BattleEnemySprites).IsEqual("res://Assets/TestWorld/EnemySprites");
        AssertThat(config.BattleFighterSprites).IsEqual("res://Assets/TestWorld/FighterSprites");
        AssertThat(config.BattleFireSprites).IsEqual("res://Assets/TestWorld/FireEffects");
        AssertThat(config.BattleEffectSprites).IsEqual("res://Assets/TestWorld/EffectSprite");
        AssertThat(config.BattleUiSprites).IsEqual("res://Assets/TestWorld/UiSprite");
        AssertThat(config.ItemBitmaps).IsEqual("res://Assets/TestWorld/ItemBitmaps");
        AssertThat(config.BattleSeed).IsEqual(42UL);

        AssertThrown(() => GameSceneConfiguration.Create(assetRootUri: "user://bad"))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_trigger_wins_grants_rewards_and_resumes_post_battle_script()
    {
        // L0001: startBattle team=1, boss=false, loss=null, flee=L0004
        // L0002: setObjectState obj=2, state=0 (post-win marker)
        // L0003: end keep
        // L0004: setObjectState obj=2, state=9 (flee marker)
        // L0005: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":false,"fleeTarget":"L0004","next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,4]}},
              {"label":"L0002","op":"setState","eventObjectId":2,"state":0,"next":"L0003","source":{"index":2,"opcode":73,"operands":[2,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"setState","eventObjectId":2,"state":9,"next":"L0005","source":{"index":4,"opcode":73,"operands":[2,9,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticWorldCampaignFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a4-battle-win-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            // Attack -> Target -> Confirm -> enemy dies in one hit -> Settlement -> Confirm -> Won
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, maxFrames: 600);
            if (host.Main.WorldBattleMode == StoryBattlePresentation.Settlement)
            {
                host.Tap(Key.Enter);
                await host.Wait(() => !host.Main.WorldBattleActive, maxFrames: 600);
            }

            await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 0);
            AssertThat(host.Main.WorldBattlesCompleted).IsEqual(1);
            AssertThat(host.Main.LastWorldBattleOutcome).IsEqual(ClassicBattlePhase.Won);
            AssertThat(host.Main.StoryCashGranted).IsEqual(120);
            AssertThat(host.Main.StoryExperienceGranted).IsEqual(50);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_trigger_flee_jumps_to_flee_address()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":false,"fleeTarget":"L0004","next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,4]}},
              {"label":"L0002","op":"setState","eventObjectId":2,"state":0,"next":"L0003","source":{"index":2,"opcode":73,"operands":[2,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"setState","eventObjectId":2,"state":9,"next":"L0005","source":{"index":4,"opcode":73,"operands":[2,9,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticWorldCampaignFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a4-battle-flee-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            // Press Q to flee (role has FleeRate=99, enemy Dex=1 -> guaranteed escape)
            host.Tap(Key.Q);
            await host.Wait(() => !host.Main.WorldBattleActive, maxFrames: 600);
            await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 9);
            AssertThat(host.Main.LastWorldBattleOutcome).IsEqual(ClassicBattlePhase.Escaped);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_binds_active_battlefield_fbp_background_and_updates_when_battlefield_changes()
    {
        // L0001: setBattlefield(24) -> L0002: startBattle(team=1, flee=L0004)
        // L0004: setBattlefield(7)  -> L0005: startBattle(team=1, flee=null)
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setBattlefield","battlefieldId":24,"next":"L0002","source":{"index":1,"opcode":74,"operands":[24,0,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":false,"fleeTarget":"L0004","next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,4]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"setBattlefield","battlefieldId":7,"next":"L0005","source":{"index":4,"opcode":74,"operands":[7,0,0]}},
              {"label":"L0005","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0006","source":{"index":5,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        byte[] fbp24 = Enumerable.Range(0, PalFbpImage.ExpectedByteLength).Select(i => (byte)((i % 251) + 1)).ToArray();
        byte[] fbp7 = Enumerable.Range(0, PalFbpImage.ExpectedByteLength).Select(i => (byte)(((i * 7) % 250) + 5)).ToArray();
        var battlefieldFbps = new Dictionary<int, byte[]> { [24] = fbp24, [7] = fbp7 };

        using var fixture = new SyntheticWorldCampaignFixture(obj1Trigger: 1, commandsJson: commandsJson, battlefieldFbps: battlefieldFbps);
        string saveRoot = "user://m12-8a-battle-fbp-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            AssertThat(host.Main.Dynamic!.World.Battlefield).IsEqual(24);
            byte[] firstBg = host.Main.WorldBattleView!.PersistentBackgroundIndices.ToArray();
            AssertThat(firstBg.Length).IsEqual(PalFbpImage.ExpectedByteLength);
            AssertThat(firstBg.SequenceEqual(fbp24)).IsTrue();

            // Flee first battle -> script jumps to L0004 (setBattlefield 7) and starts second battle
            host.Tap(Key.Q);
            await host.Wait(() => host.Main.Dynamic!.World.Battlefield == 7
                && host.Main.WorldBattleActive
                && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu, maxFrames: 600);

            byte[] secondBg = host.Main.WorldBattleView!.PersistentBackgroundIndices.ToArray();
            AssertThat(secondBg.Length).IsEqual(PalFbpImage.ExpectedByteLength);
            AssertThat(secondBg.SequenceEqual(fbp7)).IsTrue();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase]
    public void NativeCampaignData_BuildBattleVisualProfile_binds_fbp_background_and_rejects_malformed_fbp()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticWorldCampaignFixture(obj1Trigger: 0, commandsJson: commandsJson);
        var campaign = Pal.Game.Profiles.NativeCampaignData.Load(
            fixture.CampaignDataUri,
            "zh-Hans",
            enemySpritesDirectory: fixture.RootUri + "/EnemySprites",
            fighterSpritesDirectory: fixture.RootUri + "/FighterSprites",
            uiSpritesDirectory: fixture.RootUri + "/UiSprite");
        var palette = Enumerable.Range(0, 256).Select(i => new Color(i / 255f, 0.2f, 0.4f, 1f)).ToArray();

        // Missing battleBackground fails closed (no synthetic all-zero fallback)
        AssertThrown(() => campaign.BuildBattleVisualProfile([0], 1, palette))
            .IsInstanceOf<InvalidDataException>();

        // Real FBP background binding with defensive copy
        byte[] sourceIndices = Enumerable.Range(0, PalFbpImage.ExpectedByteLength).Select(i => (byte)((i % 251) + 1)).ToArray();
        var fbp = new PalFbpImage
        {
            FbpId = 24,
            Width = PalFbpImage.ExpectedWidth,
            Height = PalFbpImage.ExpectedHeight,
            Indices = sourceIndices,
        };
        var boundVisual = campaign.BuildBattleVisualProfile([0], 1, palette, fbp);
        var boundBg = boundVisual.Teams[1].Background;
        AssertThat(boundBg.SourceIdentity).IsEqual("fbp:24");
        AssertThat(boundBg.PaletteIndices.SequenceEqual(sourceIndices)).IsTrue();
        AssertThat(boundBg.Alpha.All(a => a == 255)).IsTrue();

        byte originalFirst = sourceIndices[0];
        sourceIndices[0] = (byte)(originalFirst ^ 0xFF);
        AssertThat(boundBg.PaletteIndices[0]).IsEqual(originalFirst);

        // Malformed FBP rejected
        var malformedFbp = new PalFbpImage
        {
            FbpId = 24,
            Width = PalFbpImage.ExpectedWidth,
            Height = PalFbpImage.ExpectedHeight,
            Indices = new byte[128],
        };
        AssertThrown(() => campaign.BuildBattleVisualProfile([0], 1, palette, malformedFbp))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 60000)]
    public async Task World_shop_buy_sell_and_cancel_updates_cash_inventory_and_resumes_script()
    {
        // L0001: addCash 300 (0x001E)
        // L0002: showBuyMenu store=1 (0x0026) -> item 101 price=100
        // L0003: showSellMenu (0x0027) -> sells item 101 for 50
        // L0004: setObjectState obj=2, state=7 (post-shop marker)
        // L0005: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeCash","amount":300,"to":"L0000","next":"L0002","source":{"index":1,"opcode":30,"operands":[300,0,0]}},
              {"label":"L0002","op":"showBuyMenu","storeId":1,"next":"L0003","source":{"index":2,"opcode":38,"operands":[1,0,0]}},
              {"label":"L0003","op":"showSellMenu","next":"L0004","source":{"index":3,"opcode":39,"operands":[0,0,0]}},
              {"label":"L0004","op":"setState","eventObjectId":2,"state":7,"next":"L0005","source":{"index":4,"opcode":73,"operands":[2,7,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticWorldCampaignFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a4-shop-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Shop is { Mode: ExplorationShopMode.BuyList });

            // Buy item 101 (price 100): Enter -> BuyConfirm (default No) -> Down -> Yes -> Enter
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Shop!.Mode == ExplorationShopMode.BuyConfirm);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Shop is { Mode: ExplorationShopMode.BuyConfirm, ConfirmIndex: 1 });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Shop!.Mode == ExplorationShopMode.BuyList && host.Main.Shop.BuyStatusView().Cash == 200u);
            AssertThat(host.Main.Shop!.BuyStatusView().Owned).IsEqual(1);

            // Exit buy menu -> enters sell menu
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Shop!.Mode == ExplorationShopMode.SellList);

            // Sell item 101 (sale price 50): Enter -> SellConfirm -> Down -> Yes -> Enter
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Shop!.Mode == ExplorationShopMode.SellConfirm);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Shop is { Mode: ExplorationShopMode.SellConfirm, ConfirmIndex: 1 });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Shop!.Mode == ExplorationShopMode.SellList && host.Main.Shop.SellStatusView().Cash == 250u);

            // Cancel sell menu -> resumes trigger script -> sets obj 2 state = 7
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Shop!.Mode == ExplorationShopMode.Closed);
            await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 7);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_lost_reload_restores_current_recovery_slot_state()
    {
        // L0001: setObjectState obj=2, state=8 (mutates state after save)
        // L0002: requestReload (0x004E -> reloads CurrentRecoverySlot=1, restoring obj=2 state=2!)
        // L0003: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setState","eventObjectId":2,"state":8,"next":"L0002","source":{"index":1,"opcode":73,"operands":[2,8,0]}},
              {"label":"L0002","op":"requestReload","next":"L0003","source":{"index":2,"opcode":78,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticWorldCampaignFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a4-reload-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            // Save slot 1 via formal menu: Escape (Main) -> Down (System) -> Enter (SystemItems) -> Enter (Save) -> Enter (Slot 1)
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 1);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.SystemItems);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.SystemMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.CurrentRecoverySlot == 1 && host.Main.Menu!.PendingSave is null);
            // Close menu
            while (host.Main.Menu!.Mode != ExplorationMenuMode.Closed)
            {
                var prev = host.Main.Menu.Mode;
                host.Tap(Key.Escape);
                await host.Wait(() => host.Main.Menu.Mode != prev);
            }

            // Trigger Obj 1 -> mutates obj 2 state to 8, then 0x004E reloads slot 1 (restoring obj 2 state to 2)
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldLostReloadCompletions == 1);
            AssertThat(host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State).IsEqual(2);
            AssertThat(host.Main.WorldLoadFailureTerminal).IsFalse();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_alchemy_0x0034_consumes_injected_store_zero_items_and_grants_item()
    {
        // L0001: transformCollectedEnemies -> failure L0004 (0x0034)
        // L0002: setObjectState obj=2, state=5 (success marker)
        // L0003: end keep
        // L0004: setObjectState obj=2, state=9 (empty-collect marker)
        // L0005: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"transformCollectedEnemies","to":"L0004","next":"L0002","source":{"index":1,"opcode":52,"operands":[4,0,0]}},
              {"label":"L0002","op":"setState","eventObjectId":2,"state":5,"next":"L0003","source":{"index":2,"opcode":73,"operands":[2,5,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"setState","eventObjectId":2,"state":9,"next":"L0005","source":{"index":4,"opcode":73,"operands":[2,9,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticWorldCampaignFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a4-alchemy-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            var world = host.Main.Dynamic!.World;
            world.CollectValue = 1; // force store[0][0] (item 201)
            var marker = world.AllObjects.Single(o => o.Id == 2);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Display?.DisplayBox == "centerWindow" || marker.State == 5);
            AssertThat(marker.State).IsEqual(2);
            var display = host.Main.Display!;
            AssertThat(display.Current!.VisibleText).IsEqual("获得鼠儿果");
            AssertThat(display.ActiveBoxPlans.Single().BodyRect.Position.Y).IsEqual(30);
            AssertThat(display.GetNode<Pal.Game.Rendering.PalIndexedDrawLayer>("DialoguePortraitLayer").CommandCount).IsEqual(2);
            AssertThat(world.CollectValue).IsEqual(0);
            host.Tap(Key.Enter);
            await host.Wait(() => marker.State == 5);
            AssertThat(display.GetNode<Pal.Game.Rendering.PalIndexedDrawLayer>("DialoguePortraitLayer").CommandCount).IsEqual(0);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    private static void CleanupNamespace(string saveRoot)
    {
        string path = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    internal sealed class SyntheticWorldCampaignFixture : IDisposable
    {
        private const string FakeSha = "2222222222222222222222222222222222222222222222222222222222222222";
        public string RootUri { get; } = "res://Assets/RuntimeTests/WorldCampaign-" + Guid.NewGuid().ToString("N");
        public string AssetRootUri => RootUri;
        public string ManifestUri => RootUri + "/World/WorldManifest.tres";
        public string CampaignDataUri => RootUri + "/CampaignData/PalCampaignData.tres";
        public string? CutsceneManifestUri { get; }

        public SyntheticWorldCampaignFixture(int obj1Trigger, string commandsJson, IReadOnlyDictionary<int, byte[]>? battlefieldFbps = null)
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
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"},"files":["world"]}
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
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6],
                    AttackStrength = 90, MagicStrength = 20, Defense = 20, Dexterity = 50, FleeRate = 99,
                    WalkFrames = 3, Magic = new int[32],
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
            Save(manifest, "World/WorldManifest.tres");

            // Build PalCampaignData.tres (6 roles, Store 0 alchemy, Store 1 shop, Enemy 1 & Team 1, Item 101)
            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = FakeSha,
                LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
            };
            for (int r = 0; r < 6; r++)
            {
                campaign.Roles.Add(new PalCampaignRole
                {
                    RoleId = r, BattleSprite = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], Magics = new int[32], ElementalResistance = new int[5],
                    AttackStrength = 90, MagicStrength = 20, Defense = 20, Dexterity = 50, FleeRate = 99,
                    WalkFrames = 3,
                });
            }
            campaign.Stores.Add(new PalCampaignStore { StoreId = 0, Items = [201, 202, 203] });
            campaign.Stores.Add(new PalCampaignStore { StoreId = 1, Items = [101] });
            campaign.Enemies.Add(new PalCampaignEnemy
            {
                EnemyId = 1, IdleFrames = 1, IdleAnimSpeed = 1, AttackFrames = 1,
                Health = 10, Exp = 50, Cash = 120, Level = 1,
                AttackStrength = 5, Defense = 1, Dexterity = 1, FleeRate = 1,
                ElementalResistance = new int[5],
            });
            campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 1, Enemies = [1] });
            // Item 101: bitmap=0, price=100, sellable flag (1<<5 = 32)
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 101, View = "item", RawWords = [0, 100, 0, 0, 0, 0, 32] });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 201, View = "item", RawWords = [1, 20, 0, 0, 0, 0, 32] });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 202, View = "item", RawWords = [0, 30, 0, 0, 0, 0, 32] });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 203, View = "item", RawWords = [0, 40, 0, 0, 0, 0, 32] });
            campaign.WordsZhHans[101] = "止血草";
            campaign.WordsZhHans[42] = "获得";
            campaign.WordsZhHans[201] = "鼠儿果";
            campaign.WordsZhHans[202] = "还魂香";
            campaign.WordsZhHans[203] = "天仙玉露";
            Save(campaign, "CampaignData/PalCampaignData.tres");

            if (battlefieldFbps is { Count: > 0 })
            {
                var cutsceneManifest = new PalCutsceneManifest
                {
                    FormatVersion = 1,
                    BundleSha256 = FakeSha,
                };
                foreach (var (fbpId, indices) in battlefieldFbps)
                {
                    string rel = $"Cutscenes/Fbp/fbp_{fbpId:D4}.res";
                    Save(new PalFbpImage
                    {
                        FbpId = fbpId,
                        Width = PalFbpImage.ExpectedWidth,
                        Height = PalFbpImage.ExpectedHeight,
                        Indices = indices.ToArray(),
                        SourceArchive = "fbp.mkf",
                        SourceSha256 = FakeSha,
                        IndicesSha256 = FakeSha,
                    }, rel);
                    cutsceneManifest.FbpImageUris[fbpId] = RootUri + "/" + rel;
                }
                Save(cutsceneManifest, "Cutscenes/PalCutsceneManifest.tres");
                CutsceneManifestUri = RootUri + "/Cutscenes/PalCutsceneManifest.tres";
            }
            Save(Pal.Game.Tests.Synthetic.SyntheticFont.Create(["获得鼠儿果还魂香天仙玉露止血草", "开始新游戏读取进度存储进度系统状态道具法术装备是否"], FakeSha), "Dialogue/Dialogue/Font.tres");
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(RootUri);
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
            resource.SetPathCache(uri);
            return resource;
        }

        public void Dispose()
        {
            string full = ProjectSettings.GlobalizePath(RootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
