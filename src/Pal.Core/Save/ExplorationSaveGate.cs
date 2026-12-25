using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.State;
using Pal.Core.Exploration;
using Pal.Core.Dialogue;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Menu;

namespace Pal.Core.Save;

/// <summary>The save-request identity bound to one committed production update boundary
/// (#148 Decision 7): the stability check, the snapshot content and the request identity must
/// all belong to the same actual update boundary; a boundary that has since advanced makes the
/// request stale and it is explicitly rejected, never silently re-bound.</summary>
public sealed record ExplorationSaveRequest(Guid Id, long Boundary);

/// <summary>The live session activity the gate observes for one save attempt. Null means the
/// host currently has no such session; every non-null session is checked through its own public
/// read-only state only (never reflection, never private fields — #148 Testing Decision 2).</summary>
public sealed record ExplorationSaveActivity(
    BattleSession? Battle,
    TriggerScriptSession? Trigger,
    DialogueDisplaySession? Dialogue,
    ExplorationMenuSession? Menu,
    DynamicEventSession? Exploration = null)
{
    public void Deconstruct(out BattleSession? Battle, out TriggerScriptSession? Trigger,
        out DialogueDisplaySession? Dialogue, out ExplorationMenuSession? Menu) =>
        (Battle, Trigger, Dialogue, Menu, _) = this;
}

/// <summary>The locatable fail-closed rejection reason for one save attempt. <see cref="None"/>
/// only ever pairs with a captured snapshot; every other value names exactly the blocking state
/// so hosts can report a located reason instead of a generic I/O failure (#148 Story 48).</summary>
public enum ExplorationSaveRejection
{
    /// <summary>Not a rejection: the snapshot was captured.</summary>
    None,
    /// <summary>No production update has committed yet in this gate.</summary>
    UncommittedUpdate,
    /// <summary>The request's boundary is no longer the current committed production boundary.</summary>
    StaleRequest,
    /// <summary>A classic battle lifecycle is in flight (its ClassicBattleSession owns the frame).</summary>
    BattleActive,
    /// <summary>A trigger call is parked in a display, lost-reload (0x004E) or shop wait.</summary>
    TriggerActive,
    /// <summary>A player step, counted movement (0x0010) or scene-updating wait (0x0009) is mid-execution.</summary>
    MovementWaitPending,
    /// <summary>A presentation transition (0x0005 redraw / 0x0073 fade) is pending.</summary>
    TransitionPending,
    /// <summary>A dialogue display is still typing or waiting for the player.</summary>
    DialogueActive,
    /// <summary>The exploration menu is not at the system-menu save layer.</summary>
    MenuLayerNotSavable,
}

/// <summary>The one-shot result: either the frozen v2 snapshot, or exactly one rejection reason
/// and never a snapshot. Rejection and capture both leave every owner and session untouched.</summary>
public sealed record ExplorationSaveOutcome(ExplorationSaveRejection Rejection, PlayerSaveV2? Save)
{
    public bool Captured => Rejection == ExplorationSaveRejection.None && Save is not null;
}

/// <summary>M6-C #222 / M8-5 #289: the stable-exploration save gate. Judges whether the current
/// moment is a rebuildable stable exploration boundary and captures the complete immutable
/// <see cref="PlayerSaveV2"/> view from the live owners in that one boundary — including
/// cross-scene sparse-delta <c>objects</c> (only entries modified relative to their static
/// baseline), <c>sceneScripts[*].mapId</c>, and all M8 control/follower/trail domains.</summary>
public sealed class ExplorationSaveGate
{
    private readonly RoleLiveState roles;
    private readonly InventoryLiveState inventory;
    private readonly CashLiveState cash;
    private readonly DynamicEventWorld world;
    private readonly ILogger<ExplorationSaveGate> _logger;
    private long boundary;

    /// <summary>Binds the shared live owners the v2 snapshot is captured over. The host owns
    /// their lifetime; this gate never re-seeds, replaces or mutates them.</summary>
    public ExplorationSaveGate(RoleLiveState roles, InventoryLiveState inventory, CashLiveState cash,
        DynamicEventWorld world, ILoggerFactory? loggerFactory = null)
    {
        this.roles = roles ?? throw new ArgumentNullException(nameof(roles));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        this.cash = cash ?? throw new ArgumentNullException(nameof(cash));
        this.world = world ?? throw new ArgumentNullException(nameof(world));
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<ExplorationSaveGate>();
    }

    /// <summary>The last committed production update boundary; 0 before the first commit.</summary>
    public long CommittedBoundary => boundary;

    /// <summary>True once at least one production update has committed (ExplorationSession.Update
    /// has completed a commit); a save before that is never a rebuildable boundary.</summary>
    public bool HasCommittedProductionUpdate => boundary > 0;

    /// <summary>Host hook, exactly once per committed production update (the world/exploration
    /// update call returned). Advancing the boundary invalidates every earlier save request.</summary>
    public void NotifyProductionUpdateCommitted() => boundary++;

    /// <summary>Issues a fresh save-request identity bound to the current committed boundary.
    /// A request can never exist before the first committed production update.</summary>
    public ExplorationSaveRequest CreateRequest()
    {
        if (!HasCommittedProductionUpdate)
            throw new InvalidOperationException("A save request requires a committed production update boundary.");
        return new(Guid.NewGuid(), boundary);
    }

    /// <summary>One-shot eligibility judgment plus snapshot capture at the request's update
    /// boundary. Rejections are fail-closed, locatable and carry no state side effects.</summary>
    public ExplorationSaveOutcome TryCapture(ExplorationSaveRequest request, ExplorationSaveActivity activity,
        int saveSlot, int savedTimes, string contentIdentity)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(activity);
        if (!HasCommittedProductionUpdate)
            return Reject(saveSlot, request.Boundary, ExplorationSaveRejection.UncommittedUpdate);
        if (request.Boundary != boundary)
            return Reject(saveSlot, request.Boundary, ExplorationSaveRejection.StaleRequest);
        if (activity.Battle is not null)
            return Reject(saveSlot, request.Boundary, ExplorationSaveRejection.BattleActive);
        if (activity.Trigger is { } trigger && trigger.Phase is not (TriggerScriptPhase.Ready or TriggerScriptPhase.Completed))
        {
            var rejection = trigger.Phase switch
            {
                TriggerScriptPhase.WaitingForBattle => ExplorationSaveRejection.BattleActive,
                TriggerScriptPhase.WaitingForMovement or TriggerScriptPhase.WaitingForSceneWait
                    => ExplorationSaveRejection.MovementWaitPending,
                TriggerScriptPhase.WaitingForTransition => ExplorationSaveRejection.TransitionPending,
                _ => ExplorationSaveRejection.TriggerActive,
            };
            return Reject(saveSlot, request.Boundary, rejection);
        }
        if (activity.Exploration is { IsStepping: true })
            return Reject(saveSlot, request.Boundary, ExplorationSaveRejection.MovementWaitPending);
        if (activity.Dialogue is { Current.Phase: not DialogueDisplayPhase.Completed })
            return Reject(saveSlot, request.Boundary, ExplorationSaveRejection.DialogueActive);
        if (activity.Menu is not { Mode: ExplorationMenuMode.SystemMenu })
            return Reject(saveSlot, request.Boundary, ExplorationSaveRejection.MenuLayerNotSavable);
        var save = Capture(saveSlot, savedTimes, contentIdentity);
        SaveLog.SaveCaptured(_logger, saveSlot, save.World.SceneId, boundary, save.World.Objects.Count);
        return new(ExplorationSaveRejection.None, save);
    }

    private ExplorationSaveOutcome Reject(int saveSlot, long requestBoundary, ExplorationSaveRejection rejection)
    {
        SaveLog.SaveRejected(_logger, saveSlot, rejection, requestBoundary, boundary);
        return new(rejection, null);
    }

    /// <summary>Reads every v2 snapshot domain from the bound owners in one pass: no script runs,
    /// no world tick, no randomness draw, no owner write. <c>$.world.objects</c> emits only the
    /// sparse delta of objects whose dynamic words differ from their static baseline.</summary>
    private PlayerSaveV2 Capture(int saveSlot, int savedTimes, string contentIdentity)
    {
        var roleRows = roles.Roles.Keys.Order().Select(roleId =>
        {
            var role = roles.Roles[roleId];
            // 0x0065 writes both owners; 0x001A writes only PLAYERROLES, including explicit zero.
            // Only a legacy world without the shared role owner needs its own sprite override.
            int spriteNum = world.RoleLiveState is null && world.PlayerSpriteNumbers.TryGetValue(roleId, out int worldSpriteNum)
                ? worldSpriteNum : role.SpriteNum;
            return new PlayerSaveRole(roleId, role.Level, role.Hp, role.MaxHp, role.Mp, role.MaxMp,
                Experience(role.PrimaryExperience),
                role.HiddenExperience.ToDictionary(pair => pair.Key, pair => Experience(pair.Value), StringComparer.Ordinal),
                role.Equipment, role.Magics, role.CoveredByRoleId,
                role.Attack, role.MagicPower, role.Defense, role.Dexterity, role.FleeRate, spriteNum,
                role.BattleSprite, role.Avatar, role.NameWord, role.AttackAll, role.PoisonResistance,
                role.ElementalResistance, role.WalkFrames, role.CooperativeMagic,
                new PlayerSaveRoleSounds
                {
                    Death = role.DeathSound, Attack = role.AttackSound, Weapon = role.WeaponSound,
                    Critical = role.CriticalSound, Magic = role.MagicSound, Cover = role.CoverSound, Dying = role.DyingSound
                });
        }).ToArray();
        var inventoryRows = inventory.Slots
            .Where(slot => slot.ItemId != 0)
            .Select(slot => new PlayerSaveInventorySlot(slot.ItemId, slot.Amount, slot.AmountInUse))
            .ToArray();
        var deltaObjects = world.AllObjects
            .Where(IsModifiedObject)
            .OrderBy(obj => obj.Id)
            .Select(obj => new PlayerSaveObject(obj.Id, obj.X, obj.Y, obj.Direction, obj.CurrentFrame,
                obj.State, obj.VanishTime, obj.TriggerMode, obj.TriggerEntry, obj.AutoEntry, obj.AutoIdleCount,
                obj.TriggerIdleCount, obj.Layer))
            .ToArray();
        var sceneScriptRows = world.Scenes.Keys.Union(world.SceneScripts.Keys).Order().Select(sceneId =>
        {
            if (world.Scenes.TryGetValue(sceneId, out var entry))
                return new PlayerSaveSceneScript(sceneId, entry.MapId, entry.OnEnter, entry.OnTeleport);
            var pair = world.SceneScripts[sceneId];
            return new PlayerSaveSceneScript(sceneId, 0, pair.Item1, pair.Item2);
        }).ToArray();
        var trailRows = world.PartyTrail
            .Select(slot => new PlayerSaveTrailSlot((short)slot.X, (short)slot.Y, slot.Direction))
            .ToArray();
        var worldSnapshot = new PlayerSaveWorld(world.SceneId,
            new PlayerSaveLeader(world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.Layer, world.Leader.StepPhase),
            deltaObjects,
            sceneScriptRows,
            world.ObjectScripts.Keys.OrderBy(key => key.ObjectId).ThenBy(key => key.SlotIndex)
                .Select(key => new PlayerSaveObjectScript(key.ObjectId, key.SlotIndex, world.ObjectScripts[key])).ToArray(),
            world.Battlefield,
            world.Audio.PersistedMusic is { } music ? new PlayerSaveMusic(music.MusicId, music.Mode) : null,
            world.BattleMusic,
            world.CollectValue,
            world.ScreenWave,
            world.ChaseRange,
            world.ChaseSpeedChangeCycles,
            world.NightPalette,
            world.Followers,
            trailRows,
            world.PartyOffsetX,
            world.PartyOffsetY);
        return new(PlayerSaveContract.CurrentVersion, saveSlot, savedTimes, contentIdentity,
            roleRows, world.PartyRoles, inventoryRows, cash.Cash, worldSnapshot);
    }

    private static bool IsModifiedObject(DynamicEventObject obj) =>
        obj.X != obj.Initial.X
        || obj.Y != obj.Initial.Y
        || obj.Layer != obj.Initial.Layer
        || obj.Direction != obj.Initial.Direction
        || obj.CurrentFrame != obj.Initial.CurrentFrame
        || obj.State != obj.Initial.State
        || obj.VanishTime != obj.Initial.VanishTime
        || obj.TriggerMode != obj.Initial.TriggerMode
        || obj.TriggerEntry != obj.Initial.TriggerEntry
        || obj.AutoEntry != obj.Initial.AutoEntry
        || obj.AutoIdleCount != 0
        || obj.TriggerIdleCount != 0;

    private static PlayerSaveExperience Experience(BattleExperienceSnapshot track) =>
        new(track.Value, track.Level, track.Count);
}
