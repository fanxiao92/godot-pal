using Pal.Core.Battle;
using Pal.Core.State;
using Pal.Core.Exploration;
using Pal.Core.Dialogue;

namespace Pal.Core.Events;

/// <summary>Mutable event-object word (script.c LPEVENTOBJECT subset): the dynamic fields the
/// #52 slice changes at runtime. Static identity (sprite, frames) stays with the initial record.</summary>
public sealed class DynamicEventObject(SceneObject initial)
{
    public int Id { get; } = initial.Id;
    public int X { get; internal set; } = initial.X;
    public int Y { get; internal set; } = initial.Y;
    public int Direction { get; internal set; } = initial.Direction;
    public int CurrentFrame { get; internal set; } = initial.CurrentFrame;
    public int State { get; internal set; } = initial.State;
    public int VanishTime { get; internal set; } = initial.VanishTime;
    public int TriggerMode { get; internal set; } = initial.TriggerMode;
    public int TriggerEntry { get; internal set; } = initial.TriggerEntry;
    public int AutoEntry { get; internal set; } = initial.AutoEntry;
    // script.c wScriptIdleFrameCountAuto: one counter per object, shared by the auto
    // end-redirect/goto limits and the auto frame wait; reset on fall-through.
    public int AutoIdleCount { get; internal set; }
    // script.c nScriptIdleFrame: the trigger counter for 0x0002/0x0003, independent of the auto
    // counter; the trigger gate pre-increments while below the limit and resets on fall-through.
    // Owned by the event object (the reference's pEvtObj field) and therefore per caller.
    public int TriggerIdleCount { get; internal set; }
    internal SceneObject Initial { get; } = initial;
}

public enum DynamicEventPhase { Exploring, Trigger, Returning }

public sealed record DynamicEventTriggerRequest(Guid Id, string FileId, string EntryId, int Caller, int SourceAddress);

/// <summary>The mutable world a dynamic-scene trigger script mutates (script.c/scene.c/play.c
/// subset). It owns the exploration session; the host never mutates objects directly.</summary>
public sealed class DynamicEventWorld
{
    private readonly IReadOnlyList<DynamicEventObject> objects;
    public IReadOnlyList<DynamicEventObject> Objects => objects;
    public int SceneId { get; }
    private readonly Dictionary<int, System.Tuple<int, int>> sceneScripts = new();
    private readonly Dictionary<(int ObjectId, int SlotIndex), int> objectScripts = new();
    public StaticLeader Leader { get; internal set; }
    /// <summary>script.c 0x0075 party roles (role+1 words); retained after the event.</summary>
    public IReadOnlyList<int> PartyRoles { get; internal set; } = [0];
    /// <summary>script.c 0x004A wNumBattleField word; 0 until a verb writes it.</summary>
    public int Battlefield { get; internal set; }
    /// <summary>gpGlobals->wCollectValue: accumulated by 0x0033 and consumed by 0x0034 transformCollectedEnemies.</summary>
    public int CollectValue { get; set; }
    /// <summary>play.c gpGlobals->fEnteringScene: when set during Touch/Auto/onEnter, the
    /// current PAL_GameUpdate tick short-circuits immediately without running remaining objects.</summary>
    public bool EnteringScene { get; set; }
    /// <summary>Party role HP/MP words changed by script.c 0x001D/0x0022. Entries exist only
    /// for roles the host initialized from its own pre-battle profile.</summary>
    public IReadOnlyDictionary<int, DynamicRoleVitals> PartyVitals => new System.Collections.ObjectModel.ReadOnlyDictionary<int, DynamicRoleVitals>(partyVitals);
    private readonly Dictionary<int, DynamicRoleVitals> partyVitals = new();
    /// <summary>Explicit shared owner, or null for the legacy lightweight world-only path.</summary>
    public RoleLiveState? RoleLiveState { get; }
    public IReadOnlyDictionary<int, System.Tuple<int, int>> SceneScripts => sceneScripts;
    public IReadOnlyDictionary<(int ObjectId, int SlotIndex), int> ObjectScripts => objectScripts;

    internal event Action? WorldChanged;

    /// <summary>Copies the current world and all live roles into independently owned mutable
    /// storage. Call under the world's normal single-update ownership; no events execute and
    /// no WorldChanged subscribers are retained. Frozen static identity may remain shared.</summary>
    public DynamicEventWorld CreateIsolatedCopy() => new(this);

    private DynamicEventWorld(DynamicEventWorld source)
    {
        objects = Array.AsReadOnly(source.objects.Select(obj => new DynamicEventObject(obj.Initial)
        {
            X = obj.X, Y = obj.Y, Direction = obj.Direction, CurrentFrame = obj.CurrentFrame,
            State = obj.State, VanishTime = obj.VanishTime, TriggerMode = obj.TriggerMode,
            TriggerEntry = obj.TriggerEntry, AutoEntry = obj.AutoEntry, AutoIdleCount = obj.AutoIdleCount,
            TriggerIdleCount = obj.TriggerIdleCount
        }).ToArray());
        SceneId = source.SceneId;
        Leader = source.Leader;
        PartyRoles = Array.AsReadOnly(source.PartyRoles.ToArray());
        Battlefield = source.Battlefield;
        CollectValue = source.CollectValue;
        foreach (var (sceneId, scripts) in source.sceneScripts) sceneScripts.Add(sceneId, scripts);
        foreach (var (slot, entry) in source.objectScripts) objectScripts.Add(slot, entry);
        if (source.RoleLiveState is { } owner)
        {
            RoleLiveState = new RoleLiveState(owner.Roles.Values.ToArray());
            foreach (int roleId in RoleLiveState.Roles.Keys)
                partyVitals.Add(roleId, new DynamicRoleVitals(RoleLiveState, roleId));
        }
        else
        {
            foreach (var (roleId, vitals) in source.partyVitals)
                partyVitals.Add(roleId, new DynamicRoleVitals(vitals.Hp, vitals.MaxHp, vitals.Mp, vitals.MaxMp));
        }
    }

    /// <summary>Host update ownership for a world-wired trigger call: advances one parked
    /// scene-wait (0x0009) or walk movement (0x0010) step exactly like the dynamic host's
    /// per-tick block; other phases return false and stay frozen.</summary>
    public bool AdvanceTriggerTick(TriggerScriptSession trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        switch (trigger.Phase)
        {
            case TriggerScriptPhase.WaitingForSceneWait:
            {
                var wait = trigger.PendingSceneWait!;
                if (wait.RunTriggers)
                {
                    CountVanishTimes();
                    RestoreNegativeStates();
                }
                if (wait.UpdateGestures) Leader = Leader with { StepPhase = (Leader.StepPhase + 1) % 4 };
                return trigger.AcknowledgeSceneWait(wait.Id);
            }
            case TriggerScriptPhase.WaitingForMovement:
            {
                var movement = trigger.PendingMovement!;
                bool arrived = WalkTowards(movement.ObjectId, movement.TargetX, movement.TargetY, 3);
                if (arrived) trigger.AcknowledgeMovement(movement.Id, true);
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>Host factory for a first-battle world bound to the same static rules the
    /// exploration session uses; object words start from the static records.</summary>
    public static DynamicEventWorld ForHost(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport)
        => new(rules, leader, sceneId, onEnter, onTeleport);

    /// <summary>Shared path: vitals are live views of the supplied owner, never seeded again.</summary>
    public static DynamicEventWorld ForHost(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        RoleLiveState roleLiveState)
    {
        ArgumentNullException.ThrowIfNull(roleLiveState);
        return new(rules, leader, sceneId, onEnter, onTeleport, roleLiveState);
    }

    /// <summary>Shared path with the host's ordered initial party, independent of owner record
    /// count and battle capacity. The party is copied once, not rebound during the session.</summary>
    public static DynamicEventWorld ForHost(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        RoleLiveState roleLiveState, IReadOnlyList<int> initialPartyRoleIds)
    {
        ArgumentNullException.ThrowIfNull(roleLiveState);
        ArgumentNullException.ThrowIfNull(initialPartyRoleIds);
        var partyRoles = initialPartyRoleIds.ToArray();
        // script.c 0x0075 has three party slots; six owner records do not enlarge the party.
        if (partyRoles.Length is < 1 or > 3 || partyRoles.Distinct().Count() != partyRoles.Length
            || partyRoles.Any(roleId => roleId is < 0 or > 5 || !roleLiveState.Roles.ContainsKey(roleId)))
            throw new InvalidDataException("Initial party requires one to three unique RoleId 0..5 records from the shared owner.");
        return new(rules, leader, sceneId, onEnter, onTeleport, roleLiveState)
        {
            PartyRoles = Array.AsReadOnly(partyRoles)
        };
    }

    private DynamicEventWorld(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport,
        RoleLiveState roleLiveState) : this(rules, leader, sceneId, onEnter, onTeleport)
    {
        RoleLiveState = roleLiveState;
        foreach (int roleId in roleLiveState.Roles.Keys)
            partyVitals.Add(roleId, new DynamicRoleVitals(roleLiveState, roleId));
    }

    /// <summary>Host hook over the internal initializer: publish one role's HP/MP words.</summary>
    public void InitializePartyVitals(int roleId, int hp, int maxHp, int mp, int maxMp) => InitializeVitals(roleId, hp, maxHp, mp, maxMp);

    /// <summary>#224 host hook: publish the exploration session's current committed leader words
    /// into the world, exactly like the dynamic host tracks it after every walk ("the walk moved
    /// the party; the world tracks it"). Story-profile hosts whose exploration lives in another
    /// session call this once per committed production update so the world's leader — the v1
    /// save's leader domain — stays the current one instead of the static construction position.
    /// Pure word publication: no object, script or tick advances here.</summary>
    public void PublishLeader(StaticLeader leader) => Leader = leader ?? throw new ArgumentNullException(nameof(leader));

    internal DynamicEventWorld(StaticSceneRules rules, StaticLeader leader, int sceneId, int onEnter, int onTeleport)
    {
        objects = rules.Objects.Select(o => new DynamicEventObject(o)).ToArray().AsReadOnly();
        SceneId = sceneId;
        sceneScripts[sceneId] = System.Tuple.Create(onEnter, onTeleport);
        Leader = leader;
    }

    internal DynamicEventObject? Find(int objectId) => objects.FirstOrDefault(o => o.Id == objectId);

    internal DynamicEventObject Require(int objectId, TriggerPosition? position) =>
        Find(objectId) ?? throw new InvalidDataException($"{position}: event object {objectId} is not in the bound scene.");

    /// <summary>scene.c PAL_NPCWalkOneStep: direction then one step of ±2*iSpeed/±1*iSpeed with
    /// the 3-frame sprite cycling modulo 4.</summary>
    internal void WalkOneStep(int objectId, int direction, int speed)
    {
        var obj = objects.Single(o => o.Id == objectId);
        obj.Direction = direction;
        obj.X = unchecked((short)(obj.X + (direction is 0 or 1 ? -2 : 2) * speed));
        obj.Y = unchecked((short)(obj.Y + (direction is 1 or 2 ? -1 : 1) * speed));
        if (obj.Initial.SpriteFrames > 0)
            obj.CurrentFrame = (obj.CurrentFrame + 1) % (obj.Initial.SpriteFrames == 3 ? 4 : obj.Initial.SpriteFrames);
        WorldChanged?.Invoke();
    }

    /// <summary>script.c PAL_NPCWalkTo: face from the offsets, snap near the target, else one
    /// step; returns true only when both words equal the target (arrival resets the frame).</summary>
    internal bool WalkTowards(int objectId, int targetX, int targetY, int speed)
    {
        var obj = objects.Single(o => o.Id == objectId);
        int xOffset = targetX - obj.X, yOffset = targetY - obj.Y;
        obj.Direction = yOffset < 0 ? (xOffset < 0 ? 1 : 2) : (xOffset < 0 ? 0 : 3);
        if (Math.Abs(xOffset) < speed * 2 || Math.Abs(yOffset) < speed * 2)
        {
            obj.X = targetX;
            obj.Y = targetY;
        }
        else WalkOneStep(objectId, obj.Direction, speed);
        if (obj.X == targetX && obj.Y == targetY)
        {
            obj.CurrentFrame = 0;
            return true;
        }
        return false;
    }

    /// <summary>script.c 0x000F: caller object direction/gesture; 0xFFFF keeps the current word.</summary>
    internal void SetFacing(int objectId, int direction, int frame)
    {
        var obj = objects.Single(o => o.Id == objectId);
        if (direction != 0xffff) obj.Direction = direction;
        if (frame != 0xffff) obj.CurrentFrame = frame;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x0049: pCurrent state write (signed SHORT).</summary>
    internal void SetObjectState(int objectId, int state, TriggerPosition position)
    {
        Require(objectId, position).State = state;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x0052: state *= -1 and vanish time = frames (positive counts down).</summary>
    internal void HideObject(int objectId, int frames)
    {
        var obj = Require(objectId, null);
        obj.State = -obj.State;
        obj.VanishTime = frames;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x0040: pCurrent trigger-mode write.</summary>
    internal void SetTriggerMode(int objectId, int mode, TriggerPosition position)
    {
        Require(objectId, position).TriggerMode = mode;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x006D: per-field scene enter/teleport writes; both zero clears both.</summary>
    internal void SetSceneScripts(int sceneId, int onEnter, int onTeleport)
    {
        var current = sceneScripts.TryGetValue(sceneId, out var value) ? value : System.Tuple.Create(0, 0);
        sceneScripts[sceneId] = onEnter != 0 || onTeleport != 0
            ? System.Tuple.Create(onEnter != 0 ? onEnter : current.Item1, onTeleport != 0 ? onTeleport : current.Item2)
            : System.Tuple.Create(0, 0);
    }

    /// <summary>script.c 0x0090: gpGlobals->g.rgObject[id].rgwData[2+slot] = value; cross-scene
    /// object script slots are retained data, never executed by this slice.</summary>
    internal void SetObjectScript(int objectId, int value, int slotIndex) => objectScripts[(objectId, slotIndex)] = value;

    /// <summary>script.c 0x0046: the party/viewport is placed at the map tile; only trailing
    /// members take direction offsets, which the leader-only world does not model.</summary>
    internal void SetPartyPosition(int x, int y, int h)
    {
        Leader = Leader with { X = unchecked((short)(x * 32 + h * 16)), Y = unchecked((short)(y * 16 + h * 8)) };
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x0015: party direction plus the member gesture word.</summary>
    internal void SetPartyFacing(int direction, int gesture, int memberIndex)
    {
        Leader = Leader with { Direction = direction };
        if (memberIndex == 0) Leader = Leader with { StepPhase = 0 };
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x0075: replace the party with operand+1 roles (0 = empty); the empty
    /// party keeps role0 (the reference's Dream 2.11 behavior).</summary>
    internal void SetParty(int role0, int role1, int role2)
    {
        var roles = new[] { role0, role1, role2 }.Where(r => r != 0).Select(r => r - 1).ToArray();
        PartyRoles = roles.Length > 0 ? roles : [0];
    }

    /// <summary>script.c 0x0013: pCurrent x/y words.</summary>
    internal void SetObjectPosition(int objectId, int x, int y, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        obj.X = x; obj.Y = y;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x0014: the caller's current-frame word, direction = south.</summary>
    internal void SetGesture(int objectId, int frame)
    {
        var obj = Require(objectId, null);
        obj.CurrentFrame = frame;
        obj.Direction = 0;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x0024/0x0025: pCurrent auto/trigger entry words.</summary>
    internal void SetObjectEntry(int objectId, int entry, bool trigger, TriggerPosition position)
    {
        var obj = Require(objectId, position);
        if (trigger) obj.TriggerEntry = entry; else obj.AutoEntry = entry;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x009A: one signed state word for a contiguous object-ID range.</summary>
    internal void SetStateRange(int fromEventObjectId, int toEventObjectId, int state, TriggerPosition position)
    {
        if (fromEventObjectId == 0 || toEventObjectId < fromEventObjectId)
            throw new InvalidDataException($"{position}: setStateRange requires a nonempty object-ID range.");
        for (int id = fromEventObjectId; id <= toEventObjectId; id++) Require(id, position).State = state;
        WorldChanged?.Invoke();
    }

    /// <summary>script.c 0x004A: the current battlefield word.</summary>
    internal void SetBattlefield(int battlefieldId) => Battlefield = battlefieldId;

    /// <summary>Host hook: publish one role's current words before 0x001D/0x0022 can run.</summary>
    internal void InitializeVitals(int roleId, int hp, int maxHp, int mp, int maxMp)
    {
        if (RoleLiveState is not null)
            throw new InvalidOperationException("Shared world vitals are already seeded by their RoleLiveState owner.");
        if (roleId is < 0 or > 5 || maxHp is < 0 or > 65535 || maxMp is < 0 or > 65535
            || hp is < 0 or > 65535 || mp is < 0 or > 65535 || hp > maxHp || mp > maxMp)
            throw new InvalidDataException($"party vitals for role {roleId} are outside the WORD domain.");
        partyVitals[roleId] = new DynamicRoleVitals(hp, maxHp, mp, maxMp);
    }

    /// <summary>global.c PAL_IncreaseHPMP: only alive roles change; assignment narrows to
    /// WORD before the signed SHORT test and maximum check. Return actual word change.</summary>
    internal bool ChangeHpMp(int scope, int callerRole, int amount, TriggerPosition position)
    {
        bool changed = false;
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            int hp = vitals.Hp, mp = vitals.Mp;
            if (hp == 0) continue;
            vitals.Hp = IncreaseWord(hp, amount, vitals.MaxHp);
            vitals.Mp = IncreaseWord(mp, amount, vitals.MaxMp);
            changed |= hp != vitals.Hp || mp != vitals.Mp;
        }
        return changed;
    }

    internal bool ChangeHp(int scope, int callerRole, int amount, TriggerPosition position)
    {
        bool changed = false;
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            int hp = vitals.Hp;
            if (hp == 0) continue;
            vitals.Hp = IncreaseWord(hp, amount, vitals.MaxHp);
            changed |= hp != vitals.Hp;
        }
        return changed;
    }

    internal bool ChangeMp(int scope, int callerRole, int amount, TriggerPosition position)
    {
        bool changed = false;
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            int mp = vitals.Mp;
            if (vitals.Hp == 0) continue;
            vitals.Mp = IncreaseWord(mp, amount, vitals.MaxMp);
            changed |= mp != vitals.Mp;
        }
        return changed;
    }

    private static int IncreaseWord(int value, int amount, int maximum)
    {
        int word = unchecked((ushort)(value + (short)amount));
        return (short)word < 0 ? 0 : Math.Min(word, maximum);
    }

    /// <summary>script.c 0x0022 single role revive on legacy DynamicRoleVitals.</summary>
    internal bool RevivePlayerSingle(int roleId, int healthTenths, TriggerPosition position)
    {
        if (!partyVitals.TryGetValue(roleId, out var vitals))
            throw new InvalidDataException($"{position}: party vitals for role {roleId} are not initialized; the host must supply the pre-battle profile.");
        if (vitals.Hp != 0) return false;
        vitals.Hp = vitals.MaxHp * healthTenths / 10;
        return true;
    }

    /// <summary>script.c 0x0022: dead roles return with maxHP * tenths / 10.</summary>
    internal void RevivePlayer(int scope, int callerRole, int healthTenths, TriggerPosition position)
    {
        foreach (int role in VitalTargets(scope, callerRole, position))
        {
            var vitals = partyVitals[role];
            if (vitals.Hp == 0) vitals.Hp = vitals.MaxHp * healthTenths / 10;
        }
    }

    private IEnumerable<int> VitalTargets(int scope, int callerRole, TriggerPosition position)
    {
        if (scope == 0)
        {
            if (!partyVitals.ContainsKey(callerRole))
                throw new InvalidDataException($"{position}: party vitals for role {callerRole} are not initialized; the host must supply the pre-battle profile.");
            yield return callerRole;
        }
        else
        {
            foreach (int role in PartyRoles)
            {
                if (!partyVitals.ContainsKey(role))
                    throw new InvalidDataException($"{position}: party vitals for role {role} are not initialized; the host must supply the pre-battle profile.");
                yield return role;
            }
        }
    }

    /// <summary>play.c PAL_GameUpdate: every object with a nonzero vanish word counts it one step
    /// toward zero (negative counts up); objects skipped entirely this tick.</summary>
    internal void CountVanishTimes()
    {
        foreach (var obj in objects)
            if (obj.VanishTime != 0)
                obj.VanishTime += obj.VanishTime < 0 ? 1 : -1;
    }

    /// <summary>play.c PAL_GameUpdate: a negative state (hidden by 0x0052) restores when the
    /// object leaves the 320x320 viewport around the party.</summary>
    internal void RestoreNegativeStates()
    {
        int viewportX = Leader.X - 160, viewportY = Leader.Y - 112;
        foreach (var obj in objects)
            if (obj.State < 0 && (obj.X < viewportX || obj.X > viewportX + 320 || obj.Y < viewportY || obj.Y > viewportY + 320))
            {
                obj.State = Math.Abs(obj.State);
                obj.CurrentFrame = 0;
            }
    }
}

/// <summary>The no-combat dynamic scene: one selected owner trigger plus update-driven auto
/// scripts (play.c PAL_GameUpdate/PAL_RunAutoScript subset). Update is the single advancing
/// owner: one due tick per call at the 100ms discrete cadence; a late tick never catches up.</summary>
public sealed class DynamicEventSession
{
    /// <summary>Authoritative runtime auto-script opcode capability table. Guarded bidirectionally by
    /// OpcodeCapabilityClosureTests against ValidateAutoClosure and consumed by Pal.Extract to derive
    /// docs/generated/capabilities-ledger.md without regex source scanning.</summary>
    public static IReadOnlyDictionary<int, OpcodeCapability> SupportedOpcodes { get; } = BuildSupportedOpcodes();

    private static IReadOnlyDictionary<int, OpcodeCapability> BuildSupportedOpcodes()
    {
        OpcodeCapability[] autoSwitchItems =
        [
            new(0x0000, "end", OpcodeSupportLevel.Full),
            new(0x0001, "end", OpcodeSupportLevel.Full),
            new(0x0002, "end", OpcodeSupportLevel.Full),
            new(0x0003, "goto", OpcodeSupportLevel.Full),
            new(0x0004, "call", OpcodeSupportLevel.Full),
            new(0x0006, "randomJump", OpcodeSupportLevel.Full, "Rng"),
            new(0x0009, "waitUpdate", OpcodeSupportLevel.Full),
            new(0x00A7, "advanceEntry", OpcodeSupportLevel.Full),
            new(0xFFFF, "showDialog", OpcodeSupportLevel.Full, "DOS跳过")
        ];
        return new System.Collections.ObjectModel.ReadOnlyDictionary<int, OpcodeCapability>(
            autoSwitchItems.Concat(SharedScriptInterpreter.SharedCapabilities).ToDictionary(item => item.Opcode));
    }

    private readonly TriggerEventCollection events;
    private readonly DialogueLanguagePackage language;
    private readonly TriggerEventEntry? entry;
    private readonly DynamicEventWorld world;
    private readonly ExplorationSession exploration;
    private readonly ExplorationInput input;
    private readonly IBattleRandom? random;
    private readonly CashLiveState? cashLiveState;
    private readonly InventoryLiveState? inventoryLiveState;
    private readonly RoleLiveState? roleLiveState;
    private readonly BattleEquipmentState? equipmentState;
    private readonly PartyPoisonState? partyPoisons;
    private readonly RuntimeObjectUnionTable? objectTable;
    private readonly IReadOnlyList<int>? storeZeroItems;
    private bool searchPressed;
    private uint nextDeadline;
    private bool hasUpdated;
    private uint returnDeadline;
    private Guid boundCall;
    private bool triggerWritesBackEntry = true;

    public DynamicEventPhase Phase { get; private set; } = DynamicEventPhase.Exploring;
    public TriggerScriptSession? Trigger { get; private set; }
    public DynamicEventTriggerRequest? PendingTrigger { get; private set; }
    public DynamicEventWorld World => world;
    /// <summary>Last setMusic state applied by auto or trigger scripts in this session.</summary>
    public TriggerMusicState? Music { get; private set; }
    /// <summary>True after fadeToRed (0x004F) executes in auto or trigger context.</summary>
    public bool FadedToRed { get; private set; }
    /// <summary>Pending transition parked by a shared instruction in auto context (e.g. fadeOut/delay/waitForAnyKey).</summary>
    public TriggerTransitionRequest? PendingAutoTransition { get; private set; }
    /// <summary>Pending reload parked by requestReload (0x004E) in auto context.</summary>
    public TriggerLostReloadRequest? PendingAutoLostReload { get; private set; }

    /// <summary>Host hook (script.c 0x001D/0x0022): publish one role's current HP/MP words from
    /// the pre-battle profile before the party-vital verbs can execute.</summary>
    public void InitializePartyVitals(int roleId, int hp, int maxHp, int mp, int maxMp)
        => world.InitializeVitals(roleId, hp, maxHp, mp, maxMp);
    public ExplorationState Current => exploration.Current;
    /// <summary>The success flag of the last completed call (script.c g_fScriptSuccess).</summary>
    public bool? LastScriptSuccess { get; private set; }
    public bool BlocksSceneUpdates => Phase != DynamicEventPhase.Exploring
        || PendingAutoTransition is not null || PendingAutoLostReload is not null;

    /// <summary>Full-scene dynamic constructor: schedules Search (mode &lt; 4), Touch (mode &gt;= 4),
    /// and Auto scripts across all scene objects without a single selectedEntry restriction.</summary>
    public DynamicEventSession(StaticSceneRules rules, StaticLeader leader, TriggerEventCollection events,
        DialogueLanguagePackage language, int sceneId, int onEnter, int onTeleport,
        IBattleRandom? random = null, CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        RoleLiveState? roleLiveState = null, BattleEquipmentState? equipmentState = null,
        PartyPoisonState? partyPoisons = null, RuntimeObjectUnionTable? objectTable = null,
        IReadOnlyList<int>? storeZeroItems = null)
        : this(rules, leader, events, language, selectedEntry: null, sceneId, onEnter, onTeleport, random,
            cashLiveState, inventoryLiveState, roleLiveState, equipmentState, partyPoisons, objectTable, storeZeroItems)
    {
    }

    public DynamicEventSession(StaticSceneRules rules, StaticLeader leader, TriggerEventCollection events,
        DialogueLanguagePackage language, TriggerEventEntry? selectedEntry, int sceneId, int onEnter, int onTeleport,
        IBattleRandom? random = null, CashLiveState? cashLiveState = null, InventoryLiveState? inventoryLiveState = null,
        RoleLiveState? roleLiveState = null, BattleEquipmentState? equipmentState = null,
        PartyPoisonState? partyPoisons = null, RuntimeObjectUnionTable? objectTable = null,
        IReadOnlyList<int>? storeZeroItems = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(language);
        if (selectedEntry is not null && (selectedEntry is not { OwnerType: "eventObject", Slot: "wTriggerScript", Kind: "trigger", SourceAddress: > 0 and <= 65535 }
            || rules.Objects.SingleOrDefault(o => o.Id == selectedEntry.OwnerId)?.TriggerEntry != selectedEntry.SourceAddress))
            throw new InvalidDataException("Dynamic scene requires an eventObject wTriggerScript entry bound to its scene object.");
        this.events = events;
        this.language = language;
        entry = selectedEntry;
        this.random = random;
        this.cashLiveState = cashLiveState;
        this.inventoryLiveState = inventoryLiveState;
        this.roleLiveState = roleLiveState;
        this.equipmentState = equipmentState;
        this.partyPoisons = partyPoisons;
        this.objectTable = objectTable;
        this.storeZeroItems = storeZeroItems;
        world = roleLiveState is not null
            ? DynamicEventWorld.ForHost(rules, leader, sceneId, onEnter, onTeleport, roleLiveState)
            : new DynamicEventWorld(rules, leader, sceneId, onEnter, onTeleport);
        exploration = new(rules, leader);
        input = new(exploration);
        world.WorldChanged += ApplyWorld;
        foreach (var obj in rules.Objects)
            if (obj.AutoEntry != 0)
                ValidateAutoClosure(obj.AutoEntry, obj.Id);
    }

    /// <summary>Receipts a parked auto-script transition (fadeOut/fadeScene/delay/waitForAnyKey).</summary>
    public bool AcknowledgeAutoTransition(Guid requestId)
    {
        if (PendingAutoTransition is not { } req || req.Id != requestId) return false;
        PendingAutoTransition = null;
        return true;
    }

    /// <summary>Preflight the reachable auto closure with no production state and no randomness:
    /// unsupported dynamic actions reject before the first update tick.</summary>
    private void ValidateAutoClosure(int startAddress, int ownerObjectId)
    {
        var pending = new Stack<int>();
        var visited = new HashSet<int>();
        var sharedCaps = new SharedValidationCapabilities(
            HasWorld: true,
            HasCashOwner: cashLiveState is not null,
            HasInventoryOwner: inventoryLiveState is not null,
            HasRandom: random is not null,
            RejectObjectScriptWithoutWorld: false,
            HasRoleOwner: roleLiveState is not null,
            HasEquipmentOwner: equipmentState is not null,
            HasPoisonOwner: partyPoisons is not null,
            HasCollectTransformItems: storeZeroItems is { Count: > 0 });
        pending.Push(startAddress);
        while (pending.TryPop(out int address))
        {
            if (address == 0 || !visited.Add(address)) continue;
            var command = events.CommandAt(address);
            if (command.IsContentOnly)
                throw new InvalidDataException($"{command.Position}: content-only command '{command.Op}' is unsupported in auto context.");
            switch (command.Op)
            {
                case "end" when command.Mode == "keep":
                    break;
                case "end" when command.Mode == "advance":
                case "waitUpdate":
                case "showDialog": // DOS mode skips 0xFFFF in PAL_RunAutoScript
                    pending.Push(Next(address));
                    break;
                case "end" when command.Mode == "redirect":
                case "goto":
                    pending.Push(Next(address));
                    pending.Push(events.ResolveControlTarget(command));
                    break;
                case "advanceEntry":
                    if (command.Source.Opcode != 0x00A7)
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command 'advanceEntry' 0x{command.Source.Opcode:X4} (belongs to trigger switch).");
                    pending.Push(Next(address));
                    break;
                case "call":
                {
                    pending.Push(Next(address));
                    int target = events.ResolveControlTarget(command);
                    if (target != 0)
                    {
                        int? callee = command.EventObjectId == 0 ? ownerObjectId
                            : command.EventObjectId == 0xffff ? null : command.EventObjectId;
                        TriggerScriptSession.ValidateCapabilityClosure(
                            events, language, null, null, DialogueTextTokenizer.DefaultColor, target,
                            hasCashOwner: cashLiveState is not null, hasInventoryOwner: inventoryLiveState is not null,
                            world: world, caller: callee, hasRandom: random is not null,
                            hasRoleOwner: roleLiveState is not null, hasEquipmentOwner: equipmentState is not null,
                            hasPoisonOwner: partyPoisons is not null, hasCollectTransformItems: storeZeroItems is { Count: > 0 });
                    }
                    break;
                }
                case "randomJump":
                    if (random is null)
                        throw new InvalidDataException($"{command.Position}: randomJump requires an explicit random source in auto context.");
                    pending.Push(Next(address));
                    if (command.TargetAddress is int jumpTarget && jumpTarget != 0)
                        pending.Push(jumpTarget);
                    break;
                default:
                    if (!SharedScriptInterpreter.TryValidate(command, events, sharedCaps, "auto context", next => pending.Push(next)))
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command '{command.Op}'.");
                    break;
            }
        }
    }

    public void Press(ExplorationKey key, bool repeat = false) => input.Press(key, repeat);
    public void Release(ExplorationKey key) => input.Release(key);
    // Each delivered search key-down (including OS repeat) is a transient press.
    public void PressSearch() => searchPressed = true;

    /// <summary>Starts the bound trigger call for the pending search/touch request. The host starts it
    /// only after the searched/touched scene has actually been drawn (PAL_Search/Touch redraw boundary).</summary>
    public TriggerScriptSession StartTrigger(Guid requestId)
    {
        if (PendingTrigger is not { } request || request.Id != requestId || Trigger is not null)
            throw new InvalidOperationException("The pending search request does not match this trigger start.");
        var trigger = new TriggerScriptSession(events, language, world,
            cashLiveState: cashLiveState, inventoryLiveState: inventoryLiveState, random: random,
            roleLiveState: roleLiveState, equipmentState: equipmentState, partyPoisons: partyPoisons,
            objectTable: objectTable, storeZeroItems: storeZeroItems);
        if (entry is not null && entry.OwnerId == request.Caller && entry.SourceAddress == request.SourceAddress)
            trigger.Start(entry.FileId, entry.Id, request.Caller, requestId);
        else
            trigger.StartAtAddress(request.SourceAddress, request.Caller, requestId);
        Trigger = trigger;
        triggerWritesBackEntry = true;
        boundCall = trigger.CallId;
        return trigger;
    }

    /// <summary>True when this due update tick changed the world or the leader (redraw signal).</summary>
    public bool Update(uint ticksMilliseconds)
    {
        // SDL_TICKS_PASSED contract shared with exploration; a late tick advances once, never twice.
        if (hasUpdated && unchecked((int)(nextDeadline - ticksMilliseconds)) > 0) return false;
        nextDeadline = unchecked(ticksMilliseconds + 100);
        hasUpdated = true;
        if (PendingAutoTransition is not null || PendingAutoLostReload is not null) return false;
        switch (Phase)
        {
            case DynamicEventPhase.Trigger:
                return UpdateTriggerTick(ticksMilliseconds);
            case DynamicEventPhase.Returning:
                if (unchecked((int)(returnDeadline - ticksMilliseconds)) > 0) return false;
                searchPressed = false; // PAL_ClearKeyState clears transient presses.
                Phase = DynamicEventPhase.Exploring;
                return UpdateExploringTick(ticksMilliseconds);
            default:
                return UpdateExploringTick(ticksMilliseconds);
        }
    }

    private bool UpdateTriggerTick(uint ticksMilliseconds)
    {
        var trigger = Trigger!;
        switch (trigger.Phase)
        {
            case TriggerScriptPhase.WaitingForSceneWait:
            {
                // script.c 0x0009: one real scene update per waited frame. The trigger checks
                // (operand1) gate the vanish countdowns; autos always run (play.c PAL_GameUpdate).
                var wait = trigger.PendingSceneWait!;
                if (!world.EnteringScene)
                {
                    if (wait.RunTriggers)
                    {
                        world.CountVanishTimes();
                        world.RestoreNegativeStates();
                    }
                    if (!world.EnteringScene) RunAutoScripts();
                }
                if (wait.UpdateGestures) CycleLeaderGesture();
                ApplyWorld();
                trigger.AcknowledgeSceneWait(wait.Id);
                return true;
            }
            case TriggerScriptPhase.WaitingForMovement:
            {
                // script.c 0x0010 inside a trigger call: the walk advances one step per due tick;
                // the rest of the world stays frozen (the trigger call owns the frame).
                var movement = trigger.PendingMovement!;
                bool arrived = world.WalkTowards(movement.ObjectId, movement.TargetX, movement.TargetY, 3);
                ApplyWorld();
                if (arrived) trigger.AcknowledgeMovement(movement.Id, true);
                return true;
            }
            case TriggerScriptPhase.Completed:
                CompleteTrigger(ticksMilliseconds);
                return true;
            default:
                return false; // display/confirm/transition/battle/lost-reload: the world stays frozen.
        }
    }

    private bool UpdateExploringTick(uint ticksMilliseconds)
    {
        // play.c PAL_GameUpdate(TRUE): fEnteringScene short-circuits the entire tick.
        if (world.EnteringScene) return false;

        // Loop 1: vanish countdowns, hidden-state restoration, and Touch triggers (TriggerMode >= 4).
        int viewportX = world.Leader.X - 160, viewportY = world.Leader.Y - 112;
        foreach (var obj in world.Objects)
        {
            if (obj.VanishTime != 0)
            {
                obj.VanishTime += obj.VanishTime < 0 ? 1 : -1;
                continue;
            }
            if (obj.State < 0)
            {
                if (obj.X < viewportX || obj.X > viewportX + 320 || obj.Y < viewportY || obj.Y > viewportY + 320)
                {
                    obj.State = Math.Abs(obj.State);
                    obj.CurrentFrame = 0;
                }
            }
            else if (obj.State > 0 && obj.TriggerMode >= 4)
            {
                int threshold = (obj.TriggerMode - 4) * 32 + 16;
                if (Math.Abs(world.Leader.X - obj.X) + Math.Abs(world.Leader.Y - obj.Y) * 2 < threshold)
                {
                    if (obj.Initial.SpriteFrames > 0)
                    {
                        obj.CurrentFrame = 0;
                        int xOffset = world.Leader.X - obj.X, yOffset = world.Leader.Y - obj.Y;
                        obj.Direction = xOffset > 0 ? (yOffset > 0 ? 3 : 2) : (yOffset > 0 ? 0 : 1);
                    }
                    searchPressed = false; // PAL_ClearKeyState
                    if (obj.TriggerEntry != 0)
                    {
                        ApplyWorld();
                        PendingTrigger = CreateTriggerRequest(obj);
                        Phase = DynamicEventPhase.Trigger;
                        return true;
                    }
                }
            }
        }

        if (world.EnteringScene) return true;
        RunAutoScripts();
        ApplyWorld();
        if (world.EnteringScene || Phase == DynamicEventPhase.Trigger
            || PendingAutoTransition is not null || PendingAutoLostReload is not null)
            return true;

        bool changed = input.Update(ticksMilliseconds);
        if (changed) world.Leader = Current.Leader; // the walk moved the party; the world tracks it

        bool search = searchPressed;
        searchPressed = false;
        if (search && exploration.FindSearchTarget() is { } hit)
        {
            var searched = world.Find(hit.ObjectId)!;
            if (searched.Initial.SpriteFrames * 4 > searched.CurrentFrame)
            {
                searched.CurrentFrame = 0; // PAL_Search: standing gesture, facing the party.
                searched.Direction = (Current.Leader.Direction + 2) % 4;
                ApplyWorld();
            }
            if (searched.TriggerEntry != 0)
            {
                PendingTrigger = CreateTriggerRequest(searched);
                Phase = DynamicEventPhase.Trigger;
            }
            return true;
        }
        return changed;
    }

    private DynamicEventTriggerRequest CreateTriggerRequest(DynamicEventObject obj)
    {
        if (entry is not null && entry.OwnerId == obj.Id && entry.SourceAddress == obj.TriggerEntry)
            return new(Guid.NewGuid(), entry.FileId, entry.Id, obj.Id, entry.SourceAddress);
        var named = events.Entries.FirstOrDefault(e =>
            e.OwnerType == "eventObject" && e.OwnerId == obj.Id && e.Slot == "wTriggerScript" && e.SourceAddress == obj.TriggerEntry);
        if (named is not null)
            return new(Guid.NewGuid(), named.FileId, named.Id, obj.Id, named.SourceAddress);
        var pos = events.CommandAt(obj.TriggerEntry).Position;
        return new(Guid.NewGuid(), pos.FileId, pos.Label, obj.Id, obj.TriggerEntry);
    }

    private void CompleteTrigger(uint ticksMilliseconds)
    {
        // The parked outer call's return entry (script.c wNextScriptEntry) and its success flag
        // are both saved; the searched/touched object keeps the entry for the next interaction.
        // Auto-initiated 0x0004 calls do NOT overwrite the object's wTriggerScript.
        var trigger = Trigger!;
        if (triggerWritesBackEntry && world.Find(trigger.Caller) is { } callerObj)
            callerObj.TriggerEntry = trigger.ReturnEntry;
        LastScriptSuccess = trigger.ScriptSuccess;
        if (trigger.Music is { } music) Music = music;
        if (trigger.FadedToRed) FadedToRed = true;
        Trigger = null;
        triggerWritesBackEntry = true;
        boundCall = Guid.Empty;
        PendingTrigger = null;
        Phase = DynamicEventPhase.Returning;
        returnDeadline = unchecked(ticksMilliseconds + 50);
    }

    private void RunAutoScripts()
    {
        bool wasInTrigger = Phase == DynamicEventPhase.Trigger;
        foreach (var obj in world.Objects)
        {
            if (world.EnteringScene || PendingAutoTransition is not null || PendingAutoLostReload is not null)
                return;
            if (!wasInTrigger && Phase == DynamicEventPhase.Trigger)
                return;
            if (obj.State <= 0 || obj.VanishTime != 0 || obj.AutoEntry == 0) continue;
            obj.AutoEntry = RunAutoOneTick(obj);
            if (world.EnteringScene) return;
        }
    }

    /// <summary>play.c PAL_RunAutoScript: one instruction per tick; jumps continue in the same
    /// tick; the returned address is written back to the object's auto entry.</summary>
    private int RunAutoOneTick(DynamicEventObject obj)
    {
        int address = obj.AutoEntry;
        while (address != 0)
        {
            var command = events.CommandAt(address);
            switch (command.Op)
            {
                case "end" when command.Mode == "keep":
                    return address;
                case "end" when command.Mode == "advance":
                    return Next(address);
                case "end" when command.Mode == "redirect":
                    if (AutoIdleGate(obj, command.Limit)) return events.ResolveControlTarget(command);
                    return Next(address);
                case "goto":
                    if (AutoIdleGate(obj, command.Limit)) { address = events.ResolveControlTarget(command); continue; }
                    return Next(address);
                case "call":
                {
                    // script.c 0x0004 in PAL_RunAutoScript: PAL_RunTriggerScript(operand[0], operand[1] ? operand[1] : wEventObjectID); wScriptEntry++;
                    int target = events.ResolveControlTarget(command);
                    int nextAddress = Next(address);
                    if (target != 0)
                    {
                        int calleeCaller = command.EventObjectId != 0 ? command.EventObjectId : obj.Id;
                        var trigger = new TriggerScriptSession(events, language, world,
                            cashLiveState: cashLiveState, inventoryLiveState: inventoryLiveState, random: random);
                        trigger.StartAtAddress(target, calleeCaller);
                        if (trigger.Phase == TriggerScriptPhase.Completed)
                        {
                            LastScriptSuccess = trigger.ScriptSuccess;
                            if (trigger.Music is { } music) Music = music;
                            if (trigger.FadedToRed) FadedToRed = true;
                        }
                        else
                        {
                            Trigger = trigger;
                            triggerWritesBackEntry = false;
                            boundCall = trigger.CallId;
                            Phase = DynamicEventPhase.Trigger;
                        }
                    }
                    return nextAddress;
                }
                case "randomJump" when random is not null:
                {
                    // script.c 3577-3593: draw >= rate jumps in same tick if target != 0, or stays at current address if target == 0.
                    if (random.NextInclusive(1, 100) >= command.Rate)
                    {
                        int target = command.TargetAddress!.Value;
                        if (target != 0) { address = target; continue; }
                        return address;
                    }
                    return Next(address);
                }
                case "waitUpdate":
                    if (++obj.AutoIdleCount >= (command.Frames == 0 ? 1 : command.Frames)) { obj.AutoIdleCount = 0; return Next(address); }
                    return address;
                case "advanceEntry":
                    if (command.Source.Opcode != 0x00A7)
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command 'advanceEntry' 0x{command.Source.Opcode:X4}.");
                    return Next(address);
                case "showDialog":
                    // script.c 3635-3638: DOS mode skips 0xFFFF in PAL_RunAutoScript.
                    return Next(address);
                default:
                {
                    var ctx = new SharedExecutionContext
                    {
                        IsTrigger = false,
                        Caller = obj.Id,
                        World = world,
                        CashLiveState = cashLiveState,
                        InventoryLiveState = inventoryLiveState,
                        Random = random,
                        SetMusic = music => Music = music,
                        SetFadedToRed = () => FadedToRed = true,
                        MarkFailed = () => LastScriptSuccess = false,
                        SetScriptSuccess = ok => LastScriptSuccess = ok,
                        RoleLiveState = roleLiveState,
                        EquipmentState = equipmentState,
                        PartyPoisons = partyPoisons,
                        ObjectTable = objectTable,
                        StoreZeroItems = storeZeroItems
                    };
                    if (!SharedScriptInterpreter.TryExecute(command, in ctx, out var outcome))
                        throw new InvalidDataException($"{command.Position}: unsupported auto-script command '{command.Op}'.");
                    if (outcome.LostReload is { } reload)
                    {
                        PendingAutoLostReload = reload;
                        return 0;
                    }
                    if (outcome.Transition is { } transition)
                        PendingAutoTransition = transition;
                    return outcome.NextAddress;
                }
            }
        }
        return 0;
    }

    // The shared per-object idle counter: gate passes (and keeps counting) until the limit; the
    // first gate failure resets the counter and falls through (script.c 0x0002/0x0003).
    private static bool AutoIdleGate(DynamicEventObject obj, int limit) => limit == 0 || ++obj.AutoIdleCount < limit;
    private int Next(int address) => events.CommandAt(address).NextAddress ?? 0;

    private void CycleLeaderGesture() =>
        world.Leader = world.Leader with { StepPhase = (world.Leader.StepPhase + 1) % 4 };

    private StaticSceneRules BuildRules() => exploration.Rules.WithObjects(world.Objects.Select(ObjectView));

    // #226: internal so the world restore plan reuses the exact projection the live dynamic
    // session applies — the restored view and the live view can never drift apart.
    internal static SceneObject ObjectView(DynamicEventObject obj) => obj.Initial with
    {
        X = (ushort)obj.X, Y = (ushort)obj.Y, Direction = (ushort)obj.Direction, CurrentFrame = (ushort)obj.CurrentFrame,
        State = (short)obj.State, VanishTime = (short)obj.VanishTime,
        TriggerMode = (ushort)obj.TriggerMode, TriggerEntry = (ushort)obj.TriggerEntry, AutoEntry = (ushort)obj.AutoEntry,
    };

    private void ApplyWorld() => exploration.ReplaceRules(BuildRules(), world.Leader);
}

/// <summary>Mutable party HP/MP words for one role (script.c 0x001D/0x0022 writes).</summary>
public sealed class DynamicRoleVitals(int hp, int maxHp, int mp, int maxMp)
{
    private readonly RoleLiveState? owner;
    private readonly int roleId;
    private int hp = hp;
    private int mp = mp;

    internal DynamicRoleVitals(RoleLiveState owner, int roleId) : this(0, 0, 0, 0)
    {
        this.owner = owner;
        this.roleId = roleId;
    }

    public int Hp
    {
        get => owner is null ? hp : owner.Roles[roleId].Hp;
        internal set { if (owner is null) hp = value; else owner.SetVitals(roleId, value, Mp); }
    }
    public int MaxHp => owner is null ? maxHp : owner.Roles[roleId].MaxHp;
    public int Mp
    {
        get => owner is null ? mp : owner.Roles[roleId].Mp;
        internal set { if (owner is null) mp = value; else owner.SetVitals(roleId, Hp, value); }
    }
    public int MaxMp => owner is null ? maxMp : owner.Roles[roleId].MaxMp;
}
