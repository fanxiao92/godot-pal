using System.Collections.ObjectModel;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.Replay;

/// <summary>
/// Deterministic single-battle replay player driven by the exact same <see cref="BattleSession"/>
/// simulation kernel. Combines per-round lightweight state anchors with deterministic forward
/// fast-forward to support <see cref="StepAction"/>, <see cref="StepRound"/>,
/// <see cref="SeekToRound"/>, and <see cref="SeekToAction"/> (both forward jumps and rewinds),
/// exposing full per-step diagnostics and round-by-round SHA-256 checksum verification.
/// </summary>
public sealed class BattleReplayPlayer
{
    private readonly BattleReplayLog _log;
    private readonly BattleSessionOptions _sessionOptions;
    private readonly Dictionary<(int RoundNumber, int SlotId, string ActorUnitId), BattleReplayExternalDecisionEntry> _externalDecisionsByKey;
    private readonly Dictionary<int, RoundAnchorRecord> _roundAnchors = [];

    private BattleSession _session;
    private int _currentActionIndex;
    private BattleReplayStepView _currentView;

    public BattleReplayPlayer(BattleReplayLog log, BattleReplayPlayerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        BattleReplayPlayerOptions effectiveOptions = options ?? BattleReplayPlayerOptions.Default;

        _log = log;
        _sessionOptions = BuildSessionOptions(log, effectiveOptions);
        _externalDecisionsByKey = BuildExternalDecisionLookup(log.ExternalTargetDecisions);

        _session = new BattleSession(_log.Setup, _sessionOptions);
        _currentActionIndex = 0;
        _currentView = BuildStepView(
            actionIndex: 0,
            executedRoundNumber: 0,
            executedSlotId: null,
            actorUnitId: null,
            roundEnded: false,
            prevLogicCount: 0,
            prevAllEventCount: 0);

        // Cache Round 1 opening state anchor (ActionIndex == 0) for instant rewind to start.
        CaptureAnchorIfPlanning(roundNumber: 1);
    }

    public BattleReplayLog Log => _log;

    public BattleReplayStepView CurrentView => _currentView;

    public int CurrentActionIndex => _currentActionIndex;

    public int CurrentRound => _session.CurrentRound;

    public int CurrentWaveIndex => _session.CurrentWaveIndex;

    public BattleSessionPhase Phase => _session.Phase;

    public BattleOutcome Outcome => _session.Outcome;

    public bool IsEnded => _session.Phase == BattleSessionPhase.Ended;

    public IReadOnlyList<BattleEvent> AllEvents => _session.Events;

    public IReadOnlyList<BattleLogicEvent> LogicEvents => _session.LogicEvents;

    public BattleChecksumVerificationReport ChecksumVerification => _currentView.ChecksumVerification;

    /// <summary>
    /// Advances exactly one scheduled action slot (committing the round plan if at planning start,
    /// applying any recorded Wait/Resume external decision if paused, and settling round-end if the
    /// slot finishes the round). Returns <see cref="CurrentView"/> unchanged if already ended.
    /// </summary>
    public BattleReplayStepView StepAction()
    {
        TryStepAction(out BattleReplayStepView view);
        return view;
    }

    /// <summary>
    /// Attempts to advance one scheduled action slot. Returns <see langword="false"/> if the battle
    /// has already ended.
    /// </summary>
    public bool TryStepAction(out BattleReplayStepView view)
    {
        if (IsEnded)
        {
            view = _currentView;
            return false;
        }

        int prevLogicCount = _session.LogicEvents.Count;
        int prevAllEventCount = _session.Events.Count;
        int executedRoundNumber = _session.CurrentRound;

        if (_session.Phase == BattleSessionPhase.Planning)
        {
            PlanAndCommitCurrentRound();
        }

        BattleActionStepResult stepResult = _session.StepNextAction();

        // If this action paused for an external target decision (Wait/Resume), apply the recorded
        // external decision immediately so the paused slot completes deterministically in this step.
        while (_session.Phase == BattleSessionPhase.WaitingForExternalDecision)
        {
            BattlePendingExternalDecision pending = _session.PendingExternalDecision
                ?? throw new InvalidOperationException("Session entered WaitingForExternalDecision without a pending decision.");

            var key = (pending.RoundNumber, pending.SlotId, pending.ActorUnitId);
            if (!_externalDecisionsByKey.TryGetValue(key, out BattleReplayExternalDecisionEntry? recorded))
            {
                throw new InvalidOperationException(
                    $"Replay log is missing external target decision for round {pending.RoundNumber}, slot {pending.SlotId}, actor '{pending.ActorUnitId}'.");
            }

            stepResult = _session.SubmitExternalTargetDecision(recorded.Decision);
        }

        _currentActionIndex++;
        _currentView = BuildStepView(
            actionIndex: _currentActionIndex,
            executedRoundNumber: executedRoundNumber,
            executedSlotId: stepResult.ExecutedSlotId,
            actorUnitId: stepResult.ActorUnitId,
            roundEnded: stepResult.RoundEnded,
            prevLogicCount: prevLogicCount,
            prevAllEventCount: prevAllEventCount);

        CaptureAnchorIfPlanning(_session.CurrentRound);

        view = _currentView;
        return true;
    }

    /// <summary>
    /// Advances until the current logical round finishes (landing at the start of the next round,
    /// or at battle end if the battle terminates within the current round).
    /// </summary>
    public BattleReplayStepView StepRound()
    {
        if (IsEnded)
        {
            return _currentView;
        }

        int startRound = _session.CurrentRound;
        while (!IsEnded && _session.CurrentRound == startRound)
        {
            StepAction();
        }

        return _currentView;
    }

    /// <summary>
    /// Seeks (forward or backward) to the start of <paramref name="roundNumber"/> (1-indexed).
    /// If the battle terminates before reaching <paramref name="roundNumber"/>, stops cleanly at
    /// the terminal battle state.
    /// </summary>
    public BattleReplayStepView SeekToRound(int roundNumber)
    {
        if (roundNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(roundNumber), roundNumber, "Round number must be >= 1.");
        }

        if (_roundAnchors.TryGetValue(roundNumber, out RoundAnchorRecord? exactAnchor))
        {
            RestoreAnchor(exactAnchor);
            return _currentView;
        }

        if (roundNumber == 1)
        {
            ResetToOpening();
            return _currentView;
        }

        // Find the closest cached round anchor strictly before target roundNumber.
        RoundAnchorRecord? bestAnchor = FindHighestAnchorForRound(roundNumber);
        bool mustRestore = _session.CurrentRound > roundNumber
            || (_session.CurrentRound == roundNumber && _session.Phase != BattleSessionPhase.Planning)
            || (bestAnchor is not null && bestAnchor.ActionIndex > _currentActionIndex);

        if (mustRestore)
        {
            if (bestAnchor is not null)
            {
                RestoreAnchor(bestAnchor);
            }
            else
            {
                ResetToOpening();
            }
        }

        while (!IsEnded && _session.CurrentRound < roundNumber)
        {
            StepAction();
        }

        return _currentView;
    }

    /// <summary>
    /// Seeks (forward or backward) to the exact <paramref name="actionIndex"/> (0 = initial opening
    /// state before Round 1 actions). If the battle terminates before <paramref name="actionIndex"/>,
    /// stops cleanly at the terminal battle state.
    /// </summary>
    public BattleReplayStepView SeekToAction(int actionIndex)
    {
        if (actionIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actionIndex), actionIndex, "Action index must be non-negative.");
        }

        if (actionIndex == _currentActionIndex)
        {
            return _currentView;
        }

        if (actionIndex == 0)
        {
            if (_roundAnchors.TryGetValue(1, out RoundAnchorRecord? round1Anchor) && round1Anchor.ActionIndex == 0)
            {
                RestoreAnchor(round1Anchor);
            }
            else
            {
                ResetToOpening();
            }

            return _currentView;
        }

        RoundAnchorRecord? bestAnchor = FindHighestAnchorAtOrBeforeAction(actionIndex);
        if (actionIndex < _currentActionIndex)
        {
            // Rewind via closest cached round anchor <= actionIndex, then deterministically fast-forward.
            if (bestAnchor is not null)
            {
                RestoreAnchor(bestAnchor);
            }
            else
            {
                ResetToOpening();
            }
        }
        else if (bestAnchor is not null && bestAnchor.ActionIndex > _currentActionIndex)
        {
            // Forward jump straight to a cached closer round anchor!
            RestoreAnchor(bestAnchor);
        }

        while (!IsEnded && _currentActionIndex < actionIndex)
        {
            StepAction();
        }

        return _currentView;
    }

    /// <summary>Advances the replay player until the battle reaches <see cref="BattleSessionPhase.Ended"/>.</summary>
    public BattleReplayStepView RunToEnd()
    {
        while (!IsEnded)
        {
            StepAction();
        }

        return _currentView;
    }

    private void PlanAndCommitCurrentRound()
    {
        int round = _session.CurrentRound;
        if (_log.TryGetRoundPlan(round, out BattleReplayRoundPlan? plan) && plan is not null)
        {
            for (int i = 0; i < plan.PartyCommands.Count; i++)
            {
                BattleCommand cmd = plan.PartyCommands[i];
                if (!_session.TryPlanPartyCommand(cmd, out BattlePlanError err))
                {
                    throw new InvalidOperationException(
                        $"Replay round {round} external command for '{cmd.ActorUnitId}' failed planning with error '{err}'.");
                }
            }
        }

        if (!_session.AreAllAlivePartyMembersPlanned)
        {
            if (_sessionOptions.PartyDecisionProvider is null)
            {
                throw new InvalidOperationException(
                    $"Replay round {round} has unplanned alive party members and no PartyDecisionProvider was configured.");
            }

            BattlePlanError autoErr = _session.PlanPartyFromProvider(_sessionOptions.PartyDecisionProvider);
            if (autoErr != BattlePlanError.None)
            {
                throw new InvalidOperationException(
                    $"Replay round {round} auto party planning failed with error '{autoErr}'.");
            }
        }

        BattlePlanError commitErr = _session.CommitRoundPlanning();
        if (commitErr != BattlePlanError.None)
        {
            throw new InvalidOperationException(
                $"Replay round {round} commit failed with error '{commitErr}'.");
        }
    }

    private void CaptureAnchorIfPlanning(int roundNumber)
    {
        if (_session.Phase == BattleSessionPhase.Planning && !_roundAnchors.ContainsKey(roundNumber))
        {
            BattleSessionRoundAnchor anchor = _session.CaptureRoundAnchor();
            _roundAnchors[roundNumber] = new RoundAnchorRecord(roundNumber, _currentActionIndex, anchor, _currentView);
        }
    }

    private void RestoreAnchor(RoundAnchorRecord record)
    {
        _session = BattleSession.RestoreFromRoundAnchor(record.Anchor, _sessionOptions);
        _currentActionIndex = record.ActionIndex;
        _currentView = record.View;
    }

    private void ResetToOpening()
    {
        _session = new BattleSession(_log.Setup, _sessionOptions);
        _currentActionIndex = 0;
        _currentView = BuildStepView(
            actionIndex: 0,
            executedRoundNumber: 0,
            executedSlotId: null,
            actorUnitId: null,
            roundEnded: false,
            prevLogicCount: 0,
            prevAllEventCount: 0);
        CaptureAnchorIfPlanning(roundNumber: 1);
    }

    private RoundAnchorRecord? FindHighestAnchorForRound(int targetRound)
    {
        RoundAnchorRecord? best = null;
        foreach (RoundAnchorRecord record in _roundAnchors.Values)
        {
            if (record.RoundNumber <= targetRound
                && (best is null || record.RoundNumber > best.RoundNumber))
            {
                best = record;
            }
        }

        return best;
    }

    private RoundAnchorRecord? FindHighestAnchorAtOrBeforeAction(int targetActionIndex)
    {
        RoundAnchorRecord? best = null;
        foreach (RoundAnchorRecord record in _roundAnchors.Values)
        {
            if (record.ActionIndex <= targetActionIndex
                && (best is null || record.ActionIndex > best.ActionIndex))
            {
                best = record;
            }
        }

        return best;
    }

    private BattleReplayStepView BuildStepView(
        int actionIndex,
        int executedRoundNumber,
        int? executedSlotId,
        string? actorUnitId,
        bool roundEnded,
        int prevLogicCount,
        int prevAllEventCount)
    {
        IReadOnlyList<BattleLogicEvent> allLogic = _session.LogicEvents;
        IReadOnlyList<BattleEvent> allEvents = _session.Events;

        int stepLogicLen = allLogic.Count - prevLogicCount;
        var stepLogic = stepLogicLen == 0
            ? ReadOnlyCollection<BattleLogicEvent>.Empty
            : CopySlice(allLogic, prevLogicCount, stepLogicLen);

        var stepPresentationList = new List<BattlePresentationEvent>();
        for (int i = prevAllEventCount; i < allEvents.Count; i++)
        {
            if (allEvents[i] is BattlePresentationEvent pres)
            {
                stepPresentationList.Add(pres);
            }
        }

        var stepDamageList = new List<BattleReplayDamageEntry>();
        var stepDirectorList = new List<DirectorRuleTriggeredEvent>();
        for (int i = 0; i < stepLogic.Count; i++)
        {
            switch (stepLogic[i])
            {
                case DamageResolvedEvent dmg:
                    stepDamageList.Add(new BattleReplayDamageEntry(
                        dmg.SequenceNumber,
                        dmg.RoundNumber,
                        dmg.WaveIndex,
                        dmg.SlotId,
                        dmg.ActorUnitId,
                        dmg.TargetUnitId,
                        dmg.SourceId,
                        dmg.Breakdown,
                        dmg.TargetHpBefore,
                        dmg.TargetHpAfter));
                    break;

                case DirectorRuleTriggeredEvent dir:
                    stepDirectorList.Add(dir);
                    break;
            }
        }

        var cumulativeDirectorList = new List<DirectorRuleTriggeredEvent>();
        for (int i = 0; i < allLogic.Count; i++)
        {
            if (allLogic[i] is DirectorRuleTriggeredEvent dir)
            {
                cumulativeDirectorList.Add(dir);
            }
        }

        var cumulativePresentationList = new List<BattlePresentationEvent>();
        for (int i = 0; i < allEvents.Count; i++)
        {
            if (allEvents[i] is BattlePresentationEvent pres)
            {
                cumulativePresentationList.Add(pres);
            }
        }

        IReadOnlyList<BattleUnitSnapshot> unitSnapshots = _session.GetAllUnits();
        var unitViews = new BattleReplayUnitView[unitSnapshots.Count];
        for (int i = 0; i < unitSnapshots.Count; i++)
        {
            unitViews[i] = BattleReplayUnitView.FromSnapshot(unitSnapshots[i]);
        }

        string[] ruleTags = _session.BattlefieldRuleTags.Count == 0
            ? []
            : _session.BattlefieldRuleTags.ToArray();
        Array.Sort(ruleTags, StringComparer.Ordinal);

        BattleChecksumVerificationReport verification = BattleChecksumVerificationReport.Evaluate(
            _log.LogicChecksums,
            _session.LogicChecksums,
            IsEnded);

        return new BattleReplayStepView(
            actionIndex: actionIndex,
            executedRoundNumber: executedRoundNumber,
            currentRound: _session.CurrentRound,
            currentWaveIndex: _session.CurrentWaveIndex,
            phase: _session.Phase,
            outcome: _session.Outcome,
            executedSlotId: executedSlotId,
            actorUnitId: actorUnitId,
            roundEnded: roundEnded,
            randomState: _session.RandomState,
            battlefieldRuleTags: ruleTags.Length == 0 ? ReadOnlyCollection<string>.Empty : Array.AsReadOnly(ruleTags),
            consumedDirectorOnceRuleIds: _session.ConsumedDirectorOnceRuleIds,
            units: Array.AsReadOnly(unitViews),
            itemStocks: _session.GetItemStockStates(),
            stepLogicEvents: stepLogic,
            stepPresentationEvents: FreezeList(stepPresentationList),
            stepDamageBreakdowns: FreezeList(stepDamageList),
            stepDirectorTriggers: FreezeList(stepDirectorList),
            cumulativeDirectorTriggers: FreezeList(cumulativeDirectorList),
            cumulativePresentationTimeline: FreezeList(cumulativePresentationList),
            outcomeSnapshot: _session.OutcomeSnapshot,
            checksumVerification: verification);
    }

    private static BattleSessionOptions BuildSessionOptions(BattleReplayLog log, BattleReplayPlayerOptions options)
    {
        BattleReplayRuleConfig cfg = log.RuleConfig;
        DeterministicBattleAiOptions? effectiveAiOptions = options.AiOptions ?? cfg.AiOptions;
        IBattleDecisionProvider? partyProvider = options.PartyDecisionProvider
            ?? TryResolvePartyProviderFromPolicyId(cfg.PartyAutoPolicyId, options, effectiveAiOptions);

        return new BattleSessionOptions
        {
            DeadTargetPolicy = cfg.DeadTargetPolicy,
            EventMode = options.EventMode,
            MaxSlotsPerRound = cfg.MaxSlotsPerRound,
            MaxExtraActionsPerActorPerRound = cfg.MaxExtraActionsPerActorPerRound,
            MaxRounds = cfg.MaxRounds,
            MaxDirectorReentrancyDepth = cfg.MaxDirectorReentrancyDepth,
            GasCatalog = options.GasCatalog,
            EnemyAbilitySystemDefinition = options.EnemyAbilitySystemDefinition,
            ScriptCatalog = options.ScriptCatalog,
            EncounterCatalog = options.EncounterCatalog,
            AiPolicies = options.AiPolicies,
            Enemies = options.Enemies,
            LootPools = options.LootPools,
            EnemyDecisionProvider = options.EnemyDecisionProvider,
            PartyDecisionProvider = partyProvider,
            AiOptions = effectiveAiOptions,
            FormulaOptions = options.FormulaOptionsOverride ?? cfg.FormulaOptions ?? BattleFormulaOptions.Default,
            RecordLogicChecksums = true,
        };
    }

    private static IBattleDecisionProvider? TryResolvePartyProviderFromPolicyId(
        string? partyAutoPolicyId,
        BattleReplayPlayerOptions options,
        DeterministicBattleAiOptions? aiOptions)
    {
        if (string.IsNullOrWhiteSpace(partyAutoPolicyId))
        {
            return null;
        }

        if (options.AiPolicies is not null
            && options.AiPolicies.TryGetValue(partyAutoPolicyId, out AiPolicySpec? explicitPolicy))
        {
            return DeterministicBattleAiProvider.ForFixedPolicy(explicitPolicy, aiOptions);
        }

        if (options.EncounterCatalog is not null
            && options.EncounterCatalog.AiPolicies.TryGetValue(partyAutoPolicyId, out AiPolicySpec? catalogPolicy))
        {
            return DeterministicBattleAiProvider.ForFixedPolicy(catalogPolicy, aiOptions);
        }

        if (string.Equals(
            partyAutoPolicyId,
            DeterministicBattleAiOptions.DefaultPartyAutoPolicy.PolicyId,
            StringComparison.Ordinal))
        {
            return DeterministicBattleAiProvider.ForFixedPolicy(
                DeterministicBattleAiOptions.DefaultPartyAutoPolicy,
                aiOptions);
        }

        return null;
    }

    private static Dictionary<(int RoundNumber, int SlotId, string ActorUnitId), BattleReplayExternalDecisionEntry> BuildExternalDecisionLookup(
        IReadOnlyList<BattleReplayExternalDecisionEntry> entries)
    {
        var map = new Dictionary<(int RoundNumber, int SlotId, string ActorUnitId), BattleReplayExternalDecisionEntry>(
            entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            BattleReplayExternalDecisionEntry entry = entries[i];
            map[(entry.RoundNumber, entry.SlotId, entry.ActorUnitId)] = entry;
        }

        return map;
    }

    private static IReadOnlyList<T> CopySlice<T>(IReadOnlyList<T> source, int start, int count)
    {
        var arr = new T[count];
        for (int i = 0; i < count; i++)
        {
            arr[i] = source[start + i];
        }

        return Array.AsReadOnly(arr);
    }

    private static IReadOnlyList<T> FreezeList<T>(List<T> list)
        => list.Count == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(list.ToArray());

    private sealed record RoundAnchorRecord(
        int RoundNumber,
        int ActionIndex,
        BattleSessionRoundAnchor Anchor,
        BattleReplayStepView View);
}
