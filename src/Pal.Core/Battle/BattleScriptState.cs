using Pal.Core.Events;
using Pal.Core.Cutscene;
using Pal.Core.Exploration;
using Pal.Core.Audio;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>A private script value domain shared by nested calls in one battle. It has no world,
/// presentation owner or random stream; the caller supplies those battle-local rule owners.</summary>
public sealed class BattleScriptContext
{
    internal BattleScriptState State { get; }

    public BattleScriptContext(BattleStateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var script = state.Script with
        {
            Objects = Array.AsReadOnly(state.Script.Objects.ToArray()),
            SoundRequests = Array.AsReadOnly(state.Script.SoundRequests.ToArray()),
            Screen = state.Script.Screen with { BufferOperations = Array.AsReadOnly(state.Script.Screen.BufferOperations.ToArray()) },
            SceneScripts = Array.AsReadOnly(state.Script.SceneScripts.ToArray()),
            ActiveObjectIds = Array.AsReadOnly(state.Script.ActiveObjectIds.ToArray()),
            PartyTrail = Array.AsReadOnly(state.Script.PartyTrail.ToArray()),
            Followers = Array.AsReadOnly(state.Script.Followers.ToArray()),
            PartyMemberPoses = Array.AsReadOnly(state.Script.PartyMemberPoses.ToArray()),
            SceneMaps = Array.AsReadOnly(state.Script.SceneMaps.ToArray()),
            PlayerSprites = Array.AsReadOnly(state.Script.PlayerSprites.ToArray()),
            Collision = FreezeCollision(state.Script.Collision)
        };
        State = new(script, state.ObjectScripts.ToDictionary(row => (row.ObjectId, row.SlotIndex), row => row.Entry),
            state.PartyRoleIds, state.LeaderRoleId);
    }

    public BattleScriptSnapshot Capture(int caller, int lastCaller) => State.Capture(caller, lastCaller);
    public IReadOnlyDictionary<(int ObjectId, int SlotIndex), int> ObjectScripts =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<(int ObjectId, int SlotIndex), int>(
            State.ObjectScripts.ToDictionary(pair => pair.Key, pair => pair.Value));

    internal static BattleCollisionSnapshot? FreezeCollision(BattleCollisionSnapshot? source) => source is null ? null :
        new(Array.AsReadOnly(source.MapCells.ToArray()), Array.AsReadOnly(source.Objects.ToArray()));
}

/// <summary>Private script-observable values. Presentation and future world merges receive explicit
/// effects; this owner has no exploration session, resource loader, canvas, clock or world callback.</summary>
internal sealed class BattleScriptState
{
    private BattleScriptSnapshot state;
    private readonly Dictionary<int, BattleEventObject> objects;
    private readonly Dictionary<int, BattleSceneScript> scenes;
    private readonly Dictionary<int, int> sceneMaps;
    private readonly Dictionary<int, int> playerSprites;
    private readonly List<BattleScriptEffect> effects = new();
    private readonly AudioStateMachine audio = new();
    internal Dictionary<(int ObjectId, int SlotIndex), int> ObjectScripts { get; }
    internal IReadOnlyList<int> PartyRoles { get; private set; }
    internal int LeaderRoleId { get; private set; }
    internal int EffectiveSceneId => state.EffectiveSceneId;
    internal int CollectValue { get => state.CollectValue; set => state = state with { CollectValue = value }; }
    internal bool AutoBattle { get => state.AutoBattle; set => state = state with { AutoBattle = value }; }
    internal TriggerDialogueContext DialogueContext => state.DialogueContext;
    internal BattlePaletteState Palette => state.Palette;
    internal void CaptureOwnedGlobals(TriggerScriptSession trigger) => state = state with
    {
        DialogueContext = trigger.Context, ScriptSuccess = trigger.ScriptSuccess,
        Music = trigger.Music, FadedToRed = trigger.FadedToRed, ScreenRestoreCount = trigger.ScreenRestoreCount
    };
    internal void BackupScreen() => state = state with { Screen = state.Screen.Backup() };
    internal void RestoreScreen() => state = state with { Screen = state.Screen.Restore() };
    internal void CompleteRngPlayback() => state = state with
        { Palette = state.Palette with { NeedToFadeIn = false } };
    internal IReadOnlyList<BattleScriptEffect> Effects => Array.AsReadOnly(effects.ToArray());

    internal BattleScriptState(BattleScriptSnapshot source,
        Dictionary<(int ObjectId, int SlotIndex), int> objectScripts, IReadOnlyList<int> partyRoles, int leaderRoleId)
    {
        state = source;
        audio.RestoreScriptState(source.Audio);
        objects = source.Objects.ToDictionary(x => x.Id);
        scenes = source.SceneScripts.ToDictionary(x => x.SceneId);
        sceneMaps = source.SceneMaps.ToDictionary(row => row.SceneId, row => row.MapId);
        playerSprites = source.PlayerSprites.ToDictionary(row => row.RoleId, row => row.SpriteNum);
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
        PartyTrail = Array.AsReadOnly(state.PartyTrail.ToArray()),
        Followers = Array.AsReadOnly(state.Followers.ToArray()),
        PartyMemberPoses = Array.AsReadOnly(state.PartyMemberPoses.ToArray()),
        SceneMaps = Array.AsReadOnly(sceneMaps.OrderBy(pair => pair.Key).Select(pair => new BattleSceneMap(pair.Key, pair.Value)).ToArray()),
        PlayerSprites = Array.AsReadOnly(playerSprites.OrderBy(pair => pair.Key).Select(pair => new BattlePlayerSprite(pair.Key, pair.Value)).ToArray()),
        Collision = BattleScriptContext.FreezeCollision(state.Collision),
        Screen = state.Screen with { BufferOperations = Array.AsReadOnly(state.Screen.BufferOperations.ToArray()) }
    };
    internal bool HasObject(int id) => objects.ContainsKey(id);
    internal int GetSceneOnTeleport(int scene) => scenes.GetValueOrDefault(scene)?.OnTeleport ?? 0;
    internal bool IsAtTarget(TriggerMovementRequest request) => request.Kind == TriggerMovementKind.NpcWalk
        ? objects.TryGetValue(request.ObjectId, out var obj) && obj.X == request.TargetX && obj.Y == request.TargetY
        : state.LeaderX == request.TargetX && state.LeaderY == request.TargetY;

    internal void RequireBasicUpdateOwner(TriggerPosition position)
    {
        if (state.UpdatePolicy != BattleScriptUpdatePolicy.Basic)
            throw new InvalidDataException($"{position}: battle script updates require an explicit Basic update owner.");
    }

    internal void StepSceneWait(TriggerSceneWaitRequest request)
    {
        RequireBasicUpdateOwner(request.Position);
        if (request.RunTriggers)
        {
            int viewportX = state.LeaderX - state.PartyOffsetX;
            int viewportY = state.LeaderY - state.PartyOffsetY;
            foreach (int id in state.ActiveObjectIds)
            {
                var obj = objects[id];
                var restored = ScriptWorldUpdateRules.RestoreNegativeState(obj.State, obj.CurrentFrame,
                    obj.X, obj.Y, viewportX, viewportY);
                objects[id] = obj with { VanishTime = ScriptWorldUpdateRules.CountVanishTime(obj.VanishTime),
                    State = restored.State, CurrentFrame = restored.Frame };
            }
        }
        if (request.UpdateGestures) state = state with { LeaderStepPhase = (state.LeaderStepPhase + 1) % 4 };
    }

    internal bool StepMovement(TriggerMovementRequest request)
    {
        if (request.Kind != TriggerMovementKind.NpcWalk)
        {
            bool partyArrived;
            if (request.Kind == TriggerMovementKind.PartyWalk)
            {
                var next = PartyMovementRules.Towards(CapturePartyMovement(), request.TargetX, request.TargetY, request.Speed, CollisionRules());
                RestorePartyMovement(next.Party);
                partyArrived = next.Arrived;
            }
            else
            {
                var mount = Require(request.ObjectId, request.Position);
                var next = PartyMovementRules.RideTowards(CapturePartyMovement(),
                    new(mount.X, mount.Y, mount.Direction, mount.CurrentFrame), request.TargetX, request.TargetY, request.Speed, CollisionRules());
                RestorePartyMovement(next.Party);
                objects[mount.Id] = mount with { X = next.Mount.X, Y = next.Mount.Y };
                partyArrived = next.Arrived;
            }
            NotifyWorldChanged();
            int cycles = state.ChaseSpeedChangeCycles;
            state = state with { FrameNumber = unchecked(state.FrameNumber + 1),
                ChaseSpeedChangeCycles = cycles > 0 ? cycles - 1 : cycles,
                ChaseRange = cycles == 1 ? 1 : state.ChaseRange };
            return partyArrived;
        }
        var obj = Require(request.ObjectId, request.Position);
        bool arrived = false;
        if (!request.UseFrameParity || NpcMovementRules.CanStep(request.ObjectId, state.FrameNumber))
        {
            var next = NpcMovementRules.Towards(new(obj.X, obj.Y, obj.Direction, obj.CurrentFrame),
                request.TargetX, request.TargetY, request.Speed, obj.SpriteFrames);
            objects[obj.Id] = obj with { X = next.Pose.X, Y = next.Pose.Y,
                Direction = next.Pose.Direction, CurrentFrame = next.Pose.Frame };
            if (next.Stepped) NotifyWorldChanged();
            arrived = next.Arrived;
        }
        if (request.UseFrameParity) state = state with { FrameNumber = unchecked(state.FrameNumber + 1) };
        return arrived;
    }
    private PartyMovementValues CapturePartyMovement() => new(state.LeaderX, state.LeaderY, state.LeaderDirection,
        state.LeaderLayer, state.LeaderStepPhase, state.PartyTrail, PartyRoles, state.Followers, state.PartyMemberPoses, state.IsPartyWalking);

    private void RestorePartyMovement(PartyMovementValues value) => state = state with
    {
        LeaderX = value.X, LeaderY = value.Y, LeaderDirection = value.Direction, LeaderLayer = value.Layer,
        LeaderStepPhase = value.StepPhase, PartyTrail = value.Trail, PartyMemberPoses = value.Members,
        IsPartyWalking = value.Walking
    };
    private StaticSceneRules? CollisionRules() => state.Collision is not { } collision ? null :
        new(new SceneMap(0, collision.MapCells), collision.Objects.Select(row => new SceneObject(
            unchecked((ushort)row.Id), unchecked((ushort)row.X), unchecked((ushort)row.Y), unchecked((short)row.State),
            0, 0, 0, 0, 0, 0)));

    private void NotifyWorldChanged()
    {
        if (!state.RefreshCollisionObjects || state.Collision is null) return;
        state = state with { Collision = state.Collision with
        {
            Objects = Array.AsReadOnly(state.ActiveObjectIds.Select(id => objects[id]).Select(obj =>
                new BattleCollisionObject(obj.Id, unchecked((ushort)obj.X), unchecked((ushort)obj.Y), obj.State)).ToArray())
        } };
    }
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
            case "setMusic":
            case "setBattleMusic":
            case "playSound":
            case "stopMusic":
            case "playCdMusic":
                ScriptAudioIntent.FromCommand(command)!.ApplyTo(audio);
                state = state with { Audio = audio.CaptureScriptState() };
                if (command.Op == "setMusic") context.SetMusic(new(command.MusicId, command.MusicMode));
                else if (command.Op == "stopMusic")
                {
                    context.SetMusic(new(0, 0));
                    state = state with { LastStopMusic = new(command.Position, command.Frames == 0 ? 2 : command.Frames * 3) };
                }
                else if (command.Op == "playCdMusic")
                {
                    context.SetMusic(new(command.MusicId, 0));
                    state = state with { LastCdMusic = new(command.Position, command.Amount, command.MusicId) };
                }
                else if (command.Op == "playSound")
                    state = state with { SoundRequests = Array.AsReadOnly(state.SoundRequests.Append(new(command.Position, command.Value)).ToArray()) };
                break;
            case "placeUsedItem":
                if (NpcMovementRules.PlaceInFront(state.ActiveObjectIds.Contains(command.EventObjectId),
                    state.LeaderX, state.LeaderY, state.LeaderDirection, CollisionRules()) is { } placed)
                {
                    var itemObject = Require(command.EventObjectId, command.Position);
                    objects[itemObject.Id] = itemObject with { X = placed.X, Y = placed.Y, State = command.State };
                    NotifyWorldChanged();
                    return true;
                }
                context.MarkFailed();
                outcome = new(command.TargetAddress!.Value);
                return true;
            case "chasePlayer":
                var chasing = Require(context.Caller, command.Position);
                var chased = NpcMovementRules.Chase(new(chasing.X, chasing.Y, chasing.Direction, chasing.CurrentFrame),
                    chasing.Id, chasing.SpriteFrames, state.LeaderX, state.LeaderY, state.ChaseRange, state.FrameNumber,
                    command.ZoneUnits, command.Speed, command.Floating != 0, CollisionRules(), context.Random);
                objects[chasing.Id] = chasing with { X = chased.X, Y = chased.Y,
                    Direction = chased.Direction, CurrentFrame = chased.Frame };
                break;
            case "partyWalkToSlow":
            case "partyWalkTo":
            case "partyWalkToFast":
            case "rideEventObjectSlow":
            case "rideEventObject":
            case "rideEventObjectFast":
            {
                RequireBasicUpdateOwner(command.Position);
                bool ride = command.Op.StartsWith("ride", StringComparison.Ordinal);
                int partySpeed = command.Op switch
                {
                    "partyWalkToSlow" or "rideEventObjectSlow" => 2,
                    "partyWalkTo" or "rideEventObject" => 4, _ => 8
                };
                int partyTargetX = command.TileX * 32 + command.Layer * 16;
                int partyTargetY = command.TileY * 16 + command.Layer * 8;
                var partyMovement = new TriggerMovementRequest(Guid.NewGuid(), command.Position, ride ? context.Caller : 0,
                    partyTargetX, partyTargetY, next, partySpeed, false,
                    ride ? TriggerMovementKind.RideEventObject : TriggerMovementKind.PartyWalk);
                if (context.IsTrigger)
                {
                    if (state.LeaderX == partyTargetX && state.LeaderY == partyTargetY)
                    {
                        if (!ride) RestorePartyMovement(PartyMovementRules.Towards(CapturePartyMovement(),
                            partyTargetX, partyTargetY, partySpeed, CollisionRules()).Party);
                        if (!ride) NotifyWorldChanged();
                        return true;
                    }
                    outcome = new(command.Position.SourceAddress, Movement: partyMovement);
                }
                else outcome = new(StepMovement(partyMovement) ? next : command.Position.SourceAddress);
                return true;
            }
            case "walkTo":
            case "walkToSlow":
            case "walkToFast":
            case "walkToFastest":
                RequireBasicUpdateOwner(command.Position);
                int speed = command.Op switch { "walkTo" => 3, "walkToSlow" => 2, "walkToFast" => 4, _ => 8 };
                bool parity = command.Op is "walkToSlow" or "walkToFast";
                int targetX = command.TileX * 32 + command.Layer * 16;
                int targetY = command.TileY * 16 + command.Layer * 8;
                var movement = new TriggerMovementRequest(Guid.NewGuid(), command.Position, context.Caller,
                    targetX, targetY, next, speed, parity, TriggerMovementKind.NpcWalk);
                if (context.IsTrigger) outcome = new(command.Position.SourceAddress, Movement: movement);
                else outcome = new(StepMovement(movement) ? next : command.Position.SourceAddress);
                return true;
            case "face":
                var facingObject = Require(context.Caller, command.Position);
                var faced = NpcMovementRules.Face(new(facingObject.X, facingObject.Y, facingObject.Direction, facingObject.CurrentFrame),
                    command.Direction, command.Frame);
                objects[facingObject.Id] = facingObject with { Direction = faced.Direction, CurrentFrame = faced.Frame };
                break;
            case "walkNpcStep":
                var offsetObject = Require(id, command.Position);
                var offsetPose = NpcMovementRules.OffsetStep(
                    new(offsetObject.X, offsetObject.Y, offsetObject.Direction, offsetObject.CurrentFrame),
                    command.OffsetX, command.OffsetY, offsetObject.SpriteFrames);
                objects[offsetObject.Id] = offsetObject with { X = offsetPose.X, Y = offsetPose.Y,
                    Direction = offsetPose.Direction, CurrentFrame = offsetPose.Frame };
                break;
            case "animateObject":
                if (id <= 0 || !objects.TryGetValue(id, out var animatedObject)) return true;
                var animatedPose = NpcMovementRules.Step(
                    new(animatedObject.X, animatedObject.Y, animatedObject.Direction, animatedObject.CurrentFrame),
                    animatedObject.Direction, 0, animatedObject.SpriteFrames);
                objects[animatedObject.Id] = animatedObject with { X = animatedPose.X, Y = animatedPose.Y,
                    Direction = animatedPose.Direction, CurrentFrame = animatedPose.Frame };
                break;
            case "walkStep":
                var moving = Require(context.Caller, command.Position);
                var stepped = NpcMovementRules.Step(new(moving.X, moving.Y, moving.Direction, moving.CurrentFrame),
                    command.Direction, 2, moving.SpriteFrames);
                objects[moving.Id] = moving with { X = stepped.X, Y = stepped.Y,
                    Direction = stepped.Direction, CurrentFrame = stepped.Frame };
                break;
            case "setPlayingRng":
                state = state with { CurrentPlayingRng = command.Value };
                break;
            case "playRng":
                var playback = RngPlaybackSpec.FromScriptOperands(state.CurrentPlayingRng,
                    command.Frame, command.Frames, command.Speed);
                outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op,
                    state.CurrentPlayingRng, RngPlayback: playback));
                break;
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
                    .Where(role => role != 0).Select(role => role - 1).Distinct().ToArray();
                if (nextParty.Length == 0) nextParty = [0];
                context.PartyPoisons?.ResetForPartyChange(nextParty);
                PartyRoles = Array.AsReadOnly(nextParty);
                LeaderRoleId = nextParty[0];
                state = state with { PendingPlayerSpriteReload = true,
                    PartyCompositionVersion = unchecked(state.PartyCompositionVersion + 1) };
                RestorePartyMovement(PartyMovementRules.SyncMembers(CapturePartyMovement(), true));
                context.ReplayEquipments?.Invoke();
                break;
            case "moveParty":
                RestorePartyMovement(PartyMovementRules.MoveBy(CapturePartyMovement(),
                    command.OffsetX, command.OffsetY, command.Layer, CollisionRules()));
                break;
            case "setFollower":
                var following = PartyMovementRules.SetFollowers(CapturePartyMovement(), command.Role0, command.Role1);
                state = state with { Followers = following.Followers };
                if (following.Followers.Count > 0) state = state with { PendingPlayerSpriteReload = true };
                RestorePartyMovement(following);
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
                var scene = scenes.GetValueOrDefault(command.SceneId);
                state = state with { EffectiveSceneId = command.SceneId, LeaderLayer = 0, EnteringScene = true,
                    SceneChange = new(command.SceneId, sceneMaps.GetValueOrDefault(command.SceneId), scene?.OnEnter ?? 0, scene?.OnTeleport ?? 0) };
                NotifyWorldChanged();
                break;
            case "changeSceneMap":
                if (command.SceneId == 65535)
                {
                    if (sceneMaps.ContainsKey(state.EffectiveSceneId)) sceneMaps[state.EffectiveSceneId] = command.Value;
                    state = state with { MapReload = new(state.EffectiveSceneId, command.Value) };
                    NotifyWorldChanged();
                }
                else if (command.SceneId > 0 && sceneMaps.ContainsKey(command.SceneId))
                {
                    sceneMaps[command.SceneId] = command.Value;
                    NotifyWorldChanged();
                }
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
                ScreenTransitionSpec? redrawSpec = null;
                if (context.PlayingRng) RestoreScreen();
                if (!context.PlayingRng && state.Palette.NeedToFadeIn)
                {
                    state = state with { Palette = state.Palette with { NeedToFadeIn = false } };
                    redrawSpec = ScreenTransitionSpec.FadeIn(1, state.Palette.PaletteId, state.Palette.NightPalette);
                }
                outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op,
                    (command.Frames == 0 ? 1 : command.Frames) * 60,
                    ScreenTransition: redrawSpec, RestoreRngBackup: context.PlayingRng));
                break;
            case "fadeOut":
            case "fadeIn":
            case "sceneFade":
            case "fadeScene":
            case "fadeToScene":
            case "toggleDayNightPalette":
            case "colorFade":
                int transitionParameter = command.Op switch
                {
                    "fadeOut" or "colorFade" => command.FadeOutDelay == 0 ? 1 : command.FadeOutDelay,
                    "fadeIn" => (short)command.FadeOutDelay > 0 ? command.FadeOutDelay : 1,
                    "sceneFade" => command.Amount == 0 ? 1 : command.Amount,
                    "fadeScene" => command.FadeSpeed,
                    "fadeToScene" => 2,
                    "toggleDayNightPalette" => command.Value != 0 ? 0 : 1,
                    _ => throw new InvalidOperationException("Unknown transition.")
                };
                var palette = state.Palette;
                if (command.Op == "toggleDayNightPalette") palette = palette with { NightPalette = !palette.NightPalette };
                if (command.Op == "fadeOut") palette = palette with { NeedToFadeIn = true };
                if (command.Op is "fadeIn" or "colorFade") palette = palette with { NeedToFadeIn = false };
                if (command.Op == "sceneFade") palette = palette with { NeedToFadeIn = command.Amount < 0 };
                state = state with { Palette = palette };
                var spec = command.Op switch
                {
                    "fadeOut" => ScreenTransitionSpec.FadeOut(command.FadeOutDelay, palette.PaletteId, palette.NightPalette),
                    "fadeIn" => ScreenTransitionSpec.FadeIn(command.FadeOutDelay, palette.PaletteId, palette.NightPalette),
                    "sceneFade" => ScreenTransitionSpec.SceneFade(command.Amount, palette.PaletteId, palette.NightPalette),
                    "fadeScene" => ScreenTransitionSpec.FadeScene(command.FadeSpeed, palette.PaletteId, palette.NightPalette),
                    "fadeToScene" => ScreenTransitionSpec.FadeToScene(palette.PaletteId, palette.NightPalette),
                    "toggleDayNightPalette" => ScreenTransitionSpec.ToggleDayNightPalette(command.Value != 0, palette.PaletteId, palette.NightPalette),
                    "colorFade" => ScreenTransitionSpec.ColorFade((byte)command.Value, command.FadeOutDelay, command.Scope != 0, palette.PaletteId, palette.NightPalette),
                    _ => throw new InvalidOperationException("Unknown screen transition.")
                };
                outcome = new(next, Transition: new(Guid.NewGuid(), command.Position, command.Op, transitionParameter, spec));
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
                RestorePartyMovement(PartyMovementRules.SyncMembers(CapturePartyMovement(), false));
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
                RestorePartyMovement(PartyMovementRules.SyncMembers(CapturePartyMovement(), false, true));
                break;
            case "setPlayerSprite":
                playerSprites[command.Role0] = command.Value;
                if (command.RunTriggers != 0) state = state with { PendingPlayerSpriteReload = true };
                if (context.RoleLiveState?.Roles.ContainsKey(command.Role0) == true)
                    context.RoleLiveState.SetField(command.Role0, 2, command.Value);
                break;
            case "shakeScreen":
                var shake = ScreenAnimationRules.Shake(state.Screen.Animation, command.Frames, command.Value);
                state = state with { Screen = state.Screen with { Animation = shake,
                    AnimationRevision = state.Screen.AnimationRevision + 1,
                    RefreshRevision = state.Screen.RefreshRevision + (shake.ShakeTime == 0 ? 1 : 0) } };
                break;
            case "waveScreen":
                state = state with { Screen = state.Screen with
                    { Animation = ScreenAnimationRules.Wave(state.Screen.Animation, command.Value, command.Amount),
                        AnimationRevision = state.Screen.AnimationRevision + 1 } };
                break;
            case "fadeToRed":
                state = state with { Screen = state.Screen with
                    { LastFadeToRed = ScreenTransitionSpec.FadeToRed(state.Palette.PaletteId, state.Palette.NightPalette) } };
                context.SetFadedToRed();
                break;
            case "useDayPalette":
            case "useNightPalette":
                state = state with { Palette = state.Palette with { NightPalette = command.Op == "useNightPalette" } };
                break;
            case "setPalette":
                var changedPalette = state.Palette with { PaletteId = command.Value & 65535 };
                if (!changedPalette.NeedToFadeIn)
                    changedPalette = changedPalette with { ApplyRevision = changedPalette.ApplyRevision + 1,
                        PendingApply = new(changedPalette.ApplyRevision + 1, changedPalette.PaletteId, false) };
                state = state with { Palette = changedPalette };
                break;
            case "backupScreen":
                BackupScreen();
                break;
            default: return false;
        }
        effects.Add(new(effects.Count + 1, command.Position.SourceAddress, command.Op,
            BattleSetupJson.Canonical(command.Content)) { Audio = ScriptAudioIntent.FromCommand(command),
                Visual = BattleVisualIntent.FromCommand(command, state.Palette, context.PlayingRng) });
        if (command.Op is "chasePlayer" or "walkStep" or "face" or "walkNpcStep" or "animateObject"
            or "setState" or "hide" or "setStateRange" or "setAutoEntry" or "setTriggerEntry" or "setTriggerMode"
            or "setParty" or "setPartyPos" or "setPartyFacing" or "setObjectPosition" or "setObjectPositionRelativeToParty"
            or "setObjectGesture" or "setObjectFacing" or "setObjectLayer" or "moveObject" or "syncState" or "nullifyObject"
            or "moveViewport" or "gatherParty" or "moveParty" or "setFollower" or "setPlayerSprite"
            or "useDayPalette" or "useNightPalette" or "setPalette" or "toggleDayNightPalette") NotifyWorldChanged();
        return true;
    }
}
