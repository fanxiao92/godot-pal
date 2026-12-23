using Microsoft.Extensions.Logging;
using Pal.Core.State;
using Pal.Core.Events;
using Pal.Core.Dialogue;
using Pal.Core.Audio;

namespace Pal.Core.Battle;

/// <summary>The setup-only battle entry. Commands, choices and optional presentation receipts are its only subsequent inputs.</summary>
internal sealed class BattleExecution
{
    private readonly BattleSetup setup;
    private readonly BattleFixedData data;
    private readonly OriginalBattleRandom random;
    private readonly RoleLiveState roles;
    private readonly BattleEquipmentState equipment;
    private readonly InventoryLiveState? inventory;
    private readonly CashLiveState? cash;
    private readonly BattleMagicTable magics;
    private readonly PartyPoisonState poisons;
    private readonly IReadOnlyDictionary<int, int> fixedPoisonLevels;
    private readonly Dictionary<(int ObjectId, int SlotIndex), int> objectScripts;
    private readonly ClassicBattleLifecycleSession lifecycle;
    private readonly List<BattleEvent> events = new();
    private readonly List<BattleScriptOutcome> scriptOutcomes = new();
    private readonly int acknowledged;
    private readonly bool enablePresentationPauses;
    private readonly IReadOnlyDictionary<int, bool> choiceDecisions;
    private readonly bool captureEventStates;
    private readonly int? autoContinueUntilRound;
    private readonly IReadOnlySet<int>? autoAttackCancellations;
    private ClassicBattleView? beforePoison;
    private int pauseCount;
    private int caller, lastCaller;
    private readonly BattleScriptState scriptState;
    private readonly BattleScriptContext scriptContext;

    internal BattleExecution(BattleSetup setup, BattleDataRepository repository, int acknowledged = 0,
        bool enablePresentationPauses = false, IReadOnlyDictionary<int, bool>? choiceDecisions = null,
        bool captureEventStates = true, int? autoContinueUntilRound = null, ILoggerFactory? loggerFactory = null,
        IReadOnlySet<int>? autoAttackCancellations = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(repository);
        // BattleSession owns the detached, validated BattleSetup snapshot; BattleExecution never mutates it.
        this.setup = setup;
        this.acknowledged = acknowledged;
        this.autoAttackCancellations = autoAttackCancellations;
        this.enablePresentationPauses = enablePresentationPauses;
        this.choiceDecisions = choiceDecisions ?? new Dictionary<int, bool>();
        this.captureEventStates = captureEventStates;
        this.autoContinueUntilRound = autoContinueUntilRound;
        data = repository.Resolve(this.setup.DataVersion);
        var state = this.setup.State;
        caller = state.Script.Caller;
        lastCaller = state.Script.LastCaller;
        var combatRoles = this.setup.CombatRoleIds.Count == 0 ? state.PartyRoleIds : this.setup.CombatRoleIds;
        if (combatRoles.Count is < 1 or > 3 || combatRoles.Distinct().Count() != combatRoles.Count
            || !state.PartyRoleIds.Contains(state.LeaderRoleId))
            throw new InvalidDataException("Battle setup requires one to three distinct participants and their leader.");
        roles = new(state.Roles);
        equipment = BattleEquipmentState.FromSnapshot(state.Equipment);
        inventory = state.Inventory is null ? null : new(state.Inventory);
        cash = state.Cash is uint balance ? new(balance) : null;
        scriptContext = new(state);
        scriptState = scriptContext.State;
        objectScripts = scriptState.ObjectScripts;
        magics = data.Content.CreateMagicTable();
        foreach (var damage in state.MagicDamage) magics.GetOrCreate(damage.MagicNumber).BaseDamage = damage.BaseDamage;
        var poisonByRole = state.Poisons.ToDictionary(row => row.RoleId);
        fixedPoisonLevels = data.Objects?.ExtractPoisonLevels() ?? new Dictionary<int, int>();
        var poisonLevels = fixedPoisonLevels.ToDictionary(p => p.Key, p => p.Value);
        foreach (var level in state.PoisonLevels) poisonLevels[level.PoisonId] = level.Level;
        poisons = new(state.PartyRoleIds, state.PartyRoleIds.Select(id => poisonByRole[id].Slots).ToArray(), poisonLevels);
        random = OriginalBattleRandom.FromState(this.setup.RandomState);
        lifecycle = new(combatRoles.Select(id => roles.Roles[id]).ToArray(),
            combatRoles.Select(ProjectPlayer).ToArray(),
            data.Content.Enemies(this.setup.Configuration.EnemyTeamId).Select(ProjectEnemy).ToArray(),
            data.Content.GrowthForParty(combatRoles),
            random, equipment, runEnemyBattleEndScripts: true, isBossBattle: this.setup.Configuration.IsBoss,
            readRoleHookScript: ReadRoleHookScript, cashLiveState: cash, enableCombatScripts: true,
            runEnemyScript: (combat, address, slot) => RunScript(address, slot, combat).NextEntry,
            boundEquipmentBattleSpriteIds: data.Content.BoundEquipmentBattleSpriteIds,
            loggerFactory: loggerFactory);
        lifecycle.BindMagicContext(data.Objects, magics, data.BattlefieldMagicEffects);
        lifecycle.BindPoisonContext(poisons, RunPoisonScript, RunPoisonScript);
        lifecycle.BindCommandContext(inventory,
            (address, scriptCaller) => RunScript(address, scriptCaller, lifecycle.ActiveCombat!),
            (objectId, slot, entry) => objectScripts[(objectId, slot)] = entry,
            objectScriptOverrides: objectScripts, roleLiveState: roles);
        lifecycle.UseSetupObjectScriptEntries();
        roles.ScriptRoleChanged += lifecycle.ApplySetupScriptRoleChange;
        lifecycle.EnableRoundBoundaryCheckpoints();
        if (state.Script.AutoBattle) lifecycle.EnableStoryAutoBattle();
        roles.MergeSettledRoles(lifecycle.Current.Roles.Values.ToArray());
        Record("started");
    }

    internal void RunOpeningScripts()
    {
        if (!lifecycle.RunOpeningScripts()) return;
        roles.MergeSettledRoles(lifecycle.Current.Roles.Values.ToArray());
        Record("openingCompleted");
        CompleteBattleIfReady();
    }

    private ClassicBattlePlayer ProjectPlayer(int roleId)
    {
        var fixedPlayer = data.Content.SettledPlayers(roles.Roles, setup.UseCurrentEquipment,
            [roleId]).Single();
        var role = roles.Roles[roleId];
        if (!data.Content.IsFullRoster)
            return fixedPlayer;
        return fixedPlayer with
        {
            Hp = role.Hp, MaxHp = role.MaxHp, Mp = role.Mp, MaxMp = role.MaxMp,
            Attack = role.Attack, MagicPower = role.MagicPower, Defense = role.Defense,
            Dexterity = role.Dexterity, FleeRate = role.FleeRate, Equipment = role.Equipment,
            Statuses = role.Statuses, Magics = role.Magics, AttackAll = role.AttackAll != 0,
            CooperativeMagic = role.CooperativeMagic, CoveredByRoleId = role.CoveredByRoleId,
            PoisonResistance = role.PoisonResistance, ElementalResistance = role.ElementalResistance,
            NameObjectId = fixedPlayer.NameObjectId is null ? null : (role.NameWord > 0 ? role.NameWord : fixedPlayer.NameObjectId)
        };
    }

    private ClassicBattleEnemy ProjectEnemy(ClassicBattleEnemy enemy)
    {
        if (enemy.IsEmpty) return enemy;
        int objectId = enemy.ObjectId;
        int Entry(int slot, int fallback) => objectScripts.GetValueOrDefault((objectId, slot),
            data.Objects?.GetEnemy(objectId) is not null ? data.Objects.GetScriptSlot(objectId, slot) : fallback);
        return enemy with
        {
            TurnStartScript = Entry(0, enemy.TurnStartScript),
            BattleEndScript = Entry(1, enemy.BattleEndScript),
            ReadyScript = Entry(2, enemy.ReadyScript)
        };
    }

    private int ReadRoleHookScript(ClassicBattlePlayer player, ClassicBattleHookKind kind)
    {
        int slot = kind == ClassicBattleHookKind.FriendDeath ? 0 : 1;
        int fallback = kind == ClassicBattleHookKind.FriendDeath ? player.FriendDeathScript : player.DyingScript;
        if (player.NameObjectId is null) return fallback;
        int roleName = roles.Roles[player.RoleId].NameWord;
        int name = roleName > 0 ? roleName : player.NameObjectId.Value;
        return objectScripts.GetValueOrDefault((name, slot),
            data.Objects?.GetPlayer(name) is not null ? data.Objects.GetScriptSlot(name, slot) : fallback);
    }

    public BattleResult? Result { get; private set; }
    internal ClassicBattleVictorySettlement? Settlement => lifecycle.VictorySettlement;
    internal BattleMagicVisualSpec? ProjectMagicVisual(int objectId) => data.Objects is { } objects
        ? BattleMagicVisualProjector.Project(objectId, objects, magics) : null;
    public BattlePause? PendingPause { get; private set; }
    internal bool PlayerAutoAttack => lifecycle.ActiveCombat?.PlayerAutoAttack == true;
    public ClassicBattleView Current => lifecycle.Current.Combat;
    public BattleStateSnapshot State => CaptureState();
    internal uint RandomState => random.CurrentState;
    internal string EventHash => Result?.EventHash ?? (captureEventStates ? ComputeEventHash() : "");
    public IReadOnlyList<BattleEvent> Events => events.AsReadOnly();
    public BattleCommandCatalog QueryCommands(int partyIndex) =>
        PendingPause is null && Result is null ? lifecycle.QueryCommands(partyIndex) : BattleCommandCatalog.Empty;
    public bool CanCooperate(int partyIndex) =>
        PendingPause is null && Result is null && lifecycle.CanCooperate(partyIndex);
    public BattleDirectIntentCatalog QueryDirectIntent(int partyIndex) =>
        PendingPause is null && Result is null
            ? lifecycle.QueryDirectIntent(partyIndex)
            : BattleDirectIntentCatalog.Empty with { IsAutoBattle = Current.AutoBattle };

    internal bool Accept(BattleInput input)
    {
        switch (input.Kind)
        {
            case "attack": lifecycle.SelectPlayerCommand(new(BattleCommandKind.Attack, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "magic": lifecycle.SelectPlayerCommand(new(BattleCommandKind.Magic, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "defend": lifecycle.SelectPlayerCommand(new(BattleCommandKind.Defend, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "attackAll": lifecycle.SelectPlayerCommand(new(BattleCommandKind.AttackAll, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "flee": lifecycle.SelectPlayerCommand(new(BattleCommandKind.Flee, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "cooperative": lifecycle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "item": lifecycle.SelectPlayerCommand(new(BattleCommandKind.UseItem, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "throw": lifecycle.SelectPlayerCommand(new(BattleCommandKind.ThrowItem, input.PartyIndex, input.Target, input.ObjectId)); return true;
            case "auto": lifecycle.SelectAutoBattle(); return true;
            case "manual": lifecycle.DisableAutoBattle(); return true;
            case "cancel": return lifecycle.CancelSelection();
            case "advance": return Advance();
            default: throw new InvalidDataException("Unknown battle command.");
        }
    }

    public bool Advance()
    {
        if (Result is not null) return false;
        try
        {
            if (!lifecycle.ResolveNextAction()) return false;
        }
        finally { beforePoison = null; }
        roles.MergeSettledRoles(lifecycle.Current.Roles.Values.ToArray());
        Record("action");
        while (lifecycle.Current.Combat.PendingRoleHook is { } hook)
        {
            if (enablePresentationPauses)
                Pause(BattlePauseKinds.RoleHook, hook.ScriptAddress, scriptCaller: hook.RoleId);
            var trigger = CreateScript(lifecycle.ActiveCombat!, withLifecycle: true);
            trigger.StartBattleHook();
            ResumeScript(trigger, owned: true);
            scriptOutcomes.Add(new(scriptOutcomes.Count + 1, hook.ScriptAddress, hook.RoleId,
                trigger.LastBattleOwnedReturnEntry, trigger.ScriptSuccess, "roleHook"));
            roles.MergeSettledRoles(lifecycle.Current.Roles.Values.ToArray());
            Record("roleHookCompleted");
        }
        if (lifecycle.HasPendingNextRound)
        {
            Pause(BattlePauseKinds.RoundBoundary, 0);
            if (autoAttackCancellations?.Contains(pauseCount) == true) lifecycle.DisableAutoBattle();
            lifecycle.ContinueNextRound();
            roles.MergeSettledRoles(lifecycle.Current.Roles.Values.ToArray());
            Record("roundContinued");
        }
        CompleteBattleIfReady();
        return true;
    }

    private void CompleteBattleIfReady()
    {
        while (lifecycle.PendingBattleEndScript is { } endScript)
        {
            roles.MergeSettledRoles(lifecycle.Current.Roles.Values.ToArray());
            if (enablePresentationPauses)
                Pause(BattlePauseKinds.BattleEnd, endScript.ScriptAddress, scriptCaller: endScript.EnemySlot);
            var trigger = CreateScript(lifecycle.ActiveCombat!, withLifecycle: true);
            trigger.StartBattleEndScript();
            ResumeScript(trigger, owned: true);
            scriptOutcomes.Add(new(scriptOutcomes.Count + 1, endScript.ScriptAddress, endScript.EnemySlot,
                null, trigger.ScriptSuccess, "battleEnd"));
            Record("battleEndCompleted");
        }
        if (lifecycle.Completion is { } completion)
        {
            roles.MergeSettledRoles(lifecycle.Current.Roles.Values.ToArray());
            var configuration = setup.Configuration;
            int branch = completion.Outcome switch
            {
                ClassicBattlePhase.Lost => configuration.LossAddress ?? configuration.NextAddress,
                ClassicBattlePhase.Escaped => configuration.FleeAddress ?? configuration.NextAddress,
                _ => configuration.NextAddress
            };
            var frozenEvents = Array.AsReadOnly(events.ToArray());
            Result = new(completion.Outcome, Current.ScriptBattleResult, branch, CaptureState(), random.CurrentState,
                completion.ExperienceGranted, completion.CashGranted, lifecycle.VictorySettlement,
                frozenEvents, captureEventStates ? ComputeEventHash() : "")
                { ScriptOutcomes = Array.AsReadOnly(scriptOutcomes.ToArray()) };
        }
    }

    private TriggerScriptSession CreateScript(ClassicBattleSession? combat, bool withLifecycle = false, int? inheritedColor = null)
    {
        if (data.Scripts is null)
            throw new InvalidDataException("Battle data version has no executable script package.");
        var language = data.Language ?? new DialogueLanguagePackage("zh-Hans", []);
        var trigger = TriggerScriptSession.ForBattleScript(data.Scripts, language, data.Content, random,
            roles, scriptContext, caller, lastCaller, withLifecycle ? lifecycle : null, combat,
            cash, inventory, equipment, poisons, data.Objects, data.StoreZeroItems, inheritedColor);
        trigger.MagicTable = magics;
        trigger.EnemyTemplates = data.EnemyTemplates;
        trigger.BattlefieldMagicEffects = data.BattlefieldMagicEffects;
        trigger.SetupNestedRunner = (entry, owner, battle) => RunScript(entry, owner, battle, trigger.Context.Color);
        trigger.SetupEquipmentReplayer = ReplayEquipments;
        trigger.SetupInstructionObserved = (source, op) =>
        {
            caller = trigger.Caller;
            lastCaller = trigger.LastCaller;
            if (withLifecycle) scriptState.CaptureOwnedGlobals(trigger);
            var cmd = data.Scripts.CommandAt(source.Position.SourceAddress);
            if (op is "setDialog" or "restoreScreen")
                scriptState.RecordWorldEffect(cmd, trigger.Caller);
            if (!captureEventStates) return;
            var instruction = new BattleScriptEffect(events.Count + 1, source.Position.SourceAddress, op,
                BattleSetupJson.Canonical(data.Scripts.GetCommandContent(source.Position.SourceAddress)))
            {
                Audio = ScriptAudioIntent.FromCommand(cmd),
                Visual = BattleVisualIntent.FromCommand(cmd, trigger.Context.PlayingRng)
            };
            events.Add(new(events.Count + 1, "script", Current, CaptureState(),
                Array.AsReadOnly(lifecycle.DrainSfxEvents().ToArray()), Script: instruction));
        };
        return trigger;
    }

    private (int NextEntry, bool Success) RunScript(int address, int scriptCaller, ClassicBattleSession? combat, int? inheritedColor = null)
    {
        if (address == 0) return (0, true);
        var trigger = CreateScript(combat, inheritedColor: inheritedColor);
        if (combat is null) trigger.StartAtAddress(address, scriptCaller);
        else trigger.RunBattleScript(address, scriptCaller, combat);
        ResumeScript(trigger);
        scriptOutcomes.Add(new(scriptOutcomes.Count + 1, address, trigger.Caller,
            trigger.ReturnEntry, trigger.ScriptSuccess, "combat"));
        return (trigger.ReturnEntry, trigger.ScriptSuccess);
    }

    private int RunPoisonScript(int address, int target)
    {
        var combat = lifecycle.ActiveCombat!;
        if (enablePresentationPauses && beforePoison is null && combat.Current.LastAction is { } strike
            && !ReferenceEquals(strike, events.LastOrDefault(e => e.Kind == "action")?.Combat.LastAction))
            beforePoison = combat.CaptureCombatView();
        return RunScript(address, target, combat).NextEntry;
    }

    private void ReplayEquipments()
    {
        if (data.Objects is null) return;
        TriggerScriptSession.UpdateSetupEquipments(roles, equipment,
            item => data.Objects.GetScriptSlot(item, 1, objectScripts),
            (entry, role) => RunScript(entry, role, null).NextEntry,
            (item, entry) => objectScripts[(item, 1)] = entry);
    }

    private void ResumeScript(TriggerScriptSession trigger, bool owned = false)
    {
        while (true)
        {
            caller = trigger.Caller;
            lastCaller = trigger.LastCaller;
            if (owned) scriptState.CaptureOwnedGlobals(trigger);
            if (trigger.Phase is TriggerScriptPhase.Completed or TriggerScriptPhase.WaitingForBattle) return;
            if (trigger.PendingConfirm is { } confirm)
            {
                bool confirmed = PauseChoice(confirm);
                trigger.AcknowledgeConfirm(confirm.Id, confirmed);
            }
            else if (trigger.PendingSceneWait is { } wait)
            {
                // Exploration waitUpdate (0x0009): record as WorldEffect and continue immediately.
                var cmd = data.Scripts!.CommandAt(wait.Position.SourceAddress);
                scriptState.RecordWorldEffect(cmd, trigger.Caller);
                while (wait.FramesRemaining > 0)
                    trigger.AcknowledgeSceneWait(wait.Id);
            }
            else if (trigger.PendingTransition is { } transition)
            {
                if (enablePresentationPauses)
                {
                    Pause(transition.Kind, transition.Position.SourceAddress, transition.MagicCastSegment,
                        transition: new(transition.Kind, transition.Parameter, transition.ScreenTransition,
                            transition.RngPlayback, transition.RestoreRngBackup));
                }
                trigger.AcknowledgeTransition(transition.Id);
            }
            else if (trigger.PendingDisplay is { } display)
            {
                if (enablePresentationPauses)
                {
                    Pause(BattlePauseKinds.Display, display.MessageReferences[0].Position.SourceAddress,
                        dialogue: new(display.Context, display.Content));
                }
                while (display.Display.Current.Phase != DialogueDisplayPhase.Completed)
                    display.Display.Update(1000, advancePressed: true, acceleratePressed: true);
                trigger.AcknowledgeDisplay(display.Id);
            }
            else throw new InvalidDataException($"Battle script requires unsupported receipt {trigger.Phase}.");
        }
    }

    private bool PauseChoice(TriggerConfirmRequest confirm)
    {
        int seq = ++pauseCount;
        var pause = new BattlePause(seq, BattlePauseKinds.Choice, confirm.Position.SourceAddress,
            Caller: caller, Choice: new(confirm.Position.SourceAddress, confirm.YesAddress, confirm.NoAddress));
        events.Add(new(events.Count + 1, "pause", Current, captureEventStates ? CaptureState() : setup.State,
            Array.AsReadOnly(lifecycle.DrainSfxEvents().ToArray()), pause));
        if (choiceDecisions.TryGetValue(seq, out bool decision)) return decision;
        PendingPause = pause;
        throw new BattleSuspendedException();
    }

    private void Pause(string kind, int address, BattleMagicCastSegmentSpec? segment = null,
        BattleDialoguePresentation? dialogue = null, BattleTransitionPresentation? transition = null,
        int? scriptCaller = null)
    {
        var pause = new BattlePause(++pauseCount, kind, address, segment, dialogue, transition, scriptCaller ?? caller);
        // Only Display can preview the unrecorded last strike. State stays at the actual
        // pause; the canonical action (and its hash) still includes the poison tick.
        var shown = dialogue is not null && beforePoison is not null ? beforePoison : Current;
        events.Add(new(events.Count + 1, "pause", shown, captureEventStates ? CaptureState() : setup.State,
            Array.Empty<BattleSfxEvent>(), pause));
        bool canAutoContinue = autoContinueUntilRound is int maxRound
            && (kind != BattlePauseKinds.RoundBoundary || Current.Round < maxRound);
        if (canAutoContinue || pauseCount <= acknowledged) return;
        PendingPause = pause;
        throw new BattleSuspendedException();
    }

    private string ComputeEventHash() => BattleSetupJson.Hash(events
        .Where(e => e.Kind != "pause" || e.Pause?.Category is BattlePauseCategory.Choice or BattlePauseCategory.RoundBoundary)
        .Select((e, i) => e with
        {
            Sequence = i + 1,
            Pause = e.Pause is null ? null : e.Pause with { Sequence = i + 1 },
            Script = e.Script is null ? null : e.Script with { Sequence = i + 1 }
        })
        .ToArray());

    private BattleStateSnapshot CaptureState() => new(
        Array.AsReadOnly(scriptState.PartyRoles.ToArray()), scriptState.LeaderRoleId,
        Array.AsReadOnly(roles.Roles.Values.OrderBy(r => r.RoleId).Select(BattleRoleSnapshotHelper.Freeze).ToArray()),
        equipment.Capture(), Array.AsReadOnly(poisons.PartyRoleIds.Select(id =>
            new BattlePoisonRow(id, Array.AsReadOnly(poisons.Slots(id).ToArray()))).ToArray()),
        inventory is null ? null : Array.AsReadOnly(inventory.Slots.Where(slot => slot.ItemId != 0).ToArray()),
        cash?.Cash, Array.AsReadOnly(objectScripts.OrderBy(x => x.Key.ObjectId).ThenBy(x => x.Key.SlotIndex)
            .Select(x => new BattleObjectScript(x.Key.ObjectId, x.Key.SlotIndex, x.Value)).ToArray()),
        Array.AsReadOnly(magics.CaptureRecords().Select(m => new BattleMagicDamage(m.MagicNumber, m.BaseDamage)).ToArray()),
        scriptState.Capture(caller, lastCaller))
    {
        ScriptEffects = scriptState.Effects,
        WorldEffects = scriptState.WorldEffects,
        ExternalConditions = scriptState.CaptureExternalConditions(),
        PoisonLevels = Array.AsReadOnly(poisons.CaptureLevels(fixedPoisonLevels).OrderBy(p => p.Key)
            .Select(p => new BattlePoisonLevel(p.Key, p.Value)).ToArray())
    };

    private void Record(string kind) => events.Add(new(events.Count + 1, kind, Current, captureEventStates ? CaptureState() : setup.State,
        Array.AsReadOnly(lifecycle.DrainSfxEvents().ToArray()))
    {
        RawActionDamage = Current.LastAction?.Attacker == ClassicBattleSide.Enemy ? lifecycle.LastEnemyStrikeRawDamage : 0
    });
}
