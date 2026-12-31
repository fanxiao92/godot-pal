using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>Structured fail-closed failure codes for atomic character state snapshot restoration (#870).</summary>
public enum SnapshotRestoreFailureReason
{
    None = 0,
    NullSnapshot = 1,
    NullGasSnapshot = 2,
    DerivedGasGrantsPresent = 3,
    ProgressionInvalid = 4,
    EquipmentInvalid = 5,
    DuplicateNonStackableAcrossEquipmentAndBag = 6,
    BagSnapshotMismatch = 7,
    BagRestoreFailed = 8,
    GasRestoreFailed = 9,
    RebuildCallbackFailed = 10,
}

/// <summary>Immutable equipped slot binding captured inside <see cref="CharacterStateSnapshot"/>.</summary>
public readonly record struct EquippedSlotSnapshotBinding(
    string SlotId,
    IInventoryItem Item);

/// <summary>
/// Immutable pure-memory runtime state snapshot covering character progression, equipped slot bindings,
/// optional inventory bag container state, and non-derived GAS runtime state (persisted <c>HP</c>/<c>MP</c>
/// plus external modifiers/tags/effects/abilities, excluding derived <c>Equipment</c> and <c>Progression</c> grants).
/// </summary>
public sealed class CharacterStateSnapshot
{
    public CharacterStateSnapshot(
        string characterId,
        int level,
        int currentExp,
        IEnumerable<EquippedSlotSnapshotBinding>? equippedSlots,
        InventoryContainerSnapshot? bagSnapshot,
        GasRuntimeStateSnapshot? gasSnapshot)
    {
        CharacterId = characterId ?? string.Empty;
        Level = level;
        CurrentExp = currentExp;

        if (equippedSlots is null)
        {
            EquippedSlots = ReadOnlyCollection<EquippedSlotSnapshotBinding>.Empty;
        }
        else
        {
            EquippedSlotSnapshotBinding[] copy = equippedSlots.ToArray();
            EquippedSlots = copy.Length == 0
                ? ReadOnlyCollection<EquippedSlotSnapshotBinding>.Empty
                : Array.AsReadOnly(copy);
        }

        BagSnapshot = bagSnapshot;
        GasSnapshot = gasSnapshot;
    }

    public string CharacterId { get; }

    public int Level { get; }

    public int CurrentExp { get; }

    public IReadOnlyList<EquippedSlotSnapshotBinding> EquippedSlots { get; }

    public InventoryContainerSnapshot? BagSnapshot { get; }

    public GasRuntimeStateSnapshot? GasSnapshot { get; }

    public int TotalGasGrants => GasSnapshot is null
        ? 0
        : GasSnapshot.DirectTagGrants.Count
            + GasSnapshot.DirectAttributeModifiers.Count
            + GasSnapshot.ActiveEffects.Count
            + GasSnapshot.AbilityGrants.Count;

    public bool TryGetPersistedBaseValue(string attributeId, out double baseValue)
    {
        if (GasSnapshot is null || string.IsNullOrWhiteSpace(attributeId))
        {
            baseValue = 0.0;
            return false;
        }

        IReadOnlyList<AttributeBaseValueSnapshot> values = GasSnapshot.AttributeBaseValues;
        for (int i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i].AttributeId, attributeId, StringComparison.Ordinal))
            {
                baseValue = values[i].BaseValue;
                return true;
            }
        }

        baseValue = 0.0;
        return false;
    }

    public int CountGasGrantsInCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return 0;
        }

        string normalized = category.Trim();
        return CountGasGrants(actual => MatchesCategory(actual, normalized));
    }

    public int CountExcludedDerivedGasGrants() =>
        CountGasGrants(CharacterStateSnapshotOrchestrator.DefaultGasExportOptions.IsCategoryExcluded);

    private int CountGasGrants(Func<string?, bool> categoryPredicate)
    {
        if (GasSnapshot is null)
        {
            return 0;
        }

        int count = 0;

        for (int i = 0; i < GasSnapshot.DirectTagGrants.Count; i++)
        {
            if (categoryPredicate(GasSnapshot.DirectTagGrants[i].Source.Category))
            {
                count++;
            }
        }

        for (int i = 0; i < GasSnapshot.DirectAttributeModifiers.Count; i++)
        {
            if (categoryPredicate(GasSnapshot.DirectAttributeModifiers[i].Source.Category))
            {
                count++;
            }
        }

        for (int i = 0; i < GasSnapshot.ActiveEffects.Count; i++)
        {
            ActiveEffectInstanceSnapshot? effect = GasSnapshot.ActiveEffects[i];
            if (effect is not null && categoryPredicate(effect.Source.Category))
            {
                count++;
            }
        }

        for (int i = 0; i < GasSnapshot.AbilityGrants.Count; i++)
        {
            if (categoryPredicate(GasSnapshot.AbilityGrants[i].Source.Category))
            {
                count++;
            }
        }

        return count;
    }

    private static bool MatchesCategory(string? actualCategory, string expectedTrimmed) =>
        !string.IsNullOrWhiteSpace(actualCategory) &&
        string.Equals(actualCategory.Trim(), expectedTrimmed, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Immutable result of a two-phase atomic snapshot restore operation.</summary>
public sealed record SnapshotRestoreResult(
    bool IsSuccess,
    SnapshotRestoreFailureReason FailureReason,
    string? FailureDetail,
    ProgressionFailureReason ProgressionFailureReason = ProgressionFailureReason.None,
    EquipmentFailureReason EquipmentFailureReason = EquipmentFailureReason.None,
    InventoryFailureReason InventoryFailureReason = InventoryFailureReason.None,
    GasFailureReason GasFailureReason = GasFailureReason.None,
    string? RestoredCharacterId = null,
    int RestoredLevel = 0,
    int RestoredCurrentExp = 0,
    int RestoredEquippedCount = 0,
    bool RestoredBag = false)
{
    public bool IsFailure => !IsSuccess;

    public static SnapshotRestoreResult Success(
        string characterId,
        int level,
        int currentExp,
        int equippedCount,
        bool restoredBag) =>
        new(
            IsSuccess: true,
            FailureReason: SnapshotRestoreFailureReason.None,
            FailureDetail: null,
            RestoredCharacterId: characterId,
            RestoredLevel: level,
            RestoredCurrentExp: currentExp,
            RestoredEquippedCount: equippedCount,
            RestoredBag: restoredBag);

    public static SnapshotRestoreResult Failure(
        SnapshotRestoreFailureReason reason,
        string? detail = null,
        ProgressionFailureReason progressionFailureReason = ProgressionFailureReason.None,
        EquipmentFailureReason equipmentFailureReason = EquipmentFailureReason.None,
        InventoryFailureReason inventoryFailureReason = InventoryFailureReason.None,
        GasFailureReason gasFailureReason = GasFailureReason.None) =>
        new(
            IsSuccess: false,
            FailureReason: reason,
            FailureDetail: detail,
            ProgressionFailureReason: progressionFailureReason,
            EquipmentFailureReason: equipmentFailureReason,
            InventoryFailureReason: inventoryFailureReason,
            GasFailureReason: gasFailureReason);
}

/// <summary>
/// Pure C# non-Node two-phase atomic save/restore orchestrator (#870).
/// Exports non-derived runtime state (excluding <c>Equipment</c> and <c>Progression</c> GAS grants)
/// and restores all four subsystems (Progression, EquipmentLoadout, Bag ItemContainer, GAS AbilitySystem)
/// via full zero-side-effect preflight validation followed by a deferred-recalculation rebuild window
/// with full rollback on any failure.
/// </summary>
public static class CharacterStateSnapshotOrchestrator
{
    public static readonly IReadOnlyList<string> ExcludedGasSourceCategories = Array.AsReadOnly(
    [
        EquipmentLoadout.EquipmentGrantCategory,
        CharacterProgressionController.ProgressionGrantCategory,
    ]);

    public static readonly GasStateExportOptions DefaultGasExportOptions =
        new(ExcludedGasSourceCategories);

    /// <summary>
    /// Exports an immutable pure-memory snapshot of progression, equipped slots, optional bag container,
    /// and non-derived GAS runtime state (excluding <c>Equipment</c> and <c>Progression</c> grants while
    /// preserving current <c>HP</c>/<c>MP</c> and external non-derived state such as <c>ExternalBuff</c>).
    /// </summary>
    public static CharacterStateSnapshot Export(
        CharacterProgressionController progression,
        EquipmentLoadout loadout,
        AbilitySystem abilitySystem,
        ItemContainer? bag = null)
    {
        ArgumentNullException.ThrowIfNull(progression);
        ArgumentNullException.ThrowIfNull(loadout);
        ArgumentNullException.ThrowIfNull(abilitySystem);

        ProgressionStateSnapshot prog = progression.CaptureState();
        IReadOnlyList<KeyValuePair<string, IInventoryItem>> orderedSlots = loadout.GetOrderedEquippedSlots();
        var bindings = new List<EquippedSlotSnapshotBinding>(orderedSlots.Count);
        for (int i = 0; i < orderedSlots.Count; i++)
        {
            bindings.Add(new EquippedSlotSnapshotBinding(orderedSlots[i].Key, orderedSlots[i].Value));
        }

        InventoryContainerSnapshot? bagSnapshot = bag?.ExportState();
        GasRuntimeStateSnapshot gasSnapshot = abilitySystem.ExportState(DefaultGasExportOptions);

        return new CharacterStateSnapshot(
            prog.CharacterId,
            prog.Level,
            prog.CurrentExp,
            bindings,
            bagSnapshot,
            gasSnapshot);
    }

    /// <summary>
    /// Executes two-phase atomic restoration from <paramref name="snapshot"/> onto live runtime controllers:
    /// <list type="number">
    ///   <item>Phase 1 (zero side effects): validates snapshot integrity, progression against current <c>TbCharacterGrowth</c>,
    ///   equipment slots/catalog/GAS registry definitions, non-stackable uniqueness across equipment and bag,
    ///   and optional bag snapshot compatibility.</item>
    ///   <item>Phase 2 (deferred recalculation + full rollback): silently restores bag, invokes
    ///   <see cref="AbilitySystem.RestoreState"/> rebuilding growth base attributes (never touching <c>HP</c>/<c>MP</c>),
    ///   <c>1..Level</c> <c>Progression</c> abilities, and deterministic slot-order <c>Equipment</c> effects/abilities
    ///   so dynamic <c>MaxHP</c>/<c>MaxMP</c> are recomputed before vital clamping; commits in-memory controllers only
    ///   after GAS succeeds and rolls back all subsystems on any failure.</item>
    /// </list>
    /// </summary>
    public static SnapshotRestoreResult Restore(
        CharacterStateSnapshot? snapshot,
        CharacterProgressionController progression,
        EquipmentLoadout loadout,
        AbilitySystem abilitySystem,
        ItemContainer? bag = null) =>
        RestoreCore(snapshot, progression, loadout, abilitySystem, bag, afterDerivedRebuild: null);

    internal static SnapshotRestoreResult RestoreWithCallbackHook(
        CharacterStateSnapshot? snapshot,
        CharacterProgressionController progression,
        EquipmentLoadout loadout,
        AbilitySystem abilitySystem,
        ItemContainer? bag,
        Action<AbilitySystem>? afterDerivedRebuild) =>
        RestoreCore(snapshot, progression, loadout, abilitySystem, bag, afterDerivedRebuild);

    private static SnapshotRestoreResult RestoreCore(
        CharacterStateSnapshot? snapshot,
        CharacterProgressionController progression,
        EquipmentLoadout loadout,
        AbilitySystem abilitySystem,
        ItemContainer? bag,
        Action<AbilitySystem>? afterDerivedRebuild)
    {
        ArgumentNullException.ThrowIfNull(progression);
        ArgumentNullException.ThrowIfNull(loadout);
        ArgumentNullException.ThrowIfNull(abilitySystem);

        // Phase 1: Full preflight validation across all four subsystems with strictly zero mutations.
        if (snapshot is null)
        {
            return SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.NullSnapshot,
                "Snapshot must not be null.");
        }

        if (snapshot.GasSnapshot is null)
        {
            return SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.NullGasSnapshot,
                "Snapshot GasSnapshot must not be null.",
                gasFailureReason: GasFailureReason.InvalidSnapshot);
        }

        int derivedGrantCount = snapshot.CountExcludedDerivedGasGrants();
        if (derivedGrantCount > 0)
        {
            return SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.DerivedGasGrantsPresent,
                $"GasSnapshot must exclude derived Equipment/Progression grants (found {derivedGrantCount}).",
                gasFailureReason: GasFailureReason.InvalidSnapshot);
        }

        if (!TryValidateGasSnapshotPreflight(
                snapshot.GasSnapshot,
                abilitySystem,
                out SnapshotRestoreResult? gasPreflightFailure))
        {
            return gasPreflightFailure!;
        }

        ProgressionOperationResult progValidation = CharacterProgressionController.ValidateStateForRestore(
            progression.Catalog,
            abilitySystem,
            snapshot.CharacterId,
            snapshot.Level,
            snapshot.CurrentExp,
            out CharacterProgressionProfileSpec? targetProfile);

        if (progValidation.IsFailure || targetProfile is null)
        {
            return SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.ProgressionInvalid,
                progValidation.FailureDetail ?? progValidation.FailureReason.ToString(),
                progressionFailureReason: progValidation.FailureReason);
        }

        if (!TryBuildTargetSlotMap(
                snapshot.EquippedSlots,
                out Dictionary<string, IInventoryItem> targetSlotMap,
                out SnapshotRestoreResult? slotMapFailure))
        {
            return slotMapFailure!;
        }

        EquipmentValidationResult equipValidation = EquipmentLoadout.ValidateRestorableState(
            loadout.Layout,
            loadout.CatalogBridge,
            abilitySystem,
            targetSlotMap,
            out IReadOnlyList<ResolvedEquipmentSlotBinding> resolvedBindings);

        if (equipValidation.IsFailure)
        {
            return SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.EquipmentInvalid,
                equipValidation.FailureDetail ?? equipValidation.FailureReason.ToString(),
                equipmentFailureReason: equipValidation.FailureReason);
        }

        Dictionary<IInventoryItem, string> equippedNonStackable = CollectEquippedNonStackableReferences(
            resolvedBindings,
            loadout.CatalogBridge.Catalog);

        if (snapshot.BagSnapshot is not null)
        {
            if (bag is null)
            {
                return SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    "Snapshot includes BagSnapshot, but no target bag container was provided.",
                    inventoryFailureReason: InventoryFailureReason.InvalidSnapshot);
            }

            if (!TryValidateBagSnapshotPreflight(
                    snapshot.BagSnapshot,
                    bag,
                    loadout.CatalogBridge.Catalog,
                    equippedNonStackable,
                    out SnapshotRestoreResult? bagPreflightFailure))
            {
                return bagPreflightFailure!;
            }
        }
        else if (bag is not null && equippedNonStackable.Count > 0)
        {
            IReadOnlyList<InventorySlotEntry> occupiedBagSlots = bag.GetOccupiedSlots();
            for (int i = 0; i < occupiedBagSlots.Count; i++)
            {
                InventorySlotEntry entry = occupiedBagSlots[i];
                if (IsNonStackableItem(entry.Item, loadout.CatalogBridge.Catalog) &&
                    equippedNonStackable.TryGetValue(entry.Item, out string? equippedSlotId))
                {
                    return SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.DuplicateNonStackableAcrossEquipmentAndBag,
                        $"Non-stackable item {entry.ItemId} is duplicated across equipped slot '{equippedSlotId}' and live bag slot #{entry.SlotIndex}.",
                        equipmentFailureReason: EquipmentFailureReason.DuplicateNonStackableReference,
                        inventoryFailureReason: InventoryFailureReason.DuplicateInstanceReference);
                }
            }
        }

        // Phase 2: Capture complete rollback points for all four subsystems before any mutation.
        ProgressionStateSnapshot prevProgression = progression.CaptureState();
        CharacterProgressionProfileSpec prevProfile = progression.Profile;
        var prevEquippedMap = new Dictionary<string, IInventoryItem>(StringComparer.Ordinal);
        IReadOnlyList<KeyValuePair<string, IInventoryItem>> prevEquippedOrdered = loadout.GetOrderedEquippedSlots();
        for (int i = 0; i < prevEquippedOrdered.Count; i++)
        {
            prevEquippedMap.Add(prevEquippedOrdered[i].Key, prevEquippedOrdered[i].Value);
        }

        InventoryContainerSnapshot? prevBagSnapshot = snapshot.BagSnapshot is not null && bag is not null
            ? bag.ExportState()
            : null;
        GasRuntimeStateSnapshot prevGasSnapshot = abilitySystem.ExportState();

        bool bagRestored = false;
        bool gasRestored = false;
        bool progressionCommitted = false;
        bool loadoutCommitted = false;
        bool committed = false;

        try
        {
            if (snapshot.BagSnapshot is not null && bag is not null)
            {
                if (!bag.TryRestoreState(snapshot.BagSnapshot, out InventoryOperationResult bagResult))
                {
                    return SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.BagRestoreFailed,
                        bagResult.Message ?? bagResult.FailureReason.ToString(),
                        inventoryFailureReason: bagResult.FailureReason);
                }

                bagRestored = true;
            }

            GasResult gasResult = abilitySystem.RestoreState(
                snapshot.GasSnapshot,
                rebuildExternalGrants: gas =>
                {
                    CharacterProgressionController.ApplyRestoredProgressionInGasCallback(
                        targetProfile,
                        snapshot.Level,
                        gas);
                    EquipmentLoadout.ApplyRestoredEquipmentInGasCallback(
                        resolvedBindings,
                        gas);
                    afterDerivedRebuild?.Invoke(gas);
                });

            if (gasResult.IsFailure)
            {
                return SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    gasResult.Message ?? gasResult.FailureReason.ToString(),
                    gasFailureReason: gasResult.FailureReason);
            }

            gasRestored = true;

            progression.CommitRestoredState(targetProfile, snapshot.Level, snapshot.CurrentExp);
            progressionCommitted = true;

            loadout.CommitRestoredState(targetSlotMap);
            loadoutCommitted = true;

            committed = true;

            return SnapshotRestoreResult.Success(
                characterId: targetProfile.CharacterId,
                level: snapshot.Level,
                currentExp: snapshot.CurrentExp,
                equippedCount: resolvedBindings.Count,
                restoredBag: bagRestored);
        }
        catch (Exception ex)
        {
            return SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.RebuildCallbackFailed,
                ex.Message,
                gasFailureReason: GasFailureReason.InvalidSnapshot);
        }
        finally
        {
            if (!committed)
            {
                if (loadoutCommitted)
                {
                    loadout.CommitRestoredState(prevEquippedMap);
                }

                if (progressionCommitted)
                {
                    progression.CommitRestoredState(prevProfile, prevProgression.Level, prevProgression.CurrentExp);
                }

                if (gasRestored)
                {
                    _ = abilitySystem.RestoreState(prevGasSnapshot);
                }

                if (bagRestored && prevBagSnapshot is not null && bag is not null)
                {
                    _ = bag.TryRestoreState(prevBagSnapshot, out _);
                }
            }
        }
    }

    private static bool TryBuildTargetSlotMap(
        IReadOnlyList<EquippedSlotSnapshotBinding> bindings,
        out Dictionary<string, IInventoryItem> slotMap,
        out SnapshotRestoreResult? failure)
    {
        slotMap = new Dictionary<string, IInventoryItem>(bindings.Count, StringComparer.Ordinal);
        for (int i = 0; i < bindings.Count; i++)
        {
            EquippedSlotSnapshotBinding binding = bindings[i];
            if (string.IsNullOrWhiteSpace(binding.SlotId))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.EquipmentInvalid,
                    $"EquippedSlots[{i}] has an empty SlotId.",
                    equipmentFailureReason: EquipmentFailureReason.UnknownSlot);
                return false;
            }

            if (binding.Item is null)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.EquipmentInvalid,
                    $"EquippedSlots[{i}] ('{binding.SlotId}') has a null item.",
                    equipmentFailureReason: EquipmentFailureReason.NullItem);
                return false;
            }

            if (!slotMap.TryAdd(binding.SlotId, binding.Item))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.EquipmentInvalid,
                    $"EquippedSlots contains duplicate SlotId '{binding.SlotId}'.",
                    equipmentFailureReason: EquipmentFailureReason.UnknownSlot);
                return false;
            }
        }

        failure = null;
        return true;
    }

    private static Dictionary<IInventoryItem, string> CollectEquippedNonStackableReferences(
        IReadOnlyList<ResolvedEquipmentSlotBinding> bindings,
        IItemCatalog catalog)
    {
        var nonStackable = new Dictionary<IInventoryItem, string>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < bindings.Count; i++)
        {
            ResolvedEquipmentSlotBinding binding = bindings[i];
            if (IsNonStackableItem(binding.Item, catalog))
            {
                nonStackable.Add(binding.Item, binding.SlotId);
            }
        }

        return nonStackable;
    }

    private static bool TryValidateBagSnapshotPreflight(
        InventoryContainerSnapshot bagSnapshot,
        ItemContainer targetBag,
        IItemCatalog catalog,
        Dictionary<IInventoryItem, string> equippedNonStackable,
        out SnapshotRestoreResult? failure)
    {
        if (bagSnapshot.ContainerId != targetBag.ContainerId)
        {
            failure = SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.BagSnapshotMismatch,
                $"BagSnapshot ContainerId '{bagSnapshot.ContainerId}' does not match '{targetBag.ContainerId}'.",
                inventoryFailureReason: InventoryFailureReason.InvalidSnapshot);
            return false;
        }

        if (bagSnapshot.CapacityMode != targetBag.CapacityMode || bagSnapshot.Capacity != targetBag.Capacity)
        {
            failure = SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.BagSnapshotMismatch,
                $"BagSnapshot capacity ({bagSnapshot.CapacityMode}, {bagSnapshot.Capacity}) does not match target bag ({targetBag.CapacityMode}, {targetBag.Capacity}).",
                inventoryFailureReason: InventoryFailureReason.InvalidSnapshot);
            return false;
        }

        IReadOnlyList<InventorySlotSnapshot>? sourceSlots = bagSnapshot.Slots;
        if (sourceSlots is null)
        {
            failure = SnapshotRestoreResult.Failure(
                SnapshotRestoreFailureReason.BagSnapshotMismatch,
                "BagSnapshot Slots must not be null.",
                inventoryFailureReason: InventoryFailureReason.InvalidSnapshot);
            return false;
        }

        var seenIndices = new HashSet<int>(sourceSlots.Count);
        var seenBagNonStackable = new HashSet<IInventoryItem>(ReferenceEqualityComparer.Instance);
        var totalByItemId = new Dictionary<ItemId, int>();

        for (int i = 0; i < sourceSlots.Count; i++)
        {
            InventorySlotSnapshot entry = sourceSlots[i];
            int slotIndex = entry.SlotIndex;

            if (slotIndex < 0 || (targetBag.IsBounded && slotIndex >= targetBag.Capacity!.Value))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    $"BagSnapshot Slots[{i}] SlotIndex ({slotIndex}) is out of range.",
                    inventoryFailureReason: InventoryFailureReason.SlotOutOfRange);
                return false;
            }

            if (!seenIndices.Add(slotIndex))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    $"BagSnapshot contains duplicate SlotIndex ({slotIndex}).",
                    inventoryFailureReason: InventoryFailureReason.InvalidSnapshot);
                return false;
            }

            IInventoryItem? item = entry.Item;
            if (item is null || !item.ItemId.IsValid || item.MaxStack <= 0)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    $"BagSnapshot Slots[{i}] contains an invalid item.",
                    inventoryFailureReason: InventoryFailureReason.InvalidItem);
                return false;
            }

            if (!catalog.TryGetEntry(item.ItemId, out ItemCatalogEntry? catalogEntry))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    $"BagSnapshot Slots[{i}] references unknown catalog item {item.ItemId}.",
                    inventoryFailureReason: InventoryFailureReason.InvalidItem);
                return false;
            }

            if (item.MaxStack != catalogEntry.MaxStack)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    $"BagSnapshot Slots[{i}] item {item.ItemId} MaxStack ({item.MaxStack}) does not match catalog MaxStack ({catalogEntry.MaxStack}).",
                    inventoryFailureReason: InventoryFailureReason.InvalidItem);
                return false;
            }

            if (entry.Count <= 0 || entry.Count > item.MaxStack)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    $"BagSnapshot Slots[{i}] Count ({entry.Count}) must be within [1, {item.MaxStack}].",
                    inventoryFailureReason: InventoryFailureReason.InvalidSnapshot);
                return false;
            }

            if (item.MaxStack == 1 || catalogEntry.RequiresUniqueIdentity)
            {
                if (!seenBagNonStackable.Add(item))
                {
                    failure = SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.BagSnapshotMismatch,
                        $"BagSnapshot contains duplicate non-stackable item reference at SlotIndex #{slotIndex}.",
                        inventoryFailureReason: InventoryFailureReason.DuplicateInstanceReference);
                    return false;
                }

                if (equippedNonStackable.TryGetValue(item, out string? equippedSlotId))
                {
                    failure = SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.DuplicateNonStackableAcrossEquipmentAndBag,
                        $"Non-stackable item {item.ItemId} is duplicated across equipped slot '{equippedSlotId}' and BagSnapshot slot #{slotIndex}.",
                        equipmentFailureReason: EquipmentFailureReason.DuplicateNonStackableReference,
                        inventoryFailureReason: InventoryFailureReason.DuplicateInstanceReference);
                    return false;
                }
            }

            totalByItemId.TryGetValue(item.ItemId, out int currentTotal);
            long nextTotal = (long)currentTotal + entry.Count;
            if (nextTotal > int.MaxValue)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.BagSnapshotMismatch,
                    $"BagSnapshot total count ({nextTotal}) for {item.ItemId} exceeds Int32.MaxValue.",
                    inventoryFailureReason: InventoryFailureReason.InvalidSnapshot);
                return false;
            }

            totalByItemId[item.ItemId] = (int)nextTotal;
        }

        failure = null;
        return true;
    }

    private static bool TryValidateGasSnapshotPreflight(
        GasRuntimeStateSnapshot gasSnapshot,
        AbilitySystem targetAbilitySystem,
        out SnapshotRestoreResult? failure)
    {
        AttributeSetDefinition attrDef = targetAbilitySystem.Attributes.Definition;

        var seenAttributes = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<AttributeBaseValueSnapshot> baseValues = gasSnapshot.AttributeBaseValues;
        for (int i = 0; i < baseValues.Count; i++)
        {
            AttributeBaseValueSnapshot entry = baseValues[i];
            if (string.IsNullOrWhiteSpace(entry.AttributeId)
                || !attrDef.TryGetDefinition(entry.AttributeId, out AttributeDefinition? def)
                || def is null)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot AttributeBaseValues[{i}] references unknown attribute '{entry.AttributeId}'.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            if (!seenAttributes.Add(def.AttributeId))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot AttributeBaseValues[{i}] contains duplicate attribute '{entry.AttributeId}'.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            if (!double.IsFinite(entry.BaseValue))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot AttributeBaseValues[{i}] for '{entry.AttributeId}' must be finite.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }
        }

        IReadOnlyList<DirectTagGrantSnapshot> tagGrants = gasSnapshot.DirectTagGrants;
        for (int i = 0; i < tagGrants.Count; i++)
        {
            DirectTagGrantSnapshot entry = tagGrants[i];
            if (!entry.Tag.IsValid || !entry.Source.IsValid)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot DirectTagGrants[{i}] contains an invalid tag or GrantSource.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }
        }

        IReadOnlyList<DirectAttributeModifierSnapshot> directModifiers = gasSnapshot.DirectAttributeModifiers;
        for (int i = 0; i < directModifiers.Count; i++)
        {
            DirectAttributeModifierSnapshot entry = directModifiers[i];
            if (!entry.Source.IsValid
                || string.IsNullOrWhiteSpace(entry.AttributeId)
                || !attrDef.Contains(entry.AttributeId)
                || !Enum.IsDefined(entry.Operation)
                || !double.IsFinite(entry.Magnitude))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot DirectAttributeModifiers[{i}] is invalid or references an unknown attribute '{entry.AttributeId}'.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }
        }

        IReadOnlyList<ActiveEffectInstanceSnapshot> activeEffects = gasSnapshot.ActiveEffects;
        for (int i = 0; i < activeEffects.Count; i++)
        {
            ActiveEffectInstanceSnapshot? entry = activeEffects[i];
            if (entry is null || !entry.Source.IsValid)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot ActiveEffects[{i}] is null or has an invalid GrantSource.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            if (string.IsNullOrWhiteSpace(entry.EffectId)
                || !targetAbilitySystem.Registry.TryGetEffect(entry.EffectId, out EffectDefinition? effectDef)
                || effectDef is null)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot ActiveEffects[{i}] references unknown effect '{entry.EffectId}'.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            if (effectDef.DurationType == EffectDurationType.Instant)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot ActiveEffects[{i}] cannot contain Instant effect '{effectDef.EffectId}'.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            if (effectDef.MaxStacks.HasValue && effectDef.MaxStacks.Value <= 0)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with invalid MaxStacks.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            for (int t = 0; t < effectDef.GrantedTags.Count; t++)
            {
                if (!effectDef.GrantedTags[t].IsValid)
                {
                    failure = SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.GasRestoreFailed,
                        $"GasSnapshot ActiveEffects[{i}] references effect '{effectDef.EffectId}' with an invalid GrantedTag.",
                        gasFailureReason: GasFailureReason.InvalidSnapshot);
                    return false;
                }
            }

            if (entry.IsInfinite)
            {
                if (entry.RemainingSteps.HasValue)
                {
                    failure = SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.GasRestoreFailed,
                        $"GasSnapshot ActiveEffects[{i}] for infinite effect '{effectDef.EffectId}' cannot specify RemainingSteps.",
                        gasFailureReason: GasFailureReason.InvalidSnapshot);
                    return false;
                }
            }
            else if (!entry.RemainingSteps.HasValue || entry.RemainingSteps.Value <= 0)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot ActiveEffects[{i}] for finite effect '{effectDef.EffectId}' must specify positive RemainingSteps.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            if (entry.PeriodElapsedSteps < 0)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot ActiveEffects[{i}] PeriodElapsedSteps cannot be negative.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            if (effectDef.Periodic is null)
            {
                if (entry.PeriodElapsedSteps != 0 || entry.ResolvedPeriodicChanges.Count > 0)
                {
                    failure = SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.GasRestoreFailed,
                        $"GasSnapshot ActiveEffects[{i}] for non-periodic effect '{effectDef.EffectId}' has invalid periodic state.",
                        gasFailureReason: GasFailureReason.InvalidSnapshot);
                    return false;
                }
            }
            else if (effectDef.Periodic.PeriodSteps <= 0
                || effectDef.Periodic.Changes.Count == 0
                || entry.PeriodElapsedSteps >= effectDef.Periodic.PeriodSteps
                || entry.ResolvedPeriodicChanges.Count == 0)
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot ActiveEffects[{i}] for periodic effect '{effectDef.EffectId}' has invalid periodic state.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }

            for (int m = 0; m < entry.ResolvedModifiers.Count; m++)
            {
                AttributeModifier mod = entry.ResolvedModifiers[m];
                if (!mod.IsValid || !attrDef.Contains(mod.AttributeId))
                {
                    failure = SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.GasRestoreFailed,
                        $"GasSnapshot ActiveEffects[{i}].ResolvedModifiers[{m}] is invalid or references an unknown attribute.",
                        gasFailureReason: GasFailureReason.InvalidSnapshot);
                    return false;
                }
            }

            for (int p = 0; p < entry.ResolvedPeriodicChanges.Count; p++)
            {
                ResolvedBaseValueChange change = entry.ResolvedPeriodicChanges[p];
                if (!change.IsValid || !attrDef.Contains(change.AttributeId))
                {
                    failure = SnapshotRestoreResult.Failure(
                        SnapshotRestoreFailureReason.GasRestoreFailed,
                        $"GasSnapshot ActiveEffects[{i}].ResolvedPeriodicChanges[{p}] is invalid or references an unknown attribute.",
                        gasFailureReason: GasFailureReason.InvalidSnapshot);
                    return false;
                }
            }
        }

        IReadOnlyList<AbilityGrantSnapshot> abilityGrants = gasSnapshot.AbilityGrants;
        for (int i = 0; i < abilityGrants.Count; i++)
        {
            AbilityGrantSnapshot entry = abilityGrants[i];
            if (!entry.Source.IsValid
                || string.IsNullOrWhiteSpace(entry.AbilityId)
                || !targetAbilitySystem.Registry.ContainsAbility(entry.AbilityId))
            {
                failure = SnapshotRestoreResult.Failure(
                    SnapshotRestoreFailureReason.GasRestoreFailed,
                    $"GasSnapshot AbilityGrants[{i}] has invalid GrantSource or unknown ability '{entry.AbilityId}'.",
                    gasFailureReason: GasFailureReason.InvalidSnapshot);
                return false;
            }
        }

        failure = null;
        return true;
    }

    private static bool IsNonStackableItem(IInventoryItem item, IItemCatalog catalog)
    {
        if (item.MaxStack == 1)
        {
            return true;
        }

        return catalog.TryGetEntry(item.ItemId, out ItemCatalogEntry? entry) && entry.RequiresUniqueIdentity;
    }
}
