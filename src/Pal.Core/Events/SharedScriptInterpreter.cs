using Pal.Core.Battle;
using Pal.Core.Cutscene;
using Pal.Core.State;

namespace Pal.Core.Events;

/// <summary>Capabilities available to the shared PAL_InterpretInstruction validator.</summary>
internal readonly record struct SharedValidationCapabilities(
    bool HasWorld,
    bool HasCashOwner,
    bool HasInventoryOwner,
    bool HasRandom,
    bool RejectObjectScriptWithoutWorld,
    bool HasRoleOwner = false,
    bool HasEquipmentOwner = false,
    bool HasPoisonOwner = false,
    bool HasCollectTransformItems = false,
    bool HasBattle = false);

/// <summary>Execution environment for one shared PAL_InterpretInstruction call.</summary>
internal readonly struct SharedExecutionContext
{
    public required bool IsTrigger { get; init; }
    public required int Caller { get; init; }
    public required DynamicEventWorld? World { get; init; }
    public BattleScriptState? BattleScriptState { get; init; }
    public bool PlayingRng { get; init; }
    public required CashLiveState? CashLiveState { get; init; }
    public required InventoryLiveState? InventoryLiveState { get; init; }
    public required IBattleRandom? Random { get; init; }
    public required Action<TriggerMusicState> SetMusic { get; init; }
    public required Action SetFadedToRed { get; init; }
    public required Action MarkFailed { get; init; }
    public Action<bool>? SetScriptSuccess { get; init; }
    public (int EnemyTeamId, bool IsBoss)? LostBattleContext { get; init; }
    public RoleLiveState? RoleLiveState { get; init; }
    public BattleEquipmentState? EquipmentState { get; init; }
    public PartyPoisonState? PartyPoisons { get; init; }
    public RuntimeObjectUnionTable? ObjectTable { get; init; }
    public IReadOnlyList<int>? StoreZeroItems { get; init; }
    public Func<int>? GetCurrentEquipPart { get; init; }
    public Action<int>? SetCurrentEquipPart { get; init; }
    public Func<int, int, int>? RunPoisonPlayerScript { get; init; }
    public Func<int, int, int>? RunPoisonEnemyScript { get; init; }
    public Action<int>? RecordTransformedItem { get; init; }
    public Action? ReplayEquipments { get; init; }
    public ClassicBattleSession? Battle { get; init; }
    public BattleMagicTable? MagicTable { get; init; }
    public BattleEnemyTemplateTable? EnemyTemplates { get; init; }
    public IReadOnlyList<int>? BattlefieldMagicEffects { get; init; }
}

/// <summary>Result of executing one shared PAL_InterpretInstruction command.</summary>
internal readonly record struct SharedExecutionOutcome(
    int NextAddress,
    bool Stopped = false,
    TriggerTransitionRequest? Transition = null,
    TriggerMovementRequest? Movement = null,
    TriggerLostReloadRequest? LostReload = null,
    TriggerEndingRequest? Ending = null,
    TriggerShopRequest? Shop = null,
    bool AutoPartyMovementPending = false);

/// <summary>Shared PAL_InterpretInstruction dispatch layer (reference/sdlpal/script.c) reused by both
/// TriggerScriptSession (PAL_RunTriggerScript) and DynamicEventSession (PAL_RunAutoScript).</summary>
internal static class SharedScriptInterpreter
{
    // 0075 uses one-based role words. Validate the whole command before publishing any party change.
    internal static int[] ResolveParty(int role0, int role1, int role2)
    {
        int[] words = [role0, role1, role2];
        if (words.Any(word => word is < 0 or > 6))
            throw new InvalidDataException("setParty requires role words in 0..6.");
        return words.Where(word => word != 0).Select(word => word - 1).Distinct().DefaultIfEmpty(0).ToArray();
    }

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
        new(0x0017, "setExtraAttr", OpcodeSupportLevel.Full, "Equip"),
        new(0x0018, "equipItem", OpcodeSupportLevel.Full, "Role/Equip/Inv"),
        new(0x0019, "incPlayerAttr", OpcodeSupportLevel.Full, "Role"),
        new(0x001A, "setPlayerStat", OpcodeSupportLevel.Full, "Role/Equip"),
        new(0x001B, "changeHp", OpcodeSupportLevel.Full, "Role/World"),
        new(0x001C, "changeMp", OpcodeSupportLevel.Full, "Role/World"),
        new(0x001D, "changeHpMp", OpcodeSupportLevel.Full, "Role/World"),
        new(0x001E, "changeCash", OpcodeSupportLevel.Full, "Cash"),
        new(0x001F, "addItem", OpcodeSupportLevel.Full, "Inv"),
        new(0x0020, "removeItem", OpcodeSupportLevel.Full, "Inv/Equip/Role/Poison"),
        new(0x0021, "inflictDamageToEnemy", OpcodeSupportLevel.Full, "Battle"),
        new(0x0022, "revivePlayer", OpcodeSupportLevel.Full, "Role/World/Poison"),
        new(0x0023, "removeEquipment", OpcodeSupportLevel.Full, "Role/Equip/Inv"),
        new(0x0024, "setAutoEntry", OpcodeSupportLevel.Full, "World"),
        new(0x0025, "setTriggerEntry", OpcodeSupportLevel.Full, "World"),
        new(0x0026, "showBuyMenu", OpcodeSupportLevel.Full, "Shop"),
        new(0x0027, "showSellMenu", OpcodeSupportLevel.Full, "Shop"),
        new(0x0028, "applyPoisonToEnemy", OpcodeSupportLevel.Full, "Battle/Rng"),
        new(0x0029, "applyPoisonToPlayer", OpcodeSupportLevel.Full, "Poison/Rng"),
        new(0x002A, "curePoisonByObjectIdForEnemy", OpcodeSupportLevel.Full, "Battle"),
        new(0x002B, "curePoisonByObjectIdForPlayer", OpcodeSupportLevel.Full, "Poison"),
        new(0x002C, "curePoisonsByLevel", OpcodeSupportLevel.Full, "Poison"),
        new(0x002D, "setStatusPlayer", OpcodeSupportLevel.Full, "Role"),
        new(0x002E, "setStatusEnemy", OpcodeSupportLevel.Full, "Battle/Rng"),
        new(0x002F, "clearPlayerStatus", OpcodeSupportLevel.Full, "Role"),
        new(0x0030, "boostStat", OpcodeSupportLevel.Full, "Battle/Equip"),
        new(0x0031, "changeBattleSprite", OpcodeSupportLevel.Full, "Battle/Equip"),
        new(0x0033, "collectEnemyForItems", OpcodeSupportLevel.Full, "Battle/World"),
        new(0x0034, "transformCollectedEnemies", OpcodeSupportLevel.Full, "World/Inv/Rng"),
        new(0x0035, "shakeScreen", OpcodeSupportLevel.Full, "World"),
        new(0x0036, "setPlayingRng", OpcodeSupportLevel.Full, "World"),
        new(0x0037, "playRng", OpcodeSupportLevel.Full, "World"),
        new(0x0038, "teleportParty", OpcodeSupportLevel.Full, "World"),
        new(0x0039, "drainHpFromEnemy", OpcodeSupportLevel.Full, "Battle"),
        new(0x003A, "playerFlee", OpcodeSupportLevel.Full, "Battle"),
        new(0x003F, "rideEventObjectSlow", OpcodeSupportLevel.Full, "World"),
        new(0x0040, "setTriggerMode", OpcodeSupportLevel.Full, "World"),
        new(0x0041, "markFailed", OpcodeSupportLevel.Full),
        new(0x0042, "simulateMagic", OpcodeSupportLevel.Full, "Battle"),
        new(0x0043, "setMusic", OpcodeSupportLevel.Full, "Audio"),
        new(0x0044, "rideEventObject", OpcodeSupportLevel.Full, "World"),
        new(0x0045, "setBattleMusic", OpcodeSupportLevel.Full, "Audio"),
        new(0x0046, "setPartyPos", OpcodeSupportLevel.Full, "World"),
        new(0x0047, "playSound", OpcodeSupportLevel.Full, "Audio"),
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
        new(0x0053, "useDayPalette", OpcodeSupportLevel.Full, "World"),
        new(0x0054, "useNightPalette", OpcodeSupportLevel.Full, "World"),
        new(0x0055, "addMagic", OpcodeSupportLevel.Full, "Role"),
        new(0x0056, "removeMagic", OpcodeSupportLevel.Full, "Role"),
        new(0x0057, "setMagicBaseDamageByMp", OpcodeSupportLevel.Full, "Role/Magic"),
        new(0x0058, "itemShortageJump", OpcodeSupportLevel.Full, "Inv"),
        new(0x0059, "changeScene", OpcodeSupportLevel.Full, "World"),
        new(0x005A, "halveHp", OpcodeSupportLevel.Full, "Role"),
        new(0x005B, "halveEnemyHp", OpcodeSupportLevel.Full, "Battle"),
        new(0x005C, "setBattleHidingTime", OpcodeSupportLevel.Full, "Battle"),
        new(0x005D, "playerLacksPoisonJump", OpcodeSupportLevel.Full, "Poison"),
        new(0x005E, "enemyLacksPoisonJump", OpcodeSupportLevel.Full, "Battle"),
        new(0x005F, "killPlayer", OpcodeSupportLevel.Full, "Role"),
        new(0x0060, "killEnemy", OpcodeSupportLevel.Full, "Battle"),
        new(0x0061, "notPoisonedJump", OpcodeSupportLevel.Full, "Poison"),
        new(0x0062, "pauseEnemyChasing", OpcodeSupportLevel.Full, "World"),
        new(0x0063, "speedUpEnemyChasing", OpcodeSupportLevel.Full, "World"),
        new(0x0064, "enemyHpAboveJump", OpcodeSupportLevel.Full, "Battle"),
        new(0x0065, "setPlayerSprite", OpcodeSupportLevel.Full, "World"),
        new(0x0066, "throwWeapon", OpcodeSupportLevel.Full, "Battle/Rng"),
        new(0x0067, "enemyUseMagic", OpcodeSupportLevel.Full, "Battle"),
        new(0x0068, "enemyTurnJump", OpcodeSupportLevel.Full, "Battle"),
        new(0x0069, "enemyEscape", OpcodeSupportLevel.Full, "Battle"),
        new(0x006A, "stealFromEnemy", OpcodeSupportLevel.Full, "Battle/Rng"),
        new(0x006B, "blowAwayEnemies", OpcodeSupportLevel.Full, "Battle"),
        new(0x006C, "walkNpcStep", OpcodeSupportLevel.Full, "World"),
        new(0x006D, "setSceneScripts", OpcodeSupportLevel.Full, "World"),
        new(0x006E, "moveParty", OpcodeSupportLevel.Full, "World"),
        new(0x006F, "syncState", OpcodeSupportLevel.Full, "World"),
        new(0x0070, "partyWalkToSlow", OpcodeSupportLevel.Full, "World"),
        new(0x0071, "waveScreen", OpcodeSupportLevel.Full, "World"),
        new(0x0073, "fadeScene", OpcodeSupportLevel.Full, "World"),
        new(0x0074, "partyHpNotFullJump", OpcodeSupportLevel.Full, "Role/World"),
        new(0x0075, "setParty", OpcodeSupportLevel.Full, "World"),
        new(0x0076, "showFbp", OpcodeSupportLevel.Full, "World"),
        new(0x0077, "stopMusic", OpcodeSupportLevel.Full, "Audio"),
        new(0x0078, "noop", OpcodeSupportLevel.Full),
        new(0x0079, "roleInPartyJump", OpcodeSupportLevel.Full, "Role/World"),
        new(0x007A, "partyWalkTo", OpcodeSupportLevel.Full, "World"),
        new(0x007B, "partyWalkToFast", OpcodeSupportLevel.Full, "World"),
        new(0x007C, "walkToFast", OpcodeSupportLevel.Full, "World"),
        new(0x007D, "moveObject", OpcodeSupportLevel.Full, "World"),
        new(0x007E, "setObjectLayer", OpcodeSupportLevel.Full, "World"),
        new(0x007F, "moveViewport", OpcodeSupportLevel.Full, "World"),
        new(0x0080, "toggleDayNightPalette", OpcodeSupportLevel.Full, "World"),
        new(0x0081, "notFacingObjectJump", OpcodeSupportLevel.Full, "World"),
        new(0x0082, "walkToFastest", OpcodeSupportLevel.Full, "World"),
        new(0x0083, "objectOutOfZoneJump", OpcodeSupportLevel.Full, "World"),
        new(0x0084, "placeUsedItem", OpcodeSupportLevel.Full, "World"),
        new(0x0085, "delay", OpcodeSupportLevel.Full),
        new(0x0086, "itemNotEquippedJump", OpcodeSupportLevel.Full, "Role/Equip"),
        new(0x0087, "animateObject", OpcodeSupportLevel.Full, "World"),
        new(0x0088, "setMagicBaseDamageByCash", OpcodeSupportLevel.Full, "Cash/Magic"),
        new(0x0089, "setBattleResult", OpcodeSupportLevel.Full, "Battle"),
        new(0x008A, "enableAutoBattle", OpcodeSupportLevel.Full, "Battle/World"),
        new(0x008B, "setPalette", OpcodeSupportLevel.Full, "World"),
        new(0x008C, "colorFade", OpcodeSupportLevel.Full, "World"),
        new(0x008D, "increaseLevel", OpcodeSupportLevel.Full, "Role/Rng"),
        new(0x008F, "halveCash", OpcodeSupportLevel.Full, "Cash"),
        new(0x0090, "setObjectScript", OpcodeSupportLevel.Full, "World"),
        new(0x0091, "notFirstOfKindJump", OpcodeSupportLevel.Full, "Battle"),
        new(0x0092, "showMagicCastAnimation", OpcodeSupportLevel.Full, "Battle"),
        new(0x0093, "sceneFade", OpcodeSupportLevel.Full, "World"),
        new(0x0094, "stateMatchJump", OpcodeSupportLevel.Full, "World"),
        new(0x0095, "sceneMatchJump", OpcodeSupportLevel.Full, "World"),
        new(0x0096, "showEndingAnimation", OpcodeSupportLevel.Full),
        new(0x0097, "rideEventObjectFast", OpcodeSupportLevel.Full, "World"),
        new(0x0098, "setFollower", OpcodeSupportLevel.Full, "World"),
        new(0x0099, "changeSceneMap", OpcodeSupportLevel.Full, "World"),
        new(0x009A, "setStateRange", OpcodeSupportLevel.Full, "World"),
        new(0x009B, "fadeToScene", OpcodeSupportLevel.Full, "World"),
        new(0x009C, "enemyDivide", OpcodeSupportLevel.Full, "Battle"),
        new(0x009E, "enemySummon", OpcodeSupportLevel.Full, "Battle"),
        new(0x009F, "enemyTransform", OpcodeSupportLevel.Full, "Battle"),
        new(0x00A0, "quitGame", OpcodeSupportLevel.Full),
        new(0x00A1, "gatherParty", OpcodeSupportLevel.Full, "World"),
        new(0x00A2, "randomBranch", OpcodeSupportLevel.Full, "Rng"),
        new(0x00A3, "playCdMusic", OpcodeSupportLevel.Full, "Audio"),
        new(0x00A4, "scrollFbp", OpcodeSupportLevel.Full),
        new(0x00A5, "showFbpWithEffectSprite", OpcodeSupportLevel.Full),
        new(0x00A6, "backupScreen", OpcodeSupportLevel.Full, "World")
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
            case "removeItem":
                if (!caps.HasInventoryOwner || !caps.HasEquipmentOwner || !caps.HasRoleOwner || !caps.HasPoisonOwner)
                    throw new InvalidDataException($"{command.Position}: content-only command 'removeItem' is unsupported in {contextLabel}. Explicit inventory, equipment, live-role and poison owners are required.");
                pushSuccessor(Next(command));
                if (command.TargetAddress is int shortage) pushSuccessor(shortage);
                return true;
            case "setExtraAttr":
                if (!caps.HasEquipmentOwner)
                    throw new InvalidDataException($"{command.Position}: setExtraAttr requires an explicit equipment owner in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "equipItem":
                if (!caps.HasRoleOwner || !caps.HasEquipmentOwner)
                    throw new InvalidDataException($"{command.Position}: equipItem requires explicit live-role and equipment owners in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "incPlayerAttr":
            case "setPlayerStat":
            case "addMagic":
            case "removeMagic":
            case "halveHp":
            case "killPlayer":
            case "setStatusPlayer":
            case "clearPlayerStatus":
                if (!caps.HasRoleOwner)
                    throw new InvalidDataException($"{command.Position}: {command.Op} requires an explicit live-role owner in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "removeEquipment":
                if (!caps.HasRoleOwner || !caps.HasEquipmentOwner || !caps.HasInventoryOwner)
                    throw new InvalidDataException($"{command.Position}: removeEquipment requires explicit live-role, equipment and inventory owners in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "increaseLevel":
                if (!caps.HasRoleOwner || !caps.HasRandom)
                    throw new InvalidDataException($"{command.Position}: increaseLevel requires explicit live-role and random owners in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "applyPoisonToPlayer":
                if (!caps.HasPoisonOwner || !caps.HasRoleOwner || !caps.HasRandom)
                    throw new InvalidDataException($"{command.Position}: applyPoisonToPlayer requires explicit poison, live-role and random owners in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "curePoisonByObjectIdForPlayer":
            case "curePoisonsByLevel":
                if (!caps.HasPoisonOwner)
                    throw new InvalidDataException($"{command.Position}: {command.Op} requires an explicit poison owner in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "playerLacksPoisonJump":
            case "notPoisonedJump":
                if (!caps.HasPoisonOwner)
                    throw new InvalidDataException($"{command.Position}: {command.Op} requires an explicit poison owner in {contextLabel}.");
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "partyHpNotFullJump":
                if (!caps.HasRoleOwner && !caps.HasWorld)
                    throw new InvalidDataException($"{command.Position}: partyHpNotFullJump requires a live-role or world owner in {contextLabel}.");
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "roleInPartyJump":
                if (!caps.HasRoleOwner)
                    throw new InvalidDataException($"{command.Position}: roleInPartyJump requires an explicit live-role owner in {contextLabel}.");
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "itemNotEquippedJump":
                if (!caps.HasRoleOwner && !caps.HasEquipmentOwner)
                    throw new InvalidDataException($"{command.Position}: itemNotEquippedJump requires a live-role or equipment owner in {contextLabel}.");
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "transformCollectedEnemies":
                if (!caps.HasWorld || !caps.HasInventoryOwner || !caps.HasRandom || !caps.HasCollectTransformItems)
                    throw new InvalidDataException($"{command.Position}: transformCollectedEnemies requires world, inventory, random and store-0 items in {contextLabel}.");
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "changeHp":
            case "changeMp":
                if (!caps.HasRoleOwner && !caps.HasWorld)
                    throw new InvalidDataException($"{command.Position}: {command.Op} requires a live-role or world owner in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "showBuyMenu":
            case "showSellMenu":
                if (!caps.HasCashOwner || !caps.HasInventoryOwner)
                    throw new InvalidDataException($"{command.Position}: {command.Op} requires explicit cash and inventory owners in {contextLabel}.");
                pushSuccessor(Next(command));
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
            case "quitGame":
                // script.c 0x004E / 0x00A0: stop boundary; nothing after it executes.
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
            case "shakeScreen":
            case "useDayPalette":
            case "useNightPalette":
            case "waveScreen":
            case "toggleDayNightPalette":
            case "setPalette":
            case "colorFade":
            case "backupScreen":
            case "setPlayingRng":
            case "playRng":
            case "showFbp":
            case "showEndingAnimation":
            case "scrollFbp":
            case "showFbpWithEffectSprite":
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
            case "boostStat":
                if (!caps.HasBattle && (!caps.HasRoleOwner || !caps.HasEquipmentOwner))
                    throw new InvalidDataException($"{command.Position}: boostStat requires explicit live-role and equipment owners (or battle role hook) in {contextLabel}.");
                if (!BattleEquipmentState.SupportsStatBoost(command.StatField))
                    throw new InvalidDataException($"{command.Position}: temporary stat boost field {command.StatField} is not a supported panel word.");
                pushSuccessor(Next(command));
                return true;
            case "setMagicBaseDamageByMp":
                if (!caps.HasRoleOwner)
                    throw new InvalidDataException($"{command.Position}: setMagicBaseDamageByMp requires an explicit live-role owner in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "setMagicBaseDamageByCash":
                if (!caps.HasCashOwner)
                    throw new InvalidDataException($"{command.Position}: setMagicBaseDamageByCash requires an explicit cash owner in {contextLabel}.");
                pushSuccessor(Next(command));
                return true;
            case "inflictDamageToEnemy":
            case "applyPoisonToEnemy":
            case "curePoisonByObjectIdForEnemy":
            case "changeBattleSprite":
            case "drainHpFromEnemy":
            case "simulateMagic":
            case "halveEnemyHp":
            case "setBattleHidingTime":
            case "killEnemy":
            case "throwWeapon":
            case "enemyUseMagic":
            case "enemyEscape":
            case "stealFromEnemy":
            case "blowAwayEnemies":
            case "setBattleResult":
            case "enableAutoBattle":
            case "enemyTransform":
                pushSuccessor(Next(command));
                return true;
            case "setStatusEnemy":
            case "collectEnemyForItems":
            case "playerFlee":
            case "enemyLacksPoisonJump":
            case "enemyHpAboveJump":
            case "enemyTurnJump":
            case "notFirstOfKindJump":
                pushSuccessor(Next(command));
                pushSuccessor(command.TargetAddress!.Value);
                return true;
            case "enemyDivide":
            case "enemySummon":
                pushSuccessor(Next(command));
                if (command.TargetAddress is int failTarget) pushSuccessor(failTarget);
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

    private static void WriteRoleWord(RoleLiveState roles, BattleEquipmentState? equipment, int roleId, TriggerCommand command)
    {
        int field = command.StatField;
        int slot = field - 11;
        int worn = slot is >= 0 and < BattleEquipmentState.SlotCount ? roles.GetField(roleId, field) : 0;
        if (command.Op == "incPlayerAttr") roles.AddField(roleId, field, command.Amount);
        else roles.SetField(roleId, field, command.Amount);
        // A direct slot clear is not an unequip command: no stock return or equipment script.
        if (worn != 0 && roles.GetField(roleId, field) == 0 && equipment is not null && equipment.Equipment(roleId)[slot] == worn)
        {
            equipment.SetEquipmentSlotWord(roleId, slot, 0);
            equipment.ClearEffectRegister(roleId, slot);
        }
    }

    /// <summary>Executes one shared PAL_InterpretInstruction command against the supplied context.
    /// Returns false when the command is not handled by this shared layer.</summary>
    internal static bool TryExecute(
        TriggerCommand command,
        in SharedExecutionContext ctx,
        out SharedExecutionOutcome outcome)
    {
        if (ctx.BattleScriptState is { } battleValues && battleValues.TryExecute(command, in ctx, out outcome))
            return true;
        var world = ctx.World;
        int caller = ctx.Caller;
        var roles = ctx.RoleLiveState ?? world?.RoleLiveState;
        switch (command.Op)
        {
            case "addItem" when ctx.InventoryLiveState is not null:
                ctx.InventoryLiveState.AddItem(command.ObjectId, command.Amount);
                outcome = new(Next(command));
                return true;
            case "removeItem" when ctx.InventoryLiveState is not null && ctx.EquipmentState is not null && roles is not null && ctx.PartyPoisons is not null:
                outcome = new(ctx.EquipmentState.TryRemoveItem(command.ObjectId, command.Amount, command.TargetAddress is null,
                    ctx.InventoryLiveState, roles, ctx.PartyPoisons) ? Next(command) : command.TargetAddress!.Value);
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
            case "setExtraAttr" when ctx.EquipmentState is not null:
            {
                // script.c 0x0017: i = operand[0] - 0x0B; rgEquipmentEffect[i][operand[1]][wEventObjectID] = (SHORT)operand[2]
                int part = command.EquipPartWord - 0x0B;
                if (part is >= 0 and < BattleEquipmentState.RegisterCount && caller is >= 0 and < BattleEquipmentState.RoleCount)
                    ctx.EquipmentState.SetEffectRegisterField(caller, part, command.StatField, command.Amount);
                outcome = new(Next(command));
                return true;
            }
            case "equipItem" when roles is not null && ctx.EquipmentState is not null:
            {
                // script.c 0x0018: i = operand[0] - 0x0B; g_iCurEquipPart = i; PAL_RemoveEquipmentEffect(wEventObjectID, i);
                int part = command.EquipPartWord - 0x0B;
                ctx.SetCurrentEquipPart?.Invoke(part);
                if (part is >= 0 and < BattleEquipmentState.SlotCount && caller is >= 0 and < BattleEquipmentState.RoleCount)
                {
                    ctx.EquipmentState.RemoveEquipmentEffectOnly(caller, part, roles, ctx.PartyPoisons);
                    int previous = roles.Roles[caller].Equipment[part];
                    if (previous != command.ObjectId)
                    {
                        roles.SetField(caller, 11 + part, command.ObjectId);
                        ctx.EquipmentState.SetEquipmentSlotWord(caller, part, command.ObjectId);
                        if (ctx.InventoryLiveState is not null)
                        {
                            if (!ctx.InventoryLiveState.TryExchangeSingle(command.ObjectId, previous))
                            {
                                ctx.InventoryLiveState.RemoveItem(command.ObjectId, 1);
                                if (previous != 0) ctx.InventoryLiveState.AddItem(previous, 1);
                            }
                        }
                        ctx.EquipmentState.LastUnequippedItem = previous;
                    }
                }
                outcome = new(Next(command));
                return true;
            }
            case "incPlayerAttr" when roles is not null:
            {
                // script.c 0x0019: roleId = operand[2] == 0 ? caller : operand[2] - 1
                int roleId = command.RoleOperand == 0 ? caller : command.RoleOperand - 1;
                if (roleId is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(roleId))
                    WriteRoleWord(roles, ctx.EquipmentState, roleId, command);
                outcome = new(Next(command));
                return true;
            }
            case "setPlayerStat" when roles is not null:
            {
                // script.c 0x001A: if (g_iCurEquipPart != -1) write rgEquipmentEffect[g_iCurEquipPart] else write PlayerRoles
                int roleId = command.RoleOperand == 0 ? caller : command.RoleOperand - 1;
                int equipPart = ctx.GetCurrentEquipPart?.Invoke() ?? -1;
                if (roleId is >= 0 and < BattleEquipmentState.RoleCount)
                {
                    if (equipPart >= 0 && equipPart < BattleEquipmentState.RegisterCount && ctx.EquipmentState is not null)
                        ctx.EquipmentState.SetEffectRegisterField(roleId, equipPart, command.StatField, command.Amount);
                    else if (roles.Roles.ContainsKey(roleId))
                        WriteRoleWord(roles, ctx.EquipmentState, roleId, command);
                }
                outcome = new(Next(command));
                return true;
            }
            case "removeEquipment" when roles is not null && ctx.EquipmentState is not null && ctx.InventoryLiveState is not null:
            {
                // script.c 0x0023: operand[0] is direct 0-based roleId; operand[1] == 0 removes all 6, else 1-based slot
                int roleId = command.RoleOperand;
                if (roleId is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(roleId))
                {
                    if (command.EquipPartWord == 0)
                    {
                        for (int slot = 0; slot < BattleEquipmentState.SlotCount; slot++)
                        {
                            int worn = roles.Roles[roleId].Equipment[slot];
                            if (worn != 0)
                            {
                                ctx.InventoryLiveState.AddItem(worn, 1);
                                roles.SetField(roleId, 11 + slot, 0);
                                ctx.EquipmentState.SetEquipmentSlotWord(roleId, slot, 0);
                            }
                            ctx.EquipmentState.RemoveEquipmentEffectOnly(roleId, slot, roles, ctx.PartyPoisons);
                        }
                    }
                    else
                    {
                        int slot = command.EquipPartWord - 1;
                        if (slot is >= 0 and < BattleEquipmentState.SlotCount)
                        {
                            int worn = roles.Roles[roleId].Equipment[slot];
                            if (worn != 0)
                            {
                                ctx.EquipmentState.RemoveEquipmentEffectOnly(roleId, slot, roles, ctx.PartyPoisons);
                                ctx.InventoryLiveState.AddItem(worn, 1);
                                roles.SetField(roleId, 11 + slot, 0);
                                ctx.EquipmentState.SetEquipmentSlotWord(roleId, slot, 0);
                            }
                        }
                    }
                }
                outcome = new(Next(command));
                return true;
            }
            case "showBuyMenu" when ctx.CashLiveState is not null && ctx.InventoryLiveState is not null:
                // script.c 0x0026: PAL_MakeScene + PAL_BuyMenu(operand0).
                outcome = new(Next(command), Shop: new TriggerShopRequest(Guid.NewGuid(), command.Position, true, command.StoreId));
                return true;
            case "showSellMenu" when ctx.CashLiveState is not null && ctx.InventoryLiveState is not null:
                // script.c 0x0027: PAL_MakeScene + PAL_SellMenu().
                outcome = new(Next(command), Shop: new TriggerShopRequest(Guid.NewGuid(), command.Position, false, 0));
                return true;
            case "addMagic" when roles is not null:
            {
                int roleId = command.RoleOperand == 0 ? caller : command.RoleOperand - 1;
                if (roleId is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(roleId))
                    roles.AddMagic(roleId, command.ObjectId);
                outcome = new(Next(command));
                return true;
            }
            case "removeMagic" when roles is not null:
            {
                int roleId = command.RoleOperand == 0 ? caller : command.RoleOperand - 1;
                if (roleId is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(roleId))
                    roles.RemoveMagic(roleId, command.ObjectId);
                outcome = new(Next(command));
                return true;
            }
            case "halveHp" when roles is not null:
                if (caller is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(caller))
                    roles.HalveHp(caller);
                outcome = new(Next(command));
                return true;
            case "killPlayer" when roles is not null:
                if (caller is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(caller))
                    roles.Kill(caller);
                outcome = new(Next(command));
                return true;
            case "increaseLevel" when roles is not null && ctx.Random is not null:
                if (caller is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(caller))
                    roles.LevelUp(caller, command.Amount, ctx.Random.NextInclusive);
                outcome = new(Next(command));
                return true;
            case "applyPoisonToPlayer" when ctx.PartyPoisons is not null && roles is not null && ctx.Random is not null:
            {
                int poisonId = command.ObjectId;
                int? poisonLevel = ctx.ObjectTable?.GetPoison(poisonId)?.PoisonLevel;
                foreach (int roleId in ResolvePartyTargets(command.Scope, caller, world, ctx.PartyPoisons, roles))
                {
                    if (!roles.Roles.TryGetValue(roleId, out var role)) continue;
                    int poisonRes = ctx.EquipmentState is not null
                        ? ctx.EquipmentState.EffectivePoisonResistance(roleId, role.PoisonResistance)
                        : role.PoisonResistance;
                    if (ctx.Random.NextInclusive(1, 100) <= poisonRes) continue;
                    // PAL_AddPoisonForPlayer installs the ID before invoking its script. An off-party
                    // wearer, duplicate or full row must not run the initial effect (e.g. healing).
                    int playerScript = ctx.ObjectTable?.GetScriptSlot(poisonId, 0,
                        world?.ObjectScripts ?? ctx.BattleScriptState?.ObjectScripts) ?? 0;
                    if (ctx.PartyPoisons.TryAddPoison(roleId, poisonId, playerScript, poisonLevel, out int slot)
                        && playerScript != 0 && ctx.RunPoisonPlayerScript is not null)
                    {
                        int returnedEntry = ctx.RunPoisonPlayerScript(playerScript, roleId);
                        ctx.PartyPoisons.TryUpdateScriptEntry(roleId, slot, returnedEntry);
                    }
                }
                outcome = new(Next(command));
                return true;
            }
            case "curePoisonByObjectIdForPlayer" when ctx.PartyPoisons is not null:
                foreach (int roleId in ResolvePartyTargets(command.Scope, caller, world, ctx.PartyPoisons, roles))
                    ctx.PartyPoisons.CureByKind(roleId, command.ObjectId);
                outcome = new(Next(command));
                return true;
            case "curePoisonsByLevel" when ctx.PartyPoisons is not null:
                foreach (int roleId in ResolvePartyTargets(command.Scope, caller, world, ctx.PartyPoisons, roles))
                    ctx.PartyPoisons.CureByLevel(roleId, command.Amount, ctx.ObjectTable);
                outcome = new(Next(command));
                return true;
            case "setStatusPlayer" when roles is not null:
            {
                bool ok = caller is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(caller)
                    && roles.SetStatus(caller, command.State, command.Amount);
                if (!ok) ctx.MarkFailed();
                else
                {
                    if (ctx.EquipmentState is not null && command.Amount >= BattleEquipmentState.PersistentStatusFloor)
                        ctx.EquipmentState.RecordPersistentStatusOverlay(caller, command.State, command.Amount);
                    ctx.Battle?.TrySetPlayerStatusByRole(caller, command.State, command.Amount);
                }
                outcome = new(Next(command));
                return true;
            }
            case "clearPlayerStatus" when roles is not null:
                if (caller is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(caller))
                {
                    roles.RemoveStatus(caller, command.State);
                    ctx.Battle?.RemovePlayerStatusByRole(caller, command.State);
                }
                outcome = new(Next(command));
                return true;
            case "playerLacksPoisonJump" when ctx.PartyPoisons is not null:
                outcome = new(!ctx.PartyPoisons.IsPoisonedByKind(caller, command.ObjectId)
                    ? command.TargetAddress!.Value : Next(command));
                return true;
            case "notPoisonedJump" when ctx.PartyPoisons is not null:
                outcome = new(!ctx.PartyPoisons.IsPoisonedByLevel(caller, 0, ctx.ObjectTable)
                    ? command.TargetAddress!.Value : Next(command));
                return true;
            case "partyHpNotFullJump" when roles is not null || world is not null:
            {
                bool notFull = false;
                foreach (int roleId in ResolvePartyMembers(world, ctx.PartyPoisons, roles))
                {
                    int hp = roles is not null && roles.Roles.TryGetValue(roleId, out var r) ? r.Hp
                        : world is not null && world.PartyVitals.TryGetValue(roleId, out var v) ? v.Hp : 0;
                    int maxHp = roles is not null && roles.Roles.TryGetValue(roleId, out var r2) ? r2.MaxHp
                        : world is not null && world.PartyVitals.TryGetValue(roleId, out var v2) ? v2.MaxHp : 0;
                    if (hp < maxHp) { notFull = true; break; }
                }
                outcome = new(notFull ? command.TargetAddress!.Value : Next(command));
                return true;
            }
            case "roleInPartyJump" when roles is not null:
            {
                bool found = false;
                foreach (int roleId in ResolvePartyMembers(world, ctx.PartyPoisons, roles))
                    if (roles.Roles.TryGetValue(roleId, out var r) && r.NameWord == command.ObjectId)
                    { found = true; break; }
                outcome = new(found ? command.TargetAddress!.Value : Next(command));
                return true;
            }
            case "itemNotEquippedJump" when roles is not null || ctx.EquipmentState is not null:
            {
                int required = command.Amount == 0 ? 1 : command.Amount;
                int equippedCount = 0;
                foreach (int roleId in ResolvePartyMembers(world, ctx.PartyPoisons, roles))
                {
                    IReadOnlyList<int>? gear = roles is not null && roles.Roles.TryGetValue(roleId, out var r) ? r.Equipment
                        : ctx.EquipmentState?.Equipment(roleId);
                    if (gear is null) continue;
                    for (int slot = 0; slot < Math.Min(BattleEquipmentState.SlotCount, gear.Count); slot++)
                        if (gear[slot] == command.ObjectId) equippedCount++;
                }
                outcome = new(equippedCount < required ? command.TargetAddress!.Value : Next(command));
                return true;
            }
            case "transformCollectedEnemies" when (world is not null || ctx.BattleScriptState is not null)
                && ctx.InventoryLiveState is not null && ctx.Random is not null && ctx.StoreZeroItems is { Count: > 0 }:
            {
                // script.c 0x0034 (PAL_CLASSIC): if wCollectValue > 0, i = min(9, RandomLong(1, wCollectValue)),
                // wCollectValue -= i, grant lprgStore[0].rgwItems[i - 1]; else jump to operand[0].
                int collected = world?.CollectValue ?? ctx.BattleScriptState!.CollectValue;
                if (collected > 0)
                {
                    int draw = ctx.Random.NextInclusive(1, collected);
                    if (draw > 9) draw = 9;
                    if (world is not null) world.CollectValue -= draw;
                    else ctx.BattleScriptState!.CollectValue -= draw;
                    int idx = draw - 1;
                    int itemId = idx < ctx.StoreZeroItems.Count ? ctx.StoreZeroItems[idx] : ctx.StoreZeroItems[^1];
                    ctx.InventoryLiveState.AddItem(itemId, 1);
                    ctx.RecordTransformedItem?.Invoke(itemId);
                    outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                        Guid.NewGuid(), command.Position, "showCollectedItem", itemId));
                }
                else
                {
                    outcome = new(command.TargetAddress!.Value);
                }
                return true;
            }
            case "changeHp" when roles is not null || world is not null:
            {
                if (command.Scope != 0)
                {
                    bool anyChanged = false;
                    if (roles is not null)
                    {
                        foreach (int roleId in ResolvePartyMembers(world, ctx.PartyPoisons, roles))
                            if (roles.IncreaseHpMp(roleId, command.Amount, 0)) anyChanged = true;
                    }
                    else
                    {
                        anyChanged = world!.ChangeHp(command.Scope, caller, command.Amount, command.Position);
                    }
                    if (ctx.SetScriptSuccess is not null) ctx.SetScriptSuccess(anyChanged);
                    else if (!anyChanged) ctx.MarkFailed();
                }
                else
                {
                    bool changed = roles is not null
                        ? roles.IncreaseHpMp(caller, command.Amount, 0)
                        : world!.ChangeHp(0, caller, command.Amount, command.Position);
                    if (!changed) ctx.MarkFailed();
                }
                outcome = new(Next(command));
                return true;
            }
            case "changeMp" when roles is not null || world is not null:
            {
                if (command.Scope != 0)
                {
                    if (roles is not null)
                    {
                        foreach (int roleId in ResolvePartyMembers(world, ctx.PartyPoisons, roles))
                            roles.IncreaseHpMp(roleId, 0, command.Amount);
                    }
                    else
                    {
                        world!.ChangeMp(command.Scope, caller, command.Amount, command.Position);
                    }
                }
                else
                {
                    bool changed = roles is not null
                        ? roles.IncreaseHpMp(caller, 0, command.Amount)
                        : world!.ChangeMp(0, caller, command.Amount, command.Position);
                    if (!changed) ctx.MarkFailed();
                }
                outcome = new(Next(command));
                return true;
            }
            case "setMusic":
                ctx.SetMusic(new TriggerMusicState(command.MusicId, command.MusicMode));
                world?.Audio.ApplySetMusic(command.MusicId, command.MusicMode);
                outcome = new(Next(command));
                return true;
            case "fadeToRed":
                world?.RecordFadeToRed();
                ctx.SetFadedToRed();
                outcome = new(Next(command), Transition: world?.LastFadeToRedSpec is { } red
                    ? new TriggerTransitionRequest(Guid.NewGuid(), command.Position, command.Op, 0, red)
                    : null);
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
                    world.SetObjectState(CurrentObjectId(command.EventObjectId, caller), command.State, command.Position);
                outcome = new(Next(command));
                return true;
            case "hide" when world is not null:
                world.HideObject(caller, command.Frames == 0 ? 800 : command.Frames);
                outcome = new(Next(command));
                return true;
            case "setTriggerMode" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetTriggerMode(CurrentObjectId(command.EventObjectId, caller), command.TriggerModeWord, command.Position);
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
                world.SetObjectPosition(CurrentObjectId(command.EventObjectId, caller),
                    command.TileX, command.TileY, command.Position);
                outcome = new(Next(command));
                return true;
            case "setObjectGesture" when world is not null:
                world.SetGesture(caller, command.Frame);
                outcome = new(Next(command));
                return true;
            case "setTriggerEntry" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetObjectEntry(CurrentObjectId(command.EventObjectId, caller), command.Value, true, command.Position);
                outcome = new(Next(command));
                return true;
            case "setAutoEntry" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetObjectEntry(CurrentObjectId(command.EventObjectId, caller), command.Value, false, command.Position);
                outcome = new(Next(command));
                return true;
            case "setBattlefield" when world is not null:
                world.SetBattlefield(command.Frames);
                outcome = new(Next(command));
                return true;
            case "fadeOut" when world is not null:
            {
                world.NeedToFadeIn = true;
                int delay = command.FadeOutDelay == 0 ? 1 : command.FadeOutDelay;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeOut", delay,
                    ScreenTransitionSpec.FadeOut(delay, world.PaletteId, world.NightPalette)));
                return true;
            }
            case "fadeIn" when world is not null:
            {
                world.NeedToFadeIn = false;
                int delay = (short)command.FadeOutDelay > 0 ? command.FadeOutDelay : 1;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeIn", delay,
                    ScreenTransitionSpec.FadeIn(delay, world.PaletteId, world.NightPalette)));
                return true;
            }
            case "sceneFade" when world is not null:
            {
                world.NeedToFadeIn = command.Amount < 0;
                int step = command.Amount == 0 ? 1 : command.Amount;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "sceneFade", step,
                    ScreenTransitionSpec.SceneFade(step, world.PaletteId, world.NightPalette)));
                return true;
            }
            case "fadeToScene" when world is not null:
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeToScene", 2,
                    ScreenTransitionSpec.FadeToScene(world.PaletteId, world.NightPalette)));
                return true;
            case "shakeScreen" when world is not null:
                world.SetScreenShake(command.Frames, command.Value);
                outcome = new(Next(command));
                return true;
            case "useDayPalette" when world is not null:
                world.SetNightPalette(false);
                outcome = new(Next(command));
                return true;
            case "useNightPalette" when world is not null:
                world.SetNightPalette(true);
                outcome = new(Next(command));
                return true;
            case "waveScreen" when world is not null:
                world.SetScreenWave(command.Value, command.Amount);
                outcome = new(Next(command));
                return true;
            case "toggleDayNightPalette" when world is not null:
            {
                world.SetNightPalette(!world.NightPalette);
                bool paletteOnly = command.Value != 0;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "toggleDayNightPalette", paletteOnly ? 0 : 1,
                    ScreenTransitionSpec.ToggleDayNightPalette(paletteOnly, world.PaletteId, world.NightPalette)));
                return true;
            }
            case "setPalette" when world is not null:
                world.SetPalette(command.Value);
                outcome = new(Next(command));
                return true;
            case "colorFade" when world is not null:
            {
                world.NeedToFadeIn = false;
                int delay = command.FadeOutDelay == 0 ? 1 : command.FadeOutDelay;
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "colorFade", delay,
                    ScreenTransitionSpec.ColorFade((byte)command.Value, delay, command.Scope != 0, world.PaletteId, world.NightPalette)));
                return true;
            }
            case "backupScreen" when world is not null:
                world.RequestScreenBackup();
                outcome = new(Next(command));
                return true;
            case "setParty" when world is not null:
                world.SetParty(command.Role0, command.Role1, command.Role2);
                ctx.PartyPoisons?.ResetForPartyChange(world.PartyRoles);
                ctx.ReplayEquipments?.Invoke();
                outcome = new(Next(command));
                return true;
            case "setStateRange" when world is not null:
                world.SetStateRange(command.EventObjectId, command.ToEventObjectId, command.State, command.Position);
                outcome = new(Next(command));
                return true;
            case "changeHpMp" when world is not null || roles is not null:
            {
                bool changed = false;
                if (world is not null)
                    changed = world.ChangeHpMp(command.Scope, caller, command.Amount, command.Position);
                else
                    foreach (int roleId in ResolvePartyTargets(command.Scope, caller, null, ctx.PartyPoisons, roles))
                        changed |= roles!.IncreaseHpMp(roleId, command.Amount, command.Amount);
                if (command.Scope == 0 && !changed) ctx.MarkFailed();
                outcome = new(Next(command));
                return true;
            }
            case "revivePlayer" when roles is not null || world is not null:
            {
                // script.c 0x0022: revive dead roles, cure poisons <= 3, clear statuses <= 999, set ScriptSuccess
                if (command.Scope != 0)
                {
                    bool anyRevived = false;
                    foreach (int roleId in ResolvePartyMembers(world, ctx.PartyPoisons, roles))
                    {
                        if (TryReviveOne(roleId, command.Amount, roles, world, ctx.PartyPoisons, ctx.ObjectTable, command.Position))
                            anyRevived = true;
                    }
                    if (ctx.SetScriptSuccess is not null) ctx.SetScriptSuccess(anyRevived);
                    else if (!anyRevived) ctx.MarkFailed();
                }
                else
                {
                    if (!TryReviveOne(caller, command.Amount, roles, world, ctx.PartyPoisons, ctx.ObjectTable, command.Position))
                        ctx.MarkFailed();
                }
                outcome = new(Next(command));
                return true;
            }
            case "fadeScene" when world is not null:
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeScene", command.FadeSpeed,
                    ScreenTransitionSpec.FadeScene(command.FadeSpeed, world.PaletteId, world.NightPalette)));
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
                outcome = new(arrived ? Next(command) : command.Position.SourceAddress, AutoPartyMovementPending: !arrived);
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
                outcome = new(arrived ? Next(command) : command.Position.SourceAddress, AutoPartyMovementPending: !arrived);
                return true;
            }
            case "setObjectPositionRelativeToParty" when world is not null:
                world.SetObjectPositionRelativeToParty(CurrentObjectId(command.EventObjectId, caller),
                    command.OffsetX, command.OffsetY, command.Position);
                outcome = new(Next(command));
                return true;
            case "setObjectFacing" when world is not null:
                if (command.EventObjectId != 0)
                    world.SetObjectFacing(CurrentObjectId(command.EventObjectId, caller),
                        command.Direction, command.Frame, command.Position);
                outcome = new(Next(command));
                return true;
            case "walkNpcStep" when world is not null:
                world.WalkNpcStep(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId,
                    command.OffsetX, command.OffsetY, command.Position);
                outcome = new(Next(command));
                return true;
            case "moveObject" when world is not null:
                world.MoveObject(CurrentObjectId(command.EventObjectId, caller),
                    command.OffsetX, command.OffsetY, command.Position);
                outcome = new(Next(command));
                return true;
            case "setObjectLayer" when world is not null:
                world.SetObjectLayer(CurrentObjectId(command.EventObjectId, caller),
                    command.State, command.Position);
                outcome = new(Next(command));
                return true;
            case "animateObject" when world is not null:
                world.AnimateObject(command.EventObjectId is 0 or 0xffff ? caller : command.EventObjectId);
                outcome = new(Next(command));
                return true;
            case "syncState" when world is not null:
                world.SyncState(caller, CurrentObjectId(command.EventObjectId, caller),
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
                if (command.Frames != 0xFFFF && (command.OffsetX != 0 || command.OffsetY != 0))
                {
                    // script.c 0x007F is a do/while with a signed frame limit.
                    int count = Math.Max(1, (int)(short)command.Frames);
                    outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                        Guid.NewGuid(), command.Position, command.Op, count));
                    return true;
                }
                int? redraw = world.MoveViewport(command.OffsetX, command.OffsetY, command.Frames);
                outcome = redraw is int param
                    ? new(Next(command), Transition: new TriggerTransitionRequest(Guid.NewGuid(), command.Position, command.Op, param))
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
                outcome = new(world.DoesObjectStateMatch(CurrentObjectId(command.EventObjectId, caller),
                    command.State, command.Position) ? command.TargetAddress!.Value : Next(command));
                return true;
            case "sceneMatchJump" when world is not null:
                outcome = new(world.EffectiveSceneId == command.SceneId ? command.TargetAddress!.Value : Next(command));
                return true;
            // Audio state-machine opcodes (0x0045, 0x0047, 0x0077, 0x00A3) + M8-ObservableStub (0x0092).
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
                world?.RecordStopMusic(command.Position, command.Frames == 0 ? 2 : command.Frames * 3, command.Frames);
                outcome = new(Next(command));
                return true;
            case "playCdMusic":
                ctx.SetMusic(new TriggerMusicState(command.MusicId, 0));
                world?.RecordCdMusic(command.Position, command.Amount, command.MusicId);
                outcome = new(Next(command));
                return true;
            case "showMagicCastAnimation":
                // WIN95 contract (script.c:2639-2664): strict InBattle gate (exploration is a pure no-op).
                if (ctx.Battle is null)
                {
                    outcome = new(Next(command));
                    return true;
                }
                else
                {
                    var segment = ctx.Battle.BeginMagicCastAnimation(command.RoleOperand);
                    world?.RecordMagicCastAnimation(command.Position, command.RoleOperand);
                    outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                        Guid.NewGuid(), command.Position, "showMagicCastAnimation", command.RoleOperand,
                        MagicCastSegment: segment));
                    return true;
                }
            // M8-9 combat script opcodes (28 M8-Combat + 0x0030 boostStat Full upgrade).
            case "boostStat":
            {
                int roleId = command.RoleOperand == 0 ? caller : command.RoleOperand - 1;
                if (!BattleEquipmentState.SupportsStatBoost(command.StatField))
                    throw new InvalidDataException($"{command.Position}: temporary stat boost field {command.StatField} is not a supported panel word.");
                ctx.Battle?.BoostPlayerStatByRole(roleId, command.StatField, command.Amount);
                if (ctx.EquipmentState is not null && roles is not null && roleId is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(roleId))
                {
                    int baseVal = roles.GetField(roleId, command.StatField);
                    int boostVal = unchecked((ushort)(baseVal * command.Amount / 100));
                    ctx.EquipmentState.SetEffectRegisterField(roleId, BattleEquipmentState.SlotCount, command.StatField, boostVal);
                }
                outcome = new(Next(command));
                return true;
            }
            case "changeBattleSprite":
                if (ctx.EquipmentState is not null && caller is >= 0 and < BattleEquipmentState.RoleCount)
                    ctx.EquipmentState.SetEffectRegisterField(caller, BattleEquipmentState.SlotCount, 1, command.Value);
                ctx.Battle?.SetBattleSpriteOverrideByRole(caller, command.Value);
                outcome = new(Next(command));
                return true;
            case "playerFlee":
                if (ctx.Battle is not null && !ctx.Battle.TryPlayerScriptFlee())
                    outcome = new(command.TargetAddress!.Value);
                else
                    outcome = new(Next(command));
                return true;
            case "enableAutoBattle":
                if (world is not null) world.AutoBattle = true;
                if (ctx.BattleScriptState is not null) ctx.BattleScriptState.AutoBattle = true;
                ctx.Battle?.EnableAutoBattle();
                outcome = new(Next(command));
                return true;
            case "setBattleResult":
                ctx.Battle?.SetScriptBattleResult(command.Value);
                outcome = new(Next(command));
                return true;
            case "enemyTurnJump":
                outcome = new(ctx.Battle is { IsEnemyMoving: true } ? command.TargetAddress!.Value : Next(command));
                return true;
            case "inflictDamageToEnemy":
                ctx.Battle?.InflictDamageToEnemy(command.Scope, caller, command.Amount);
                outcome = new(Next(command));
                return true;
            case "drainHpFromEnemy":
                ctx.Battle?.DrainHpFromEnemy(caller, command.Amount, roles);
                outcome = new(Next(command));
                return true;
            case "halveEnemyHp":
                ctx.Battle?.HalveEnemyHp(caller, command.Amount);
                outcome = new(Next(command));
                return true;
            case "killEnemy":
                ctx.Battle?.KillEnemy(caller);
                outcome = new(Next(command));
                return true;
            case "enemyHpAboveJump":
                outcome = new(ctx.Battle is not null && ctx.Battle.IsEnemyHpAbovePercent(caller, command.Amount, ctx.ObjectTable, ctx.EnemyTemplates)
                    ? command.TargetAddress!.Value : Next(command));
                return true;
            case "collectEnemyForItems":
            {
                int before = ctx.Battle?.CollectValueDelta ?? 0;
                bool collected = ctx.Battle is not null && ctx.Battle.TryCollectEnemy(caller, world);
                if (collected && ctx.BattleScriptState is not null)
                    ctx.BattleScriptState.CollectValue += ctx.Battle!.CollectValueDelta - before;
                outcome = new(collected ? Next(command) : command.TargetAddress!.Value);
                return true;
            }
            case "stealFromEnemy":
                ctx.Battle?.StealFromEnemy(caller, command.Amount, ctx.CashLiveState, ctx.InventoryLiveState);
                outcome = new(Next(command));
                return true;
            case "applyPoisonToEnemy":
                ctx.Battle?.ApplyPoisonToEnemy(command.Scope, caller, command.ObjectId, ctx.ObjectTable, world,
                    ctx.RunPoisonEnemyScript, ctx.BattleScriptState?.ObjectScripts);
                outcome = new(Next(command));
                return true;
            case "curePoisonByObjectIdForEnemy":
                ctx.Battle?.CurePoisonByObjectIdForEnemy(command.Scope, caller, command.ObjectId);
                outcome = new(Next(command));
                return true;
            case "setStatusEnemy":
                outcome = new(ctx.Battle is not null && ctx.Battle.TrySetEnemyStatus(caller, command.State, command.Amount, ctx.ObjectTable)
                    ? Next(command) : command.TargetAddress!.Value);
                return true;
            case "enemyLacksPoisonJump":
                outcome = new(ctx.Battle is null || !ctx.Battle.EnemyHasPoison(caller, command.ObjectId)
                    ? command.TargetAddress!.Value : Next(command));
                return true;
            case "simulateMagic":
            {
                int target = command.RoleOperand - 1;
                if (target < 0) target = caller;
                ctx.Battle?.SimulateMagic(target, command.ObjectId, command.Amount, ctx.ObjectTable, ctx.MagicTable, ctx.BattlefieldMagicEffects);
                outcome = new(Next(command));
                return true;
            }
            case "throwWeapon":
                ctx.Battle?.ThrowWeapon(caller, command.ObjectId, command.Amount, ctx.ObjectTable, ctx.MagicTable, ctx.BattlefieldMagicEffects);
                outcome = new(Next(command));
                return true;
            case "setMagicBaseDamageByMp":
            {
                int mult = command.Amount == 0 ? 8 : command.Amount;
                int magicNum = ctx.ObjectTable?.GetMagic(command.ObjectId)?.MagicId ?? command.ObjectId;
                int mp = roles is not null && roles.Roles.TryGetValue(caller, out var r) ? r.Mp : 0;
                if (ctx.MagicTable is not null)
                    ctx.MagicTable.GetOrCreate(magicNum).BaseDamage = unchecked((ushort)(mp * mult));
                if (roles is not null && roles.Roles.ContainsKey(caller))
                    roles.SetField(caller, 10, 0);
                outcome = new(Next(command));
                return true;
            }
            case "setMagicBaseDamageByCash":
            {
                int spend = ctx.CashLiveState is not null ? (int)Math.Min(ctx.CashLiveState.Cash, 5000u) : 0;
                if (spend > 0) ctx.CashLiveState!.TryChange(-spend);
                int magicNum = ctx.ObjectTable?.GetMagic(command.ObjectId)?.MagicId ?? command.ObjectId;
                if (ctx.MagicTable is not null)
                    ctx.MagicTable.GetOrCreate(magicNum).BaseDamage = unchecked((ushort)(spend * 2 / 5));
                outcome = new(Next(command));
                return true;
            }
            case "enemyUseMagic":
                ctx.Battle?.SetEnemyMagic(caller, command.ObjectId, command.Amount);
                outcome = new(Next(command));
                return true;
            case "setBattleHidingTime":
                ctx.Battle?.SetPendingHidingTime(command.Amount);
                outcome = new(Next(command));
                return true;
            case "enemyEscape":
                ctx.Battle?.EnemyEscape();
                outcome = new(Next(command));
                return true;
            case "blowAwayEnemies":
                ctx.Battle?.SetBlowOffset(command.Amount);
                outcome = new(Next(command));
                return true;
            case "notFirstOfKindJump":
                outcome = new(ctx.Battle is not null && ctx.Battle.IsEnemyNotFirstOfKind(caller)
                    ? command.TargetAddress!.Value : Next(command));
                return true;
            case "enemyDivide":
                outcome = new(ctx.Battle is not null && ctx.Battle.TryDivideEnemy(caller, command.Amount)
                    ? Next(command) : (command.TargetAddress ?? Next(command)));
                return true;
            case "enemySummon":
                outcome = new(ctx.Battle is not null && ctx.Battle.TrySummonEnemy(caller, command.ObjectId, command.Amount, ctx.ObjectTable, ctx.EnemyTemplates)
                    ? Next(command) : (command.TargetAddress ?? Next(command)));
                return true;
            case "enemyTransform":
                ctx.Battle?.TryTransformEnemy(caller, command.ObjectId, ctx.ObjectTable, ctx.EnemyTemplates);
                outcome = new(Next(command));
                return true;
            case "setPlayingRng":
                // script.c 0x0036: gpGlobals->iCurPlayingRNG = operand[0].
                if (world is not null)
                    world.CurrentPlayingRng = command.Value;
                outcome = new(Next(command));
                return true;
            case "playRng":
            {
                // script.c 0x0037: PAL_RNGPlay(iCurPlayingRNG, start, end > 0 ? end : -1, speed > 0 ? speed : 16).
                int rngId = world?.CurrentPlayingRng ?? 0;
                var spec = RngPlaybackSpec.FromScriptOperands(rngId, command.Frame, command.Frames, command.Speed);
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "playRng", rngId, RngPlayback: spec));
                return true;
            }
            case "showFbp":
                // script.c 0x0076 (WIN95): SDL_FillRect(gpScreen, NULL, 0); VIDEO_UpdateScreen(NULL);
                world?.RequestClearScreen();
                outcome = new(Next(command));
                return true;
            case "showEndingAnimation":
            case "scrollFbp":
            case "showFbpWithEffectSprite":
                // script.c 0x0096 / 0x00A4 / 0x00A5 (WIN95): named no-ops; ending animation & FBP scrolls
                // are orchestrated inside 0x00A0 PAL_EndingScreen on WIN95.
                outcome = new(Next(command));
                return true;
            case "quitGame":
            {
                // script.c 0x00A0 (WIN95): PAL_EndingScreen() (excluding SDLPAL PAL_AdditionalCredits), then stop.
                int rngId = world?.CurrentPlayingRng ?? 0;
                outcome = new(0, Stopped: true, Ending: new TriggerEndingRequest(
                    Guid.NewGuid(), command.Position, new EndingSequenceSession(rngId)));
                return true;
            }
            default:
                outcome = default;
                return false;
        }
    }

    // script.c:624-639 folds only pCurrent's zero-based index, not wCurEventObjectID or the caller.
    private static int CurrentObjectId(int operand, int caller)
    {
        if (operand is 0 or 0xffff) return caller;
        return operand - 1 > 0x9000 ? operand - 0x9000 : operand;
    }

    private static bool TryReviveOne(
        int roleId,
        int healthTenths,
        RoleLiveState? roles,
        DynamicEventWorld? world,
        PartyPoisonState? poisons,
        RuntimeObjectUnionTable? objectTable,
        TriggerPosition position)
    {
        bool revived = false;
        if (roles is not null && roles.Roles.TryGetValue(roleId, out var role))
        {
            if (role.Hp == 0)
            {
                roles.SetVitals(roleId, role.MaxHp * healthTenths / 10, role.Mp);
                revived = true;
            }
        }
        else if (world is not null)
        {
            revived = world.RevivePlayerSingle(roleId, healthTenths, position);
        }
        if (revived)
        {
            poisons?.CureByLevel(roleId, 3, objectTable);
            roles?.RemoveAllClearableStatuses(roleId);
        }
        return revived;
    }

    private static IReadOnlyList<int> ResolvePartyMembers(DynamicEventWorld? world, PartyPoisonState? poisons, RoleLiveState? roles)
    {
        if (world is not null) return world.PartyRoles;
        if (poisons is not null) return poisons.PartyRoleIds;
        if (roles is not null) return roles.Roles.Keys.Order().ToArray();
        return [];
    }

    private static IEnumerable<int> ResolvePartyTargets(int scope, int caller, DynamicEventWorld? world, PartyPoisonState? poisons, RoleLiveState? roles)
    {
        if (scope == 0) return [caller];
        return ResolvePartyMembers(world, poisons, roles);
    }

    private static int Next(TriggerCommand command) => command.NextAddress
        ?? throw new InvalidDataException($"{command.Position}: execution requires a next command.");
}
