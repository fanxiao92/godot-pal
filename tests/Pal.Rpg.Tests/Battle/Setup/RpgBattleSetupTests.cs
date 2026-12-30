using System.Reflection;
using Pal.Gameplay.GAS;
using Pal.Gameplay.Inventory;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Gameplay.TableData.Generated.rpg;
using Pal.Rpg.Battle.Setup;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Setup;

public sealed class RpgBattleSetupTests
{
    [Fact]
    public void PureMemoryConstruction_ValidSetup_FreezesInputsPreservesEffectiveLevelAndValidatesClean()
    {
        AbilitySystemDefinition gasDef = CreateBasicGasDefinition();
        var liveGas = new AbilitySystem("hero_xiaoyao", gasDef);
        liveGas.Attributes.SetBaseValue("HP", 180);
        GasRuntimeStateSnapshot frozenSnapshot = liveGas.ExportState();

        // Mutating the live AbilitySystem after exporting must not affect the frozen snapshot
        liveGas.Attributes.SetBaseValue("HP", 1);

        var partyList = new List<BattlePartyMemberSetup>
        {
            new("hero_xiaoyao", "unit.xiaoyao.name", FormationSlot: 0, gasDef, frozenSnapshot),
        };
        var itemList = new List<BattleItemStockEntry>
        {
            new("item_healing_herb", Quantity: 4, IsBattleUsable: true, UseEffectId: "effect_heal_pulse"),
        };
        var ruleTagList = new List<string> { "Battle.Rule.BossEncounter" };
        BattleEncounterSpec encounter = CreatePureMemoryEncounter(effectiveLevelOverride: 17, canEscape: true);

        var setup = new RpgBattleSetup(
            partyList,
            itemList,
            encounter,
            battleSeed: 0xDEADBEEFCAFE1234UL,
            additionalBattlefieldRuleTags: ruleTagList);

        // Mutate caller collections after constructing RpgBattleSetup
        partyList.Clear();
        itemList.Clear();
        ruleTagList.Clear();

        Assert.Single(setup.PartyMembers);
        Assert.Equal("hero_xiaoyao", setup.PartyMembers[0].UnitId);
        Assert.Equal("unit.xiaoyao.name", setup.PartyMembers[0].DisplayNameKey);
        Assert.Equal(0, setup.PartyMembers[0].FormationSlot);
        Assert.Equal(180, setup.PartyMembers[0].GasRuntimeStateSnapshot!.AttributeBaseValues[0].BaseValue);

        Assert.Single(setup.ItemStock);
        Assert.Equal(new BattleItemStockEntry("item_healing_herb", 4, true, "effect_heal_pulse"), setup.ItemStock[0]);

        Assert.Single(setup.AdditionalBattlefieldRuleTags);
        Assert.Equal("Battle.Rule.BossEncounter", setup.AdditionalBattlefieldRuleTags[0]);

        Assert.Equal(0xDEADBEEFCAFE1234UL, setup.BattleSeed);
        Assert.Same(encounter, setup.Encounter);
        Assert.Equal(17, setup.Encounter!.Waves[0].Enemies[0].EffectiveLevel);

        Assert.Throws<NotSupportedException>(() => ((IList<BattlePartyMemberSetup>)setup.PartyMembers).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<BattleItemStockEntry>)setup.ItemStock).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)setup.AdditionalBattlefieldRuleTags).Clear());

        Assert.Empty(setup.Validate());
    }

    [Fact]
    public void FreezeFromContainer_WithTableDatabase_FiltersNonBattleItemsAggregatesStacksAndIsolatesPostFreezeMutations()
    {
        TableDatabase db = LoadCommittedTableDatabase();
        var container = ItemContainer.CreateBounded(new ContainerId("bag_party"), capacity: 8);

        var herbId = new ItemId(101);
        var elixirId = new ItemId(102);
        var venomSacId = new ItemId(103);
        var questEmblemId = new ItemId(104);

        var herbItem = new SimpleInventoryItem(herbId, maxStack: 5);
        var elixirItem = new SimpleInventoryItem(elixirId, maxStack: 50);
        var venomSacItem = new SimpleInventoryItem(venomSacId, maxStack: 99);
        var questEmblemItem = new SimpleInventoryItem(questEmblemId, maxStack: 1);

        // Add herbs across two separate slots (5 + 3 = 8), plus battle elixir, tradeable material, and quest item
        Assert.True(container.TryAdd(herbItem, 5, out _, targetSlotIndex: 0));
        Assert.True(container.TryAdd(venomSacItem, 12, out _, targetSlotIndex: 1));
        Assert.True(container.TryAdd(herbItem, 3, out _, targetSlotIndex: 2));
        Assert.True(container.TryAdd(questEmblemItem, 1, out _, targetSlotIndex: 3));
        Assert.True(container.TryAdd(elixirItem, 2, out _, targetSlotIndex: 4));

        var idMap = new Dictionary<ItemId, string>
        {
            [herbId] = "item_healing_herb",
            [elixirId] = "item_focus_elixir",
            [venomSacId] = "item_venom_sac",
            [questEmblemId] = "item_bandit_emblem",
        };

        IReadOnlyList<BattleItemStockEntry> frozenItems = BattleItemStockEntry.FreezeFromContainer(container, idMap, db);

        AbilitySystemDefinition gasDef = CreateBasicGasDefinition();
        var setup = new RpgBattleSetup(
            [new BattlePartyMemberSetup("hero_1", "hero.1.name", 0, gasDef, GasRuntimeStateSnapshot.Empty)],
            frozenItems,
            db.ToBattleEncounterSpec("encounter_forest_ambush"),
            battleSeed: 42UL);

        // Mutate original ItemContainer aggressively after freezing
        Assert.True(container.TryRemove(herbId, 8, out _));
        Assert.True(container.TryRemove(elixirId, 2, out _));
        Assert.True(container.TryAdd(elixirItem, 40, out _));

        Assert.Equal(
            [
                new BattleItemStockEntry("item_healing_herb", 8, IsBattleUsable: true, UseEffectId: "effect_heal_pulse"),
                new BattleItemStockEntry("item_focus_elixir", 2, IsBattleUsable: true, UseEffectId: "effect_battle_focus"),
            ],
            setup.ItemStock);
        Assert.Empty(setup.Validate());
    }

    [Fact]
    public void FreezeFromInventoryStacks_WithInMemorySpecDictionary_WorksWithoutTableDatabase()
    {
        var category = new ItemCategorySpec("consumable", "cat.consumable", DefaultMaxStack: 99);
        var potionSpec = new ItemSpec(
            "item_potion",
            "item.potion.name",
            "item.potion.desc",
            "consumable",
            category,
            ItemRarity.Common,
            ItemFlags.Consumable | ItemFlags.BattleUsable,
            MaxStack: 99,
            BuyPrice: 10,
            SellPrice: 5,
            IconPath: "icons/potion.tres",
            IconResPath: "res://icons/potion.tres",
            UseEffectId: "effect_heal");
        var keySpec = new ItemSpec(
            "item_key",
            "item.key.name",
            "item.key.desc",
            "consumable",
            category,
            ItemRarity.Rare,
            ItemFlags.QuestItem,
            MaxStack: 1,
            BuyPrice: 0,
            SellPrice: 0,
            IconPath: "icons/key.tres",
            IconResPath: "res://icons/key.tres",
            UseEffectId: null);

        var specs = new Dictionary<string, ItemSpec>(StringComparer.Ordinal)
        {
            [potionSpec.Id] = potionSpec,
            [keySpec.Id] = keySpec,
        };

        var potionId = new ItemId(1);
        var keyId = new ItemId(2);
        IReadOnlyList<InventoryItemStack> stacks =
        [
            new InventoryItemStack(new SimpleInventoryItem(potionId, 99), 3),
            new InventoryItemStack(new SimpleInventoryItem(keyId, 1), 1),
            new InventoryItemStack(new SimpleInventoryItem(potionId, 99), 4),
        ];

        IReadOnlyList<BattleItemStockEntry> frozen = BattleItemStockEntry.FreezeFromInventoryStacks(
            stacks,
            id => id == potionId ? "item_potion" : id == keyId ? "item_key" : null,
            specs);

        Assert.Equal(
            [new BattleItemStockEntry("item_potion", 7, IsBattleUsable: true, UseEffectId: "effect_heal")],
            frozen);
    }

    [Fact]
    public void FreezeFromInventoryStacks_UnknownItemOrInvalidStack_FailsClosed()
    {
        var emptySpecs = new Dictionary<string, ItemSpec>(StringComparer.Ordinal);
        var knownId = new ItemId(7);

        Assert.Throws<ArgumentException>(() =>
            BattleItemStockEntry.FreezeFromInventoryStacks([default], _ => "item_x", emptySpecs));

        Assert.Throws<KeyNotFoundException>(() =>
            BattleItemStockEntry.FreezeFromInventoryStacks(
                [new InventoryItemStack(new SimpleInventoryItem(knownId, 10), 2)],
                _ => "item_missing",
                emptySpecs));
    }

    [Fact]
    public void BattleSetupTypes_NeverHoldLiveAbilitySystemOrItemContainerAndExposeNoMutableCollections()
    {
        Type[] setupTypes =
        [
            typeof(RpgBattleSetup),
            typeof(BattlePartyMemberSetup),
            typeof(BattleItemStockEntry),
            typeof(BattleScriptDescriptor),
            typeof(BattleScriptCommandUsage),
            typeof(BattleSetupError),
        ];

        foreach (Type type in setupTypes)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                AssertNoLiveRuntimeReference(field.FieldType, $"{type.Name}.{field.Name}");
            }

            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                AssertNoLiveRuntimeReference(prop.PropertyType, $"{type.Name}.{prop.Name}");
                AssertNoMutableCollection(prop.PropertyType, $"{type.Name}.{prop.Name}");
            }
        }
    }

    private static void AssertNoLiveRuntimeReference(Type type, string memberPath)
    {
        Assert.False(type == typeof(AbilitySystem), $"{memberPath} must never hold a live AbilitySystem reference.");
        Assert.False(type == typeof(ItemContainer), $"{memberPath} must never hold a live ItemContainer reference.");

        if (type.IsGenericType)
        {
            foreach (Type arg in type.GetGenericArguments())
            {
                AssertNoLiveRuntimeReference(arg, memberPath);
            }
        }
    }

    private static void AssertNoMutableCollection(Type type, string memberPath)
    {
        if (type.IsGenericType)
        {
            Type genericDef = type.GetGenericTypeDefinition();
            Assert.False(genericDef == typeof(List<>), $"{memberPath} must not expose mutable List<T>.");
            Assert.False(genericDef == typeof(Dictionary<,>), $"{memberPath} must not expose mutable Dictionary<K,V>.");
            Assert.False(genericDef == typeof(HashSet<>), $"{memberPath} must not expose mutable HashSet<T>.");
        }
    }

    private static AbilitySystemDefinition CreateBasicGasDefinition()
    {
        var attributes = new AttributeSetDefinition(
            [
                new AttributeDefinition("HP", defaultBaseValue: 100),
                new AttributeDefinition("MP", defaultBaseValue: 50),
            ]);
        return new AbilitySystemDefinition(attributes);
    }

    private static BattleEncounterSpec CreatePureMemoryEncounter(int effectiveLevelOverride, bool canEscape)
    {
        var aiPolicy = new AiPolicySpec("ai_basic", "ai.basic.name", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        var enemy = new BattleEnemySpec(
            "enemy_wolf",
            "enemy.wolf.name",
            EnemyRank.Normal,
            level: 3,
            attributeSetId: "default",
            maxHp: 90,
            maxMp: 0,
            atk: 14,
            def: 6,
            spd: 11,
            expReward: 25,
            goldReward: 10,
            abilityIds: [],
            lootPool: null,
            hitCueId: null,
            spriteResPath: "res://enemies/wolf.tres",
            portraitResPath: "res://portraits/wolf.tres",
            defaultAiPolicy: aiPolicy);

        var wave = new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, effectiveLevelOverride, aiPolicy)]);
        return new BattleEncounterSpec(
            "enc_wolf_pack",
            "enc.wolf.name",
            "enc.wolf.desc",
            canEscape: canEscape,
            recommendedLevel: 3,
            backdropResPath: "res://backdrops/forest.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: [],
            waves: [wave]);
    }

    private static TableDatabase LoadCommittedTableDatabase()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "tabledata", "output", "json");
            try
            {
                return TableDataLoader.LoadFromDirectory(candidate);
            }
            catch (TableDataLoadException)
            {
                dir = Path.GetDirectoryName(dir);
            }
        }

        throw new InvalidOperationException("Unable to locate committed tabledata/output/json directory.");
    }
}