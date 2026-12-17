using System.Collections.ObjectModel;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>Per-role effect row of one equipment object's equip script (global.c script 0x0017/0x001A/0x002D word writes).
/// The optional stat words cover PLAYERROLES stat 18/21/22 equipment writes (magicStrength, fleeRate,
/// poisonResistance). AttackAll and CooperativeMagic retain nullable field 4/65 WORDs in content and
/// equipment registers; a non-zero selected attackAll word grants the reference all-target attack
/// (PAL_PlayerCanAttackAll) while selected combat still rejects nonzero cooperativeMagic values.</summary>
public sealed record BattleEquipmentEffect(int Attack, int Defense, int Dexterity, int BattleSprite, IReadOnlyList<int> Statuses,
    int? MagicPower = null, int? FleeRate = null, int? PoisonResistance = null)
{
    public int? AttackAll { get; init; }
    public int? CooperativeMagic { get; init; }
}

/// <summary>Authored equip-script closure for one object: exactly six role-indexed effect rows (ObjectId is 1..65535).</summary>
public sealed record BattleEquipmentObject(int ObjectId, IReadOnlyList<BattleEquipmentEffect> Effects)
{
    public IReadOnlyList<BattleEquipmentEffect> Effects { get; init; } =
        Effects is { Count: BattleEquipmentState.RoleCount }
            ? Effects
            : throw new ArgumentException(
                $"Equipment object {ObjectId} requires exactly {BattleEquipmentState.RoleCount} role effect rows.",
                nameof(Effects));
}

/// <summary>Formal six-role equipment initialization (PAL_UpdateEquipments, global.c:1352) and effective panel
/// projections (PAL_GetPlayerAttackStrength/Defense/Dexterity global.c 1736/1800/1832 and PAL_GetPlayerBattleSprite
/// global.c 1978-2008). Retains the nullable field 65 equipment word for selected-combat validation;
/// the field 4 attackAll word is the reference all-target capability source.</summary>
public sealed partial class BattleEquipmentState
{
    public const int RoleCount = 6;   // MAX_PLAYER_ROLES (palcommon.h)
    public const int SlotCount = 6;   // MAX_PLAYER_EQUIPMENTS (kBodyPartHead..kBodyPartWear)
    public const int RegisterCount = SlotCount + 1; // kBodyPartExtra: numeric registers stay zero, nullable words stay unwritten
    public const int StatusCount = 9; // kStatusAll
    internal const int PersistentStatusFloor = 1000; // PAL_RemovePlayerStatus keeps values above 999 (global.c:2297)
    internal const int GoodStatusFirstIndex = 5;     // bravery, protect, haste, dualAttack (global.h tagSTATUS)
    internal const int PuppetStatusIndex = 4;        // kStatusPuppet: cleared by PAL_StartBattle for dead entrants (battle.c:1576)

    private readonly int[,] equipment = new int[RoleCount, SlotCount];
    private readonly int[,] attack = new int[RoleCount, RegisterCount];
    private readonly int[,] defense = new int[RoleCount, RegisterCount];
    private readonly int[,] dexterity = new int[RoleCount, RegisterCount];
    private readonly int[,] battleSprite = new int[RoleCount, RegisterCount];
    private readonly int[,] magicPower = new int[RoleCount, RegisterCount];
    private readonly int[,] fleeRate = new int[RoleCount, RegisterCount];
    private readonly int[,] poisonResistance = new int[RoleCount, RegisterCount];
    private readonly int[,,] elementalResistance = new int[RoleCount, RegisterCount, 5];
    private readonly int?[,] attackAll = new int?[RoleCount, RegisterCount];
    private readonly int?[,] cooperativeMagic = new int?[RoleCount, RegisterCount];
    private readonly Dictionary<(int RoleId, int RegisterIndex, int Field), int> extraFieldRegisters = new();
    private readonly int[,] statuses = new int[RoleCount, StatusCount];

    /// <summary>gpGlobals->wLastUnequippedItem written by script.c 0x0018.</summary>
    public int LastUnequippedItem { get; internal set; }

    private BattleEquipmentState() { }

    /// <summary>Creates a mutable empty equipment state suitable for script-driven initialization
    /// and PAL_UpdateEquipments recalculation.</summary>
    public static BattleEquipmentState CreateEmpty() => new();
    /// <summary>True only when the six-role grid was declared; an undeclared zero state keeps the old
    /// zero-equipment domain instead of licensing the exact-grid agreement checks.</summary>
    public bool Declared { get; private init; }

    /// <summary>Zero state when no role carries equipment; throws before any state when non-zero equipment lacks the six-role closure.</summary>
    public static BattleEquipmentState Initialize(TriggerBattleContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.RoleEquipment.Count == 0)
        {
            if (content.InitialRoles.Values.Any(role => role.Equipment.Any(value => value != 0)))
                throw new InvalidDataException("$.roleEquipment: non-zero role equipment requires the declared six-role equipment closure.");
            return new();
        }
        return Initialize(content.RoleEquipment, content.EquipmentObjects);
    }

    /// <summary>Initializes all registers, then copies every equipped object's effect row to its (role, slot)
    /// context. Nullable WORDs preserve explicit zero; item zero and unwritten registers remain null.</summary>
    public static BattleEquipmentState Initialize(IReadOnlyList<IReadOnlyList<int>> roleEquipment,
        IReadOnlyDictionary<int, BattleEquipmentObject> equipmentObjects)
    {
        ArgumentNullException.ThrowIfNull(roleEquipment);
        ArgumentNullException.ThrowIfNull(equipmentObjects);
        ValidateEquipmentClosure(roleEquipment, equipmentObjects.Values.ToList(), []);
        var state = new BattleEquipmentState() { Declared = true };
        for (int role = 0; role < RoleCount; role++)
            for (int slot = 0; slot < SlotCount; slot++)
            {
                int objectId = roleEquipment[role][slot];
                state.equipment[role, slot] = objectId;
                if (objectId == 0) continue;
                if (!equipmentObjects.TryGetValue(objectId, out BattleEquipmentObject? obj))
                    throw new InvalidDataException($"$.roleEquipment[{role}][{slot}]: equipment object {objectId} is not declared.");
                BattleEquipmentEffect effect = obj.Effects[role];
                state.attack[role, slot] = effect.Attack;
                state.defense[role, slot] = effect.Defense;
                state.dexterity[role, slot] = effect.Dexterity;
                state.battleSprite[role, slot] = effect.BattleSprite;
                state.magicPower[role, slot] = effect.MagicPower ?? 0;
                state.fleeRate[role, slot] = effect.FleeRate ?? 0;
                state.poisonResistance[role, slot] = effect.PoisonResistance ?? 0;
                state.attackAll[role, slot] = effect.AttackAll;
                state.cooperativeMagic[role, slot] = effect.CooperativeMagic;
                // PAL_SetPlayerStatus good-status branch (global.c:2255): keep the longer value, never stack.
                for (int status = GoodStatusFirstIndex; status < StatusCount; status++)
                    if (effect.Statuses[status] > state.statuses[role, status])
                        state.statuses[role, status] = effect.Statuses[status];
            }
        return state;
    }

    /// <summary>Shared strict closure validation for the declared sections: shapes, WORD domains, unique object IDs,
    /// declared-object reference closure and party-role grid agreement. No sections declared is legal.</summary>
    internal static void ValidateEquipmentClosure(IReadOnlyList<IReadOnlyList<int>>? roleEquipment,
        IReadOnlyList<BattleEquipmentObject>? equipmentObjects, IEnumerable<BattleRoleSnapshot> roles)
    {
        var declared = new Dictionary<int, BattleEquipmentObject>();
        if (equipmentObjects is not null)
            foreach (BattleEquipmentObject? obj in equipmentObjects)
            {
                if (obj is null) throw Error("$.equipments", "equipment object is null");
                if (obj.ObjectId is < 1 or > 65535) throw Error("$.equipments", "equipment object ID must be 1..65535");
                if (obj.Effects is not { Count: RoleCount })
                    throw Error("$.equipments", $"equipment object {obj.ObjectId} requires exactly {RoleCount} role effect rows");
                foreach (BattleEquipmentEffect? effect in obj.Effects)
                {
                    if (effect is null) throw Error("$.equipments", $"equipment object {obj.ObjectId} has a null effect row");
                    if (!Word(effect.Attack) || !Word(effect.Defense) || !Word(effect.Dexterity) || !Word(effect.BattleSprite))
                        throw Error("$.equipments", $"equipment object {obj.ObjectId} effect words must be 0..65535");
                    if ((effect.MagicPower is < 0 or > 65535) || (effect.FleeRate is < 0 or > 65535) || (effect.PoisonResistance is < 0 or > 65535))
                        throw Error("$.equipments", $"equipment object {obj.ObjectId} optional effect words must be 0..65535");
                    if (effect.Statuses is not { Count: StatusCount })
                        throw Error("$.equipments", $"equipment object {obj.ObjectId} requires {StatusCount}-word status rows");
                    for (int status = 0; status < StatusCount; status++)
                    {
                        int value = effect.Statuses[status];
                        if (value == 0) continue;
                        if (status < GoodStatusFirstIndex)
                            throw Error("$.equipments", $"equipment object {obj.ObjectId} declares status slot {status}; only bravery, protect, haste and dualAttack are equipment statuses");
                        if (value is < PersistentStatusFloor or > 65535)
                            throw Error("$.equipments", $"equipment object {obj.ObjectId} status slot {status} must be a persistent word {PersistentStatusFloor}..65535");
                    }
                    if ((effect.AttackAll is < 0 or > 65535) || (effect.CooperativeMagic is < 0 or > 65535))
                        throw Error("$.equipments", $"equipment object {obj.ObjectId} optional effect words must be 0..65535");
                }
                if (!declared.TryAdd(obj.ObjectId, obj))
                    throw Error("$.equipments", $"duplicate equipment object ID {obj.ObjectId}");
            }
        if (roleEquipment is null || roleEquipment.Count == 0) return;
        if (roleEquipment.Count != RoleCount) throw Error("$.roleEquipment", $"expected exactly {RoleCount} rows");
        for (int role = 0; role < RoleCount; role++)
        {
            IReadOnlyList<int>? row = roleEquipment[role];
            if (row is null || row.Count != SlotCount) throw Error("$.roleEquipment", $"row {role} requires exactly {SlotCount} slots");
            for (int slot = 0; slot < SlotCount; slot++)
            {
                int objectId = row[slot];
                if (!Word(objectId)) throw Error($"$.roleEquipment[{role}][{slot}]", "expected integer in 0..65535");
                if (objectId != 0 && !declared.ContainsKey(objectId))
                    throw Error($"$.roleEquipment[{role}][{slot}]", $"equipment object {objectId} is not declared");
            }
        }
        foreach (BattleRoleSnapshot role in roles)
        {
            if (role is null) continue;
            if (!roleEquipment[role.RoleId].SequenceEqual(role.Equipment))
                throw Error($"$.roleEquipment[{role.RoleId}]", "declared slots must equal the role's equipment snapshot");
        }
    }

    public IReadOnlyList<int> Equipment(int roleId)
    {
        Role(roleId);
        return Array.AsReadOnly(Enumerable.Range(0, SlotCount).Select(slot => equipment[roleId, slot]).ToArray());
    }

    /// <summary>Counts inventory plus equipped copies on the explicit current party (PAL_CountItem,
    /// global.c:957). This is not the inventory-only shortage query and never consumes in-use stock.</summary>
    public int CountItem(int itemId, InventoryLiveState inventory, IReadOnlyList<int> partyRoleIds)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(partyRoleIds);
        if (!Word(itemId)) throw new ArgumentOutOfRangeException(nameof(itemId));
        // MAX_PLAYABLE_PLAYER_ROLES is the exploration-party limit, not combat capacity.
        if (partyRoleIds.Count > 5) throw new ArgumentException("Current party requires at most five roles.", nameof(partyRoleIds));
        var seen = new HashSet<int>();
        foreach (int roleId in partyRoleIds)
        {
            Role(roleId);
            if (!seen.Add(roleId)) throw new ArgumentException("Current party requires distinct role IDs.", nameof(partyRoleIds));
        }
        if (itemId == 0) return 0;
        int count = inventory.GetAmount(itemId);
        foreach (int roleId in partyRoleIds)
            for (int slot = 0; slot < SlotCount; slot++)
                if (equipment[roleId, slot] == itemId) count++;
        return count;
    }

    /// <summary>Count-gated stock removal and ordered current-party equipment fallback (script.c 0x0020).
    /// False selects the shortage branch without writes; true means the removal arm ran, even if
    /// allowShortage permitted partial consumption. The caller retains script control/success ownership.</summary>
    public bool TryRemoveItem(int itemId, int amount, bool allowShortage, InventoryLiveState inventory,
        RoleLiveState roleLiveState, PartyPoisonState partyPoisons)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(roleLiveState);
        ArgumentNullException.ThrowIfNull(partyPoisons);
        if (!Word(itemId)) throw new ArgumentOutOfRangeException(nameof(itemId));
        if (!Word(amount)) throw new ArgumentOutOfRangeException(nameof(amount));
        if (amount == 0) amount = 1;
        if (amount > CountItem(itemId, inventory, partyPoisons.PartyRoleIds) && !allowShortage) return false;

        // Resolve every row that fallback can touch before consuming even the stock prefix. These
        // synchronous owners cannot change during the operation. Do not require unrelated live rows.
        int remaining = Math.Max(0, amount - inventory.GetAmount(itemId));
        var fallback = new List<(int RoleId, int Slot)>();
        foreach (int roleId in partyPoisons.PartyRoleIds)
        {
            for (int slot = 0; slot < SlotCount && remaining > 0; slot++)
            {
                // Item0 deliberately matches EMPTY slots in the reference no-target removal arm.
                if (equipment[roleId, slot] != itemId) continue;
                ValidateRemovalRole(roleId, roleLiveState);
                fallback.Add((roleId, slot));
                remaining--;
            }
            if (remaining == 0) break;
        }

        int result = inventory.RemoveItem(itemId, amount);
        if (result > 0) return true;
        remaining = result < 0 ? -result : amount;
        foreach (var (roleId, slot) in fallback)
        {
            RemoveEquippedItem(roleId, slot, roleLiveState, partyPoisons);
            if (--remaining == 0) break;
        }
        return true;
    }

    /// <summary>Clears only the represented effect-register words (global.c PAL_RemoveEquipmentEffect's
    /// first loop). Does not remove gear, reset hand dualAttack, or clean wear poisons; callers must
    /// compose those operations on the same live state before exposing an equipment-removal command.</summary>
    public void ClearEffectRegister(int roleId, int registerIndex)
    {
        Role(roleId);
        if (registerIndex is < 0 or >= RegisterCount)
            throw new ArgumentOutOfRangeException(nameof(registerIndex), registerIndex, "Equipment register index must be 0..6.");
        attack[roleId, registerIndex] = 0;
        defense[roleId, registerIndex] = 0;
        dexterity[roleId, registerIndex] = 0;
        battleSprite[roleId, registerIndex] = 0;
        magicPower[roleId, registerIndex] = 0;
        fleeRate[roleId, registerIndex] = 0;
        poisonResistance[roleId, registerIndex] = 0;
        for (int elem = 0; elem < 5; elem++) elementalResistance[roleId, registerIndex, elem] = 0;
        attackAll[roleId, registerIndex] = 0;
        cooperativeMagic[roleId, registerIndex] = 0;
        foreach (var key in extraFieldRegisters.Keys.Where(k => k.RoleId == roleId && k.RegisterIndex == registerIndex).ToArray())
            extraFieldRegisters.Remove(key);
    }

    /// <summary>Clears all 6x7 equipment effect registers (global.c PAL_UpdateEquipments memset).</summary>
    public void ClearAllEffectRegisters()
    {
        for (int role = 0; role < RoleCount; role++)
            for (int reg = 0; reg < RegisterCount; reg++)
                ClearEffectRegister(role, reg);
    }

    /// <summary>Writes one PLAYERROLES field word into rgEquipmentEffect[registerIndex][field][roleId]
    /// (used by script.c 0x0017 setExtraAttr and 0x001A setPlayerStat when g_iCurEquipPart != -1).</summary>
    public void SetEffectRegisterField(int roleId, int registerIndex, int field, int value)
    {
        Role(roleId);
        if (registerIndex is < 0 or >= RegisterCount)
            throw new ArgumentOutOfRangeException(nameof(registerIndex), registerIndex, "Equipment register index must be 0..6.");
        int word = unchecked((ushort)value);
        switch (field)
        {
            case 1: battleSprite[roleId, registerIndex] = word; break;
            case 4: attackAll[roleId, registerIndex] = word; break;
            case 17: attack[roleId, registerIndex] = word; break;
            case 18: magicPower[roleId, registerIndex] = word; break;
            case 19: defense[roleId, registerIndex] = word; break;
            case 20: dexterity[roleId, registerIndex] = word; break;
            case 21: fleeRate[roleId, registerIndex] = word; break;
            case 22: poisonResistance[roleId, registerIndex] = word; break;
            case >= 23 and <= 27: elementalResistance[roleId, registerIndex, field - 23] = word; break;
            case 65: cooperativeMagic[roleId, registerIndex] = word; break;
            default: extraFieldRegisters[(roleId, registerIndex, field)] = word; break;
        }
    }

    /// <summary>Reads back one extra register word for a (roleId, registerIndex, field).</summary>
    public int GetEffectRegisterField(int roleId, int registerIndex, int field)
    {
        Role(roleId);
        if (registerIndex is < 0 or >= RegisterCount)
            throw new ArgumentOutOfRangeException(nameof(registerIndex), registerIndex, "Equipment register index must be 0..6.");
        return field switch
        {
            1 => battleSprite[roleId, registerIndex],
            4 => attackAll[roleId, registerIndex] ?? 0,
            17 => attack[roleId, registerIndex],
            18 => magicPower[roleId, registerIndex],
            19 => defense[roleId, registerIndex],
            20 => dexterity[roleId, registerIndex],
            21 => fleeRate[roleId, registerIndex],
            22 => poisonResistance[roleId, registerIndex],
            >= 23 and <= 27 => elementalResistance[roleId, registerIndex, field - 23],
            65 => cooperativeMagic[roleId, registerIndex] ?? 0,
            _ => extraFieldRegisters.TryGetValue((roleId, registerIndex, field), out int v) ? v : 0,
        };
    }

    /// <summary>Synchronizes the internal 6x6 equipped-item grid from the live role records.</summary>
    public void SyncFromRoles(RoleLiveState roleLiveState)
    {
        ArgumentNullException.ThrowIfNull(roleLiveState);
        foreach (var (roleId, role) in roleLiveState.Roles)
            for (int slot = 0; slot < Math.Min(SlotCount, role.Equipment.Count); slot++)
                equipment[roleId, slot] = role.Equipment[slot];
    }

    /// <summary>Applies PAL_RemoveEquipmentEffect (global.c:1372-1456): clears register (roleId, slotIndex),
    /// resets hand dualAttack status (slot 3), and prunes level>=99 wear poisons (slot 5) without
    /// clearing the equipped item word itself (used by 0x0018 and 0x0023).</summary>
    public void RemoveEquipmentEffectOnly(int roleId, int slotIndex, RoleLiveState? roleLiveState, PartyPoisonState? partyPoisons)
    {
        Role(roleId);
        if (slotIndex is < 0 or >= SlotCount)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "Equipment slot index must be 0..5.");
        ClearEffectRegister(roleId, slotIndex);
        if (slotIndex == 3)
        {
            statuses[roleId, 8] = 0;
            if (roleLiveState is not null && roleLiveState.Roles.TryGetValue(roleId, out var live) && live.Statuses.Count == StatusCount)
            {
                int[] nextStatuses = live.Statuses.ToArray();
                nextStatuses[8] = 0;
                roleLiveState.UpdateRole(roleId, r => r with { Statuses = Array.AsReadOnly(nextStatuses) });
            }
        }
        else if (slotIndex == 5 && partyPoisons is not null)
        {
            partyPoisons.RemoveEquipmentPoisons(roleId);
        }
    }

    internal void SetEquipmentSlotWord(int roleId, int slotIndex, int itemId)
    {
        Role(roleId);
        if (slotIndex is < 0 or >= SlotCount)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "Equipment slot index must be 0..5.");
        equipment[roleId, slotIndex] = unchecked((ushort)itemId);
    }

    internal void RecordPersistentStatusOverlay(int roleId, int statusIndex, int rounds)
    {
        Role(roleId);
        if (statusIndex is >= GoodStatusFirstIndex and < StatusCount && rounds >= PersistentStatusFloor && rounds > statuses[roleId, statusIndex])
            statuses[roleId, statusIndex] = rounds;
    }

    /// <summary>Removes one equipped slot on this instance and its live role record. Composes effect
    /// clearing, hand dualAttack reset and current-party wear poison cleanup without reinitializing.</summary>
    public void RemoveEquippedItem(int roleId, int slotIndex, RoleLiveState roleLiveState, PartyPoisonState partyPoisons)
    {
        ArgumentNullException.ThrowIfNull(roleLiveState);
        ArgumentNullException.ThrowIfNull(partyPoisons);
        Role(roleId);
        if (slotIndex is < 0 or >= SlotCount)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "Equipment slot index must be 0..5.");
        var live = ValidateRemovalRole(roleId, roleLiveState);
        int[] gear = live.Equipment.ToArray();
        int[] liveStatuses = live.Statuses.ToArray();
        gear[slotIndex] = 0;
        if (slotIndex == 3) liveStatuses[8] = 0; // kBodyPartHand / kStatusDualAttack, even temporary status.
        // Prepare/freeze the record before mutating registers. These synchronous owners have no
        // callbacks; after validation the remaining operations cannot fail for missing content.
        roleLiveState.MergeSettledRoles([live with { Equipment = gear, Statuses = liveStatuses }]);
        ClearEffectRegister(roleId, slotIndex);
        if (slotIndex == 3) statuses[roleId, 8] = 0; // Do not resurrect it via the initialization overlay.
        else if (slotIndex == 5) partyPoisons.RemoveEquipmentPoisons(roleId); // kBodyPartWear.
        equipment[roleId, slotIndex] = 0;
    }

    /// <summary>One equip-script execution for a (role, part, object): script.c 0x0018 runs
    /// PAL_RemoveEquipmentEffect unconditionally (registers, hand dual attack and wear poisons
    /// reset even when the part re-equips its current object), then installs the authored effect
    /// row — the equip script's following 0x0017/0x001A/0x002D words — and moves stock per the
    /// reference arms: a single incoming copy whose displaced item is absent exchanges in place,
    /// otherwise one incoming copy is removed and one displaced copy is returned. Returns the
    /// wLastUnequippedItem WORD: the displaced object (0 when the part was empty) or the object
    /// itself on a same-object rewrite, which never stacks because registers are rewritten, not
    /// added. Role eligibility is the caller's menu gate (uigame.c kItemFlagEquipableByPlayerRole
    /// bits), not this operation's.</summary>
    public int EquipItem(int roleId, int partIndex, int objectId,
        IReadOnlyDictionary<int, BattleEquipmentObject> equipmentObjects,
        InventoryLiveState inventory, RoleLiveState roleLiveState, PartyPoisonState partyPoisons)
    {
        ArgumentNullException.ThrowIfNull(equipmentObjects);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(roleLiveState);
        ArgumentNullException.ThrowIfNull(partyPoisons);
        Role(roleId);
        if (partIndex is < 0 or >= SlotCount)
            throw new ArgumentOutOfRangeException(nameof(partIndex), partIndex, "Equipment part index must be 0..5.");
        if (objectId is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(objectId), objectId, "Equipment object ID must be 1..65535.");
        if (!equipmentObjects.TryGetValue(objectId, out BattleEquipmentObject? obj))
            throw new InvalidDataException($"Equipment object {objectId} is not declared.");
        int previous = equipment[roleId, partIndex];
        // 0x0018's PAL_RemoveEquipmentEffect call precedes its same-object guard: the live
        // record's gear word clears and hand/wear side effects run for every equip, not only swaps.
        RemoveEquippedItem(roleId, partIndex, roleLiveState, partyPoisons);
        // The equip script's following words install the authored effect row for this (role, part).
        BattleEquipmentEffect effect = obj.Effects[roleId];
        equipment[roleId, partIndex] = objectId;
        attack[roleId, partIndex] = effect.Attack;
        defense[roleId, partIndex] = effect.Defense;
        dexterity[roleId, partIndex] = effect.Dexterity;
        battleSprite[roleId, partIndex] = effect.BattleSprite;
        magicPower[roleId, partIndex] = effect.MagicPower ?? 0;
        fleeRate[roleId, partIndex] = effect.FleeRate ?? 0;
        poisonResistance[roleId, partIndex] = effect.PoisonResistance ?? 0;
        attackAll[roleId, partIndex] = effect.AttackAll;
        cooperativeMagic[roleId, partIndex] = effect.CooperativeMagic;
        // PAL_SetPlayerStatus good-status branch (global.c:2255): the longer word wins, never stacks.
        for (int status = GoodStatusFirstIndex; status < StatusCount; status++)
            if (effect.Statuses[status] > statuses[roleId, status]) statuses[roleId, status] = effect.Statuses[status];
        var live = roleLiveState.Roles[roleId];
        int[] gear = live.Equipment.ToArray();
        int[] liveStatuses = live.Statuses.ToArray();
        gear[partIndex] = objectId;
        for (int status = GoodStatusFirstIndex; status < StatusCount; status++)
            if (effect.Statuses[status] > liveStatuses[status]) liveStatuses[status] = effect.Statuses[status];
        roleLiveState.MergeSettledRoles([live with { Equipment = gear, Statuses = liveStatuses }]);
        if (previous == objectId) return objectId; // 0x0018's guard: no gear or stock change.
        if (!inventory.TryExchangeSingle(objectId, previous))
        {
            inventory.RemoveItem(objectId, 1);
            if (previous != 0) inventory.AddItem(previous, 1);
        }
        return previous;
    }

    private BattleRoleSnapshot ValidateRemovalRole(int roleId, RoleLiveState roleLiveState)
    {
        if (!roleLiveState.Roles.TryGetValue(roleId, out var live)
            || live.Equipment.Count != SlotCount || live.Equipment.Any(value => !Word(value))
            || !live.Equipment.SequenceEqual(Equipment(roleId))
            || live.Statuses.Count != StatusCount || live.Statuses.Any(value => !Word(value)))
            throw new InvalidDataException("Equipment removal requires a live role with six agreeing gear WORDs and nine status WORDs.");
        return live;
    }

    /// <summary>Retained field 4 WORD for one equipment register; null means no write. Any non-zero
    /// value is the reference all-target attack capability (PAL_PlayerCanAttackAll).</summary>
    public int? AttackAllWord(int roleId, int registerIndex)
    {
        Role(roleId);
        if (registerIndex is < 0 or >= RegisterCount)
            throw new ArgumentOutOfRangeException(nameof(registerIndex), registerIndex, "Equipment register index must be 0..6.");
        return attackAll[roleId, registerIndex];
    }

    /// <summary>Retained field 65 WORD for one equipment register; not a known magic or combat ability.</summary>
    public int? CooperativeMagicWord(int roleId, int registerIndex)
    {
        Role(roleId);
        if (registerIndex is < 0 or >= RegisterCount)
            throw new ArgumentOutOfRangeException(nameof(registerIndex), registerIndex, "Equipment register index must be 0..6.");
        return cooperativeMagic[roleId, registerIndex];
    }

    /// <summary>WORD sum over the equipment effect registers (global.c:1760/1825/1861); the extra register stays zero in this slice.</summary>
    public int AttackBonus(int roleId) => Bonus(attack, roleId);
    public int DefenseBonus(int roleId) => Bonus(defense, roleId);
    public int DexterityBonus(int roleId) => Bonus(dexterity, roleId);

    public int EffectiveAttack(int roleId, int baseAttack) => unchecked((ushort)(baseAttack + AttackBonus(roleId)));
    public int EffectiveDefense(int roleId, int baseDefense) => unchecked((ushort)(baseDefense + DefenseBonus(roleId)));
    public int EffectiveDexterity(int roleId, int baseDexterity) => unchecked((ushort)(baseDexterity + DexterityBonus(roleId)));
    /// <summary>Same register-sum rule for the optional stat-18/21/22 writes
    /// (PAL_GetPlayerMagicStrength/FleeRate/PoisonResistance, global.c:1768/1868/1900).</summary>
    public int MagicPowerBonus(int roleId) => Bonus(magicPower, roleId);
    public int FleeRateBonus(int roleId) => Bonus(fleeRate, roleId);
    public int PoisonResistanceBonus(int roleId) => Bonus(poisonResistance, roleId);
    public int EffectiveMagicPower(int roleId, int baseMagicPower) => unchecked((ushort)(baseMagicPower + MagicPowerBonus(roleId)));
    public int EffectiveFleeRate(int roleId, int baseFleeRate) => unchecked((ushort)(baseFleeRate + FleeRateBonus(roleId)));
    // PAL_GetPlayer*Resistance sums in a WORD before imposing the 100 cap.
    public int EffectivePoisonResistance(int roleId, int basePoisonResistance) =>
        Math.Min(100, (int)unchecked((ushort)(basePoisonResistance + PoisonResistanceBonus(roleId))));
    public int ElementalResistanceBonus(int roleId, int elementIndex)
    {
        Role(roleId);
        if (elementIndex is < 0 or >= 5) throw new ArgumentOutOfRangeException(nameof(elementIndex));
        int total = 0;
        for (int slot = 0; slot < RegisterCount; slot++) total += elementalResistance[roleId, slot, elementIndex];
        return unchecked((ushort)total);
    }
    public int EffectiveElementalResistance(int roleId, int elementIndex, int baseResistance) =>
        Math.Min(100, (int)unchecked((ushort)(baseResistance + ElementalResistanceBonus(roleId, elementIndex))));

    /// <summary>Base panel plus equipment contribution, projected as the battle-consumable player record.</summary>
    public ClassicBattlePlayer EffectivePlayer(ClassicBattlePlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var elem = new int[5];
        for (int i = 0; i < 5; i++)
        {
            int baseElem = i < player.ElementalResistance.Count ? player.ElementalResistance[i] : 0;
            elem[i] = EffectiveElementalResistance(player.RoleId, i, baseElem);
        }
        return player with
        {
            Attack = EffectiveAttack(player.RoleId, player.Attack),
            MagicPower = EffectiveMagicPower(player.RoleId, player.MagicPower),
            FleeRate = EffectiveFleeRate(player.RoleId, player.FleeRate),
            Defense = EffectiveDefense(player.RoleId, player.Defense),
            Dexterity = EffectiveDexterity(player.RoleId, player.Dexterity),
            PoisonResistance = EffectivePoisonResistance(player.RoleId, player.PoisonResistance),
            ElementalResistance = Array.AsReadOnly(elem)
        };
    }

    /// <summary>The last non-zero equipment battle-sprite register wins (global.c:1998-2008).</summary>
    public int BattleSprite(int roleId, int baseBattleSprite)
    {
        Role(roleId);
        int sprite = baseBattleSprite;
        for (int slot = 0; slot < RegisterCount; slot++)
            if (battleSprite[roleId, slot] != 0) sprite = battleSprite[roleId, slot];
        return sprite;
    }

    /// <summary>True when any equipment battle-sprite register replaces the base sprite; combat
    /// requires the presentation host to bind the final effective replacement before side effects.</summary>
    public bool OverridesBattleSprite(int roleId)
    {
        Role(roleId);
        for (int slot = 0; slot < RegisterCount; slot++)
            if (battleSprite[roleId, slot] != 0) return true;
        return false;
    }

    /// <summary>Persistent equipment status words (>999) produced by the equip scripts for one role.</summary>
    public IReadOnlyList<int> StatusOverlay(int roleId)
    {
        Role(roleId);
        return Array.AsReadOnly(Enumerable.Range(0, StatusCount).Select(status => statuses[roleId, status]).ToArray());
    }

    /// <summary>Applies the persistent overlay onto nine snapshot words; good statuses only rise, never stack (global.c:2255).</summary>
    public IReadOnlyList<int> ApplyStatuses(int roleId, IReadOnlyList<int> playerStatuses)
    {
        Role(roleId);
        ArgumentNullException.ThrowIfNull(playerStatuses);
        if (playerStatuses.Count != StatusCount) throw Error("$.statuses", $"expected exactly {StatusCount} words");
        int[] result = playerStatuses.ToArray();
        for (int status = GoodStatusFirstIndex; status < StatusCount; status++)
            if (statuses[roleId, status] > result[status]) result[status] = statuses[roleId, status];
        return Array.AsReadOnly(result);
    }

    private int Bonus(int[,] register, int roleId)
    {
        Role(roleId);
        int total = 0;
        for (int slot = 0; slot < RegisterCount; slot++) total += register[roleId, slot];
        return unchecked((ushort)total);
    }

    private static void Role(int roleId)
    {
        if (roleId is < 0 or >= RoleCount) throw new ArgumentOutOfRangeException(nameof(roleId), roleId, "Role ID must be 0..5.");
    }

    private static bool Word(int value) => value is >= 0 and <= 65535;
    private static InvalidDataException Error(string path, string message) => new($"{path}: {message}.");
}
