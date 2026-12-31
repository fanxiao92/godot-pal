using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.Rules;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Rules;

public sealed class BattleFormulasTests
{
    private static readonly BattleFormulaOptions DeterministicNoVarianceOptions = new()
    {
        BaseHitChanceBps = 10_000,
        BaseCritChanceBps = 0,
        SpeedCritFactorBps = 0,
        VarianceMinBps = 10_000,
        VarianceMaxBps = 10_000,
    };

    [Fact]
    public void ScaleStatByEffectiveLevel_WhenEqual_ReturnsExactOriginalValueIncludingZero()
    {
        Assert.Equal(100, BattleFormulas.ScaleStatByEffectiveLevel(100, enemyLevel: 5, effectiveLevel: 5));
        Assert.Equal(0, BattleFormulas.ScaleStatByEffectiveLevel(0, enemyLevel: 5, effectiveLevel: 5));
        Assert.Equal(16, BattleFormulas.ScaleStatByEffectiveLevel(16, enemyLevel: 2, effectiveLevel: 2));
    }

    [Fact]
    public void ScaleStatByEffectiveLevel_WhenDifferent_ScalesLinearlyInBasisPointsWithFloorOne()
    {
        // Level 2 -> Level 4 = 20000 bps (2.0x)
        Assert.Equal(200, BattleFormulas.ScaleStatByEffectiveLevel(100, enemyLevel: 2, effectiveLevel: 4));
        Assert.Equal(32, BattleFormulas.ScaleStatByEffectiveLevel(16, enemyLevel: 2, effectiveLevel: 4));
        // Level 4 -> Level 2 = 5000 bps (0.5x)
        Assert.Equal(50, BattleFormulas.ScaleStatByEffectiveLevel(100, enemyLevel: 4, effectiveLevel: 2));
        // Floor clamp to 1 even for tiny or zero base stats when level differs
        Assert.Equal(1, BattleFormulas.ScaleStatByEffectiveLevel(1, enemyLevel: 10, effectiveLevel: 1));
        Assert.Equal(1, BattleFormulas.ScaleStatByEffectiveLevel(0, enemyLevel: 2, effectiveLevel: 4));
    }

    [Fact]
    public void ResolveDamage_PhysicalAndMagical_UseAtkVsMagAndProduceFullBreakdown()
    {
        var rng = new BattleRandom(1UL);

        // Physical: ATK 40 + skill 0 - DEF 10 / 2 = 35
        DamageBreakdown phys = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                DamageKind: BattleDamageKind.Physical,
                Element: BattleElement.None,
                AttackerPower: 40,
                SkillBasePower: 0,
                AttackerSpd: 10,
                DefenderDefense: 10,
                DefenderSpd: 10,
                ElementResistancePercent: 0,
                HasElementImmuneTag: false,
                HasElementWeaknessTag: false,
                HasElementResistTag: false,
                TargetIsDefending: false),
            rng,
            DeterministicNoVarianceOptions);

        Assert.True(phys.IsHit);
        Assert.False(phys.IsCritical);
        Assert.False(phys.IsImmune);
        Assert.Equal(35, phys.BaseDamage);
        Assert.Equal(35, phys.FinalDamage);

        // Magical Firebolt: MAG 20 + skill 35 - DEF 8 / 4 = 53, RES_FIRE 25% -> 7500 bps -> 40 (39.75 -> 40)
        DamageBreakdown magic = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                DamageKind: BattleDamageKind.Magical,
                Element: BattleElement.Fire,
                AttackerPower: 20,
                SkillBasePower: 35,
                AttackerSpd: 10,
                DefenderDefense: 8,
                DefenderSpd: 10,
                ElementResistancePercent: 25,
                HasElementImmuneTag: false,
                HasElementWeaknessTag: false,
                HasElementResistTag: false,
                TargetIsDefending: false),
            rng,
            DeterministicNoVarianceOptions);

        Assert.True(magic.IsHit);
        Assert.Equal(BattleDamageKind.Magical, magic.DamageKind);
        Assert.Equal(BattleElement.Fire, magic.Element);
        Assert.Equal(53, magic.BaseDamage);
        Assert.Equal(25, magic.AttributeResistancePercent);
        Assert.Equal(7_500, magic.CombinedElementMultiplierBps);
        Assert.Equal(40, magic.FinalDamage);
    }

    [Fact]
    public void ResolveDamage_TagOverrides_ImmunityYieldsZero_WeaknessAmplifies_ResistReduces()
    {
        var rng = new BattleRandom(2UL);

        // Base damage = 40 + 0 - 0 = 40
        DamageBreakdown immune = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                BattleDamageKind.Magical,
                BattleElement.Fire,
                AttackerPower: 10,
                SkillBasePower: 30,
                AttackerSpd: 10,
                DefenderDefense: 0,
                DefenderSpd: 10,
                ElementResistancePercent: 0,
                HasElementImmuneTag: true,
                HasElementWeaknessTag: true,
                HasElementResistTag: false,
                TargetIsDefending: false),
            rng,
            DeterministicNoVarianceOptions);

        Assert.True(immune.IsHit);
        Assert.True(immune.IsImmune);
        Assert.Equal(0, immune.CombinedElementMultiplierBps);
        Assert.Equal(0, immune.FinalDamage);

        // 100% resistance attribute also yields immune 0
        DamageBreakdown fullRes = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                BattleDamageKind.Magical,
                BattleElement.Poison,
                AttackerPower: 10,
                SkillBasePower: 30,
                AttackerSpd: 10,
                DefenderDefense: 0,
                DefenderSpd: 10,
                ElementResistancePercent: 100,
                HasElementImmuneTag: false,
                HasElementWeaknessTag: false,
                HasElementResistTag: false,
                TargetIsDefending: false),
            rng,
            DeterministicNoVarianceOptions);

        Assert.True(fullRes.IsImmune);
        Assert.Equal(0, fullRes.FinalDamage);

        // Weakness tag: 15000 bps -> 40 * 1.5 = 60
        DamageBreakdown weak = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                BattleDamageKind.Magical,
                BattleElement.Thunder,
                AttackerPower: 10,
                SkillBasePower: 30,
                AttackerSpd: 10,
                DefenderDefense: 0,
                DefenderSpd: 10,
                ElementResistancePercent: 0,
                HasElementImmuneTag: false,
                HasElementWeaknessTag: true,
                HasElementResistTag: false,
                TargetIsDefending: false),
            rng,
            DeterministicNoVarianceOptions);

        Assert.False(weak.IsImmune);
        Assert.Equal(15_000, weak.TagElementOverrideBps);
        Assert.Equal(60, weak.FinalDamage);

        // Resist tag: 5000 bps -> 40 * 0.5 = 20
        DamageBreakdown resist = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                BattleDamageKind.Magical,
                BattleElement.Water,
                AttackerPower: 10,
                SkillBasePower: 30,
                AttackerSpd: 10,
                DefenderDefense: 0,
                DefenderSpd: 10,
                ElementResistancePercent: 0,
                HasElementImmuneTag: false,
                HasElementWeaknessTag: false,
                HasElementResistTag: true,
                TargetIsDefending: false),
            rng,
            DeterministicNoVarianceOptions);

        Assert.Equal(5_000, resist.TagElementOverrideBps);
        Assert.Equal(20, resist.FinalDamage);
    }

    [Fact]
    public void ResolveDamage_CritAndDefendMitigationAndNonImmuneFloorOne()
    {
        var critOptions = new BattleFormulaOptions
        {
            BaseHitChanceBps = 10_000,
            BaseCritChanceBps = 10_000,
            CritMultiplierBps = 15_000,
            VarianceMinBps = 10_000,
            VarianceMaxBps = 10_000,
        };
        var rng = new BattleRandom(3UL);

        // Base 40 -> Crit 60 -> Defend (5000 bps) -> 30
        DamageBreakdown critDefend = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                BattleDamageKind.Physical,
                BattleElement.None,
                AttackerPower: 40,
                SkillBasePower: 0,
                AttackerSpd: 10,
                DefenderDefense: 0,
                DefenderSpd: 10,
                ElementResistancePercent: 0,
                HasElementImmuneTag: false,
                HasElementWeaknessTag: false,
                HasElementResistTag: false,
                TargetIsDefending: true),
            rng,
            critOptions);

        Assert.True(critDefend.IsCritical);
        Assert.True(critDefend.TargetWasDefending);
        Assert.Equal(5_000, critDefend.DefendMultiplierBps);
        Assert.Equal(30, critDefend.FinalDamage);

        // Huge DEF + 99% RES + Defend still hits floor of 1 (not immune)
        DamageBreakdown floorHit = BattleFormulas.ResolveDamage(
            new BattleDamageRequest(
                BattleDamageKind.Magical,
                BattleElement.Earth,
                AttackerPower: 1,
                SkillBasePower: 1,
                AttackerSpd: 10,
                DefenderDefense: 500,
                DefenderSpd: 10,
                ElementResistancePercent: 99,
                HasElementImmuneTag: false,
                HasElementWeaknessTag: false,
                HasElementResistTag: true,
                TargetIsDefending: true),
            rng,
            DeterministicNoVarianceOptions);

        Assert.True(floorHit.IsHit);
        Assert.False(floorHit.IsImmune);
        Assert.Equal(1, floorHit.FinalDamage);
    }

    [Fact]
    public void ResolveHeal_ItemDoesNotScaleWithMag_AbilityScalesWithMagInBasisPoints()
    {
        Assert.Equal(40, BattleFormulas.ResolveHeal(baseHeal: 40, casterMag: 30, scaleWithMag: false));
        Assert.Equal(55, BattleFormulas.ResolveHeal(baseHeal: 40, casterMag: 30, scaleWithMag: true));
    }

    [Fact]
    public void ResolveEscape_BlockedByCanEscapeFalseOrNoEscapeTag_AndDeterministicOtherwise()
    {
        var rng = new BattleRandom(10UL);

        BattleEscapeResult blockedByEncounter = BattleFormulas.ResolveEscape(
            canEscape: false,
            hasNoEscapeRule: false,
            actorFlee: 999,
            actorSpd: 999,
            avgEnemyFlee: 0,
            avgEnemySpd: 0,
            rng);
        Assert.False(blockedByEncounter.Succeeded);
        Assert.Equal(0, blockedByEncounter.ChanceBps);

        BattleEscapeResult blockedByTag = BattleFormulas.ResolveEscape(
            canEscape: true,
            hasNoEscapeRule: true,
            actorFlee: 999,
            actorSpd: 999,
            avgEnemyFlee: 0,
            avgEnemySpd: 0,
            rng);
        Assert.False(blockedByTag.Succeeded);
        Assert.Equal(0, blockedByTag.ChanceBps);

        // With high FLEE + SPD advantage, hits max escape chance (9500 bps)
        ulong savedState = rng.State;
        BattleEscapeResult escapeA = BattleFormulas.ResolveEscape(
            canEscape: true,
            hasNoEscapeRule: false,
            actorFlee: 100,
            actorSpd: 100,
            avgEnemyFlee: 5,
            avgEnemySpd: 5,
            rng);
        rng.RestoreState(savedState);
        BattleEscapeResult escapeB = BattleFormulas.ResolveEscape(
            canEscape: true,
            hasNoEscapeRule: false,
            actorFlee: 100,
            actorSpd: 100,
            avgEnemyFlee: 5,
            avgEnemySpd: 5,
            rng);

        Assert.Equal(9_500, escapeA.ChanceBps);
        Assert.Equal(escapeA, escapeB);
    }

    [Theory]
    [InlineData(BattleTagIds.AbilityElementWind, BattleElement.Wind, BattleAttributeIds.ResWind)]
    [InlineData(BattleTagIds.AbilityElementThunder, BattleElement.Thunder, BattleAttributeIds.ResThunder)]
    [InlineData(BattleTagIds.AbilityElementWater, BattleElement.Water, BattleAttributeIds.ResWater)]
    [InlineData(BattleTagIds.AbilityElementFire, BattleElement.Fire, BattleAttributeIds.ResFire)]
    [InlineData(BattleTagIds.AbilityElementEarth, BattleElement.Earth, BattleAttributeIds.ResEarth)]
    [InlineData(BattleTagIds.AbilityElementPoison, BattleElement.Poison, BattleAttributeIds.ResPoison)]
    public void ElementMapping_CoversAllSixElementalAndPoisonDimensions(
        string elementTag,
        BattleElement expectedElement,
        string expectedResAttr)
    {
        BattleElement resolved = BattleFormulas.ResolveElementFromTags([GameplayTag.Parse(elementTag)]);
        Assert.Equal(expectedElement, resolved);
        Assert.Equal(expectedResAttr, BattleFormulas.GetResistanceAttributeId(resolved));
    }
}
