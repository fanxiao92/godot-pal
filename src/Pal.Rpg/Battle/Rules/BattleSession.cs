using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Gameplay.TableData.Generated.gas;
using Pal.Rpg.Battle.AI;
using Pal.Rpg.Battle.Director;
using Pal.Rpg.Battle.Replay;
using Pal.Rpg.Battle.Setup;
using Pal.Rpg.Battle.TurnScheduling;

namespace Pal.Rpg.Battle.Rules;

/// <summary>
/// Pure .NET, unidirectional, deterministic Release 2.0 battle simulation kernel.
/// Owns all instance-scoped combat state (units, PRNG, item soft reservation ledger,
/// turn scheduler, and dual-track read-only event stream) with zero engine dependencies,
/// zero static mutable state, and zero multicast C# events.
/// </summary>
public sealed class BattleSession
{
    public const string DefendEffectId = "battle.effect.defending";
    public const string BattleRuleSourceCategory = "BattleRule";
    public const string BattleItemSourceCategory = "BattleItem";
    public const string BattleActionSourceCategory = "BattleAction";

    private static readonly EffectDefinition BuiltInDefendEffect = new(
        DefendEffectId,
        EffectDurationType.Duration,
        durationSteps: 1,
        effectTags: [GameplayTag.Parse(BattleTagIds.StateBuffDefending)],
        grantedTags: [GameplayTag.Parse(BattleTagIds.StateBuffDefending)],
        maxStacks: 1,
        refreshDuration: true);

    private static readonly GasStateExportOptions DefaultPartyExportOptions =
        new(excludedSourceCategories: [BattleRuleSourceCategory]);

    private readonly RpgBattleSetup _setup;
    private readonly BattleSessionOptions _options;
    private readonly BattleSessionInternalHooks? _hooks;
    private readonly BattleRandom _random;
    private readonly BattleItemLedger _itemLedger;
    private readonly TurnActionScheduler<BattleScheduledAction> _scheduler;
    private readonly EncounterDirectorRuntime _director;
    private readonly IReadOnlyDictionary<string, AiPolicySpec> _aiPoliciesById;
    private readonly IReadOnlyDictionary<string, BattleEnemySpec> _enemiesById;
    private readonly IReadOnlyDictionary<string, LootPoolSpec> _lootPoolsById;
    private readonly IBattleDecisionProvider _enemyDecisionProvider;

    private readonly List<BattleUnit> _partyUnits = [];
    private readonly List<BattleUnit> _enemyUnits = [];
    private readonly Dictionary<string, BattleUnit> _unitsById = new(StringComparer.Ordinal);
    private readonly HashSet<string> _battlefieldRuleTags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BattleCommand> _plannedPartyCommands = new(StringComparer.Ordinal);
    private readonly HashSet<string> _externalPlannedPartyUnitIds = new(StringComparer.Ordinal);
    private readonly List<BattleReplayRoundPlan> _recordedExternalRoundPlans = [];
    private readonly List<BattleReplayExternalDecisionEntry> _recordedExternalTargetDecisions = [];
    private readonly List<BattleRoundChecksum> _recordedLogicChecksums = [];
    private int _lastChecksumLogicEventCount;
    private readonly Dictionary<string, int> _extraActionsThisRoundByActor = new(StringComparer.Ordinal);

    private readonly List<BattleEvent> _allEvents = [];
    private readonly List<BattleLogicEvent> _logicEvents = [];
    private int _nextLogicSequence = 1;
    private int _nextPresentationSequence = 1;
    private int _reinforcementSequence;

    private PausedActionState? _pausedAction;
    private BattleOutcome? _forcedOutcome;
    private string? _forcedOutcomeReason;
    private bool _pendingWaveTransition;

    // Bonus rewards tracked for #893 EncounterDirector & outcome settlement
    private readonly Dictionary<string, int> _bonusItemsById = new(StringComparer.Ordinal);
    private LootPoolSpec? _activeBonusLootPool;
    private readonly List<BattleEnemySpec> _defeatedEnemySpecs = [];

    public BattleSession(RpgBattleSetup setup, BattleSessionOptions? options = null)
        : this(setup, options, hooks: null)
    {
    }

    internal BattleSession(
        RpgBattleSetup setup,
        BattleSessionOptions? options,
        BattleSessionInternalHooks? hooks)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _options = options ?? BattleSessionOptions.Default;
        ValidateOptions(_options);
        ValidateSetup(setup, _options);

        _setup = setup;
        _hooks = hooks;
        _random = new BattleRandom(setup.BattleSeed);
        _itemLedger = new BattleItemLedger(setup.ItemStock);
        _scheduler = new TurnActionScheduler<BattleScheduledAction>(_options.MaxSlotsPerRound);
        _director = new EncounterDirectorRuntime(setup.Encounter!, _options.MaxDirectorReentrancyDepth);
        _aiPoliciesById = BuildAiPolicyRegistry(setup, _options);
        _enemiesById = BuildEnemyRegistry(setup, _options);
        _lootPoolsById = BuildLootPoolRegistry(setup, _options);
        _enemyDecisionProvider = _options.EnemyDecisionProvider
            ?? new DeterministicBattleAiProvider(ResolveAiPolicyOrNull, _options.AiOptions);
        _activeBonusLootPool = setup.Encounter!.BonusLootPool;

        InitializeBattlefieldRuleTags();
        InitializePartyUnits();

        CurrentRound = 1;
        CurrentWaveIndex = 0;

        EmitLogicEvent(seq => new BattleStartedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            setup.BattleSeed,
            setup.Encounter.EncounterId));

        if (!string.IsNullOrWhiteSpace(setup.Encounter.BgmCueId))
        {
            EmitPresentationEvent((seq, afterLogic) => new ChangeBgmPresentationEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                afterLogic,
                setup.Encounter.BgmCueId));
        }

        SpawnWave(0);
        DispatchDirectorHook(new BattleDirectorHookContext(this, EncounterHook.OnBattleStart));

        if (TryFinalizeForcedOrTerminalBattleStart())
        {
            return;
        }

        EmitLogicEvent(seq => new RoundStartedEvent(seq, CurrentRound, CurrentWaveIndex));
        DispatchDirectorHook(new BattleDirectorHookContext(this, EncounterHook.OnRoundStart));

        if (TryFinalizeForcedOrTerminalBattleStart())
        {
            return;
        }

        Phase = BattleSessionPhase.Planning;
    }

    public RpgBattleSetup Setup => _setup;

    public BattleSessionOptions Options => _options;

    public BattleSessionPhase Phase { get; private set; }

    public BattleOutcome Outcome { get; private set; } = BattleOutcome.None;

    public BattleOutcomeSnapshot? OutcomeSnapshot { get; private set; }

    public BattleOutcomeSnapshot GetOutcomeSnapshot()
        => OutcomeSnapshot ?? throw new InvalidOperationException(
            $"Battle outcome snapshot is not available while session phase is '{Phase}'.");

    public int CurrentRound { get; private set; }

    public int CurrentWaveIndex { get; private set; }

    public ulong RandomState => _random.State;

    public TurnSchedulerState SchedulerState => _scheduler.State;

    public BattlePendingExternalDecision? PendingExternalDecision => _pausedAction?.PendingDecision;

    public IReadOnlyList<BattleEvent> Events => _allEvents;

    public IReadOnlyList<BattleLogicEvent> LogicEvents => _logicEvents;

    public IReadOnlyCollection<string> BattlefieldRuleTags => _battlefieldRuleTags;

    public IReadOnlyDictionary<string, AiPolicySpec> RegisteredAiPolicies => _aiPoliciesById;

    public EncounterDirectorRuntime Director => _director;

    public IReadOnlyList<string> ConsumedDirectorOnceRuleIds => _director.GetConsumedOnceRuleIds();

    public IReadOnlyList<BattleRoundChecksum> LogicChecksums => _recordedLogicChecksums;

    /// <summary>
    /// Exports the minimal authoritative <see cref="BattleReplayLog"/> for this session.
    /// Captures ONLY the frozen <see cref="RpgBattleSetup"/>, rule configuration, external player
    /// commands (never AI-generated commands), external Wait/Resume decisions, and optional
    /// canonical SHA-256 logic checksums.
    /// </summary>
    public BattleReplayLog CreateReplayLog(
        string? partyAutoPolicyId = null,
        string? ruleProfileId = null,
        bool includeChecksums = true)
    {
        BattleReplayRuleConfig ruleConfig = BattleReplayRuleConfig.FromSessionOptions(
            _options,
            partyAutoPolicyId,
            ruleProfileId);

        return new BattleReplayLog(
            _setup,
            ruleConfig,
            _recordedExternalRoundPlans,
            _recordedExternalTargetDecisions,
            includeChecksums ? _recordedLogicChecksums : null);
    }

    public bool TryResolveAiPolicy(string policyId, out AiPolicySpec? policy)
    {
        if (!string.IsNullOrWhiteSpace(policyId) && _aiPoliciesById.TryGetValue(policyId, out policy))
        {
            return true;
        }

        policy = null;
        return false;
    }

    /// <summary>
    /// Overrides the active AI policy for a live session unit without mutating the frozen <see cref="RpgBattleSetup"/>.
    /// Returns <see langword="false"/> if the unit does not exist or the policy ID is not registered in this session.
    /// </summary>
    public bool TrySwitchUnitAiPolicy(string unitId, string policyId)
    {
        if (string.IsNullOrWhiteSpace(unitId) || string.IsNullOrWhiteSpace(policyId))
        {
            return false;
        }

        if (!_unitsById.TryGetValue(unitId, out BattleUnit? unit) || !_aiPoliciesById.ContainsKey(policyId))
        {
            return false;
        }

        unit.ActiveAiPolicyId = policyId;
        return true;
    }

    /// <summary>
    /// Overrides the active AI policy for a live session unit without mutating the frozen <see cref="RpgBattleSetup"/>.
    /// </summary>
    public void SwitchUnitAiPolicy(string unitId, string policyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitId);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyId);

        if (!_unitsById.TryGetValue(unitId, out BattleUnit? unit))
        {
            throw new KeyNotFoundException($"Battle unit '{unitId}' does not exist in this session.");
        }

        if (!_aiPoliciesById.ContainsKey(policyId))
        {
            throw new KeyNotFoundException($"AI policy '{policyId}' is not registered in this battle session.");
        }

        unit.ActiveAiPolicyId = policyId;
    }

    internal BattleRandom Random => _random;

    internal LootPoolSpec? ActiveBonusLootPool => _activeBonusLootPool;

    internal IReadOnlyDictionary<string, int> BonusItemsGranted => _bonusItemsById;

    internal IReadOnlyList<BattleEnemySpec> DefeatedEnemySpecs => _defeatedEnemySpecs;

    public bool HasBattlefieldRuleTag(string tag)
        => !string.IsNullOrWhiteSpace(tag) && _battlefieldRuleTags.Contains(tag);

    public int GetRemainingItemCount(string itemId) => _itemLedger.GetRemainingCount(itemId);

    public int GetReservedItemCount(string itemId) => _itemLedger.GetReservedCount(itemId);

    public int GetAvailableItemCount(string itemId) => _itemLedger.GetAvailableCount(itemId);

    public IReadOnlyList<BattleItemStockState> GetItemStockStates() => _itemLedger.ExportStates();

    public BattleUnitSnapshot GetUnit(string unitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitId);
        if (!_unitsById.TryGetValue(unitId, out BattleUnit? unit))
        {
            throw new KeyNotFoundException($"Battle unit '{unitId}' does not exist in this session.");
        }

        return unit.ToSnapshot();
    }

    public bool TryGetUnit(string unitId, out BattleUnitSnapshot? unit)
    {
        if (!string.IsNullOrWhiteSpace(unitId) && _unitsById.TryGetValue(unitId, out BattleUnit? runtimeUnit))
        {
            unit = runtimeUnit.ToSnapshot();
            return true;
        }

        unit = null;
        return false;
    }

    public IReadOnlyList<BattleUnitSnapshot> GetPartyUnits()
    {
        var snapshots = new BattleUnitSnapshot[_partyUnits.Count];
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            snapshots[i] = _partyUnits[i].ToSnapshot();
        }

        return Array.AsReadOnly(snapshots);
    }

    public IReadOnlyList<BattleUnitSnapshot> GetEnemyUnits()
    {
        var snapshots = new BattleUnitSnapshot[_enemyUnits.Count];
        for (int i = 0; i < _enemyUnits.Count; i++)
        {
            snapshots[i] = _enemyUnits[i].ToSnapshot();
        }

        return Array.AsReadOnly(snapshots);
    }

    public IReadOnlyList<BattleUnitSnapshot> GetAllUnits()
    {
        var snapshots = new BattleUnitSnapshot[_partyUnits.Count + _enemyUnits.Count];
        int idx = 0;
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            snapshots[idx++] = _partyUnits[i].ToSnapshot();
        }

        for (int i = 0; i < _enemyUnits.Count; i++)
        {
            snapshots[idx++] = _enemyUnits[i].ToSnapshot();
        }

        return Array.AsReadOnly(snapshots);
    }

    /// <summary>
    /// Builds an immutable read-only battlefield snapshot view for decision providers and diagnostics.
    /// Evaluates every unit's granted abilities through live GAS <see cref="AbilityContainer.CanActivateAbility"/>.
    /// </summary>
    public BattleSnapshotView CreateSnapshotView()
    {
        string[] ruleTags = _battlefieldRuleTags.Count == 0
            ? []
            : _battlefieldRuleTags.ToArray();

        var partyViews = new BattleUnitView[_partyUnits.Count];
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            partyViews[i] = BuildUnitView(_partyUnits[i]);
        }

        var enemyViews = new BattleUnitView[_enemyUnits.Count];
        for (int i = 0; i < _enemyUnits.Count; i++)
        {
            enemyViews[i] = BuildUnitView(_enemyUnits[i]);
        }

        BattleEncounterSpec encounter = _setup.Encounter!;
        return new BattleSnapshotView(
            encounter.EncounterId,
            CurrentRound,
            CurrentWaveIndex,
            encounter.Waves.Count,
            encounter.CanEscape,
            ruleTags,
            partyViews,
            enemyViews,
            _itemLedger.ExportStates());
    }

    public IReadOnlyList<string> GetUnplannedAlivePartyUnitIds()
    {
        var result = new List<string>();
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            BattleUnit unit = _partyUnits[i];
            if (unit.IsAlive && !_plannedPartyCommands.ContainsKey(unit.UnitId))
            {
                result.Add(unit.UnitId);
            }
        }

        result.Sort(StringComparer.Ordinal);
        return Array.AsReadOnly(result.ToArray());
    }

    public bool AreAllAlivePartyMembersPlanned
    {
        get
        {
            for (int i = 0; i < _partyUnits.Count; i++)
            {
                BattleUnit unit = _partyUnits[i];
                if (unit.IsAlive && !_plannedPartyCommands.ContainsKey(unit.UnitId))
                {
                    return false;
                }
            }

            return true;
        }
    }

    public bool TryGetPlannedCommand(string actorUnitId, out BattleCommand? command)
    {
        if (!string.IsNullOrWhiteSpace(actorUnitId) && _plannedPartyCommands.TryGetValue(actorUnitId, out command))
        {
            return true;
        }

        command = null;
        return false;
    }

    public GasRuntimeStateSnapshot ExportPartyMemberGasState(string unitId, GasStateExportOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitId);
        if (!_unitsById.TryGetValue(unitId, out BattleUnit? unit) || unit.Team != BattleTeam.Party)
        {
            throw new KeyNotFoundException($"Party member '{unitId}' does not exist in this session.");
        }

        GasStateExportOptions effectiveOptions = options is null
            ? DefaultPartyExportOptions
            : new GasStateExportOptions(
                options.ExcludedSourceCategories.Concat([BattleRuleSourceCategory]));

        return unit.AbilitySystem.ExportState(effectiveOptions);
    }

    // ----- Round Planning & Soft Item Reservation -----

    public bool TryPlanPartyCommand(BattleCommand? command, out BattlePlanError error)
        => TryPlanPartyCommandCore(command, isExternal: true, out error);

    private bool TryPlanPartyCommandCore(BattleCommand? command, bool isExternal, out BattlePlanError error)
    {
        if (Phase != BattleSessionPhase.Planning)
        {
            error = BattlePlanError.InvalidPhase;
            return false;
        }

        if (command is null)
        {
            error = BattlePlanError.NullCommand;
            return false;
        }

        if (!Enum.IsDefined(command.Kind))
        {
            error = BattlePlanError.InvalidCommandKind;
            return false;
        }

        if (!_unitsById.TryGetValue(command.ActorUnitId, out BattleUnit? actor))
        {
            error = BattlePlanError.UnknownUnit;
            return false;
        }

        if (actor.Team != BattleTeam.Party)
        {
            error = BattlePlanError.UnitNotPartyMember;
            return false;
        }

        if (!actor.IsAlive)
        {
            error = BattlePlanError.UnitNotAlive;
            return false;
        }

        _plannedPartyCommands.TryGetValue(actor.UnitId, out BattleCommand? previousPlan);
        string? previousItemId = previousPlan?.Kind == BattleCommandKind.Item ? previousPlan.ItemId : null;

        if (command.Kind == BattleCommandKind.Ability && string.IsNullOrWhiteSpace(command.AbilityId))
        {
            error = BattlePlanError.MissingAbilityId;
            return false;
        }

        if (command.Kind == BattleCommandKind.Item)
        {
            if (string.IsNullOrWhiteSpace(command.ItemId))
            {
                error = BattlePlanError.MissingItemId;
                return false;
            }

            if (HasBattlefieldRuleTag(BattleTagIds.BattleRuleNoItem))
            {
                error = BattlePlanError.ItemsDisabledByBattlefieldRule;
                return false;
            }

            BattlePlanError stockErr = _itemLedger.ValidateReservation(command.ItemId, previousItemId);
            if (stockErr != BattlePlanError.None)
            {
                error = stockErr;
                return false;
            }
        }

        // Atomic plan update: release old reservation (if any), then reserve new (if item).
        if (!string.IsNullOrWhiteSpace(previousItemId))
        {
            _itemLedger.ReleaseReservation(previousItemId);
        }

        if (command.Kind == BattleCommandKind.Item && !string.IsNullOrWhiteSpace(command.ItemId))
        {
            _itemLedger.Reserve(command.ItemId);
        }

        _plannedPartyCommands[actor.UnitId] = command;
        if (isExternal)
        {
            _externalPlannedPartyUnitIds.Add(actor.UnitId);
        }
        else
        {
            _externalPlannedPartyUnitIds.Remove(actor.UnitId);
        }

        error = BattlePlanError.None;
        return true;
    }

    public bool CancelPlannedCommand(string actorUnitId)
    {
        if (Phase != BattleSessionPhase.Planning || string.IsNullOrWhiteSpace(actorUnitId))
        {
            return false;
        }

        if (!_plannedPartyCommands.Remove(actorUnitId, out BattleCommand? previous))
        {
            return false;
        }

        _externalPlannedPartyUnitIds.Remove(actorUnitId);

        if (previous.Kind == BattleCommandKind.Item && !string.IsNullOrWhiteSpace(previous.ItemId))
        {
            _itemLedger.ReleaseReservation(previous.ItemId);
        }

        return true;
    }

    public BattlePlanError CommitRoundPlanning()
    {
        if (Phase != BattleSessionPhase.Planning)
        {
            return BattlePlanError.InvalidPhase;
        }

        if (!AreAllAlivePartyMembersPlanned)
        {
            return BattlePlanError.IncompletePartyPlan;
        }

        var aliveUnits = new List<BattleUnit>();
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            if (_partyUnits[i].IsAlive)
            {
                aliveUnits.Add(_partyUnits[i]);
            }
        }

        for (int i = 0; i < _enemyUnits.Count; i++)
        {
            if (_enemyUnits[i].IsAlive)
            {
                aliveUnits.Add(_enemyUnits[i]);
            }
        }

        // Deterministic turn order: effective SPD descending, stable UnitId ordinal ascending tie-break.
        aliveUnits.Sort(static (left, right) =>
        {
            int spdCmp = right.Spd.CompareTo(left.Spd);
            return spdCmp != 0
                ? spdCmp
                : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
        });

        var initialRequests = new TurnActionRequest<BattleScheduledAction>[aliveUnits.Count];
        for (int i = 0; i < aliveUnits.Count; i++)
        {
            BattleUnit unit = aliveUnits[i];
            if (unit.Team == BattleTeam.Party)
            {
                BattleCommand planned = _plannedPartyCommands[unit.UnitId];
                var payload = new BattleScheduledAction(
                    planned,
                    HasSoftReservation: planned.Kind == BattleCommandKind.Item,
                    IsExtraAction: false,
                    CanTriggerCombo: true,
                    SourceReason: null);
                initialRequests[i] = new TurnActionRequest<BattleScheduledAction>(unit.UnitId, payload);
            }
            else
            {
                // Enemy AI commands are decided just-in-time right before slot execution.
                var payload = new BattleScheduledAction(
                    Command: null,
                    HasSoftReservation: false,
                    IsExtraAction: false,
                    CanTriggerCombo: true,
                    SourceReason: null);
                initialRequests[i] = new TurnActionRequest<BattleScheduledAction>(unit.UnitId, payload);
            }
        }

        TurnScheduleError schedErr = _scheduler.BeginRound(CurrentRound, initialRequests);
        if (schedErr != TurnScheduleError.None)
        {
            return BattlePlanError.SchedulerError;
        }

        if (_externalPlannedPartyUnitIds.Count > 0)
        {
            var externalCommands = new List<BattleCommand>(_externalPlannedPartyUnitIds.Count);
            foreach (string unitId in _externalPlannedPartyUnitIds)
            {
                if (_plannedPartyCommands.TryGetValue(unitId, out BattleCommand? cmd))
                {
                    externalCommands.Add(cmd);
                }
            }

            if (externalCommands.Count > 0)
            {
                _recordedExternalRoundPlans.Add(new BattleReplayRoundPlan(CurrentRound, externalCommands));
            }
        }

        _plannedPartyCommands.Clear();
        _externalPlannedPartyUnitIds.Clear();
        _extraActionsThisRoundByActor.Clear();
        Phase = BattleSessionPhase.Executing;
        return BattlePlanError.None;
    }

    /// <summary>
    /// Plans commands for all currently unplanned alive party members using a pluggable
    /// <see cref="IBattleDecisionProvider"/> (defaults to <see cref="BattleSessionOptions.PartyDecisionProvider"/>).
    /// Rebuilds the read-only <see cref="BattleSnapshotView"/> before each member so soft item reservations
    /// made by earlier party members are immediately visible to subsequent members.
    /// </summary>
    public BattlePlanError PlanPartyFromProvider(IBattleDecisionProvider? provider = null)
    {
        if (Phase != BattleSessionPhase.Planning)
        {
            return BattlePlanError.InvalidPhase;
        }

        IBattleDecisionProvider? effectiveProvider = provider ?? _options.PartyDecisionProvider;
        if (effectiveProvider is null)
        {
            throw new InvalidOperationException(
                "No party decision provider was supplied and BattleSessionOptions.PartyDecisionProvider is null.");
        }

        var unplanned = new List<BattleUnit>();
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            BattleUnit unit = _partyUnits[i];
            if (unit.IsAlive && !_plannedPartyCommands.ContainsKey(unit.UnitId))
            {
                unplanned.Add(unit);
            }
        }

        unplanned.Sort(static (left, right) =>
        {
            int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
            return slotCmp != 0
                ? slotCmp
                : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
        });

        for (int i = 0; i < unplanned.Count; i++)
        {
            BattleUnit unit = unplanned[i];
            BattleSnapshotView snapshot = CreateSnapshotView();
            BattleCommand command = effectiveProvider.DecideCommand(snapshot, unit.UnitId, _random);
            if (!TryPlanPartyCommandCore(command, isExternal: false, out BattlePlanError planError))
            {
                return planError;
            }
        }

        return BattlePlanError.None;
    }

    /// <summary>
    /// Plans all alive party members via the supplied or configured party <see cref="IBattleDecisionProvider"/>,
    /// commits the round plan, and executes the round to completion (or until a pause/battle end).
    /// </summary>
    public BattleActionStepResult RunAutoRound(IBattleDecisionProvider? partyProvider = null)
    {
        if (Phase != BattleSessionPhase.Planning)
        {
            throw new InvalidOperationException(
                $"Cannot run auto round while session phase is '{Phase}'. Expected '{BattleSessionPhase.Planning}'.");
        }

        BattlePlanError planErr = PlanPartyFromProvider(partyProvider);
        if (planErr != BattlePlanError.None)
        {
            throw new InvalidOperationException($"Auto party planning failed with error '{planErr}'.");
        }

        BattlePlanError commitErr = CommitRoundPlanning();
        if (commitErr != BattlePlanError.None)
        {
            throw new InvalidOperationException($"Round planning commit failed with error '{commitErr}'.");
        }

        return ExecuteCurrentRound();
    }

    /// <summary>
    /// Runs an automated battle loop until the session ends (or pauses for an external decision).
    /// </summary>
    public BattleOutcome RunAutoBattle(IBattleDecisionProvider? partyProvider = null)
    {
        while (Phase == BattleSessionPhase.Planning)
        {
            RunAutoRound(partyProvider);
        }

        return Outcome;
    }

    // ----- Execution Stepping & External Decision Resume -----

    public BattleActionStepResult StepNextAction()
    {
        if (Phase != BattleSessionPhase.Executing)
        {
            throw new InvalidOperationException(
                $"Cannot step next action while session phase is '{Phase}'. Expected '{BattleSessionPhase.Executing}'.");
        }

        if (!_scheduler.TryTakeNextAction(out TurnActionSlot<BattleScheduledAction> slot, out TurnScheduleError error))
        {
            if (error == TurnScheduleError.None && _scheduler.State == TurnSchedulerState.RoundEndPending)
            {
                CompleteNormalRoundEnd();
                return new BattleActionStepResult(
                    Phase,
                    CurrentRound,
                    CurrentWaveIndex,
                    ExecutedSlotId: null,
                    ActorUnitId: null,
                    RoundEnded: true,
                    WaitingForExternalDecision: false,
                    Outcome);
            }

            throw new InvalidOperationException($"Unexpected scheduler failure '{error}' in state '{_scheduler.State}'.");
        }

        return ExecuteActiveSlot(slot, externalDecision: null);
    }

    public BattleActionStepResult ExecuteCurrentRound()
    {
        if (Phase != BattleSessionPhase.Executing)
        {
            throw new InvalidOperationException(
                $"Cannot execute current round while session phase is '{Phase}'. Expected '{BattleSessionPhase.Executing}'.");
        }

        BattleActionStepResult lastResult = new(
            Phase,
            CurrentRound,
            CurrentWaveIndex,
            ExecutedSlotId: null,
            ActorUnitId: null,
            RoundEnded: false,
            WaitingForExternalDecision: false,
            Outcome);

        while (Phase == BattleSessionPhase.Executing)
        {
            lastResult = StepNextAction();
        }

        return lastResult;
    }

    public BattleActionStepResult SubmitExternalTargetDecision(BattleExternalTargetDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (Phase != BattleSessionPhase.WaitingForExternalDecision || _pausedAction is null)
        {
            throw new InvalidOperationException(
                $"Cannot submit external target decision while session phase is '{Phase}'.");
        }

        PausedActionState paused = _pausedAction;
        if (decision.Kind == ExternalTargetDecisionKind.Retarget)
        {
            if (decision.TargetUnitIds.Count == 0)
            {
                throw new ArgumentException("Retarget decision must specify at least one target unit ID.", nameof(decision));
            }

            for (int i = 0; i < decision.TargetUnitIds.Count; i++)
            {
                string chosen = decision.TargetUnitIds[i];
                if (!paused.PendingDecision.ValidTargetUnitIds.Contains(chosen, StringComparer.Ordinal))
                {
                    throw new ArgumentException(
                        $"Target unit '{chosen}' is not in the valid target list for the paused action.",
                        nameof(decision));
                }
            }
        }

        TurnScheduleError resumeErr = _scheduler.Resume();
        if (resumeErr != TurnScheduleError.None)
        {
            throw new InvalidOperationException($"Failed to resume scheduler from wait state: {resumeErr}.");
        }

        _recordedExternalTargetDecisions.Add(new BattleReplayExternalDecisionEntry(
            paused.PendingDecision.RoundNumber,
            paused.PendingDecision.SlotId,
            paused.PendingDecision.ActorUnitId,
            decision));

        _pausedAction = null;
        Phase = BattleSessionPhase.Executing;
        return ExecuteActiveSlot(paused.Slot, externalDecision: decision, preResolvedCommand: paused.ResolvedCommand);
    }

    // ----- Internal Same-Assembly Seams for #892 / #893 / #894 -----

    internal static BattleSession RestoreFromRoundAnchor(
        BattleSessionRoundAnchor anchor,
        BattleSessionOptions options,
        BattleSessionInternalHooks? hooks = null)
        => new(anchor, options, hooks);

    private BattleSession(
        BattleSessionRoundAnchor anchor,
        BattleSessionOptions options,
        BattleSessionInternalHooks? hooks)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        _options = options ?? BattleSessionOptions.Default;
        ValidateOptions(_options);

        _setup = anchor.Setup;
        _hooks = hooks;
        _random = new BattleRandom(anchor.RandomState);
        _itemLedger = new BattleItemLedger(_setup.ItemStock);
        _itemLedger.RestoreRemainingCounts(anchor.ItemRemainingCounts);
        _scheduler = new TurnActionScheduler<BattleScheduledAction>(_options.MaxSlotsPerRound);
        _director = new EncounterDirectorRuntime(_setup.Encounter!, _options.MaxDirectorReentrancyDepth);
        _director.RestoreConsumedOnceRuleIds(anchor.ConsumedDirectorOnceRuleIds);
        _aiPoliciesById = BuildAiPolicyRegistry(_setup, _options);
        _enemiesById = BuildEnemyRegistry(_setup, _options);
        _lootPoolsById = BuildLootPoolRegistry(_setup, _options);
        _enemyDecisionProvider = _options.EnemyDecisionProvider
            ?? new DeterministicBattleAiProvider(ResolveAiPolicyOrNull, _options.AiOptions);

        for (int i = 0; i < anchor.BattlefieldRuleTags.Length; i++)
        {
            _battlefieldRuleTags.Add(anchor.BattlefieldRuleTags[i]);
        }

        for (int i = 0; i < anchor.PartyUnits.Length; i++)
        {
            BattleUnit unit = RestoreAnchoredUnit(anchor.PartyUnits[i]);
            _partyUnits.Add(unit);
            _unitsById.Add(unit.UnitId, unit);
        }

        for (int i = 0; i < anchor.EnemyUnits.Length; i++)
        {
            BattleUnit unit = RestoreAnchoredUnit(anchor.EnemyUnits[i]);
            _enemyUnits.Add(unit);
            _unitsById.Add(unit.UnitId, unit);
        }

        _nextLogicSequence = anchor.NextLogicSequence;
        _nextPresentationSequence = anchor.NextPresentationSequence;
        _reinforcementSequence = anchor.ReinforcementSequence;

        for (int i = 0; i < anchor.BonusItems.Length; i++)
        {
            (string itemId, int qty) = anchor.BonusItems[i];
            _bonusItemsById[itemId] = qty;
        }

        _activeBonusLootPool = anchor.ActiveBonusLootPool;
        _defeatedEnemySpecs.AddRange(anchor.DefeatedEnemySpecs);
        _allEvents.AddRange(anchor.AllEventsPrefix);
        _logicEvents.AddRange(anchor.LogicEventsPrefix);
        _recordedLogicChecksums.AddRange(anchor.RecordedLogicChecksumsPrefix);
        _lastChecksumLogicEventCount = anchor.LastChecksumLogicEventCount;

        CurrentRound = anchor.CurrentRound;
        CurrentWaveIndex = anchor.CurrentWaveIndex;
        Phase = BattleSessionPhase.Planning;
        Outcome = BattleOutcome.None;
    }

    internal BattleSessionRoundAnchor CaptureRoundAnchor()
    {
        if (Phase != BattleSessionPhase.Planning)
        {
            throw new InvalidOperationException(
                $"Round anchor can only be captured in Planning phase, current phase is '{Phase}'.");
        }

        string[] ruleTags = _battlefieldRuleTags.Count == 0
            ? []
            : _battlefieldRuleTags.ToArray();
        Array.Sort(ruleTags, StringComparer.Ordinal);

        var partyAnchors = new BattleUnitAnchor[_partyUnits.Count];
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            partyAnchors[i] = CaptureUnitAnchor(_partyUnits[i]);
        }

        var enemyAnchors = new BattleUnitAnchor[_enemyUnits.Count];
        for (int i = 0; i < _enemyUnits.Count; i++)
        {
            enemyAnchors[i] = CaptureUnitAnchor(_enemyUnits[i]);
        }

        (string ItemId, int Quantity)[] bonusItems;
        if (_bonusItemsById.Count == 0)
        {
            bonusItems = [];
        }
        else
        {
            bonusItems = new (string ItemId, int Quantity)[_bonusItemsById.Count];
            int idx = 0;
            foreach ((string key, int val) in _bonusItemsById)
            {
                bonusItems[idx++] = (key, val);
            }
        }

        return new BattleSessionRoundAnchor(
            Setup: _setup,
            CurrentRound: CurrentRound,
            CurrentWaveIndex: CurrentWaveIndex,
            RandomState: _random.State,
            BattlefieldRuleTags: ruleTags,
            PartyUnits: partyAnchors,
            EnemyUnits: enemyAnchors,
            ItemRemainingCounts: _itemLedger.CaptureRemainingCounts(),
            ConsumedDirectorOnceRuleIds: _director.GetConsumedOnceRuleIds().ToArray(),
            NextLogicSequence: _nextLogicSequence,
            NextPresentationSequence: _nextPresentationSequence,
            ReinforcementSequence: _reinforcementSequence,
            BonusItems: bonusItems,
            ActiveBonusLootPool: _activeBonusLootPool,
            DefeatedEnemySpecs: _defeatedEnemySpecs.ToArray(),
            AllEventsPrefix: _allEvents.ToArray(),
            LogicEventsPrefix: _logicEvents.ToArray(),
            RecordedLogicChecksumsPrefix: _recordedLogicChecksums.ToArray(),
            LastChecksumLogicEventCount: _lastChecksumLogicEventCount);
    }

    private static BattleUnitAnchor CaptureUnitAnchor(BattleUnit unit)
        => new(
            unit.UnitId,
            unit.Team,
            unit.FormationSlot,
            unit.DisplayNameKey,
            unit.EnemyId,
            unit.EffectiveLevel,
            unit.ActiveAiPolicyId,
            unit.EnemySpec,
            unit.AbilitySystem.Definition,
            unit.AbilitySystem.ExportState(GasStateExportOptions.Default));

    private static BattleUnit RestoreAnchoredUnit(BattleUnitAnchor anchor)
    {
        var gas = new AbilitySystem(anchor.UnitId, anchor.AbilitySystemDefinition);
        GasResult restore = gas.RestoreState(anchor.GasSnapshot);
        if (restore.IsFailure)
        {
            throw new InvalidOperationException(
                $"Failed to restore GAS state from round anchor for unit '{anchor.UnitId}': {restore.FailureReason} ({restore.Message}).");
        }

        return new BattleUnit(
            anchor.UnitId,
            anchor.Team,
            anchor.FormationSlot,
            anchor.DisplayNameKey,
            gas,
            enemyId: anchor.EnemyId,
            effectiveLevel: anchor.EffectiveLevel,
            activeAiPolicyId: anchor.ActiveAiPolicyId,
            enemySpec: anchor.EnemySpec);
    }

    private void RecordLogicChecksumIfEnabled(BattleChecksumBoundaryKind boundaryKind)
    {
        if (!_options.RecordLogicChecksums)
        {
            return;
        }

        BattleRoundChecksum checksum = BattleLogicChecksum.Compute(this, boundaryKind, _lastChecksumLogicEventCount);
        _recordedLogicChecksums.Add(checksum);
        _lastChecksumLogicEventCount = _logicEvents.Count;
    }

    internal bool TryGetRuntimeUnit(string unitId, out BattleUnit? unit)
        => _unitsById.TryGetValue(unitId, out unit);

    internal bool TryResolveEnemySpec(string enemyId, out BattleEnemySpec? enemySpec)
    {
        if (!string.IsNullOrWhiteSpace(enemyId) && _enemiesById.TryGetValue(enemyId, out enemySpec))
        {
            return true;
        }

        enemySpec = null;
        return false;
    }

    internal bool TryResolveLootPool(string lootPoolId, out LootPoolSpec? lootPool)
    {
        if (!string.IsNullOrWhiteSpace(lootPoolId) && _lootPoolsById.TryGetValue(lootPoolId, out lootPool))
        {
            return true;
        }

        lootPool = null;
        return false;
    }

    internal IReadOnlyList<BattleUnit> GetRuntimePartyUnits() => _partyUnits;

    internal IReadOnlyList<BattleUnit> GetRuntimeEnemyUnits() => _enemyUnits;

    internal void SetUnitAiPolicy(string unitId, string policyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitId);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyId);
        if (_unitsById.TryGetValue(unitId, out BattleUnit? unit))
        {
            unit.ActiveAiPolicyId = policyId;
        }
    }

    internal void AddBattlefieldRuleTag(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        _battlefieldRuleTags.Add(tag);
    }

    internal bool RemoveBattlefieldRuleTag(string tag)
        => !string.IsNullOrWhiteSpace(tag) && _battlefieldRuleTags.Remove(tag);

    internal void RecordBonusItemGrant(string itemId, int quantity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        if (quantity <= 0)
        {
            return;
        }

        _bonusItemsById.TryGetValue(itemId, out int existing);
        _bonusItemsById[itemId] = checked(existing + quantity);
    }

    internal void SetActiveBonusLootPool(LootPoolSpec? lootPool)
    {
        _activeBonusLootPool = lootPool;
    }

    internal void SetForcedOutcome(BattleOutcome outcome, string? reason = null)
    {
        if (outcome == BattleOutcome.None || _forcedOutcome.HasValue)
        {
            return;
        }

        _forcedOutcome = outcome;
        _forcedOutcomeReason = reason ?? "ForcedByDirector";
    }

    internal bool HasForcedOutcome => _forcedOutcome.HasValue;

    internal bool TryScheduleExtraAction(
        string actorUnitId,
        BattleCommand command,
        bool canTriggerCombo,
        string sourceReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorUnitId);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceReason);

        _extraActionsThisRoundByActor.TryGetValue(actorUnitId, out int currentExtraCount);
        if (currentExtraCount >= _options.MaxExtraActionsPerActorPerRound)
        {
            EmitLogicEvent(seq => new ActionCapReachedEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                actorUnitId,
                "PerActorExtraActions",
                _options.MaxExtraActionsPerActorPerRound,
                sourceReason));
            return false;
        }

        var request = new TurnActionRequest<BattleScheduledAction>(
            actorUnitId,
            new BattleScheduledAction(
                command,
                HasSoftReservation: false,
                IsExtraAction: true,
                CanTriggerCombo: canTriggerCombo,
                SourceReason: sourceReason));

        TurnScheduleError insertErr = _scheduler.InsertNext(request, out int insertedSlotId);
        if (insertErr == TurnScheduleError.SlotLimitExceeded)
        {
            EmitLogicEvent(seq => new ActionCapReachedEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                actorUnitId,
                "PerRoundTotalSlots",
                _options.MaxSlotsPerRound,
                sourceReason));
            return false;
        }

        if (insertErr != TurnScheduleError.None)
        {
            return false;
        }

        int newExtraCount = currentExtraCount + 1;
        _extraActionsThisRoundByActor[actorUnitId] = newExtraCount;

        EmitLogicEvent(seq => new ExtraActionScheduledEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            insertedSlotId,
            actorUnitId,
            command,
            sourceReason,
            newExtraCount));
        return true;
    }

    internal BattleUnit? TrySpawnReinforcement(
        BattleEnemySpec enemySpec,
        int preferredFormationSlot,
        int effectiveLevel,
        AiPolicySpec effectiveAiPolicy)
    {
        ArgumentNullException.ThrowIfNull(enemySpec);
        ArgumentNullException.ThrowIfNull(effectiveAiPolicy);

        int resolvedSlot = ResolveAvailableEnemySlot(preferredFormationSlot);
        if (resolvedSlot < 0)
        {
            return null;
        }

        _reinforcementSequence++;
        string unitId = $"enemy_w{CurrentWaveIndex}_s{resolvedSlot}_r{_reinforcementSequence}";
        BattleUnit unit = CreateEnemyUnit(unitId, resolvedSlot, enemySpec, effectiveLevel, effectiveAiPolicy);
        _enemyUnits.Add(unit);
        _unitsById.Add(unit.UnitId, unit);
        return unit;
    }

    internal void EmitLogicEvent(Func<int, BattleLogicEvent> factory)
    {
        int seq = _nextLogicSequence++;
        BattleLogicEvent evt = factory(seq);
        _logicEvents.Add(evt);
        _allEvents.Add(evt);
    }

    internal void EmitPresentationEvent(Func<int, int, BattlePresentationEvent> factory)
    {
        if (_options.EventMode == BattleEventMode.LogicOnly)
        {
            return;
        }

        int seq = _nextPresentationSequence++;
        int afterLogic = _nextLogicSequence - 1;
        BattlePresentationEvent evt = factory(seq, afterLogic);
        _allEvents.Add(evt);
    }

    internal void NotifyUnitHpLoss(BattleUnit target, int hpBefore, string? attackerUnitId)
    {
        int hpAfter = target.CurrentHp;
        if (hpAfter >= hpBefore)
        {
            return;
        }

        if (hpBefore > 0 && hpAfter <= 0)
        {
            HandleUnitDefeated(target, attackerUnitId);
        }
        else if (hpAfter > 0)
        {
            DispatchDirectorHook(new BattleDirectorHookContext(
                this,
                EncounterHook.OnHpBelow,
                ActorUnitId: attackerUnitId,
                TargetUnitId: target.UnitId,
                TargetHp: hpAfter,
                TargetMaxHp: target.MaxHp));
        }
    }

    // ----- Six-Step Atomic Action Execution -----

    private BattleActionStepResult ExecuteActiveSlot(
        TurnActionSlot<BattleScheduledAction> slot,
        BattleExternalTargetDecision? externalDecision,
        BattleCommand? preResolvedCommand = null)
    {
        bool reservationReleased = false;
        void ReleaseSlotReservationIfHeld(BattleCommand? cmd)
        {
            if (!reservationReleased && slot.Payload.HasSoftReservation && cmd?.Kind == BattleCommandKind.Item && !string.IsNullOrWhiteSpace(cmd.ItemId))
            {
                _itemLedger.ReleaseReservation(cmd.ItemId);
                reservationReleased = true;
            }
        }

        if (!_unitsById.TryGetValue(slot.ActorId, out BattleUnit? actor))
        {
            ReleaseSlotReservationIfHeld(slot.Payload.Command);
            SkipActiveSlot(slot, slot.Payload.Command, "UnknownActor");
            return FinishOrAdvanceAfterSlot(slot.SlotId, slot.ActorId);
        }

        // For just-in-time enemy AI slots, skip immediately if defeated or stunned before invoking
        // the decision provider so incapacitated units never consume BattleRandom.
        if (preResolvedCommand is null && slot.Payload.Command is null)
        {
            if (!actor.IsAlive)
            {
                SkipActiveSlot(slot, command: null, "ActorDefeated");
                return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
            }

            if (actor.HasTag(BattleTagIds.StateStatusStun))
            {
                SkipActiveSlot(slot, command: null, BattleTagIds.StateStatusStun);
                return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
            }
        }

        BattleCommand command = preResolvedCommand ?? slot.Payload.Command ?? ResolveEnemyCommand(actor);

        if (externalDecision is null)
        {
            // Step 1: Eligibility check (alive, no stun/blocking status, valid command & resource precheck)
            if (!CheckStep1Eligibility(actor, command, out string? ineligibleReason))
            {
                ReleaseSlotReservationIfHeld(command);
                SkipActiveSlot(slot, command, ineligibleReason!);
                return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
            }

            // Step 2: Synchronous OnBeforeAction extension point
            DispatchDirectorHook(new BattleDirectorHookContext(
                this,
                EncounterHook.OnBeforeAction,
                ActorUnitId: actor.UnitId,
                TargetUnitId: command.TargetUnitIds.Count > 0 ? command.TargetUnitIds[0] : null,
                AbilityId: command.Kind == BattleCommandKind.Ability ? command.AbilityId : null));

            if (_forcedOutcome.HasValue)
            {
                ReleaseSlotReservationIfHeld(command);
                TerminateBattle(_forcedOutcome.Value, _forcedOutcomeReason ?? "DirectorForced");
                return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: false);
            }

            if (!HasAliveUnits(_partyUnits))
            {
                ReleaseSlotReservationIfHeld(command);
                TerminateBattle(BattleOutcome.Defeat, "PartyDefeatedBeforeAction");
                return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: false);
            }

            if (!HasAliveUnits(_enemyUnits))
            {
                ReleaseSlotReservationIfHeld(command);
                if (CurrentWaveIndex + 1 >= _setup.Encounter!.Waves.Count)
                {
                    TerminateBattle(BattleOutcome.Victory, "AllWavesClearedBeforeAction");
                    return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: false);
                }

                SkipActiveSlot(slot, command, "WaveClearedBeforeAction");
                CancelAllPendingSlots();
                _pendingWaveTransition = true;
                return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
            }

            if (!CheckStep1Eligibility(actor, command, out string? postHookReason))
            {
                ReleaseSlotReservationIfHeld(command);
                SkipActiveSlot(slot, command, postHookReason!);
                return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
            }
        }
        else if (externalDecision.Kind == ExternalTargetDecisionKind.Skip)
        {
            ReleaseSlotReservationIfHeld(command);
            SkipActiveSlot(slot, command, "ExternalSkip");
            return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
        }

        // Target Resolution & Dead-Target Dual Mode (prior to Step 3 Atomic Commit)
        if (!TryResolveActionTargets(
                slot,
                actor,
                command,
                externalDecision,
                out IReadOnlyList<string> resolvedTargetIds,
                out bool pausedForExternal,
                out string? targetFailureReason))
        {
            if (pausedForExternal)
            {
                return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: true);
            }

            ReleaseSlotReservationIfHeld(command);
            SkipActiveSlot(slot, command, targetFailureReason ?? "NoValidTarget");
            return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
        }

        BattleCommand effectiveCommand = resolvedTargetIds.Count == 0 && command.TargetUnitIds.Count == 0
            ? command
            : command.WithTargets(resolvedTargetIds);

        // Step 3: Atomic Commit
        EmitLogicEvent(seq => new ActionStartedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slot.SlotId,
            actor.UnitId,
            effectiveCommand,
            slot.Payload.IsExtraAction,
            slot.Payload.SourceReason));

        bool escapeSucceeded = false;
        var damagedTargets = new List<(BattleUnit Target, int HpBefore)>();

        switch (effectiveCommand.Kind)
        {
            case BattleCommandKind.Attack:
                ExecuteAttackStep4(slot, actor, resolvedTargetIds, damagedTargets);
                break;

            case BattleCommandKind.Ability:
                if (!ExecuteAbilitySteps3And4(slot, actor, effectiveCommand, resolvedTargetIds, damagedTargets, out string? abilityFailReason))
                {
                    SkipActiveSlot(slot, effectiveCommand, abilityFailReason ?? "AbilityActivationFailed");
                    return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
                }

                break;

            case BattleCommandKind.Item:
                if (!ExecuteItemSteps3And4(slot, actor, effectiveCommand, resolvedTargetIds, damagedTargets, ref reservationReleased, out string? itemFailReason))
                {
                    ReleaseSlotReservationIfHeld(effectiveCommand);
                    SkipActiveSlot(slot, effectiveCommand, itemFailReason ?? "ItemExecutionFailed");
                    return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
                }

                break;

            case BattleCommandKind.Defend:
                ExecuteDefendStep3(slot, actor);
                break;

            case BattleCommandKind.Escape:
                escapeSucceeded = ExecuteEscapeStep4(slot, actor);
                break;
        }

        // Step 5: Defeat check, CancelPendingByActor, and synchronous OnHpBelow / OnUnitDefeated hooks
        for (int i = 0; i < damagedTargets.Count; i++)
        {
            if (_forcedOutcome.HasValue)
            {
                break;
            }

            (BattleUnit target, int hpBefore) = damagedTargets[i];
            NotifyUnitHpLoss(target, hpBefore, actor.UnitId);
        }

        // Step 6: Complete slot & Battle End / Wave Clear check
        _scheduler.CompleteCurrent();
        EmitLogicEvent(seq => new ActionCompletedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slot.SlotId,
            actor.UnitId,
            effectiveCommand));

        if (_forcedOutcome.HasValue)
        {
            TerminateBattle(_forcedOutcome.Value, _forcedOutcomeReason ?? "DirectorForced");
            return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: false);
        }

        if (escapeSucceeded)
        {
            TerminateBattle(BattleOutcome.Escaped, "Escaped");
            return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: false);
        }

        if (!HasAliveUnits(_partyUnits))
        {
            TerminateBattle(BattleOutcome.Defeat, "PartyDefeated");
            return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: false);
        }

        if (!HasAliveUnits(_enemyUnits))
        {
            bool hasNextWave = CurrentWaveIndex + 1 < _setup.Encounter!.Waves.Count;
            if (!hasNextWave)
            {
                TerminateBattle(BattleOutcome.Victory, "AllWavesCleared");
                return BuildResult(slot.SlotId, actor.UnitId, roundEnded: false, waiting: false);
            }

            // Non-final wave cleared: cancel remaining pending slots and complete normal round end
            CancelAllPendingSlots();
            _pendingWaveTransition = true;
        }

        return FinishOrAdvanceAfterSlot(slot.SlotId, actor.UnitId);
    }

    private BattleActionStepResult FinishOrAdvanceAfterSlot(int slotId, string actorUnitId)
    {
        if (Phase != BattleSessionPhase.Executing)
        {
            return BuildResult(slotId, actorUnitId, roundEnded: false, waiting: Phase == BattleSessionPhase.WaitingForExternalDecision);
        }

        if (_scheduler.PendingCount == 0 && _scheduler.State == TurnSchedulerState.Running)
        {
            // Transition scheduler to RoundEndPending cleanly and settle normal round end.
            bool took = _scheduler.TryTakeNextAction(out _, out TurnScheduleError err);
            if (!took && err == TurnScheduleError.None && _scheduler.State == TurnSchedulerState.RoundEndPending)
            {
                CompleteNormalRoundEnd();
                return BuildResult(slotId, actorUnitId, roundEnded: true, waiting: false);
            }
        }

        return BuildResult(slotId, actorUnitId, roundEnded: false, waiting: false);
    }

    private bool CheckStep1Eligibility(BattleUnit actor, BattleCommand command, out string? reason)
    {
        if (!actor.IsAlive)
        {
            reason = "ActorDefeated";
            return false;
        }

        if (actor.HasTag(BattleTagIds.StateStatusStun))
        {
            reason = BattleTagIds.StateStatusStun;
            return false;
        }

        switch (command.Kind)
        {
            case BattleCommandKind.Ability:
                if (string.IsNullOrWhiteSpace(command.AbilityId))
                {
                    reason = "MissingAbilityId";
                    return false;
                }

                GasResult canActivate = actor.AbilitySystem.Abilities.CanActivateAbility(command.AbilityId);
                if (canActivate.IsFailure)
                {
                    reason = canActivate.FailureReason.ToString();
                    return false;
                }

                break;

            case BattleCommandKind.Item:
                if (HasBattlefieldRuleTag(BattleTagIds.BattleRuleNoItem))
                {
                    reason = BattleTagIds.BattleRuleNoItem;
                    return false;
                }

                if (string.IsNullOrWhiteSpace(command.ItemId) || !_itemLedger.CanConsumeNow(command.ItemId, out _))
                {
                    reason = "ItemUnavailable";
                    return false;
                }

                break;
        }

        reason = null;
        return true;
    }

    private bool TryResolveActionTargets(
        TurnActionSlot<BattleScheduledAction> slot,
        BattleUnit actor,
        BattleCommand command,
        BattleExternalTargetDecision? externalDecision,
        out IReadOnlyList<string> resolvedTargetIds,
        out bool pausedForExternal,
        out string? failureReason)
    {
        pausedForExternal = false;
        failureReason = null;

        if (command.Kind is BattleCommandKind.Defend or BattleCommandKind.Escape)
        {
            resolvedTargetIds = ReadOnlyCollection<string>.Empty;
            return true;
        }

        bool targetsAlly;
        bool targetsSelfOnly = false;
        if (command.Kind == BattleCommandKind.Attack)
        {
            targetsAlly = false;
        }
        else if (command.Kind == BattleCommandKind.Ability)
        {
            if (!actor.AbilitySystem.Registry.TryGetAbility(command.AbilityId, out AbilityDefinition? abilityDef))
            {
                resolvedTargetIds = ReadOnlyCollection<string>.Empty;
                failureReason = "UnknownAbility";
                return false;
            }

            if (abilityDef.TargetEffects.Count == 0)
            {
                targetsSelfOnly = true;
                targetsAlly = true;
            }
            else
            {
                targetsAlly = IsBeneficialTargetEffectList(actor.AbilitySystem.Registry, abilityDef.TargetEffects);
            }
        }
        else
        {
            // Item
            _itemLedger.CanConsumeNow(command.ItemId!, out string? useEffectId);
            targetsAlly = IsBeneficialEffectId(actor.AbilitySystem.Registry, useEffectId);
        }

        if (targetsSelfOnly)
        {
            resolvedTargetIds = [actor.UnitId];
            return true;
        }

        BattleTeam targetTeam = targetsAlly ? actor.Team : GetOpposingTeam(actor.Team);

        // If external decision supplied a retarget, use it directly.
        if (externalDecision is { Kind: ExternalTargetDecisionKind.Retarget })
        {
            IReadOnlyList<string> externalTargets = externalDecision.TargetUnitIds;
            resolvedTargetIds = externalTargets;
            EmitLogicEvent(seq => new TargetRetargetedEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                slot.SlotId,
                actor.UnitId,
                command.TargetUnitIds,
                externalTargets,
                WasExternalDecision: true));
            return true;
        }

        // Default self-use for ally-targeting items when no target was explicitly provided.
        if (command.Kind == BattleCommandKind.Item && targetsAlly && command.TargetUnitIds.Count == 0)
        {
            resolvedTargetIds = [actor.UnitId];
            return true;
        }

        // Check if originally requested target(s) are still alive & on valid side.
        var validOriginal = new List<string>();
        for (int i = 0; i < command.TargetUnitIds.Count; i++)
        {
            string targetId = command.TargetUnitIds[i];
            if (_unitsById.TryGetValue(targetId, out BattleUnit? unit) && unit.IsAlive && unit.Team == targetTeam)
            {
                validOriginal.Add(unit.UnitId);
            }
        }

        if (validOriginal.Count > 0)
        {
            resolvedTargetIds = Array.AsReadOnly(validOriginal.ToArray());
            return true;
        }

        // Target is invalid/dead -> gather valid fallback candidates in canonical order.
        IReadOnlyList<string> candidates = GetValidTargetCandidates(targetTeam, targetsAlly);
        if (candidates.Count == 0)
        {
            resolvedTargetIds = ReadOnlyCollection<string>.Empty;
            failureReason = "NoValidTarget";
            return false;
        }

        bool canPauseForExternal = _options.DeadTargetPolicy == DeadTargetPolicy.PauseForExternalDecision
            && actor.Team == BattleTeam.Party
            && !slot.Payload.IsExtraAction;

        if (canPauseForExternal)
        {
            TurnScheduleError waitErr = _scheduler.Wait();
            if (waitErr != TurnScheduleError.None)
            {
                throw new InvalidOperationException($"Failed to enter wait state on dead target: {waitErr}.");
            }

            var pending = new BattlePendingExternalDecision(
                CurrentRound,
                slot.SlotId,
                actor.UnitId,
                command,
                candidates);
            _pausedAction = new PausedActionState(slot, command, pending);
            Phase = BattleSessionPhase.WaitingForExternalDecision;
            EmitLogicEvent(seq => new WaitingForExternalDecisionEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                slot.SlotId,
                actor.UnitId,
                command,
                candidates));

            resolvedTargetIds = ReadOnlyCollection<string>.Empty;
            pausedForExternal = true;
            return false;
        }

        // AutoRetarget: pick the canonical first candidate.
        IReadOnlyList<string> autoTargets = [candidates[0]];
        resolvedTargetIds = autoTargets;
        EmitLogicEvent(seq => new TargetRetargetedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slot.SlotId,
            actor.UnitId,
            command.TargetUnitIds,
            autoTargets,
            WasExternalDecision: false));
        return true;
    }

    private IReadOnlyList<string> GetValidTargetCandidates(BattleTeam targetTeam, bool sortByLowestHpRatio)
    {
        List<BattleUnit> pool = targetTeam == BattleTeam.Party ? _partyUnits : _enemyUnits;
        var alive = new List<BattleUnit>();
        for (int i = 0; i < pool.Count; i++)
        {
            if (pool[i].IsAlive)
            {
                alive.Add(pool[i]);
            }
        }

        if (alive.Count == 0)
        {
            return ReadOnlyCollection<string>.Empty;
        }

        if (sortByLowestHpRatio)
        {
            // Exact integer cross-multiplication: hpA * maxHpB < hpB * maxHpA, tie-break by UnitId ordinal.
            alive.Sort(static (left, right) =>
            {
                long lhs = (long)left.CurrentHp * right.MaxHp;
                long rhs = (long)right.CurrentHp * left.MaxHp;
                int ratioCmp = lhs.CompareTo(rhs);
                return ratioCmp != 0
                    ? ratioCmp
                    : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
            });
        }
        else
        {
            // Lowest alive formation slot, tie-break by UnitId ordinal.
            alive.Sort(static (left, right) =>
            {
                int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
                return slotCmp != 0
                    ? slotCmp
                    : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
            });
        }

        var ids = new string[alive.Count];
        for (int i = 0; i < alive.Count; i++)
        {
            ids[i] = alive[i].UnitId;
        }

        return Array.AsReadOnly(ids);
    }

    private void ExecuteAttackStep4(
        TurnActionSlot<BattleScheduledAction> slot,
        BattleUnit actor,
        IReadOnlyList<string> resolvedTargetIds,
        List<(BattleUnit Target, int HpBefore)> damagedTargets)
    {
        var source = new GrantSource("BasicAttack", BattleActionSourceCategory);
        string? primaryTargetId = null;

        for (int i = 0; i < resolvedTargetIds.Count; i++)
        {
            BattleUnit target = _unitsById[resolvedTargetIds[i]];
            primaryTargetId ??= target.UnitId;
            ApplyIntegerDamageToTarget(
                slot.SlotId,
                actor,
                target,
                BattleDamageKind.Physical,
                BattleElement.None,
                skillBasePower: 0,
                sourceId: "BasicAttack",
                source: source,
                damagedTargets);
        }

        // RPG execution-time combo follow-up (e.g., State.Buff.DoubleStrike):
        // Inserts 1 non-combo-source follow-up attack via InsertNext, governed by dual hard caps.
        if (slot.Payload.CanTriggerCombo
            && actor.IsAlive
            && actor.HasTag(BattleTagIds.StateBuffDoubleStrike)
            && !string.IsNullOrWhiteSpace(primaryTargetId))
        {
            TryScheduleExtraAction(
                actor.UnitId,
                BattleCommand.Attack(actor.UnitId, primaryTargetId),
                canTriggerCombo: false,
                sourceReason: "DoubleStrike");
        }
    }

    private bool ExecuteAbilitySteps3And4(
        TurnActionSlot<BattleScheduledAction> slot,
        BattleUnit actor,
        BattleCommand command,
        IReadOnlyList<string> resolvedTargetIds,
        List<(BattleUnit Target, int HpBefore)> damagedTargets,
        out string? failReason)
    {
        failReason = null;
        string abilityId = command.AbilityId!;
        if (!actor.AbilitySystem.Registry.TryGetAbility(abilityId, out AbilityDefinition? abilityDef))
        {
            failReason = "UnknownAbility";
            return false;
        }

        // Check if SelfEffects include an instant HP heal (such as ability_heal_pulse -> effect_heal_pulse).
        bool hasSelfInstantHeal = TryInspectSelfInstantHeal(actor.AbilitySystem.Registry, abilityDef, out int selfHealBase, out string? selfHealParamKey);
        int computedSelfHeal = hasSelfInstantHeal
            ? BattleFormulas.ResolveHeal(selfHealBase, actor.Mag, scaleWithMag: true, _options.FormulaOptions)
            : 0;

        KeyValuePair<string, double>[]? parameters = hasSelfInstantHeal && !string.IsNullOrWhiteSpace(selfHealParamKey)
            ? [new KeyValuePair<string, double>(selfHealParamKey, computedSelfHeal)]
            : null;

        int selfHpBefore = actor.CurrentHp;
        var executionSource = new GrantSource(abilityId, "Ability");

        // Delegate eligibility, atomic cost deduction (MP), cooldown application, and self-effects to GAS.
        // TargetEffects are routed below so instant HP damage/heal goes through the integer basis-point pipeline.
        var activationContext = new AbilityActivationContext(
            targets: Array.Empty<AbilitySystem>(),
            parameters: parameters,
            activationSource: executionSource);

        AbilityActivationResult activation = actor.AbilitySystem.Abilities.ActivateAbility(abilityId, activationContext);
        if (!activation.IsSuccess || !activation.WasCommitted)
        {
            failReason = activation.FailureReason.ToString();
            return false;
        }

        if (_options.GasCatalog is not null
            && _options.GasCatalog.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            && !string.IsNullOrWhiteSpace(meta.CastCueId))
        {
            EmitPresentationEvent((seq, afterLogic) => new PlayCuePresentationEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                afterLogic,
                meta.CastCueId,
                actor.UnitId));
        }

        if (hasSelfInstantHeal)
        {
            int selfHpAfter = actor.CurrentHp;
            EmitLogicEvent(seq => new HealResolvedEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                slot.SlotId,
                actor.UnitId,
                actor.UnitId,
                abilityId,
                computedSelfHeal,
                Math.Max(0, selfHpAfter - selfHpBefore),
                selfHpBefore,
                selfHpAfter));
        }

        // Step 4: Resolve TargetEffects
        for (int t = 0; t < resolvedTargetIds.Count; t++)
        {
            BattleUnit target = _unitsById[resolvedTargetIds[t]];
            for (int e = 0; e < abilityDef.TargetEffects.Count; e++)
            {
                string effectId = abilityDef.TargetEffects[e];
                ApplyEffectThroughBattlePipeline(
                    slot.SlotId,
                    actor,
                    target,
                    effectId,
                    sourceId: abilityId,
                    source: executionSource,
                    scaleHealWithMag: true,
                    damagedTargets);
            }
        }

        return true;
    }

    private bool ExecuteItemSteps3And4(
        TurnActionSlot<BattleScheduledAction> slot,
        BattleUnit actor,
        BattleCommand command,
        IReadOnlyList<string> resolvedTargetIds,
        List<(BattleUnit Target, int HpBefore)> damagedTargets,
        ref bool reservationReleased,
        out string? failReason)
    {
        failReason = null;
        string itemId = command.ItemId!;

        if (HasBattlefieldRuleTag(BattleTagIds.BattleRuleNoItem))
        {
            failReason = BattleTagIds.BattleRuleNoItem;
            return false;
        }

        bool releaseReservation = !reservationReleased && slot.Payload.HasSoftReservation;
        if (!_itemLedger.TryConsumeOne(itemId, releaseReservation, out int remainingAfter, out string? useEffectId))
        {
            reservationReleased = true;
            failReason = "InsufficientItemStock";
            return false;
        }

        reservationReleased = true;
        string? primaryTargetId = resolvedTargetIds.Count > 0 ? resolvedTargetIds[0] : null;
        EmitLogicEvent(seq => new ItemConsumedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slot.SlotId,
            actor.UnitId,
            itemId,
            primaryTargetId,
            remainingAfter));

        var itemSource = new GrantSource(itemId, BattleItemSourceCategory);
        for (int i = 0; i < resolvedTargetIds.Count; i++)
        {
            BattleUnit target = _unitsById[resolvedTargetIds[i]];
            ApplyEffectThroughBattlePipeline(
                slot.SlotId,
                actor,
                target,
                useEffectId!,
                sourceId: itemId,
                source: itemSource,
                scaleHealWithMag: false,
                damagedTargets);
        }

        return true;
    }

    private void ExecuteDefendStep3(TurnActionSlot<BattleScheduledAction> slot, BattleUnit actor)
    {
        var source = new GrantSource("Defend", BattleRuleSourceCategory);
        actor.AbilitySystem.Effects.ApplyEffect(DefendEffectId, source, EffectApplyOptions.Empty);
        EmitLogicEvent(seq => new DefendAppliedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slot.SlotId,
            actor.UnitId,
            DefendEffectId,
            DurationSteps: 1));
    }

    private bool ExecuteEscapeStep4(TurnActionSlot<BattleScheduledAction> slot, BattleUnit actor)
    {
        int enemyCount = 0;
        int enemyFleeSum = 0;
        int enemySpdSum = 0;
        for (int i = 0; i < _enemyUnits.Count; i++)
        {
            if (_enemyUnits[i].IsAlive)
            {
                enemyCount++;
                enemyFleeSum += _enemyUnits[i].Flee;
                enemySpdSum += _enemyUnits[i].Spd;
            }
        }

        int avgEnemyFlee = enemyCount > 0 ? enemyFleeSum / enemyCount : 0;
        int avgEnemySpd = enemyCount > 0 ? enemySpdSum / enemyCount : 0;

        BattleEscapeResult result = BattleFormulas.ResolveEscape(
            canEscape: _setup.Encounter!.CanEscape,
            hasNoEscapeRule: HasBattlefieldRuleTag(BattleTagIds.BattleRuleNoEscape),
            actorFlee: actor.Flee,
            actorSpd: actor.Spd,
            avgEnemyFlee: avgEnemyFlee,
            avgEnemySpd: avgEnemySpd,
            rng: _random,
            options: _options.FormulaOptions);

        EmitLogicEvent(seq => new EscapeAttemptedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slot.SlotId,
            actor.UnitId,
            result.Succeeded,
            result.ChanceBps,
            result.RollBps,
            result.FailureReason));

        return result.Succeeded;
    }

    private void ApplyEffectThroughBattlePipeline(
        int slotId,
        BattleUnit actor,
        BattleUnit target,
        string effectId,
        string sourceId,
        GrantSource source,
        bool scaleHealWithMag,
        List<(BattleUnit Target, int HpBefore)> damagedTargets)
    {
        if (!target.AbilitySystem.Registry.TryGetEffect(effectId, out EffectDefinition? effectDef)
            && !actor.AbilitySystem.Registry.TryGetEffect(effectId, out effectDef))
        {
            return;
        }

        if (TryClassifyInstantHpEffect(effectDef, out bool isDamage, out int baseAmount, out BattleElement element, out string? paramKey))
        {
            if (!CanApplyInstantEffectToTarget(target.AbilitySystem, effectDef))
            {
                return;
            }

            if (isDamage)
            {
                BattleDamageKind damageKind = element != BattleElement.None
                    ? BattleDamageKind.Magical
                    : BattleDamageKind.Physical;

                ApplyIntegerDamageToTarget(
                    slotId,
                    actor,
                    target,
                    damageKind,
                    element,
                    skillBasePower: baseAmount,
                    sourceId: sourceId,
                    source: source,
                    damagedTargets);

                if (effectDef.RemoveEffectsQuery is not null)
                {
                    target.AbilitySystem.Effects.DispelEffects(effectDef.RemoveEffectsQuery, source);
                }

                ApplyNonHpInstantChanges(target.AbilitySystem, effectDef, source);
            }
            else
            {
                int rawHeal = BattleFormulas.ResolveHeal(baseAmount, actor.Mag, scaleHealWithMag, _options.FormulaOptions);
                int hpBefore = target.CurrentHp;

                if (!string.IsNullOrWhiteSpace(paramKey) && target.AbilitySystem.Registry.ContainsEffect(effectId))
                {
                    var opts = new EffectApplyOptions(parameters: [new KeyValuePair<string, double>(paramKey, rawHeal)]);
                    target.AbilitySystem.Effects.ApplyEffect(effectId, source, opts);
                }
                else
                {
                    int newHp = Math.Min(target.MaxHp, hpBefore + rawHeal);
                    target.AbilitySystem.Attributes.SetBaseValue(BattleAttributeIds.Hp, newHp, source);
                    if (effectDef.RemoveEffectsQuery is not null)
                    {
                        target.AbilitySystem.Effects.DispelEffects(effectDef.RemoveEffectsQuery, source);
                    }

                    ApplyNonHpInstantChanges(target.AbilitySystem, effectDef, source);
                }

                int hpAfter = target.CurrentHp;
                EmitLogicEvent(seq => new HealResolvedEvent(
                    seq,
                    CurrentRound,
                    CurrentWaveIndex,
                    slotId,
                    actor.UnitId,
                    target.UnitId,
                    sourceId,
                    rawHeal,
                    Math.Max(0, hpAfter - hpBefore),
                    hpBefore,
                    hpAfter));
            }

            return;
        }

        // Non-damage/sustained/buff/debuff/dispel effects are fully delegated to GAS.
        target.AbilitySystem.Effects.ApplyEffect(effectId, source, EffectApplyOptions.Empty);
    }

    private void ApplyIntegerDamageToTarget(
        int slotId,
        BattleUnit actor,
        BattleUnit target,
        BattleDamageKind damageKind,
        BattleElement element,
        int skillBasePower,
        string sourceId,
        GrantSource source,
        List<(BattleUnit Target, int HpBefore)> damagedTargets)
    {
        int attackerPower = damageKind == BattleDamageKind.Magical ? actor.Mag : actor.Atk;
        string? resAttr = BattleFormulas.GetResistanceAttributeId(element);
        int resPercent = resAttr is not null
            ? BattleFormulas.ReadIntAttribute(target.AbilitySystem, resAttr, 0)
            : 0;

        (string? immuneTag, string? weaknessTag, string? resistTag) = BattleFormulas.GetElementOverrideTags(element);
        bool hasImmune = immuneTag is not null && target.HasTag(immuneTag);
        bool hasWeakness = weaknessTag is not null && target.HasTag(weaknessTag);
        bool hasResist = resistTag is not null && target.HasTag(resistTag);
        bool isDefending = target.HasTag(BattleTagIds.StateBuffDefending);

        var request = new BattleDamageRequest(
            damageKind,
            element,
            attackerPower,
            skillBasePower,
            actor.Spd,
            target.Def,
            target.Spd,
            resPercent,
            hasImmune,
            hasWeakness,
            hasResist,
            isDefending);

        DamageBreakdown breakdown = BattleFormulas.ResolveDamage(request, _random, _options.FormulaOptions);

        int hpBefore = target.CurrentHp;
        if (breakdown.FinalDamage > 0)
        {
            int nextHp = Math.Max(0, hpBefore - breakdown.FinalDamage);
            target.AbilitySystem.Attributes.SetBaseValue(BattleAttributeIds.Hp, nextHp, source);
        }

        int hpAfter = target.CurrentHp;
        EmitLogicEvent(seq => new DamageResolvedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slotId,
            actor.UnitId,
            target.UnitId,
            sourceId,
            breakdown,
            hpBefore,
            hpAfter));

        if (target.EnemySpec is not null && !string.IsNullOrWhiteSpace(target.EnemySpec.HitCueId) && breakdown.IsHit)
        {
            EmitPresentationEvent((seq, afterLogic) => new PlayCuePresentationEvent(
                seq,
                CurrentRound,
                CurrentWaveIndex,
                afterLogic,
                target.EnemySpec.HitCueId,
                target.UnitId));
        }

        if (hpAfter < hpBefore)
        {
            damagedTargets.Add((target, hpBefore));
        }
    }

    private void CompleteNormalRoundEnd()
    {
        // Step GAS strictly 1 Discrete Logic Step for all alive units in deterministic UnitId order.
        var aliveUnits = new List<BattleUnit>();
        for (int i = 0; i < _partyUnits.Count; i++)
        {
            if (_partyUnits[i].IsAlive)
            {
                aliveUnits.Add(_partyUnits[i]);
            }
        }

        for (int i = 0; i < _enemyUnits.Count; i++)
        {
            if (_enemyUnits[i].IsAlive)
            {
                aliveUnits.Add(_enemyUnits[i]);
            }
        }

        aliveUnits.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.UnitId, right.UnitId));

        int totalPeriodic = 0;
        int totalExpired = 0;
        var periodicDamaged = new List<(BattleUnit Unit, int HpBefore)>();

        for (int i = 0; i < aliveUnits.Count; i++)
        {
            BattleUnit unit = aliveUnits[i];
            int hpBefore = unit.CurrentHp;
            EffectStepResult stepResult = unit.AbilitySystem.AdvanceStep(1);
            totalPeriodic += stepResult.PeriodicExecutionCount;
            totalExpired += stepResult.ExpiredCount;
            if (unit.CurrentHp < hpBefore)
            {
                periodicDamaged.Add((unit, hpBefore));
            }
        }

        EmitLogicEvent(seq => new GasSteppedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            StepsAdvanced: 1,
            UnitsStepped: aliveUnits.Count,
            TotalPeriodicExecutions: totalPeriodic,
            TotalExpiredEffects: totalExpired));

        for (int i = 0; i < periodicDamaged.Count; i++)
        {
            if (_forcedOutcome.HasValue)
            {
                break;
            }

            (BattleUnit unit, int hpBefore) = periodicDamaged[i];
            NotifyUnitHpLoss(unit, hpBefore, attackerUnitId: null);
        }

        if (_forcedOutcome.HasValue)
        {
            TerminateBattle(_forcedOutcome.Value, _forcedOutcomeReason ?? "DirectorForced");
            return;
        }

        if (!HasAliveUnits(_partyUnits))
        {
            TerminateBattle(BattleOutcome.Defeat, "PartyDefeatedByPeriodic");
            return;
        }

        if (!_pendingWaveTransition && !HasAliveUnits(_enemyUnits))
        {
            if (CurrentWaveIndex + 1 >= _setup.Encounter!.Waves.Count)
            {
                TerminateBattle(BattleOutcome.Victory, "AllWavesClearedByPeriodic");
                return;
            }

            _pendingWaveTransition = true;
        }

        DispatchDirectorHook(new BattleDirectorHookContext(this, EncounterHook.OnRoundEnd));

        if (_forcedOutcome.HasValue)
        {
            TerminateBattle(_forcedOutcome.Value, _forcedOutcomeReason ?? "DirectorForced");
            return;
        }

        if (!HasAliveUnits(_partyUnits))
        {
            TerminateBattle(BattleOutcome.Defeat, "PartyDefeatedAtRoundEnd");
            return;
        }

        if (!_pendingWaveTransition && !HasAliveUnits(_enemyUnits))
        {
            if (CurrentWaveIndex + 1 >= _setup.Encounter!.Waves.Count)
            {
                TerminateBattle(BattleOutcome.Victory, "AllWavesClearedAtRoundEnd");
                return;
            }

            _pendingWaveTransition = true;
        }

        _itemLedger.ClearAllReservations();
        _scheduler.AcknowledgeRoundEnd();

        int completedRound = CurrentRound;
        EmitLogicEvent(seq => new RoundCompletedEvent(seq, completedRound, CurrentWaveIndex));
        RecordLogicChecksumIfEnabled(BattleChecksumBoundaryKind.RoundEnd);
        _hooks?.OnRoundCompleted?.Invoke(completedRound);

        if (completedRound >= _options.MaxRounds)
        {
            Outcome = BattleOutcome.RoundLimitReached;
            Phase = BattleSessionPhase.Ended;
            OutcomeSnapshot = BattleOutcomeSnapshot.Settle(this, Outcome, completedRound, "MaxRoundsReached");
            EmitLogicEvent(seq => new BattleEndedEvent(seq, completedRound, CurrentWaveIndex, Outcome, completedRound, "MaxRoundsReached"));
            RecordLogicChecksumIfEnabled(BattleChecksumBoundaryKind.BattleEnd);
            _hooks?.OnBattleEnded?.Invoke(Outcome);
            return;
        }

        CurrentRound++;
        _plannedPartyCommands.Clear();
        _externalPlannedPartyUnitIds.Clear();
        _extraActionsThisRoundByActor.Clear();

        if (_pendingWaveTransition)
        {
            _pendingWaveTransition = false;
            CurrentWaveIndex++;
            SpawnWave(CurrentWaveIndex);
        }

        EmitLogicEvent(seq => new RoundStartedEvent(seq, CurrentRound, CurrentWaveIndex));
        DispatchDirectorHook(new BattleDirectorHookContext(this, EncounterHook.OnRoundStart));

        if (TryFinalizeForcedOrTerminalBattleStart())
        {
            return;
        }

        Phase = BattleSessionPhase.Planning;
    }

    private void TerminateBattle(BattleOutcome outcome, string reason)
    {
        if (Phase == BattleSessionPhase.Ended)
        {
            return;
        }

        _itemLedger.ClearAllReservations();
        _pausedAction = null;

        if (_scheduler.State is TurnSchedulerState.Running or TurnSchedulerState.Waiting or TurnSchedulerState.RoundEndPending)
        {
            _scheduler.TerminateEarly();
        }

        Outcome = outcome;
        Phase = BattleSessionPhase.Ended;
        OutcomeSnapshot = BattleOutcomeSnapshot.Settle(this, outcome, CurrentRound, reason);
        EmitLogicEvent(seq => new BattleEndedEvent(seq, CurrentRound, CurrentWaveIndex, outcome, CurrentRound, reason));
        RecordLogicChecksumIfEnabled(BattleChecksumBoundaryKind.BattleEnd);
        _hooks?.OnBattleEnded?.Invoke(outcome);
    }

    private bool TryFinalizeForcedOrTerminalBattleStart()
    {
        if (_forcedOutcome.HasValue)
        {
            TerminateBattle(_forcedOutcome.Value, _forcedOutcomeReason ?? "DirectorForced");
            return true;
        }

        if (!HasAliveUnits(_partyUnits))
        {
            TerminateBattle(BattleOutcome.Defeat, "PartyDefeated");
            return true;
        }

        if (!HasAliveUnits(_enemyUnits) && CurrentWaveIndex + 1 >= _setup.Encounter!.Waves.Count)
        {
            TerminateBattle(BattleOutcome.Victory, "AllWavesCleared");
            return true;
        }

        return false;
    }

    private void HandleUnitDefeated(BattleUnit unit, string? attackerUnitId)
    {
        int cancelledCount = 0;
        if (_scheduler.State is TurnSchedulerState.Running or TurnSchedulerState.Waiting)
        {
            ReleasePendingReservationsForActor(unit.UnitId);
            _scheduler.CancelPendingByActor(unit.UnitId, out cancelledCount);
        }

        if (unit.Team == BattleTeam.Enemy && unit.EnemySpec is not null)
        {
            _defeatedEnemySpecs.Add(unit.EnemySpec);
        }

        EmitLogicEvent(seq => new UnitDefeatedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            unit.UnitId,
            unit.Team,
            attackerUnitId,
            cancelledCount));

        DispatchDirectorHook(new BattleDirectorHookContext(
            this,
            EncounterHook.OnUnitDefeated,
            ActorUnitId: attackerUnitId,
            TargetUnitId: unit.UnitId));
    }

    private void ReleasePendingReservationsForActor(string actorUnitId)
    {
        IReadOnlyList<TurnActionSlot<BattleScheduledAction>> slots = _scheduler.GetSlots();
        for (int i = 0; i < slots.Count; i++)
        {
            TurnActionSlot<BattleScheduledAction> s = slots[i];
            if (s.Status == TurnActionSlotStatus.Pending
                && string.Equals(s.ActorId, actorUnitId, StringComparison.Ordinal)
                && s.Payload.HasSoftReservation
                && s.Payload.Command?.Kind == BattleCommandKind.Item
                && !string.IsNullOrWhiteSpace(s.Payload.Command.ItemId))
            {
                _itemLedger.ReleaseReservation(s.Payload.Command.ItemId);
            }
        }
    }

    private void CancelAllPendingSlots()
    {
        IReadOnlyList<TurnActionSlot<BattleScheduledAction>> slots = _scheduler.GetSlots();
        for (int i = 0; i < slots.Count; i++)
        {
            TurnActionSlot<BattleScheduledAction> s = slots[i];
            if (s.Status == TurnActionSlotStatus.Pending)
            {
                if (s.Payload.HasSoftReservation
                    && s.Payload.Command?.Kind == BattleCommandKind.Item
                    && !string.IsNullOrWhiteSpace(s.Payload.Command.ItemId))
                {
                    _itemLedger.ReleaseReservation(s.Payload.Command.ItemId);
                }

                _scheduler.Cancel(s.SlotId);
            }
        }
    }

    private void SkipActiveSlot(TurnActionSlot<BattleScheduledAction> slot, BattleCommand? command, string reason)
    {
        EmitLogicEvent(seq => new ActionSkippedEvent(
            seq,
            CurrentRound,
            CurrentWaveIndex,
            slot.SlotId,
            slot.ActorId,
            reason,
            command));
        _scheduler.SkipCurrent();
    }

    private BattleCommand ResolveEnemyCommand(BattleUnit enemy)
    {
        if (_hooks?.EnemyDecisionHook is not null)
        {
            BattleCommand? decided = _hooks.EnemyDecisionHook.DecideCommand(this, enemy.UnitId);
            if (decided is not null)
            {
                return decided;
            }
        }

        BattleSnapshotView snapshot = CreateSnapshotView();
        BattleCommand aiCommand = _enemyDecisionProvider.DecideCommand(snapshot, enemy.UnitId, _random);
        if (aiCommand is not null)
        {
            return aiCommand;
        }

        IReadOnlyList<string> aliveParty = GetValidTargetCandidates(BattleTeam.Party, sortByLowestHpRatio: false);
        return aliveParty.Count > 0
            ? BattleCommand.Attack(enemy.UnitId, aliveParty[0])
            : BattleCommand.Defend(enemy.UnitId);
    }

    private AiPolicySpec? ResolveAiPolicyOrNull(string? policyId)
        => !string.IsNullOrWhiteSpace(policyId) && _aiPoliciesById.TryGetValue(policyId, out AiPolicySpec? policy)
            ? policy
            : null;

    private static IReadOnlyDictionary<string, AiPolicySpec> BuildAiPolicyRegistry(
        RpgBattleSetup setup,
        BattleSessionOptions options)
    {
        var map = new Dictionary<string, AiPolicySpec>(StringComparer.Ordinal);

        BattleEncounterSpec? encounter = setup.Encounter;
        if (encounter is not null)
        {
            for (int w = 0; w < encounter.Waves.Count; w++)
            {
                IReadOnlyList<EncounterEnemyPlacementSpec> placements = encounter.Waves[w].Enemies;
                for (int i = 0; i < placements.Count; i++)
                {
                    EncounterEnemyPlacementSpec placement = placements[i];
                    if (placement.Enemy?.DefaultAiPolicy is not null && !string.IsNullOrWhiteSpace(placement.Enemy.DefaultAiPolicy.PolicyId))
                    {
                        map[placement.Enemy.DefaultAiPolicy.PolicyId] = placement.Enemy.DefaultAiPolicy;
                    }

                    if (placement.EffectiveAiPolicy is not null && !string.IsNullOrWhiteSpace(placement.EffectiveAiPolicy.PolicyId))
                    {
                        map[placement.EffectiveAiPolicy.PolicyId] = placement.EffectiveAiPolicy;
                    }
                }
            }
        }

        if (options.EncounterCatalog is not null)
        {
            foreach ((string id, AiPolicySpec policy) in options.EncounterCatalog.AiPolicies)
            {
                if (!string.IsNullOrWhiteSpace(id) && policy is not null)
                {
                    map[id] = policy;
                }
            }
        }

        if (options.AiPolicies is not null)
        {
            foreach ((string id, AiPolicySpec policy) in options.AiPolicies)
            {
                if (!string.IsNullOrWhiteSpace(id) && policy is not null)
                {
                    map[id] = policy;
                }
            }
        }

        return new ReadOnlyDictionary<string, AiPolicySpec>(map);
    }

    private static IReadOnlyDictionary<string, BattleEnemySpec> BuildEnemyRegistry(
        RpgBattleSetup setup,
        BattleSessionOptions options)
    {
        var map = new Dictionary<string, BattleEnemySpec>(StringComparer.Ordinal);

        BattleEncounterSpec? encounter = setup.Encounter;
        if (encounter is not null)
        {
            for (int w = 0; w < encounter.Waves.Count; w++)
            {
                IReadOnlyList<EncounterEnemyPlacementSpec> placements = encounter.Waves[w].Enemies;
                for (int i = 0; i < placements.Count; i++)
                {
                    BattleEnemySpec? enemy = placements[i].Enemy;
                    if (enemy is not null && !string.IsNullOrWhiteSpace(enemy.EnemyId))
                    {
                        map[enemy.EnemyId] = enemy;
                    }
                }
            }
        }

        if (options.EncounterCatalog is not null)
        {
            foreach ((string id, BattleEnemySpec enemy) in options.EncounterCatalog.Enemies)
            {
                if (!string.IsNullOrWhiteSpace(id) && enemy is not null)
                {
                    map[id] = enemy;
                }
            }
        }

        if (options.Enemies is not null)
        {
            foreach ((string id, BattleEnemySpec enemy) in options.Enemies)
            {
                if (!string.IsNullOrWhiteSpace(id) && enemy is not null)
                {
                    map[id] = enemy;
                }
            }
        }

        return new ReadOnlyDictionary<string, BattleEnemySpec>(map);
    }

    private static IReadOnlyDictionary<string, LootPoolSpec> BuildLootPoolRegistry(
        RpgBattleSetup setup,
        BattleSessionOptions options)
    {
        var map = new Dictionary<string, LootPoolSpec>(StringComparer.Ordinal);

        BattleEncounterSpec? encounter = setup.Encounter;
        if (encounter is not null)
        {
            if (encounter.BonusLootPool is not null && !string.IsNullOrWhiteSpace(encounter.BonusLootPool.LootPoolId))
            {
                map[encounter.BonusLootPool.LootPoolId] = encounter.BonusLootPool;
            }

            for (int w = 0; w < encounter.Waves.Count; w++)
            {
                IReadOnlyList<EncounterEnemyPlacementSpec> placements = encounter.Waves[w].Enemies;
                for (int i = 0; i < placements.Count; i++)
                {
                    LootPoolSpec? pool = placements[i].Enemy?.LootPool;
                    if (pool is not null && !string.IsNullOrWhiteSpace(pool.LootPoolId))
                    {
                        map[pool.LootPoolId] = pool;
                    }
                }
            }
        }

        if (options.EncounterCatalog is not null)
        {
            foreach ((string id, LootPoolSpec pool) in options.EncounterCatalog.LootPools)
            {
                if (!string.IsNullOrWhiteSpace(id) && pool is not null)
                {
                    map[id] = pool;
                }
            }
        }

        if (options.LootPools is not null)
        {
            foreach ((string id, LootPoolSpec pool) in options.LootPools)
            {
                if (!string.IsNullOrWhiteSpace(id) && pool is not null)
                {
                    map[id] = pool;
                }
            }
        }

        return new ReadOnlyDictionary<string, LootPoolSpec>(map);
    }

    private static BattleUnitView BuildUnitView(BattleUnit unit)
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

    private void DispatchDirectorHook(BattleDirectorHookContext context)
    {
        _director.DispatchHook(context);
        _hooks?.DirectorHook?.OnHook(context);
    }

    // ----- Initialization Helpers -----

    private void InitializeBattlefieldRuleTags()
    {
        BattleEncounterSpec encounter = _setup.Encounter!;
        for (int i = 0; i < encounter.BattlefieldRuleTags.Count; i++)
        {
            _battlefieldRuleTags.Add(encounter.BattlefieldRuleTags[i]);
        }

        for (int i = 0; i < _setup.AdditionalBattlefieldRuleTags.Count; i++)
        {
            _battlefieldRuleTags.Add(_setup.AdditionalBattlefieldRuleTags[i]);
        }
    }

    private void InitializePartyUnits()
    {
        for (int i = 0; i < _setup.PartyMembers.Count; i++)
        {
            BattlePartyMemberSetup member = _setup.PartyMembers[i];
            AbilitySystemDefinition augmented = AugmentWithDefendEffect(member.AbilitySystemDefinition!);
            var gas = new AbilitySystem(member.UnitId, augmented);
            GasResult restore = gas.RestoreState(member.GasRuntimeStateSnapshot!);
            if (restore.IsFailure)
            {
                throw new InvalidOperationException(
                    $"Failed to restore GAS state for party member '{member.UnitId}': {restore.FailureReason} ({restore.Message}).");
            }

            var unit = new BattleUnit(
                member.UnitId,
                BattleTeam.Party,
                member.FormationSlot,
                member.DisplayNameKey,
                gas);
            _partyUnits.Add(unit);
            _unitsById.Add(unit.UnitId, unit);
        }
    }

    private void SpawnWave(int waveIndex)
    {
        EncounterWaveSpec wave = _setup.Encounter!.Waves[waveIndex];
        var spawnedIds = new List<string>(wave.Enemies.Count);

        for (int i = 0; i < wave.Enemies.Count; i++)
        {
            EncounterEnemyPlacementSpec placement = wave.Enemies[i];
            string unitId = $"enemy_w{waveIndex}_s{placement.SlotIndex}";
            while (_unitsById.ContainsKey(unitId))
            {
                unitId += "_u";
            }

            BattleUnit enemyUnit = CreateEnemyUnit(
                unitId,
                placement.SlotIndex,
                placement.Enemy,
                placement.EffectiveLevel,
                placement.EffectiveAiPolicy);
            _enemyUnits.Add(enemyUnit);
            _unitsById.Add(enemyUnit.UnitId, enemyUnit);
            spawnedIds.Add(enemyUnit.UnitId);
        }

        EmitLogicEvent(seq => new WaveSpawnedEvent(
            seq,
            CurrentRound,
            waveIndex,
            Array.AsReadOnly(spawnedIds.ToArray())));

        if (!string.IsNullOrWhiteSpace(wave.IntroBannerTextKey))
        {
            EmitPresentationEvent((seq, afterLogic) => new ShowBannerTextPresentationEvent(
                seq,
                CurrentRound,
                waveIndex,
                afterLogic,
                wave.IntroBannerTextKey));
        }

        if (!string.IsNullOrWhiteSpace(wave.IntroCueId))
        {
            EmitPresentationEvent((seq, afterLogic) => new PlayCuePresentationEvent(
                seq,
                CurrentRound,
                waveIndex,
                afterLogic,
                wave.IntroCueId,
                TargetUnitId: null));
        }
    }

    private BattleUnit CreateEnemyUnit(
        string unitId,
        int formationSlot,
        BattleEnemySpec enemy,
        int effectiveLevel,
        AiPolicySpec effectiveAiPolicy)
    {
        AbilitySystemDefinition baseDef = ResolveEnemyAbilitySystemDefinition(enemy);
        AbilitySystemDefinition augmented = AugmentWithDefendEffect(baseDef);
        var gas = new AbilitySystem(unitId, augmented);

        int maxHp = BattleFormulas.ScaleStatByEffectiveLevel(enemy.MaxHp, enemy.Level, effectiveLevel);
        int atk = BattleFormulas.ScaleStatByEffectiveLevel(enemy.Atk, enemy.Level, effectiveLevel);
        int mag = BattleFormulas.ScaleStatByEffectiveLevel(enemy.Mag, enemy.Level, effectiveLevel);
        int def = BattleFormulas.ScaleStatByEffectiveLevel(enemy.Def, enemy.Level, effectiveLevel);
        int spd = BattleFormulas.ScaleStatByEffectiveLevel(enemy.Spd, enemy.Level, effectiveLevel);

        using (gas.BeginBatch())
        {
            TrySetBase(gas, BattleAttributeIds.MaxHp, maxHp);
            TrySetBase(gas, BattleAttributeIds.Hp, maxHp);
            TrySetBase(gas, BattleAttributeIds.MaxMp, enemy.MaxMp);
            TrySetBase(gas, BattleAttributeIds.Mp, enemy.MaxMp);
            TrySetBase(gas, BattleAttributeIds.Atk, atk);
            TrySetBase(gas, BattleAttributeIds.Mag, mag);
            TrySetBase(gas, BattleAttributeIds.Def, def);
            TrySetBase(gas, BattleAttributeIds.Spd, spd);
            TrySetBase(gas, BattleAttributeIds.Flee, enemy.Flee);
            TrySetBase(gas, BattleAttributeIds.ResWind, enemy.ResWind);
            TrySetBase(gas, BattleAttributeIds.ResThunder, enemy.ResThunder);
            TrySetBase(gas, BattleAttributeIds.ResWater, enemy.ResWater);
            TrySetBase(gas, BattleAttributeIds.ResFire, enemy.ResFire);
            TrySetBase(gas, BattleAttributeIds.ResEarth, enemy.ResEarth);
            TrySetBase(gas, BattleAttributeIds.ResPoison, enemy.ResPoison);
        }

        if (enemy.AbilityIds.Count > 0)
        {
            var innateSource = new GrantSource(enemy.EnemyId, "EnemyInnate");
            for (int i = 0; i < enemy.AbilityIds.Count; i++)
            {
                string abilityId = enemy.AbilityIds[i];
                if (gas.Registry.ContainsAbility(abilityId))
                {
                    gas.Abilities.GrantAbility(abilityId, innateSource);
                }
            }
        }

        return new BattleUnit(
            unitId,
            BattleTeam.Enemy,
            formationSlot,
            enemy.NameKey,
            gas,
            enemyId: enemy.EnemyId,
            effectiveLevel: effectiveLevel,
            activeAiPolicyId: effectiveAiPolicy.PolicyId,
            enemySpec: enemy);
    }

    private AbilitySystemDefinition ResolveEnemyAbilitySystemDefinition(BattleEnemySpec enemy)
    {
        if (_options.EnemyAbilitySystemDefinition is not null)
        {
            return _options.EnemyAbilitySystemDefinition;
        }

        if (_options.GasCatalog is not null)
        {
            if (!string.IsNullOrWhiteSpace(enemy.AttributeSetId)
                && _options.GasCatalog.AttributeSets.ContainsKey(enemy.AttributeSetId))
            {
                return _options.GasCatalog.CreateAbilitySystemDefinition(enemy.AttributeSetId);
            }

            return _options.GasCatalog.DefaultAbilitySystemDefinition;
        }

        GasDefinitionRegistry fallbackRegistry = _partyUnits.Count > 0
            ? _partyUnits[0].AbilitySystem.Registry
            : GasDefinitionRegistry.Empty;
        return CreateDefault15AttributeSystemDefinition(fallbackRegistry);
    }

    private int ResolveAvailableEnemySlot(int preferredSlot)
    {
        bool IsSlotOccupiedByAliveEnemy(int slot)
        {
            for (int i = 0; i < _enemyUnits.Count; i++)
            {
                if (_enemyUnits[i].IsAlive && _enemyUnits[i].FormationSlot == slot)
                {
                    return true;
                }
            }

            return false;
        }

        if (preferredSlot >= BattleEncounterSpec.MinEnemySlotIndex
            && preferredSlot <= BattleEncounterSpec.MaxEnemySlotIndex
            && !IsSlotOccupiedByAliveEnemy(preferredSlot))
        {
            return preferredSlot;
        }

        for (int s = BattleEncounterSpec.MinEnemySlotIndex; s <= BattleEncounterSpec.MaxEnemySlotIndex; s++)
        {
            if (!IsSlotOccupiedByAliveEnemy(s))
            {
                return s;
            }
        }

        return -1;
    }

    private BattleActionStepResult BuildResult(int? slotId, string? actorId, bool roundEnded, bool waiting)
        => new(Phase, CurrentRound, CurrentWaveIndex, slotId, actorId, roundEnded, waiting, Outcome);

    private static bool HasAliveUnits(List<BattleUnit> units)
    {
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i].IsAlive)
            {
                return true;
            }
        }

        return false;
    }

    private static BattleTeam GetOpposingTeam(BattleTeam team)
        => team == BattleTeam.Party ? BattleTeam.Enemy : BattleTeam.Party;

    private static void TrySetBase(AbilitySystem gas, string attributeId, double value)
    {
        if (gas.Attributes.Contains(attributeId))
        {
            gas.Attributes.SetBaseValue(attributeId, value);
        }
    }

    private static AbilitySystemDefinition AugmentWithDefendEffect(AbilitySystemDefinition source)
    {
        if (source.Registry.ContainsEffect(DefendEffectId))
        {
            return source;
        }

        var effects = new EffectDefinition[source.Registry.Effects.Count + 1];
        for (int i = 0; i < source.Registry.Effects.Count; i++)
        {
            effects[i] = source.Registry.Effects[i];
        }

        effects[^1] = BuiltInDefendEffect;
        var registry = new GasDefinitionRegistry(effects, source.Registry.Abilities);
        return new AbilitySystemDefinition(source.Attributes, source.ClampPolicy, source.MaxReentrancyRounds, registry);
    }

    private static AbilitySystemDefinition CreateDefault15AttributeSystemDefinition(GasDefinitionRegistry registry)
    {
        var attrs = new AttributeSetDefinition(
        [
            new AttributeDefinition(BattleAttributeIds.MaxHp, defaultBaseValue: 100, minValue: 1, maxValue: 9999, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.Hp, defaultBaseValue: 100, minValue: 0, maxAttributeId: BattleAttributeIds.MaxHp, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.MaxMp, defaultBaseValue: 50, minValue: 0, maxValue: 9999, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.Mp, defaultBaseValue: 50, minValue: 0, maxAttributeId: BattleAttributeIds.MaxMp, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.Atk, defaultBaseValue: 20, minValue: 0, maxValue: 9999),
            new AttributeDefinition(BattleAttributeIds.Mag, defaultBaseValue: 10, minValue: 0, maxValue: 9999),
            new AttributeDefinition(BattleAttributeIds.Def, defaultBaseValue: 10, minValue: 0, maxValue: 9999),
            new AttributeDefinition(BattleAttributeIds.Spd, defaultBaseValue: 10, minValue: 0, maxValue: 999),
            new AttributeDefinition(BattleAttributeIds.Flee, defaultBaseValue: 10, minValue: 0, maxValue: 999),
            new AttributeDefinition(BattleAttributeIds.ResWind, defaultBaseValue: 0, minValue: 0, maxValue: 100, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.ResThunder, defaultBaseValue: 0, minValue: 0, maxValue: 100, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.ResWater, defaultBaseValue: 0, minValue: 0, maxValue: 100, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.ResFire, defaultBaseValue: 0, minValue: 0, maxValue: 100, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.ResEarth, defaultBaseValue: 0, minValue: 0, maxValue: 100, clampBaseValue: true),
            new AttributeDefinition(BattleAttributeIds.ResPoison, defaultBaseValue: 0, minValue: 0, maxValue: 100, clampBaseValue: true),
        ]);
        return new AbilitySystemDefinition(attrs, registry: registry);
    }

    private static bool TryClassifyInstantHpEffect(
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

    private static bool TryInspectSelfInstantHeal(
        GasDefinitionRegistry registry,
        AbilityDefinition abilityDef,
        out int baseHeal,
        out string? parameterKey)
    {
        baseHeal = 0;
        parameterKey = null;
        for (int i = 0; i < abilityDef.SelfEffects.Count; i++)
        {
            if (registry.TryGetEffect(abilityDef.SelfEffects[i], out EffectDefinition? eff)
                && TryClassifyInstantHpEffect(eff, out bool isDamage, out int amount, out _, out string? paramKey)
                && !isDamage)
            {
                baseHeal = amount;
                parameterKey = paramKey;
                return true;
            }
        }

        return false;
    }

    private static bool CanApplyInstantEffectToTarget(AbilitySystem targetGas, EffectDefinition effectDef)
    {
        if (effectDef.ApplicationQuery is not null && !effectDef.ApplicationQuery.Matches(targetGas.Tags))
        {
            return false;
        }

        if (effectDef.EffectTags.Count > 0)
        {
            IReadOnlyList<ActiveEffectInstance> effective = targetGas.Effects.GetEffectiveEffects();
            for (int i = 0; i < effective.Count; i++)
            {
                if (targetGas.Registry.TryGetEffect(effective[i].EffectId, out EffectDefinition? activeDef)
                    && activeDef.ImmunityQuery is not null
                    && activeDef.ImmunityQuery.MatchesTags(effectDef.EffectTags))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void ApplyNonHpInstantChanges(AbilitySystem targetGas, EffectDefinition effectDef, GrantSource source)
    {
        for (int i = 0; i < effectDef.InstantChanges.Count; i++)
        {
            EffectBaseValueChange change = effectDef.InstantChanges[i];
            if (string.Equals(change.AttributeId, BattleAttributeIds.Hp, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (change.Magnitude.Kind == EffectMagnitudeKind.Constant
                && targetGas.Attributes.TryGetBaseValue(change.AttributeId, out double curBase))
            {
                double next = change.Operation switch
                {
                    AttributeModifierOp.Add => curBase + change.Magnitude.ConstantValue,
                    AttributeModifierOp.Multiply => curBase * (1.0 + change.Magnitude.ConstantValue),
                    AttributeModifierOp.Override => change.Magnitude.ConstantValue,
                    _ => curBase,
                };
                targetGas.Attributes.SetBaseValue(change.AttributeId, next, source);
            }
        }
    }

    private static bool IsBeneficialTargetEffectList(GasDefinitionRegistry registry, IReadOnlyList<string> effectIds)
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

    private static bool IsBeneficialEffectId(GasDefinitionRegistry registry, string? effectId)
    {
        if (string.IsNullOrWhiteSpace(effectId) || !registry.TryGetEffect(effectId, out EffectDefinition? eff))
        {
            return true;
        }

        return !IsOffensiveEffect(eff);
    }

    private static bool IsOffensiveEffect(EffectDefinition eff)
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

    private static bool IsBeneficialEffect(EffectDefinition eff)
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

    private static void ValidateOptions(BattleSessionOptions options)
    {
        if (options.MaxSlotsPerRound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxSlotsPerRound must be positive.");
        }

        if (options.MaxExtraActionsPerActorPerRound < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxExtraActionsPerActorPerRound cannot be negative.");
        }

        if (options.MaxRounds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxRounds must be positive.");
        }

        if (options.MaxDirectorReentrancyDepth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxDirectorReentrancyDepth must be positive.");
        }
    }

    private static void ValidateSetup(RpgBattleSetup setup, BattleSessionOptions options)
    {
        IReadOnlyList<BattleSetupError> errors = setup.Validate(options.ScriptCatalog);
        if (errors.Count == 0)
        {
            return;
        }

        var blocking = new List<BattleSetupError>();
        for (int i = 0; i < errors.Count; i++)
        {
            BattleSetupError err = errors[i];
            if (options.ScriptCatalog is null && err.Code == BattleSetupErrorCode.BattleScriptCatalogMissing)
            {
                continue;
            }

            blocking.Add(err);
        }

        if (blocking.Count > 0)
        {
            string summary = string.Join("; ", blocking.Select(static e => $"{e.Code}({e.FieldPath})"));
            throw new ArgumentException($"Invalid RpgBattleSetup: {summary}", nameof(setup));
        }
    }

    private sealed record PausedActionState(
        TurnActionSlot<BattleScheduledAction> Slot,
        BattleCommand ResolvedCommand,
        BattlePendingExternalDecision PendingDecision);
}
