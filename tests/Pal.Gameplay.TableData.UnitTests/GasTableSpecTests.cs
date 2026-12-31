using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.gas;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class GasTableSpecTests
{
    [Fact]
    public void ToGasSpec_CommittedOutputJson_ProducesValidImmutableGasCatalogAndPassesOfflineValidation()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();

        GasCatalogSpec spec = db.ToGasSpec();

        Assert.Equal(GasValidationStatus.Valid, spec.ValidationReport.Status);
        Assert.True(spec.ValidationReport.IsValid);
        Assert.False(spec.ValidationReport.HasErrors);
        Assert.False(spec.ValidationReport.HasWarnings);

        // Re-running GAS native offline validator independently confirms double insurance
        GasValidationReport independentReport = spec.Registry.Validate(spec.Attributes, spec.TagCatalog);
        Assert.Equal(GasValidationStatus.Valid, independentReport.Status);
        Assert.True(independentReport.IsValid);

        Assert.True(spec.TagCatalog.Contains("State.Status.Poison"));
        Assert.True(spec.TagCatalog.Contains("State.Status.Stun"));
        Assert.True(spec.TagCatalog.Contains("State.Buff.Focus"));
        Assert.True(spec.TagCatalog.Contains("State.Buff.DoubleStrike"));
        Assert.True(spec.TagCatalog.Contains("State.Buff.Defending"));
        Assert.True(spec.TagCatalog.Contains("Cooldown.Ability.Firebolt"));

        string[] expectedBattleTags =
        [
            "State.Buff.DoubleStrike",
            "State.Buff.Defending",
            "Ability.Element.Wind",
            "Ability.Element.Thunder",
            "Ability.Element.Water",
            "Ability.Element.Fire",
            "Ability.Element.Earth",
            "Ability.Element.Poison",
            "Battle.Immune.Element.Wind",
            "Battle.Immune.Element.Thunder",
            "Battle.Immune.Element.Water",
            "Battle.Immune.Element.Fire",
            "Battle.Immune.Element.Earth",
            "Battle.Immune.Element.Poison",
            "Battle.Weakness.Element.Wind",
            "Battle.Weakness.Element.Thunder",
            "Battle.Weakness.Element.Water",
            "Battle.Weakness.Element.Fire",
            "Battle.Weakness.Element.Earth",
            "Battle.Weakness.Element.Poison",
            "Battle.Resist.Element.Wind",
            "Battle.Resist.Element.Thunder",
            "Battle.Resist.Element.Water",
            "Battle.Resist.Element.Fire",
            "Battle.Resist.Element.Earth",
            "Battle.Resist.Element.Poison",
        ];
        foreach (string tagId in expectedBattleTags)
        {
            Assert.True(spec.TagCatalog.Contains(tagId), $"Missing battle GameplayTag '{tagId}'.");
            GameplayTagEntrySpec tagEntry = db.GetGameplayTag(tagId);
            Assert.False(string.IsNullOrWhiteSpace(db.ResolveText(tagEntry.NameKey, TableDatabase.DefaultLanguage)));
        }

        string[] expectedCanonicalAttributes =
        [
            "MaxHP",
            "HP",
            "MaxMP",
            "MP",
            "ATK",
            "MAG",
            "DEF",
            "SPD",
            "FLEE",
            "RES_WIND",
            "RES_THUNDER",
            "RES_WATER",
            "RES_FIRE",
            "RES_EARTH",
            "RES_POISON",
        ];
        Assert.Equal(18, spec.Attributes.Count);
        Assert.True(spec.Attributes.Contains("HP"));
        Assert.Equal("MaxHP", spec.Attributes.GetDefinition("HP").MaxAttributeId);
        Assert.True(spec.AttributeSets.ContainsKey("combat_default"));
        AttributeSetDefinition combatDefault = spec.GetAttributeSet("combat_default");
        Assert.Equal(15, combatDefault.Count);
        foreach (string attrId in expectedCanonicalAttributes)
        {
            Assert.True(spec.Attributes.Contains(attrId), $"Missing attribute '{attrId}' in gas.TbAttribute.");
            Assert.True(combatDefault.Contains(attrId), $"Missing attribute '{attrId}' in combat_default.");
        }

        Assert.True(spec.AttributeSets.ContainsKey("rpg_character"));
        Assert.Equal(9, spec.GetAttributeSet("rpg_character").Count);

        string[] resistanceAttributes =
        [
            "RES_WIND",
            "RES_THUNDER",
            "RES_WATER",
            "RES_FIRE",
            "RES_EARTH",
            "RES_POISON",
        ];
        foreach (string resAttrId in resistanceAttributes)
        {
            AttributeDefinition def = combatDefault.GetDefinition(resAttrId);
            Assert.Equal(0.0, def.DefaultBaseValue);
            Assert.Equal(0.0, def.MinValue);
            Assert.Equal(100.0, def.MaxValue);
            Assert.True(def.ClampBaseValue);
        }

        Assert.Equal(expectedCanonicalAttributes, BattleAttributeIds.CanonicalCombatAttributes);
        Assert.Equal(resistanceAttributes, BattleAttributeIds.ResistanceAttributes);
        Assert.False(BattleAttributeIds.CanonicalCombatAttributes is List<string>);
        Assert.False(BattleAttributeIds.ResistanceAttributes is List<string>);
        Assert.True(spec.TagCatalog.Contains(BattleTagIds.StateBuffDoubleStrike));
        Assert.True(spec.TagCatalog.Contains(BattleTagIds.StateBuffDefending));
        Assert.True(spec.TagCatalog.Contains(BattleTagIds.AbilityElementPoison));
        Assert.True(spec.TagCatalog.Contains(BattleTagIds.BattleImmuneElementFire));
        Assert.True(spec.TagCatalog.Contains(BattleTagIds.BattleWeaknessElementWater));
        Assert.True(spec.TagCatalog.Contains(BattleTagIds.BattleResistElementPoison));

        Assert.Equal(15, spec.Registry.EffectCount);
        Assert.Equal(5, spec.Registry.AbilityCount);

        var fireboltAbility = spec.Registry.GetAbility("ability_firebolt");
        Assert.Equal("effect_cd_firebolt", fireboltAbility.CooldownEffectId);
        Assert.Single(fireboltAbility.Costs);
        Assert.Equal("MP", fireboltAbility.Costs[0].AttributeId);
        Assert.Equal(15.0, fireboltAbility.Costs[0].Amount);
        Assert.Equal(["effect_firebolt_damage"], fireboltAbility.TargetEffects);

        var fireboltMeta = spec.AbilityMetadata["ability_firebolt"];
        Assert.Equal("火球术", db.ResolveText(fireboltMeta.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal("res://icons/placeholder_firebolt.tres", fireboltMeta.IconResPath);
        Assert.Equal("cue.combat.hit", fireboltMeta.CastCueId);
        Assert.Equal(AbilityFlags.RequiresTarget | AbilityFlags.CanCastInCombat, fireboltMeta.Flags);

        Assert.Throws<KeyNotFoundException>(() => spec.GetAttributeSet("unknown_set"));
    }

    [Fact]
    public void ToGasSpec_CommittedOutputJson_DrivesRealAbilitySystemCastEffectsCooldownAndStepping()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        GasCatalogSpec spec = db.ToGasSpec();

        AbilitySystemDefinition systemDef = spec.CreateAbilitySystemDefinition("combat_default");
        var caster = new AbilitySystem("hero_xiaoyao", systemDef);
        var target = new AbilitySystem("enemy_bandit", systemDef);

        var grantSource = new GrantSource("loadout_default", "Character");
        Assert.True(caster.Abilities.GrantAbility("ability_firebolt", grantSource).IsSuccess);
        Assert.True(caster.Abilities.GrantAbility("ability_poison_strike", grantSource).IsSuccess);
        Assert.True(caster.Abilities.GrantAbility("ability_heal_pulse", grantSource).IsSuccess);

        // 1. Cast ability_firebolt: deducts MP (50 -> 35), applies instant HP damage (100 -> 65), starts 2-step cooldown
        AbilityActivationResult firebolt1 = caster.Abilities.ActivateAbility(
            "ability_firebolt",
            new AbilityActivationContext(targets: [target]));
        Assert.True(firebolt1.IsSuccess);
        Assert.True(firebolt1.WasCommitted);
        Assert.Equal(35.0, caster.Attributes.GetCurrentValue("MP").Value);
        Assert.Equal(65.0, target.Attributes.GetCurrentValue("HP").Value);
        Assert.True(caster.Tags.HasTag(new GameplayTag("Cooldown.Ability.Firebolt")));

        // Immediate re-cast fails due to cooldown tag in ActivationQuery; MP unchanged
        AbilityActivationResult fireboltBlocked = caster.Abilities.ActivateAbility(
            "ability_firebolt",
            new AbilityActivationContext(targets: [target]));
        Assert.True(fireboltBlocked.IsFailure);
        Assert.False(fireboltBlocked.WasCommitted);
        Assert.Equal(GasFailureReason.ActivationRequirementNotMet, fireboltBlocked.FailureReason);
        Assert.Equal(35.0, caster.Attributes.GetCurrentValue("MP").Value);

        // Step 1: still on cooldown; Step 2: cooldown expires
        caster.AdvanceStep(1);
        Assert.True(caster.Tags.HasTag(new GameplayTag("Cooldown.Ability.Firebolt")));
        caster.AdvanceStep(1);
        Assert.False(caster.Tags.HasTag(new GameplayTag("Cooldown.Ability.Firebolt")));

        AbilityActivationResult firebolt2 = caster.Abilities.ActivateAbility(
            "ability_firebolt",
            new AbilityActivationContext(targets: [target]));
        Assert.True(firebolt2.IsSuccess);
        Assert.Equal(20.0, caster.Attributes.GetCurrentValue("MP").Value);
        Assert.Equal(30.0, target.Attributes.GetCurrentValue("HP").Value);

        // 2. Cast ability_poison_strike: deducts MP (20 -> 10), grants State.Status.Poison, DEF -5, periodic HP -10/step
        AbilityActivationResult poisonCast = caster.Abilities.ActivateAbility(
            "ability_poison_strike",
            new AbilityActivationContext(targets: [target]));
        Assert.True(poisonCast.IsSuccess);
        Assert.Equal(10.0, caster.Attributes.GetCurrentValue("MP").Value);
        Assert.True(target.Tags.HasTag(new GameplayTag("State.Status.Poison")));
        Assert.Equal(10.0, target.Attributes.GetBaseValue("DEF").Value);
        Assert.Equal(5.0, target.Attributes.GetCurrentValue("DEF").Value);

        // Step 1: periodic poison tick reduces target HP from 30 -> 20
        target.AdvanceStep(1);
        Assert.Equal(20.0, target.Attributes.GetCurrentValue("HP").Value);
        Assert.True(target.Tags.HasTag(new GameplayTag("State.Status.Poison")));

        // Re-applying effect_poison_dot stacks (DEF: 10 - 5 - 5 = 0) and refreshes duration to 3 steps
        EffectApplyResult secondPoison = target.Effects.ApplyEffect(
            "effect_poison_dot",
            new GrantSource("extra_poison", "Effect"));
        Assert.True(secondPoison.IsSuccess);
        Assert.Equal(0.0, target.Attributes.GetCurrentValue("DEF").Value);

        // Advance 3 steps: both stacks expire (HP clamps at 0), tag removed, DEF restored to 10
        target.AdvanceStep(3);
        Assert.False(target.Tags.HasTag(new GameplayTag("State.Status.Poison")));
        Assert.Equal(0.0, target.Attributes.GetCurrentValue("HP").Value);
        Assert.Equal(10.0, target.Attributes.GetCurrentValue("DEF").Value);

        // 3. Parameterized heal + dispel via ability_heal_pulse on a fresh poisoned hero
        var woundedHero = new AbilitySystem("hero_linger", systemDef);
        Assert.True(woundedHero.Abilities.GrantAbility("ability_heal_pulse", grantSource).IsSuccess);
        Assert.True(woundedHero.Effects.ApplyEffect("effect_firebolt_damage", new GrantSource("trap", "World")).IsSuccess);
        Assert.True(woundedHero.Effects.ApplyEffect("effect_poison_dot", new GrantSource("trap", "World")).IsSuccess);
        Assert.Equal(65.0, woundedHero.Attributes.GetCurrentValue("HP").Value);
        Assert.True(woundedHero.Tags.HasTag(new GameplayTag("State.Status.Poison")));

        // Heal with explicit parameter heal_amount = 25 -> HP 65 -> 90, MP 50 -> 30, Poison dispelled
        AbilityActivationResult healResult = woundedHero.Abilities.ActivateAbility(
            "ability_heal_pulse",
            new AbilityActivationContext(parameters: [new KeyValuePair<string, double>("heal_amount", 25.0)]));
        Assert.True(healResult.IsSuccess);
        Assert.Equal(30.0, woundedHero.Attributes.GetCurrentValue("MP").Value);
        Assert.Equal(90.0, woundedHero.Attributes.GetCurrentValue("HP").Value);
        Assert.False(woundedHero.Tags.HasTag(new GameplayTag("State.Status.Poison")));

        // Second heal without parameter uses default_value = 40 and clamps HP to MaxHP (100)
        AbilityActivationResult healDefaultResult = woundedHero.Abilities.ActivateAbility("ability_heal_pulse");
        Assert.True(healDefaultResult.IsSuccess);
        Assert.Equal(10.0, woundedHero.Attributes.GetCurrentValue("MP").Value);
        Assert.Equal(100.0, woundedHero.Attributes.GetCurrentValue("HP").Value);

        // 4. Infinite buff + Multiply modifier + ImmunityQuery
        EffectApplyResult focusResult = woundedHero.Effects.ApplyEffect(
            "effect_battle_focus",
            new GrantSource("stance", "Buff"));
        Assert.True(focusResult.IsSuccess);
        Assert.True(woundedHero.Tags.HasTag(new GameplayTag("State.Buff.Focus")));
        Assert.Equal(24.0, woundedHero.Attributes.GetCurrentValue("ATK").Value);

        EffectApplyResult stunWhileImmune = woundedHero.Effects.ApplyEffect(
            "effect_stun_debuff",
            new GrantSource("enemy", "Debuff"));
        Assert.True(stunWhileImmune.IsFailure);
        Assert.Equal(GasFailureReason.BlockedByImmunity, stunWhileImmune.FailureReason);
        Assert.False(woundedHero.Tags.HasTag(new GameplayTag("State.Status.Stun")));
    }

    [Fact]
    public void ToGasSpec_InMemoryDelegate_CoversCompositeTagQueriesOverrideOpAndDrivesAbilitySystem()
    {
        TableDatabase db = LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_focus_override",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": 2,
                "effect_tags": ["State.Buff.Focus"],
                "application_query": {
                  "$type": "AndQuery",
                  "children": [
                    {
                      "$type": "OrQuery",
                      "children": [
                        { "$type": "AllTagsQuery", "match_mode": 0, "tags": ["State.Ready"] },
                        { "$type": "NotQuery", "operand": { "$type": "AnyTagsQuery", "match_mode": 1, "tags": ["State.Status.Stun"] } }
                      ]
                    }
                  ]
                },
                "instant_changes": [],
                "modifiers": [
                  {
                    "attribute_id": "ATK",
                    "operation": 2,
                    "magnitude": { "$type": "ConstantMagnitude", "value": 99.0 },
                    "priority": 10
                  }
                ],
                "granted_tags": ["State.Buff.Focus"],
                "stacking_policy": 1,
                "max_stacks": 1,
                "cue_id": "cue.hit",
                "icon_path": "icons/a.tres"
              }
            ]
            """,
            abilitiesJson: """
            [
              {
                "id": "ability_focus_burst",
                "name_key": "t.ability",
                "desc_key": "t.ability",
                "icon_path": "icons/a.tres",
                "cast_cue_id": "cue.hit",
                "flags": 6,
                "activation_match_mode": 0,
                "required_tags": ["State.Ready"],
                "blocked_tags": ["State.Status.Stun"],
                "cost_attribute_id": null,
                "cost_amount": 0,
                "cooldown_effect_id": null,
                "self_effect_ids": ["effect_focus_override"],
                "target_effect_ids": []
              }
            ]
            """);

        GasCatalogSpec spec = db.ToGasSpec();
        Assert.Equal(GasValidationStatus.Valid, spec.ValidationReport.Status);

        var actor = new AbilitySystem("mem_actor", spec.DefaultAbilitySystemDefinition);
        Assert.True(actor.Abilities.GrantAbility("ability_focus_burst", new GrantSource("mem", "Test")).IsSuccess);

        // Missing required tag State.Ready -> activation blocked
        AbilityActivationResult beforeReady = actor.Abilities.ActivateAbility("ability_focus_burst");
        Assert.True(beforeReady.IsFailure);
        Assert.Equal(GasFailureReason.ActivationRequirementNotMet, beforeReady.FailureReason);

        // Grant State.Ready -> activation succeeds and overrides ATK to 99
        Assert.True(actor.Tags.Grant(new GameplayTag("State.Ready"), new GrantSource("init", "Test")).IsSuccess);
        AbilityActivationResult afterReady = actor.Abilities.ActivateAbility("ability_focus_burst");
        Assert.True(afterReady.IsSuccess);
        Assert.Equal(99.0, actor.Attributes.GetCurrentValue("ATK").Value);
        Assert.True(actor.Tags.HasTag(new GameplayTag("State.Buff.Focus")));

        actor.AdvanceStep(2);
        Assert.Equal(20.0, actor.Attributes.GetCurrentValue("ATK").Value);
        Assert.False(actor.Tags.HasTag(new GameplayTag("State.Buff.Focus")));
    }

    [Fact]
    public void ToGasSpec_DomainInvalidInputs_FailClosedWithDiagnostics()
    {
        // 1. Invalid GameplayTag syntax
        TableDatabase badTagDb = LoadValidInMemoryGasTables(
            tagsJson: """[{"id":".Bad..Tag","name_key":"t.tag"}]""");
        var badTagEx = Assert.Throws<TableDataLoadException>(() => badTagDb.ToGasSpec());
        Assert.Contains("TbGameplayTag", badTagEx.Message, StringComparison.Ordinal);

        // 2. Cyclic MaxAttributeId in gas.TbAttribute (A -> B -> A)
        TableDatabase cyclicAttrDb = LoadValidInMemoryGasTables(
            attributesJson: """
            [
              {"id":"AttrA","name_key":"t.attr","default_base_value":10,"min_value":0,"max_attribute_id":"AttrB","clamp_base_value":true,"icon_path":"icons/a.tres"},
              {"id":"AttrB","name_key":"t.attr","default_base_value":10,"min_value":0,"max_attribute_id":"AttrA","clamp_base_value":true,"icon_path":"icons/a.tres"}
            ]
            """,
            attributeSetsJson: "[]",
            effectsJson: "[]",
            abilitiesJson: "[]");
        var cyclicEx = Assert.Throws<TableDataLoadException>(() => cyclicAttrDb.ToGasSpec());
        Assert.Contains("gas.TbAttribute", cyclicEx.Message, StringComparison.Ordinal);

        // 3. AttributeSet omits dynamic upper-bound dependency (HP without MaxHP)
        TableDatabase brokenSetDb = LoadValidInMemoryGasTables(
            attributeSetsJson: """[{"id":"broken_set","name_key":"t.set","attribute_ids":["HP"]}]""",
            effectsJson: "[]",
            abilitiesJson: "[]");
        var brokenSetEx = Assert.Throws<TableDataLoadException>(() => brokenSetDb.ToGasSpec());
        Assert.Contains("broken_set", brokenSetEx.Message, StringComparison.Ordinal);

        // 4. Duration effect missing duration_steps (caught by GAS offline validator)
        TableDatabase missingDurationDb = LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_bad_duration",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": null,
                "effect_tags": [],
                "instant_changes": [],
                "modifiers": [],
                "granted_tags": ["State.Buff.Focus"],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """,
            abilitiesJson: "[]");
        var missingDurationEx = Assert.Throws<TableDataLoadException>(() => missingDurationDb.ToGasSpec());
        Assert.Contains("effect_bad_duration", missingDurationEx.Message, StringComparison.Ordinal);
        Assert.Contains("DurationSteps", missingDurationEx.Message, StringComparison.Ordinal);

        // 5. Instant effect declaring ongoing granted_tags (caught by GAS offline validator)
        TableDatabase badInstantDb = LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_bad_instant",
                "name_key": "t.effect",
                "duration_policy": 0,
                "effect_tags": [],
                "instant_changes": [],
                "modifiers": [],
                "granted_tags": ["State.Buff.Focus"],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """,
            abilitiesJson: "[]");
        var badInstantEx = Assert.Throws<TableDataLoadException>(() => badInstantDb.ToGasSpec());
        Assert.Contains("effect_bad_instant", badInstantEx.Message, StringComparison.Ordinal);

        // 6. Ability cooldown_effect_id points to Instant effect instead of Duration (caught by GAS validator)
        TableDatabase badCooldownDb = LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_instant_only",
                "name_key": "t.effect",
                "duration_policy": 0,
                "effect_tags": [],
                "instant_changes": [{"attribute_id":"HP","operation":0,"magnitude":{"$type":"ConstantMagnitude","value":-5}}],
                "modifiers": [],
                "granted_tags": [],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """,
            abilitiesJson: """
            [
              {
                "id": "ability_bad_cd",
                "name_key": "t.ability",
                "desc_key": "t.ability",
                "icon_path": "icons/a.tres",
                "flags": 4,
                "activation_match_mode": 0,
                "required_tags": [],
                "blocked_tags": [],
                "cost_attribute_id": null,
                "cost_amount": 0,
                "cooldown_effect_id": "effect_instant_only",
                "self_effect_ids": [],
                "target_effect_ids": []
              }
            ]
            """);
        var badCooldownEx = Assert.Throws<TableDataLoadException>(() => badCooldownDb.ToGasSpec());
        Assert.Contains("ability_bad_cd", badCooldownEx.Message, StringComparison.Ordinal);
        Assert.Contains("CooldownEffect", badCooldownEx.Message, StringComparison.Ordinal);

        // 7. StackingPolicy mismatch (None with max_stacks set, or LimitStacks with null max_stacks)
        TableDatabase badStackNoneDb = LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_bad_stack",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": 2,
                "effect_tags": [],
                "instant_changes": [],
                "modifiers": [],
                "granted_tags": [],
                "stacking_policy": 0,
                "max_stacks": 2,
                "icon_path": "icons/a.tres"
              }
            ]
            """,
            abilitiesJson: "[]");
        var badStackEx = Assert.Throws<TableDataLoadException>(() => badStackNoneDb.ToGasSpec());
        Assert.Contains("max_stacks", badStackEx.Message, StringComparison.Ordinal);

        // 8. Ability cost mismatch (cost_amount > 0 without cost_attribute_id)
        TableDatabase badCostDb = LoadValidInMemoryGasTables(
            effectsJson: "[]",
            abilitiesJson: """
            [
              {
                "id": "ability_bad_cost",
                "name_key": "t.ability",
                "desc_key": "t.ability",
                "icon_path": "icons/a.tres",
                "flags": 4,
                "activation_match_mode": 0,
                "required_tags": [],
                "blocked_tags": [],
                "cost_attribute_id": null,
                "cost_amount": 10,
                "cooldown_effect_id": null,
                "self_effect_ids": [],
                "target_effect_ids": []
              }
            ]
            """);
        var badCostEx = Assert.Throws<TableDataLoadException>(() => badCostDb.ToGasSpec());
        Assert.Contains("cost_attribute_id", badCostEx.Message, StringComparison.Ordinal);

        // 9. Undeclared tag referenced by effect (caught by GAS offline validator against TagCatalog)
        TableDatabase undeclaredTagDb = LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_unknown_tag",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": 2,
                "effect_tags": ["State.Undeclared.Tag"],
                "instant_changes": [],
                "modifiers": [],
                "granted_tags": [],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """,
            abilitiesJson: "[]");
        var undeclaredTagEx = Assert.Throws<TableDataLoadException>(() => undeclaredTagDb.ToGasSpec());
        Assert.Contains("State.Undeclared.Tag", undeclaredTagEx.Message, StringComparison.Ordinal);

        // 10. Empty tags list inside TagQueryExpr fails closed
        TableDatabase emptyQueryDb = LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_empty_query",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": 2,
                "effect_tags": [],
                "application_query": { "$type": "AllTagsQuery", "match_mode": 0, "tags": [] },
                "instant_changes": [],
                "modifiers": [],
                "granted_tags": [],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """,
            abilitiesJson: "[]");
        var emptyQueryEx = Assert.Throws<TableDataLoadException>(() => emptyQueryDb.ToGasSpec());
        Assert.Contains("application_query", emptyQueryEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToGasSpec_UndefinedAbilityFlagsAndSchemaUpperBounds_FailClosed()
    {
        const string badFlagsAbilityJson = """
        [
          {
            "id": "ability_bad_flags",
            "name_key": "t.ability",
            "desc_key": "t.ability",
            "icon_path": "icons/a.tres",
            "flags": 32,
            "activation_match_mode": 0,
            "required_tags": [],
            "blocked_tags": [],
            "cost_attribute_id": null,
            "cost_amount": 0,
            "cooldown_effect_id": null,
            "self_effect_ids": [],
            "target_effect_ids": []
          }
        ]
        """;

        // 1. Caught during TableDataLoader.Load
        var loadFlagsEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryGasTables(abilitiesJson: badFlagsAbilityJson));
        Assert.Contains("AbilityFlags", loadFlagsEx.Message, StringComparison.Ordinal);

        // 2. Also caught directly by GasTableMapper.ToSpec when bypassing TableDataLoader
        Tables rawTables = BuildRawGasTables(abilitiesJson: badFlagsAbilityJson);
        var mapperFlagsEx = Assert.Throws<TableDataLoadException>(() => GasTableMapper.ToSpec(rawTables));
        Assert.Contains("AbilityFlags", mapperFlagsEx.Message, StringComparison.Ordinal);

        // 3. Ability cost_amount > 9999
        var badCostRangeEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryGasTables(
            abilitiesJson: """
            [
              {
                "id": "ability_huge_cost",
                "name_key": "t.ability",
                "desc_key": "t.ability",
                "icon_path": "icons/a.tres",
                "flags": 4,
                "activation_match_mode": 0,
                "required_tags": [],
                "blocked_tags": [],
                "cost_attribute_id": "HP",
                "cost_amount": 10000,
                "cooldown_effect_id": null,
                "self_effect_ids": [],
                "target_effect_ids": []
              }
            ]
            """));
        Assert.Contains("cost_amount", badCostRangeEx.Message, StringComparison.Ordinal);

        // 4. Effect duration_steps > 999
        var badDurationRangeEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_long_dur",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": 1000,
                "effect_tags": [],
                "instant_changes": [],
                "modifiers": [],
                "granted_tags": [],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """));
        Assert.Contains("duration_steps", badDurationRangeEx.Message, StringComparison.Ordinal);

        // 5. Effect max_stacks > 99
        var badStacksRangeEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_huge_stacks",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": 2,
                "effect_tags": [],
                "instant_changes": [],
                "modifiers": [],
                "granted_tags": [],
                "stacking_policy": 1,
                "max_stacks": 100,
                "icon_path": "icons/a.tres"
              }
            ]
            """));
        Assert.Contains("max_stacks", badStacksRangeEx.Message, StringComparison.Ordinal);

        // 6. Modifier priority > 100
        var badPriorityRangeEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_bad_prio",
                "name_key": "t.effect",
                "duration_policy": 1,
                "duration_steps": 2,
                "effect_tags": [],
                "instant_changes": [],
                "modifiers": [
                  {"attribute_id":"ATK","operation":0,"magnitude":{"$type":"ConstantMagnitude","value":5},"priority":101}
                ],
                "granted_tags": [],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """));
        Assert.Contains("priority", badPriorityRangeEx.Message, StringComparison.Ordinal);

        // 7. ConstantMagnitude value > 99999
        var badMagnitudeRangeEx = Assert.Throws<TableDataLoadException>(() => LoadValidInMemoryGasTables(
            effectsJson: """
            [
              {
                "id": "effect_huge_mag",
                "name_key": "t.effect",
                "duration_policy": 0,
                "effect_tags": [],
                "instant_changes": [
                  {"attribute_id":"HP","operation":0,"magnitude":{"$type":"ConstantMagnitude","value":100000}}
                ],
                "modifiers": [],
                "granted_tags": [],
                "stacking_policy": 0,
                "icon_path": "icons/a.tres"
              }
            ]
            """));
        Assert.Contains("value", badMagnitudeRangeEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToGasSpec_DefaultAndNullExecutorResolver_LeavesAllCustomExecutionsNull()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();

        GasCatalogSpec defaultSpec = db.ToGasSpec();
        GasCatalogSpec nullSpec = db.ToGasSpec(executorResolver: null);

        Assert.True(defaultSpec.ValidationReport.IsValid);
        Assert.True(nullSpec.ValidationReport.IsValid);
        foreach (string abilityId in new[] { "ability_firebolt", "ability_poison_strike", "ability_heal_pulse" })
        {
            Assert.Null(defaultSpec.Registry.GetAbility(abilityId).CustomExecution);
            Assert.Null(nullSpec.Registry.GetAbility(abilityId).CustomExecution);
        }

        Tables rawTables = BuildRawGasTablesWithAbilities("ability_plain");

        GasCatalogSpec mapperDefaultSpec = GasTableMapper.ToSpec(rawTables);
        GasCatalogSpec mapperNullSpec = GasTableMapper.ToSpec(rawTables, executorResolver: null);

        Assert.True(mapperDefaultSpec.ValidationReport.IsValid);
        Assert.True(mapperNullSpec.ValidationReport.IsValid);
        Assert.Null(mapperDefaultSpec.Registry.GetAbility("ability_plain").CustomExecution);
        Assert.Null(mapperNullSpec.Registry.GetAbility("ability_plain").CustomExecution);
    }

    [Fact]
    public void ToGasSpec_WithExecutorResolver_BindsMatchedAbilityAndExecutesWithRealAbilitySystem()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        var resolvedAbilityIds = new List<string>();
        var fireboltHandler = new RecordingExecutionHandler();

        GasCatalogSpec spec = db.ToGasSpec(abilityId =>
        {
            resolvedAbilityIds.Add(abilityId);
            return string.Equals(abilityId, "ability_firebolt", StringComparison.Ordinal)
                ? fireboltHandler.Execute
                : null;
        });

        Assert.True(spec.ValidationReport.IsValid);
        Assert.Equal(
            ["ability_firebolt", "ability_poison_strike", "ability_heal_pulse", "ability_sword_slash", "ability_ward_aura"],
            resolvedAbilityIds);
        Assert.NotNull(spec.Registry.GetAbility("ability_firebolt").CustomExecution);
        Assert.Null(spec.Registry.GetAbility("ability_poison_strike").CustomExecution);
        Assert.Null(spec.Registry.GetAbility("ability_heal_pulse").CustomExecution);

        AbilitySystemDefinition systemDef = spec.CreateAbilitySystemDefinition("combat_default");
        var caster = new AbilitySystem("hero_xiaoyao", systemDef);
        var target = new AbilitySystem("enemy_bandit", systemDef);
        var grantSource = new GrantSource("loadout_default", "Character");
        Assert.True(caster.Abilities.GrantAbility("ability_firebolt", grantSource).IsSuccess);
        Assert.True(caster.Abilities.GrantAbility("ability_poison_strike", grantSource).IsSuccess);

        var userContext = new object();
        AbilityActivationResult fireboltResult = caster.Abilities.ActivateAbility(
            "ability_firebolt",
            new AbilityActivationContext(
                targets: [target],
                parameters: [new KeyValuePair<string, double>("bonus_scale", 1.5)],
                userContext: userContext));

        Assert.True(fireboltResult.IsSuccess);
        Assert.True(fireboltResult.WasCommitted);
        Assert.True(fireboltResult.CustomExecutionInvoked);
        Assert.Equal(1, fireboltHandler.InvocationCount);
        Assert.Equal("ability_firebolt", fireboltHandler.LastAbilityId);
        Assert.Same(caster, fireboltHandler.LastCaster);
        Assert.Same(target, Assert.Single(fireboltHandler.LastTargets!));
        Assert.Equal(1.5, fireboltHandler.LastBonusScale);
        Assert.Same(userContext, fireboltHandler.LastUserContext);
        Assert.Equal(35.0, fireboltHandler.ObservedCasterMpDuringCallback);
        Assert.True(fireboltHandler.ObservedCooldownTagDuringCallback);
        Assert.Equal(65.0, fireboltHandler.ObservedTargetHpDuringCallback);

        // Cooldown-blocked activation must not commit or invoke custom execution
        AbilityActivationResult blockedResult = caster.Abilities.ActivateAbility(
            "ability_firebolt",
            new AbilityActivationContext(targets: [target]));
        Assert.True(blockedResult.IsFailure);
        Assert.False(blockedResult.WasCommitted);
        Assert.False(blockedResult.CustomExecutionInvoked);
        Assert.Equal(1, fireboltHandler.InvocationCount);

        // Unmatched pure-declarative ability continues executing normally without custom execution
        AbilityActivationResult poisonResult = caster.Abilities.ActivateAbility(
            "ability_poison_strike",
            new AbilityActivationContext(targets: [target]));
        Assert.True(poisonResult.IsSuccess);
        Assert.True(poisonResult.WasCommitted);
        Assert.False(poisonResult.CustomExecutionInvoked);
        Assert.True(target.Tags.HasTag(new GameplayTag("State.Status.Poison")));
        Assert.Equal(1, fireboltHandler.InvocationCount);

        // Direct GasTableMapper.ToSpec entry also binds matched ability and leaves unmatched null
        Tables rawTables = BuildRawGasTablesWithAbilities("ability_custom", "ability_declarative");

        AbilityExecutionCallback customCallback = _ => { };
        GasCatalogSpec mapperSpec = GasTableMapper.ToSpec(
            rawTables,
            abilityId => string.Equals(abilityId, "ability_custom", StringComparison.Ordinal) ? customCallback : null);

        Assert.Same(customCallback, mapperSpec.Registry.GetAbility("ability_custom").CustomExecution);
        Assert.Null(mapperSpec.Registry.GetAbility("ability_declarative").CustomExecution);
    }

    [Fact]
    public void ToGasSpec_WhenExecutorResolverThrows_FailsClosedWithTableDataLoadException()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        var rootCause = new InvalidOperationException("Handler registry is not initialized.");

        var wrappedFromDb = Assert.Throws<TableDataLoadException>(() =>
            db.ToGasSpec(abilityId =>
                string.Equals(abilityId, "ability_poison_strike", StringComparison.Ordinal)
                    ? throw rootCause
                    : null));
        Assert.Contains("ability_poison_strike", wrappedFromDb.Message, StringComparison.Ordinal);
        Assert.Same(rootCause, wrappedFromDb.InnerException);

        var expectedLoadEx = new TableDataLoadException("Custom handler registration error for ability_heal_pulse.");
        var passthroughFromDb = Assert.Throws<TableDataLoadException>(() =>
            db.ToGasSpec(abilityId =>
                string.Equals(abilityId, "ability_heal_pulse", StringComparison.Ordinal)
                    ? throw expectedLoadEx
                    : null));
        Assert.Same(expectedLoadEx, passthroughFromDb);

        Tables rawTables = BuildRawGasTablesWithAbilities("ability_broken");

        var mapperRootCause = new KeyNotFoundException("Missing handler key.");
        var wrappedFromMapper = Assert.Throws<TableDataLoadException>(() =>
            GasTableMapper.ToSpec(rawTables, _ => throw mapperRootCause));
        Assert.Contains("ability_broken", wrappedFromMapper.Message, StringComparison.Ordinal);
        Assert.Same(mapperRootCause, wrappedFromMapper.InnerException);

        var mapperLoadEx = new TableDataLoadException("Explicit load error for ability_broken.");
        var passthroughFromMapper = Assert.Throws<TableDataLoadException>(() =>
            GasTableMapper.ToSpec(rawTables, _ => throw mapperLoadEx));
        Assert.Same(mapperLoadEx, passthroughFromMapper);
    }

    [Theory]
    [InlineData("RES_WIND")]
    [InlineData("RES_THUNDER")]
    [InlineData("RES_WATER")]
    [InlineData("RES_FIRE")]
    [InlineData("RES_EARTH")]
    [InlineData("RES_POISON")]
    public void ToGasSpec_ResistanceAttributesOutOfRangeOrUnbounded_FailClosedSymmetrically(string resistanceAttrId)
    {
        // 1. default_base_value > 100
        AssertGasAttributeInvalidSymmetrically(
            $$"""[{"id":"{{resistanceAttrId}}","name_key":"t.attr","default_base_value":101,"min_value":0,"max_value":100,"clamp_base_value":true,"icon_path":"icons/a.tres"}]""",
            expectedTokens: [$"gas.TbAttribute['{resistanceAttrId}']", "default_base_value"]);

        // 2. default_base_value < 0
        AssertGasAttributeInvalidSymmetrically(
            $$"""[{"id":"{{resistanceAttrId}}","name_key":"t.attr","default_base_value":-1,"min_value":0,"max_value":100,"clamp_base_value":true,"icon_path":"icons/a.tres"}]""",
            expectedTokens: [$"gas.TbAttribute['{resistanceAttrId}']", "default_base_value"]);

        // 3. max_value > 100
        AssertGasAttributeInvalidSymmetrically(
            $$"""[{"id":"{{resistanceAttrId}}","name_key":"t.attr","default_base_value":0,"min_value":0,"max_value":101,"clamp_base_value":true,"icon_path":"icons/a.tres"}]""",
            expectedTokens: [$"gas.TbAttribute['{resistanceAttrId}']", "max_value"]);

        // 4. min_value missing (null)
        AssertGasAttributeInvalidSymmetrically(
            $$"""[{"id":"{{resistanceAttrId}}","name_key":"t.attr","default_base_value":0,"min_value":null,"max_value":100,"clamp_base_value":true,"icon_path":"icons/a.tres"}]""",
            expectedTokens: [$"gas.TbAttribute['{resistanceAttrId}']", "min_value"]);

        // 5. max_value missing (null)
        AssertGasAttributeInvalidSymmetrically(
            $$"""[{"id":"{{resistanceAttrId}}","name_key":"t.attr","default_base_value":0,"min_value":0,"max_value":null,"clamp_base_value":true,"icon_path":"icons/a.tres"}]""",
            expectedTokens: [$"gas.TbAttribute['{resistanceAttrId}']", "max_value"]);

        // 6. min_value > max_value
        AssertGasAttributeInvalidSymmetrically(
            $$"""[{"id":"{{resistanceAttrId}}","name_key":"t.attr","default_base_value":50,"min_value":60,"max_value":40,"clamp_base_value":true,"icon_path":"icons/a.tres"}]""",
            expectedTokens: [$"gas.TbAttribute['{resistanceAttrId}']", "min_value", "max_value"]);
    }

    [Fact]
    public void ToGasSpec_GeneralAttributeRangeInvariants_FailClosedSymmetrically()
    {
        // min_value > max_value
        AssertGasAttributeInvalidSymmetrically(
            """[{"id":"MAG","name_key":"t.attr","default_base_value":10,"min_value":50,"max_value":20,"clamp_base_value":false,"icon_path":"icons/a.tres"}]""",
            expectedTokens: ["gas.TbAttribute['MAG']", "min_value", "max_value"]);

        // default_base_value < min_value
        AssertGasAttributeInvalidSymmetrically(
            """[{"id":"SPD","name_key":"t.attr","default_base_value":0,"min_value":1,"max_value":999,"clamp_base_value":false,"icon_path":"icons/a.tres"}]""",
            expectedTokens: ["gas.TbAttribute['SPD']", "default_base_value"]);

        // default_base_value > max_value
        AssertGasAttributeInvalidSymmetrically(
            """[{"id":"FLEE","name_key":"t.attr","default_base_value":1000,"min_value":0,"max_value":999,"clamp_base_value":false,"icon_path":"icons/a.tres"}]""",
            expectedTokens: ["gas.TbAttribute['FLEE']", "default_base_value"]);
    }

    private static void AssertGasAttributeInvalidSymmetrically(string attributesJson, string[] expectedTokens)
    {
        var loadEx = Assert.Throws<TableDataLoadException>(() =>
            LoadValidInMemoryGasTables(
                attributesJson: attributesJson,
                attributeSetsJson: "[]"));
        foreach (string token in expectedTokens)
        {
            Assert.Contains(token, loadEx.Message, StringComparison.Ordinal);
        }

        Tables rawTables = BuildRawGasTables(
            attributesJson: attributesJson,
            attributeSetsJson: "[]");
        var mapEx = Assert.Throws<TableDataLoadException>(() => GasTableMapper.ToSpec(rawTables));
        foreach (string token in expectedTokens)
        {
            Assert.Contains(token, mapEx.Message, StringComparison.Ordinal);
        }
    }

    private sealed class RecordingExecutionHandler : IAbilityExecutionHandler
    {
        public int InvocationCount { get; private set; }

        public string? LastAbilityId { get; private set; }

        public AbilitySystem? LastCaster { get; private set; }

        public IReadOnlyList<AbilitySystem>? LastTargets { get; private set; }

        public double LastBonusScale { get; private set; }

        public object? LastUserContext { get; private set; }

        public double ObservedCasterMpDuringCallback { get; private set; }

        public bool ObservedCooldownTagDuringCallback { get; private set; }

        public double ObservedTargetHpDuringCallback { get; private set; }

        public void Execute(AbilityExecutionContext context)
        {
            InvocationCount++;
            LastAbilityId = context.Ability.AbilityId;
            LastCaster = context.Caster;
            LastTargets = context.Targets;
            LastBonusScale = context.Parameters["bonus_scale"];
            LastUserContext = context.UserContext;
            ObservedCasterMpDuringCallback = context.CasterAttributes.GetCurrentValue("MP").Value;
            ObservedCooldownTagDuringCallback = context.CasterTags.HasTag(new GameplayTag("Cooldown.Ability.Firebolt"));
            ObservedTargetHpDuringCallback = context.Targets[0].Attributes.GetCurrentValue("HP").Value;
        }
    }

    private const string DefaultGasTexts = """
    [
      {"key":"t.tag","zh_cn":"标签"},
      {"key":"t.cue","zh_cn":"提示"},
      {"key":"t.attr","zh_cn":"属性"},
      {"key":"t.set","zh_cn":"属性集"},
      {"key":"t.effect","zh_cn":"效果"},
      {"key":"t.ability","zh_cn":"能力"}
    ]
    """;

    private const string DefaultGasTags = """
    [
      {"id":"State.Ready","name_key":"t.tag"},
      {"id":"State.Status.Stun","name_key":"t.tag"},
      {"id":"State.Buff.Focus","name_key":"t.tag"}
    ]
    """;

    private const string DefaultGasCues = """
    [
      {"id":"cue.hit","name_key":"t.cue","asset_path":"cues/hit.tres"}
    ]
    """;

    private const string DefaultGasAttributes = """
    [
      {"id":"MaxHP","name_key":"t.attr","default_base_value":100,"min_value":1,"max_value":9999,"clamp_base_value":true,"icon_path":"icons/a.tres"},
      {"id":"HP","name_key":"t.attr","default_base_value":100,"min_value":0,"max_attribute_id":"MaxHP","clamp_base_value":true,"icon_path":"icons/a.tres"},
      {"id":"ATK","name_key":"t.attr","default_base_value":20,"min_value":0,"max_value":9999,"clamp_base_value":false,"icon_path":"icons/a.tres"}
    ]
    """;

    private const string DefaultGasAttributeSets = """
    [
      {"id":"default","name_key":"t.set","attribute_ids":["MaxHP","HP","ATK"]}
    ]
    """;

    private static TableDatabase LoadValidInMemoryGasTables(
        string? tagsJson = null,
        string? attributesJson = null,
        string? attributeSetsJson = null,
        string? effectsJson = null,
        string? abilitiesJson = null) =>
        TableDataTestFixtures.LoadInMemory(
            textsJson: DefaultGasTexts,
            tagsJson: tagsJson ?? DefaultGasTags,
            cuesJson: DefaultGasCues,
            attributesJson: attributesJson ?? DefaultGasAttributes,
            attributeSetsJson: attributeSetsJson ?? DefaultGasAttributeSets,
            effectsJson: effectsJson ?? "[]",
            abilitiesJson: abilitiesJson ?? "[]");

    private static Tables BuildRawGasTables(
        string? tagsJson = null,
        string? attributesJson = null,
        string? attributeSetsJson = null,
        string? effectsJson = null,
        string? abilitiesJson = null) =>
        TableDataTestFixtures.BuildRawTables(
            textsJson: DefaultGasTexts,
            tagsJson: tagsJson ?? DefaultGasTags,
            cuesJson: DefaultGasCues,
            attributesJson: attributesJson ?? DefaultGasAttributes,
            attributeSetsJson: attributeSetsJson ?? DefaultGasAttributeSets,
            effectsJson: effectsJson ?? "[]",
            abilitiesJson: abilitiesJson ?? "[]");

    private static Tables BuildRawGasTablesWithAbilities(params string[] abilityIds)
    {
        string entries = string.Join(
            ",",
            abilityIds.Select(id =>
                $$"""{"id":"{{id}}","name_key":"t.ability","desc_key":"t.ability","icon_path":"icons/a.tres","flags":1,"activation_match_mode":0,"required_tags":[],"blocked_tags":[],"cost_amount":0,"self_effect_ids":[],"target_effect_ids":[]}"""));
        return BuildRawGasTables(abilitiesJson: $"[{entries}]");
    }
}
