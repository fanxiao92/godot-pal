using Pal.Core.Battle;
using Pal.Core.State;
using Pal.Core.Dialogue;

namespace Pal.Core.Events;

public sealed partial class TriggerScriptSession
{
    private Guid? _mergedBattleRequestId;

    /// <summary>Constructs a script invocation over already-owned battle rules. This does not
    /// start a battle or bind a world; nested invocations share the explicit script value domain.</summary>
    public static TriggerScriptSession ForBattleScript(TriggerEventCollection events, DialogueLanguagePackage language,
        TriggerBattleContent content, IBattleRandom random, RoleLiveState roles, BattleScriptContext context,
        int caller, int lastCaller, ClassicBattleLifecycleSession? lifecycle = null, ClassicBattleSession? combat = null,
        CashLiveState? cash = null, InventoryLiveState? inventory = null, BattleEquipmentState? equipment = null,
        PartyPoisonState? poisons = null, RuntimeObjectUnionTable? objects = null, IReadOnlyList<int>? storeZeroItems = null,
        int? inheritedColor = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var trigger = ForSharedRoles(events, language, content, random, roles,
            inheritedColor: inheritedColor ?? DialogueTextTokenizer.DefaultColor,
            cashLiveState: cash, inventoryLiveState: inventory, equipmentState: equipment,
            partyPoisons: poisons, objectTable: objects, storeZeroItems: storeZeroItems);
        trigger.BindBattle(combat ?? lifecycle?.ActiveCombat);
        trigger.BindSetupInvocation(caller, lastCaller, lifecycle, context.State);
        if (lifecycle is not null) trigger.SetupRoleHookReceipt = lifecycle.AcknowledgeSetupRoleHook;
        return trigger;
    }

    /// <summary>Optional read-only observation at the startBattle boundary, before battle construction draws entropy.</summary>
    public event Action<TriggerScriptSession, BattleConfiguration>? BattleStarting;
    /// <summary>The formal session has accepted this exact value input and immutable version package.</summary>
    public event Action<TriggerBattleRequest>? BattleStarted;

    /// <summary>Reads only the minimal battle-domain owners and statically required external conditions
    /// without advancing scripts, drawing entropy or changing the world.</summary>
    public BattleSetup CaptureBattleSetup(string dataVersion, BattleConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(dataVersion)) throw new ArgumentException("A fixed data version is required.", nameof(dataVersion));
        if (_battleContent is null || _battleRandom is not OriginalBattleRandom random || BattleRoles is null)
            throw new InvalidOperationException("Battle setup capture requires battle content and original random state.");
        var world = _world;
        var roles = _roleLiveState ?? new RoleLiveState(BattleRoles.Values.ToArray());
        var party = world?.PartyRoles ?? PartyPoisons?.PartyRoleIds
            ?? _battleContent.Players.Select(player => player.RoleId).ToArray();
        var equipment = EquipmentState ?? BattleEquipmentState.Initialize(_battleContent);
        var poisons = PartyPoisons ?? new PartyPoisonState(party, party.Select(_ =>
            (IReadOnlyList<PoisonSlot>)Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray()).ToArray(),
            ObjectTable?.ExtractPoisonLevels() ?? new Dictionary<int, int>());
        if (!party.SequenceEqual(poisons.PartyRoleIds))
            throw new InvalidOperationException("Battle setup capture requires matching world and poison party owners.");

        var roleSnapshots = roles.Roles.Values.OrderBy(r => r.RoleId).ToArray();
        var poisonRows = poisons.PartyRoleIds.Select(id => new BattlePoisonRow(id, poisons.Slots(id).ToArray())).ToArray();
        var inventorySlots = InventoryLiveState?.Slots.Where(slot => slot.ItemId != 0).ToArray();

        var deps = BattleWorldDependencyAnalyzer.Analyze(
            _events, _battleContent, configuration, ObjectTable, EnemyTemplates, world?.ObjectScripts,
            roleSnapshots, party, inventorySlots, poisonRows, StoreZeroItems,
            world?.EffectiveSceneId ?? 0, Caller, _lastCaller,
            world is null ? null : world.GetSceneOnTeleport);

        var script = new BattleScriptSnapshot(
            world?.EffectiveSceneId ?? 0,
            world?.CollectValue ?? 0,
            world?.AutoBattle ?? false,
            Caller,
            _lastCaller)
        {
            Battlefield = world?.Battlefield ?? configuration.Battlefield,
            ScriptSuccess = ScriptSuccess
        };

        BattleExternalConditions? external = null;
        if (world is not null && deps.HasExternalConditions)
        {
            var objectStates = deps.ObjectStateIds.Order()
                .Select(id => world.Find(id))
                .Where(obj => obj is not null)
                .Select(obj => new BattleExternalObjectState(obj!.Id, obj.State))
                .ToArray();
            var sceneTeleports = deps.TeleportSceneIds.Order()
                .Select(sceneId => new BattleSceneTeleport(sceneId, world.GetSceneOnTeleport(sceneId)))
                .Where(row => row.OnTeleport != 0)
                .ToArray();
            var idleCounts = deps.IdleCounterObjectIds.Order()
                .Select(id => world.Find(id))
                .Where(obj => obj is not null)
                .Select(obj => new BattleIdleCounter(obj!.Id, obj.TriggerIdleCount))
                .ToArray();
            if (objectStates.Length > 0 || sceneTeleports.Length > 0 || idleCounts.Length > 0)
                external = new BattleExternalConditions
                {
                    ObjectStates = objectStates,
                    SceneTeleports = sceneTeleports,
                    TriggerIdleCounts = idleCounts
                };
        }

        var exportedObjectScripts = (world?.ObjectScripts ?? new Dictionary<(int ObjectId, int SlotIndex), int>())
            .Where(p => ObjectTable is null || deps.RelevantObjectScripts.Contains(p.Key))
            .OrderBy(p => p.Key.ObjectId).ThenBy(p => p.Key.SlotIndex)
            .Select(p => new BattleObjectScript(p.Key.ObjectId, p.Key.SlotIndex, p.Value)).ToArray();

        var state = new BattleStateSnapshot(party.ToArray(), party[0],
            roleSnapshots, equipment.Capture(), poisonRows,
            inventorySlots, CashLiveState?.Cash,
            exportedObjectScripts,
            MagicTable?.CaptureRecords().Select(m => new BattleMagicDamage(m.MagicNumber, m.BaseDamage)).ToArray() ?? [],
            script)
        {
            PoisonLevels = poisons.CaptureLevels(ObjectTable?.ExtractPoisonLevels()).OrderBy(p => p.Key)
                .Select(p => new BattlePoisonLevel(p.Key, p.Value)).ToArray(),
            ExternalConditions = external
        };

        return BattleSetupJson.Deserialize(BattleSetupJson.Serialize(new(1, dataVersion, configuration, random.CurrentState, state)
        {
            CombatRoleIds = _battleContent.IsFullRoster ? [] : _battleContent.Players.Select(player => player.RoleId).ToArray(),
            UseCurrentEquipment = EquipmentState is not null
        }));
    }

    private void MergeBattleResult(TriggerBattleRequest request, BattleResult result)
    {
        // Validate all candidate owners and the world effects before publishing any live value.
        var state = result.State;
        var candidateRoles = new RoleLiveState(state.Roles);
        if (_roleLiveState is { } liveRoles && !candidateRoles.Roles.Keys.Order().SequenceEqual(liveRoles.Roles.Keys.Order()))
            throw new InvalidDataException("Battle result must contain the complete original live role domain.");
        var candidateEquipment = BattleEquipmentState.FromSnapshot(state.Equipment);
        var candidateInventory = state.Inventory is null ? null : new InventoryLiveState(state.Inventory);
        if ((InventoryLiveState is null) != (candidateInventory is null) || (CashLiveState is null) != (state.Cash is null))
            throw new InvalidDataException("Battle result changed the owner's optional cash or inventory capability.");
        var levels = ObjectTable?.ExtractPoisonLevels().ToDictionary(pair => pair.Key, pair => pair.Value)
            ?? new Dictionary<int, int>();
        foreach (var row in state.PoisonLevels) levels[row.PoisonId] = row.Level;
        var poisonRows = state.Poisons.ToDictionary(row => row.RoleId, row => row.Slots);
        var candidatePoisons = new PartyPoisonState(state.PartyRoleIds,
            state.PartyRoleIds.Select(id => poisonRows[id]).ToArray(), levels);
        _world?.CreateIsolatedCopy().ApplyBattleResult(result, _events, notify: false);
        if (_battleRandom is not OriginalBattleRandom random)
            throw new InvalidOperationException("Battle result requires the original shared random stream.");
        _ = random.CurrentState;

        // Every candidate has passed validation. Consume before any owner is written or any
        // observer runs, so a callback cannot commit this same request again.
        _mergedBattleRequestId = request.Id;

        _world?.ApplyBattleResult(result, _events, notify: false);
        if (_roleLiveState is not null) _roleLiveState.MergeSettledRoles(candidateRoles.Roles.Values.ToArray());
        else _battleRoles = candidateRoles.Roles;
        EquipmentState?.RestoreFrom(candidateEquipment);
        if (candidateInventory is not null) InventoryLiveState!.RestoreFrom(candidateInventory);
        if (state.Cash is uint balance) CashLiveState!.RestoreBalance(balance);
        PartyPoisons?.RestoreFrom(candidatePoisons);
        if (MagicTable is { } magics)
            foreach (var row in state.MagicDamage) magics.GetOrCreate(row.MagicNumber).BaseDamage = row.BaseDamage;
        random.RestoreState(result.RandomState);
        _lastCaller = state.Script.LastCaller;
        ScriptSuccess = state.Script.ScriptSuccess;
        ReplayTriggerGlobalsFromWorldEffects(state.WorldEffects);
        _world?.PublishWorldChanged();
    }

    private void ReplayTriggerGlobalsFromWorldEffects(IReadOnlyList<BattleWorldEffect> worldEffects)
    {
        foreach (var effect in worldEffects)
        {
            if (effect.ScriptAddress < 0 || effect.ScriptAddress >= _events.InstructionCount) continue;
            var cmd = _events.CommandAt(effect.ScriptAddress);
            switch (effect.Op)
            {
                case "setDialog" when cmd.Box is "upper" or "lower":
                    Context = Context with
                    {
                        Box = cmd.Box,
                        PortraitId = cmd.PortraitId,
                        Color = cmd.Color == 0 ? Context.Color : cmd.Color,
                        PlayingRng = Context.PlayingRng || cmd.RngWord != 0
                    };
                    break;
                case "setDialog" when cmd.Box is "centerWindow" or "center":
                    Context = Context with
                    {
                        Box = cmd.Box,
                        PortraitId = 0,
                        Color = cmd.Color == 0 ? Context.Color : cmd.Color,
                        PlayingRng = Context.PlayingRng || (cmd.Box == "center" && cmd.RngWord != 0)
                    };
                    break;
                case "restoreScreen":
                    Context = Context with { Box = "upper", PortraitId = 0, DelayMilliseconds = 24 };
                    ScreenRestoreCount++;
                    break;
                case "setMusic":
                    Music = new(cmd.MusicId, cmd.MusicMode);
                    break;
                case "stopMusic":
                    Music = new(0, 0);
                    break;
                case "playCdMusic":
                    Music = new(cmd.MusicId, 0);
                    break;
                case "fadeToRed":
                    FadedToRed = true;
                    break;
            }
        }
    }
}
