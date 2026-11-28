using Pal.Core.Battle;
using Pal.Core.State;

namespace Pal.Core.Events;

/// <summary>Capabilities available to the shared PAL_InterpretInstruction validator.</summary>
internal readonly record struct SharedValidationCapabilities(
    bool HasWorld,
    bool HasCashOwner,
    bool HasInventoryOwner,
    bool HasRandom,
    bool RejectObjectScriptWithoutWorld);

/// <summary>Execution environment for one shared PAL_InterpretInstruction call.</summary>
internal readonly struct SharedExecutionContext
{
    public required bool IsTrigger { get; init; }
    public required int Caller { get; init; }
    public required DynamicEventWorld? World { get; init; }
    public required CashLiveState? CashLiveState { get; init; }
    public required InventoryLiveState? InventoryLiveState { get; init; }
    public required IBattleRandom? Random { get; init; }
    public required Action<TriggerMusicState> SetMusic { get; init; }
    public required Action SetFadedToRed { get; init; }
    public required Action MarkFailed { get; init; }
    public (int EnemyTeamId, bool IsBoss)? LostBattleContext { get; init; }
}

/// <summary>Result of executing one shared PAL_InterpretInstruction command.</summary>
internal readonly record struct SharedExecutionOutcome(
    int NextAddress,
    bool Stopped = false,
    TriggerTransitionRequest? Transition = null,
    TriggerMovementRequest? Movement = null,
    TriggerLostReloadRequest? LostReload = null);

/// <summary>Shared PAL_InterpretInstruction dispatch layer (reference/sdlpal/script.c) reused by both
/// TriggerScriptSession (PAL_RunTriggerScript) and DynamicEventSession (PAL_RunAutoScript).</summary>
internal static class SharedScriptInterpreter
{
    internal static readonly OpcodeCapability[] SharedCapabilities =
    [
        new(0x000B, "walkStep", OpcodeSupportLevel.Full, "World"),
        new(0x000C, "walkStep", OpcodeSupportLevel.Full, "World"),
        new(0x000D, "walkStep", OpcodeSupportLevel.Full, "World"),
        new(0x000E, "walkStep", OpcodeSupportLevel.Full, "World"),
        new(0x000F, "face", OpcodeSupportLevel.Full, "World"),
        new(0x0010, "walkTo", OpcodeSupportLevel.Full, "World"),
        new(0x0011, "walkToSlow", OpcodeSupportLevel.Full, "World"),
        new(0x0012, "setObjectPositionRelativeToParty", OpcodeSupportLevel.Full, "World"),
        new(0x0013, "setObjectPosition", OpcodeSupportLevel.Full, "World"),
        new(0x0014, "setObjectGesture", OpcodeSupportLevel.Full, "World"),
        new(0x0015, "setPartyFacing", OpcodeSupportLevel.Full, "World"),
        new(0x0016, "setObjectFacing", OpcodeSupportLevel.Full, "World"),
        new(0x001D, "changeHpMp", OpcodeSupportLevel.Full, "World"),
        new(0x001E, "changeCash", OpcodeSupportLevel.Full, "Cash"),
        new(0x001F, "addItem", OpcodeSupportLevel.Full, "Inv"),
        new(0x0022, "revivePlayer", OpcodeSupportLevel.Partial, "仅HP,无解毒"),
        new(0x0024, "setAutoEntry", OpcodeSupportLevel.Full, "World"),
        new(0x0025, "setTriggerEntry", OpcodeSupportLevel.Full, "World"),
        new(0x0038, "teleportParty", OpcodeSupportLevel.Full, "World"),
        new(0x003F, "rideEventObjectSlow", OpcodeSupportLevel.Full, "World"),
        new(0x0040, "setTriggerMode", OpcodeSupportLevel.Full, "World"),
        new(0x0041, "markFailed", OpcodeSupportLevel.Full),
        new(0x0043, "setMusic", OpcodeSupportLevel.Full, "State"),
        new(0x0044, "rideEventObject", OpcodeSupportLevel.Full, "World"),
        new(0x0045, "setBattleMusic", OpcodeSupportLevel.Partial, "M8桩:状态透传"),
        new(0x0046, "setPartyPos", OpcodeSupportLevel.Full, "World"),
        new(0x0047, "playSound", OpcodeSupportLevel.Partial, "M8桩:事件透传"),
        new(0x0049, "setState", OpcodeSupportLevel.Full, "World"),
        new(0x004A, "setBattlefield", OpcodeSupportLevel.Full, "World"),
        new(0x004B, "nullifyObject", OpcodeSupportLevel.Full, "World"),
        new(0x004C, "chasePlayer", OpcodeSupportLevel.Full, "World"),
        new(0x004D, "waitForAnyKey", OpcodeSupportLevel.Full),
        new(0x004E, "requestReload", OpcodeSupportLevel.Full),
        new(0x004F, "fadeToRed", OpcodeSupportLevel.Full),
        new(0x0050, "fadeOut", OpcodeSupportLevel.Full, "World"),
        new(0x0051, "fadeIn", OpcodeSupportLevel.Full, "World"),
        new(0x0052, "hide", OpcodeSupportLevel.Full, "World"),
        new(0x0058, "itemShortageJump", OpcodeSupportLevel.Full, "Inv"),
        new(0x0059, "changeScene", OpcodeSupportLevel.Full, "World"),
        new(0x0062, "pauseEnemyChasing", OpcodeSupportLevel.Full, "World"),
        new(0x0063, "speedUpEnemyChasing", OpcodeSupportLevel.Full, "World"),
        new(0x0065, "setPlayerSprite", OpcodeSupportLevel.Full, "World"),
        new(0x006C, "walkNpcStep", OpcodeSupportLevel.Full, "World"),
        new(0x006D, "setSceneScripts", OpcodeSupportLevel.Full, "World"),
        new(0x006E, "moveParty", OpcodeSupportLevel.Full, "World"),
        new(0x006F, "syncState", OpcodeSupportLevel.Full, "World"),
        new(0x0070, "partyWalkToSlow", OpcodeSupportLevel.Full, "World"),
        new(0x0073, "fadeScene", OpcodeSupportLevel.Full, "World"),
        new(0x0075, "setParty", OpcodeSupportLevel.Full, "World"),
        new(0x0077, "stopMusic", OpcodeSupportLevel.Partial, "M8桩:状态透传"),
        new(0x0078, "noop", OpcodeSupportLevel.Full),
        new(0x007A, "partyWalkTo", OpcodeSupportLevel.Full, "World"),
        new(0x007B, "partyWalkToFast", OpcodeSupportLevel.Full, "World"),
        new(0x007C, "walkToFast", OpcodeSupportLevel.Full, "World"),
        new(0x007D, "moveObject", OpcodeSupportLevel.Full, "World"),
        new(0x007E, "setObjectLayer", OpcodeSupportLevel.Full, "World"),
        new(0x007F, "moveViewport", OpcodeSupportLevel.Full, "World"),
        new(0x0081, "notFacingObjectJump", OpcodeSupportLevel.Full, "World"),
        new(0x0082, "walkToFastest", OpcodeSupportLevel.Full, "World"),
        new(0x0083, "objectOutOfZoneJump", OpcodeSupportLevel.Full, "World"),
        new(0x0084, "placeUsedItem", OpcodeSupportLevel.Full, "World"),
        new(0x0085, "delay", OpcodeSupportLevel.Full),
        new(0x0087, "animateObject", OpcodeSupportLevel.Full, "World"),
        new(0x008F, "halveCash", OpcodeSupportLevel.Full, "Cash"),
        new(0x0090, "setObjectScript", OpcodeSupportLevel.Full, "World"),
        new(0x0092, "showMagicCastAnimation", OpcodeSupportLevel.Partial, "M8桩:事件透传"),
        new(0x0093, "sceneFade", OpcodeSupportLevel.Full, "World"),
        new(0x0094, "stateMatchJump", OpcodeSupportLevel.Full, "World"),
        new(0x0095, "sceneMatchJump", OpcodeSupportLevel.Full, "World"),
        new(0x0097, "rideEventObjectFast", OpcodeSupportLevel.Full, "World"),
        new(0x0098, "setFollower", OpcodeSupportLevel.Full, "World"),
        new(0x0099, "changeSceneMap", OpcodeSupportLevel.Full, "World"),
        new(0x009A, "setStateRange", OpcodeSupportLevel.Full, "World"),
        new(0x009B, "fadeToScene", OpcodeSupportLevel.Full, "World"),
        new(0x00A1, "gatherParty", OpcodeSupportLevel.Full, "World"),
        new(0x00A2, "randomBranch", OpcodeSupportLevel.Full, "Rng"),
        new(0x00A3, "playCdMusic", OpcodeSupportLevel.Partial, "M8桩:状态透传")
    ];

    /// <summary>Validates a shared instruction in closure preflight and emits its successor addresses.
    /// Returns false when the command is not handled by this shared layer.</summary>
    internal static bool TryValidate(
        TriggerCommand command,
        TriggerEventCollection events,
        SharedValidationCapabilities caps,
        string contextLabel,
        Action<int> pushSuccessor)
    {
        switch (command.Op)
        {
            case "changeCash":
                if (!caps.HasCashOwner)
                    throw new InvalidDataException($"{command.Position}: content-only command 'changeCash' is unsupported in {contextLabel}. An explicit cash owner is required.");
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "halveCash":
                if (!caps.HasCashOwner)
                    throw new InvalidDataException($"{command.Position}: content-only command 'halveCash' is unsupported in {contextLabel}. An explicit cash owner is required.");
                pushSuccessor(Next(command));
                return true;
            case "addItem":
                if (!caps.HasInventoryOwner)
                    throw new InvalidDataException($"{command.Position}: content-only command 'addItem' is unsupported in {contextLabel}. An explicit inventory owner is required.");
                pushSuccessor(Next(command));
                return true;
            case "itemShortageJump":
                if (!caps.HasInventoryOwner)
                    throw new InvalidDataException($"{command.Position}: content-only command 'itemShortageJump' is unsupported in {contextLabel}. An explicit inventory owner is required.");
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "randomBranch":
            {
                if (!caps.HasRandom)
                    throw new InvalidDataException($"{command.Position}: randomBranch requires an explicit random source in {contextLabel}.");
                int branchCount = Math.Max(1, command.Frames);
                if (command.Position.SourceAddress + branchCount >= events.InstructionCount)
                    throw new InvalidDataException($"{command.Position}: randomBranch count {command.Frames} exceeds instructionCount {events.InstructionCount}.");
                for (int offset = 1; offset <= branchCount; offset++)
                    pushSuccessor(command.Position.SourceAddress + offset);
                return true;
            }
            case "setObjectScript":
                if (caps.RejectObjectScriptWithoutWorld)
                    throw new InvalidDataException($"{command.Position}: setObjectScript requires a bound world.");
                pushSuccessor(Next(command));
                return true;
            case "requestReload":
                // script.c 0x004E returns 0; nothing after it executes.
                return true;
            case "walkStep":
            case "face":
            case "walkTo":
            case "setObjectPosition":
            case "setObjectGesture":
            case "setPartyFacing":
            case "changeHpMp":
            case "revivePlayer":
            case "setAutoEntry":
            case "setTriggerEntry":
            case "setTriggerMode":
            case "markFailed":
            case "setMusic":
            case "setPartyPos":
            case "setState":
            case "setBattlefield":
            case "waitForAnyKey":
            case "fadeToRed":
            case "fadeOut":
            case "hide":
            case "setSceneScripts":
            case "fadeScene":
            case "setParty":
            case "noop":
            case "delay":
            case "setStateRange":
            case "changeScene":
            case "changeSceneMap":
            case "fadeIn":
            case "sceneFade":
            case "fadeToScene":
            case "walkToSlow":
            case "walkToFast":
            case "walkToFastest":
            case "setObjectPositionRelativeToParty":
            case "setObjectFacing":
            case "walkNpcStep":
            case "moveObject":
            case "setObjectLayer":
            case "animateObject":
            case "syncState":
            case "nullifyObject":
            case "moveParty":
            case "partyWalkToSlow":
            case "partyWalkTo":
            case "partyWalkToFast":
            case "rideEventObjectSlow":
            case "rideEventObject":
            case "rideEventObjectFast":
            case "gatherParty":
            case "moveViewport":
            case "setFollower":
            case "chasePlayer":
            case "pauseEnemyChasing":
            case "speedUpEnemyChasing":
            case "setPlayerSprite":
            case "setBattleMusic":
            case "playSound":
            case "stopMusic":
            case "playCdMusic":
            case "showMagicCastAnimation":
                pushSuccessor(Next(command));
                return true;
            case "teleportParty":
            case "placeUsedItem":
            case "notFacingObjectJump":
            case "objectOutOfZoneJump":
            case "stateMatchJump":
            case "sceneMatchJump":
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Executes one shared PAL_InterpretInstruction command against the supplied context.
    /// Returns false when the command is not handled by this shared layer.</summary>
    internal static bool TryExecute(
        TriggerCommand command,
        in SharedExecutionContext ctx,
        out SharedExecutionOutcome outcome)
    {
        var world = ctx.World;
        int caller = ctx.Caller;
        switch (command.Op)
        {
            case "addItem" when ctx.InventoryLiveState is not null:
                ctx.InventoryLiveState.AddItem(command.ObjectId, command.Amount);
                outcome = new(Next(command));
                return true;
            case "itemShortageJump" when ctx.InventoryLiveState is not null:
                outcome = new(ctx.InventoryLiveState.GetAmount(command.ObjectId) < command.Amount
                    ? command.TargetAddress!.Value : Next(command));
                return true;
            case "changeCash" when ctx.CashLiveState is not null:
                outcome = new(ctx.CashLiveState.TryChange(command.Amount) ? Next(command) : command.TargetAddress!.Value);
                return true;
            case "halveCash" when ctx.CashLiveState is not null:
                ctx.CashLiveState.Halve();
                outcome = new(Next(command));
                return true;
            case "setMusic":
                ctx.SetMusic(new TriggerMusicState(command.MusicId, command.MusicMode));
                outcome = new(Next(command));
                return true;
            case "fadeToRed":
                ctx.SetFadedToRed();
                outcome = new(Next(command));
                return true;
            case "markFailed":
                ctx.MarkFailed();
                outcome = new(Next(command));
                return true;
            case "noop":
                outcome = new(Next(command));
                return true;
            case "waitForAnyKey":
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(Guid.NewGuid(), command.Position, "waitForAnyKey", 0));
                return true;
            case "delay":
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(Guid.NewGuid(), command.Position, "delay", command.Frames * 80));
                return true;
            case "requestReload":
                outcome = new(0, Stopped: true, LostReload: new TriggerLostReloadRequest(
                    command.Position, ctx.LostBattleContext?.EnemyTeamId, ctx.LostBattleContext?.IsBoss ?? false));
                return true;
            case "randomBranch" when ctx.Random is not null:
            {
                int offset = command.Frames <= 1 ? 0 : ctx.Random.NextInclusive(0, command.Frames - 1);
                outcome = new(command.Position.SourceAddress + 1 + offset);
                return true;
            }
            case "walkStep" when world is not null:
                world.WalkOneStep(caller, command.Direction, 2);
                outcome = new(Next(command));
                return true;
            case "face" when world is not null:
                world.SetFacing(caller, command.Direction, command.Frame);
                outcome = new(Next(command));
                return true;
            case "walkTo" when world is not null:
            {
                int targetX = command.TileX * 32 + command.Layer * 16;
                int targetY = command.TileY * 16 + command.Layer * 8;
                if (ctx.IsTrigger)
                {
                    outcome = new(command.Position.SourceAddress,
                        Movement: new TriggerMovementRequest(Guid.NewGuid(), command.Position, caller, targetX, targetY, Next(command)));
                    return true;
                }
                bool arrived = world.WalkTowards(caller, targetX, targetY, 3);
                outcome = new(arrived ? Next(command) : command.Position.SourceAddress);
                return true;
            }
            case "setState" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetObjectState(command.EventObjectId == 0xffff ? caller : command.EventObjectId, command.State, command.Position);
                outcome = new(Next(command));
                return true;
            case "hide" when world is not null:
                world.HideObject(caller, command.Frames == 0 ? 800 : command.Frames);
                outcome = new(Next(command));
                return true;
            case "setTriggerMode" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetTriggerMode(command.EventObjectId == 0xffff ? caller : command.EventObjectId, command.TriggerModeWord, command.Position);
                outcome = new(Next(command));
                return true;
            case "setSceneScripts" when world is not null:
                world.SetSceneScripts(command.SceneId, command.OnEnter, command.OnTeleport);
                outcome = new(Next(command));
                return true;
            case "setObjectScript" when world is not null:
                world.SetObjectScript(command.ObjectId, command.Value, command.SlotIndex);
                outcome = new(Next(command));
                return true;
            case "setPartyPos" when world is not null:
                world.SetPartyPosition(command.TileX, command.TileY, command.Layer);
                outcome = new(Next(command));
                return true;
            case "setPartyFacing" when world is not null:
                world.SetPartyFacing(command.Direction, command.Frame, command.MemberIndex);
                outcome = new(Next(command));
                return true;
            case "setObjectPosition" when world is not null:
                world.SetObjectPosition(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.TileX, command.TileY, command.Position);
                outcome = new(Next(command));
                return true;
            case "setObjectGesture" when world is not null:
                world.SetGesture(caller, command.Frame);
                outcome = new(Next(command));
                return true;
            case "setTriggerEntry" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetObjectEntry(command.EventObjectId == 0xffff ? caller : command.EventObjectId, command.Value, true, command.Position);
                outcome = new(Next(command));
                return true;
            case "setAutoEntry" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetObjectEntry(command.EventObjectId == 0xffff ? caller : command.EventObjectId, command.Value, false, command.Position);
                outcome = new(Next(command));
                return true;
            case "setBattlefield" when world is not null:
                world.SetBattlefield(command.Frames);
                outcome = new(Next(command));
                return true;
            case "fadeOut" when world is not null:
                world.NeedToFadeIn = true;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeOut", command.FadeOutDelay == 0 ? 1 : command.FadeOutDelay));
                return true;
            case "fadeIn" when world is not null:
                world.NeedToFadeIn = false;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeIn", (short)command.FadeOutDelay > 0 ? command.FadeOutDelay : 1));
                return true;
            case "sceneFade" when world is not null:
                world.NeedToFadeIn = command.Amount < 0;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "sceneFade", command.Amount == 0 ? 1 : command.Amount));
                return true;
            case "fadeToScene" when world is not null:
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeToScene", 2));
                return true;
            case "setParty" when world is not null:
                world.SetParty(command.Role0, command.Role1, command.Role2);
                outcome = new(Next(command));
                return true;
            case "setStateRange" when world is not null:
                world.SetStateRange(command.EventObjectId, command.ToEventObjectId, command.State, command.Position);
                outcome = new(Next(command));
                return true;
            case "changeHpMp" when world is not null:
            {
                bool changed = world.ChangeHpMp(command.Scope, caller, command.Amount, command.Position);
                if (command.Scope == 0 && !changed) ctx.MarkFailed();
                outcome = new(Next(command));
                return true;
            }
            case "revivePlayer" when world is not null:
                world.RevivePlayer(command.Scope, caller, command.Amount, command.Position);
                outcome = new(Next(command));
                return true;
            case "fadeScene" when world is not null:
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeScene", command.FadeSpeed));
                return true;
            case "changeScene" when world is not null:
                world.RequestSceneChange(command.SceneId);
                outcome = new(Next(command));
                return true;
            case "changeSceneMap" when world is not null:
                world.ChangeSceneMap(command.SceneId, command.Value);
                outcome = new(Next(command));
                return true;
            case "walkToSlow" when world is not null:
            case "walkToFast" when world is not null:
            case "walkToFastest" when world is not null:
            {
                int targetX = command.TileX * 32 + command.Layer * 16;
                int targetY = command.TileY * 16 + command.Layer * 8;
                int speed = command.Op switch { "walkToSlow" => 2, "walkToFast" => 4, _ => 8 };
                bool useParity = command.Op != "walkToFastest";
                if (ctx.IsTrigger)
                {
                    outcome = new(command.Position.SourceAddress,
                        Movement: new TriggerMovementRequest(Guid.NewGuid(), command.Position, caller, targetX, targetY, Next(command), speed, useParity, TriggerMovementKind.NpcWalk));
                    return true;
                }
                bool arrived = (!useParity || world.CanStepWithFrameParity(caller))
                    && world.WalkTowards(caller, targetX, targetY, speed);
                outcome = new(arrived ? Next(command) : command.Position.SourceAddress);
                return true;
            }
            case "partyWalkToSlow" when world is not null:
            case "partyWalkTo" when world is not null:
            case "partyWalkToFast" when world is not null:
            {
                int targetX = command.TileX * 32 + command.Layer * 16;
                int targetY = command.TileY * 16 + command.Layer * 8;
                int speed = command.Op switch { "partyWalkToSlow" => 2, "partyWalkTo" => 4, _ => 8 };
                if (ctx.IsTrigger)
                {
                    if (world.Leader.X == targetX && world.Leader.Y == targetY)
                    {
                        world.StepPartyWalkTowards(targetX, targetY, speed);
                        outcome = new(Next(command));
                        return true;
                    }
                    outcome = new(command.Position.SourceAddress,
                        Movement: new TriggerMovementRequest(Guid.NewGuid(), command.Position, 0, targetX, targetY, Next(command), speed, false, TriggerMovementKind.PartyWalk));
                    return true;
                }
                bool arrived = world.StepPartyWalkTowards(targetX, targetY, speed);
                outcome = new(arrived ? Next(command) : command.Position.SourceAddress);
                return true;
            }
            case "rideEventObjectSlow" when world is not null:
            case "rideEventObject" when world is not null:
            case "rideEventObjectFast" when world is not null:
            {
                int targetX = command.TileX * 32 + command.Layer * 16;
                int targetY = command.TileY * 16 + command.Layer * 8;
                int speed = command.Op switch { "rideEventObjectSlow" => 2, "rideEventObject" => 4, _ => 8 };
                if (ctx.IsTrigger)
                {
                    if (world.Leader.X == targetX && world.Leader.Y == targetY)
                    {
                        outcome = new(Next(command));
                        return true;
                    }
                    outcome = new(command.Position.SourceAddress,
                        Movement: new TriggerMovementRequest(Guid.NewGuid(), command.Position, caller, targetX, targetY, Next(command), speed, false, TriggerMovementKind.RideEventObject));
                    return true;
                }
                bool arrived = world.StepPartyRideTowards(caller, targetX, targetY, speed);
                outcome = new(arrived ? Next(command) : command.Position.SourceAddress);
                return true;
            }
            case "setObjectPositionRelativeToParty" when world is not null:
                world.SetObjectPositionRelativeToParty(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.OffsetX, command.OffsetY, command.Position);
                outcome = new(Next(command));
                return true;
            case "setObjectFacing" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetObjectFacing(command.EventObjectId == 0xffff ? caller : command.EventObjectId,
                        command.Direction, command.Frame, command.Position);
                outcome = new(Next(command));
                return true;
            case "walkNpcStep" when world is not null:
                world.WalkNpcStep(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.OffsetX, command.OffsetY, command.Position);
                outcome = new(Next(command));
                return true;
            case "moveObject" when world is not null:
                world.MoveObject(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.OffsetX, command.OffsetY, command.Position);
                outcome = new(Next(command));
                return true;
            case "setObjectLayer" when world is not null:
                world.SetObjectLayer(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.State, command.Position);
                outcome = new(Next(command));
                return true;
            case "animateObject" when world is not null:
                world.AnimateObject(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId);
                outcome = new(Next(command));
                return true;
            case "syncState" when world is not null:
                world.SyncState(caller, command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.State, command.Position);
                outcome = new(Next(command));
                return true;
            case "nullifyObject" when world is not null:
                world.NullifyObject(caller, command.Position);
                outcome = new(Next(command));
                return true;
            case "placeUsedItem" when world is not null:
                if (world.TryPlaceUsedItem(command.EventObjectId, command.State, command.Position))
                {
                    outcome = new(Next(command));
                    return true;
                }
                ctx.MarkFailed();
                outcome = new(command.TargetAddress!.Value);
                return true;
            case "moveParty" when world is not null:
                world.MoveParty(command.OffsetX, command.OffsetY, command.Layer);
                outcome = new(Next(command));
                return true;
            case "gatherParty" when world is not null:
                world.GatherParty();
                outcome = new(Next(command));
                return true;
            case "moveViewport" when world is not null:
            {
                int? transitionParam = world.MoveViewport(command.OffsetX, command.OffsetY, command.Frames);
                outcome = transitionParam is int param
                    ? new(Next(command), Transition: new TriggerTransitionRequest(Guid.NewGuid(), command.Position, "moveViewport", param))
                    : new(Next(command));
                return true;
            }
            case "setFollower" when world is not null:
                world.SetFollowers(command.Role0, command.Role1);
                outcome = new(Next(command));
                return true;
            case "chasePlayer" when world is not null:
                world.ChasePlayer(caller, command.ZoneUnits, command.Speed, command.Floating != 0, ctx.Random);
                outcome = new(Next(command));
                return true;
            case "pauseEnemyChasing" when world is not null:
                world.SetChaseSpeedChange(command.Frames, 0);
                outcome = new(Next(command));
                return true;
            case "speedUpEnemyChasing" when world is not null:
                world.SetChaseSpeedChange(command.Frames, 3);
                outcome = new(Next(command));
                return true;
            case "setPlayerSprite" when world is not null:
                world.SetPlayerSprite(command.Role0, command.Value, command.RunTriggers != 0);
                outcome = new(Next(command));
                return true;
            case "notFacingObjectJump" when world is not null:
                if (world.CheckFacingObject(command.EventObjectId, command.ZoneUnits, command.Position))
                {
                    outcome = new(Next(command));
                    return true;
                }
                ctx.MarkFailed();
                outcome = new(command.TargetAddress!.Value);
                return true;
            case "objectOutOfZoneJump" when world is not null:
                if (world.IsObjectInZone(caller, command.EventObjectId, command.ZoneUnits, command.Position))
                {
                    outcome = new(Next(command));
                    return true;
                }
                ctx.MarkFailed();
                outcome = new(command.TargetAddress!.Value);
                return true;
            case "stateMatchJump" when world is not null:
                outcome = new(world.DoesObjectStateMatch(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.State, command.Position) ? command.TargetAddress!.Value : Next(command));
                return true;
            case "sceneMatchJump" when world is not null:
                outcome = new(world.EffectiveSceneId == command.SceneId ? command.TargetAddress!.Value : Next(command));
                return true;
            // M8-ObservableStub (explicit state/event pass-through, marked Partial).
            case "setBattleMusic":
                world?.SetBattleMusic(command.MusicId);
                outcome = new(Next(command));
                return true;
            case "playSound":
                world?.RecordSound(command.Position, command.Value);
                outcome = new(Next(command));
                return true;
            case "stopMusic":
                ctx.SetMusic(new TriggerMusicState(0, 0));
                world?.RecordStopMusic(command.Position, command.Frames == 0 ? 2 : command.Frames * 3);
                outcome = new(Next(command));
                return true;
            case "playCdMusic":
                ctx.SetMusic(new TriggerMusicState(command.MusicId, 0));
                world?.RecordCdMusic(command.Position, command.Amount, command.MusicId);
                outcome = new(Next(command));
                return true;
            case "showMagicCastAnimation":
                world?.RecordMagicCastAnimation(command.Position, command.RoleOperand);
                outcome = new(Next(command));
                return true;
            default:
                outcome = default;
                return false;
        }
    }

    private static int Next(TriggerCommand command) => command.NextAddress
        ?? throw new InvalidDataException($"{command.Position}: execution requires a next command.");
}
