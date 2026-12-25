using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M14-1 (#412) world-campaign battle visual closure and conditional fail-closed alignment tests:
/// - AC #1: World battle floating numbers (damage/healing) and status labels (crit/miss)
/// - AC #2: World battle FIRE.MKF spell VFX cache, visual projection, wave, and SFX for player &amp; enemy casts
/// - AC #3: World battle HookDialogue consumes 0x0092 MagicCastSegment and acknowledges without softlock
/// - AC #4: DATA.MKF #10 effect lookup uses equipment-overridden BattleSprite with index*3 (3f) &amp; index*10+15 (10f)
/// - AC #5: World battle fails closed on missing battlefield FBP when cutscene manifest is configured
/// - AC #6: World battle conditional fail-closed for battle sprites + legal 0-byte ABC chunk 0 skip
/// - AC #7: Dynamic scene dialogue fails closed on missing non-zero portrait ID.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class WorldBattleVisualClosureTests
{
    [TestCase(Timeout = 60000)]
    public async Task World_battle_displays_damage_and_healing_floating_numbers()
    {
        // L0001: addItem(101, 2) -> L0002: startBattle(team=1) -> L0003: end
        // L0004: changeHp(scope=0, amount=30) -> L0005: end (item 101 healing script)
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":101,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"changeHp","scope":0,"amount":30,"next":"L0005","source":{"index":4,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new M14WorldFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m14-1-numbers-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            bool observedDamageDigits = false;
            bool observedHealingDigits = false;
            void ObserveNumbers()
            {
                var digits = host.Main.WorldBattleView?.DrawSnapshot.NumberDigits;
                if (digits is null || digits.Count == 0) return;
                if (digits.Any(d => d.Color == StoryNumberColor.Blue)) observedDamageDigits = true;
                if (digits.Any(d => d.Color == StoryNumberColor.Yellow)) observedHealingDigits = true;
            }
            host.Main.UpdateCompleted += ObserveNumbers;
            try
            {
                await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

                // 1. Physical attack -> observe Blue damage floating digits
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round >= 1, maxFrames: 600);
                AssertThat(observedDamageDigits).IsTrue();

                // 2. Healing item (101: +30 HP) -> observe Yellow healing floating digits
                host.Tap(Key.I);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round >= 2, maxFrames: 600);
                AssertThat(observedHealingDigits).IsTrue();
            }
            finally
            {
                host.Main.UpdateCompleted -= ObserveNumbers;
            }
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_plays_fire_mkf_spell_vfx_wave_and_sfx_for_player_and_enemy_casts()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: commandsJson,
            fireEffectSpriteIds: [3, 4],
            enemyMagicId: 202,
            enemyMagicRate: 10);
        string saveRoot = "user://m14-1-spell-vfx-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            bool observedPlayerFireEffect = false;
            bool observedSpellWave = false;
            bool observedEnemyFireEffect = false;
            var seenSfx = new HashSet<int>();

            void ObserveSpell()
            {
                var snap = host.Main.WorldBattleView?.DrawSnapshot;
                if (snap is null) return;
                foreach (int sfx in snap.Value.DispatchedSfxIds) seenSfx.Add(sfx);
                if (snap.Value.ActiveSpell is { } spell)
                {
                    if (spell.FireEffectId == 3)
                    {
                        observedPlayerFireEffect = true;
                        if (snap.Value.WaveLevel >= 4) observedSpellWave = true;
                    }
                    if (spell.FireEffectId == 4)
                    {
                        observedEnemyFireEffect = true;
                    }
                }
            }
            host.Main.UpdateCompleted += ObserveSpell;
            try
            {
                await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

                // Player casts spell 201 (FIRE effect 3, Wave=4, Sound=55), enemy counter-casts spell 202 (FIRE effect 4, Sound=66)
                host.Tap(Key.M);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
                host.Tap(Key.Enter);

                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round >= 1, maxFrames: 800);

                AssertThat(observedPlayerFireEffect).IsTrue();
                AssertThat(observedSpellWave).IsTrue();
                AssertThat(observedEnemyFireEffect).IsTrue();
                AssertThat(seenSfx.Contains(55)).IsTrue();
                AssertThat(seenSfx.Contains(66)).IsTrue();
                AssertThat(host.Main.WorldBattleSpellCompletions).IsGreaterEqual(2);
            }
            finally
            {
                host.Main.UpdateCompleted -= ObserveSpell;
            }
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_hook_consumes_0x0092_magic_cast_segment_and_acknowledges_without_softlock()
    {
        // L0001: startBattle(team=1) -> L0002: setState(obj=2, state=8) -> L0003: end
        // L0004 (battle-end script on enemy object 301): showMagicCastAnimation(1) -> L0005: setState(obj=2, state=7) -> L0006: end
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"setState","eventObjectId":2,"state":8,"next":"L0003","source":{"index":2,"opcode":73,"operands":[2,8,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"showMagicCastAnimation","playerOperand":1,"next":"L0005","source":{"index":4,"opcode":146,"operands":[1,0,0]}},
              {"label":"L0005","op":"setState","eventObjectId":2,"state":7,"next":"L0006","source":{"index":5,"opcode":73,"operands":[2,7,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: commandsJson,
            enemyHealth: 10,
            enemyBattleEndScript: 4);
        string saveRoot = "user://m14-1-cast-seg-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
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

            // One-shot enemy -> settlement -> battle-end script runs 0x0092 -> acknowledges -> post-battle resumes
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);

            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, maxFrames: 800);
            if (host.Main.WorldBattleMode == StoryBattlePresentation.Settlement)
            {
                host.Tap(Key.Enter);
            }

            // Must complete 0x0092 without softlock and reach post-battle setState(obj=2, state=8)
            await host.Wait(() => !host.Main.WorldBattleActive, maxFrames: 1200);
            await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 8, maxFrames: 600);
            AssertThat(host.Main.WorldBattleCastSegmentCompletions).IsEqual(1);
            AssertThat(host.Main.WorldBattlesCompleted).IsEqual(1);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase]
    public void Native_campaign_data_resolves_effect_slices_by_equipment_overridden_battle_sprite()
    {
        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""",
            includeEffectSprite60Frames: true,
            role1BaseBattleSprite: 2);

        var campaign = NativeCampaignData.Load(
            fixture.CampaignDataUri,
            "zh-Hans",
            enemySpritesDirectory: fixture.RootUri + "/EnemySprites",
            fighterSpritesDirectory: fixture.RootUri + "/FighterSprites",
            effectSpritesDirectory: fixture.EffectSpritesDirUri,
            uiSpritesDirectory: fixture.RootUri + "/UiSprite");
        var palette = Enumerable.Repeat(Colors.White, 256).ToArray();
        var dummyFbp = new PalFbpImage { FbpId = 0, Width = PalFbpImage.ExpectedWidth, Height = PalFbpImage.ExpectedHeight, Indices = new byte[PalFbpImage.ExpectedByteLength] };

        // Without equipment: role 1 uses base BattleSprite=2 -> attackIdx[2]=2 (frames 6..8), preIdx[2]=2 (frames 35..44)
        var visualBase = campaign.BuildBattleVisualProfile([0, 1], enemyTeamId: 1, palette, dummyFbp);
        AssertThat(visualBase.Players[1].AttackEffectIndex).IsEqual(2);
        AssertThat(visualBase.Players[1].AttackEffectFrames.Select(f => f.Index).ToArray()).IsEqual(new[] { 6, 7, 8 });
        AssertThat(visualBase.Players[1].PreMagicEffectIndex).IsEqual(2);
        AssertThat(visualBase.Players[1].ResolvedPreMagicEffectFrames.Select(f => f.Index).ToArray())
            .IsEqual(new[] { 35, 36, 37, 38, 39, 40, 41, 42, 43, 44 });

        // With equipment overriding role 1 BattleSprite to 4 -> attackIdx[4]=3 (frames 9..11), preIdx[4]=3 (frames 45..54)
        var zeroStatuses = new int[BattleEquipmentState.StatusCount];
        var zeroEffect = new BattleEquipmentEffect(0, 0, 0, 0, zeroStatuses);
        var effects = Enumerable.Repeat(zeroEffect, BattleEquipmentState.RoleCount).ToArray();
        effects[1] = zeroEffect with { BattleSprite = 4 };
        var equipState = BattleEquipmentState.Initialize(
            [
                new int[BattleEquipmentState.SlotCount],
                [0, 0, 210, 0, 0, 0],
                new int[BattleEquipmentState.SlotCount],
                new int[BattleEquipmentState.SlotCount],
                new int[BattleEquipmentState.SlotCount],
                new int[BattleEquipmentState.SlotCount],
            ],
            new Dictionary<int, BattleEquipmentObject> { [210] = new(210, effects) });

        var visualEquipped = campaign.BuildBattleVisualProfile([0, 1], enemyTeamId: 1, palette, dummyFbp, equipment: equipState);
        AssertThat(visualEquipped.Players[1].AttackEffectIndex).IsEqual(3);
        AssertThat(visualEquipped.Players[1].AttackEffectFrames.Select(f => f.Index).ToArray()).IsEqual(new[] { 9, 10, 11 });
        AssertThat(visualEquipped.Players[1].PreMagicEffectIndex).IsEqual(3);
        AssertThat(visualEquipped.Players[1].ResolvedPreMagicEffectFrames.Select(f => f.Index).ToArray())
            .IsEqual(new[] { 45, 46, 47, 48, 49, 50, 51, 52, 53, 54 });

        var equipment = BattleEquipmentState.CreateEmpty();
        var battle = ClassicBattleSession.CreateWithCombatScripts(new(
            [new(0, 100, 100, 20, 10, 10), new(1, 100, 100, 20, 10, 10)],
            [new(1, 1, 50, 5, 5, 5, 0)]), new FixedBattleRandom(0), equipment);
        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(palette, null, campaign.Words, [100, 100], visualBase, 1, campaign: campaign);
            int[] Fighters()
            {
                view.Present(battle.Current, StoryBattlePresentation.Resolving, [new StoryEnemyIdleState(1, 1)]);
                return view.DrawSnapshot.SortedSprites.Where(s => s.Kind == StoryBattleSpriteKind.Player)
                    .OrderBy(s => s.SlotOrIndex).Select(s => s.SpriteId ?? -1).ToArray();
            }
            AssertThat(Fighters()).IsEqual(new[] { 0, 2 });
            battle.SetBattleSpriteOverrideByRole(1, 1);
            AssertThat(Fighters()).IsEqual(new[] { 0, 1 });
            equipment.SetEffectRegisterField(1, 2, 1, 4);
            battle.SetBattleSpriteOverrideByRole(1, 0);
            AssertThat(Fighters()).IsEqual(new[] { 0, 4 });
            equipment.SetEffectRegisterField(1, 2, 1, 0);
            battle.SelectDefend(0);
            AssertThat(Fighters()).IsEqual(new[] { 0, 2 });
        }
        finally { view.ReleaseTextures(); view.Free(); }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_fails_closed_when_cutscene_manifest_is_configured_and_battlefield_fbp_missing()
    {
        // L0001: setBattlefield(99) -> L0002: startBattle(team=1) -> L0003: end
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setBattlefield","battlefieldId":99,"next":"L0002","source":{"index":1,"opcode":74,"operands":[99,0,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        byte[] fbp24 = Enumerable.Repeat((byte)7, PalFbpImage.ExpectedByteLength).ToArray();
        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: commandsJson,
            battlefieldFbps: new Dictionary<int, byte[]> { [24] = fbp24 });
        string saveRoot = "user://m14-1-fbp-fail-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        var main = new Main();
        main.Configure(selection);
        var container = new Node();
        container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            int updates = 0;
            void OnUpdate() => updates++;
            main.UpdateCompleted += OnUpdate;
            try
            {
                for (int f = 0; f < 120 && (updates == 0 || main.Dynamic is not { Phase: DynamicEventPhase.Exploring }); f++)
                    await runner.AwaitIdleFrame();
                AssertThat(main.Failure).IsNull();

                runner.SimulateKeyPress(Key.Enter);
                runner.SimulateKeyRelease(Key.Enter);

                for (int frame = 0; frame < 180 && main.Failure is null; frame++)
                    await runner.AwaitIdleFrame();

                AssertThat(main.Failure is not null).IsTrue();
                AssertThat(main.Failure!.Contains("FBP 99", StringComparison.Ordinal)).IsTrue();
            }
            finally
            {
                main.UpdateCompleted -= OnUpdate;
            }
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase]
    public async Task Victory_pages_render_rewards_growth_and_learned_words_in_order()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new M14WorldFixture(1, commands, enemyHealth: 10, victoryGrowth: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, language: "zh-Hans", battleSeed: 1));
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement, maxFrames: 800);
        var view = host.Main.WorldBattleView!;
        var hud = view.HudLayer!;
        AssertThat(hud.ActiveBoxPlans.Count).IsEqual(2);
        AssertThat(hud.ActiveBoxPlans.Select(p => p.BodyRect.Position.Y).ToArray()).IsEqual(new[] { 60, 105 });
        AssertThat(hud.RenderedNumberDigitCount).IsEqual(8); // 120 EXP + 12345 cash
        AssertThat(hud.TextBuffer.DrawnGlyphCount).IsEqual("RewardCoins$".Length);
        AssertThat(view.SettlementPage).IsEqual(new StoryBattleSettlementPage.Rewards("Reward", 120, "Coins", 12345, "$"));

        async Task Advance()
        {
            var previous = view.SettlementPage;
            host.Tap(Key.Enter);
            await host.Wait(() => !host.Main.WorldBattleActive || view.SettlementPage != previous);
        }
        await Advance();
        AssertThat(hud.LevelUpArrowCount).IsEqual(8);
        AssertThat(view.SettlementLine).IsEqual("P1等级Up");
        AssertThat(hud.ActiveBoxPlans.Count).IsEqual(2);
        AssertThat(hud.ActiveBoxPlans[1].ForegroundCommands[0].FrameIndex).IsEqual(9);
        AssertThat(hud.ActiveBoxPlans[1].TotalRect.End.Y).IsLessEqual(200);
        AssertThat(hud.RenderedNumberDigitCount).IsEqual(45); // two levels, four fractions and ten stats
        AssertThat(hud.TextBuffer.DrawnGlyphCount).IsEqual("P1等级Up等级HP真气武术灵力防御身法吉运".Length);
        var level = (StoryBattleSettlementPage.LevelUp)view.SettlementPage!;
        AssertThat(level.Rows.Select(r => r.Label).ToArray()).IsEqual(new[] { "等级", "HP", "真气", "武术", "灵力", "防御", "身法", "吉运" });
        AssertThat(level.Rows.Select(r => r.Before).ToArray()).IsEqual(new[] { 1, 100, 50, 100, 60, 50, 80, 99 });
        var growth = host.Main.WorldBattle!.Settlement!.Growth.Single();
        var after = growth.AfterLevelUp!;
        AssertThat(level.Rows.Select(r => r.After).ToArray()).IsEqual(new[]
            { 2, after.Hp, after.Mp, after.Attack, after.MagicPower, after.Defense, after.Dexterity, 101 });
        AssertThat(level.Rows[1].MaxBefore!.Value).IsEqual(150);
        AssertThat(level.Rows[1].MaxAfter!.Value).IsEqual(after.MaxHp);
        AssertThat(level.Rows[2].MaxBefore!.Value).IsEqual(50);
        AssertThat(level.Rows[2].MaxAfter!.Value).IsEqual(after.MaxMp);

        await Advance();
        AssertThat(view.SettlementLine).IsEqual("P1HPUp");
        AssertThat(view.SettlementPage).IsEqual(new StoryBattleSettlementPage.HiddenGain("P1HPUp", growth.HiddenGains.Single().Amount));
        AssertThat(hud.ActiveBoxPlans.Count).IsEqual(1);
        AssertThat(hud.ActiveBoxPlans.Single().BodyRect.Position.Y).IsEqual(60);
        AssertThat(hud.LevelUpArrowCount).IsEqual(0);
        AssertThat(hud.RenderedNumberDigitCount).IsEqual(1);
        AssertThat(hud.TextBuffer.DrawnGlyphCount).IsEqual("P1HPUp".Length);

        await Advance();
        AssertThat(view.SettlementLine).IsEqual("P1LearnSpellB");
        AssertThat(hud.ActiveBoxPlans.Single().BodyRect.Position.Y).IsEqual(105);
        AssertThat(hud.TextBuffer.DrawnGlyphCount).IsEqual("P1LearnSpellB".Length);
        AssertThat(hud.RenderedNumberDigitCount).IsEqual(0);
        var line = hud.ActiveBoxPlans.Single().BodyRect;
        AssertThat(Enumerable.Range(line.Position.X, line.Size.X).Any(x =>
            hud.TextBuffer.GetPixel(x, line.GetCenter().Y).Index == 0x1B)).IsTrue();

        await Advance();
        AssertThat(host.Main.WorldBattleActive).IsFalse();
        AssertThat(host.Main.WorldBattlesCompleted).IsEqual(1);
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
    }

    [TestCase]
    public async Task Trance_spell_reloads_the_casters_battle_sprite_on_script_success()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"changeBattleSprite","battleSprite":4,"next":"L0004","source":{"index":3,"opcode":49,"operands":[4,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new M14WorldFixture(1, commands, fighterSpriteIds: [0, 4], fireEffectSpriteIds: [3],
            includeEffectSprite60Frames: true, tranceScript: 3);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        var view = host.Main.WorldBattleView!;
        StoryBattleSpriteDrawEntry Fighter() => view.DrawSnapshot.SortedSprites.Single(e => e.Kind == StoryBattleSpriteKind.Player);
        AssertThat(Fighter().SpriteId).IsEqual(0);
        host.Tap(Key.M);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round >= 1, maxFrames: 800);
        AssertThat(host.Main.WorldBattle!.Current.Players[0].BattleSpriteOverride).IsEqual(4);
        AssertThat(Fighter().SpriteId).IsEqual(4);
    }

    [TestCase]
    public async Task Opening_summon_and_transformation_use_live_enemy_sprites_offsets_and_clocks_before_selection()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"enemySummon","objectId":302,"count":1,"failTarget":null,"next":"L0004","source":{"index":3,"opcode":158,"operands":[302,1,0]}},
              {"label":"L0004","op":"enemyTransform","objectId":302,"next":"L0005","source":{"index":4,"opcode":159,"operands":[302,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new M14WorldFixture(1, commands, enemySpriteIds: [1, 2], enemyTurnStart: 3);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        var view = host.Main.WorldBattleView!;
        AssertThat(host.Main.WorldBattle!.Current.Enemies.Select(e => e.Id).ToArray()).IsEqual(new[] { 2, 2, 1 });
        var enemies = view.DrawSnapshot.SortedSprites.Where(e => e.Kind == StoryBattleSpriteKind.Enemy)
            .OrderBy(e => e.SlotOrIndex).ToArray();
        AssertThat(enemies.Length).IsEqual(3);
        AssertThat(enemies.Select(e => e.SpriteId ?? -1).ToArray()).IsEqual(new[] { 2, 2, 1 });
        AssertThat(enemies.Select(e => (int)e.Position.Y).ToArray()).IsEqual(new[] { 113, 113, 120 });
        AssertThat(view.Compositor!.BattleSpriteCount).IsEqual(4);
        AssertThat(view.DrawSnapshot.EnemyIdleCounters[1]).IsGreater(0);
    }

    [TestCase]
    public void World_battle_enforces_conditional_fail_closed_for_battle_sprites_and_skips_legal_empty_abc_chunk_zero()
    {
        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""",
            enemySpriteIds: [1],
            fighterSpriteIds: [0],
            includeEnemyChunkZeroTeam2: true,
            includeMissingEnemy2Team3: true);

        var palette = Enumerable.Repeat(Colors.White, 256).ToArray();

        // 1. Configured directories with present sprites -> succeeds
        var dummyFbp = new PalFbpImage { FbpId = 0, Width = PalFbpImage.ExpectedWidth, Height = PalFbpImage.ExpectedHeight, Indices = new byte[PalFbpImage.ExpectedByteLength] };
        var configured = NativeCampaignData.Load(
            fixture.CampaignDataUri,
            "zh-Hans",
            enemySpritesDirectory: fixture.EnemySpritesDirUri,
            fighterSpritesDirectory: fixture.FighterSpritesDirUri,
            fireSpritesDirectory: fixture.RootUri + "/FireEffects",
            uiSpritesDirectory: fixture.RootUri + "/UiSprite");
        var okVisual = configured.BuildBattleVisualProfile([0], enemyTeamId: 1, palette, dummyFbp);
        AssertThat(okVisual.Teams[1].EnemySlots[0].EnemySprite!.Frames.Count).IsGreater(0);

        // 2. Configured enemy dir with legal 0-byte ABC.MKF chunk 0 -> does NOT throw, produces 0-frame sprite, skipped by view
        var emptyChunkVisual = configured.BuildBattleVisualProfile([0], enemyTeamId: 2, palette, dummyFbp);
        AssertThat(emptyChunkVisual.Teams[2].EnemySlots[0].EnemySprite!.Frames.Count).IsEqual(0);

        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(palette, font: null, configured.Words, [150], emptyChunkVisual, enemyTeamId: 2, ["P1"]);
            var enemy = new ClassicBattleEnemy(1, 1, 50, 5, 5, 5, 0);
            var player = new ClassicBattlePlayer(0, 150, 150, 20, 10, 10);
            var session = new ClassicBattleSession(
                new ClassicBattleDefinition([player], [enemy]),
                new FixedBattleRandom(0));
            view.Present(session.Current, StoryBattlePresentation.AttackMenu, [new StoryEnemyIdleState(1, 1)]);
            AssertThat(view.DrawSnapshot.SortedSprites.Any(s => s.Kind == StoryBattleSpriteKind.Enemy)).IsFalse();
            AssertThat(view.DrawSnapshot.SortedSprites.Any(s => s.Kind == StoryBattleSpriteKind.Player)).IsTrue();
        }
        finally
        {
            view.ReleaseTextures();
            view.Free();
        }

        // 3. Configured enemy dir with missing non-empty chunk 2 -> fail-closed InvalidDataException
        CheckMissingSprite(0, 3, "enemy battle sprite 2", fixture.EnemySpritesDirUri + "/Sprites/2.res");

        // 4. Configured fighter dir with missing fighter sprite 1 -> fail-closed InvalidDataException
        CheckMissingSprite(1, 1, "fighter battle sprite 1 (role 1)", fixture.FighterSpritesDirUri + "/Sprites/1.res");

        // Optional lookups stay nullable. Only an explicitly requested battle visual requires the sprite.
        var spell = new BattleMagicVisualSpec(302, 32, BattleMagicType.AttackField, 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        AssertThat(configured.LoadBattleFireSprite(7)).IsNull();
        AssertThat(configured.LoadBattleSummonSprite(10)).IsNull();
        CheckMissingSprite(0, 1, "native spell or summon sprite", fixture.RootUri + "/FireEffects/Sprites/7.res", [spell]);
        CheckMissingSprite(0, 1, "Native battle summon sprite 10", fixture.FighterSpritesDirUri + "/Sprites/10.res",
            [spell with { Type = BattleMagicType.Summon }]);

        void CheckMissingSprite(int role, int team, string context, string uri, BattleMagicVisualSpec[]? spells = null)
        {
            InvalidDataException? failure = null;
            try { configured.BuildBattleVisualProfile([role], team, palette, dummyFbp, spells); }
            catch (InvalidDataException error) { failure = error; }
            AssertThat(failure).IsNotNull();
            AssertThat(failure!.Message).Contains(context);
            AssertThat(failure.Message).Contains(uri);
            AssertThat(failure.Message.Split("make assets-pack").Length).IsEqual(2);
        }

        // 5. Unconfigured directories -> fail-closed InvalidDataException (no synthetic fallback)
        var unconfigured = NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans");
        AssertThrown(() => unconfigured.BuildBattleVisualProfile([1], enemyTeamId: 3, palette, dummyFbp))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 60000)]
    public async Task BattleHookMissingPortraitReportsScriptAndConfiguredUri()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"setDialog","box":"upper","portraitId":77,"color":0,"rngWord":0,"next":"L0004","source":{"index":3,"opcode":60,"operands":[77,0,0]}},
              {"label":"L0004","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0005","source":{"index":4,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new M14WorldFixture(1, commands, enemySpriteIds: [1, 2], includeDialogueResources: true, enemyTurnStart: 3);
        var selection = GameSceneConfiguration.Create(assetRootUri: fixture.RootUri, titleMenu: false, language: "zh-Hans", battleSeed: 1);
        using var host = new WorldBoundaryHost(selection);
        await host.WaitFor(() => host.UpdateCount > 1 && host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }
            && !host.Main.Dynamic.World.EnteringScene, "world ready");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattle?.PendingPause?.Category == BattlePauseCategory.Display,
            "turn-start dialogue receipt");
        var battle = host.Main.WorldBattle!;
        var pause = battle.PendingPause!;
        AssertThat(pause.ScriptAddress).IsEqual(4);
        AssertThat(pause.Dialogue!.Context.PortraitId).IsEqual(77);
        await host.WaitFor(() => !ReferenceEquals(host.Main.WorldBattle, battle)
            || battle.PendingPause?.Sequence != pause.Sequence || host.Main.Display?.IsActive == true,
            "turn-start dialogue displayed or receipt passed", expectFailure: true);
        AssertThat(host.Main.Failure!).Contains("Battle script 4: missing bound dialogue portrait 77.");
        AssertThat(host.Main.Failure!).Contains(selection.WorldDialogueDirectory + "/Portrait-077.res");
        AssertThat(host.Main.Failure!.Split("make assets-pack").Length).IsEqual(2);
    }

    [TestCase(Timeout = 60000)]
    public async Task Dynamic_scene_dialogue_fails_closed_when_nonzero_portrait_is_missing()
    {
        // L0001: setDialog(upper, portraitId=77, color=0) -> L0002: showDialog(1) -> L0003: end
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setDialog","box":"upper","portraitId":77,"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":60,"operands":[77,0,0]}},
              {"label":"L0002","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new M14WorldFixture(obj1Trigger: 1, commandsJson: commandsJson, includeDialogueResources: true);
        string saveRoot = "user://m14-1-portrait-fail-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot);

        var main = new Main();
        main.Configure(selection);
        var container = new Node();
        container.AddChild(main);
        using var runner = ISceneRunner.Load(container, autoFree: true);
        try
        {
            int updates = 0;
            void OnUpdate() => updates++;
            main.UpdateCompleted += OnUpdate;
            try
            {
                for (int f = 0; f < 120 && (updates == 0 || main.Dynamic is not { Phase: DynamicEventPhase.Exploring }); f++)
                    await runner.AwaitIdleFrame();
                AssertThat(main.Failure).IsNull();

                runner.SimulateKeyPress(Key.Enter);
                runner.SimulateKeyRelease(Key.Enter);

                for (int frame = 0; frame < 180 && main.Failure is null; frame++)
                    await runner.AwaitIdleFrame();

                AssertThat(main.Failure is not null).IsTrue();
                AssertThat(main.Failure!.Contains("missing bound dialogue portrait 77", StringComparison.Ordinal)).IsTrue();
                AssertThat(main.Failure!.Split("make assets-pack").Length == 2)
                    .OverrideFailureMessage("Missing portrait rebuild hint: 77").IsTrue();
                AssertThat(main.Failure!).Contains(selection.WorldDialogueDirectory + "/Portrait-077.res");
            }
            finally
            {
                main.UpdateCompleted -= OnUpdate;
            }
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_reuses_fighter_sprites_directory_for_summon_god_presentation()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: commandsJson,
            fighterSpriteIds: [0, 10],
            includeSummonSpell203: true);
        string saveRoot = "user://m14-3-summon-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        int prevMaxFps = Engine.MaxFps;
        Engine.MaxFps = 60;
        try
        {
            bool observedSummonSprite = false;
            var seenSfx = new HashSet<int>();
            void ObserveSummon()
            {
                var snap = host.Main.WorldBattleView?.DrawSnapshot;
                if (snap is null) return;
                foreach (int sfx in snap.Value.DispatchedSfxIds) seenSfx.Add(sfx);
                if (snap.Value.SortedSprites.Any(s => s.Kind == StoryBattleSpriteKind.Summon && s.SlotOrIndex == 10))
                    observedSummonSprite = true;
            }
            host.Main.UpdateCompleted += ObserveSummon;
            try
            {
                await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

                // Select summon magic (203, first magic slot) -> all-enemy summon auto-casts on Enter
                host.Tap(Key.M);
                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleMode is StoryBattlePresentation.Feedback or StoryBattlePresentation.TargetMenu or StoryBattlePresentation.Resolving, maxFrames: 120);
                if (host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu)
                    host.Tap(Key.Enter);

                await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round >= 1, maxFrames: 1200);

                AssertThat(observedSummonSprite)
                    .OverrideFailureMessage($"observedSummon={observedSummonSprite} completions={host.Main.WorldBattleSpellCompletions} sfx=[{string.Join(",", seenSfx)}] round={host.Main.WorldBattle!.Current.Round}")
                    .IsTrue();
                AssertThat(seenSfx.Contains(77)).IsTrue();
                AssertThat(host.Main.WorldBattleSpellCompletions).IsGreaterEqual(1);
            }
            finally
            {
                host.Main.UpdateCompleted -= ObserveSummon;
            }
        }
        finally
        {
            Engine.MaxFps = prevMaxFps;
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_applies_battlefield_base_screen_wave_and_advances_phase()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: commandsJson,
            battlefieldScreenWave: 5);
        string saveRoot = "user://m14-3-wave-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            int maxObservedWaveLevel = 0;
            var observedPhases = new HashSet<int>();
            void ObserveWave()
            {
                var view = host.Main.WorldBattleView;
                if (view is null) return;
                if (view.DrawSnapshot.WaveLevel > maxObservedWaveLevel)
                    maxObservedWaveLevel = view.DrawSnapshot.WaveLevel;
                observedPhases.Add(view.DrawSnapshot.WavePhase);
            }
            host.Main.UpdateCompleted += ObserveWave;
            try
            {
                await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
                await host.Wait(() => observedPhases.Count >= 2, maxFrames: 300);

                AssertThat(maxObservedWaveLevel).IsGreaterEqual(5);
                AssertThat(host.Main.WorldBattleView!.Compositor!.WaveLevel).IsEqual(5);
                AssertThat(observedPhases.Count).IsGreaterEqual(2);
            }
            finally
            {
                host.Main.UpdateCompleted -= ObserveWave;
            }
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase]
    public void Battle_view_renders_confused_enemy_friendly_fire_effect_frames_9_to_11()
    {
        using var fixture = new M14WorldFixture(
            obj1Trigger: 1,
            commandsJson: """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""",
            includeEffectSprite60Frames: true);

        var palette = Enumerable.Repeat(Colors.White, 256).ToArray();
        var dummyFbp = new PalFbpImage { FbpId = 0, Width = PalFbpImage.ExpectedWidth, Height = PalFbpImage.ExpectedHeight, Indices = new byte[PalFbpImage.ExpectedByteLength] };
        var campaign = NativeCampaignData.Load(
            fixture.CampaignDataUri,
            "zh-Hans",
            enemySpritesDirectory: fixture.RootUri + "/EnemySprites",
            fighterSpritesDirectory: fixture.RootUri + "/FighterSprites",
            effectSpritesDirectory: fixture.EffectSpritesDirUri,
            uiSpritesDirectory: fixture.RootUri + "/UiSprite");
        var visual = campaign.BuildBattleVisualProfile([0], enemyTeamId: 1, palette, dummyFbp);

        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(palette, font: null, campaign.Words, [150], visual, enemyTeamId: 1, ["P1"]);
            var enemy0 = new ClassicBattleEnemy(1, 1, 50, 5, 5, 5, 0);
            var enemy1 = new ClassicBattleEnemy(1, 1, 50, 5, 5, 5, 0);
            var player = new ClassicBattlePlayer(0, 150, 150, 20, 10, 10);
            var session = new ClassicBattleSession(
                new ClassicBattleDefinition([player], [enemy0, enemy1]),
                new FixedBattleRandom(0));

            var actorPos = new Vector2(80, 120);
            var targetPos = new Vector2(140, 130);
            var pres = new StoryEnemyFriendlyFirePresentation(0, 1, actorPos, targetPos, targetFrame0Height: 30);
            var idle = new[] { new StoryEnemyIdleState(1, 1), new StoryEnemyIdleState(1, 1) };

            var observedFrames = new List<int>();
            for (int pose = 0; pose < StoryEnemyFriendlyFirePresentation.EffectFrameCount; pose++)
            {
                var snap = pres.At(pose);
                AssertThat(snap.HasValue).IsTrue();
                view.Present(session.Current, StoryBattlePresentation.Feedback, idle, enemyFriendlyFirePresentation: snap);
                var entry = view.DrawSnapshot.SortedSprites.FirstOrDefault(s => s.Kind == StoryBattleSpriteKind.ConfusedHitEffect);
                AssertThat(entry.Kind).IsEqual(StoryBattleSpriteKind.ConfusedHitEffect);
                AssertThat(entry.SlotOrIndex).IsEqual(1);
                AssertThat(entry.Position).IsEqual(new Vector2(110f, 130f)); // (80+140)/2=110, 130 - 30/3 + 10 = 130
                observedFrames.Add(entry.Frame);
            }

            AssertThat(observedFrames.ToArray()).IsEqual(new[] { 9, 10, 11 });
            AssertThat(pres.At(StoryEnemyFriendlyFirePresentation.EffectFrameCount).HasValue).IsFalse();
        }
        finally
        {
            view.ReleaseTextures();
            view.Free();
        }
    }

    private sealed class FixedBattleRandom(int value) : IBattleRandom
    {
        public int NextInclusive(int minInclusive, int maxInclusive) => Math.Clamp(value, minInclusive, maxInclusive);
        public float NextInclusive(float minInclusive, float maxInclusive) => Math.Clamp(value, minInclusive, maxInclusive);
    }

    private static void CleanupNamespace(string saveRoot)
    {
        string path = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private sealed class M14WorldFixture : IDisposable
    {
        private const string FakeSha = "4444444444444444444444444444444444444444444444444444444444444444";
        public string RootUri { get; } = "res://Assets/RuntimeTests/M14Closure-" + Guid.NewGuid().ToString("N");
        public string ManifestUri => RootUri + "/World/WorldManifest.res";
        public string CampaignDataUri => RootUri + "/CampaignData/PalCampaignData.res";
        public string? CutsceneManifestUri { get; }
        public string? FireSpritesDirUri { get; }
        public string? EffectSpritesDirUri { get; }
        public string? EnemySpritesDirUri { get; }
        public string? FighterSpritesDirUri { get; }
        public string? DialogueDirUri { get; }

        public M14WorldFixture(
            int obj1Trigger,
            string commandsJson,
            IReadOnlyDictionary<int, byte[]>? battlefieldFbps = null,
            int[]? fireEffectSpriteIds = null,
            bool includeEffectSprite60Frames = false,
            int[]? enemySpriteIds = null,
            int[]? fighterSpriteIds = null,
            int role1BaseBattleSprite = 1,
            int enemyHealth = 250,
            int enemyMagicId = 0,
            int enemyMagicRate = 0,
            int enemyBattleEndScript = 0,
            bool includeEnemyChunkZeroTeam2 = false,
            bool includeMissingEnemy2Team3 = false,
            bool includeDialogueResources = false,
            int battlefieldScreenWave = 0,
            bool includeSummonSpell203 = false,
            int enemyTurnStart = 0,
            int tranceScript = 0,
            bool victoryGrowth = false)
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            byte[] dayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i * 3) & 255), (byte)40, (byte)80 }).ToArray();
            var palDay = Save(new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = dayRgb }, "Palettes/Palette-0.res");
            Save(new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = dayRgb }, "Palettes/Palette-0-night.res");

            var map1 = SaveMap(1);
            int[] allSpriteIds = [1, 2, 3, 4, 5, 6, 10, 11];
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in allSpriteIds)
            {
                string rel = $"Sprites/Sprite-{sid}.res";
                sprites[sid] = SaveSprite(sid, rel, frameCount: 12);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 2, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 },
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.res");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive { FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = instructionCount, IndexText = indexText };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.res");

            var scene1Data = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 2, BundleSha256 = FakeSha,
                SpriteIds = [10, 11], Map = map1, Palette = palDay,
            };
            scene1Data.Sprites.Add(sprites[10]);
            scene1Data.Sprites.Add(sprites[11]);
            Save(scene1Data, "Scenes/Scene-1.res");

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = includeSummonSpell203 ? 203 : 201;
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6],
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3, Magic = learned,
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1, BundleSha256 = FakeSha, ScenesSelection = "1",
                TotalSceneCount = 1, SelectedSceneIds = [1], DefaultPaletteId = 0, DefaultLighting = "day",
                SpriteUris = spriteUris, PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3], PartyRoleNameWords = [0, 0, 0, 0, 0, 0],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.res",
                EventArchiveUri = RootUri + "/EventArchive.res",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.res";
            manifest.NightPaletteUris[0] = RootUri + "/Palettes/Palette-0-night.res";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.res", TilesResourceUri = RootUri + "/Tiles/Tiles-1.res" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 2, Selected = true, SpriteIds = [10, 11], SceneResourceUri = RootUri + "/Scenes/Scene-1.res" });
            Save(manifest, "World/WorldManifest.res");

            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = FakeSha,
                LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
                BattleEffectAttackIndices = [0, 1, 2, 0, 3, 1, 2, 3, 0, 1],
                BattleEffectPreMagicIndices = [0, 1, 2, 0, 3, 1, 2, 3, 0, 1],
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = includeSummonSpell203 ? 203 : 201;
                campaign.Roles.Add(new PalCampaignRole
                {
                    RoleId = r, BattleSprite = r == 1 ? role1BaseBattleSprite : r, SpriteNum = r + 1, NameWord = 36 + r, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], Magics = learned, ElementalResistance = new int[5],
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3,
                });
            }
            campaign.Enemies.Add(new PalCampaignEnemy
            {
                EnemyId = 1, IdleFrames = 1, IdleAnimSpeed = 1, AttackFrames = 1,
                Health = enemyHealth, Exp = victoryGrowth ? 120 : 50, Cash = victoryGrowth ? 12345 : 100, Level = 1,
                AttackStrength = 15, Defense = 5, Dexterity = 5, FleeRate = 1,
                MagicId = enemyMagicId, MagicRate = enemyMagicRate, MagicStrength = 25,
                ElementalResistance = new int[5],
            });
            if (includeEnemyChunkZeroTeam2)
            {
                campaign.Enemies.Add(new PalCampaignEnemy
                {
                    EnemyId = 0, IdleFrames = 1, IdleAnimSpeed = 1, AttackFrames = 1,
                    Health = 50, Exp = 10, Cash = 10, Level = 1,
                    AttackStrength = 5, Defense = 5, Dexterity = 5, FleeRate = 1,
                    ElementalResistance = new int[5],
                });
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 300, View = "enemy", RawWords = [0, 0, 0, 0, 0, 0, 0] });
                campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 2, Enemies = [300] });
            }
            if (includeMissingEnemy2Team3 || enemyTurnStart != 0)
            {
                campaign.Enemies.Add(new PalCampaignEnemy
                {
                    EnemyId = 2, IdleFrames = 2, IdleAnimSpeed = 5, AttackFrames = 1, YPosOffset = 65529,
                    Health = 50, Exp = 10, Cash = 10, Level = 1,
                    AttackStrength = 5, Defense = 5, Dexterity = 5, FleeRate = 1,
                    ElementalResistance = new int[5],
                });
                campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 3, Enemies = [2] });
            }

            if (enemyTurnStart != 0)
            {
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 301, View = "enemy", RawWords = [1, 0, enemyTurnStart, 0, 0, 0, 0] });
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 302, View = "enemy", RawWords = [2, 0, 0, 0, 0, 0, 0] });
                campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 1, Enemies = [301, 0, 1] });
            }
            else if (enemyBattleEndScript > 0)
            {
                // Enemy object 301 -> EnemyId=1, ScriptOnBattleEnd = enemyBattleEndScript
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 301, View = "enemy", RawWords = [1, 0, 0, enemyBattleEndScript, 0, 0, 0] });
                campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 1, Enemies = [301] });
            }
            else
            {
                campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 1, Enemies = [1] });
            }

            // Player spell 201 -> MagicId=10 (FIRE effect 3, Wave=4, Sound=55)
            campaign.Magics.Add(new PalCampaignMagic
            {
                MagicId = 10, BaseDamage = 40, Elemental = 0, CostMp = 10,
                Type = (int)(tranceScript == 0 ? BattleMagicType.Normal : BattleMagicType.Trance), Sound = 55, Effect = 3, Speed = 0, Wave = 4,
            });
            if (includeSummonSpell203)
            {
                campaign.Magics.Add(new PalCampaignMagic
                {
                    MagicId = 12, BaseDamage = 50, Elemental = 0, CostMp = 10,
                    Type = (int)BattleMagicType.Summon, Sound = 77, Effect = 0, SummonEffect = 0, Speed = 0, Wave = 0,
                });
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 203, View = "magic", RawWords = [12, 0, 0, 0, 0, 0, 0x001A] });
            }
            if (battlefieldScreenWave > 0)
            {
                campaign.BattleFields.Add(new PalCampaignBattleField
                {
                    BattleFieldId = 0, ScreenWave = battlefieldScreenWave, MagicEffect = new int[5],
                });
            }
            // Enemy spell 202 -> MagicId=11 (FIRE effect 4, Sound=66)
            campaign.Magics.Add(new PalCampaignMagic
            {
                MagicId = 11, BaseDamage = 20, Elemental = 0, CostMp = 0,
                Type = (int)BattleMagicType.Normal, Sound = 66, Effect = 4, Speed = 0, Wave = 0,
            });

            campaign.Objects.Add(new PalCampaignObject { ObjectId = 101, View = "item", RawWords = [0, 50, 4, 0, 0, 0, 9] });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 201, View = "magic", RawWords = [10, 0, tranceScript, 0, 0, 0, tranceScript == 0 ? 10 : 2] });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 202, View = "magic", RawWords = [11, 0, 0, 0, 0, 0, 10] });
            campaign.WordsZhHans[36] = "P1";
            campaign.WordsZhHans[37] = "P2";
            campaign.WordsZhHans[101] = "Herb";
            campaign.WordsZhHans[201] = "SpellA";
            campaign.WordsZhHans[202] = "SpellB";
            if (victoryGrowth)
            {
                campaign.Roles[0].LevelUpMagicLevels = [2];
                campaign.Roles[0].LevelUpMagicIds = [202];
                campaign.WordsDat[30] = "Reward";
                campaign.WordsDat[9] = "Coins";
                campaign.WordsDat[10] = "$";
                campaign.WordsDat[32] = "Up";
                campaign.WordsDat[33] = "Learn";
                campaign.WordsDat[49] = "HP";
            }
            Save(campaign, "CampaignData/PalCampaignData.res");

            if (battlefieldFbps is { Count: > 0 })
            {
                var cutsceneManifest = new PalCutsceneManifest { FormatVersion = 1, BundleSha256 = FakeSha };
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
                Save(cutsceneManifest, "Cutscenes/PalCutsceneManifest.res");
                CutsceneManifestUri = RootUri + "/Cutscenes/PalCutsceneManifest.res";
            }

            if (fireEffectSpriteIds is { Length: > 0 })
            {
                FireSpritesDirUri = RootUri + "/FireEffects";
                foreach (int eid in fireEffectSpriteIds)
                    SaveSprite(eid, $"FireEffects/Sprites/{eid}.res", frameCount: 3);
            }

            if (includeEffectSprite60Frames)
            {
                EffectSpritesDirUri = RootUri + "/EffectSprite";
                SaveSprite(10, "EffectSprite/Sprites/10.res", frameCount: 60);
            }

            if (enemySpriteIds is not null)
            {
                EnemySpritesDirUri = RootUri + "/EnemySprites";
                Directory.CreateDirectory(ProjectSettings.GlobalizePath(EnemySpritesDirUri + "/Sprites"));
                foreach (int eid in enemySpriteIds)
                    SaveSprite(eid, $"EnemySprites/Sprites/{eid}.res", frameCount: 4);
            }

            if (fighterSpriteIds is not null)
            {
                FighterSpritesDirUri = RootUri + "/FighterSprites";
                Directory.CreateDirectory(ProjectSettings.GlobalizePath(FighterSpritesDirUri + "/Sprites"));
                foreach (int fid in fighterSpriteIds)
                    SaveSprite(fid, $"FighterSprites/Sprites/{fid}.res", frameCount: 12);
            }

            if (includeDialogueResources)
            {
                DialogueDirUri = RootUri + "/Dialogue/Dialogue";
                var lang = new PalDialogueLanguage
                {
                    FormatVersion = 1,
                    Language = "zh-Hans",
                    SourceIdentity = FakeSha,
                };
                var range = new PalDialogueMessageRange
                {
                    StartMessageId = 1,
                    EndMessageId = 1,
                };
                range.Entries.Add(new PalDialogueMessageEntry
                {
                    Kind = PalDialogueMessageEntry.EntryKind.Text,
                    Text = "Hi",
                });
                lang.Messages.Add(range);
                Save(lang, "Dialogue/Dialogue/Language.zh-Hans.res");

                var font = new PalDialogueFont { FormatVersion = 1, SourceIdentity = FakeSha };
                foreach (char ch in "Hi0123456789:/ ")
                {
                    font.Glyphs.Add(new PalDialogueGlyph
                    {
                        Codepoint = ch,
                        Width = 8,
                        Height = 16,
                        RowBytes = 1,
                        Bitmap = new byte[16],
                    });
                }
                Save(font, "Dialogue/Dialogue/Font.res");

                for (int p = 0; p < 3; p++)
                {
                    Save(new PalDialogueIndexedImage
                    {
                        SourceIdentity = FakeSha,
                        Width = 8,
                        Height = 8,
                        PaletteIndices = new byte[64],
                        Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
                    }, $"Dialogue/Dialogue/Prompt-{p:D2}.res");
                }
            }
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
            Save(tiles, $"Tiles/Tiles-{mapId}.res");
            const int cells = 16384;
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2, DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                Tiles = tiles, RawCells = new int[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.res");
        }

        private PalSprite SaveSprite(int spriteId, string rel, int frameCount)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = frameCount * 16, FrameCount = frameCount };
            for (int f = 0; f < frameCount; f++)
            {
                sprite.Frames.Add(new PalFrame
                {
                    Index = f,
                    SourceOffset = f * 16,
                    Width = 8,
                    Height = 8,
                    Indices = Enumerable.Repeat((byte)((f % 200) + 1), 64).ToArray(),
                    Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
                });
            }
            return Save(sprite, rel);
        }

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri, ResourceSaver.SaverFlags.Compress);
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
