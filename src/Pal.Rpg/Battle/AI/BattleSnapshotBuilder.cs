using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.AI;

/// <summary>
/// Builds immutable <see cref="BattleSnapshotView"/> instances and classifies granted GAS
/// abilities and effects for both runtime combat resolution and AI decision providers.
/// </summary>
internal static class BattleSnapshotBuilder
{
    internal static BattleSnapshotView BuildSnapshotView(
        BattleEncounterSpec encounter,
        int currentRound,
        int currentWaveIndex,
        HashSet<string> battlefieldRuleTags,
        IReadOnlyList<BattleUnit> partyUnits,
        IReadOnlyList<BattleUnit> enemyUnits,
        IReadOnlyList<BattleItemStockState> itemStocks)
    {
        string[] ruleTags = battlefieldRuleTags.Count == 0
            ? []
            : battlefieldRuleTags.ToArray();

        var partyViews = new BattleUnitView[partyUnits.Count];
        for (int i = 0; i < partyUnits.Count; i++)
        {
            partyViews[i] = BuildUnitView(partyUnits[i]);
        }

        var enemyViews = new BattleUnitView[enemyUnits.Count];
        for (int i = 0; i < enemyUnits.Count; i++)
        {
            enemyViews[i] = BuildUnitView(enemyUnits[i]);
        }

        return new BattleSnapshotView(
            encounter.EncounterId,
            currentRound,
            currentWaveIndex,
            encounter.Waves.Count,
            encounter.CanEscape,
            ruleTags,
            partyViews,
            enemyViews,
            itemStocks);
    }

    internal static BattleUnitView BuildUnitView(BattleUnit unit)
    {
        BattleUnitSnapshot snapshot = unit.ToSnapshot();
        IReadOnlyList<AbilityDefinition> granted = unit.AbilitySystem.Abilities.GetGrantedAbilities();
        if (granted.Count == 0)
        {
            return new BattleUnitView(snapshot, ReadOnlyCollection<BattleAbilityCandidateView>.Empty);
        }

        IReadOnlyList<ActiveEffectInstance> effectiveEffects = unit.AbilitySystem.Effects.GetEffectiveEffects();
        var candidates = new BattleAbilityCandidateView[granted.Count];
        for (int i = 0; i < granted.Count; i++)
        {
            candidates[i] = BuildAbilityCandidateView(unit, granted[i], effectiveEffects);
        }

        return new BattleUnitView(snapshot, candidates);
    }

    internal static bool TryClassifyInstantHpEffect(
        EffectDefinition effectDef,
        out bool isDamage,
        out int baseAmount,
        out BattleElement element,
        out string? parameterKey)
    {
        isDamage = false;
        baseAmount = 0;
        element = BattleElement.None;
        parameterKey = null;

        if (effectDef.DurationType != EffectDurationType.Instant || effectDef.InstantChanges.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < effectDef.InstantChanges.Count; i++)
        {
            EffectBaseValueChange change = effectDef.InstantChanges[i];
            if (!string.Equals(change.AttributeId, BattleAttributeIds.Hp, StringComparison.OrdinalIgnoreCase)
                || change.Operation != AttributeModifierOp.Add)
            {
                continue;
            }

            double rawVal;
            if (change.Magnitude.Kind == EffectMagnitudeKind.Constant)
            {
                rawVal = change.Magnitude.ConstantValue;
            }
            else if (change.Magnitude.Kind == EffectMagnitudeKind.Parameter && change.Magnitude.DefaultValue.HasValue)
            {
                rawVal = change.Magnitude.DefaultValue.Value;
                parameterKey = change.Magnitude.ParameterKey;
            }
            else
            {
                continue;
            }

            int intVal = (int)Math.Round(rawVal, MidpointRounding.AwayFromZero);
            if (intVal == 0)
            {
                continue;
            }

            isDamage = intVal < 0;
            baseAmount = Math.Abs(intVal);
            element = BattleFormulas.ResolveElementFromTags(effectDef.EffectTags);
            return true;
        }

        return false;
    }

    internal static bool IsBeneficialTargetEffectList(GasDefinitionRegistry registry, IReadOnlyList<string> effectIds)
    {
        bool sawBeneficial = false;
        for (int i = 0; i < effectIds.Count; i++)
        {
            if (!registry.TryGetEffect(effectIds[i], out EffectDefinition? eff))
            {
                continue;
            }

            if (IsOffensiveEffect(eff))
            {
                return false;
            }

            if (IsBeneficialEffect(eff))
            {
                sawBeneficial = true;
            }
        }

        return sawBeneficial;
    }

    internal static bool IsBeneficialEffectId(GasDefinitionRegistry registry, string? effectId)
    {
        if (string.IsNullOrWhiteSpace(effectId) || !registry.TryGetEffect(effectId, out EffectDefinition? eff))
        {
            return true;
        }

        return !IsOffensiveEffect(eff);
    }

    internal static bool IsOffensiveEffect(EffectDefinition eff)
    {
        if (TryClassifyInstantHpEffect(eff, out bool isDamage, out _, out _, out _) && isDamage)
        {
            return true;
        }

        if (eff.Periodic is not null)
        {
            for (int i = 0; i < eff.Periodic.Changes.Count; i++)
            {
                EffectBaseValueChange ch = eff.Periodic.Changes[i];
                if (string.Equals(ch.AttributeId, BattleAttributeIds.Hp, StringComparison.OrdinalIgnoreCase)
                    && ch.Magnitude.Kind == EffectMagnitudeKind.Constant
                    && ch.Magnitude.ConstantValue < 0)
                {
                    return true;
                }
            }
        }

        for (int i = 0; i < eff.EffectTags.Count; i++)
        {
            if (eff.EffectTags[i].Value.StartsWith("State.Status.", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsBeneficialEffect(EffectDefinition eff)
    {
        if (TryClassifyInstantHpEffect(eff, out bool isDamage, out _, out _, out _) && !isDamage)
        {
            return true;
        }

        for (int i = 0; i < eff.EffectTags.Count; i++)
        {
            string val = eff.EffectTags[i].Value;
            if (string.Equals(val, BattleTagIds.AbilityElementHeal, StringComparison.Ordinal)
                || val.StartsWith("State.Buff.", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return eff.RemoveEffectsQuery is not null;
    }

    private static BattleAbilityCandidateView BuildAbilityCandidateView(
        BattleUnit unit,
        AbilityDefinition abilityDef,
        IReadOnlyList<ActiveEffectInstance> effectiveEffects)
    {
        GasResult check = unit.AbilitySystem.Abilities.CanActivateAbility(abilityDef.AbilityId);
        int mpCost = ExtractMpCost(abilityDef);
        int cooldownRemaining = ExtractCooldownRemainingSteps(abilityDef, effectiveEffects);
        ClassifyAbility(
            unit.AbilitySystem.Registry,
            abilityDef,
            out BattleAbilityTargetKind targetKind,
            out BattleAbilityCategory category,
            out int basePower,
            out IReadOnlyList<string> grantedEffectTags);

        return new BattleAbilityCandidateView(
            abilityDef.AbilityId,
            CanActivate: check.IsSuccess,
            UnavailableReason: check.IsFailure ? check.FailureReason.ToString() : null,
            MpCost: mpCost,
            CooldownRemainingSteps: cooldownRemaining,
            TargetKind: targetKind,
            Category: category,
            BasePower: basePower,
            GrantedEffectTags: grantedEffectTags);
    }

    private static int ExtractMpCost(AbilityDefinition abilityDef)
    {
        int totalMp = 0;
        for (int i = 0; i < abilityDef.Costs.Count; i++)
        {
            AbilityCost cost = abilityDef.Costs[i];
            if (string.Equals(cost.AttributeId, BattleAttributeIds.Mp, StringComparison.OrdinalIgnoreCase)
                && cost.IsValid)
            {
                totalMp += Math.Max(0, (int)Math.Round(cost.Amount, MidpointRounding.AwayFromZero));
            }
        }

        return totalMp;
    }

    private static int ExtractCooldownRemainingSteps(
        AbilityDefinition abilityDef,
        IReadOnlyList<ActiveEffectInstance> effectiveEffects)
    {
        if (string.IsNullOrWhiteSpace(abilityDef.CooldownEffectId))
        {
            return 0;
        }

        int maxRemaining = 0;
        for (int i = 0; i < effectiveEffects.Count; i++)
        {
            ActiveEffectInstance inst = effectiveEffects[i];
            if (string.Equals(inst.EffectId, abilityDef.CooldownEffectId, StringComparison.OrdinalIgnoreCase)
                && inst.RemainingSteps.HasValue
                && inst.RemainingSteps.Value > maxRemaining)
            {
                maxRemaining = inst.RemainingSteps.Value;
            }
        }

        return maxRemaining;
    }

    private static void ClassifyAbility(
        GasDefinitionRegistry registry,
        AbilityDefinition abilityDef,
        out BattleAbilityTargetKind targetKind,
        out BattleAbilityCategory category,
        out int basePower,
        out IReadOnlyList<string> grantedEffectTags)
    {
        basePower = 0;
        var tagSet = new HashSet<string>(StringComparer.Ordinal);

        void CollectTags(EffectDefinition eff)
        {
            for (int t = 0; t < eff.GrantedTags.Count; t++)
            {
                tagSet.Add(eff.GrantedTags[t].Value);
            }

            for (int t = 0; t < eff.EffectTags.Count; t++)
            {
                tagSet.Add(eff.EffectTags[t].Value);
            }
        }

        IReadOnlyList<string> primaryEffects = abilityDef.TargetEffects.Count > 0
            ? abilityDef.TargetEffects
            : abilityDef.SelfEffects;

        bool hasDamage = false;
        int maxDamage = 0;
        bool hasHeal = false;
        int maxHeal = 0;
        bool hasDebuff = false;
        bool hasBuff = false;

        for (int i = 0; i < primaryEffects.Count; i++)
        {
            if (!registry.TryGetEffect(primaryEffects[i], out EffectDefinition? eff))
            {
                continue;
            }

            CollectTags(eff);

            if (TryClassifyInstantHpEffect(eff, out bool isDamage, out int amount, out _, out _))
            {
                if (isDamage)
                {
                    hasDamage = true;
                    if (amount > maxDamage)
                    {
                        maxDamage = amount;
                    }
                }
                else
                {
                    hasHeal = true;
                    if (amount > maxHeal)
                    {
                        maxHeal = amount;
                    }
                }
            }
            else if (IsOffensiveEffect(eff))
            {
                hasDebuff = true;
            }
            else if (IsBeneficialEffect(eff) || eff.Modifiers.Count > 0 || eff.GrantedTags.Count > 0)
            {
                hasBuff = true;
            }
        }

        if (abilityDef.TargetEffects.Count == 0)
        {
            targetKind = BattleAbilityTargetKind.Self;
        }
        else if (IsBeneficialTargetEffectList(registry, abilityDef.TargetEffects))
        {
            targetKind = BattleAbilityTargetKind.Ally;
        }
        else
        {
            targetKind = BattleAbilityTargetKind.Enemy;
        }

        if (hasDamage)
        {
            category = BattleAbilityCategory.Damage;
            basePower = maxDamage;
        }
        else if (hasDebuff)
        {
            category = BattleAbilityCategory.Debuff;
        }
        else if (hasHeal)
        {
            category = BattleAbilityCategory.Heal;
            basePower = maxHeal;
        }
        else if (hasBuff)
        {
            category = BattleAbilityCategory.Buff;
        }
        else
        {
            category = BattleAbilityCategory.Utility;
        }

        if (tagSet.Count == 0)
        {
            grantedEffectTags = ReadOnlyCollection<string>.Empty;
        }
        else
        {
            string[] sorted = tagSet.ToArray();
            Array.Sort(sorted, StringComparer.Ordinal);
            grantedEffectTags = Array.AsReadOnly(sorted);
        }
    }
}
