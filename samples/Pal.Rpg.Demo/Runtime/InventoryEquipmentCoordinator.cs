using System.Collections.ObjectModel;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>Immutable result of a Layer 2 bag-coordinated equip, swap, or unequip operation.</summary>
public sealed record BagEquipOperationResult(
    bool IsSuccess,
    EquipmentFailureReason EquipmentFailureReason,
    InventoryFailureReason InventoryFailureReason,
    string? FailureDetail,
    string? SlotId,
    int? BagSlotIndex,
    IInventoryItem? EquippedItem,
    IInventoryItem? UnequippedItem,
    bool WasSwap,
    IReadOnlyList<string> AppliedEffectIds,
    IReadOnlyList<string> GrantedAbilityIds,
    string? ConflictingSlotId = null,
    int? RequiredLevel = null,
    IReadOnlyList<string>? AllowedCharacterIds = null)
{
    public bool IsFailure => !IsSuccess;

    public static BagEquipOperationResult Success(
        string slotId,
        int? bagSlotIndex,
        IInventoryItem? equippedItem,
        IInventoryItem? unequippedItem,
        bool wasSwap,
        IReadOnlyList<string>? appliedEffectIds = null,
        IReadOnlyList<string>? grantedAbilityIds = null) =>
        new(
            IsSuccess: true,
            EquipmentFailureReason: EquipmentFailureReason.None,
            InventoryFailureReason: InventoryFailureReason.None,
            FailureDetail: null,
            SlotId: slotId,
            BagSlotIndex: bagSlotIndex,
            EquippedItem: equippedItem,
            UnequippedItem: unequippedItem,
            WasSwap: wasSwap,
            AppliedEffectIds: appliedEffectIds ?? ReadOnlyCollection<string>.Empty,
            GrantedAbilityIds: grantedAbilityIds ?? ReadOnlyCollection<string>.Empty);

    public static BagEquipOperationResult EquipmentFailure(
        EquipmentFailureReason reason,
        string? slotId,
        int? bagSlotIndex,
        string? detail = null,
        IInventoryItem? candidateItem = null,
        string? conflictingSlotId = null,
        int? requiredLevel = null,
        IReadOnlyList<string>? allowedCharacterIds = null) =>
        new(
            IsSuccess: false,
            EquipmentFailureReason: reason,
            InventoryFailureReason: InventoryFailureReason.None,
            FailureDetail: detail,
            SlotId: slotId,
            BagSlotIndex: bagSlotIndex,
            EquippedItem: candidateItem,
            UnequippedItem: null,
            WasSwap: false,
            AppliedEffectIds: ReadOnlyCollection<string>.Empty,
            GrantedAbilityIds: ReadOnlyCollection<string>.Empty,
            ConflictingSlotId: conflictingSlotId,
            RequiredLevel: requiredLevel,
            AllowedCharacterIds: allowedCharacterIds);

    public static BagEquipOperationResult InventoryFailure(
        InventoryFailureReason reason,
        string? slotId,
        int? bagSlotIndex,
        string? detail = null,
        IInventoryItem? involvedEquippedItem = null,
        bool wasSwap = false) =>
        new(
            IsSuccess: false,
            EquipmentFailureReason: EquipmentFailureReason.None,
            InventoryFailureReason: reason,
            FailureDetail: detail,
            SlotId: slotId,
            BagSlotIndex: bagSlotIndex,
            EquippedItem: null,
            UnequippedItem: involvedEquippedItem,
            WasSwap: wasSwap,
            AppliedEffectIds: ReadOnlyCollection<string>.Empty,
            GrantedAbilityIds: ReadOnlyCollection<string>.Empty);
}

/// <summary>
/// Layer 2 pure C# bag-to-equipment atomic swap coordinator.
/// Composes Layer 1 <see cref="EquipmentLoadout"/> with a finite-capacity <see cref="ItemContainer"/>
/// while guaranteeing full pre-validation before any container or GAS mutation, atomic
/// <see cref="ItemContainer.TryExchange"/> for full-bag in-place swaps and stackable split-1 swaps,
/// and zero item loss or GAS pollution on any failure.
/// </summary>
public sealed class InventoryEquipmentCoordinator
{
    public InventoryEquipmentCoordinator(EquipmentLoadout loadout, ItemContainer bag)
    {
        Loadout = loadout ?? throw new ArgumentNullException(nameof(loadout));
        Bag = bag ?? throw new ArgumentNullException(nameof(bag));
    }

    public EquipmentLoadout Loadout { get; }

    public ItemContainer Bag { get; }

    /// <summary>
    /// Resolves the first matching slot in <see cref="EquipmentLoadout.Layout"/> for the item at
    /// <paramref name="bagSlotIndex"/> and equips or swaps it atomically.
    /// </summary>
    public BagEquipOperationResult EquipFromBagAutoSlot(
        int bagSlotIndex,
        string characterId,
        int level)
    {
        if (!TryReadBagSlot(bagSlotIndex, out InventoryItemStack stack, out BagEquipOperationResult? slotFailure))
        {
            return slotFailure!;
        }

        IInventoryItem candidateItem = stack.Item;
        if (!Loadout.CatalogBridge.Catalog.TryGetEntry(candidateItem.ItemId, out ItemCatalogEntry? catalogEntry))
        {
            return BagEquipOperationResult.EquipmentFailure(
                EquipmentFailureReason.UnknownCatalogItem,
                slotId: null,
                bagSlotIndex: bagSlotIndex,
                detail: candidateItem.ItemId.ToString(),
                candidateItem: candidateItem);
        }

        if (!Loadout.CatalogBridge.TryGetEquipmentSpec(candidateItem.ItemId, out EquipmentSpec? equipSpec))
        {
            string itemLabel = Loadout.CatalogBridge.TryGetTableItemId(candidateItem.ItemId, out string? tableId)
                ? tableId
                : candidateItem.ItemId.ToString();
            return BagEquipOperationResult.EquipmentFailure(
                EquipmentFailureReason.NotEquipmentItem,
                slotId: null,
                bagSlotIndex: bagSlotIndex,
                detail: itemLabel,
                candidateItem: candidateItem);
        }

        var expectedCategory = new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(equipSpec.EquipSlot));
        if (!Loadout.Layout.TryFindFirstMatchingSlot([expectedCategory], out EquipmentSlotDefinition? targetSlot) &&
            !Loadout.Layout.TryFindFirstMatchingSlot(catalogEntry.Categories, out targetSlot))
        {
            return BagEquipOperationResult.EquipmentFailure(
                EquipmentFailureReason.SlotCategoryMismatch,
                slotId: null,
                bagSlotIndex: bagSlotIndex,
                detail: equipSpec.ItemId,
                candidateItem: candidateItem);
        }

        return EquipFromBag(bagSlotIndex, targetSlot!.SlotId, characterId, level);
    }

    /// <summary>
    /// Atomically equips or swaps the item at <paramref name="bagSlotIndex"/> into <paramref name="targetSlotId"/>.
    /// Runs Layer 1 full pre-validation BEFORE mutating <see cref="Bag"/>; uses <see cref="ItemContainer.TryRemove"/>
    /// for empty target slots and <see cref="ItemContainer.TryExchange"/> for occupied target slots.
    /// </summary>
    public BagEquipOperationResult EquipFromBag(
        int bagSlotIndex,
        string targetSlotId,
        string characterId,
        int level)
    {
        if (!TryReadBagSlot(bagSlotIndex, out InventoryItemStack stack, out BagEquipOperationResult? slotFailure))
        {
            return slotFailure!;
        }

        IInventoryItem bagItem = stack.Item;

        // 1. Full Layer 1 pre-validation MUST run prior to any container mutation.
        EquipmentValidationResult validation = Loadout.TryValidateEligibility(
            targetSlotId,
            bagItem,
            characterId,
            level);
        if (validation.IsFailure)
        {
            return BagEquipOperationResult.EquipmentFailure(
                validation.FailureReason,
                targetSlotId,
                bagSlotIndex,
                validation.FailureDetail,
                candidateItem: bagItem,
                conflictingSlotId: validation.ConflictingSlotId,
                requiredLevel: validation.RequiredLevel,
                allowedCharacterIds: validation.AllowedCharacterIds);
        }

        // Preserve exact object reference for non-stackable items; allocate a stack-compatible
        // instance when splitting 1 from a stackable item so same-item 1-to-1 exchange never hits NoChange.
        IInventoryItem itemToEquip = bagItem.MaxStack > 1
            ? Loadout.CatalogBridge.CreateItemInstance(bagItem.ItemId)
            : bagItem;

        bool isSwap = Loadout.TryGetEquipped(targetSlotId, out IInventoryItem? oldEquipped) && oldEquipped is not null;
        bool isSameStackableItemSwap = isSwap
            && bagItem.MaxStack > 1
            && oldEquipped!.MaxStack > 1
            && oldEquipped.ItemId == bagItem.ItemId;

        InventoryContainerSnapshot? bagBackup = isSameStackableItemSwap ? null : Bag.ExportState();

        if (!isSwap)
        {
            if (!Bag.TryRemove(bagSlotIndex, 1, out InventoryQuantityResult removeResult))
            {
                return BagEquipOperationResult.InventoryFailure(
                    removeResult.FailureReason,
                    targetSlotId,
                    bagSlotIndex,
                    removeResult.Message,
                    wasSwap: false);
            }
        }
        else if (!isSameStackableItemSwap)
        {
            if (!Bag.TryExchange(
                    sourceSlotIndex: bagSlotIndex,
                    removeCount: 1,
                    incomingItem: oldEquipped!,
                    incomingCount: 1,
                    out InventoryOperationResult exchangeResult))
            {
                return BagEquipOperationResult.InventoryFailure(
                    exchangeResult.FailureReason,
                    targetSlotId,
                    bagSlotIndex,
                    exchangeResult.Message,
                    involvedEquippedItem: oldEquipped,
                    wasSwap: true);
            }
        }

        EquipmentOperationResult equipResult = Loadout.Equip(targetSlotId, itemToEquip, characterId, level);
        if (equipResult.IsFailure)
        {
            // Defensive atomic rollback of bag state if GAS sync unexpectedly fails.
            if (bagBackup is not null)
            {
                _ = Bag.TryRestoreState(bagBackup, out _);
            }

            return BagEquipOperationResult.EquipmentFailure(
                equipResult.FailureReason,
                targetSlotId,
                bagSlotIndex,
                equipResult.FailureDetail,
                candidateItem: bagItem,
                conflictingSlotId: equipResult.ConflictingSlotId,
                requiredLevel: equipResult.RequiredLevel,
                allowedCharacterIds: equipResult.AllowedCharacterIds);
        }

        return BagEquipOperationResult.Success(
            slotId: targetSlotId,
            bagSlotIndex: bagSlotIndex,
            equippedItem: equipResult.EquippedItem,
            unequippedItem: equipResult.UnequippedItem,
            wasSwap: isSwap,
            appliedEffectIds: equipResult.AppliedEffectIds,
            grantedAbilityIds: equipResult.GrantedAbilityIds);
    }

    /// <summary>
    /// Atomically unequips the item in <paramref name="slotId"/> back into <see cref="Bag"/>.
    /// Attempts <see cref="ItemContainer.TryAdd"/> FIRST; only clears the equipment slot and revokes
    /// GAS grants when the bag accepts the item (full-bag unequip fails closed with zero item/stat loss).
    /// </summary>
    public BagEquipOperationResult UnequipToBag(string slotId)
    {
        if (!Loadout.Layout.ContainsSlot(slotId))
        {
            return BagEquipOperationResult.EquipmentFailure(
                EquipmentFailureReason.UnknownSlot,
                slotId,
                bagSlotIndex: null,
                detail: slotId);
        }

        if (!Loadout.TryGetEquipped(slotId, out IInventoryItem? oldEquipped))
        {
            return BagEquipOperationResult.EquipmentFailure(
                EquipmentFailureReason.SlotEmpty,
                slotId,
                bagSlotIndex: null,
                detail: slotId);
        }

        InventoryContainerSnapshot bagBackup = Bag.ExportState();
        if (!Bag.TryAdd(oldEquipped, 1, out InventoryQuantityResult addResult))
        {
            return BagEquipOperationResult.InventoryFailure(
                addResult.FailureReason,
                slotId,
                bagSlotIndex: null,
                detail: addResult.Message,
                involvedEquippedItem: oldEquipped,
                wasSwap: false);
        }

        EquipmentOperationResult unequipResult = Loadout.Unequip(slotId);
        if (unequipResult.IsFailure)
        {
            _ = Bag.TryRestoreState(bagBackup, out _);
            return BagEquipOperationResult.EquipmentFailure(
                unequipResult.FailureReason,
                slotId,
                bagSlotIndex: null,
                detail: unequipResult.FailureDetail);
        }

        return BagEquipOperationResult.Success(
            slotId: slotId,
            bagSlotIndex: null,
            equippedItem: null,
            unequippedItem: oldEquipped,
            wasSwap: false);
    }

    private bool TryReadBagSlot(
        int bagSlotIndex,
        out InventoryItemStack stack,
        out BagEquipOperationResult? failure)
    {
        if (bagSlotIndex < 0 || bagSlotIndex >= Bag.SlotCount)
        {
            stack = default;
            failure = BagEquipOperationResult.InventoryFailure(
                InventoryFailureReason.SlotOutOfRange,
                slotId: null,
                bagSlotIndex: bagSlotIndex,
                detail: bagSlotIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return false;
        }

        InventoryItemStack? existing = Bag.GetSlot(bagSlotIndex);
        if (!existing.HasValue || !existing.Value.IsValid)
        {
            stack = default;
            failure = BagEquipOperationResult.InventoryFailure(
                InventoryFailureReason.SlotEmpty,
                slotId: null,
                bagSlotIndex: bagSlotIndex,
                detail: bagSlotIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return false;
        }

        stack = existing.Value;
        failure = null;
        return true;
    }
}
