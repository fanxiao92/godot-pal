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

        Assert.Equal(4, catalog.AiPolicies.Count);
        Assert.Equal(3, catalog.Enemies.Count);
        Assert.Equal(3, catalog.LootPools.Count);
        Assert.Equal(3, catalog.Encounters.Count);

        // Verify immutable read-only dictionary/list wrappers
        Assert.False(catalog.AiPolicies is Dictionary<string, AiPolicySpec>);
        Assert.False(catalog.Encounters is Dictionary<string, BattleEncounterSpec>);
        Assert.False(catalog.Enemies is Dictionary<string, BattleEnemySpec>);
        Assert.False(catalog.LootPools is Dictionary<string, LootPoolSpec>);

        // Verify AI Policy table projection & text resolution
        AiPolicySpec chiefPolicy = catalog.GetAiPolicy("ai_boss_chieftain");
        Assert.Equal("首领脚本策略", db.ResolveText(chiefPolicy.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal(AiArchetype.BossScripted, chiefPolicy.Archetype);
        Assert.Equal(AiTargetPreference.HighestThreat, chiefPolicy.TargetPreference);

        AiPolicySpec overridePolicy = catalog.GetAiPolicy("ai_priority_tactician");
        Assert.Equal("优先规则策略", db.ResolveText(overridePolicy.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal(AiArchetype.PriorityRule, overridePolicy.Archetype);
        Assert.Equal(AiTargetPreference.HighestThreat, overridePolicy.TargetPreference);

        // Verify Enemy DTO projection + formula values + res:// paths + default AI policy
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
        Assert.Equal(chiefPolicy, chief.DefaultAiPolicy);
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
        Assert.False(bossEncounter.BattlefieldRuleTags is List<string>);
        Assert.Equal(["Battle.Rule.NoEscape", "Battle.Rule.BossEncounter"], bossEncounter.BattlefieldRuleTags);

        Assert.False(bossEncounter.Waves is List<EncounterWaveSpec>);
        EncounterWaveSpec bossWave0 = Assert.Single(bossEncounter.Waves);
        Assert.Equal(0, bossWave0.WaveIndex);
        Assert.Null(bossWave0.IntroBannerTextKey);
        Assert.Null(bossWave0.IntroCueId);
        Assert.False(bossWave0.Enemies is List<EncounterEnemyPlacementSpec>);
        Assert.Equal(2, bossWave0.Enemies.Count);
        Assert.Equal(0, bossWave0.Enemies[0].SlotIndex);
        Assert.Equal("enemy_forest_bandit", bossWave0.Enemies[0].Enemy.EnemyId);
        Assert.Equal(4, bossWave0.Enemies[0].EffectiveLevel);
        Assert.Equal(overridePolicy, bossWave0.Enemies[0].EffectiveAiPolicy);
        Assert.Equal(1, bossWave0.Enemies[1].SlotIndex);
        Assert.Equal("enemy_bandit_chief", bossWave0.Enemies[1].Enemy.EnemyId);
        Assert.Equal(5, bossWave0.Enemies[1].EffectiveLevel);
        Assert.Equal(chiefPolicy, bossWave0.Enemies[1].EffectiveAiPolicy);

        // Verify forest ambush migrated into wave 0 with inherited default AI policies
        BattleEncounterSpec ambushEncounter = catalog.GetEncounter("encounter_forest_ambush");
        Assert.True(ambushEncounter.CanEscape);
        Assert.Empty(ambushEncounter.BattlefieldRuleTags);
        EncounterWaveSpec ambushWave0 = Assert.Single(ambushEncounter.Waves);
        Assert.Equal(0, ambushWave0.WaveIndex);
        Assert.Equal(2, ambushWave0.Enemies.Count);
        Assert.Equal(catalog.GetAiPolicy("ai_basic_raider"), ambushWave0.Enemies[0].EffectiveAiPolicy);
        Assert.Equal(catalog.GetAiPolicy("ai_weighted_striker"), ambushWave0.Enemies[1].EffectiveAiPolicy);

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
        Assert.Throws<KeyNotFoundException>(() => catalog.GetAiPolicy("missing_ai_policy"));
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
                "battlefield_rule_tags": [],
                "waves": [
                  {
                    "wave_index": 0,
                    "enemies": [
                      {"slot_index": 2, "enemy_id": "enemy_a", "level_override": null},
                      {"slot_index": 0, "enemy_id": "enemy_a", "level_override": 3, "ai_policy_override_id": "ai_b"}
                    ]
                  }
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

        // Enemy placements inside wave 0 ordered deterministically by slot_index ascending
        EncounterWaveSpec wave0 = Assert.Single(spec.Waves);
        Assert.Equal([0, 2], wave0.Enemies.Select(e => e.SlotIndex).ToArray());
        Assert.Equal(3, wave0.Enemies[0].EffectiveLevel);
        Assert.Equal("ai_b", wave0.Enemies[0].EffectiveAiPolicy.PolicyId);
        Assert.Equal(2, wave0.Enemies[1].EffectiveLevel);
        Assert.Equal("ai_a", wave0.Enemies[1].EffectiveAiPolicy.PolicyId);

        // Hook rules ordered by priority desc, preserving original order on ties
        IReadOnlyList<EncounterDirectorRuleSpec> startRules = spec.GetRulesForHook(EncounterHook.OnBattleStart);
        Assert.Equal(["high_prio_first", "high_prio_second", "low_prio"], startRules.Select(r => r.RuleId).ToArray());
        Assert.Empty(spec.GetRulesForHook(EncounterHook.OnRoundEnd));
    }

    [Fact]
    public void ToBattleEncounterCatalog_DomainInvalidInputs_FailClosedWithDiagnostics()
    {
        // 1. Duplicate slot_index in encounter wave enemies (fails at both load and mapper)
        const string dupSlotEncountersJson = """
            [
              {
                "id": "enc_dup_slot",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [
                  {
                    "wave_index": 0,
                    "enemies": [
                      {"slot_index": 0, "enemy_id": "enemy_a"},
                      {"slot_index": 0, "enemy_id": "enemy_a"}
                    ]
                  }
                ],
                "director_rules": []
              }
            ]
            """;
        var dupSlotLoadEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(encountersJson: dupSlotEncountersJson));
        Assert.Contains("enc_dup_slot", dupSlotLoadEx.Message, StringComparison.Ordinal);
        Assert.Contains("slot_index", dupSlotLoadEx.Message, StringComparison.Ordinal);
        var dupSlotMapEx = Assert.Throws<TableDataLoadException>(() => BattleEncounterMapper.ToSpec(BuildRawBattleTables(encountersJson: dupSlotEncountersJson)));
        Assert.Contains("enc_dup_slot", dupSlotMapEx.Message, StringComparison.Ordinal);
        Assert.Contains("slot_index", dupSlotMapEx.Message, StringComparison.Ordinal);

        // 2. Empty enemies list in encounter wave (fails at both load and mapper)
        const string emptyEnemiesEncountersJson = """
            [
              {
                "id": "enc_no_enemies",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [
                  {
                    "wave_index": 0,
                    "enemies": []
                  }
                ],
                "director_rules": []
              }
            ]
            """;
        var emptyEnemiesLoadEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(encountersJson: emptyEnemiesEncountersJson));
        Assert.Contains("enc_no_enemies", emptyEnemiesLoadEx.Message, StringComparison.Ordinal);
        Assert.Contains("waves[0].enemies", emptyEnemiesLoadEx.Message, StringComparison.Ordinal);
        var emptyEnemiesMapEx = Assert.Throws<TableDataLoadException>(() => BattleEncounterMapper.ToSpec(BuildRawBattleTables(encountersJson: emptyEnemiesEncountersJson)));
        Assert.Contains("enc_no_enemies", emptyEnemiesMapEx.Message, StringComparison.Ordinal);

        // 3. Duplicate rule_id within an encounter (fails symmetrically at both load and mapper)
        AssertLoadAndMapFail(
            expectedTokens: ["r1"],
            encountersJson: """
            [
              {
                "id": "enc_dup_rule",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {"rule_id": "r1", "hook": 0, "priority": 0, "once": true, "conditions": [], "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]},
                  {"rule_id": "r1", "hook": 1, "priority": 0, "once": true, "conditions": [], "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]}
                ]
              }
            ]
            """);

        // 4. Rule with empty actions list (fails symmetrically at both load and mapper)
        AssertLoadAndMapFail(
            expectedTokens: ["r_empty", "actions"],
            encountersJson: """
            [
              {
                "id": "enc_empty_actions",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {"rule_id": "r_empty", "hook": 0, "priority": 0, "once": true, "conditions": [], "actions": []}
                ]
              }
            ]
            """);

        // 5. Broken EffectId inside EncounterDirector polymorphic ApplyEffectAction (fails symmetrically at both load and mapper)
        AssertLoadAndMapFail(
            expectedTokens: ["effect_missing"],
            encountersJson: """
            [
              {
                "id": "enc_bad_action_effect",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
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

        // 6. Broken TagId inside EncounterDirector polymorphic UnitHasTagCondition (fails symmetrically at both load and mapper)
        AssertLoadAndMapFail(
            expectedTokens: ["State.Missing"],
            encountersJson: """
            [
              {
                "id": "enc_bad_cond_tag",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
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
                "portrait_path": "portraits/a.tres",
                "default_ai_policy_id": "ai_a"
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
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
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
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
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
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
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

    [Fact]
    public void ToBattleEncounterCatalog_MultiWaveEncounter_ProjectsWavesRuleTagsOptionalIntrosAndAiOverrides()
    {
        TableDatabase db = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_multi_wave",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": false,
                "recommended_level": 4,
                "backdrop_path": "backdrops/b.tres",
                "bgm_cue_id": "cue.bgm",
                "bonus_loot_pool_id": "pool_a",
                "battlefield_rule_tags": ["Battle.Rule.NoEscape", "Battle.Rule.NoItem"],
                "waves": [
                  {
                    "wave_index": 0,
                    "enemies": [
                      {"slot_index": 4, "enemy_id": "enemy_a", "level_override": null, "ai_policy_override_id": null},
                      {"slot_index": 0, "enemy_id": "enemy_a", "level_override": 5, "ai_policy_override_id": "ai_b"}
                    ],
                    "intro_banner_text_key": "t.banner",
                    "intro_cue_id": "cue.bgm"
                  },
                  {
                    "wave_index": 1,
                    "enemies": [
                      {"slot_index": 0, "enemy_id": "enemy_a", "level_override": 6}
                    ]
                  }
                ],
                "director_rules": []
              }
            ]
            """);

        BattleEncounterCatalogSpec catalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec enc = catalog.GetEncounter("enc_multi_wave");

        Assert.Equal(["Battle.Rule.NoEscape", "Battle.Rule.NoItem"], enc.BattlefieldRuleTags);
        Assert.Equal(2, enc.Waves.Count);

        // Wave 0: sorted by slot_index ascending, optional intro fields populated, slot 0 overridden, slot 4 inherited
        EncounterWaveSpec wave0 = enc.Waves[0];
        Assert.Equal(0, wave0.WaveIndex);
        Assert.Equal("t.banner", wave0.IntroBannerTextKey);
        Assert.Equal("cue.bgm", wave0.IntroCueId);
        Assert.Equal([0, 4], wave0.Enemies.Select(e => e.SlotIndex).ToArray());
        Assert.Equal(5, wave0.Enemies[0].EffectiveLevel);
        Assert.Equal(catalog.GetAiPolicy("ai_b"), wave0.Enemies[0].EffectiveAiPolicy);
        Assert.Equal(catalog.GetAiPolicy("ai_a"), wave0.Enemies[0].Enemy.DefaultAiPolicy);
        Assert.Equal(2, wave0.Enemies[1].EffectiveLevel);
        Assert.Equal(catalog.GetAiPolicy("ai_a"), wave0.Enemies[1].EffectiveAiPolicy);

        // Wave 1: same slot_index 0 allowed across distinct waves, optional intros null, inherited default AI policy
        EncounterWaveSpec wave1 = enc.Waves[1];
        Assert.Equal(1, wave1.WaveIndex);
        Assert.Null(wave1.IntroBannerTextKey);
        Assert.Null(wave1.IntroCueId);
        EncounterEnemyPlacementSpec wave1Slot0 = Assert.Single(wave1.Enemies);
        Assert.Equal(0, wave1Slot0.SlotIndex);
        Assert.Equal(6, wave1Slot0.EffectiveLevel);
        Assert.Equal(catalog.GetAiPolicy("ai_a"), wave1Slot0.EffectiveAiPolicy);

        // Max boundary: exactly 10 waves (0..9) is valid
        string tenWavesJson = string.Join(
            ",",
            Enumerable.Range(0, 10).Select(i => $$"""{"wave_index": {{i}}, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}"""));
        TableDatabase tenWaveDb = LoadValidInMemoryBattleTables(
            encountersJson: $$"""
            [
              {
                "id": "enc_ten_waves",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": ["Battle.Rule.NoItem"],
                "waves": [{{tenWavesJson}}],
                "director_rules": []
              }
            ]
            """);
        BattleEncounterSpec tenWaveSpec = tenWaveDb.ToBattleEncounterSpec("enc_ten_waves");
        Assert.Equal(10, tenWaveSpec.Waves.Count);
        Assert.Equal(Enumerable.Range(0, 10).ToArray(), tenWaveSpec.Waves.Select(w => w.WaveIndex).ToArray());
    }

    [Fact]
    public void ToBattleEncounterCatalog_InvalidWaves_FailClosedAtLoadAndMapping()
    {
        // 1. Zero waves
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_zero_waves",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_zero_waves", "waves"]);

        // 2. More than 10 waves (11 waves)
        string elevenWavesJson = string.Join(
            ",",
            Enumerable.Range(0, 11).Select(i => $$"""{"wave_index": {{Math.Min(i, 9)}}, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}"""));
        AssertLoadAndMapFail(
            encountersJson: $$"""
            [
              {
                "id": "enc_eleven_waves",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{{elevenWavesJson}}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_eleven_waves", "waves", "11"]);

        // 3. Wave index not starting at 0
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_wave_starts_at_1",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 1, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_wave_starts_at_1", "waves[0].wave_index"]);

        // 4. Non-contiguous wave_index gap (0, 2)
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_wave_gap",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [
                  {"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]},
                  {"wave_index": 2, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}
                ],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_wave_gap", "waves[1].wave_index"]);

        // 5. Duplicate wave_index (0, 0)
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_dup_wave",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [
                  {"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]},
                  {"wave_index": 0, "enemies": [{"slot_index": 1, "enemy_id": "enemy_a"}]}
                ],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_dup_wave", "duplicate wave_index"]);

        // 6. Out-of-range wave_index (-1 and 10)
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_neg_wave",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": -1, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_neg_wave", "wave_index"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_hi_wave",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 10, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_hi_wave", "wave_index"]);

        // 7. Out-of-range slot_index (< 0 and > 5)
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_neg_slot",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": -1, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_neg_slot", "waves[0].enemies[0].slot_index"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_hi_slot",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 6, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_hi_slot", "waves[0].enemies[0].slot_index"]);

        // 8. Unresolved optional wave intro_banner_text_key and intro_cue_id
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_bad_wave_banner",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}], "intro_banner_text_key": "t.missing_banner"}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_bad_wave_banner", "waves[0].intro_banner_text_key", "t.missing_banner"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_bad_wave_cue",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}], "intro_cue_id": "cue.missing_intro"}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_bad_wave_cue", "waves[0].intro_cue_id", "cue.missing_intro"]);
    }

    [Fact]
    public void ToBattleEncounterCatalog_InvalidBattlefieldRuleTagsAndEscapeContradiction_FailClosed()
    {
        // 1. Unresolved tag in battlefield_rule_tags
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_missing_rule_tag",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": false,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": ["Battle.Rule.Missing"],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_missing_rule_tag", "battlefield_rule_tags[0]", "Battle.Rule.Missing"]);

        // 2. Non-Battle.Rule.* prefix tag
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_bad_prefix_tag",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": false,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": ["State.Ready"],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_bad_prefix_tag", "battlefield_rule_tags[0]", "Battle.Rule."]);

        // 3. Bare "Battle.Rule." prefix with empty suffix
        AssertLoadAndMapFail(
            tagsJson: """
            [
              {"id":"State.Ready","name_key":"t.tag"},
              {"id":"Battle.Rule.","name_key":"t.tag"}
            ]
            """,
            encountersJson: """
            [
              {
                "id": "enc_bare_prefix_tag",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": false,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": ["Battle.Rule."],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_bare_prefix_tag", "battlefield_rule_tags[0]", "Battle.Rule."]);

        // 4. Duplicate tag in battlefield_rule_tags
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_dup_rule_tag",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": false,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": ["Battle.Rule.NoItem", "Battle.Rule.NoItem"],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_dup_rule_tag", "battlefield_rule_tags", "duplicate", "Battle.Rule.NoItem"]);

        // 5. Contradiction: can_escape == true with Battle.Rule.NoEscape
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_escape_conflict",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": ["Battle.Rule.NoEscape"],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["enc_escape_conflict", "can_escape", "Battle.Rule.NoEscape"]);
    }

    [Fact]
    public void ToBattleEncounterCatalog_InvalidAiPoliciesEnumsAndReferences_FailClosed()
    {
        // 1. Undefined AiArchetype enum value
        AssertLoadAndMapFail(
            aiPoliciesJson: """
            [
              {"id": "ai_a", "name_key": "t.ai", "archetype": 99, "target_preference": 0}
            ]
            """,
            expectedTokens: ["battle.TbAiPolicy['ai_a'].archetype", "99"]);

        // 2. Undefined AiTargetPreference enum value
        AssertLoadAndMapFail(
            aiPoliciesJson: """
            [
              {"id": "ai_a", "name_key": "t.ai", "archetype": 0, "target_preference": 99}
            ]
            """,
            expectedTokens: ["battle.TbAiPolicy['ai_a'].target_preference", "99"]);

        // 3. Unresolved AiPolicy name_key
        AssertLoadAndMapFail(
            aiPoliciesJson: """
            [
              {"id": "ai_a", "name_key": "t.missing_ai_name", "archetype": 0, "target_preference": 0}
            ]
            """,
            expectedTokens: ["battle.TbAiPolicy['ai_a'].name_key", "t.missing_ai_name"]);

        // 4. Blank AiPolicy id
        AssertLoadAndMapFail(
            aiPoliciesJson: """
            [
              {"id": " ", "name_key": "t.ai", "archetype": 0, "target_preference": 0}
            ]
            """,
            expectedTokens: ["battle.TbAiPolicy", "empty or whitespace id"]);

        // 5. Enemy referencing non-existent default_ai_policy_id
        AssertLoadAndMapFail(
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
                "ability_ids": ["ability_a"],
                "loot_pool_id": "pool_a",
                "hit_cue_id": "cue.bgm",
                "sprite_path": "enemies/a.tres",
                "portrait_path": "portraits/a.tres",
                "default_ai_policy_id": "ai_missing_default"
              }
            ]
            """,
            expectedTokens: ["battle.TbEnemy['enemy_a'].default_ai_policy_id", "ai_missing_default"]);

        // 6. Wave enemy slot referencing non-existent ai_policy_override_id
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_bad_ai_override",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [
                  {
                    "wave_index": 0,
                    "enemies": [
                      {"slot_index": 0, "enemy_id": "enemy_a", "ai_policy_override_id": "ai_missing_override"}
                    ]
                  }
                ],
                "director_rules": []
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_bad_ai_override'].waves[0].enemies[0].ai_policy_override_id", "ai_missing_override"]);
    }

    [Fact]
    public void ToBattleEncounterCatalog_NewDirectorActionsAndWaveIndexCondition_ProjectWithExplicitLogicPresentationPartition()
    {
        TableDatabase db = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_director_full",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": false,
                "recommended_level": 5,
                "backdrop_path": "backdrops/b.tres",
                "bgm_cue_id": "cue.bgm",
                "bonus_loot_pool_id": "pool_a",
                "battlefield_rule_tags": ["Battle.Rule.NoEscape"],
                "waves": [
                  {
                    "wave_index": 0,
                    "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}],
                    "intro_banner_text_key": "t.banner",
                    "intro_cue_id": "cue.bgm"
                  },
                  {
                    "wave_index": 1,
                    "enemies": [{"slot_index": 1, "enemy_id": "enemy_a", "ai_policy_override_id": "ai_b"}],
                    "intro_banner_text_key": "t.banner",
                    "intro_cue_id": "cue.bgm"
                  }
                ],
                "director_rules": [
                  {
                    "rule_id": "r_wave0_logic_pres",
                    "hook": 0,
                    "priority": 20,
                    "once": true,
                    "conditions": [
                      {"$type": "WaveIndexIsCondition", "wave_index": 0}
                    ],
                    "actions": [
                      {"$type": "RemoveEffectAction", "target_scope": 4, "effect_id": "effect_a"},
                      {"$type": "RemoveTagAction", "target_scope": 1, "tag_id": "State.Ready"},
                      {"$type": "SwitchAiPolicyAction", "target_scope": 4, "enemy_id": "enemy_a", "ai_policy_id": "ai_b"},
                      {"$type": "ChangeBgmAction", "bgm_cue_id": "cue.bgm"},
                      {"$type": "PlayBattleScriptAction", "script_id": "battle.demo_01.intro", "entry_node": "start_node"}
                    ]
                  },
                  {
                    "rule_id": "r_wave1_outcome_script",
                    "hook": 5,
                    "priority": 10,
                    "once": true,
                    "conditions": [
                      {"$type": "WaveIndexIsCondition", "wave_index": 1}
                    ],
                    "actions": [
                      {"$type": "SwitchAiPolicyAction", "target_scope": 1, "enemy_id": null, "ai_policy_id": "ai_a"},
                      {"$type": "ForceBattleOutcomeAction", "outcome": 0},
                      {"$type": "ForceBattleOutcomeAction", "outcome": 1},
                      {"$type": "ForceBattleOutcomeAction", "outcome": 2},
                      {"$type": "PlayBattleScriptAction", "script_id": "battle.demo_01.outro", "entry_node": null}
                    ]
                  }
                ]
              }
            ]
            """);

        BattleEncounterSpec encounter = db.ToBattleEncounterSpec("enc_director_full");
        Assert.Equal(2, encounter.Waves.Count);

        EncounterDirectorRuleSpec wave0Rule = Assert.Single(encounter.GetRulesForHook(EncounterHook.OnBattleStart));
        Assert.Equal("r_wave0_logic_pres", wave0Rule.RuleId);
        Assert.Equal(new WaveIndexIsConditionSpec(0), Assert.Single(wave0Rule.Conditions));
        Assert.Equal(5, wave0Rule.Actions.Count);
        Assert.Equal(3, wave0Rule.LogicActions.Count);
        Assert.Equal(2, wave0Rule.PresentationActions.Count);

        Assert.Equal(new RemoveEffectActionSpec(EncounterTargetScope.BossUnit, "effect_a"), wave0Rule.LogicActions[0]);
        Assert.Equal(new RemoveTagActionSpec(EncounterTargetScope.AllEnemies, "State.Ready"), wave0Rule.LogicActions[1]);
        Assert.Equal(new SwitchAiPolicyActionSpec(EncounterTargetScope.BossUnit, "enemy_a", "ai_b"), wave0Rule.LogicActions[2]);
        Assert.Equal(new ChangeBgmActionSpec("cue.bgm"), wave0Rule.PresentationActions[0]);
        Assert.Equal(new PlayBattleScriptActionSpec("battle.demo_01.intro", "start_node"), wave0Rule.PresentationActions[1]);

        Assert.All(wave0Rule.LogicActions, a => Assert.Equal(EncounterActionKind.Logic, a.Kind));
        Assert.All(wave0Rule.PresentationActions, a => Assert.Equal(EncounterActionKind.Presentation, a.Kind));

        EncounterDirectorRuleSpec wave1Rule = Assert.Single(encounter.GetRulesForHook(EncounterHook.OnUnitDefeated));
        Assert.Equal(new WaveIndexIsConditionSpec(1), Assert.Single(wave1Rule.Conditions));
        Assert.Equal(4, wave1Rule.LogicActions.Count);
        Assert.Equal(new SwitchAiPolicyActionSpec(EncounterTargetScope.AllEnemies, null, "ai_a"), wave1Rule.LogicActions[0]);
        Assert.Equal(new ForceBattleOutcomeActionSpec(EncounterForcedOutcome.Victory), wave1Rule.LogicActions[1]);
        Assert.Equal(new ForceBattleOutcomeActionSpec(EncounterForcedOutcome.Defeat), wave1Rule.LogicActions[2]);
        Assert.Equal(new ForceBattleOutcomeActionSpec(EncounterForcedOutcome.Retreat), wave1Rule.LogicActions[3]);
        Assert.Equal(new PlayBattleScriptActionSpec("battle.demo_01.outro", null), Assert.Single(wave1Rule.PresentationActions));
    }

    [Fact]
    public void ToBattleEncounterCatalog_WaveIndexIsConditionOutOfBounds_FailsClosedWithPinpointDiagnostics()
    {
        // 1. Negative wave_index
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_wave_cond_neg",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_neg_wave",
                    "hook": 0,
                    "priority": 0,
                    "once": true,
                    "conditions": [{"$type": "WaveIndexIsCondition", "wave_index": -1}],
                    "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_wave_cond_neg'].director_rules['r_neg_wave'].conditions[0].wave_index", "[0, 0]", "-1"]);

        // 2. wave_index == waves.Count (1-wave encounter referencing wave 1)
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_wave_cond_oob_single",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_oob_single",
                    "hook": 1,
                    "priority": 0,
                    "once": true,
                    "conditions": [{"$type": "WaveIndexIsCondition", "wave_index": 1}],
                    "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_wave_cond_oob_single'].director_rules['r_oob_single'].conditions[0].wave_index", "[0, 0]", "1"]);

        // 3. wave_index == waves.Count (2-wave encounter referencing wave 2)
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_wave_cond_oob_dual",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [
                  {"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]},
                  {"wave_index": 1, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}
                ],
                "director_rules": [
                  {
                    "rule_id": "r_oob_dual",
                    "hook": 2,
                    "priority": 0,
                    "once": false,
                    "conditions": [
                      {"$type": "RoundAtLeastCondition", "min_round": 1},
                      {"$type": "WaveIndexIsCondition", "wave_index": 2}
                    ],
                    "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_wave_cond_oob_dual'].director_rules['r_oob_dual'].conditions[1].wave_index", "[0, 1]", "2"]);
    }

    [Fact]
    public void ToBattleEncounterCatalog_ActionUsesAbilityConditionOnNonBeforeActionHook_FailsClosed()
    {
        EncounterHook[] disallowedHooks =
        [
            EncounterHook.OnBattleStart,
            EncounterHook.OnRoundStart,
            EncounterHook.OnRoundEnd,
            EncounterHook.OnHpBelow,
            EncounterHook.OnUnitDefeated,
        ];

        foreach (EncounterHook hook in disallowedHooks)
        {
            string encounterId = $"enc_bad_hook_{(int)hook}";
            string ruleId = $"r_bad_hook_{hook}";
            AssertLoadAndMapFail(
                encountersJson: $$"""
                [
                  {
                    "id": "{{encounterId}}",
                    "name_key": "t.enc",
                    "desc_key": "t.enc",
                    "can_escape": true,
                    "recommended_level": 1,
                    "backdrop_path": "backdrops/b.tres",
                    "battlefield_rule_tags": [],
                    "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                    "director_rules": [
                      {
                        "rule_id": "{{ruleId}}",
                        "hook": {{(int)hook}},
                        "priority": 0,
                        "once": false,
                        "conditions": [{"$type": "ActionUsesAbilityCondition", "ability_id": "ability_a"}],
                        "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                      }
                    ]
                  }
                ]
                """,
                expectedTokens:
                [
                    $"battle.TbEncounter['{encounterId}'].director_rules['{ruleId}'].conditions[0]",
                    "ActionUsesAbilityCondition",
                    "OnBeforeAction",
                    hook.ToString(),
                ]);
        }

        // Allowed hook (OnBeforeAction) succeeds
        TableDatabase okDb = LoadValidInMemoryBattleTables(
            encountersJson: """
            [
              {
                "id": "enc_ok_before_action",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_ok_before_action",
                    "hook": 4,
                    "priority": 0,
                    "once": false,
                    "conditions": [{"$type": "ActionUsesAbilityCondition", "ability_id": "ability_a"}],
                    "actions": [{"$type": "ShowBannerTextAction", "text_key": "t.banner"}]
                  }
                ]
              }
            ]
            """);
        BattleEncounterSpec okEnc = okDb.ToBattleEncounterSpec("enc_ok_before_action");
        EncounterDirectorRuleSpec rule = Assert.Single(okEnc.GetRulesForHook(EncounterHook.OnBeforeAction));
        Assert.Equal(new ActionUsesAbilityConditionSpec("ability_a"), Assert.Single(rule.Conditions));
    }

    [Fact]
    public void ToBattleEncounterCatalog_InvalidPlayBattleScriptIdentifiers_FailClosedWithPinpointDiagnostics()
    {
        string[] invalidScriptIds =
        [
            "",
            "   ",
            "Battle.Intro",
            "battle-intro",
            "battle/intro",
            "battle intro",
            ".battle",
            "battle.",
            "battle..intro",
            ".",
        ];

        for (int idx = 0; idx < invalidScriptIds.Length; idx++)
        {
            string badScriptId = invalidScriptIds[idx];
            string encounterId = $"enc_bad_script_{idx}";
            string ruleId = $"r_bad_script_{idx}";
            AssertLoadAndMapFail(
                encountersJson: $$"""
                [
                  {
                    "id": "{{encounterId}}",
                    "name_key": "t.enc",
                    "desc_key": "t.enc",
                    "can_escape": true,
                    "recommended_level": 1,
                    "backdrop_path": "backdrops/b.tres",
                    "battlefield_rule_tags": [],
                    "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                    "director_rules": [
                      {
                        "rule_id": "{{ruleId}}",
                        "hook": 0,
                        "priority": 0,
                        "once": true,
                        "conditions": [],
                        "actions": [{"$type": "PlayBattleScriptAction", "script_id": "{{badScriptId}}", "entry_node": null}]
                      }
                    ]
                  }
                ]
                """,
                expectedTokens:
                [
                    $"battle.TbEncounter['{encounterId}'].director_rules['{ruleId}'].actions[0].script_id",
                ]);
        }

        string[] invalidEntryNodes =
        [
            "",
            "   ",
            "StartNode",
            "start-node",
            "start/node",
            ".start",
            "start.",
            "start..node",
        ];

        for (int idx = 0; idx < invalidEntryNodes.Length; idx++)
        {
            string badEntryNode = invalidEntryNodes[idx];
            string encounterId = $"enc_bad_entry_{idx}";
            string ruleId = $"r_bad_entry_{idx}";
            AssertLoadAndMapFail(
                encountersJson: $$"""
                [
                  {
                    "id": "{{encounterId}}",
                    "name_key": "t.enc",
                    "desc_key": "t.enc",
                    "can_escape": true,
                    "recommended_level": 1,
                    "backdrop_path": "backdrops/b.tres",
                    "battlefield_rule_tags": [],
                    "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                    "director_rules": [
                      {
                        "rule_id": "{{ruleId}}",
                        "hook": 0,
                        "priority": 0,
                        "once": true,
                        "conditions": [],
                        "actions": [{"$type": "PlayBattleScriptAction", "script_id": "battle.valid_01", "entry_node": "{{badEntryNode}}"}]
                      }
                    ]
                  }
                ]
                """,
                expectedTokens:
                [
                    $"battle.TbEncounter['{encounterId}'].director_rules['{ruleId}'].actions[0].entry_node",
                ]);
        }
    }

    [Fact]
    public void ToBattleEncounterCatalog_NewDirectorActionsInvalidRefsAndEnums_FailClosedWithPinpointDiagnostics()
    {
        // 1. RemoveEffectAction: unresolved effect_id & undefined target_scope
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_rem_eff_bad_fk",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_rem_eff_fk",
                    "hook": 2,
                    "priority": 0,
                    "once": false,
                    "conditions": [],
                    "actions": [{"$type": "RemoveEffectAction", "target_scope": 4, "effect_id": "effect_missing"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_rem_eff_bad_fk'].director_rules['r_rem_eff_fk'].actions[0].effect_id", "effect_missing", "gas.TbEffect"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_rem_eff_bad_scope",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_rem_eff_scope",
                    "hook": 2,
                    "priority": 0,
                    "once": false,
                    "conditions": [],
                    "actions": [{"$type": "RemoveEffectAction", "target_scope": 99, "effect_id": "effect_a"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_rem_eff_bad_scope'].director_rules['r_rem_eff_scope'].actions[0].target_scope", "EncounterTargetScope"]);

        // 2. RemoveTagAction: unresolved tag_id & undefined target_scope
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_rem_tag_bad_fk",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_rem_tag_fk",
                    "hook": 2,
                    "priority": 0,
                    "once": false,
                    "conditions": [],
                    "actions": [{"$type": "RemoveTagAction", "target_scope": 1, "tag_id": "State.Missing"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_rem_tag_bad_fk'].director_rules['r_rem_tag_fk'].actions[0].tag_id", "State.Missing", "TbGameplayTag"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_rem_tag_bad_scope",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_rem_tag_scope",
                    "hook": 2,
                    "priority": 0,
                    "once": false,
                    "conditions": [],
                    "actions": [{"$type": "RemoveTagAction", "target_scope": 77, "tag_id": "State.Ready"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_rem_tag_bad_scope'].director_rules['r_rem_tag_scope'].actions[0].target_scope", "EncounterTargetScope"]);

        // 3. SwitchAiPolicyAction: unresolved ai_policy_id, unresolved/blank enemy_id, undefined target_scope
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_switch_ai_bad_policy",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_switch_ai_policy",
                    "hook": 3,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "SwitchAiPolicyAction", "target_scope": 4, "enemy_id": "enemy_a", "ai_policy_id": "ai_missing"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_switch_ai_bad_policy'].director_rules['r_switch_ai_policy'].actions[0].ai_policy_id", "ai_missing", "battle.TbAiPolicy"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_switch_ai_bad_enemy",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_switch_ai_enemy",
                    "hook": 3,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "SwitchAiPolicyAction", "target_scope": 4, "enemy_id": "enemy_missing", "ai_policy_id": "ai_a"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_switch_ai_bad_enemy'].director_rules['r_switch_ai_enemy'].actions[0].enemy_id", "enemy_missing", "battle.TbEnemy"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_switch_ai_blank_enemy",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_switch_ai_blank",
                    "hook": 3,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "SwitchAiPolicyAction", "target_scope": 4, "enemy_id": "   ", "ai_policy_id": "ai_a"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_switch_ai_blank_enemy'].director_rules['r_switch_ai_blank'].actions[0].enemy_id", "battle.TbEnemy"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_switch_ai_bad_scope",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_switch_ai_scope",
                    "hook": 3,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "SwitchAiPolicyAction", "target_scope": 88, "enemy_id": null, "ai_policy_id": "ai_a"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_switch_ai_bad_scope'].director_rules['r_switch_ai_scope'].actions[0].target_scope", "EncounterTargetScope"]);

        // 4. ForceBattleOutcomeAction: undefined EncounterForcedOutcome enum values
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_force_bad_outcome_hi",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_force_hi",
                    "hook": 5,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "ForceBattleOutcomeAction", "outcome": 99}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_force_bad_outcome_hi'].director_rules['r_force_hi'].actions[0].outcome", "EncounterForcedOutcome", "99"]);

        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_force_bad_outcome_neg",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_force_neg",
                    "hook": 5,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "ForceBattleOutcomeAction", "outcome": -1}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_force_bad_outcome_neg'].director_rules['r_force_neg'].actions[0].outcome", "EncounterForcedOutcome", "-1"]);

        // 5. ChangeBgmAction: unresolved bgm_cue_id
        AssertLoadAndMapFail(
            encountersJson: """
            [
              {
                "id": "enc_bgm_bad_cue",
                "name_key": "t.enc",
                "desc_key": "t.enc",
                "can_escape": true,
                "recommended_level": 1,
                "backdrop_path": "backdrops/b.tres",
                "battlefield_rule_tags": [],
                "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
                "director_rules": [
                  {
                    "rule_id": "r_bgm_bad",
                    "hook": 1,
                    "priority": 0,
                    "once": true,
                    "conditions": [],
                    "actions": [{"$type": "ChangeBgmAction", "bgm_cue_id": "cue.missing_bgm"}]
                  }
                ]
              }
            ]
            """,
            expectedTokens: ["battle.TbEncounter['enc_bgm_bad_cue'].director_rules['r_bgm_bad'].actions[0].bgm_cue_id", "cue.missing_bgm", "TbCueRef"]);
    }

    [Fact]
    public void ToBattleEncounterCatalog_CommittedDualWaveSampleEncounter_ProjectsWavesRulesAndNewDirectorActions()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        BattleEncounterCatalogSpec catalog = db.ToBattleEncounterCatalog();

        BattleEncounterSpec gauntlet = catalog.GetEncounter("encounter_stronghold_gauntlet");
        Assert.Equal("encounter_stronghold_gauntlet", gauntlet.EncounterId);
        Assert.Equal("黑风寨连战", db.ResolveText(gauntlet.NameKey, TableDatabase.DefaultLanguage));
        Assert.False(gauntlet.CanEscape);
        Assert.Equal(6, gauntlet.RecommendedLevel);
        Assert.Equal("res://backdrops/placeholder_bandit_stronghold.tres", gauntlet.BackdropResPath);
        Assert.Equal("cue.combat.buff", gauntlet.BgmCueId);
        Assert.NotNull(gauntlet.BonusLootPool);
        Assert.Equal("loot_bandit_chief", gauntlet.BonusLootPool.LootPoolId);
        Assert.Equal(
            ["Battle.Rule.NoEscape", "Battle.Rule.BossEncounter", "Battle.Rule.NoItem"],
            gauntlet.BattlefieldRuleTags);

        // Two waves with intro banner, intro cue, and AI policy overrides
        Assert.Equal(2, gauntlet.Waves.Count);

        EncounterWaveSpec wave0 = gauntlet.Waves[0];
        Assert.Equal(0, wave0.WaveIndex);
        Assert.Equal("encounter.banner.stronghold_wave0_intro", wave0.IntroBannerTextKey);
        Assert.Equal("第一波：黑风寨前哨伏兵拦路！", db.ResolveText(wave0.IntroBannerTextKey!, TableDatabase.DefaultLanguage));
        Assert.Equal("cue.combat.buff", wave0.IntroCueId);
        Assert.Equal(2, wave0.Enemies.Count);
        Assert.Equal(0, wave0.Enemies[0].SlotIndex);
        Assert.Equal("enemy_forest_bandit", wave0.Enemies[0].Enemy.EnemyId);
        Assert.Equal(4, wave0.Enemies[0].EffectiveLevel);
        Assert.Equal(catalog.GetAiPolicy("ai_priority_tactician"), wave0.Enemies[0].EffectiveAiPolicy);
        Assert.Equal(1, wave0.Enemies[1].SlotIndex);
        Assert.Equal("enemy_venom_viper", wave0.Enemies[1].Enemy.EnemyId);
        Assert.Equal(catalog.GetAiPolicy("ai_weighted_striker"), wave0.Enemies[1].EffectiveAiPolicy);

        EncounterWaveSpec wave1 = gauntlet.Waves[1];
        Assert.Equal(1, wave1.WaveIndex);
        Assert.Equal("encounter.banner.stronghold_wave1_intro", wave1.IntroBannerTextKey);
        Assert.Equal("第二波：黑风寨主率亲卫压阵而来！", db.ResolveText(wave1.IntroBannerTextKey!, TableDatabase.DefaultLanguage));
        Assert.Equal("cue.encounter.boss_roar", wave1.IntroCueId);
        Assert.Equal(2, wave1.Enemies.Count);
        Assert.Equal(0, wave1.Enemies[0].SlotIndex);
        Assert.Equal("enemy_forest_bandit", wave1.Enemies[0].Enemy.EnemyId);
        Assert.Equal(5, wave1.Enemies[0].EffectiveLevel);
        Assert.Equal(catalog.GetAiPolicy("ai_weighted_striker"), wave1.Enemies[0].EffectiveAiPolicy);
        Assert.Equal(1, wave1.Enemies[1].SlotIndex);
        Assert.Equal("enemy_bandit_chief", wave1.Enemies[1].Enemy.EnemyId);
        Assert.Equal(6, wave1.Enemies[1].EffectiveLevel);
        Assert.Equal(catalog.GetAiPolicy("ai_boss_chieftain"), wave1.Enemies[1].EffectiveAiPolicy);

        // All 6 hooks covered with WaveIndexIsCondition + all new logic/presentation actions
        Assert.Equal(6, gauntlet.DirectorRules.Count);

        EncounterDirectorRuleSpec onStart = Assert.Single(gauntlet.GetRulesForHook(EncounterHook.OnBattleStart));
        Assert.Equal("gauntlet_wave0_opening", onStart.RuleId);
        Assert.Equal(new WaveIndexIsConditionSpec(0), Assert.Single(onStart.Conditions));
        Assert.Equal(2, onStart.LogicActions.Count);
        Assert.Equal(new ApplyEffectActionSpec(EncounterTargetScope.AllEnemies, "effect_battle_focus"), onStart.LogicActions[0]);
        Assert.Equal(new GrantTagActionSpec(EncounterTargetScope.AllEnemies, "State.Buff.Focus"), onStart.LogicActions[1]);
        Assert.Equal(
            new PlayBattleScriptActionSpec("battle.stronghold_gauntlet.opening", "wave0_entry"),
            Assert.Single(onStart.PresentationActions));

        EncounterDirectorRuleSpec onRoundStart = Assert.Single(gauntlet.GetRulesForHook(EncounterHook.OnRoundStart));
        Assert.Equal("gauntlet_wave1_boss_entry", onRoundStart.RuleId);
        Assert.Equal(
            [new WaveIndexIsConditionSpec(1), new RoundAtLeastConditionSpec(1)],
            onRoundStart.Conditions);
        Assert.Empty(onRoundStart.LogicActions);
        Assert.Equal(3, onRoundStart.PresentationActions.Count);
        Assert.Equal(new ChangeBgmActionSpec("cue.bgm.boss_theme"), onRoundStart.PresentationActions[0]);
        Assert.Equal(new PlayBattleScriptActionSpec("battle.stronghold_gauntlet.wave1_boss", null), onRoundStart.PresentationActions[1]);
        Assert.Equal(new ShowBannerTextActionSpec("encounter.banner.stronghold_wave1_intro"), onRoundStart.PresentationActions[2]);

        EncounterDirectorRuleSpec onHpBelow = Assert.Single(gauntlet.GetRulesForHook(EncounterHook.OnHpBelow));
        Assert.Equal("gauntlet_wave1_boss_phase2", onHpBelow.RuleId);
        Assert.Equal(
            [new WaveIndexIsConditionSpec(1), new HpRatioBelowConditionSpec("enemy_bandit_chief", 50)],
            onHpBelow.Conditions);
        Assert.Equal(3, onHpBelow.LogicActions.Count);
        Assert.Equal(new GrantTagActionSpec(EncounterTargetScope.BossUnit, "State.Boss.Enraged"), onHpBelow.LogicActions[0]);
        Assert.Equal(new ApplyEffectActionSpec(EncounterTargetScope.BossUnit, "effect_battle_focus"), onHpBelow.LogicActions[1]);
        Assert.Equal(new SwitchAiPolicyActionSpec(EncounterTargetScope.BossUnit, "enemy_bandit_chief", "ai_priority_tactician"), onHpBelow.LogicActions[2]);
        Assert.Equal(new PlayCueActionSpec("cue.encounter.boss_roar", EncounterTargetScope.BossUnit), Assert.Single(onHpBelow.PresentationActions));

        EncounterDirectorRuleSpec onBeforeAction = Assert.Single(gauntlet.GetRulesForHook(EncounterHook.OnBeforeAction));
        Assert.Equal("gauntlet_before_firebolt_script", onBeforeAction.RuleId);
        Assert.Equal(
            [new WaveIndexIsConditionSpec(1), new ActionUsesAbilityConditionSpec("ability_firebolt")],
            onBeforeAction.Conditions);
        Assert.Empty(onBeforeAction.LogicActions);
        Assert.Equal(new ShowBannerTextActionSpec("encounter.banner.boss_firebolt_telegraph"), Assert.Single(onBeforeAction.PresentationActions));

        EncounterDirectorRuleSpec onRoundEnd = Assert.Single(gauntlet.GetRulesForHook(EncounterHook.OnRoundEnd));
        Assert.Equal("gauntlet_wave1_round_end_cleanse", onRoundEnd.RuleId);
        Assert.Equal(3, onRoundEnd.Conditions.Count);
        Assert.Equal(new WaveIndexIsConditionSpec(1), onRoundEnd.Conditions[0]);
        Assert.Equal(3, onRoundEnd.LogicActions.Count);
        Assert.Equal(new RemoveEffectActionSpec(EncounterTargetScope.BossUnit, "effect_battle_focus"), onRoundEnd.LogicActions[0]);
        Assert.Equal(new RemoveTagActionSpec(EncounterTargetScope.BossUnit, "State.Boss.Enraged"), onRoundEnd.LogicActions[1]);
        Assert.Equal(new SwitchAiPolicyActionSpec(EncounterTargetScope.AllEnemies, null, "ai_basic_raider"), onRoundEnd.LogicActions[2]);
        Assert.Empty(onRoundEnd.PresentationActions);

        EncounterDirectorRuleSpec onDefeated = Assert.Single(gauntlet.GetRulesForHook(EncounterHook.OnUnitDefeated));
        Assert.Equal("gauntlet_wave1_chief_defeated_victory", onDefeated.RuleId);
        Assert.Equal(
            [new WaveIndexIsConditionSpec(1), new TargetEnemyDefeatedConditionSpec("enemy_bandit_chief")],
            onDefeated.Conditions);
        Assert.Equal(new ForceBattleOutcomeActionSpec(EncounterForcedOutcome.Victory), Assert.Single(onDefeated.LogicActions));
        Assert.Equal(
            new PlayBattleScriptActionSpec("battle.stronghold_gauntlet.outro", "victory_cutscene"),
            Assert.Single(onDefeated.PresentationActions));
    }

    [Fact]
    public void BattleEncounterSpecs_PublicSurfaceIsTrulyImmutable_DoesNotExposeMutableCollectionsOrGeneratedTypes()
    {
        Type[] publicSpecTypes =
        [
            typeof(BattleEncounterCatalogSpec),
            typeof(BattleEncounterSpec),
            typeof(EncounterWaveSpec),
            typeof(EncounterEnemyPlacementSpec),
            typeof(BattleEnemySpec),
            typeof(AiPolicySpec),
            typeof(LootPoolSpec),
            typeof(LootDropEntrySpec),
            typeof(EncounterDirectorRuleSpec),
            typeof(EncounterConditionSpec),
            typeof(WaveIndexIsConditionSpec),
            typeof(EncounterActionSpec),
            typeof(EncounterLogicActionSpec),
            typeof(EncounterPresentationActionSpec),
            typeof(RemoveEffectActionSpec),
            typeof(RemoveTagActionSpec),
            typeof(SwitchAiPolicyActionSpec),
            typeof(ForceBattleOutcomeActionSpec),
            typeof(ChangeBgmActionSpec),
            typeof(PlayBattleScriptActionSpec),
        ];

        foreach (Type specType in publicSpecTypes)
        {
            foreach (System.Reflection.PropertyInfo prop in specType.GetProperties(
                         System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                AssertNoMutableOrGeneratedReferenceType(prop.PropertyType, $"{specType.Name}.{prop.Name}");
            }
        }

        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        BattleEncounterCatalogSpec catalog = db.ToBattleEncounterCatalog();
        BattleEncounterSpec bossEncounter = catalog.GetEncounter("encounter_bandit_chief_boss");

        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, AiPolicySpec>)catalog.AiPolicies).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)bossEncounter.BattlefieldRuleTags).Add("Battle.Rule.Injected"));
        Assert.Throws<NotSupportedException>(() => ((IList<EncounterWaveSpec>)bossEncounter.Waves).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<EncounterEnemyPlacementSpec>)bossEncounter.Waves[0].Enemies).Clear());
    }

    [Fact]
    public void BattleEncounterSpecs_PureMemoryConstructors_FreezeCollectionsAndProjectRuleViews()
    {
        var aiPolicy = new AiPolicySpec("ai_mem", "t.ai", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var lootEntries = new List<LootDropEntrySpec> { new("item_herb", 60, 1, 2), new("item_elixir", 40, 1, 1) };
        var lootPool = new LootPoolSpec("pool_mem", "t.pool", rollCount: 1, guaranteedGold: 25, lootEntries);
        lootEntries.Clear();

        Assert.Equal(2, lootPool.Entries.Count);
        Assert.Equal(100, lootPool.TotalWeight);

        var abilities = new List<string> { "ability_slash" };
        var enemy = new BattleEnemySpec(
            "enemy_mem",
            "t.enemy",
            EnemyRank.Normal,
            level: 3,
            attributeSetId: "default",
            maxHp: 120,
            maxMp: 20,
            atk: 18,
            def: 10,
            spd: 12,
            expReward: 30,
            goldReward: 15,
            abilities,
            lootPool,
            hitCueId: "cue.hit",
            spriteResPath: "res://enemies/mem.tres",
            portraitResPath: "res://portraits/mem.tres",
            defaultAiPolicy: aiPolicy);
        abilities.Clear();

        Assert.Single(enemy.AbilityIds);

        var placements = new List<EncounterEnemyPlacementSpec>
        {
            new(0, enemy, EffectiveLevel: 7, EffectiveAiPolicy: aiPolicy),
        };
        var wave = new EncounterWaveSpec(0, placements, "t.intro", "cue.intro");
        placements.Clear();

        Assert.Single(wave.Enemies);
        Assert.Equal(7, wave.Enemies[0].EffectiveLevel);

        var conditions = new List<EncounterConditionSpec> { new WaveIndexIsConditionSpec(0) };
        var actions = new List<EncounterActionSpec>
        {
            new GrantTagActionSpec(EncounterTargetScope.AllEnemies, "State.Ready"),
            new PlayBattleScriptActionSpec("battle.mem.opening", "entry"),
        };
        var ruleLow = new EncounterDirectorRuleSpec("rule_low", EncounterHook.OnBattleStart, priority: 5, once: true, conditions, actions);
        var ruleHigh = new EncounterDirectorRuleSpec("rule_high", EncounterHook.OnBattleStart, priority: 20, once: true, [], []);
        conditions.Clear();
        actions.Clear();

        Assert.Single(ruleLow.Conditions);
        Assert.Equal(2, ruleLow.Actions.Count);
        Assert.Single(ruleLow.LogicActions);
        Assert.Single(ruleLow.PresentationActions);

        var tags = new List<string> { "Battle.Rule.BossEncounter" };
        var waves = new List<EncounterWaveSpec> { wave };
        var rules = new List<EncounterDirectorRuleSpec> { ruleLow, ruleHigh };
        var encounter = new BattleEncounterSpec(
            "enc_mem",
            "t.enc",
            "t.enc.desc",
            canEscape: true,
            recommendedLevel: 5,
            backdropResPath: "res://backdrops/mem.tres",
            bgmCueId: "cue.bgm",
            bonusLootPool: lootPool,
            battlefieldRuleTags: tags,
            waves: waves,
            directorRules: rules);
        tags.Clear();
        waves.Clear();
        rules.Clear();

        Assert.Single(encounter.BattlefieldRuleTags);
        Assert.Single(encounter.Waves);
        Assert.Equal(2, encounter.DirectorRules.Count);
        Assert.Equal(["rule_high", "rule_low"], encounter.GetRulesForHook(EncounterHook.OnBattleStart).Select(r => r.RuleId));

        var catalog = new BattleEncounterCatalogSpec([aiPolicy], [lootPool], [enemy], [encounter]);
        Assert.Same(encounter, catalog.GetEncounter("enc_mem"));
        Assert.Same(enemy, catalog.GetEnemy("enemy_mem"));
        Assert.Same(lootPool, catalog.GetLootPool("pool_mem"));
        Assert.Same(aiPolicy, catalog.GetAiPolicy("ai_mem"));
    }

    [Fact]
    public void ToBattleEncounterCatalog_CommittedSampleEnemies_ProjectExtendedStatsAndResistancesWithoutBreakingGauntlet()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        BattleEncounterCatalogSpec catalog = db.ToBattleEncounterCatalog();

        BattleEnemySpec bandit = catalog.GetEnemy("enemy_forest_bandit");
        Assert.Equal(8, bandit.Mag);
        Assert.Equal(6, bandit.Flee);
        Assert.Equal(0, bandit.ResWind);
        Assert.Equal(0, bandit.ResThunder);
        Assert.Equal(0, bandit.ResWater);
        Assert.Equal(10, bandit.ResFire);
        Assert.Equal(0, bandit.ResEarth);
        Assert.Equal(0, bandit.ResPoison);

        BattleEnemySpec viper = catalog.GetEnemy("enemy_venom_viper");
        Assert.Equal(14, viper.Mag);
        Assert.Equal(12, viper.Flee);
        Assert.Equal(0, viper.ResWind);
        Assert.Equal(0, viper.ResThunder);
        Assert.Equal(10, viper.ResWater);
        Assert.Equal(0, viper.ResFire);
        Assert.Equal(0, viper.ResEarth);
        Assert.Equal(50, viper.ResPoison);

        BattleEnemySpec chief = catalog.GetEnemy("enemy_bandit_chief");
        Assert.Equal(26, chief.Mag);
        Assert.Equal(15, chief.Flee);
        Assert.Equal(10, chief.ResWind);
        Assert.Equal(10, chief.ResThunder);
        Assert.Equal(10, chief.ResWater);
        Assert.Equal(25, chief.ResFire);
        Assert.Equal(10, chief.ResEarth);
        Assert.Equal(20, chief.ResPoison);

        BattleEncounterSpec gauntlet = catalog.GetEncounter("encounter_stronghold_gauntlet");
        Assert.Equal(2, gauntlet.Waves.Count);
        Assert.Equal(50, gauntlet.Waves[0].Enemies[1].Enemy.ResPoison);
        Assert.Equal(26, gauntlet.Waves[1].Enemies[1].Enemy.Mag);
        Assert.Equal(25, gauntlet.Waves[1].Enemies[1].Enemy.ResFire);
    }

    [Fact]
    public void ToBattleEncounterCatalog_EnemyExtendedStatsDefaultToZeroWhenOmittedOrNullAndPreserveExplicitValues()
    {
        // 1. Omitted in JSON defaults cleanly to 0
        TableDatabase omittedDb = LoadValidInMemoryBattleTables();
        BattleEnemySpec omittedEnemy = omittedDb.ToBattleEncounterCatalog().GetEnemy("enemy_a");
        Assert.Equal(0, omittedEnemy.Mag);
        Assert.Equal(0, omittedEnemy.Flee);
        Assert.Equal(0, omittedEnemy.ResWind);
        Assert.Equal(0, omittedEnemy.ResThunder);
        Assert.Equal(0, omittedEnemy.ResWater);
        Assert.Equal(0, omittedEnemy.ResFire);
        Assert.Equal(0, omittedEnemy.ResEarth);
        Assert.Equal(0, omittedEnemy.ResPoison);

        // 2. Explicit nulls in JSON default cleanly to 0
        TableDatabase nullDb = LoadValidInMemoryBattleTables(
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
                "mag": null,
                "def": 8,
                "spd": 10,
                "flee": null,
                "res_wind": null,
                "res_thunder": null,
                "res_water": null,
                "res_fire": null,
                "res_earth": null,
                "res_poison": null,
                "exp_reward": 20,
                "gold_reward": 10,
                "ability_ids": ["ability_a"],
                "loot_pool_id": "pool_a",
                "hit_cue_id": "cue.bgm",
                "sprite_path": "enemies/a.tres",
                "portrait_path": "portraits/a.tres",
                "default_ai_policy_id": "ai_a"
              }
            ]
            """);
        BattleEnemySpec nullEnemy = nullDb.ToBattleEncounterCatalog().GetEnemy("enemy_a");
        Assert.Equal(0, nullEnemy.Mag);
        Assert.Equal(0, nullEnemy.Flee);
        Assert.Equal(0, nullEnemy.ResWind);
        Assert.Equal(0, nullEnemy.ResThunder);
        Assert.Equal(0, nullEnemy.ResWater);
        Assert.Equal(0, nullEnemy.ResFire);
        Assert.Equal(0, nullEnemy.ResEarth);
        Assert.Equal(0, nullEnemy.ResPoison);

        // 3. Explicit boundary and non-zero values project faithfully
        TableDatabase explicitDb = LoadValidInMemoryBattleTables(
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
                "mag": 9999,
                "def": 8,
                "spd": 10,
                "flee": 999,
                "res_wind": 0,
                "res_thunder": 15,
                "res_water": 30,
                "res_fire": 50,
                "res_earth": 75,
                "res_poison": 100,
                "exp_reward": 20,
                "gold_reward": 10,
                "ability_ids": ["ability_a"],
                "loot_pool_id": "pool_a",
                "hit_cue_id": "cue.bgm",
                "sprite_path": "enemies/a.tres",
                "portrait_path": "portraits/a.tres",
                "default_ai_policy_id": "ai_a"
              }
            ]
            """);
        BattleEnemySpec explicitEnemy = explicitDb.ToBattleEncounterCatalog().GetEnemy("enemy_a");
        Assert.Equal(9999, explicitEnemy.Mag);
        Assert.Equal(999, explicitEnemy.Flee);
        Assert.Equal(0, explicitEnemy.ResWind);
        Assert.Equal(15, explicitEnemy.ResThunder);
        Assert.Equal(30, explicitEnemy.ResWater);
        Assert.Equal(50, explicitEnemy.ResFire);
        Assert.Equal(75, explicitEnemy.ResEarth);
        Assert.Equal(100, explicitEnemy.ResPoison);

        // 4. Pure-memory constructor preserves default 0 and explicit values
        var aiPolicy = new AiPolicySpec("ai_mem", "t.ai", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var defaultCtorEnemy = new BattleEnemySpec(
            "enemy_default_ctor", "t.enemy", EnemyRank.Normal, 1, "combat_default",
            100, 20, 10, 5, 8, 10, 5, ["ability_a"], null, null,
            "res://enemies/a.tres", "res://portraits/a.tres", aiPolicy);
        Assert.Equal(0, defaultCtorEnemy.Mag);
        Assert.Equal(0, defaultCtorEnemy.Flee);
        Assert.Equal(0, defaultCtorEnemy.ResWind);
        Assert.Equal(0, defaultCtorEnemy.ResPoison);

        var explicitCtorEnemy = new BattleEnemySpec(
            "enemy_explicit_ctor", "t.enemy", EnemyRank.Normal, 1, "combat_default",
            100, 20, 10, 5, 8, 10, 5, ["ability_a"], null, null,
            "res://enemies/a.tres", "res://portraits/a.tres", aiPolicy,
            mag: 22, flee: 11, resWind: 5, resThunder: 10, resWater: 15, resFire: 20, resEarth: 25, resPoison: 30);
        Assert.Equal(22, explicitCtorEnemy.Mag);
        Assert.Equal(11, explicitCtorEnemy.Flee);
        Assert.Equal(5, explicitCtorEnemy.ResWind);
        Assert.Equal(10, explicitCtorEnemy.ResThunder);
        Assert.Equal(15, explicitCtorEnemy.ResWater);
        Assert.Equal(20, explicitCtorEnemy.ResFire);
        Assert.Equal(25, explicitCtorEnemy.ResEarth);
        Assert.Equal(30, explicitCtorEnemy.ResPoison);
    }

    [Theory]
    [InlineData("mag", -1)]
    [InlineData("mag", 10000)]
    [InlineData("flee", -1)]
    [InlineData("flee", 1000)]
    [InlineData("res_wind", -1)]
    [InlineData("res_wind", 101)]
    [InlineData("res_thunder", -1)]
    [InlineData("res_thunder", 101)]
    [InlineData("res_water", -1)]
    [InlineData("res_water", 101)]
    [InlineData("res_fire", -1)]
    [InlineData("res_fire", 101)]
    [InlineData("res_earth", -1)]
    [InlineData("res_earth", 101)]
    [InlineData("res_poison", -1)]
    [InlineData("res_poison", 101)]
    public void ToBattleEncounterCatalog_EnemyExtendedStatsOutOfRange_FailClosedSymmetrically(string fieldName, int invalidValue)
    {
        AssertLoadAndMapFail(
            enemiesJson: $$"""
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
                "{{fieldName}}": {{invalidValue}},
                "exp_reward": 20,
                "gold_reward": 10,
                "ability_ids": ["ability_a"],
                "loot_pool_id": "pool_a",
                "hit_cue_id": "cue.bgm",
                "sprite_path": "enemies/a.tres",
                "portrait_path": "portraits/a.tres",
                "default_ai_policy_id": "ai_a"
              }
            ]
            """,
            expectedTokens: [$"battle.TbEnemy['enemy_a'].{fieldName}", invalidValue.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
    }

    private static void AssertLoadAndMapFail(
        string[] expectedTokens,
        string? tagsJson = null,
        string? aiPoliciesJson = null,
        string? lootPoolsJson = null,
        string? enemiesJson = null,
        string? encountersJson = null)
    {
        var loadEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryBattleTables(
            tagsJson: tagsJson,
            aiPoliciesJson: aiPoliciesJson,
            lootPoolsJson: lootPoolsJson,
            enemiesJson: enemiesJson,
            encountersJson: encountersJson));
        var mapEx = Assert.Throws<TableDataLoadException>(() => BattleEncounterMapper.ToSpec(BuildRawBattleTables(
            tagsJson: tagsJson,
            aiPoliciesJson: aiPoliciesJson,
            lootPoolsJson: lootPoolsJson,
            enemiesJson: enemiesJson,
            encountersJson: encountersJson)));

        foreach (string token in expectedTokens)
        {
            Assert.Contains(token, loadEx.Message, StringComparison.Ordinal);
            Assert.Contains(token, mapEx.Message, StringComparison.Ordinal);
        }
    }

    private static void AssertNoMutableOrGeneratedReferenceType(Type type, string memberName)
    {
        if (type.IsGenericType)
        {
            Type genericDef = type.GetGenericTypeDefinition();
            Assert.False(genericDef == typeof(List<>), $"Public member '{memberName}' must not expose mutable List<T>.");
            Assert.False(genericDef == typeof(Dictionary<,>), $"Public member '{memberName}' must not expose mutable Dictionary<K,V>.");

            foreach (Type arg in type.GetGenericArguments())
            {
                AssertNoMutableOrGeneratedReferenceType(arg, memberName);
            }
        }

        if (!type.IsEnum && type.Namespace is not null &&
            type.Namespace.StartsWith("Pal.Gameplay.TableData.Generated", StringComparison.Ordinal))
        {
            Assert.Fail($"Public member '{memberName}' must not expose mutable Luban generated type '{type.FullName}'.");
        }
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
      {"key":"t.ai","zh_cn":"策略"},
      {"key":"t.pool","zh_cn":"掉落池"},
      {"key":"t.enemy","zh_cn":"敌人"},
      {"key":"t.enc","zh_cn":"遭遇"},
      {"key":"t.banner","zh_cn":"战斗横幅"}
    ]
    """;

    private const string DefaultBattleTags = """
    [
      {"id":"State.Ready","name_key":"t.tag"},
      {"id":"Battle.Rule.NoEscape","name_key":"t.tag"},
      {"id":"Battle.Rule.BossEncounter","name_key":"t.tag"},
      {"id":"Battle.Rule.NoItem","name_key":"t.tag"}
    ]
    """;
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
    private const string DefaultBattleAiPolicies = """
    [
      {
        "id": "ai_a",
        "name_key": "t.ai",
        "archetype": 0,
        "target_preference": 2
      },
      {
        "id": "ai_b",
        "name_key": "t.ai",
        "archetype": 2,
        "target_preference": 1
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
        "portrait_path": "portraits/a.tres",
        "default_ai_policy_id": "ai_a"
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
        "battlefield_rule_tags": [],
        "waves": [{"wave_index": 0, "enemies": [{"slot_index": 0, "enemy_id": "enemy_a"}]}],
        "director_rules": []
      }
    ]
    """;

    private static TableDatabase LoadValidInMemoryBattleTables(
        string? tagsJson = null,
        string? aiPoliciesJson = null,
        string? lootPoolsJson = null,
        string? enemiesJson = null,
        string? encountersJson = null) =>
        TableDataTestFixtures.LoadInMemory(
            textsJson: DefaultBattleTexts,
            tagsJson: tagsJson ?? DefaultBattleTags,
            cuesJson: DefaultBattleCues,
            attributesJson: DefaultBattleAttrs,
            attributeSetsJson: DefaultBattleSets,
            effectsJson: DefaultBattleEffects,
            abilitiesJson: DefaultBattleAbilities,
            itemCategoriesJson: DefaultBattleCategories,
            itemsJson: DefaultBattleItems,
            aiPoliciesJson: aiPoliciesJson ?? DefaultBattleAiPolicies,
            lootPoolsJson: lootPoolsJson ?? DefaultBattleLootPools,
            enemiesJson: enemiesJson ?? DefaultBattleEnemies,
            encountersJson: encountersJson ?? DefaultBattleEncounters);

    private static Tables BuildRawBattleTables(
        string? tagsJson = null,
        string? aiPoliciesJson = null,
        string? lootPoolsJson = null,
        string? enemiesJson = null,
        string? encountersJson = null) =>
        TableDataTestFixtures.BuildRawTables(
            textsJson: DefaultBattleTexts,
            tagsJson: tagsJson ?? DefaultBattleTags,
            cuesJson: DefaultBattleCues,
            attributesJson: DefaultBattleAttrs,
            attributeSetsJson: DefaultBattleSets,
            effectsJson: DefaultBattleEffects,
            abilitiesJson: DefaultBattleAbilities,
            itemCategoriesJson: DefaultBattleCategories,
            itemsJson: DefaultBattleItems,
            aiPoliciesJson: aiPoliciesJson ?? DefaultBattleAiPolicies,
            lootPoolsJson: lootPoolsJson ?? DefaultBattleLootPools,
            enemiesJson: enemiesJson ?? DefaultBattleEnemies,
            encountersJson: encountersJson ?? DefaultBattleEncounters);
}
