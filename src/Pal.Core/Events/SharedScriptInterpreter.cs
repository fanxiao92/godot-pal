using Pal.Core.Battle;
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
    bool HasCollectTransformItems = false);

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
    public Action<int>? RecordTransformedItem { get; init; }
    public Action? ReplayEquipments { get; init; }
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
        new(0x0013, "setObjectPosition", OpcodeSupportLevel.Full, "World"),
        new(0x0014, "setObjectGesture", OpcodeSupportLevel.Full, "World"),
        new(0x0015, "setPartyFacing", OpcodeSupportLevel.Full, "World"),
        new(0x0017, "setExtraAttr", OpcodeSupportLevel.Full, "Equip"),
        new(0x0018, "equipItem", OpcodeSupportLevel.Full, "Role/Equip/Inv"),
        new(0x0019, "incPlayerAttr", OpcodeSupportLevel.Full, "Role"),
        new(0x001A, "setPlayerStat", OpcodeSupportLevel.Full, "Role/Equip"),
        new(0x001B, "changeHp", OpcodeSupportLevel.Full, "Role/World"),
        new(0x001C, "changeMp", OpcodeSupportLevel.Full, "Role/World"),
        new(0x001D, "changeHpMp", OpcodeSupportLevel.Full, "World"),
        new(0x001E, "changeCash", OpcodeSupportLevel.Full, "Cash"),
        new(0x001F, "addItem", OpcodeSupportLevel.Full, "Inv"),
        new(0x0020, "removeItem", OpcodeSupportLevel.Full, "Inv/Equip/Role/Poison"),
        new(0x0022, "revivePlayer", OpcodeSupportLevel.Full, "Role/World/Poison"),
        new(0x0023, "removeEquipment", OpcodeSupportLevel.Full, "Role/Equip/Inv"),
        new(0x0024, "setAutoEntry", OpcodeSupportLevel.Full, "World"),
        new(0x0025, "setTriggerEntry", OpcodeSupportLevel.Full, "World"),
        new(0x0029, "applyPoisonToPlayer", OpcodeSupportLevel.Full, "Poison/Rng"),
        new(0x002B, "curePoisonByObjectIdForPlayer", OpcodeSupportLevel.Full, "Poison"),
        new(0x002C, "curePoisonsByLevel", OpcodeSupportLevel.Full, "Poison"),
        new(0x002D, "setStatusPlayer", OpcodeSupportLevel.Full, "Role"),
        new(0x002F, "clearPlayerStatus", OpcodeSupportLevel.Full, "Role"),
        new(0x0034, "transformCollectedEnemies", OpcodeSupportLevel.Full, "World/Inv/Rng"),
        new(0x0040, "setTriggerMode", OpcodeSupportLevel.Full, "World"),
        new(0x0041, "markFailed", OpcodeSupportLevel.Full),
        new(0x0043, "setMusic", OpcodeSupportLevel.Full, "State"),
        new(0x0046, "setPartyPos", OpcodeSupportLevel.Full, "World"),
        new(0x0049, "setState", OpcodeSupportLevel.Full, "World"),
        new(0x004A, "setBattlefield", OpcodeSupportLevel.Full, "World"),
        new(0x004D, "waitForAnyKey", OpcodeSupportLevel.Full),
        new(0x004E, "requestReload", OpcodeSupportLevel.Full),
        new(0x004F, "fadeToRed", OpcodeSupportLevel.Full),
        new(0x0050, "fadeOut", OpcodeSupportLevel.Full, "World"),
        new(0x0052, "hide", OpcodeSupportLevel.Full, "World"),
        new(0x0055, "addMagic", OpcodeSupportLevel.Full, "Role"),
        new(0x0056, "removeMagic", OpcodeSupportLevel.Full, "Role"),
        new(0x0058, "itemShortageJump", OpcodeSupportLevel.Full, "Inv"),
        new(0x005A, "halveHp", OpcodeSupportLevel.Full, "Role"),
        new(0x005D, "playerLacksPoisonJump", OpcodeSupportLevel.Full, "Poison"),
        new(0x005F, "killPlayer", OpcodeSupportLevel.Full, "Role"),
        new(0x0061, "notPoisonedJump", OpcodeSupportLevel.Full, "Poison"),
        new(0x006D, "setSceneScripts", OpcodeSupportLevel.Full, "World"),
        new(0x0073, "fadeScene", OpcodeSupportLevel.Full, "World"),
        new(0x0074, "partyHpNotFullJump", OpcodeSupportLevel.Full, "Role/World"),
        new(0x0075, "setParty", OpcodeSupportLevel.Full, "World"),
        new(0x0078, "noop", OpcodeSupportLevel.Full),
        new(0x0079, "roleInPartyJump", OpcodeSupportLevel.Full, "Role/World"),
        new(0x0085, "delay", OpcodeSupportLevel.Full),
        new(0x0086, "itemNotEquippedJump", OpcodeSupportLevel.Full, "Role/Equip"),
        new(0x008D, "increaseLevel", OpcodeSupportLevel.Full, "Role/Rng"),
        new(0x008F, "halveCash", OpcodeSupportLevel.Full, "Cash"),
        new(0x0090, "setObjectScript", OpcodeSupportLevel.Full, "World"),
        new(0x009A, "setStateRange", OpcodeSupportLevel.Full, "World"),
        new(0x00A2, "randomBranch", OpcodeSupportLevel.Full, "Rng")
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
                pushSuccessor(Next(command));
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
                    roles.AddField(roleId, command.StatField, command.Amount);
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
                        roles.SetField(roleId, command.StatField, command.Amount);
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
                    if (ctx.Random.NextInclusive(1, 100) > poisonRes)
                    {
                        if (!ctx.PartyPoisons.IsPoisonedByKind(roleId, poisonId))
                        {
                            int playerScript = ctx.ObjectTable is not null
                                ? ctx.ObjectTable.GetScriptSlot(poisonId, 0, world?.ObjectScripts) : 0;
                            int returnedEntry = playerScript != 0 && ctx.RunPoisonPlayerScript is not null
                                ? ctx.RunPoisonPlayerScript(playerScript, roleId) : playerScript;
                            ctx.PartyPoisons.TryAddPoison(roleId, poisonId, returnedEntry, poisonLevel);
                        }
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
                else if (ctx.EquipmentState is not null && command.Amount >= BattleEquipmentState.PersistentStatusFloor)
                    ctx.EquipmentState.RecordPersistentStatusOverlay(caller, command.State, command.Amount);
                outcome = new(Next(command));
                return true;
            }
            case "clearPlayerStatus" when roles is not null:
                if (caller is >= 0 and < BattleEquipmentState.RoleCount && roles.Roles.ContainsKey(caller))
                    roles.RemoveStatus(caller, command.State);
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
            case "transformCollectedEnemies" when world is not null && ctx.InventoryLiveState is not null && ctx.Random is not null && ctx.StoreZeroItems is { Count: > 0 }:
            {
                // script.c 0x0034 (PAL_CLASSIC): if wCollectValue > 0, i = min(9, RandomLong(1, wCollectValue)),
                // wCollectValue -= i, grant lprgStore[0].rgwItems[i - 1]; else jump to operand[0].
                if (world.CollectValue > 0)
                {
                    int draw = ctx.Random.NextInclusive(1, world.CollectValue);
                    if (draw > 9) draw = 9;
                    world.CollectValue -= draw;
                    int idx = draw - 1;
                    int itemId = idx < ctx.StoreZeroItems.Count ? ctx.StoreZeroItems[idx] : ctx.StoreZeroItems[^1];
                    ctx.InventoryLiveState.AddItem(itemId, 1);
                    ctx.RecordTransformedItem?.Invoke(itemId);
                    outcome = new(Next(command));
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
                outcome = new(Next(command), Transition: new TriggerTransitionRequest(
                    Guid.NewGuid(), command.Position, "fadeOut", command.FadeOutDelay == 0 ? 1 : command.FadeOutDelay));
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
            case "changeHpMp" when world is not null:
            {
                bool changed = world.ChangeHpMp(command.Scope, caller, command.Amount, command.Position);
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
                    Guid.NewGuid(), command.Position, "fadeScene", command.FadeSpeed));
                return true;
            default:
                outcome = default;
                return false;
        }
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
