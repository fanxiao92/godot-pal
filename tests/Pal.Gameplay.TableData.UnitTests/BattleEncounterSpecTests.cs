using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.battle;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class BattleEncounterSpecTests
{
    [Fact]
    public void ToBattleEncounterCatalog_CommittedOutputJson_ProjectsAllSixHooksLogicVsPresentationAndLootPools()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();

        BattleEncounterCatalogSpec catalog = db.ToBattleEncounterCatalog();

        Assert.Equal(3, catalog.Enemies.Count);
        Assert.Equal(3, catalog.LootPools.Count);
        Assert.Equal(2, catalog.Encounters.Count);

        // Verify immutable read-only dictionary/list wrappers
        Assert.False(catalog.Encounters is Dictionary<string, BattleEncounterSpec>);
        Assert.False(catalog.Enemies is Dictionary<string, BattleEnemySpec>);
        Assert.False(catalog.LootPools is Dictionary<string, LootPoolSpec>);

        // Verify Enemy DTO projection + formula values + res:// paths
        BattleEnemySpec chief = catalog.GetEnemy("enemy_bandit_chief");
        Assert.Equal("黑风寨主", db.ResolveText(chief.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal(EnemyRank.Boss, chief.Rank);
        Assert.Equal(5, chief.Level);
        Assert.Equal(375, chief.MaxHp);
        Assert.Equal(43, chief.Atk);
        Assert.Equal(450, chief.ExpReward);
        Assert.Equal(250, chief.GoldReward);
        Assert.Equal(["ability_firebolt", "ability_poison_strike", "ability_heal_pulse"], chief.AbilityIds);
        Assert.Equal("res://enemies/placeholder_chief.tres", chief.SpriteResPath);
        Assert.Equal("res://portraits/placeholder_chief_portrait.tres", chief.PortraitResPath);
        Assert.NotNull(chief.LootPool);
        Assert.Equal("loot_bandit_chief", chief.LootPool.LootPoolId);
        Assert.Equal(100, chief.LootPool.TotalWeight);
        Assert.Equal(2, chief.LootPool.RollCount);
        Assert.Equal(180, chief.LootPool.GuaranteedGold);

        // Verify direct single-encounter projection matches catalog entry
        BattleEncounterSpec bossEncounter = db.ToBattleEncounterSpec("encounter_bandit_chief_boss");
        Assert.Equal("encounter_bandit_chief_boss", bossEncounter.EncounterId);
        Assert.Equal("黑风寨首领战", db.ResolveText(bossEncounter.NameKey, TableDatabase.DefaultLanguage));
        Assert.False(bossEncounter.CanEscape);
        Assert.Equal(5, bossEncounter.RecommendedLevel);
        Assert.Equal("res://backdrops/placeholder_bandit_stronghold.tres", bossEncounter.BackdropResPath);
        Assert.Equal("cue.bgm.boss_theme", bossEncounter.BgmCueId);
        Assert.NotNull(bossEncounter.BonusLootPool);
        Assert.Equal("loot_bandit_chief", bossEncounter.BonusLootPool.LootPoolId);

        Assert.Equal(2, bossEncounter.Enemies.Count);
        Assert.Equal(0, bossEncounter.Enemies[0].SlotIndex);
        Assert.Equal("enemy_forest_bandit", bossEncounter.Enemies[0].Enemy.EnemyId);
        Assert.Equal(4, bossEncounter.Enemies[0].EffectiveLevel);
        Assert.Equal(1, bossEncounter.Enemies[1].SlotIndex);
        Assert.Equal("enemy_bandit_chief", bossEncounter.Enemies[1].Enemy.EnemyId);
        Assert.Equal(5, bossEncounter.Enemies[1].EffectiveLevel);

        // Verify ALL 6 deterministic hooks are present in bossEncounter
        EncounterHook[] allSixHooks =
        [
            EncounterHook.OnBattleStart,
            EncounterHook.OnRoundStart,
            EncounterHook.OnRoundEnd,
            EncounterHook.OnHpBelow,
            EncounterHook.OnBeforeAction,
            EncounterHook.OnUnitDefeated,
        ];
        foreach (EncounterHook hook in allSixHooks)
        {
            Assert.NotEmpty(bossEncounter.GetRulesForHook(hook));
        }

        // Hook 1: OnBattleStart (Once = true, 1 logic + 2 presentation actions)
        EncounterDirectorRuleSpec startRule = Assert.Single(bossEncounter.GetRulesForHook(EncounterHook.OnBattleStart));
        Assert.Equal("boss_opening_focus", startRule.RuleId);
        Assert.True(startRule.Once);
        Assert.Empty(startRule.Conditions);
        Assert.Equal(3, startRule.Actions.Count);
        var focusAction = Assert.IsType<ApplyEffectActionSpec>(startRule.Actions[0]);
        Assert.Equal(EncounterActionKind.Logic, focusAction.Kind);
        Assert.IsAssignableFrom<EncounterLogicActionSpec>(focusAction);
        Assert.Equal("effect_battle_focus", focusAction.EffectId);
        var roarAction = Assert.IsType<PlayCueActionSpec>(startRule.Actions[1]);
        Assert.Equal(EncounterActionKind.Presentation, roarAction.Kind);
        Assert.IsAssignableFrom<EncounterPresentationActionSpec>(roarAction);
        Assert.Equal("cue.encounter.boss_roar", roarAction.CueId);
        var startBanner = Assert.IsType<ShowBannerTextActionSpec>(startRule.Actions[2]);
        Assert.Equal(EncounterActionKind.Presentation, startBanner.Kind);
        Assert.Equal("黑风寨主冷笑拔刀，周身泛起凌厉战意！", db.ResolveText(startBanner.TextKey, TableDatabase.DefaultLanguage));
        Assert.Single(startRule.LogicActions);
        Assert.Equal(2, startRule.PresentationActions.Count);

        // Hook 2: OnRoundStart (2 pure state conditions, SpawnReinforcement + ShowBannerText)
        EncounterDirectorRuleSpec roundStartRule = Assert.Single(bossEncounter.GetRulesForHook(EncounterHook.OnRoundStart));
        Assert.True(roundStartRule.Once);
        Assert.Equal(2, roundStartRule.Conditions.Count);
        Assert.Equal(new RoundAtLeastConditionSpec(2), roundStartRule.Conditions[0]);
        Assert.Equal(new AliveEnemyCountAtMostConditionSpec(1), roundStartRule.Conditions[1]);
        Assert.Equal(new SpawnReinforcementActionSpec("enemy_venom_viper", 2), roundStartRule.LogicActions[0]);

        // Hook 3: OnRoundEnd (Once = false repeatable rule, UnitHasTagCondition)
        EncounterDirectorRuleSpec roundEndRule = Assert.Single(bossEncounter.GetRulesForHook(EncounterHook.OnRoundEnd));
        Assert.False(roundEndRule.Once);
        Assert.Equal(new UnitHasTagConditionSpec(EncounterTargetScope.BossUnit, "State.Boss.Enraged"), Assert.Single(roundEndRule.Conditions));
        Assert.Equal(new ApplyEffectActionSpec(EncounterTargetScope.AllAllies, "effect_poison_dot"), Assert.Single(roundEndRule.LogicActions));
        Assert.Equal(new PlayCueActionSpec("cue.combat.hit", EncounterTargetScope.AllAllies), Assert.Single(roundEndRule.PresentationActions));

        // Hook 4: OnHpBelow (HpRatioBelowCondition, GrantTag + QueueAbility + PlayCue + ShowBanner)
        EncounterDirectorRuleSpec hpBelowRule = Assert.Single(bossEncounter.GetRulesForHook(EncounterHook.OnHpBelow));
        Assert.True(hpBelowRule.Once);
        Assert.Equal(new HpRatioBelowConditionSpec("enemy_bandit_chief", 50), Assert.Single(hpBelowRule.Conditions));
        Assert.Equal(2, hpBelowRule.LogicActions.Count);
        Assert.Equal(new GrantTagActionSpec(EncounterTargetScope.BossUnit, "State.Boss.Enraged"), hpBelowRule.LogicActions[0]);
        Assert.Equal(new QueueAbilityActionSpec("enemy_bandit_chief", "ability_firebolt", EncounterTargetScope.AllAllies), hpBelowRule.LogicActions[1]);
        Assert.Equal(2, hpBelowRule.PresentationActions.Count);

        // Hook 5: OnBeforeAction (Once = false, ActionUsesAbilityCondition, presentation-only telegraph)
        EncounterDirectorRuleSpec beforeActionRule = Assert.Single(bossEncounter.GetRulesForHook(EncounterHook.OnBeforeAction));
        Assert.False(beforeActionRule.Once);
        Assert.Equal(new ActionUsesAbilityConditionSpec("ability_firebolt"), Assert.Single(beforeActionRule.Conditions));
        Assert.Empty(beforeActionRule.LogicActions);
        Assert.Single(beforeActionRule.PresentationActions);

        // Hook 6: OnUnitDefeated (TargetEnemyDefeatedCondition, GrantBonusItem + SwapBonusLootPool + ShowBanner)
        EncounterDirectorRuleSpec defeatedRule = Assert.Single(bossEncounter.GetRulesForHook(EncounterHook.OnUnitDefeated));
        Assert.True(defeatedRule.Once);
        Assert.Equal(new TargetEnemyDefeatedConditionSpec("enemy_bandit_chief"), Assert.Single(defeatedRule.Conditions));
        Assert.Equal(new GrantBonusItemActionSpec("item_bandit_emblem", 1), defeatedRule.LogicActions[0]);
        Assert.Equal(new SwapBonusLootPoolActionSpec("loot_bandit_chief"), defeatedRule.LogicActions[1]);
        Assert.Single(defeatedRule.PresentationActions);

        // Fail-closed missing lookups
        Assert.Throws<KeyNotFoundException>(() => catalog.GetEncounter("missing_encounter"));
        Assert.Throws<KeyNotFoundException>(() => catalog.GetEnemy("missing_enemy"));
        Assert.Throws<KeyNotFoundException>(() => catalog.GetLootPool("missing_pool"));
        Assert.Throws<KeyNotFoundException>(() => db.ToBattleEncounterSpec("missing_encounter"));
    }

    [Fact]
    public void ToBattleEncounterCatalog_InMemoryDelegate_SortsRulesByPriorityDescendingAndPreservesOrderOnTie()
    {
        TableDatabase db = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_priority_test",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "bgm_cue_id": "cue.bgm",
                "bonus_loot_pool_id": "pool_a",
                "enemies": [
                  {"slot_index": 2, "enemy_id": "enemy_a", "level_override": null},
                  {"slot_index": 0, "enemy_id": "enemy_a", "level_override": 3}
                ],
                "director_rules": [
                  {
                    "rule_id": "low_prio",
                    "hook": 0,
                    "priority": 1,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                  },
                  {
                    "rule_id": "high_prio_first",
                    "hook": 0,
                    "priority": 10,
                    "once": false,
                    "conditions": [],
                    "actions": [{"$type": "GrantTagAction", "target_scope": 0, "tag_id": "State.Ready"}]
                  },
                  {
                    "rule_id": "high_prio_second",
                    "hook": 0,
                    "priority": 10,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "PlayCueAction", "cue_id": "cue.bgm", "target_scope": 1}]
                  }
                ]
              }
            ]
            """);

        BattleEncounterSpec spec = db.ToBattleEncounterSpec("enc_priority_test");

        // Enemy placements ordered deterministically by slot_index ascending
        Assert.Equal([0, 2], spec.Enemies.Select(e => e.SlotIndex).ToArray());
        Assert.Equal(3, spec.Enemies[0].EffectiveLevel);
        Assert.Equal(2, spec.Enemies[1].EffectiveLevel);

        // Hook rules ordered by priority desc, preserving original order on ties
        IReadOnlyList<EncounterDirectorRuleSpec> startRules = spec.GetRulesForHook(EncounterHook.OnBattleStart);
        Assert.Equal(["high_prio_first", "high_prio_second", "low_prio"], startRules.Select(r => r.RuleId).ToArray());
        Assert.Empty(spec.GetRulesForHook(EncounterHook.OnRoundEnd));
    }

    [Fact]
    public void ToBattleEncounterCatalog_DomainInvalidInputs_FailClosedWithDiagnostics()
    {
        // 1. Duplicate slot_index in encounter enemies
        TableDatabase dupSlotDb = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_dup_slot",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [
                  {"slot_index": 0, "enemy_id": "enemy_a"},
                  {"slot_index": 0, "enemy_id": "enemy_a"}
                ],
                "director_rules": []
              }
            ]
            """);
        var dupSlotEx = Assert.Throws<TableDataLoadException>(() => dupSlotDb.ToBattleEncounterCatalog());
        Assert.Contains("enc_dup_slot", dupSlotEx.Message, StringComparison.Ordinal);
        Assert.Contains("slot_index", dupSlotEx.Message, StringComparison.Ordinal);

        // 2. Empty enemies list in encounter
        TableDatabase emptyEnemiesDb = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_no_enemies",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [],
                "director_rules": []
              }
            ]
            """);
        var emptyEnemiesEx = Assert.Throws<TableDataLoadException>(() => emptyEnemiesDb.ToBattleEncounterCatalog());
        Assert.Contains("enc_no_enemies", emptyEnemiesEx.Message, StringComparison.Ordinal);

        // 3. Duplicate rule_id within an encounter
        TableDatabase dupRuleDb = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_dup_rule",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                "director_rules": [
                  {"rule_id": "r1", "hook": 0, "priority": 0, "once": true, "conditions": [], "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]},
                  {"rule_id": "r1", "hook": 1, "priority": 0, "once": true, "conditions": [], "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]}
                ]
              }
            ]
            """);
        var dupRuleEx = Assert.Throws<TableDataLoadException>(() => dupRuleDb.ToBattleEncounterCatalog());
        Assert.Contains("r1", dupRuleEx.Message, StringComparison.Ordinal);

        // 4. Rule with empty actions list
        TableDatabase emptyActionsDb = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_empty_actions",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                "director_rules": [
                  {"rule_id": "r_empty", "hook": 0, "priority": 0, "once": true, "conditions": [], "actions": []}
                ]
              }
            ]
            """);
        var emptyActionsEx = Assert.Throws<TableDataLoadException>(() => emptyActionsDb.ToBattleEncounterCatalog());
        Assert.Contains("r_empty", emptyActionsEx.Message, StringComparison.Ordinal);
        Assert.Contains("actions", emptyActionsEx.Message, StringComparison.Ordinal);

        // 5. Broken EffectId inside EncounterDirector polymorphic ApplyEffectAction
        TableDatabase badEffectActionDb = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_bad_action_effect",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                "director_rules": [
                  {
                    "rule_id": "r_bad_eff",
                    "hook": 0,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "ApplyEffectAction", "target_scope": 0, "effect_id": "effect_missing"}]
                  }
                ]
              }
            ]
            """);
        var badEffectEx = Assert.Throws<TableDataLoadException>(() => badEffectActionDb.ToBattleEncounterCatalog());
        Assert.Contains("effect_missing", badEffectEx.Message, StringComparison.Ordinal);

        // 6. Broken TagId inside EncounterDirector polymorphic UnitHasTagCondition
        TableDatabase badCondTagDb = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_bad_cond_tag",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                "director_rules": [
                  {
                    "rule_id": "r_bad_tag",
                    "hook": 2,
                    "priority": 0,
                    "once": false,
                    "conditions": [{"$type": "UnitHasTagCondition", "target_scope": 4, "tag_id": "State.Missing"}],
                    "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                  }
                ]
              }
            ]
            """);
        var badCondTagEx = Assert.Throws<TableDataLoadException>(() => badCondTagDb.ToBattleEncounterCatalog());
        Assert.Contains("State.Missing", badCondTagEx.Message, StringComparison.Ordinal);

        // 7. Invalid LootPool min_quantity > max_quantity fails closed during load
        Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(
            lootPoolsJson: """
            [
              {
                "id": "pool_bad_qty",
                "name_key": "t.pool",
                "roll_count": 1,
                "guaranteed_gold": 10,
                "entries": [{"item_id": "item_a", "weight": 10, "min_quantity": 3, "max_quantity": 1}]
              }
            ]
            """));

        // 8. Enemy with unresolved ability_id fails closed
        TableDatabase badEnemyAbilityDb = LoadValidInMemoryBattleTables(
            enemiesJson: """
            [
              {
                "id": "enemy_a",
                "name_key": "t.enemy",
                "rank": 1,
                "level": 2,
                "attribute_set_id": "default",
                "max_hp": 100,
                "max_mp": 20,
                "atk": 15,
                "def": 8,
                "spd": 10,
                "exp_reward": 20,
                "gold_reward": 10,
                "ability_ids": ["ability_missing"],
                "loot_pool_id": "pool_a",
                "hit_cue_id": "cue.bgm",
                "sprite_path": "enemies/a.tres",
                "portrait_path": "portraits/a.tres"
              }
            ]
            """);
        var badEnemyAbilityEx = Assert.Throws<TableDataLoadException>(() => badEnemyAbilityDb.ToBattleEncounterCatalog());
        Assert.Contains("ability_missing", badEnemyAbilityEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToBattleEncounterCatalog_LootPoolWeightIntOverflowAndSchemaUpperBounds_FailClosed()
    {
        // 1. Loot pool totalWeight Int32 overflow wraps OverflowException into TableDataLoadException
        Tables rawTables = BuildRawBattleTables();
        LootPoolRow pool = rawTables.TbLootPool.Get("pool_a");
        LootDropEntry maxWeightEntry = new(TableDataTestFixtures.ParseJson("""{"item_id":"item_a","weight":10000,"min_quantity":1,"max_quantity":1}"""));
        maxWeightEntry.ResolveRef(rawTables);
        pool.Entries.Clear();
        // 214,749 * 10,000 = 2,147,490,000 > int.MaxValue (2,147,483,647) while every entry satisfies [1, 10000]
        for (int i = 0; i < 214_749; i++)
        {
            pool.Entries.Add(maxWeightEntry);
        }

        var overflowEx = Assert.Throws<TableDataLoadException>(() => BattleEncounterMapper.ToSpec(rawTables));
        Assert.IsType<OverflowException>(overflowEx.InnerException);
        Assert.Contains("pool_a", overflowEx.Message, StringComparison.Ordinal);

        // 2. Loot pool weight > 10000
        var badWeightEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(
            lootPoolsJson: """
            [
              {
                "id": "pool_a",
                "name_key": "t.pool",
                "roll_count": 1,
                "guaranteed_gold": 10,
                "entries": [{"item_id": "item_a", "weight": 10001, "min_quantity": 1, "max_quantity": 1}]
              }
            ]
            """));
        Assert.Contains("weight", badWeightEx.Message, StringComparison.Ordinal);

        // 3. Loot pool roll_count > 10
        var badRollEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(
            lootPoolsJson: """
            [
              {
                "id": "pool_a",
                "name_key": "t.pool",
                "roll_count": 11,
                "guaranteed_gold": 10,
                "entries": [{"item_id": "item_a", "weight": 10, "min_quantity": 1, "max_quantity": 1}]
              }
            ]
            """));
        Assert.Contains("roll_count", badRollEx.Message, StringComparison.Ordinal);

        // 4. Encounter recommended_level > 99
        var badRecLevelEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_bad_level",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 100,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                "director_rules": []
              }
            ]
            """));
        Assert.Contains("recommended_level", badRecLevelEx.Message, StringComparison.Ordinal);

        // 5. Director rule priority > 100 and AliveEnemyCountAtMost > 16
        var badRulePrioEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_bad_prio",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                "director_rules": [
                  {"rule_id": "r1", "hook": 0, "priority": 101, "once": true, "conditions": [], "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]}
                ]
              }
            ]
            """));
        Assert.Contains("priority", badRulePrioEx.Message, StringComparison.Ordinal);

        var badAliveEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_bad_alive",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                "director_rules": [
                  {
                    "rule_id": "r1",
                    "hook": 0,
                    "priority": 0,
                    "once": true,
                    "conditions": [{"$type": "AliveEnemyCountAtMostCondition", "max_alive_enemies": 17}],
                    "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                  }
                ]
              }
            ]
            """));
        Assert.Contains("max_alive_enemies", badAliveEx.Message, StringComparison.Ordinal);
    }

    private const string DefaultBattleTexts = """
    [
      {"key":"t.tag","zh_cn":"标签"},
      {"key":"t.cue","zh_cn":"提示"},
      {"key":"t.attr","zh_cn":"属性"},
      {"key":"t.set","zh_cn":"属性集"},
      {"key":"t.eff","zh_cn":"效果"},
      {"key":"t.ab","zh_cn":"能力"},
      {"key":"t.cat","zh_cn":"分类"},
      {"key":"t.item","zh_cn":"物品"},
      {"key":"t.pool","zh_cn":"掉落池"},
      {"key":"t.enemy","zh_cn":"敌人"},
      {"key":"t.enc","zh_cn":"遭遇"},
      {"key":"t.banner","zh_cn":"战斗横幅"}
    ]
    """;

    private const string DefaultBattleTags = """[{"id":"State.Ready","name_key":"t.tag"}]""";
    private const string DefaultBattleCues = """[{"id":"cue.bgm","name_key":"t.cue","asset_path":"cues/bgm.tres"}]""";
    private const string DefaultBattleAttrs = """[{"id":"HP","name_key":"t.attr","default_base_value":100,"min_value":0,"max_value":999,"clamp_base_value":true,"icon_path":"icons/a.tres"}]""";
    private const string DefaultBattleSets = """[{"id":"default","name_key":"t.set","attribute_ids":["HP"]}]""";
    private const string DefaultBattleEffects = """
    [
      {
        "id": "effect_a",
        "name_key": "t.eff",
        "duration_policy": 0,
        "effect_tags": [],
        "instant_changes": [{"attribute_id":"HP","operation":0,"magnitude":{"$type":"ConstantMagnitude","value":-10}}],
        "modifiers": [],
        "granted_tags": [],
        "stacking_policy": 0,
        "icon_path": "icons/a.tres"
      }
    ]
    """;
    private const string DefaultBattleAbilities = """
    [
      {
        "id": "ability_a",
        "name_key": "t.ab",
        "desc_key": "t.ab",
        "icon_path": "icons/a.tres",
        "flags": 4,
        "activation_match_mode": 0,
        "required_tags": [],
        "blocked_tags": [],
        "cost_attribute_id": null,
        "cost_amount": 0,
        "cooldown_effect_id": null,
        "self_effect_ids": [],
        "target_effect_ids": ["effect_a"]
      }
    ]
    """;
    private const string DefaultBattleCategories = """[{"id":"cat_a","name_key":"t.cat","default_max_stack":99}]""";
    private const string DefaultBattleItems = """
    [
      {
        "id": "item_a",
        "name_key": "t.item",
        "desc_key": "t.item",
        "category_id": "cat_a",
        "rarity": 1,
        "flags": 3,
        "max_stack": 99,
        "buy_price": 10,
        "sell_price": 5,
        "icon_path": "icons/a.tres",
        "use_effect_id": null
      }
    ]
    """;
    private const string DefaultBattleLootPools = """
    [
      {
        "id": "pool_a",
        "name_key": "t.pool",
        "roll_count": 1,
        "guaranteed_gold": 25,
        "entries": [{"item_id": "item_a", "weight": 100, "min_quantity": 1, "max_quantity": 2}]
      }
    ]
    """;
    private const string DefaultBattleEnemies = """
    [
      {
        "id": "enemy_a",
        "name_key": "t.enemy",
        "rank": 1,
        "level": 2,
        "attribute_set_id": "default",
        "max_hp": 100,
        "max_mp": 20,
        "atk": 15,
        "def": 8,
        "spd": 10,
        "exp_reward": 20,
        "gold_reward": 10,
        "ability_ids": ["ability_a"],
        "loot_pool_id": "pool_a",
        "hit_cue_id": "cue.bgm",
        "sprite_path": "enemies/a.tres",
        "portrait_path": "portraits/a.tres"
      }
    ]
    """;
    private const string DefaultBattleEncounters = """
    [
      {
        "id": "enc_a",
        "name_key": "t.enc",
        "desc_key": "t.enc",
        "can_escape": true,
        "recommended_level": 1,
        "backdrop_path": "backdrops/b.tres",
        "bgm_cue_id": "cue.bgm",
        "bonus_loot_pool_id": "pool_a",
        "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
        "director_rules": []
      }
    ]
    """;

    private static TableDatabase LoadValidInMemoryBattleTables(
        string? lootPoolsJson = null,
        string? enemiesJson = null,
        string? encountersJson = null) =>
        TableDataTestFixtures.LoadInMemory(
            textsJson: DefaultBattleTexts,
            tagsJson: DefaultBattleTags,
            cuesJson: DefaultBattleCues,
            attributesJson: DefaultBattleAttrs,
            attributeSetsJson: DefaultBattleSets,
            effectsJson: DefaultBattleEffects,
            abilitiesJson: DefaultBattleAbilities,
            itemCategoriesJson: DefaultBattleCategories,
            itemsJson: DefaultBattleItems,
            lootPoolsJson: lootPoolsJson ?? DefaultBattleLootPools,
            enemiesJson: enemiesJson ?? DefaultBattleEnemies,
            encountersJson: encountersJson ?? DefaultBattleEncounters);

    private static Tables BuildRawBattleTables(
        string? lootPoolsJson = null,
        string? enemiesJson = null,
        string? encountersJson = null) =>
        TableDataTestFixtures.BuildRawTables(
            textsJson: DefaultBattleTexts,
            tagsJson: DefaultBattleTags,
            cuesJson: DefaultBattleCues,
            attributesJson: DefaultBattleAttrs,
            attributeSetsJson: DefaultBattleSets,
            effectsJson: DefaultBattleEffects,
            abilitiesJson: DefaultBattleAbilities,
            itemCategoriesJson: DefaultBattleCategories,
            itemsJson: DefaultBattleItems,
            lootPoolsJson: lootPoolsJson ?? DefaultBattleLootPools,
            enemiesJson: enemiesJson ?? DefaultBattleEnemies,
            encountersJson: encountersJson ?? DefaultBattleEncounters);
}
