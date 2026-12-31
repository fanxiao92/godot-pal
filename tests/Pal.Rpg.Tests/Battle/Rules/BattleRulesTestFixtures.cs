using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Rules;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Tests.Battle.Setup;

namespace Pal.Rpg.Tests.Battle.Rules;

internal static class BattleRulesTestFixtures
{
    internal static BattleFormulaOptions DeterministicFormulaOptions { get; } = new()
    {
        BaseHitChanceBps = 10_000,
        MinHitChanceBps = 10_000,
        BaseCritChanceBps = 0,
        SpeedCritFactorBps = 0,
        VarianceMinBps = 10_000,
        VarianceMaxBps = 10_000,
    };

    internal static BattleFormulaOptions DeterministicGuaranteedEscapeFormulaOptions { get; } = new()
    {
        BaseHitChanceBps = 10_000,
        MinHitChanceBps = 10_000,
        BaseCritChanceBps = 0,
        SpeedCritFactorBps = 0,
        VarianceMinBps = 10_000,
        VarianceMaxBps = 10_000,
        BaseEscapeChanceBps = 10_000,
        MinEscapeChanceBps = 10_000,
        MaxEscapeChanceBps = 10_000,
    };

    internal static TableDatabase LoadCommittedTableDatabase()
        => BattleSetupTestFixtures.LoadCommittedTableDatabase();

    internal static BattlePartyMemberSetup CreatePartyMember(
        TableDatabase db,
        string unitId,
        int slot,
        int hp = 100,
        int maxHp = 100,
        int mp = 50,
        int maxMp = 50,
        int atk = 20,
        int mag = 10,
        int def = 10,
        int spd = 15,
        int flee = 10,
        int resWind = 0,
        int resThunder = 0,
        int resWater = 0,
        int resFire = 0,
        int resEarth = 0,
        int resPoison = 0,
        IEnumerable<string>? abilityIds = null,
        IEnumerable<string>? initialTags = null,
        IEnumerable<string>? initialEffectIds = null)
    {
        AbilitySystemDefinition defn = db.ToGasSpec().CreateAbilitySystemDefinition(BattleAttributeIds.CombatDefaultAttributeSetId);
        var gas = new AbilitySystem(unitId, defn);
        using (gas.BeginBatch())
        {
            gas.Attributes.SetBaseValue(BattleAttributeIds.MaxHp, maxHp);
            gas.Attributes.SetBaseValue(BattleAttributeIds.Hp, hp);
            gas.Attributes.SetBaseValue(BattleAttributeIds.MaxMp, maxMp);
            gas.Attributes.SetBaseValue(BattleAttributeIds.Mp, mp);
            gas.Attributes.SetBaseValue(BattleAttributeIds.Atk, atk);
            gas.Attributes.SetBaseValue(BattleAttributeIds.Mag, mag);
            gas.Attributes.SetBaseValue(BattleAttributeIds.Def, def);
            gas.Attributes.SetBaseValue(BattleAttributeIds.Spd, spd);
            gas.Attributes.SetBaseValue(BattleAttributeIds.Flee, flee);
            gas.Attributes.SetBaseValue(BattleAttributeIds.ResWind, resWind);
            gas.Attributes.SetBaseValue(BattleAttributeIds.ResThunder, resThunder);
            gas.Attributes.SetBaseValue(BattleAttributeIds.ResWater, resWater);
            gas.Attributes.SetBaseValue(BattleAttributeIds.ResFire, resFire);
            gas.Attributes.SetBaseValue(BattleAttributeIds.ResEarth, resEarth);
            gas.Attributes.SetBaseValue(BattleAttributeIds.ResPoison, resPoison);
        }

        if (abilityIds is not null)
        {
            var src = new GrantSource("test.innate", "Innate");
            foreach (string abilityId in abilityIds)
            {
                gas.Abilities.GrantAbility(abilityId, src);
            }
        }

        if (initialTags is not null)
        {
            var src = new GrantSource("test.tag", "TestTag");
            foreach (string tag in initialTags)
            {
                gas.Tags.Grant(GameplayTag.Parse(tag), src);
            }
        }

        if (initialEffectIds is not null)
        {
            var src = new GrantSource("test.effect", "TestEffect");
            foreach (string effectId in initialEffectIds)
            {
                gas.Effects.ApplyEffect(effectId, src);
            }
        }

        return new BattlePartyMemberSetup(unitId, $"{unitId}.name", slot, defn, gas.ExportState());
    }

    internal static BattleEnemySpec CreateEnemy(
        string enemyId = "enemy_test",
        int level = 2,
        int maxHp = 100,
        int maxMp = 30,
        int atk = 15,
        int mag = 10,
        int def = 8,
        int spd = 10,
        int flee = 8,
        int resWind = 0,
        int resThunder = 0,
        int resWater = 0,
        int resFire = 0,
        int resEarth = 0,
        int resPoison = 0,
        IEnumerable<string>? abilityIds = null,
        string? hitCueId = "cue.combat.hit")
    {
        var aiPolicy = new AiPolicySpec("ai_basic", "ai.basic.name", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        return new BattleEnemySpec(
            enemyId,
            $"{enemyId}.name",
            EnemyRank.Normal,
            level,
            BattleAttributeIds.CombatDefaultAttributeSetId,
            maxHp,
            maxMp,
            atk,
            def,
            spd,
            expReward: 25,
            goldReward: 15,
            abilityIds: abilityIds,
            lootPool: null,
            hitCueId: hitCueId,
            spriteResPath: "res://enemies/test.tres",
            portraitResPath: "res://portraits/test.tres",
            defaultAiPolicy: aiPolicy,
            mag: mag,
            flee: flee,
            resWind: resWind,
            resThunder: resThunder,
            resWater: resWater,
            resFire: resFire,
            resEarth: resEarth,
            resPoison: resPoison);
    }

    internal static BattleEncounterSpec CreateSingleEnemyEncounter(
        string encounterId = "enc_test",
        bool canEscape = true,
        int maxHp = 100,
        int atk = 15,
        int mag = 10,
        int def = 8,
        int spd = 10,
        int flee = 8,
        int level = 2,
        int? effectiveLevel = null,
        int resFire = 0,
        IEnumerable<string>? battlefieldRuleTags = null)
    {
        BattleEnemySpec enemy = CreateEnemy(
            level: level,
            maxHp: maxHp,
            atk: atk,
            mag: mag,
            def: def,
            spd: spd,
            flee: flee,
            resFire: resFire);
        var wave = new EncounterWaveSpec(
            0,
            [new EncounterEnemyPlacementSpec(0, enemy, effectiveLevel ?? level, enemy.DefaultAiPolicy)],
            introBannerTextKey: "wave.0.banner",
            introCueId: "cue.wave.0");
        return new BattleEncounterSpec(
            encounterId,
            "enc.test.name",
            "enc.test.desc",
            canEscape: canEscape,
            recommendedLevel: level,
            backdropResPath: "res://backdrops/test.tres",
            bgmCueId: "cue.bgm.battle",
            bonusLootPool: null,
            battlefieldRuleTags: battlefieldRuleTags,
            waves: [wave],
            directorRules: null);
    }
}
