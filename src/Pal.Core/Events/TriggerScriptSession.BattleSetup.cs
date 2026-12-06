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
            inheritedColor: inheritedColor ?? context.State.DialogueContext.Color,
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
    /// <summary>The actual host update owner binds this before starting the trigger call.</summary>
    public BattleScriptUpdatePolicy BattleScriptUpdates { get; set; }

    /// <summary>Reads the current owners without advancing scripts, drawing entropy or changing the world.</summary>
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
        var script = world is null ? new BattleScriptSnapshot(0, 0, false, Caller, _lastCaller, [], []) :
            CaptureScript(world);
        script = script with { DialogueContext = Context, ScriptSuccess = ScriptSuccess, Music = Music,
            FadedToRed = FadedToRed, ScreenRestoreCount = ScreenRestoreCount };
        BattleScriptSnapshot CaptureScript(DynamicEventWorld world)
        {
        var leader = world.Leader;
        return new BattleScriptSnapshot(world.EffectiveSceneId, world.CollectValue, world.AutoBattle,
            Caller, _lastCaller, world.AllObjects.OrderBy(o => o.Id).Select(o => new BattleEventObject(
                o.Id, o.X, o.Y, o.Layer, o.Direction, o.CurrentFrame, o.State, o.VanishTime,
                o.TriggerMode, o.TriggerEntry, o.AutoEntry, o.AutoIdleCount, o.TriggerIdleCount)
                { SpriteFrames = o.Initial.SpriteFrames, SpriteNumber = o.Initial.SpriteNumber }).ToArray(),
            world.Scenes.Keys.Concat(world.SceneScripts.Keys).Distinct().Order().Select(id =>
                new BattleSceneScript(id, world.GetSceneOnEnter(id), world.GetSceneOnTeleport(id))).ToArray())
        {
            LeaderX = leader.X, LeaderY = leader.Y, LeaderDirection = leader.Direction, LeaderLayer = leader.Layer,
            LeaderStepPhase = leader.StepPhase, PartyTrail = world.PartyTrail.ToArray(),
            ActiveObjectIds = world.Objects.Select(o => o.Id).ToArray(), PartyOffsetX = world.PartyOffsetX,
            PartyOffsetY = world.PartyOffsetY, ChaseRange = world.ChaseRange,
            ChaseSpeedChangeCycles = world.ChaseSpeedChangeCycles, CurrentPlayingRng = world.CurrentPlayingRng,
            Battlefield = world.Battlefield, FrameNumber = world.FrameNumber,
            Followers = world.Followers.ToArray(), PartyMemberPoses = world.PartyMemberPoses.ToArray(),
            IsPartyWalking = world.IsPartyWalking, UpdatePolicy = BattleScriptUpdates,
            EnteringScene = world.EnteringScene, RefreshCollisionObjects = world.CollisionObjectsFollowWorld,
            LoadedSceneId = world.SceneId,
            SceneMaps = world.Scenes.Values.OrderBy(row => row.SceneId).Select(row => new BattleSceneMap(row.SceneId, row.MapId)).ToArray(),
            SceneChange = world.PendingSceneChange, MapReload = world.PendingMapReload,
            PlayerSprites = world.PlayerSpriteNumbers.OrderBy(pair => pair.Key).Select(pair => new BattlePlayerSprite(pair.Key, pair.Value)).ToArray(),
            PendingPlayerSpriteReload = world.PendingPlayerSpriteReload, PartyCompositionVersion = world.PartyCompositionVersion,
            Audio = world.Audio.CaptureScriptState(), LastStopMusic = world.LastStopMusicRequest,
            Palette = world.CaptureBattlePalette(),
            Screen = world.CaptureBattleScreen(),
            LastCdMusic = world.LastCdMusicRequest, SoundRequests = world.SoundRequests.ToArray(),
            Collision = world.ActiveRules is { } rules ? new(rules.Map.RawCells.ToArray(),
                rules.Objects.Select(obj => new BattleCollisionObject(obj.Id, obj.X, obj.Y, obj.State)).ToArray()) : null
        };
        }
        var state = new BattleStateSnapshot(party.ToArray(), party[0],
            roles.Roles.Values.OrderBy(r => r.RoleId).ToArray(), equipment.Capture(),
            poisons.PartyRoleIds.Select(id => new BattlePoisonRow(id, poisons.Slots(id).ToArray())).ToArray(),
            InventoryLiveState?.Slots.Where(slot => slot.ItemId != 0).ToArray(), CashLiveState?.Cash,
            (world?.ObjectScripts ?? new Dictionary<(int ObjectId, int SlotIndex), int>()).OrderBy(p => p.Key.ObjectId).ThenBy(p => p.Key.SlotIndex)
                .Select(p => new BattleObjectScript(p.Key.ObjectId, p.Key.SlotIndex, p.Value)).ToArray(),
            MagicTable?.CaptureRecords().Select(m => new BattleMagicDamage(m.MagicNumber, m.BaseDamage)).ToArray() ?? [], script)
        {
            PoisonLevels = poisons.CaptureLevels(ObjectTable?.ExtractPoisonLevels()).OrderBy(p => p.Key).Select(p => new BattlePoisonLevel(p.Key, p.Value)).ToArray()
        };
        // The codec makes every nested list/dictionary independent without recomputing any value.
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
        Context = state.Script.DialogueContext;
        ScriptSuccess = state.Script.ScriptSuccess;
        Music = state.Script.Music;
        FadedToRed = state.Script.FadedToRed;
        ScreenRestoreCount = state.Script.ScreenRestoreCount;
        _world?.ApplyBattleResult(result, _events, notify: true);
    }
}
