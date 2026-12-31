using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.Director;

/// <summary>
/// Instance-scoped, synchronous EncounterDirector dispatcher owned exclusively by a single
/// <see cref="BattleSession"/>. Contains zero static mutable state and zero multicast C# events.
/// </summary>
public sealed class EncounterDirectorRuntime : IBattleDirectorHook
{
    public const int DefaultMaxReentrancyDepth = 8;
    public const string DirectorSourceCategory = "BattleDirector";

    public const string DiagnosticCodeReentrancyLimit = "ReentrancyDepthLimitExceeded";
    public const string DiagnosticCodeReinforcementSlotsFull = "ReinforcementSlotsFull";
    public const string DiagnosticCodeEnemyNotFound = "EnemyNotFound";
    public const string DiagnosticCodeLootPoolNotFound = "LootPoolNotFound";
    public const string DiagnosticCodeAiPolicyNotFound = "AiPolicyNotFound";
    public const string DiagnosticCodeEffectNotFound = "EffectNotFound";
    public const string DiagnosticCodeInvalidTagId = "InvalidTagId";
    public const string DiagnosticCodeQueueAbilityCasterNotFound = "QueueAbilityCasterNotFound";
    public const string DiagnosticCodeQueueAbilityNotExecuting = "QueueAbilityNotInExecutingState";

    private readonly BattleEncounterSpec _encounter;
    private readonly int _maxReentrancyDepth;
    private readonly HashSet<string> _consumedOnceRuleIds = new(StringComparer.Ordinal);
    private int _reentrancyDepth;

    internal EncounterDirectorRuntime(BattleEncounterSpec encounter, int maxReentrancyDepth = DefaultMaxReentrancyDepth)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        if (maxReentrancyDepth <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReentrancyDepth),
                maxReentrancyDepth,
                "MaxReentrancyDepth must be positive.");
        }

        _encounter = encounter;
        _maxReentrancyDepth = maxReentrancyDepth;
    }

    /// <summary>Maximum allowed synchronous reentrancy depth for chained director triggers.</summary>
    public int MaxReentrancyDepth => _maxReentrancyDepth;

    /// <summary>Current synchronous reentrancy depth (0 when idle).</summary>
    public int CurrentReentrancyDepth => _reentrancyDepth;

    /// <summary>Returns <see langword="true"/> if the specified <c>Once</c> rule has already fired in this battle.</summary>
    public bool HasConsumedOnceRule(string ruleId)
        => !string.IsNullOrWhiteSpace(ruleId) && _consumedOnceRuleIds.Contains(ruleId);

    /// <summary>
    /// Returns a deterministic, ordinal-sorted read-only snapshot of all consumed <c>Once</c> rule IDs
    /// in this battle instance (suitable for round-by-round logic checksum serialization).
    /// </summary>
    public IReadOnlyList<string> GetConsumedOnceRuleIds()
    {
        if (_consumedOnceRuleIds.Count == 0)
        {
            return ReadOnlyCollection<string>.Empty;
        }

        string[] sorted = new string[_consumedOnceRuleIds.Count];
        _consumedOnceRuleIds.CopyTo(sorted);
        Array.Sort(sorted, StringComparer.Ordinal);
        return Array.AsReadOnly(sorted);
    }

    internal void RestoreConsumedOnceRuleIds(IReadOnlyList<string> ruleIds)
    {
        _consumedOnceRuleIds.Clear();
        for (int i = 0; i < ruleIds.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(ruleIds[i]))
            {
                _consumedOnceRuleIds.Add(ruleIds[i]);
            }
        }
    }

    void IBattleDirectorHook.OnHook(BattleDirectorHookContext context)
        => DispatchHook(context);

    internal void DispatchHook(BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        if (session.HasForcedOutcome || session.Phase == BattleSessionPhase.Ended)
        {
            return;
        }

        IReadOnlyList<EncounterDirectorRuleSpec> rules = _encounter.GetRulesForHook(context.Hook);
        if (rules.Count == 0)
        {
            return;
        }

        if (_reentrancyDepth >= _maxReentrancyDepth)
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeReentrancyLimit,
                $"Director hook '{context.Hook}' truncated after reaching max reentrancy depth {_maxReentrancyDepth}."));
            return;
        }

        _reentrancyDepth++;
        try
        {
            for (int i = 0; i < rules.Count; i++)
            {
                if (session.HasForcedOutcome || session.Phase == BattleSessionPhase.Ended)
                {
                    break;
                }

                EncounterDirectorRuleSpec rule = rules[i];
                if (rule.Once && _consumedOnceRuleIds.Contains(rule.RuleId))
                {
                    continue;
                }

                if (!EvaluateAllConditions(rule.Conditions, context))
                {
                    continue;
                }

                // Mark Once consumed BEFORE executing actions to prevent self-reentrant double triggers.
                if (rule.Once)
                {
                    _consumedOnceRuleIds.Add(rule.RuleId);
                }

                session.EmitLogicEvent(seq => new DirectorRuleTriggeredEvent(
                    seq,
                    session.CurrentRound,
                    session.CurrentWaveIndex,
                    rule.RuleId,
                    context.Hook.ToString(),
                    rule.Once));

                ExecuteRuleActions(rule, context);

                if (session.HasForcedOutcome)
                {
                    break;
                }
            }
        }
        finally
        {
            _reentrancyDepth--;
        }
    }

    // ----- Condition Evaluation (7 Canonical Condition Types) -----

    private static bool EvaluateAllConditions(
        IReadOnlyList<EncounterConditionSpec> conditions,
        BattleDirectorHookContext context)
    {
        for (int i = 0; i < conditions.Count; i++)
        {
            if (!EvaluateCondition(conditions[i], context))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EvaluateCondition(
        EncounterConditionSpec condition,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        return condition switch
        {
            RoundAtLeastConditionSpec roundAtLeast
                => session.CurrentRound >= roundAtLeast.MinRound,

            HpRatioBelowConditionSpec hpBelow
                => EvaluateHpRatioBelow(hpBelow, context),

            UnitHasTagConditionSpec unitHasTag
                => EvaluateUnitHasTag(unitHasTag, context),

            AliveEnemyCountAtMostConditionSpec aliveEnemyCount
                => CountAliveEnemies(session) <= aliveEnemyCount.MaxAliveEnemies,

            TargetEnemyDefeatedConditionSpec enemyDefeated
                => EvaluateTargetEnemyDefeated(enemyDefeated, context),

            ActionUsesAbilityConditionSpec usesAbility
                => !string.IsNullOrWhiteSpace(context.AbilityId)
                   && string.Equals(context.AbilityId, usesAbility.AbilityId, StringComparison.Ordinal),

            WaveIndexIsConditionSpec waveIs
                => session.CurrentWaveIndex == waveIs.WaveIndex,

            _ => false,
        };
    }

    private static bool EvaluateHpRatioBelow(
        HpRatioBelowConditionSpec condition,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;

        if (context.Hook == EncounterHook.OnHpBelow)
        {
            if (string.IsNullOrWhiteSpace(context.TargetUnitId)
                || !session.TryGetRuntimeUnit(context.TargetUnitId, out BattleUnit? unit)
                || unit is null
                || !unit.IsAlive)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(condition.EnemyId)
                && !string.Equals(unit.EnemyId, condition.EnemyId, StringComparison.Ordinal))
            {
                return false;
            }

            return IsHpRatioAtOrBelow(unit.CurrentHp, unit.MaxHp, condition.ThresholdPercent);
        }

        // Non-OnHpBelow hooks: evaluate against matching alive enemy (or context subject if EnemyId omitted).
        if (!string.IsNullOrWhiteSpace(condition.EnemyId))
        {
            IReadOnlyList<BattleUnit> enemies = session.GetRuntimeEnemyUnits();
            for (int i = 0; i < enemies.Count; i++)
            {
                BattleUnit enemy = enemies[i];
                if (enemy.IsAlive
                    && string.Equals(enemy.EnemyId, condition.EnemyId, StringComparison.Ordinal)
                    && IsHpRatioAtOrBelow(enemy.CurrentHp, enemy.MaxHp, condition.ThresholdPercent))
                {
                    return true;
                }
            }

            return false;
        }

        string? subjectId = context.TargetUnitId ?? context.ActorUnitId;
        if (!string.IsNullOrWhiteSpace(subjectId)
            && session.TryGetRuntimeUnit(subjectId, out BattleUnit? subject)
            && subject is not null
            && subject.IsAlive)
        {
            return IsHpRatioAtOrBelow(subject.CurrentHp, subject.MaxHp, condition.ThresholdPercent);
        }

        IReadOnlyList<BattleUnit> allEnemies = session.GetRuntimeEnemyUnits();
        for (int i = 0; i < allEnemies.Count; i++)
        {
            BattleUnit enemy = allEnemies[i];
            if (enemy.IsAlive && IsHpRatioAtOrBelow(enemy.CurrentHp, enemy.MaxHp, condition.ThresholdPercent))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Exact integer inequality: HP * 100 &lt;= MaxHP * thresholdPercent (for alive units only).</summary>
    private static bool IsHpRatioAtOrBelow(int currentHp, int maxHp, int thresholdPercent)
        => currentHp > 0
            && maxHp > 0
            && (long)currentHp * 100L <= (long)maxHp * thresholdPercent;

    private static bool EvaluateUnitHasTag(
        UnitHasTagConditionSpec condition,
        BattleDirectorHookContext context)
    {
        if (string.IsNullOrWhiteSpace(condition.TagId))
        {
            return false;
        }

        bool allowDeadTrigger = context.Hook == EncounterHook.OnUnitDefeated;
        List<BattleUnit> units = ResolveScopeUnits(condition.TargetScope, context, allowDeadTriggeringUnit: allowDeadTrigger);
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i].HasTag(condition.TagId))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EvaluateTargetEnemyDefeated(
        TargetEnemyDefeatedConditionSpec condition,
        BattleDirectorHookContext context)
    {
        if (string.IsNullOrWhiteSpace(condition.EnemyId))
        {
            return false;
        }

        BattleSession session = context.Session;
        if (context.Hook == EncounterHook.OnUnitDefeated)
        {
            return !string.IsNullOrWhiteSpace(context.TargetUnitId)
                && session.TryGetRuntimeUnit(context.TargetUnitId, out BattleUnit? defeated)
                && defeated is not null
                && defeated.Team == BattleTeam.Enemy
                && !defeated.IsAlive
                && string.Equals(defeated.EnemyId, condition.EnemyId, StringComparison.Ordinal);
        }

        IReadOnlyList<BattleEnemySpec> defeatedSpecs = session.DefeatedEnemySpecs;
        for (int i = 0; i < defeatedSpecs.Count; i++)
        {
            if (string.Equals(defeatedSpecs[i].EnemyId, condition.EnemyId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int CountAliveEnemies(BattleSession session)
    {
        IReadOnlyList<BattleUnit> enemies = session.GetRuntimeEnemyUnits();
        int count = 0;
        for (int i = 0; i < enemies.Count; i++)
        {
            if (enemies[i].IsAlive)
            {
                count++;
            }
        }

        return count;
    }

    // ----- Action Execution (10 Logic Actions + 4 Presentation Actions) -----

    private static void ExecuteRuleActions(
        EncounterDirectorRuleSpec rule,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        bool isLogicOnly = session.Options.EventMode == BattleEventMode.LogicOnly;
        bool forcedByThisRule = false;

        for (int i = 0; i < rule.Actions.Count; i++)
        {
            EncounterActionSpec action = rule.Actions[i];

            if (action is EncounterPresentationActionSpec presentationAction)
            {
                // If an inner reentrant rule (not this rule) forced the outcome, stop immediately.
                if (session.HasForcedOutcome && !forcedByThisRule)
                {
                    break;
                }

                // Batch hot-path mode skips all presentation resolution and object allocation.
                if (!isLogicOnly)
                {
                    ExecutePresentationAction(presentationAction, context);
                }

                continue;
            }

            // Once outcome is locked (either by this rule or by a reentrant rule), skip all remaining logic actions.
            if (session.HasForcedOutcome)
            {
                continue;
            }

            if (action is EncounterLogicActionSpec logicAction)
            {
                if (logicAction is ForceBattleOutcomeActionSpec forceOutcome)
                {
                    ExecuteForceBattleOutcome(rule, forceOutcome, session);
                    forcedByThisRule = true;
                }
                else
                {
                    ExecuteLogicAction(rule, logicAction, context);
                }
            }
        }
    }

    private static void ExecuteLogicAction(
        EncounterDirectorRuleSpec rule,
        EncounterLogicActionSpec action,
        BattleDirectorHookContext context)
    {
        switch (action)
        {
            case ApplyEffectActionSpec applyEffect:
                ExecuteApplyEffect(rule, applyEffect, context);
                break;

            case RemoveEffectActionSpec removeEffect:
                ExecuteRemoveEffect(removeEffect, context);
                break;

            case GrantTagActionSpec grantTag:
                ExecuteGrantTag(rule, grantTag, context);
                break;

            case RemoveTagActionSpec removeTag:
                ExecuteRemoveTag(rule, removeTag, context);
                break;

            case QueueAbilityActionSpec queueAbility:
                ExecuteQueueAbility(rule, queueAbility, context);
                break;

            case SpawnReinforcementActionSpec spawnReinforcement:
                ExecuteSpawnReinforcement(rule, spawnReinforcement, context);
                break;

            case GrantBonusItemActionSpec grantBonusItem:
                context.Session.RecordBonusItemGrant(grantBonusItem.ItemId, grantBonusItem.Quantity);
                break;

            case SwapBonusLootPoolActionSpec swapLootPool:
                ExecuteSwapBonusLootPool(rule, swapLootPool, context.Session);
                break;

            case SwitchAiPolicyActionSpec switchAiPolicy:
                ExecuteSwitchAiPolicy(rule, switchAiPolicy, context);
                break;
        }
    }

    private static void ExecuteApplyEffect(
        EncounterDirectorRuleSpec rule,
        ApplyEffectActionSpec action,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        var source = new GrantSource(rule.RuleId, DirectorSourceCategory);
        List<BattleUnit> targets = ResolveScopeUnits(action.TargetScope, context, allowDeadTriggeringUnit: false);

        for (int i = 0; i < targets.Count; i++)
        {
            if (session.HasForcedOutcome || session.Phase == BattleSessionPhase.Ended)
            {
                break;
            }

            BattleUnit target = targets[i];
            if (!target.IsAlive)
            {
                continue;
            }

            if (!target.AbilitySystem.Registry.ContainsEffect(action.EffectId))
            {
                session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                    seq,
                    session.CurrentRound,
                    session.CurrentWaveIndex,
                    DiagnosticCodeEffectNotFound,
                    $"Rule '{rule.RuleId}' could not find effect '{action.EffectId}' for unit '{target.UnitId}'."));
                continue;
            }

            int hpBefore = target.CurrentHp;
            target.AbilitySystem.Effects.ApplyEffect(action.EffectId, source, EffectApplyOptions.Empty);

            if (target.CurrentHp < hpBefore)
            {
                session.NotifyUnitHpLoss(target, hpBefore, attackerUnitId: null);
            }
        }
    }

    private static void ExecuteRemoveEffect(
        RemoveEffectActionSpec action,
        BattleDirectorHookContext context)
    {
        List<BattleUnit> targets = ResolveScopeUnits(action.TargetScope, context, allowDeadTriggeringUnit: false);
        for (int i = 0; i < targets.Count; i++)
        {
            BattleUnit target = targets[i];
            if (!target.IsAlive)
            {
                continue;
            }

            IReadOnlyList<ActiveEffectInstance> activeEffects = target.AbilitySystem.Effects.GetActiveEffects();
            List<GrantHandle>? handlesToRevoke = null;
            for (int e = 0; e < activeEffects.Count; e++)
            {
                if (string.Equals(activeEffects[e].EffectId, action.EffectId, StringComparison.OrdinalIgnoreCase))
                {
                    handlesToRevoke ??= [];
                    handlesToRevoke.Add(activeEffects[e].Handle);
                }
            }

            if (handlesToRevoke is not null)
            {
                handlesToRevoke.Sort();
                for (int h = 0; h < handlesToRevoke.Count; h++)
                {
                    target.AbilitySystem.Effects.Revoke(handlesToRevoke[h]);
                }
            }
        }
    }

    private static void ExecuteGrantTag(
        EncounterDirectorRuleSpec rule,
        GrantTagActionSpec action,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        if (!GameplayTag.TryParse(action.TagId, out GameplayTag tag))
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeInvalidTagId,
                $"Rule '{rule.RuleId}' attempted to grant invalid tag '{action.TagId}'."));
            return;
        }

        if (action.TagId.StartsWith(BattleEncounterSpec.BattlefieldRuleTagPrefix, StringComparison.Ordinal))
        {
            session.AddBattlefieldRuleTag(action.TagId);
        }

        var source = new GrantSource(rule.RuleId, DirectorSourceCategory);
        List<BattleUnit> targets = ResolveScopeUnits(action.TargetScope, context, allowDeadTriggeringUnit: false);
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].IsAlive)
            {
                targets[i].AbilitySystem.Tags.Grant(tag, source);
            }
        }
    }

    private static void ExecuteRemoveTag(
        EncounterDirectorRuleSpec rule,
        RemoveTagActionSpec action,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        if (!GameplayTag.TryParse(action.TagId, out GameplayTag tag))
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeInvalidTagId,
                $"Rule '{rule.RuleId}' attempted to remove invalid tag '{action.TagId}'."));
            return;
        }

        if (action.TagId.StartsWith(BattleEncounterSpec.BattlefieldRuleTagPrefix, StringComparison.Ordinal))
        {
            session.RemoveBattlefieldRuleTag(action.TagId);
        }

        List<BattleUnit> targets = ResolveScopeUnits(action.TargetScope, context, allowDeadTriggeringUnit: false);
        for (int i = 0; i < targets.Count; i++)
        {
            BattleUnit target = targets[i];
            if (!target.IsAlive)
            {
                continue;
            }

            IReadOnlyList<TagGrantRecord> directGrants = target.AbilitySystem.GetActiveGrants().TagGrants;
            List<GrantHandle>? handlesToRevoke = null;
            for (int g = 0; g < directGrants.Count; g++)
            {
                if (directGrants[g].Tag == tag)
                {
                    handlesToRevoke ??= [];
                    handlesToRevoke.Add(directGrants[g].Handle);
                }
            }

            if (handlesToRevoke is not null)
            {
                handlesToRevoke.Sort();
                for (int h = 0; h < handlesToRevoke.Count; h++)
                {
                    target.AbilitySystem.Tags.Revoke(handlesToRevoke[h]);
                }
            }
        }
    }

    private static void ExecuteQueueAbility(
        EncounterDirectorRuleSpec rule,
        QueueAbilityActionSpec action,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        BattleUnit? caster = ResolveAliveCasterEnemy(session, action.CasterEnemyId, context);
        if (caster is null)
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeQueueAbilityCasterNotFound,
                $"Rule '{rule.RuleId}' could not find alive caster enemy '{action.CasterEnemyId}' for ability '{action.AbilityId}'."));
            return;
        }

        List<BattleUnit> targetUnits = action.TargetScope == EncounterTargetScope.Self
            ? [caster]
            : ResolveScopeUnits(action.TargetScope, context, allowDeadTriggeringUnit: false);

        string[] targetIds = new string[targetUnits.Count];
        for (int i = 0; i < targetUnits.Count; i++)
        {
            targetIds[i] = targetUnits[i].UnitId;
        }

        var command = BattleCommand.Ability(caster.UnitId, action.AbilityId, targetIds);
        if (session.SchedulerState is not (TurnScheduling.TurnSchedulerState.Running or TurnScheduling.TurnSchedulerState.Waiting))
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeQueueAbilityNotExecuting,
                $"Rule '{rule.RuleId}' could not queue '{action.AbilityId}' for '{caster.UnitId}' while scheduler is '{session.SchedulerState}'."));
            return;
        }

        session.TryScheduleExtraAction(
            caster.UnitId,
            command,
            canTriggerCombo: false,
            sourceReason: $"Director:{rule.RuleId}");
    }

    private static void ExecuteSpawnReinforcement(
        EncounterDirectorRuleSpec rule,
        SpawnReinforcementActionSpec action,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        if (!session.TryResolveEnemySpec(action.EnemyId, out BattleEnemySpec? enemySpec) || enemySpec is null)
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeEnemyNotFound,
                $"Rule '{rule.RuleId}' could not resolve reinforcement enemy '{action.EnemyId}'."));
            return;
        }

        BattleUnit? spawned = session.TrySpawnReinforcement(
            enemySpec,
            action.FormationSlot,
            enemySpec.Level,
            enemySpec.DefaultAiPolicy);

        if (spawned is null)
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeReinforcementSlotsFull,
                $"Rule '{rule.RuleId}' skipped spawning '{action.EnemyId}' (preferred slot {action.FormationSlot}): all 6 enemy slots are occupied."));
            return;
        }

        session.EmitLogicEvent(seq => new ReinforcementSpawnedEvent(
            seq,
            session.CurrentRound,
            session.CurrentWaveIndex,
            rule.RuleId,
            spawned.UnitId,
            enemySpec.EnemyId,
            action.FormationSlot,
            spawned.FormationSlot));
    }

    private static void ExecuteSwapBonusLootPool(
        EncounterDirectorRuleSpec rule,
        SwapBonusLootPoolActionSpec action,
        BattleSession session)
    {
        if (!session.TryResolveLootPool(action.LootPoolId, out LootPoolSpec? lootPool) || lootPool is null)
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeLootPoolNotFound,
                $"Rule '{rule.RuleId}' could not resolve bonus loot pool '{action.LootPoolId}'."));
            return;
        }

        session.SetActiveBonusLootPool(lootPool);
    }

    private static void ExecuteSwitchAiPolicy(
        EncounterDirectorRuleSpec rule,
        SwitchAiPolicyActionSpec action,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        if (!session.TryResolveAiPolicy(action.AiPolicyId, out _))
        {
            session.EmitLogicEvent(seq => new DirectorDiagnosticEvent(
                seq,
                session.CurrentRound,
                session.CurrentWaveIndex,
                DiagnosticCodeAiPolicyNotFound,
                $"Rule '{rule.RuleId}' could not resolve AI policy '{action.AiPolicyId}'."));
            return;
        }

        List<BattleUnit> targets = ResolveScopeUnits(action.TargetScope, context, allowDeadTriggeringUnit: false);
        for (int i = 0; i < targets.Count; i++)
        {
            BattleUnit unit = targets[i];
            if (!unit.IsAlive || unit.Team != BattleTeam.Enemy)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(action.EnemyId)
                && !string.Equals(unit.EnemyId, action.EnemyId, StringComparison.Ordinal))
            {
                continue;
            }

            session.SetUnitAiPolicy(unit.UnitId, action.AiPolicyId);
        }
    }

    private static void ExecuteForceBattleOutcome(
        EncounterDirectorRuleSpec rule,
        ForceBattleOutcomeActionSpec action,
        BattleSession session)
    {
        BattleOutcome mapped = action.Outcome switch
        {
            EncounterForcedOutcome.Victory => BattleOutcome.Victory,
            EncounterForcedOutcome.Defeat => BattleOutcome.Defeat,
            EncounterForcedOutcome.Retreat => BattleOutcome.Escaped,
            _ => BattleOutcome.None,
        };

        if (mapped != BattleOutcome.None)
        {
            session.SetForcedOutcome(mapped, $"DirectorRule:{rule.RuleId}");
        }
    }

    private static void ExecutePresentationAction(
        EncounterPresentationActionSpec action,
        BattleDirectorHookContext context)
    {
        BattleSession session = context.Session;
        switch (action)
        {
            case PlayCueActionSpec playCue:
                List<BattleUnit> targets = ResolveScopeUnits(
                    playCue.TargetScope,
                    context,
                    allowDeadTriggeringUnit: context.Hook == EncounterHook.OnUnitDefeated);

                if (targets.Count == 0)
                {
                    session.EmitPresentationEvent((seq, afterLogic) => new PlayCuePresentationEvent(
                        seq,
                        session.CurrentRound,
                        session.CurrentWaveIndex,
                        afterLogic,
                        playCue.CueId,
                        TargetUnitId: null));
                }
                else
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        string targetId = targets[i].UnitId;
                        session.EmitPresentationEvent((seq, afterLogic) => new PlayCuePresentationEvent(
                            seq,
                            session.CurrentRound,
                            session.CurrentWaveIndex,
                            afterLogic,
                            playCue.CueId,
                            targetId));
                    }
                }

                break;

            case ShowBannerTextActionSpec showBanner:
                session.EmitPresentationEvent((seq, afterLogic) => new ShowBannerTextPresentationEvent(
                    seq,
                    session.CurrentRound,
                    session.CurrentWaveIndex,
                    afterLogic,
                    showBanner.TextKey));
                break;

            case ChangeBgmActionSpec changeBgm:
                session.EmitPresentationEvent((seq, afterLogic) => new ChangeBgmPresentationEvent(
                    seq,
                    session.CurrentRound,
                    session.CurrentWaveIndex,
                    afterLogic,
                    changeBgm.BgmCueId));
                break;

            case PlayBattleScriptActionSpec playScript:
                session.EmitPresentationEvent((seq, afterLogic) => new PlayBattleScriptPresentationEvent(
                    seq,
                    session.CurrentRound,
                    session.CurrentWaveIndex,
                    afterLogic,
                    playScript.ScriptId,
                    playScript.EntryNode));
                break;
        }
    }

    // ----- Deterministic Scope Resolution Helpers -----

    private static BattleUnit? ResolveAliveCasterEnemy(
        BattleSession session,
        string casterEnemyId,
        BattleDirectorHookContext context)
    {
        if (string.IsNullOrWhiteSpace(casterEnemyId))
        {
            return null;
        }

        // Prefer the hook's triggering/actor unit when it is an alive enemy matching casterEnemyId.
        string? preferredId = context.Hook == EncounterHook.OnBeforeAction
            ? context.ActorUnitId
            : context.TargetUnitId ?? context.ActorUnitId;

        if (!string.IsNullOrWhiteSpace(preferredId)
            && session.TryGetRuntimeUnit(preferredId, out BattleUnit? preferred)
            && preferred is not null
            && preferred.IsAlive
            && preferred.Team == BattleTeam.Enemy
            && string.Equals(preferred.EnemyId, casterEnemyId, StringComparison.Ordinal))
        {
            return preferred;
        }

        IReadOnlyList<BattleUnit> enemies = session.GetRuntimeEnemyUnits();
        BattleUnit? best = null;
        for (int i = 0; i < enemies.Count; i++)
        {
            BattleUnit candidate = enemies[i];
            if (!candidate.IsAlive || !string.Equals(candidate.EnemyId, casterEnemyId, StringComparison.Ordinal))
            {
                continue;
            }

            if (best is null || CompareCanonicalUnitOrder(candidate, best) < 0)
            {
                best = candidate;
            }
        }

        return best;
    }

    private static List<BattleUnit> ResolveScopeUnits(
        EncounterTargetScope scope,
        BattleDirectorHookContext context,
        bool allowDeadTriggeringUnit)
    {
        BattleSession session = context.Session;
        var resolved = new List<BattleUnit>();

        switch (scope)
        {
            case EncounterTargetScope.AllEnemies:
                AddAliveUnitsSorted(session.GetRuntimeEnemyUnits(), resolved);
                break;

            case EncounterTargetScope.AllAllies:
                AddAliveUnitsSorted(session.GetRuntimePartyUnits(), resolved);
                break;

            case EncounterTargetScope.BossUnit:
                IReadOnlyList<BattleUnit> enemies = session.GetRuntimeEnemyUnits();
                for (int i = 0; i < enemies.Count; i++)
                {
                    BattleUnit enemy = enemies[i];
                    if (enemy.IsAlive && enemy.EnemySpec?.Rank == EnemyRank.Boss)
                    {
                        resolved.Add(enemy);
                    }
                }

                resolved.Sort(CompareCanonicalUnitOrder);
                break;

            case EncounterTargetScope.TriggeringUnit:
                string? triggerId = ResolveTriggerUnitId(context);
                if (!string.IsNullOrWhiteSpace(triggerId)
                    && session.TryGetRuntimeUnit(triggerId, out BattleUnit? triggerUnit)
                    && triggerUnit is not null
                    && (triggerUnit.IsAlive || allowDeadTriggeringUnit))
                {
                    resolved.Add(triggerUnit);
                }

                break;

            case EncounterTargetScope.Self:
                string? selfId = context.Hook == EncounterHook.OnBeforeAction
                    ? context.ActorUnitId
                    : context.TargetUnitId ?? context.ActorUnitId;
                if (!string.IsNullOrWhiteSpace(selfId)
                    && session.TryGetRuntimeUnit(selfId, out BattleUnit? selfUnit)
                    && selfUnit is not null
                    && (selfUnit.IsAlive || allowDeadTriggeringUnit))
                {
                    resolved.Add(selfUnit);
                }

                break;
        }

        return resolved;
    }

    private static string? ResolveTriggerUnitId(BattleDirectorHookContext context)
        => context.Hook switch
        {
            EncounterHook.OnBeforeAction => context.ActorUnitId,
            EncounterHook.OnHpBelow => context.TargetUnitId,
            EncounterHook.OnUnitDefeated => context.TargetUnitId,
            _ => context.TargetUnitId ?? context.ActorUnitId,
        };

    private static void AddAliveUnitsSorted(IReadOnlyList<BattleUnit> source, List<BattleUnit> destination)
    {
        for (int i = 0; i < source.Count; i++)
        {
            if (source[i].IsAlive)
            {
                destination.Add(source[i]);
            }
        }

        destination.Sort(CompareCanonicalUnitOrder);
    }

    private static int CompareCanonicalUnitOrder(BattleUnit left, BattleUnit right)
    {
        int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
        return slotCmp != 0
            ? slotCmp
            : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
    }
}
