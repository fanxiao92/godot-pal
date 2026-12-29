using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

/// <summary>
/// End-to-end black-box contract acceptance suite for Spec #827 (Inventory 1/3) and Ticket #832.
/// Exercises only public APIs with external custom <see cref="IInventoryItem"/> domain types,
/// decoupled catalog + static validation, all 5 core write primitives + TryCompact,
/// post-commit notifications, placeholder Preview -> deterministic Commit loot pattern,
/// and repeatable determinism across isolated runs.
/// </summary>
public sealed class InventoryEndToEndContractAcceptanceTests
{
    private static readonly ItemId HerbId = new(1001);
    private static readonly ItemId GemId = new(2001);
    private static readonly ItemId SwordId = new(3001);

    [Fact]
    public void EndToEnd_CustomDomainItems_AllPrimitivesCatalogAndEvents_ReplayDeterministically()
    {
        var runA = ExecuteCustomDomainScenario();
        var runB = ExecuteCustomDomainScenario();

        // Identical inputs across isolated runs produce 100% identical final layouts and event timelines.
        Assert.Equal(runA.BagSignature, runB.BagSignature);
        Assert.Equal(runA.VaultSignature, runB.VaultSignature);
        Assert.Equal(runA.EventTimeline, runB.EventTimeline);

        // Sanity-check key domain invariants on the scenario outcome.
        Assert.True(runA.CatalogReport.IsValid);
        Assert.Equal(InventoryValidationStatus.Valid, runA.CatalogReport.Status);
        Assert.True(runA.UnverifiedReport.IsUnverified);
        Assert.Equal(InventoryValidationStatus.Unverified, runA.UnverifiedReport.Status);

        // Total conservation across hero bag + vault:
        // Herbs: +8 (Add) + 3 (Batch) - 2 (Remove) = 9
        // Fire Gems: +4 (Add) + 2 (Batch) = 6; Ice Gems: +3 (Batch) = 3 -> total GemId = 9
        // Swords: 2 distinct instances (swordAlpha + swordBeta) - 0 removed = 2
        Assert.Equal(9, runA.TotalHerbs);
        Assert.Equal(9, runA.TotalGems);
        Assert.Equal(2, runA.TotalSwords);
        Assert.NotEmpty(runA.EventTimeline);
    }

    [Fact]
    public void EndToEnd_LootTablePlaceholderPreviewBeforeDeterministicRollAndCommit()
    {
        var herbProto = new FlyweightConsumableItem(HerbId, maxStack: 5, displayName: "HealingHerb");
        var bag = ItemContainer.CreateBounded(ContainerId.Parse("Hero.Bag"), capacity: 3);

        // Occupy slot 0 with 3 herbs (headroom 2) and slot 1 with 1 existing unique sword -> only 1 empty slot left.
        var existingSword = new UniqueEquipmentInstance(SwordId, serialNumber: 1, bonusAttack: 10);
        Assert.True(bag.TryAdd(herbProto, 3, out _));
        Assert.True(bag.TryAdd(existingSword, 1, out _));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        // Loot table wants to award: 2 herbs (fits into slot 0 headroom) + 2 rolled unique swords (needs 2 empty slots).
        var rng = new DeterministicRollGenerator(seed: 1995);
        InventoryItemStack[] placeholders =
        [
            new(herbProto, 2),
            new(new LootPlaceholderItem(SwordId), 1),
            new(new LootPlaceholderItem(SwordId), 1),
        ];

        // 1. Insufficient capacity: Preview rejects cleanly with ZERO RNG consumption and ZERO events.
        Assert.False(bag.TryAdd(placeholders, out var previewFail, InventoryExecutionMode.Preview));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, previewFail.FailureReason);
        Assert.Equal(2, previewFail.FailedEntryIndex);
        Assert.Equal(0, rng.RollCount);
        Assert.Empty(events);

        // 2. Free slot 1 by moving existingSword to vault -> now 2 empty slots available.
        var vault = ItemContainer.CreateUnbounded(ContainerId.Parse("Town.Vault"));
        Assert.True(bag.TryTransfer(vault, existingSword, out _));
        events.Clear();

        // Preview passes -> still zero RNG consumption and zero events.
        Assert.True(bag.TryAdd(placeholders, out var previewOk, InventoryExecutionMode.Preview));
        Assert.Equal(InventoryExecutionMode.Preview, previewOk.ExecutionMode);
        Assert.Equal(0, rng.RollCount);
        Assert.Empty(events);

        // 3. Stale preview protection: another mutation takes a slot before Commit -> Commit re-validates and rejects.
        var blocker = new UniqueEquipmentInstance(SwordId, serialNumber: 2, bonusAttack: 5);
        Assert.True(bag.TryAdd(blocker, 1, out _));
        events.Clear();

        var rolledBeforeStale = new InventoryItemStack[]
        {
            new(herbProto, 2),
            new(new UniqueEquipmentInstance(SwordId, serialNumber: 10, bonusAttack: rng.NextBonusAttack()), 1),
            new(new UniqueEquipmentInstance(SwordId, serialNumber: 11, bonusAttack: rng.NextBonusAttack()), 1),
        };
        Assert.False(bag.TryAdd(rolledBeforeStale, out var staleCommitFail, InventoryExecutionMode.Commit));
        Assert.Equal(InventoryFailureReason.InsufficientCapacity, staleCommitFail.FailureReason);
        Assert.Empty(events);

        // 4. Clean deterministic replay of Preview -> Roll -> Commit across two fresh bags with identical seed.
        var outcome1 = ExecuteDeterministicLootGrant(seed: 2026);
        var outcome2 = ExecuteDeterministicLootGrant(seed: 2026);

        Assert.Equal(outcome1.RolledBonuses, outcome2.RolledBonuses);
        Assert.Equal(outcome1.SlotSignature, outcome2.SlotSignature);
        Assert.Equal(outcome1.EventCount, outcome2.EventCount);
        Assert.Equal(1, outcome1.EventCount);
    }

    [Fact]
    public void EndToEnd_IndependentContainersAndCatalogs_NeverInterfereWithEachOther()
    {
        var bag1 = ItemContainer.CreateBounded(ContainerId.Parse("Player1.Bag"), capacity: 4);
        var bag2 = ItemContainer.CreateBounded(ContainerId.Parse("Player2.Bag"), capacity: 4);
        var herb = new FlyweightConsumableItem(HerbId, maxStack: 5, displayName: "Herb");

        var events1 = new List<InventoryChangedEvent>();
        var events2 = new List<InventoryChangedEvent>();
        using var sub1 = bag1.Subscribe(events1.Add);
        using var sub2 = bag2.Subscribe(events2.Add);

        Assert.True(bag1.TryAdd(herb, 4, out _));
        Assert.Single(events1);
        Assert.Empty(events2);

        Assert.True(bag2.TryAdd(herb, 2, out _));
        Assert.Single(events1);
        Assert.Single(events2);
        Assert.Equal(4, bag1.GetTotalCount(HerbId));
        Assert.Equal(2, bag2.GetTotalCount(HerbId));
    }

    private static ScenarioOutcome ExecuteCustomDomainScenario()
    {
        // Step 1: Decoupled catalog creation & static validation (zero coupling to ItemContainer)
        var descriptors = new[]
        {
            new ItemCatalogEntryDescriptor(HerbId.Value, maxStack: 5, requiresUniqueIdentity: false, categories: ["Consumable", "Medicine"]),
            new ItemCatalogEntryDescriptor(GemId.Value, maxStack: 5, requiresUniqueIdentity: false, categories: ["Material", "Gem"]),
            new ItemCatalogEntryDescriptor(SwordId.Value, maxStack: 1, requiresUniqueIdentity: true, categories: ["Equipment", "Weapon"]),
        };

        Assert.True(InMemoryItemCatalog.TryCreate(descriptors, out var catalog, out var catalogReport));
        Assert.NotNull(catalog);
        Assert.True(catalogReport.IsValid);
        Assert.Single(catalog!.GetByCategory(ItemCategory.Parse("weapon"))); // case-insensitive

        var externalRefReport = InventoryCatalogValidator.Validate(descriptors, [HerbId, GemId, SwordId]);
        var unverifiedReport = InventoryCatalogValidator.ValidateReferences([HerbId], catalog: null);

        // Step 2: External custom IInventoryItem instances (zero library changes)
        var herb = new FlyweightConsumableItem(HerbId, maxStack: 5, displayName: "Healing Herb");
        var fireGemA = new EnchantedGemItem(GemId, maxStack: 5, element: "Fire", tier: 1);
        var fireGemB = new EnchantedGemItem(GemId, maxStack: 5, element: "Fire", tier: 1);
        var iceGem = new EnchantedGemItem(GemId, maxStack: 5, element: "Ice", tier: 1);
        var swordAlpha = new UniqueEquipmentInstance(SwordId, serialNumber: 101, bonusAttack: 18);
        var swordBeta = new UniqueEquipmentInstance(SwordId, serialNumber: 102, bonusAttack: 24);

        var bag = ItemContainer.CreateBounded(ContainerId.Parse("Hero.Bag"), capacity: 8);
        var vault = ItemContainer.CreateUnbounded(ContainerId.Parse("Inn.Vault"));

        var timeline = new List<string>();
        using var bagSub = bag.Subscribe(e => timeline.Add(FormatEvent(e)));
        using var vaultSub = vault.Subscribe(e => timeline.Add(FormatEvent(e)));

        // Primitive 1a: Single TryAdd (flyweight herb across 2 slots + fire gem + two distinct weapons with same ItemId)
        Assert.True(bag.TryAdd(herb, 8, out _));            // slot 0: herb x5, slot 1: herb x3
        Assert.True(bag.TryAdd(fireGemA, 4, out _));        // slot 2: FireGem x4
        Assert.True(bag.TryAdd(swordAlpha, 1, out _));      // slot 3: swordAlpha
        Assert.True(bag.TryAdd(swordBeta, 1, out _));       // slot 4: swordBeta
        // Duplicate non-stackable reference rejected with zero events
        Assert.False(bag.TryAdd(swordAlpha, 1, out var dupRef));
        Assert.Equal(InventoryFailureReason.DuplicateInstanceReference, dupRef.FailureReason);

        // Primitive 1b: Batch TryAdd with compatible fireGemB (merges with fireGemA!) and incompatible iceGem (separate slot)
        Assert.True(bag.TryAdd(
            [
                new InventoryItemStack(herb, 3),       // fills slot 1 (+2 -> 5), spills slot 5 (+1)
                new InventoryItemStack(fireGemB, 2),   // fills slot 2 (+1 -> 5), spills slot 6 (+1)
                new InventoryItemStack(iceGem, 3),     // cannot stack with FireGem -> slot 7 (+3)
            ],
            out _));

        // Primitive 2: TryRemove by ItemId (drains trailing herb stack slot 5 then slot 1)
        Assert.True(bag.TryRemove(HerbId, 2, out _));

        // Primitive 3: TryMoveOrSwap (swap FireGem at slot 6 with IceGem at slot 7 -> incompatible, swaps instead of merging!)
        Assert.True(bag.TryMoveOrSwap(6, 7, out _));
        Assert.Equal("Ice", ((EnchantedGemItem)bag.GetSlot(6)!.Value.Item).Element);
        Assert.Equal("Fire", ((EnchantedGemItem)bag.GetSlot(7)!.Value.Item).Element);

        // Primitive 4: TrySplit (split 2 herbs from slot 0 into lowest empty slot 5)
        Assert.True(bag.TrySplit(0, 2, out _));

        // Primitive 5: Cross-container TryTransfer (AllOrNothing by ItemId, AllowPartial by slot, and unique reference transfer)
        Assert.True(bag.TryTransfer(vault, HerbId, 4, out _));
        Assert.True(bag.TryTransfer(vault, swordAlpha, out _));
        Assert.True(bag.TryTransfer(vault, sourceSlotIndex: 2, count: 10, out var partialGemTransfer, partialMode: InventoryPartialMode.AllowPartial));
        Assert.Equal(5, partialGemTransfer.AppliedQuantity);

        // Explicit TryCompact with mergeCompatibleStacks: true
        Assert.True(bag.TryCompact(out _, mergeCompatibleStacks: true));

        var bagSig = FormatContainerState(bag);
        var vaultSig = FormatContainerState(vault);

        return new ScenarioOutcome(
            externalRefReport,
            unverifiedReport,
            bagSig,
            vaultSig,
            timeline,
            bag.GetTotalCount(HerbId) + vault.GetTotalCount(HerbId),
            bag.GetTotalCount(GemId) + vault.GetTotalCount(GemId),
            bag.GetTotalCount(SwordId) + vault.GetTotalCount(SwordId));
    }

    private static LootGrantOutcome ExecuteDeterministicLootGrant(int seed)
    {
        var bag = ItemContainer.CreateBounded(ContainerId.Parse("LootBag"), capacity: 4);
        var herbProto = new FlyweightConsumableItem(HerbId, maxStack: 5, displayName: "Herb");
        Assert.True(bag.TryAdd(herbProto, 3, out _));

        var events = new List<InventoryChangedEvent>();
        using var sub = bag.Subscribe(events.Add);

        var rng = new DeterministicRollGenerator(seed);
        InventoryItemStack[] placeholders =
        [
            new(herbProto, 4),
            new(new LootPlaceholderItem(SwordId), 1),
            new(new LootPlaceholderItem(SwordId), 1),
        ];

        Assert.True(bag.TryAdd(placeholders, out _, InventoryExecutionMode.Preview));
        Assert.Equal(0, rng.RollCount);
        Assert.Empty(events);

        var sword1 = new UniqueEquipmentInstance(SwordId, serialNumber: 1, bonusAttack: rng.NextBonusAttack());
        var sword2 = new UniqueEquipmentInstance(SwordId, serialNumber: 2, bonusAttack: rng.NextBonusAttack());
        InventoryItemStack[] realLoot =
        [
            new(herbProto, 4),
            new(sword1, 1),
            new(sword2, 1),
        ];

        Assert.True(bag.TryAdd(realLoot, out var commitRes, InventoryExecutionMode.Commit));
        Assert.Equal(3, commitRes.RequestedEntryCount);
        Assert.Equal(6, commitRes.AppliedQuantity);

        return new LootGrantOutcome(
            [sword1.BonusAttack, sword2.BonusAttack],
            FormatContainerState(bag),
            events.Count);
    }

    private static string FormatEvent(InventoryChangedEvent evt)
    {
        var deltas = string.Join(
            ",",
            evt.SlotDeltas.Select(d =>
                $"{d.SlotIndex}:{FormatStack(d.Before)}->{FormatStack(d.After)}"));
        return $"{evt.ContainerId.Value}|{evt.OperationKind}|[{deltas}]";
    }

    private static string FormatContainerState(ItemContainer container)
        => string.Join(
            ";",
            container.GetOccupiedSlots().Select(e => $"{e.SlotIndex}:{FormatStack(e.Stack)}"));

    private static string FormatStack(InventoryItemStack? stack)
    {
        if (!stack.HasValue)
        {
            return "_";
        }

        var item = stack.Value.Item;
        string tag = item switch
        {
            EnchantedGemItem g => $"Gem({g.Element}/T{g.Tier})",
            UniqueEquipmentInstance u => $"Weapon(#{u.SerialNumber}/+{u.BonusAttack})",
            FlyweightConsumableItem f => $"Consumable({f.DisplayName})",
            _ => item.ItemId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        return $"{tag}x{stack.Value.Count}";
    }

    private sealed record ScenarioOutcome(
        InventoryValidationReport CatalogReport,
        InventoryValidationReport UnverifiedReport,
        string BagSignature,
        string VaultSignature,
        IReadOnlyList<string> EventTimeline,
        int TotalHerbs,
        int TotalGems,
        int TotalSwords);

    private sealed record LootGrantOutcome(
        int[] RolledBonuses,
        string SlotSignature,
        int EventCount);

    private sealed class FlyweightConsumableItem : IInventoryItem
    {
        public FlyweightConsumableItem(ItemId itemId, int maxStack, string displayName)
        {
            ItemId = itemId;
            MaxStack = maxStack;
            DisplayName = displayName;
        }

        public ItemId ItemId { get; }
        public int MaxStack { get; }
        public string DisplayName { get; }

        public bool CanStackWith(IInventoryItem other)
            => other is FlyweightConsumableItem otherConsumable
                && otherConsumable.ItemId == ItemId
                && otherConsumable.MaxStack == MaxStack;
    }

    private sealed class EnchantedGemItem : IInventoryItem
    {
        public EnchantedGemItem(ItemId itemId, int maxStack, string element, int tier)
        {
            ItemId = itemId;
            MaxStack = maxStack;
            Element = element;
            Tier = tier;
        }

        public ItemId ItemId { get; }
        public int MaxStack { get; }
        public string Element { get; }
        public int Tier { get; }

        public bool CanStackWith(IInventoryItem other)
            => other is EnchantedGemItem otherGem
                && otherGem.ItemId == ItemId
                && otherGem.Tier == Tier
                && string.Equals(otherGem.Element, Element, StringComparison.Ordinal);
    }

    private sealed class UniqueEquipmentInstance : IInventoryItem
    {
        public UniqueEquipmentInstance(ItemId itemId, int serialNumber, int bonusAttack)
        {
            ItemId = itemId;
            SerialNumber = serialNumber;
            BonusAttack = bonusAttack;
        }

        public ItemId ItemId { get; }
        public int MaxStack => 1;
        public int SerialNumber { get; }
        public int BonusAttack { get; }

        public bool CanStackWith(IInventoryItem other) => false;
    }

    private sealed class LootPlaceholderItem : IInventoryItem
    {
        public LootPlaceholderItem(ItemId itemId)
        {
            ItemId = itemId;
        }

        public ItemId ItemId { get; }
        public int MaxStack => 1;

        public bool CanStackWith(IInventoryItem other) => false;
    }

    private sealed class DeterministicRollGenerator
    {
        private uint _state;

        public DeterministicRollGenerator(int seed)
        {
            _state = unchecked((uint)seed);
        }

        public int RollCount { get; private set; }

        public int NextBonusAttack()
        {
            RollCount++;
            _state = unchecked(_state * 1664525u + 1013904223u);
            return (int)(_state % 50u) + 1;
        }
    }
}