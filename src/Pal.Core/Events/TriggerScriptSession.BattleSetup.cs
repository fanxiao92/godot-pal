using Pal.Core.Battle;

namespace Pal.Core.Events;

public sealed partial class TriggerScriptSession
{
    /// <summary>Optional read-only observation at the startBattle boundary, before battle construction draws entropy.</summary>
    public event Action<TriggerScriptSession, BattleConfiguration>? BattleStarting;

    /// <summary>Reads the current owners without advancing scripts, drawing entropy or changing the world.</summary>
    public BattleSetup CaptureBattleSetup(string dataVersion, BattleConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(dataVersion)) throw new ArgumentException("A fixed data version is required.", nameof(dataVersion));
        if (_world is not { } world || _roleLiveState is not { } roles || EquipmentState is not { } equipment
            || PartyPoisons is not { } poisons || _battleRandom is not OriginalBattleRandom random)
            throw new InvalidOperationException("Battle setup capture requires the complete world role/equipment/poison owners and original random state.");
        if (!world.PartyRoles.SequenceEqual(poisons.PartyRoleIds))
            throw new InvalidOperationException("Battle setup capture requires matching world and poison party owners.");
        var leader = world.Leader;
        var script = new BattleScriptSnapshot(world.EffectiveSceneId, world.CollectValue, world.AutoBattle,
            Caller, _lastCaller, world.AllObjects.OrderBy(o => o.Id).Select(o => new BattleEventObject(
                o.Id, o.X, o.Y, o.Layer, o.Direction, o.CurrentFrame, o.State, o.VanishTime,
                o.TriggerMode, o.TriggerEntry, o.AutoEntry, o.AutoIdleCount, o.TriggerIdleCount)).ToArray(),
            world.Scenes.Keys.Concat(world.SceneScripts.Keys).Distinct().Order().Select(id =>
                new BattleSceneScript(id, world.GetSceneOnEnter(id), world.GetSceneOnTeleport(id))).ToArray())
        {
            LeaderX = leader.X, LeaderY = leader.Y, LeaderDirection = leader.Direction, LeaderLayer = leader.Layer,
            LeaderStepPhase = leader.StepPhase, PartyTrail = world.PartyTrail.ToArray(),
            ActiveObjectIds = world.Objects.Select(o => o.Id).ToArray(), PartyOffsetX = world.PartyOffsetX,
            PartyOffsetY = world.PartyOffsetY, ChaseRange = world.ChaseRange,
            ChaseSpeedChangeCycles = world.ChaseSpeedChangeCycles, CurrentPlayingRng = world.CurrentPlayingRng,
            Battlefield = world.Battlefield
        };
        var state = new BattleStateSnapshot(world.PartyRoles.ToArray(), world.PartyRoles[0],
            roles.Roles.Values.OrderBy(r => r.RoleId).ToArray(), equipment.Capture(),
            poisons.PartyRoleIds.Select(id => new BattlePoisonRow(id, poisons.Slots(id).ToArray())).ToArray(),
            InventoryLiveState?.Slots.Where(slot => slot.ItemId != 0).ToArray(), CashLiveState?.Cash,
            world.ObjectScripts.OrderBy(p => p.Key.ObjectId).ThenBy(p => p.Key.SlotIndex)
                .Select(p => new BattleObjectScript(p.Key.ObjectId, p.Key.SlotIndex, p.Value)).ToArray(),
            MagicTable?.CaptureRecords().Select(m => new BattleMagicDamage(m.MagicNumber, m.BaseDamage)).ToArray() ?? [], script)
        {
            PoisonLevels = poisons.CaptureLevels(ObjectTable?.ExtractPoisonLevels()).OrderBy(p => p.Key).Select(p => new BattlePoisonLevel(p.Key, p.Value)).ToArray()
        };
        // The codec makes every nested list/dictionary independent without recomputing any value.
        return BattleSetupJson.Deserialize(BattleSetupJson.Serialize(new(1, dataVersion, configuration, random.CurrentState, state)));
    }
}
