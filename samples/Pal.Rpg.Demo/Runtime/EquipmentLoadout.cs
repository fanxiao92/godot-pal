using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>Structured fail-closed failure codes for pure equipment loadout operations.</summary>
public enum EquipmentFailureReason
{
    None = 0,
    UnknownSlot = 1,
    SlotEmpty = 2,
    NullItem = 3,
    UnknownCatalogItem = 4,
    ItemMaxStackMismatch = 5,
    NotEquipmentItem = 6,
    SlotCategoryMismatch = 7,
    CharacterNotAllowed = 8,
    LevelTooLow = 9,
    DuplicateNonStackableReference = 10,
    MissingEffectDefinition = 11,
    NonInfiniteEffect = 12,
    MissingAbilityDefinition = 13,
    GasSyncFailed = 14,
}

/// <summary>Read-only result of pure equipment eligibility and registry pre-validation.</summary>
public sealed record EquipmentValidationResult(
    bool IsValid,
    EquipmentFailureReason FailureReason,
    string? FailureDetail,
    EquipmentSpec? EquipmentSpec,
    string? ConflictingSlotId = null,
    int? RequiredLevel = null,
    IReadOnlyList<string>? AllowedCharacterIds = null)
{
    public bool IsFailure => !IsValid;

    public static EquipmentValidationResult Valid(EquipmentSpec spec) =>
        new(
            IsValid: true,
            FailureReason: EquipmentFailureReason.None,
            FailureDetail: null,
            EquipmentSpec: spec);

    public static EquipmentValidationResult Invalid(
        EquipmentFailureReason reason,
        string? detail = null,
        EquipmentSpec? spec = null,
        string? conflictingSlotId = null,
        int? requiredLevel = null,
        IReadOnlyList<string>? allowedCharacterIds = null) =>
        new(
            IsValid: false,
            FailureReason: reason,
            FailureDetail: detail,
            EquipmentSpec: spec,
            ConflictingSlotId: conflictingSlotId,
            RequiredLevel: requiredLevel,
            AllowedCharacterIds: allowedCharacterIds);
}

/// <summary>Immutable result of a Layer 1 <see cref="EquipmentLoadout"/> equip/unequip transition.</summary>
public sealed record EquipmentOperationResult(
    bool IsSuccess,
    EquipmentFailureReason FailureReason,
    string? FailureDetail,
    string SlotId,
    IInventoryItem? EquippedItem,
    IInventoryItem? UnequippedItem,
    IReadOnlyList<string> AppliedEffectIds,
    IReadOnlyList<string> GrantedAbilityIds,
    string? ConflictingSlotId = null,
    int? RequiredLevel = null,
    IReadOnlyList<string>? AllowedCharacterIds = null)
{
    public bool IsFailure => !IsSuccess;

    public static EquipmentOperationResult Success(
        string slotId,
        IInventoryItem? equippedItem,
        IInventoryItem? unequippedItem,
        IReadOnlyList<string>? appliedEffectIds = null,
        IReadOnlyList<string>? grantedAbilityIds = null) =>
        new(
            IsSuccess: true,
            FailureReason: EquipmentFailureReason.None,
            FailureDetail: null,
            SlotId: slotId,
            EquippedItem: equippedItem,
            UnequippedItem: unequippedItem,
            AppliedEffectIds: appliedEffectIds ?? ReadOnlyCollection<string>.Empty,
            GrantedAbilityIds: grantedAbilityIds ?? ReadOnlyCollection<string>.Empty);

    public static EquipmentOperationResult Failure(
        EquipmentFailureReason reason,
        string slotId,
        string? detail = null,
        string? conflictingSlotId = null,
        int? requiredLevel = null,
        IReadOnlyList<string>? allowedCharacterIds = null) =>
        new(
            IsSuccess: false,
            FailureReason: reason,
            FailureDetail: detail,
            SlotId: slotId,
            EquippedItem: null,
            UnequippedItem: null,
            AppliedEffectIds: ReadOnlyCollection<string>.Empty,
            GrantedAbilityIds: ReadOnlyCollection<string>.Empty,
            ConflictingSlotId: conflictingSlotId,
            RequiredLevel: requiredLevel,
            AllowedCharacterIds: allowedCharacterIds);

    public static EquipmentOperationResult FromValidationFailure(string slotId, EquipmentValidationResult validation) =>
        Failure(
            validation.FailureReason,
            slotId,
            validation.FailureDetail,
            validation.ConflictingSlotId,
            validation.RequiredLevel,
            validation.AllowedCharacterIds);
}

/// <summary>Read-only diagnostic identifying an equipped item that no longer satisfies current character or level requirements.</summary>
public sealed record IneligibleEquippedSlot(
    string SlotId,
    IInventoryItem Item,
    EquipmentSpec EquipmentSpec,
    bool CharacterNotAllowed,
    bool LevelTooLow);

/// <summary>Resolved equipment slot binding used by atomic save/restore hooks (#870).</summary>
public sealed record ResolvedEquipmentSlotBinding(
    string SlotId,
    IInventoryItem Item,
    EquipmentSpec EquipmentSpec);

/// <summary>Immutable snapshot of equipped slot bindings exported in layout order (#870).</summary>
public sealed record EquipmentLoadoutSnapshot(
    IReadOnlyList<KeyValuePair<string, IInventoryItem>> OrderedBindings,
    IReadOnlyDictionary<string, IInventoryItem> SlotsBySlotId);

/// <summary>
/// Layer 1 pure C# equipment loadout and GAS synchronizer.
/// Has ZERO <c>ItemContainer</c> and ZERO Godot dependencies so future consumers (such as #798)
/// can equip/unequip and synchronize GAS grants directly without constructing a dummy bag.
/// </summary>
public sealed class EquipmentLoadout
{
    public const string EquipmentGrantCategory = "Equipment";

    private readonly Dictionary<string, IInventoryItem> _equippedSlots;
    private readonly AbilitySystem _abilitySystem;

    public EquipmentLoadout(
        EquipmentSlotLayout layout,
        DemoItemCatalogBridge catalogBridge,
        AbilitySystem abilitySystem)
    {
        Layout = layout ?? throw new ArgumentNullException(nameof(layout));
        CatalogBridge = catalogBridge ?? throw new ArgumentNullException(nameof(catalogBridge));
        _abilitySystem = abilitySystem ?? throw new ArgumentNullException(nameof(abilitySystem));
        _equippedSlots = new Dictionary<string, IInventoryItem>(layout.Count, StringComparer.Ordinal);
    }

    public EquipmentSlotLayout Layout { get; }

    public DemoItemCatalogBridge CatalogBridge { get; }

    public AbilitySystem AbilitySystem => _abilitySystem;

    public int EquippedCount => _equippedSlots.Count;

    public static GrantSource CreateSlotGrantSource(string slotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
        return new GrantSource($"slot:{slotId}", EquipmentGrantCategory);
    }

    public bool TryGetEquipped(string? slotId, [NotNullWhen(true)] out IInventoryItem? item)
    {
        if (string.IsNullOrWhiteSpace(slotId))
        {
            item = null;
            return false;
        }

        return _equippedSlots.TryGetValue(slotId, out item);
    }

    public IInventoryItem? GetEquipped(string slotId) =>
        TryGetEquipped(slotId, out IInventoryItem? item) ? item : null;

    public bool TryFindEquippedSlot(IInventoryItem? item, [NotNullWhen(true)] out string? slotId)
    {
        if (item is not null)
        {
            for (int i = 0; i < Layout.Slots.Count; i++)
            {
                string candidateSlotId = Layout.Slots[i].SlotId;
                if (_equippedSlots.TryGetValue(candidateSlotId, out IInventoryItem? equipped) &&
                    ReferenceEquals(equipped, item))
                {
                    slotId = candidateSlotId;
                    return true;
                }
            }
        }

        slotId = null;
        return false;
    }

    /// <summary>Returns all currently equipped slots in deterministic <see cref="EquipmentSlotLayout.Slots"/> order.</summary>
    public IReadOnlyList<KeyValuePair<string, IInventoryItem>> GetOrderedEquippedSlots()
    {
        if (_equippedSlots.Count == 0)
        {
            return ReadOnlyCollection<KeyValuePair<string, IInventoryItem>>.Empty;
        }

        var list = new List<KeyValuePair<string, IInventoryItem>>(_equippedSlots.Count);
        for (int i = 0; i < Layout.Slots.Count; i++)
        {
            string slotId = Layout.Slots[i].SlotId;
            if (_equippedSlots.TryGetValue(slotId, out IInventoryItem? item))
            {
                list.Add(new KeyValuePair<string, IInventoryItem>(slotId, item));
            }
        }

        return Array.AsReadOnly(list.ToArray());
    }

    /// <summary>Exports an immutable read-only snapshot of equipped slot bindings (#870).</summary>
    public EquipmentLoadoutSnapshot ExportState()
    {
        IReadOnlyList<KeyValuePair<string, IInventoryItem>> ordered = GetOrderedEquippedSlots();
        var dict = new Dictionary<string, IInventoryItem>(ordered.Count, StringComparer.Ordinal);
        for (int i = 0; i < ordered.Count; i++)
        {
            dict.Add(ordered[i].Key, ordered[i].Value);
        }

        return new EquipmentLoadoutSnapshot(ordered, new ReadOnlyDictionary<string, IInventoryItem>(dict));
    }

    /// <summary>
    /// Full zero-side-effect pre-validation for equipping <paramref name="item"/> into <paramref name="slotId"/>.
    /// Checks slot existence, catalog &amp; equipment validity, slot category whitelist, character &amp; level eligibility,
    /// non-stackable reference uniqueness across slots, and GAS registry Infinite effects &amp; abilities.
    /// </summary>
    public EquipmentValidationResult TryValidateEligibility(
        string slotId,
        IInventoryItem? item,
        string characterId,
        int level)
    {
        if (!Layout.TryGetSlot(slotId, out EquipmentSlotDefinition? slotDef))
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.UnknownSlot,
                slotId);
        }

        if (item is null)
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.NullItem,
                slotId);
        }

        if (!item.ItemId.IsValid || !CatalogBridge.Catalog.TryGetEntry(item.ItemId, out ItemCatalogEntry? catalogEntry))
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.UnknownCatalogItem,
                item.ItemId.ToString());
        }

        if (item.MaxStack != catalogEntry.MaxStack)
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.ItemMaxStackMismatch,
                $"{item.MaxStack} != {catalogEntry.MaxStack}");
        }

        if (!CatalogBridge.TryGetEquipmentSpec(item.ItemId, out EquipmentSpec? equipSpec))
        {
            string itemLabel = CatalogBridge.TryGetTableItemId(item.ItemId, out string? tableId)
                ? tableId
                : item.ItemId.ToString();
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.NotEquipmentItem,
                itemLabel);
        }

        var expectedEquipCategory = new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(equipSpec.EquipSlot));
        if (!slotDef.AllowsAnyCategory(catalogEntry.Categories) || !slotDef.AllowsCategory(expectedEquipCategory))
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.SlotCategoryMismatch,
                $"{equipSpec.ItemId} -> {slotId}",
                equipSpec);
        }

        if (equipSpec.AllowedCharacterIds.Count > 0 &&
            !ContainsOrdinal(equipSpec.AllowedCharacterIds, characterId))
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.CharacterNotAllowed,
                characterId,
                equipSpec,
                allowedCharacterIds: equipSpec.AllowedCharacterIds);
        }

        if (level < equipSpec.MinLevel)
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.LevelTooLow,
                $"{level} < {equipSpec.MinLevel}",
                equipSpec,
                requiredLevel: equipSpec.MinLevel);
        }

        if ((item.MaxStack == 1 || catalogEntry.RequiresUniqueIdentity) &&
            TryFindEquippedSlot(item, out string? conflictingSlotId))
        {
            return EquipmentValidationResult.Invalid(
                EquipmentFailureReason.DuplicateNonStackableReference,
                $"{equipSpec.ItemId} already in {conflictingSlotId}",
                equipSpec,
                conflictingSlotId: conflictingSlotId);
        }

        EquipmentValidationResult? registryFailure = ValidateGasDefinitions(_abilitySystem, equipSpec);
        if (registryFailure is not null)
        {
            return registryFailure;
        }

        return EquipmentValidationResult.Valid(equipSpec);
    }

    /// <summary>
    /// Atomically equips or replaces the item in <paramref name="slotId"/> inside a single
    /// <see cref="AbilitySystem.BeginBatch"/> transaction using slot-isolated <c>GrantSource("slot:{slotId}", "Equipment")</c>.
    /// </summary>
    public EquipmentOperationResult Equip(
        string slotId,
        IInventoryItem item,
        string characterId,
        int level)
    {
        EquipmentValidationResult validation = TryValidateEligibility(slotId, item, characterId, level);
        if (validation.IsFailure || validation.EquipmentSpec is null)
        {
            return EquipmentOperationResult.FromValidationFailure(slotId, validation);
        }

        EquipmentSpec newSpec = validation.EquipmentSpec;
        bool hadPrevious = _equippedSlots.TryGetValue(slotId, out IInventoryItem? oldItem);
        EquipmentSpec? oldSpec = null;
        if (hadPrevious && oldItem is not null)
        {
            _ = CatalogBridge.TryGetEquipmentSpec(oldItem.ItemId, out oldSpec);
        }

        GrantSource slotSource = CreateSlotGrantSource(slotId);

        using (_abilitySystem.BeginBatch())
        {
            if (hadPrevious)
            {
                AbilitySystemRevocationResult revokeResult = _abilitySystem.RevokeBySource(slotSource);
                if (revokeResult.IsFailure)
                {
                    return EquipmentOperationResult.Failure(
                        EquipmentFailureReason.GasSyncFailed,
                        slotId,
                        revokeResult.Message);
                }
            }

            if (!TryApplyEquipmentGrants(_abilitySystem, slotSource, newSpec, out string? applyError))
            {
                _ = _abilitySystem.RevokeBySource(slotSource);
                if (hadPrevious && oldSpec is not null)
                {
                    _ = TryApplyEquipmentGrants(_abilitySystem, slotSource, oldSpec, out _);
                }

                return EquipmentOperationResult.Failure(
                    EquipmentFailureReason.GasSyncFailed,
                    slotId,
                    applyError);
            }

            _equippedSlots[slotId] = item;
        }

        return EquipmentOperationResult.Success(
            slotId: slotId,
            equippedItem: item,
            unequippedItem: oldItem,
            appliedEffectIds: newSpec.EffectIds,
            grantedAbilityIds: newSpec.AbilityIds);
    }

    /// <summary>
    /// Atomically unequips the item currently in <paramref name="slotId"/> inside a single
    /// <see cref="AbilitySystem.BeginBatch"/> transaction and revokes all <c>slot:{slotId}</c> GAS grants.
    /// </summary>
    public EquipmentOperationResult Unequip(string slotId)
    {
        if (!Layout.ContainsSlot(slotId))
        {
            return EquipmentOperationResult.Failure(EquipmentFailureReason.UnknownSlot, slotId, slotId);
        }

        if (!_equippedSlots.TryGetValue(slotId, out IInventoryItem? oldItem))
        {
            return EquipmentOperationResult.Failure(EquipmentFailureReason.SlotEmpty, slotId, slotId);
        }

        GrantSource slotSource = CreateSlotGrantSource(slotId);
        using (_abilitySystem.BeginBatch())
        {
            AbilitySystemRevocationResult revokeResult = _abilitySystem.RevokeBySource(slotSource);
            if (revokeResult.IsFailure)
            {
                return EquipmentOperationResult.Failure(
                    EquipmentFailureReason.GasSyncFailed,
                    slotId,
                    revokeResult.Message);
            }

            _equippedSlots.Remove(slotId);
        }

        return EquipmentOperationResult.Success(
            slotId: slotId,
            equippedItem: null,
            unequippedItem: oldItem);
    }

    /// <summary>
    /// Read-only query returning equipped slots whose items no longer satisfy <paramref name="characterId"/>
    /// or <paramref name="level"/> (for example after <c>SetLevel</c> downgrade). Never auto-unequips items.
    /// </summary>
    public IReadOnlyList<IneligibleEquippedSlot> GetIneligibleEquippedSlots(string characterId, int level)
    {
        if (_equippedSlots.Count == 0)
        {
            return ReadOnlyCollection<IneligibleEquippedSlot>.Empty;
        }

        var ineligible = new List<IneligibleEquippedSlot>();
        for (int i = 0; i < Layout.Slots.Count; i++)
        {
            string slotId = Layout.Slots[i].SlotId;
            if (!_equippedSlots.TryGetValue(slotId, out IInventoryItem? item))
            {
                continue;
            }

            if (!CatalogBridge.TryGetEquipmentSpec(item.ItemId, out EquipmentSpec? spec))
            {
                continue;
            }

            bool charDisallowed = spec.AllowedCharacterIds.Count > 0 &&
                !ContainsOrdinal(spec.AllowedCharacterIds, characterId);
            bool levelTooLow = level < spec.MinLevel;

            if (charDisallowed || levelTooLow)
            {
                ineligible.Add(new IneligibleEquippedSlot(slotId, item, spec, charDisallowed, levelTooLow));
            }
        }

        return ineligible.Count == 0
            ? ReadOnlyCollection<IneligibleEquippedSlot>.Empty
            : Array.AsReadOnly(ineligible.ToArray());
    }

    /// <summary>
    /// Zero-side-effect pre-validation of target equipped slot bindings before <see cref="AbilitySystem.RestoreState"/> (#870).
    /// Intentionally allows downgraded-but-equipped items while strictly enforcing layout slot existence,
    /// catalog/equipment validity, slot category whitelist, unique non-stackable references across slots,
    /// and GAS registry <c>Infinite</c> effect + ability presence.
    /// </summary>
    public static EquipmentValidationResult ValidateRestorableState(
        EquipmentSlotLayout layout,
        DemoItemCatalogBridge catalogBridge,
        AbilitySystem targetAbilitySystem,
        IReadOnlyDictionary<string, IInventoryItem> targetSlots,
        out IReadOnlyList<ResolvedEquipmentSlotBinding> resolvedBindings)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalogBridge);
        ArgumentNullException.ThrowIfNull(targetAbilitySystem);
        ArgumentNullException.ThrowIfNull(targetSlots);

        foreach (string slotId in targetSlots.Keys)
        {
            if (!layout.ContainsSlot(slotId))
            {
                resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                return EquipmentValidationResult.Invalid(EquipmentFailureReason.UnknownSlot, slotId);
            }
        }

        var seenNonStackable = new Dictionary<IInventoryItem, string>(ReferenceEqualityComparer.Instance);
        var bindings = new List<ResolvedEquipmentSlotBinding>(targetSlots.Count);

        for (int i = 0; i < layout.Slots.Count; i++)
        {
            EquipmentSlotDefinition slotDef = layout.Slots[i];
            if (!targetSlots.TryGetValue(slotDef.SlotId, out IInventoryItem? item))
            {
                continue;
            }

            if (item is null)
            {
                resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                return EquipmentValidationResult.Invalid(EquipmentFailureReason.NullItem, slotDef.SlotId);
            }

            if (!item.ItemId.IsValid || !catalogBridge.Catalog.TryGetEntry(item.ItemId, out ItemCatalogEntry? catalogEntry))
            {
                resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                return EquipmentValidationResult.Invalid(EquipmentFailureReason.UnknownCatalogItem, item.ItemId.ToString());
            }

            if (item.MaxStack != catalogEntry.MaxStack)
            {
                resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                return EquipmentValidationResult.Invalid(
                    EquipmentFailureReason.ItemMaxStackMismatch,
                    $"{item.MaxStack} != {catalogEntry.MaxStack}");
            }

            if (!catalogBridge.TryGetEquipmentSpec(item.ItemId, out EquipmentSpec? equipSpec))
            {
                resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                return EquipmentValidationResult.Invalid(EquipmentFailureReason.NotEquipmentItem, item.ItemId.ToString());
            }

            var expectedCategory = new ItemCategory(EquipmentSlotCategoryMap.GetExpectedCategoryId(equipSpec.EquipSlot));
            if (!slotDef.AllowsAnyCategory(catalogEntry.Categories) || !slotDef.AllowsCategory(expectedCategory))
            {
                resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                return EquipmentValidationResult.Invalid(
                    EquipmentFailureReason.SlotCategoryMismatch,
                    $"{equipSpec.ItemId} -> {slotDef.SlotId}",
                    equipSpec);
            }

            if (item.MaxStack == 1 || catalogEntry.RequiresUniqueIdentity)
            {
                if (seenNonStackable.TryGetValue(item, out string? previousSlotId))
                {
                    resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                    return EquipmentValidationResult.Invalid(
                        EquipmentFailureReason.DuplicateNonStackableReference,
                        $"{equipSpec.ItemId} duplicated across {previousSlotId} and {slotDef.SlotId}",
                        equipSpec,
                        conflictingSlotId: previousSlotId);
                }

                seenNonStackable.Add(item, slotDef.SlotId);
            }

            EquipmentValidationResult? registryFailure = ValidateGasDefinitions(targetAbilitySystem, equipSpec);
            if (registryFailure is not null)
            {
                resolvedBindings = ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty;
                return registryFailure;
            }

            bindings.Add(new ResolvedEquipmentSlotBinding(slotDef.SlotId, item, equipSpec));
        }

        resolvedBindings = bindings.Count == 0
            ? ReadOnlyCollection<ResolvedEquipmentSlotBinding>.Empty
            : Array.AsReadOnly(bindings.ToArray());

        return new EquipmentValidationResult(
            IsValid: true,
            FailureReason: EquipmentFailureReason.None,
            FailureDetail: null,
            EquipmentSpec: null);
    }

    /// <summary>
    /// Rebuilds all <c>Equipment</c> permanent effects and abilities in deterministic slot order inside
    /// <see cref="AbilitySystem.RestoreState"/>'s <c>rebuildExternalGrants</c> callback (#870).
    /// Throws <see cref="InvalidOperationException"/> on any GAS failure to trigger atomic GAS rollback.
    /// </summary>
    public static void ApplyRestoredEquipmentInGasCallback(
        IReadOnlyList<ResolvedEquipmentSlotBinding> resolvedBindings,
        AbilitySystem targetAbilitySystem)
    {
        ArgumentNullException.ThrowIfNull(resolvedBindings);
        ArgumentNullException.ThrowIfNull(targetAbilitySystem);

        for (int i = 0; i < resolvedBindings.Count; i++)
        {
            ResolvedEquipmentSlotBinding binding = resolvedBindings[i];
            GrantSource slotSource = CreateSlotGrantSource(binding.SlotId);
            if (!TryApplyEquipmentGrants(targetAbilitySystem, slotSource, binding.EquipmentSpec, out string? errorMessage))
            {
                throw new InvalidOperationException(
                    $"Failed to restore equipment grants for slot '{binding.SlotId}' ('{binding.EquipmentSpec.ItemId}'): {errorMessage}");
            }
        }
    }

    /// <summary>
    /// Silently commits restored in-memory slot bindings after <see cref="AbilitySystem.RestoreState"/> succeeds (#870).
    /// </summary>
    public void CommitRestoredState(IReadOnlyDictionary<string, IInventoryItem> targetSlots)
    {
        ArgumentNullException.ThrowIfNull(targetSlots);
        foreach (KeyValuePair<string, IInventoryItem> pair in targetSlots)
        {
            if (!Layout.ContainsSlot(pair.Key))
            {
                throw new KeyNotFoundException($"Slot '{pair.Key}' is not declared in EquipmentSlotLayout.");
            }

            if (pair.Value is null)
            {
                throw new ArgumentException($"Restored item for slot '{pair.Key}' must not be null.", nameof(targetSlots));
            }
        }

        _equippedSlots.Clear();
        for (int i = 0; i < Layout.Slots.Count; i++)
        {
            string slotId = Layout.Slots[i].SlotId;
            if (targetSlots.TryGetValue(slotId, out IInventoryItem? item))
            {
                _equippedSlots.Add(slotId, item);
            }
        }
    }

    private static EquipmentValidationResult? ValidateGasDefinitions(AbilitySystem abilitySystem, EquipmentSpec spec)
    {
        for (int i = 0; i < spec.EffectIds.Count; i++)
        {
            string effectId = spec.EffectIds[i];
            if (!abilitySystem.Registry.TryGetEffect(effectId, out EffectDefinition? effectDef) || effectDef is null)
            {
                return EquipmentValidationResult.Invalid(
                    EquipmentFailureReason.MissingEffectDefinition,
                    effectId,
                    spec);
            }

            if (effectDef.DurationType != EffectDurationType.Infinite)
            {
                return EquipmentValidationResult.Invalid(
                    EquipmentFailureReason.NonInfiniteEffect,
                    effectId,
                    spec);
            }
        }

        for (int i = 0; i < spec.AbilityIds.Count; i++)
        {
            string abilityId = spec.AbilityIds[i];
            if (!abilitySystem.Registry.ContainsAbility(abilityId))
            {
                return EquipmentValidationResult.Invalid(
                    EquipmentFailureReason.MissingAbilityDefinition,
                    abilityId,
                    spec);
            }
        }

        return null;
    }

    private static bool TryApplyEquipmentGrants(
        AbilitySystem abilitySystem,
        GrantSource slotSource,
        EquipmentSpec spec,
        out string? errorMessage)
    {
        for (int i = 0; i < spec.EffectIds.Count; i++)
        {
            string effectId = spec.EffectIds[i];
            EffectApplyResult applyResult = abilitySystem.Effects.ApplyEffect(effectId, slotSource);
            if (applyResult.IsFailure)
            {
                errorMessage = applyResult.Message;
                return false;
            }
        }

        for (int i = 0; i < spec.AbilityIds.Count; i++)
        {
            string abilityId = spec.AbilityIds[i];
            GrantResult grantResult = abilitySystem.Abilities.GrantAbility(abilityId, slotSource);
            if (grantResult.IsFailure)
            {
                errorMessage = grantResult.Message;
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    private static bool ContainsOrdinal(IReadOnlyList<string> list, string target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], target, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
