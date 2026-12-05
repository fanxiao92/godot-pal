using Pal.Core.Events;

namespace Pal.Core.Battle;

/// <summary>Private script-observable values. Presentation and future world merges receive explicit
/// effects; this owner has no exploration session, resource loader, canvas, clock or world callback.</summary>
internal sealed class BattleScriptState
{
    private BattleScriptSnapshot state;
    private readonly Dictionary<int, BattleEventObject> objects;
    private readonly Dictionary<int, BattleSceneScript> scenes;
    private readonly List<BattleScriptEffect> effects = new();
    internal Dictionary<(int ObjectId, int SlotIndex), int> ObjectScripts { get; }
    internal IReadOnlyList<int> PartyRoles { get; private set; }
    internal int LeaderRoleId { get; private set; }
    internal int EffectiveSceneId => state.EffectiveSceneId;
    internal int CollectValue { get => state.CollectValue; set => state = state with { CollectValue = value }; }
    internal bool AutoBattle { get => state.AutoBattle; set => state = state with { AutoBattle = value }; }
    internal IReadOnlyList<BattleScriptEffect> Effects => Array.AsReadOnly(effects.ToArray());

    internal BattleScriptState(BattleScriptSnapshot source,
        Dictionary<(int ObjectId, int SlotIndex), int> objectScripts, IReadOnlyList<int> partyRoles, int leaderRoleId)
    {
        state = source;
        objects = source.Objects.ToDictionary(x => x.Id);
        scenes = source.SceneScripts.ToDictionary(x => x.SceneId);
        ObjectScripts = objectScripts;
        PartyRoles = Array.AsReadOnly(partyRoles.ToArray());
        LeaderRoleId = leaderRoleId;
    }

    internal BattleScriptSnapshot Capture(int caller, int lastCaller) => state with
    {
        Caller = caller, LastCaller = lastCaller,
        Objects = Array.AsReadOnly(objects.Values.OrderBy(o => o.Id).ToArray()),
        SceneScripts = Array.AsReadOnly(scenes.Values.OrderBy(s => s.SceneId).ToArray()),
        ActiveObjectIds = Array.AsReadOnly(state.ActiveObjectIds.ToArray()),
        PartyTrail = Array.AsReadOnly(state.PartyTrail.ToArray())
    };
    internal bool HasObject(int id) => objects.ContainsKey(id);
    internal int GetSceneOnTeleport(int scene) => scenes.GetValueOrDefault(scene)?.OnTeleport ?? 0;
    internal bool TakeIdleGate(int caller, int limit, TriggerPosition position)
    {
        if (limit == 0) return true;
        var owner = Require(caller, position);
        int next = owner.TriggerIdleCount + 1;
        bool taken = next < limit;
        objects[caller] = owner with { TriggerIdleCount = taken ? next : 0 };
        return taken;
    }
    private BattleEventObject Require(int id, TriggerPosition position) => objects.GetValueOrDefault(id)
        ?? throw new InvalidDataException($"{position}: missing setup event object {id}.");

    internal bool TryExecute(TriggerCommand command, in SharedExecutionContext context, out SharedExecutionOutcome outcome)
    {
        int next = command.NextAddress ?? 0;
        int id = command.EventObjectId is 0 or 65535 ? context.Caller : command.EventObjectId;
        outcome = new(next);
        switch (command.Op)
        {
            case "sceneMatchJump":
                outcome = new(EffectiveSceneId == command.SceneId ? command.TargetAddress!.Value : next);
                return true;
            case "stateMatchJump":
                outcome = new(Require(id, command.Position).State == command.State ? command.TargetAddress!.Value : next);
                return true;
            case "setObjectScript":
                ObjectScripts[(command.ObjectId, command.SlotIndex)] = command.Value;
                break;
            case "setParty":
                int[] nextParty = new[] { command.Role0, command.Role1, command.Role2 }
                    .Where(role => role != 0).Select(role => role - 1).ToArray();
                if (nextParty.Length == 0) nextParty = [0];
                context.PartyPoisons?.ResetForPartyChange(nextParty);
                PartyRoles = Array.AsReadOnly(nextParty);
                LeaderRoleId = nextParty[0];
                context.ReplayEquipments?.Invoke();
                break;
            case "setState":
                if (command.EventObjectId != 0)
                    objects[id] = Require(id, command.Position) with { State = command.State };
                break;
            case "hide":
                var hidden = Require(context.Caller, command.Position);
                objects[hidden.Id] = hidden with { State = -hidden.State, VanishTime = command.Frames == 0 ? 800 : command.Frames };
                break;
            case "setStateRange":
                for (int objectId = command.EventObjectId; objectId <= command.ToEventObjectId; objectId++)
                    objects[objectId] = Require(objectId, command.Position) with { State = command.State };
                break;
            case "setAutoEntry":
                if (command.EventObjectId != 0)
                    objects[id] = Require(id, command.Position) with { AutoEntry = command.Value };
                break;
            case "setTriggerEntry":
                if (command.EventObjectId != 0)
                    objects[id] = Require(id, command.Position) with { TriggerEntry = command.Value };
                break;
            case "setTriggerMode":
                if (command.EventObjectId != 0)
                    objects[id] = Require(id, command.Position) with { TriggerMode = command.TriggerModeWord };
                break;
            case "setSceneScripts":
                if (command.SceneId != 0)
                {
                    var previous = scenes.GetValueOrDefault(command.SceneId) ?? new(command.SceneId, 0, 0);
                    bool clear = command.OnEnter == 0 && command.OnTeleport == 0;
                    scenes[command.SceneId] = previous with
                    {
                        OnEnter = clear || command.OnEnter != 0 ? command.OnEnter : previous.OnEnter,
                        OnTeleport = clear || command.OnTeleport != 0 ? command.OnTeleport : previous.OnTeleport
                    };
                }
                break;
            case "changeScene":
                if (command.SceneId is < 1 or > 300 || command.SceneId == state.EffectiveSceneId) return true;
                state = state with { EffectiveSceneId = command.SceneId, LeaderLayer = 0 };
                break;
            case "pauseEnemyChasing":
            case "speedUpEnemyChasing":
                state = state with { ChaseSpeedChangeCycles = command.Frames,
                    ChaseRange = command.Op == "pauseEnemyChasing" ? 0 : 3 };
                break;
            case "notFacingObjectJump":
            {
                bool active = state.ActiveObjectIds.Contains(command.EventObjectId);
                var obj = active ? Require(command.EventObjectId, command.Position) : null;
                int x = (obj?.X ?? 0) + (state.LeaderDirection is 0 or 1 ? 16 : -16) - state.LeaderX;
                int y = (obj?.Y ?? 0) + (state.LeaderDirection is 1 or 2 ? 8 : -8) - state.LeaderY;
                bool facing = obj is not null && Math.Abs(x) + Math.Abs(y * 2) < command.ZoneUnits * 32 + 16 && obj.State > 0;
                if (facing && command.ZoneUnits > 0)
                    objects[obj!.Id] = obj with { TriggerMode = 5 + command.ZoneUnits };
                if (!facing) context.MarkFailed();
                outcome = new(facing ? next : command.TargetAddress!.Value);
                return true;
            }
            case "objectOutOfZoneJump":
            {
                bool active = state.ActiveObjectIds.Contains(command.EventObjectId);
                if (!active)
                {
                    context.MarkFailed();
                    outcome = new(command.TargetAddress!.Value);
                    return true;
                }
                var owner = Require(context.Caller, command.Position);
                var target = Require(command.EventObjectId, command.Position);
                bool inZone = Math.Abs(owner.X - target.X) + Math.Abs((owner.Y - target.Y) * 2)
                    < command.ZoneUnits * 32 + 16;
                if (!inZone) context.MarkFailed();
                outcome = new(inZone ? next : command.TargetAddress!.Value);
                return true;
            }
            case "moveViewport":
                int? viewportWait = null;
                if (command.OffsetX == 0 && command.OffsetY == 0)
                {
                    state = state with { PartyOffsetX = 160, PartyOffsetY = 112 };
                    if (command.Frames != 65535) viewportWait = 0;
                }
                else if (command.Frames == 65535)
                    state = state with
                    {
                        PartyOffsetX = state.LeaderX - (unchecked((ushort)command.OffsetX) * 32 - 160),
                        PartyOffsetY = state.LeaderY - (unchecked((ushort)command.OffsetY) * 16 - 112)
                    };
                else
                {
                    int steps = Math.Max(1, (int)(short)command.Frames);
                    viewportWait = steps;
                    state = state with { PartyOffsetX = state.PartyOffsetX - command.OffsetX * steps,
                        PartyOffsetY = state.PartyOffsetY - command.OffsetY * steps };
                }
                if (viewportWait is int wait)
                    outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op, wait));
                break;
            case "redraw":
            case "fadeOut":
            case "fadeIn":
            case "sceneFade":
            case "fadeScene":
            case "fadeToScene":
            case "toggleDayNightPalette":
            case "colorFade":
                int transitionParameter = command.Op switch
                {
                    "redraw" => (command.Frames == 0 ? 1 : command.Frames) * 60,
                    "fadeOut" or "colorFade" => command.FadeOutDelay == 0 ? 1 : command.FadeOutDelay,
                    "fadeIn" => (short)command.FadeOutDelay > 0 ? command.FadeOutDelay : 1,
                    "sceneFade" => command.Amount == 0 ? 1 : command.Amount,
                    "fadeScene" => command.FadeSpeed,
                    "fadeToScene" => 2,
                    "toggleDayNightPalette" => command.Value != 0 ? 0 : 1,
                    _ => throw new InvalidOperationException("Unknown transition.")
                };
                outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op, transitionParameter));
                break;
            case "setBattlefield":
                state = state with { Battlefield = command.Frames };
                break;
            case "setPartyPos":
            {
                int x = unchecked((short)(command.TileX * 32 + command.Layer * 16));
                int y = unchecked((short)(command.TileY * 16 + command.Layer * 8));
                int dx = state.LeaderDirection is 0 or 1 ? 16 : -16;
                int dy = state.LeaderDirection is 1 or 2 ? 8 : -8;
                state = state with { LeaderX = x, LeaderY = y,
                    PartyTrail = Array.AsReadOnly(Enumerable.Range(0, 5)
                        .Select(i => new PartyTrailSlot(x + i * dx, y + i * dy, state.LeaderDirection)).ToArray()) };
                break;
            }
            case "setPartyFacing":
                state = state with { LeaderDirection = command.Direction,
                    LeaderStepPhase = command.MemberIndex == 0 ? 0 : state.LeaderStepPhase };
                break;
            case "setObjectPosition":
                objects[id] = Require(id, command.Position) with { X = command.TileX, Y = command.TileY };
                break;
            case "setObjectPositionRelativeToParty":
                objects[id] = Require(id, command.Position) with
                {
                    X = unchecked((ushort)(state.LeaderX + command.OffsetX)),
                    Y = unchecked((ushort)(state.LeaderY + command.OffsetY))
                };
                break;
            case "setObjectGesture":
                objects[context.Caller] = Require(context.Caller, command.Position) with { CurrentFrame = command.Frame, Direction = 0 };
                break;
            case "setObjectFacing":
                if (command.EventObjectId == 0) return true;
                objects[id] = Require(id, command.Position) with { CurrentFrame = command.Frame, Direction = command.Direction };
                break;
            case "setObjectLayer":
                objects[id] = Require(id, command.Position) with { Layer = command.State };
                break;
            case "moveObject":
                var moved = Require(id, command.Position);
                objects[id] = moved with { X = unchecked((ushort)(moved.X + command.OffsetX)),
                    Y = unchecked((ushort)(moved.Y + command.OffsetY)) };
                break;
            case "syncState":
                if (Require(id, command.Position).State == command.State)
                    objects[context.Caller] = Require(context.Caller, command.Position) with { State = command.State };
                break;
            case "nullifyObject":
                objects[context.Caller] = Require(context.Caller, command.Position) with { VanishTime = -15 };
                break;
            case "gatherParty":
                state = state with { LeaderStepPhase = 0, PartyTrail = Array.AsReadOnly(Enumerable.Repeat(
                    new PartyTrailSlot(state.LeaderX, state.LeaderY, state.LeaderDirection), 5).ToArray()) };
                break;
            case "setPlayerSprite":
                if (context.RoleLiveState?.Roles.ContainsKey(command.Role0) == true)
                    context.RoleLiveState.SetField(command.Role0, 2, command.Value);
                break;
            case "changeSceneMap":
            case "setFollower":
            case "shakeScreen":
            case "waveScreen":
            case "useDayPalette":
            case "useNightPalette":
            case "setPalette":
            case "backupScreen":
                break;
            default: return false;
        }
        effects.Add(new(effects.Count + 1, command.Position.SourceAddress, command.Op,
            BattleSetupJson.Canonical(command.Content)));
        return true;
    }
}
