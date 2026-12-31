using System.Collections.ObjectModel;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.AI;

/// <summary>
/// Stateless, deterministic built-in battle AI implementing all 4 <see cref="AiArchetype"/> behaviors
/// across all 3 <see cref="AiTargetPreference"/> selectors. Consumes only immutable
/// <see cref="BattleSnapshotView"/> data (already filtered by GAS activation eligibility) and the
/// session's <see cref="BattleRandom"/>.
/// </summary>
public sealed class DeterministicBattleAiProvider : IBattleDecisionProvider
{
    private readonly Func<string?, AiPolicySpec?> _policyResolver;
    private readonly DeterministicBattleAiOptions _options;

    public DeterministicBattleAiProvider(
        IReadOnlyDictionary<string, AiPolicySpec>? policies = null,
        DeterministicBattleAiOptions? options = null)
    {
        IReadOnlyDictionary<string, AiPolicySpec> frozenPolicies = FreezePolicies(policies);
        _options = options ?? DeterministicBattleAiOptions.Default;
        _policyResolver = policyId =>
            !string.IsNullOrWhiteSpace(policyId) && frozenPolicies.TryGetValue(policyId, out AiPolicySpec? spec)
                ? spec
                : null;
    }

    public DeterministicBattleAiProvider(
        Func<string?, AiPolicySpec?> policyResolver,
        DeterministicBattleAiOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(policyResolver);
        _policyResolver = policyResolver;
        _options = options ?? DeterministicBattleAiOptions.Default;
    }

    /// <summary>
    /// Creates a provider pinned to a single <see cref="AiPolicySpec"/> (useful for auto-party agents or direct tests).
    /// </summary>
    public static DeterministicBattleAiProvider ForFixedPolicy(
        AiPolicySpec policy,
        DeterministicBattleAiOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        DeterministicBattleAiOptions effectiveOptions = options ?? new DeterministicBattleAiOptions
        {
            FallbackPolicy = policy,
        };
        return new DeterministicBattleAiProvider(_ => policy, effectiveOptions);
    }

    /// <summary>Creates a ready-to-use auto-party decision provider with sensible defaults.</summary>
    public static DeterministicBattleAiProvider CreateDefaultPartyAutoProvider(
        AiPolicySpec? defaultPolicy = null,
        bool allowHealingItemUsage = false,
        IReadOnlyDictionary<string, AiPolicySpec>? policies = null)
    {
        AiPolicySpec policy = defaultPolicy ?? DeterministicBattleAiOptions.DefaultPartyAutoPolicy;
        var opts = new DeterministicBattleAiOptions
        {
            FallbackPolicy = policy,
            AllowPartyHealingItemUsage = allowHealingItemUsage,
        };
        return new DeterministicBattleAiProvider(policies, opts);
    }

    public BattleCommand DecideCommand(BattleSnapshotView snapshot, string actorUnitId, BattleRandom random)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorUnitId);
        ArgumentNullException.ThrowIfNull(random);

        if (!snapshot.TryGetUnit(actorUnitId, out BattleUnitView? actor) || actor is null || !actor.IsAlive)
        {
            return BattleCommand.Defend(actorUnitId);
        }

        IReadOnlyList<BattleUnitView> aliveOpponents = snapshot.GetAliveOpponents(actor.Team);
        if (aliveOpponents.Count == 0)
        {
            return BattleCommand.Defend(actor.UnitId);
        }

        IReadOnlyList<BattleUnitView> aliveAllies = snapshot.GetAliveAllies(actor.Team);

        // Optional auto-party healing item triage (respects Battle.Rule.NoItem & soft-reservation AvailableCount).
        if (_options.AllowPartyHealingItemUsage
            && actor.Team == BattleTeam.Party
            && !snapshot.HasBattlefieldRuleTag(BattleTagIds.BattleRuleNoItem))
        {
            BattleCommand? healItemCmd = TryDecidePartyHealingItem(snapshot, actor, aliveAllies);
            if (healItemCmd is not null)
            {
                return healItemCmd;
            }
        }

        AiPolicySpec policy = _policyResolver(actor.ActiveAiPolicyId) ?? _options.FallbackPolicy;
        return policy.Archetype switch
        {
            AiArchetype.BasicAttackOnly => DecideBasicAttack(actor, aliveOpponents, policy.TargetPreference, random),
            AiArchetype.WeightedAbility => DecideWeightedAbility(actor, aliveAllies, aliveOpponents, policy.TargetPreference, random),
            AiArchetype.PriorityRule => DecidePriorityRule(actor, aliveAllies, aliveOpponents, policy.TargetPreference, random),
            AiArchetype.BossScripted => DecideBossScripted(snapshot, actor, aliveAllies, aliveOpponents, policy.TargetPreference, random),
            _ => DecideBasicAttack(actor, aliveOpponents, policy.TargetPreference, random),
        };
    }

    internal static BattleUnitView SelectOpponent(
        IReadOnlyList<BattleUnitView> aliveOpponents,
        AiTargetPreference preference,
        BattleRandom random)
    {
        if (aliveOpponents.Count == 1)
        {
            return aliveOpponents[0];
        }

        switch (preference)
        {
            case AiTargetPreference.LowestHp:
            {
                BattleUnitView best = aliveOpponents[0];
                for (int i = 1; i < aliveOpponents.Count; i++)
                {
                    BattleUnitView candidate = aliveOpponents[i];
                    if (CompareLowestHp(candidate, best) < 0)
                    {
                        best = candidate;
                    }
                }

                return best;
            }

            case AiTargetPreference.HighestThreat:
            {
                BattleUnitView best = aliveOpponents[0];
                for (int i = 1; i < aliveOpponents.Count; i++)
                {
                    BattleUnitView candidate = aliveOpponents[i];
                    if (CompareHighestThreat(candidate, best) < 0)
                    {
                        best = candidate;
                    }
                }

                return best;
            }

            case AiTargetPreference.RandomAlive:
            {
                BattleUnitView[] ordered = aliveOpponents.ToArray();
                Array.Sort(ordered, static (left, right) => StringComparer.Ordinal.Compare(left.UnitId, right.UnitId));
                int index = random.NextInt(0, ordered.Length);
                return ordered[index];
            }

            default:
                return aliveOpponents[0];
        }
    }

    private BattleCommand DecideWeightedAbility(
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveAllies,
        IReadOnlyList<BattleUnitView> aliveOpponents,
        AiTargetPreference preference,
        BattleRandom random)
    {
        IReadOnlyList<BattleAbilityCandidateView> usable = actor.UsableAbilities;
        if (usable.Count == 0)
        {
            return DecideBasicAttack(actor, aliveOpponents, preference, random);
        }

        // UsableAbilities are already strictly sorted by ordinal AbilityId.
        var weightedAbilities = new List<(BattleAbilityCandidateView Ability, int Weight)>(usable.Count);
        int abilityWeightSum = 0;

        for (int i = 0; i < usable.Count; i++)
        {
            BattleAbilityCandidateView ability = usable[i];
            int weight = ComputeAbilityWeight(actor, aliveAllies, ability);
            if (weight > 0)
            {
                weightedAbilities.Add((ability, weight));
                abilityWeightSum = checked(abilityWeightSum + weight);
            }
        }

        if (weightedAbilities.Count == 0)
        {
            return DecideBasicAttack(actor, aliveOpponents, preference, random);
        }

        int attackWeight = Math.Max(1, _options.WeightedBasicAttackWeight);
        int totalWeight = checked(attackWeight + abilityWeightSum);
        int roll = random.NextInt(0, totalWeight);

        if (roll < attackWeight)
        {
            return DecideBasicAttack(actor, aliveOpponents, preference, random);
        }

        int cursor = attackWeight;
        for (int i = 0; i < weightedAbilities.Count; i++)
        {
            (BattleAbilityCandidateView ability, int weight) = weightedAbilities[i];
            cursor += weight;
            if (roll < cursor)
            {
                return BuildAbilityCommand(actor, ability, aliveAllies, aliveOpponents, preference, random);
            }
        }

        return DecideBasicAttack(actor, aliveOpponents, preference, random);
    }

    private BattleCommand DecidePriorityRule(
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveAllies,
        IReadOnlyList<BattleUnitView> aliveOpponents,
        AiTargetPreference preference,
        BattleRandom random)
    {
        IReadOnlyList<BattleAbilityCandidateView> usable = actor.UsableAbilities;
        if (usable.Count == 0)
        {
            return DecideBasicAttack(actor, aliveOpponents, preference, random);
        }

        // Priority 1: Emergency heal when target HP% <= PriorityHealThresholdPercent.
        BattleAbilityCandidateView? bestHeal = PickBestHealAbility(actor, aliveAllies, usable, _options.PriorityHealThresholdPercent, out BattleUnitView? healTarget);
        if (bestHeal is not null && healTarget is not null)
        {
            return BuildAbilityCommandForTarget(actor, bestHeal, healTarget);
        }

        // Priority 2: Apply missing buff to self or highest-threat ally.
        BattleAbilityCandidateView? bestBuff = PickBestMissingBuffAbility(actor, aliveAllies, usable, out BattleUnitView? buffTarget);
        if (bestBuff is not null && buffTarget is not null)
        {
            return BuildAbilityCommandForTarget(actor, bestBuff, buffTarget);
        }

        // Choose offensive target once according to TargetPreference for debuff/damage/fallback.
        BattleUnitView offensiveTarget = SelectOpponent(aliveOpponents, preference, random);

        // Priority 3: Apply a debuff the target does not already have.
        BattleAbilityCandidateView? bestDebuff = PickBestUnappliedDebuffAbility(usable, offensiveTarget);
        if (bestDebuff is not null)
        {
            return BattleCommand.Ability(actor.UnitId, bestDebuff.AbilityId, offensiveTarget.UnitId);
        }

        // Priority 4: Highest-power damage ability (tie-break by MpCost desc, AbilityId ordinal asc).
        BattleAbilityCandidateView? bestDamage = PickBestDamageAbility(usable);
        if (bestDamage is not null)
        {
            return BattleCommand.Ability(actor.UnitId, bestDamage.AbilityId, offensiveTarget.UnitId);
        }

        // Fallback: basic attack.
        return BattleCommand.Attack(actor.UnitId, offensiveTarget.UnitId);
    }

    private BattleCommand DecideBossScripted(
        BattleSnapshotView snapshot,
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveAllies,
        IReadOnlyList<BattleUnitView> aliveOpponents,
        AiTargetPreference preference,
        BattleRandom random)
    {
        IReadOnlyList<BattleAbilityCandidateView> usable = actor.UsableAbilities;
        if (usable.Count == 0)
        {
            return DecideBasicAttack(actor, aliveOpponents, preference, random);
        }

        bool isEnraged = actor.HasTag(BattleTagIds.StateBossEnraged);

        // Boss Phase Override A: Emergency self/ally heal when <= BossEmergencyHealThresholdPercent (unless enraged on non-3rd rounds).
        if (!isEnraged || snapshot.CurrentRound % 3 == 0)
        {
            BattleAbilityCandidateView? emergencyHeal = PickBestHealAbility(
                actor,
                aliveAllies,
                usable,
                _options.BossEmergencyHealThresholdPercent,
                out BattleUnitView? healTarget);
            if (emergencyHeal is not null && healTarget is not null)
            {
                return BuildAbilityCommandForTarget(actor, emergencyHeal, healTarget);
            }
        }

        // Boss Phase Override B: Enraged bosses aggressively prioritize highest-power damage, then debuff.
        if (isEnraged)
        {
            BattleUnitView enragedTarget = SelectOpponent(aliveOpponents, preference, random);
            BattleAbilityCandidateView? enragedDamage = PickBestDamageAbility(usable);
            if (enragedDamage is not null)
            {
                return BattleCommand.Ability(actor.UnitId, enragedDamage.AbilityId, enragedTarget.UnitId);
            }

            BattleAbilityCandidateView? enragedDebuff = PickFirstCategoryAbility(usable, BattleAbilityCategory.Debuff);
            if (enragedDebuff is not null)
            {
                return BattleCommand.Ability(actor.UnitId, enragedDebuff.AbilityId, enragedTarget.UnitId);
            }

            return BattleCommand.Attack(actor.UnitId, enragedTarget.UnitId);
        }

        // Deterministic 3-round boss cadence:
        //   Round 1, 4, 7... (phase 0): Opener burst -> Damage -> Debuff -> Buff -> Attack
        //   Round 2, 5, 8... (phase 1): Pressure     -> Debuff -> Buff -> Damage -> Attack
        //   Round 3, 6, 9... (phase 2): Sustain/Peak -> Routine Heal (<75%) -> Damage -> Debuff -> Attack
        int phase = Math.Max(0, snapshot.CurrentRound - 1) % 3;

        if (phase == 2)
        {
            BattleAbilityCandidateView? routineHeal = PickBestHealAbility(
                actor,
                aliveAllies,
                usable,
                _options.RoutineHealCeilingPercent - 1,
                out BattleUnitView? routineHealTarget);
            if (routineHeal is not null && routineHealTarget is not null)
            {
                return BuildAbilityCommandForTarget(actor, routineHeal, routineHealTarget);
            }
        }

        BattleAbilityCandidateView? chosen = phase switch
        {
            0 => PickBestDamageAbility(usable)
                ?? PickFirstCategoryAbility(usable, BattleAbilityCategory.Debuff)
                ?? PickFirstCategoryAbility(usable, BattleAbilityCategory.Buff),
            1 => PickFirstCategoryAbility(usable, BattleAbilityCategory.Debuff)
                ?? PickFirstCategoryAbility(usable, BattleAbilityCategory.Buff)
                ?? PickBestDamageAbility(usable),
            _ => PickBestDamageAbility(usable)
                ?? PickFirstCategoryAbility(usable, BattleAbilityCategory.Debuff)
                ?? PickFirstCategoryAbility(usable, BattleAbilityCategory.Buff),
        };

        if (chosen is not null)
        {
            return BuildAbilityCommand(actor, chosen, aliveAllies, aliveOpponents, preference, random);
        }

        return DecideBasicAttack(actor, aliveOpponents, preference, random);
    }

    private BattleCommand? TryDecidePartyHealingItem(
        BattleSnapshotView snapshot,
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveAllies)
    {
        BattleUnitView? mostInjured = SelectLowestHpRatioAlly(aliveAllies);
        if (mostInjured is null || !IsHpPercentAtOrBelow(mostInjured, _options.PartyItemHealThresholdPercent))
        {
            return null;
        }

        // ItemStocks are already sorted by ItemId ordinal; pick first usable healing item with AvailableCount > 0.
        for (int i = 0; i < snapshot.ItemStocks.Count; i++)
        {
            BattleItemStockState stock = snapshot.ItemStocks[i];
            if (stock.IsBattleUsable
                && stock.AvailableCount > 0
                && !string.IsNullOrWhiteSpace(stock.UseEffectId)
                && stock.UseEffectId.Contains("heal", StringComparison.OrdinalIgnoreCase))
            {
                return BattleCommand.Item(actor.UnitId, stock.ItemId, mostInjured.UnitId);
            }
        }

        return null;
    }

    private int ComputeAbilityWeight(
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveAllies,
        BattleAbilityCandidateView ability)
    {
        switch (ability.Category)
        {
            case BattleAbilityCategory.Heal:
            {
                BattleUnitView? candidate = ability.TargetKind == BattleAbilityTargetKind.Self
                    ? actor
                    : SelectLowestHpRatioAlly(aliveAllies);
                return candidate is not null && IsHpPercentBelow(candidate, _options.RoutineHealCeilingPercent)
                    ? 60
                    : 0;
            }

            case BattleAbilityCategory.Damage:
                return 50 + Math.Clamp(ability.BasePower, 0, 100);

            case BattleAbilityCategory.Debuff:
                return 55;

            case BattleAbilityCategory.Buff:
                return 45;

            default:
                return 30;
        }
    }

    private static BattleCommand BuildAbilityCommand(
        BattleUnitView actor,
        BattleAbilityCandidateView ability,
        IReadOnlyList<BattleUnitView> aliveAllies,
        IReadOnlyList<BattleUnitView> aliveOpponents,
        AiTargetPreference preference,
        BattleRandom random)
    {
        if (ability.TargetKind == BattleAbilityTargetKind.Self)
        {
            return BattleCommand.Ability(actor.UnitId, ability.AbilityId, actor.UnitId);
        }

        if (ability.TargetKind == BattleAbilityTargetKind.Ally)
        {
            BattleUnitView? allyTarget = ability.Category == BattleAbilityCategory.Heal
                ? SelectLowestHpRatioAlly(aliveAllies)
                : SelectBestBuffAlly(aliveAllies, ability);
            string targetId = allyTarget?.UnitId ?? actor.UnitId;
            return BattleCommand.Ability(actor.UnitId, ability.AbilityId, targetId);
        }

        BattleUnitView opponent = SelectOpponent(aliveOpponents, preference, random);
        return BattleCommand.Ability(actor.UnitId, ability.AbilityId, opponent.UnitId);
    }

    private static BattleCommand BuildAbilityCommandForTarget(
        BattleUnitView actor,
        BattleAbilityCandidateView ability,
        BattleUnitView target)
    {
        return ability.TargetKind == BattleAbilityTargetKind.Self
            ? BattleCommand.Ability(actor.UnitId, ability.AbilityId, actor.UnitId)
            : BattleCommand.Ability(actor.UnitId, ability.AbilityId, target.UnitId);
    }

    private static BattleAbilityCandidateView? PickBestHealAbility(
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveAllies,
        IReadOnlyList<BattleAbilityCandidateView> usable,
        int maxHpPercentInclusive,
        out BattleUnitView? chosenTarget)
    {
        BattleAbilityCandidateView? best = null;
        chosenTarget = null;

        for (int i = 0; i < usable.Count; i++)
        {
            BattleAbilityCandidateView ability = usable[i];
            if (ability.Category != BattleAbilityCategory.Heal)
            {
                continue;
            }

            BattleUnitView? target = ability.TargetKind == BattleAbilityTargetKind.Self
                ? actor
                : SelectLowestHpRatioAlly(aliveAllies);
            if (target is null || !IsHpPercentAtOrBelow(target, maxHpPercentInclusive))
            {
                continue;
            }

            if (best is null
                || ability.BasePower > best.BasePower
                || (ability.BasePower == best.BasePower && StringComparer.Ordinal.Compare(ability.AbilityId, best.AbilityId) < 0))
            {
                best = ability;
                chosenTarget = target;
            }
        }

        return best;
    }

    private static BattleAbilityCandidateView? PickBestMissingBuffAbility(
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveAllies,
        IReadOnlyList<BattleAbilityCandidateView> usable,
        out BattleUnitView? chosenTarget)
    {
        chosenTarget = null;
        for (int i = 0; i < usable.Count; i++)
        {
            BattleAbilityCandidateView ability = usable[i];
            if (ability.Category != BattleAbilityCategory.Buff)
            {
                continue;
            }

            if (ability.TargetKind == BattleAbilityTargetKind.Self)
            {
                if (!UnitHasAllGrantedTags(actor, ability))
                {
                    chosenTarget = actor;
                    return ability;
                }
            }
            else if (ability.TargetKind == BattleAbilityTargetKind.Ally)
            {
                BattleUnitView? ally = SelectBestBuffAlly(aliveAllies, ability);
                if (ally is not null && !UnitHasAllGrantedTags(ally, ability))
                {
                    chosenTarget = ally;
                    return ability;
                }
            }
        }

        return null;
    }

    private static BattleAbilityCandidateView? PickBestUnappliedDebuffAbility(
        IReadOnlyList<BattleAbilityCandidateView> usable,
        BattleUnitView target)
    {
        for (int i = 0; i < usable.Count; i++)
        {
            BattleAbilityCandidateView ability = usable[i];
            if (ability.Category != BattleAbilityCategory.Debuff)
            {
                continue;
            }

            if (!UnitHasAllStatusTags(target, ability))
            {
                return ability;
            }
        }

        return null;
    }

    private static BattleAbilityCandidateView? PickBestDamageAbility(IReadOnlyList<BattleAbilityCandidateView> usable)
    {
        BattleAbilityCandidateView? best = null;
        for (int i = 0; i < usable.Count; i++)
        {
            BattleAbilityCandidateView ability = usable[i];
            if (ability.Category != BattleAbilityCategory.Damage)
            {
                continue;
            }

            if (best is null
                || ability.BasePower > best.BasePower
                || (ability.BasePower == best.BasePower && ability.MpCost > best.MpCost)
                || (ability.BasePower == best.BasePower && ability.MpCost == best.MpCost && StringComparer.Ordinal.Compare(ability.AbilityId, best.AbilityId) < 0))
            {
                best = ability;
            }
        }

        return best;
    }

    private static BattleAbilityCandidateView? PickFirstCategoryAbility(
        IReadOnlyList<BattleAbilityCandidateView> usable,
        BattleAbilityCategory category)
    {
        for (int i = 0; i < usable.Count; i++)
        {
            if (usable[i].Category == category)
            {
                return usable[i];
            }
        }

        return null;
    }

    private static BattleUnitView? SelectLowestHpRatioAlly(IReadOnlyList<BattleUnitView> aliveAllies)
    {
        if (aliveAllies.Count == 0)
        {
            return null;
        }

        BattleUnitView best = aliveAllies[0];
        for (int i = 1; i < aliveAllies.Count; i++)
        {
            BattleUnitView candidate = aliveAllies[i];
            long lhs = (long)candidate.CurrentHp * Math.Max(1, best.MaxHp);
            long rhs = (long)best.CurrentHp * Math.Max(1, candidate.MaxHp);
            int cmp = lhs.CompareTo(rhs);
            if (cmp < 0 || (cmp == 0 && StringComparer.Ordinal.Compare(candidate.UnitId, best.UnitId) < 0))
            {
                best = candidate;
            }
        }

        return best;
    }

    private static BattleUnitView? SelectBestBuffAlly(
        IReadOnlyList<BattleUnitView> aliveAllies,
        BattleAbilityCandidateView ability)
    {
        if (aliveAllies.Count == 0)
        {
            return null;
        }

        BattleUnitView? bestUnbuffed = null;
        BattleUnitView bestOverall = aliveAllies[0];

        for (int i = 0; i < aliveAllies.Count; i++)
        {
            BattleUnitView ally = aliveAllies[i];
            if (CompareHighestThreat(ally, bestOverall) < 0)
            {
                bestOverall = ally;
            }

            if (!UnitHasAllGrantedTags(ally, ability))
            {
                if (bestUnbuffed is null || CompareHighestThreat(ally, bestUnbuffed) < 0)
                {
                    bestUnbuffed = ally;
                }
            }
        }

        return bestUnbuffed ?? bestOverall;
    }

    private static bool UnitHasAllGrantedTags(BattleUnitView unit, BattleAbilityCandidateView ability)
    {
        if (ability.GrantedEffectTags.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < ability.GrantedEffectTags.Count; i++)
        {
            if (!unit.HasTag(ability.GrantedEffectTags[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool UnitHasAllStatusTags(BattleUnitView unit, BattleAbilityCandidateView ability)
    {
        bool sawStatusTag = false;
        for (int i = 0; i < ability.GrantedEffectTags.Count; i++)
        {
            string tag = ability.GrantedEffectTags[i];
            if (!tag.StartsWith("State.Status.", StringComparison.Ordinal))
            {
                continue;
            }

            sawStatusTag = true;
            if (!unit.HasTag(tag))
            {
                return false;
            }
        }

        return sawStatusTag;
    }

    private static bool IsHpPercentAtOrBelow(BattleUnitView unit, int thresholdPercent)
        => (long)unit.CurrentHp * 100L <= (long)Math.Max(1, unit.MaxHp) * thresholdPercent;

    private static bool IsHpPercentBelow(BattleUnitView unit, int ceilingPercent)
        => (long)unit.CurrentHp * 100L < (long)Math.Max(1, unit.MaxHp) * ceilingPercent;

    private static BattleCommand DecideBasicAttack(
        BattleUnitView actor,
        IReadOnlyList<BattleUnitView> aliveOpponents,
        AiTargetPreference preference,
        BattleRandom random)
    {
        BattleUnitView target = SelectOpponent(aliveOpponents, preference, random);
        return BattleCommand.Attack(actor.UnitId, target.UnitId);
    }

    private static int CompareLowestHp(BattleUnitView left, BattleUnitView right)
    {
        int hpCmp = left.CurrentHp.CompareTo(right.CurrentHp);
        if (hpCmp != 0)
        {
            return hpCmp;
        }

        long lhsRatio = (long)left.CurrentHp * Math.Max(1, right.MaxHp);
        long rhsRatio = (long)right.CurrentHp * Math.Max(1, left.MaxHp);
        int ratioCmp = lhsRatio.CompareTo(rhsRatio);
        if (ratioCmp != 0)
        {
            return ratioCmp;
        }

        int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
        return slotCmp != 0
            ? slotCmp
            : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
    }

    private static int CompareHighestThreat(BattleUnitView left, BattleUnitView right)
    {
        int threatCmp = right.ThreatScore.CompareTo(left.ThreatScore);
        if (threatCmp != 0)
        {
            return threatCmp;
        }

        int hpCmp = right.CurrentHp.CompareTo(left.CurrentHp);
        if (hpCmp != 0)
        {
            return hpCmp;
        }

        int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
        return slotCmp != 0
            ? slotCmp
            : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
    }

    private static IReadOnlyDictionary<string, AiPolicySpec> FreezePolicies(IReadOnlyDictionary<string, AiPolicySpec>? source)
    {
        if (source is null || source.Count == 0)
        {
            return ReadOnlyDictionary<string, AiPolicySpec>.Empty;
        }

        var copy = new Dictionary<string, AiPolicySpec>(source.Count, StringComparer.Ordinal);
        foreach ((string key, AiPolicySpec value) in source)
        {
            if (!string.IsNullOrWhiteSpace(key) && value is not null)
            {
                copy[key] = value;
            }
        }

        return new ReadOnlyDictionary<string, AiPolicySpec>(copy);
    }
}
