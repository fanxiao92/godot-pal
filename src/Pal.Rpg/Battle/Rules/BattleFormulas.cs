using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Battle.Rules;

/// <summary>
/// Pure deterministic integer basis-point (<c>10000 = 100%</c>) combat formulas for Release 2.0 battles.
/// Contains zero floating-point combat arithmetic and zero static mutable state.
/// </summary>
public static class BattleFormulas
{
    public const int BasisPointsScale = BattleRandom.BasisPointsScale;

    /// <summary>
    /// Applies an integer basis-point multiplier (<c>10000 = 100%</c>) with explicit deterministic
    /// midpoint-away-from-zero integer rounding.
    /// </summary>
    public static int ApplyBasisPoints(long value, int bps)
    {
        long scaled = value * bps;
        if (scaled >= 0)
        {
            return (int)((scaled + (BasisPointsScale / 2)) / BasisPointsScale);
        }

        return (int)((scaled - (BasisPointsScale / 2)) / BasisPointsScale);
    }

    /// <summary>
    /// Deterministic integer linear basis-point scaling for enemy <c>EffectiveLevel</c>.
    /// Preserves <paramref name="baseStat"/> untouched when <paramref name="effectiveLevel"/> equals
    /// <paramref name="enemyLevel"/>; otherwise scales linearly in basis points and clamps to minimum <c>1</c>.
    /// </summary>
    public static int ScaleStatByEffectiveLevel(int baseStat, int enemyLevel, int effectiveLevel)
    {
        if (enemyLevel <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(enemyLevel), enemyLevel, "Enemy base level must be positive.");
        }

        if (effectiveLevel <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(effectiveLevel), effectiveLevel, "Effective level must be positive.");
        }

        if (effectiveLevel == enemyLevel)
        {
            return baseStat;
        }

        int scaleBps = Math.Max(1, (int)((((long)effectiveLevel * BasisPointsScale) + (enemyLevel / 2L)) / enemyLevel));
        int scaled = ApplyBasisPoints(baseStat, scaleBps);
        return Math.Max(1, scaled);
    }

    /// <summary>Reads an attribute's current value from GAS using deterministic midpoint-away-from-zero rounding.</summary>
    public static int ReadIntAttribute(AbilitySystem gas, string attributeId, int defaultValue = 0)
    {
        ArgumentNullException.ThrowIfNull(gas);
        ArgumentException.ThrowIfNullOrWhiteSpace(attributeId);

        return gas.Attributes.TryGetCurrentValue(attributeId, out double current)
            ? (int)Math.Round(current, MidpointRounding.AwayFromZero)
            : defaultValue;
    }

    /// <summary>Resolves the first matching canonical <see cref="BattleElement"/> from a set of effect tags.</summary>
    public static BattleElement ResolveElementFromTags(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        foreach (GameplayTag tag in tags)
        {
            if (string.Equals(tag.Value, BattleTagIds.AbilityElementWind, StringComparison.Ordinal))
            {
                return BattleElement.Wind;
            }

            if (string.Equals(tag.Value, BattleTagIds.AbilityElementThunder, StringComparison.Ordinal))
            {
                return BattleElement.Thunder;
            }

            if (string.Equals(tag.Value, BattleTagIds.AbilityElementWater, StringComparison.Ordinal))
            {
                return BattleElement.Water;
            }

            if (string.Equals(tag.Value, BattleTagIds.AbilityElementFire, StringComparison.Ordinal))
            {
                return BattleElement.Fire;
            }

            if (string.Equals(tag.Value, BattleTagIds.AbilityElementEarth, StringComparison.Ordinal))
            {
                return BattleElement.Earth;
            }

            if (string.Equals(tag.Value, BattleTagIds.AbilityElementPoison, StringComparison.Ordinal))
            {
                return BattleElement.Poison;
            }
        }

        return BattleElement.None;
    }

    /// <summary>Returns the canonical resistance attribute identifier for an element, or <see langword="null"/> for non-elemental.</summary>
    public static string? GetResistanceAttributeId(BattleElement element) => element switch
    {
        BattleElement.Wind => BattleAttributeIds.ResWind,
        BattleElement.Thunder => BattleAttributeIds.ResThunder,
        BattleElement.Water => BattleAttributeIds.ResWater,
        BattleElement.Fire => BattleAttributeIds.ResFire,
        BattleElement.Earth => BattleAttributeIds.ResEarth,
        BattleElement.Poison => BattleAttributeIds.ResPoison,
        _ => null,
    };

    /// <summary>Returns the canonical immunity, weakness, and resistance override tag strings for an element.</summary>
    public static (string? ImmuneTag, string? WeaknessTag, string? ResistTag) GetElementOverrideTags(BattleElement element) => element switch
    {
        BattleElement.Wind => (BattleTagIds.BattleImmuneElementWind, BattleTagIds.BattleWeaknessElementWind, BattleTagIds.BattleResistElementWind),
        BattleElement.Thunder => (BattleTagIds.BattleImmuneElementThunder, BattleTagIds.BattleWeaknessElementThunder, BattleTagIds.BattleResistElementThunder),
        BattleElement.Water => (BattleTagIds.BattleImmuneElementWater, BattleTagIds.BattleWeaknessElementWater, BattleTagIds.BattleResistElementWater),
        BattleElement.Fire => (BattleTagIds.BattleImmuneElementFire, BattleTagIds.BattleWeaknessElementFire, BattleTagIds.BattleResistElementFire),
        BattleElement.Earth => (BattleTagIds.BattleImmuneElementEarth, BattleTagIds.BattleWeaknessElementEarth, BattleTagIds.BattleResistElementEarth),
        BattleElement.Poison => (BattleTagIds.BattleImmuneElementPoison, BattleTagIds.BattleWeaknessElementPoison, BattleTagIds.BattleResistElementPoison),
        _ => (null, null, null),
    };

    /// <summary>Resolves a single damage instance using integer basis points and produces an immutable <see cref="DamageBreakdown"/>.</summary>
    public static DamageBreakdown ResolveDamage(
        BattleDamageRequest request,
        BattleRandom rng,
        BattleFormulaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rng);
        BattleFormulaOptions opts = options ?? BattleFormulaOptions.Default;

        int defenseMitigation = request.DamageKind == BattleDamageKind.Physical
            ? Math.Max(0, request.DefenderDefense) / 2
            : Math.Max(0, request.DefenderDefense) / 4;
        int rawPower = Math.Max(0, request.AttackerPower) + Math.Max(0, request.SkillBasePower);
        int baseDamage = Math.Max(1, rawPower - defenseMitigation);

        int hitChanceBps = Math.Clamp(
            opts.BaseHitChanceBps + ((request.AttackerSpd - request.DefenderSpd) * opts.SpeedHitFactorBps),
            opts.MinHitChanceBps,
            BasisPointsScale);
        int hitRollBps = rng.NextBasisPoints();
        bool isHit = hitRollBps < hitChanceBps;

        int clampedRes = request.Element == BattleElement.None
            ? 0
            : Math.Clamp(request.ElementResistancePercent, BattleAttributeIds.MinResistanceValue, BattleAttributeIds.MaxResistanceValue);
        int attrResMultiplierBps = (100 - clampedRes) * 100;

        int tagOverrideBps = BasisPointsScale;
        if (request.Element != BattleElement.None)
        {
            if (request.HasElementImmuneTag)
            {
                tagOverrideBps = 0;
            }
            else if (request.HasElementWeaknessTag && !request.HasElementResistTag)
            {
                tagOverrideBps = opts.WeaknessMultiplierBps;
            }
            else if (request.HasElementResistTag && !request.HasElementWeaknessTag)
            {
                tagOverrideBps = opts.TagResistMultiplierBps;
            }
        }

        int combinedElementBps = request.Element == BattleElement.None
            ? BasisPointsScale
            : ApplyBasisPoints(attrResMultiplierBps, tagOverrideBps);
        bool isImmune = request.Element != BattleElement.None && combinedElementBps <= 0;

        int defendMultiplierBps = request.TargetIsDefending ? opts.DefendMultiplierBps : BasisPointsScale;

        if (!isHit)
        {
            return new DamageBreakdown(
                request.DamageKind,
                request.Element,
                request.AttackerPower,
                request.SkillBasePower,
                request.DefenderDefense,
                baseDamage,
                hitChanceBps,
                hitRollBps,
                IsHit: false,
                CritChanceBps: 0,
                CritRollBps: 0,
                IsCritical: false,
                CritMultiplierBps: BasisPointsScale,
                VarianceBps: BasisPointsScale,
                AttributeResistancePercent: clampedRes,
                AttributeResistanceMultiplierBps: attrResMultiplierBps,
                TagElementOverrideBps: tagOverrideBps,
                CombinedElementMultiplierBps: combinedElementBps,
                IsImmune: isImmune,
                TargetWasDefending: request.TargetIsDefending,
                DefendMultiplierBps: defendMultiplierBps,
                FinalDamage: 0);
        }

        int critChanceBps = Math.Clamp(
            opts.BaseCritChanceBps + (Math.Max(0, request.AttackerSpd - request.DefenderSpd) * opts.SpeedCritFactorBps),
            0,
            BasisPointsScale);
        int critRollBps = rng.NextBasisPoints();
        bool isCritical = critRollBps < critChanceBps;
        int critMultiplierBps = isCritical ? opts.CritMultiplierBps : BasisPointsScale;

        int varianceMin = Math.Min(opts.VarianceMinBps, opts.VarianceMaxBps);
        int varianceMax = Math.Max(opts.VarianceMinBps, opts.VarianceMaxBps);
        int varianceBps = varianceMin == varianceMax
            ? varianceMin
            : rng.NextInt(varianceMin, varianceMax + 1);

        if (isImmune)
        {
            return new DamageBreakdown(
                request.DamageKind,
                request.Element,
                request.AttackerPower,
                request.SkillBasePower,
                request.DefenderDefense,
                baseDamage,
                hitChanceBps,
                hitRollBps,
                IsHit: true,
                critChanceBps,
                critRollBps,
                isCritical,
                critMultiplierBps,
                varianceBps,
                clampedRes,
                attrResMultiplierBps,
                tagOverrideBps,
                combinedElementBps,
                IsImmune: true,
                TargetWasDefending: request.TargetIsDefending,
                DefendMultiplierBps: defendMultiplierBps,
                FinalDamage: 0);
        }

        int afterCrit = ApplyBasisPoints(baseDamage, critMultiplierBps);
        int afterVariance = ApplyBasisPoints(afterCrit, varianceBps);
        int afterElement = ApplyBasisPoints(afterVariance, combinedElementBps);
        int afterDefend = ApplyBasisPoints(afterElement, defendMultiplierBps);
        int finalDamage = Math.Max(1, afterDefend);

        return new DamageBreakdown(
            request.DamageKind,
            request.Element,
            request.AttackerPower,
            request.SkillBasePower,
            request.DefenderDefense,
            baseDamage,
            hitChanceBps,
            hitRollBps,
            IsHit: true,
            critChanceBps,
            critRollBps,
            isCritical,
            critMultiplierBps,
            varianceBps,
            clampedRes,
            attrResMultiplierBps,
            tagOverrideBps,
            combinedElementBps,
            IsImmune: false,
            TargetWasDefending: request.TargetIsDefending,
            DefendMultiplierBps: defendMultiplierBps,
            FinalDamage: finalDamage);
    }

    /// <summary>Computes deterministic integer heal amount in basis points.</summary>
    public static int ResolveHeal(
        int baseHeal,
        int casterMag,
        bool scaleWithMag,
        BattleFormulaOptions? options = null)
    {
        if (baseHeal <= 0)
        {
            return 0;
        }

        BattleFormulaOptions opts = options ?? BattleFormulaOptions.Default;
        int bonus = scaleWithMag ? ApplyBasisPoints(Math.Max(0, casterMag), opts.HealMagScaleBps) : 0;
        return Math.Max(1, baseHeal + bonus);
    }

    /// <summary>Resolves a deterministic escape attempt based on encounter rules, <c>FLEE</c>, <c>SPD</c>, and battle PRNG.</summary>
    public static BattleEscapeResult ResolveEscape(
        bool canEscape,
        bool hasNoEscapeRule,
        int actorFlee,
        int actorSpd,
        int avgEnemyFlee,
        int avgEnemySpd,
        BattleRandom rng,
        BattleFormulaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rng);

        if (!canEscape)
        {
            return new BattleEscapeResult(false, 0, 0, "EncounterDisallowsEscape");
        }

        if (hasNoEscapeRule)
        {
            return new BattleEscapeResult(false, 0, 0, BattleTagIds.BattleRuleNoEscape);
        }

        BattleFormulaOptions opts = options ?? BattleFormulaOptions.Default;
        int actorScore = Math.Max(0, actorFlee) + Math.Max(0, actorSpd);
        int enemyScore = Math.Max(0, avgEnemyFlee) + Math.Max(0, avgEnemySpd);
        int chanceBps = Math.Clamp(
            opts.BaseEscapeChanceBps + ((actorScore - enemyScore) * opts.EscapeStatFactorBps),
            opts.MinEscapeChanceBps,
            opts.MaxEscapeChanceBps);
        int rollBps = rng.NextBasisPoints();
        bool succeeded = rollBps < chanceBps;

        return new BattleEscapeResult(
            succeeded,
            chanceBps,
            rollBps,
            succeeded ? null : "EscapeRollFailed");
    }
}
