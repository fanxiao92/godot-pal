using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.rpg;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class EquipmentTableTests
{
    private const string TextsJson = """
    [
      {"key":"cat.head.name","zh_cn":"头戴装备"},
      {"key":"cat.hand.name","zh_cn":"手持装备"},
      {"key":"cat.herb.name","zh_cn":"草药"},
      {"key":"item.sword.name","zh_cn":"测试剑"},
      {"key":"item.sword.desc","zh_cn":"测试剑描述"},
      {"key":"item.herb.name","zh_cn":"测试草药"},
      {"key":"item.herb.desc","zh_cn":"测试草药描述"},
      {"key":"attr.atk.name","zh_cn":"攻击力"},
      {"key":"eff.inf.name","zh_cn":"永久攻击加持"},
      {"key":"eff.inst.name","zh_cn":"瞬时效果"},
      {"key":"eff.dur.name","zh_cn":"持续效果"},
      {"key":"ab.x.name","zh_cn":"测试能力"},
      {"key":"ab.x.desc","zh_cn":"测试能力描述"},
      {"key":"char.hero_a.name","zh_cn":"测试主角"}
    ]
    """;

    private const string CharacterGrowthJson = """
    [
      {"character_id":"hero_a","character_name_key":"char.hero_a.name","level":1,"exp_to_next":0,"max_hp":100,"max_mp":50,"attack":10,"magic_power":10,"defense":10,"dexterity":10,"flee_rate":10,"unlock_ability_ids":[]}
    ]
    """;

    private const string AttributesJson = """
    [
      {"id":"ATK","name_key":"attr.atk.name","default_base_value":20,"min_value":0,"max_value":9999,"max_attribute_id":null,"clamp_base_value":false,"icon_path":"icons/placeholder_attr.tres"}
    ]
    """;

    private const string ItemCategoriesJson = """
    [
      {"id":"equip_head","name_key":"cat.head.name","default_max_stack":1},
      {"id":"equip_hand","name_key":"cat.hand.name","default_max_stack":1},
      {"id":"consumable_herb","name_key":"cat.herb.name","default_max_stack":99}
    ]
    """;

    private const string ItemsJson = """
    [
      {"id":"item_test_sword","name_key":"item.sword.name","desc_key":"item.sword.desc","category_id":"equip_hand","rarity":2,"flags":2,"max_stack":1,"buy_price":100,"sell_price":50,"icon_path":"icons/placeholder_firebolt.tres","use_effect_id":null},
      {"id":"item_test_herb","name_key":"item.herb.name","desc_key":"item.herb.desc","category_id":"consumable_herb","rarity":1,"flags":1,"max_stack":99,"buy_price":10,"sell_price":5,"icon_path":"icons/placeholder_herb.tres","use_effect_id":null}
    ]
    """;

    private const string EffectsJson = """
    [
      {"id":"eff_infinite","name_key":"eff.inf.name","duration_policy":2,"duration_steps":null,"effect_tags":[],"application_query":null,"instant_changes":[],"modifiers":[{"attribute_id":"ATK","operation":0,"magnitude":{"$type":"ConstantMagnitude","value":10},"priority":0}],"granted_tags":[],"immunity_query":null,"periodic":null,"remove_effects_query":null,"stacking_policy":0,"max_stacks":null,"cue_id":null,"icon_path":"icons/placeholder_buff.tres"},
      {"id":"eff_instant","name_key":"eff.inst.name","duration_policy":0,"duration_steps":null,"effect_tags":[],"application_query":null,"instant_changes":[{"attribute_id":"ATK","operation":0,"magnitude":{"$type":"ConstantMagnitude","value":5}}],"modifiers":[],"granted_tags":[],"immunity_query":null,"periodic":null,"remove_effects_query":null,"stacking_policy":0,"max_stacks":null,"cue_id":null,"icon_path":"icons/placeholder_buff.tres"},
      {"id":"eff_duration","name_key":"eff.dur.name","duration_policy":1,"duration_steps":3,"effect_tags":[],"application_query":null,"instant_changes":[],"modifiers":[{"attribute_id":"ATK","operation":0,"magnitude":{"$type":"ConstantMagnitude","value":5},"priority":0}],"granted_tags":[],"immunity_query":null,"periodic":null,"remove_effects_query":null,"stacking_policy":0,"max_stacks":null,"cue_id":null,"icon_path":"icons/placeholder_buff.tres"}
    ]
    """;

    private const string AbilitiesJson = """
    [
      {"id":"ab_x","name_key":"ab.x.name","desc_key":"ab.x.desc","icon_path":"icons/placeholder_heal.tres","cast_cue_id":null,"flags":2,"activation_match_mode":0,"required_tags":[],"blocked_tags":[],"cost_attribute_id":null,"cost_amount":0,"cooldown_effect_id":null,"self_effect_ids":[],"target_effect_ids":[]}
    ]
    """;

    [Fact]
    public void ToEquipmentCatalog_CommittedOutputJson_CoversAllSixSlotsAndDemoScenarios()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        GasCatalogSpec gas = db.ToGasSpec();
        EquipmentCatalogSpec catalog = db.ToEquipmentCatalog();

        Assert.Equal(8, catalog.Equipments.Count);
        Assert.Equal(8, catalog.OrderedEquipments.Count);
        Assert.Equal(db.Equipments.Count, catalog.Equipments.Count);

        // 1. All 6 canonical slots covered and every slot display key resolves in l10n.TbText
        foreach (EquipSlot slot in Enum.GetValues<EquipSlot>())
        {
            IReadOnlyList<EquipmentSpec> inSlot = catalog.GetEquipmentsBySlot(slot);
            Assert.NotEmpty(inSlot);
            string slotName = db.ResolveText(EquipmentSlotCategoryMap.GetSlotDisplayNameKey(slot), TableDatabase.DefaultLanguage);
            Assert.False(string.IsNullOrWhiteSpace(slotName));
        }

        // 2. Dual-equipment same-ability pair in different slots (Hand + Wear both grant ability_ward_aura)
        EquipmentSpec sword = catalog.GetEquipment("equip_hand_iron_sword");
        EquipmentSpec pendant = catalog.GetEquipment("equip_wear_ward_pendant");
        Assert.Equal(EquipSlot.Hand, sword.EquipSlot);
        Assert.Equal(EquipSlot.Wear, pendant.EquipSlot);
        Assert.Contains("ability_ward_aura", sword.AbilityIds);
        Assert.Contains("ability_ward_aura", pendant.AbilityIds);

        // 3. MaxHP-boosting armor for dynamic MaxHP save/restore verification
        EquipmentSpec vitalArmor = db.GetEquipment("equip_body_vital_armor");
        Assert.Equal(EquipSlot.Body, vitalArmor.EquipSlot);
        EffectDefinition vitalArmorEffect = gas.Registry.GetEffect(vitalArmor.EffectIds[0]);
        Assert.Equal(EffectDurationType.Infinite, vitalArmorEffect.DurationType);
        Assert.Contains(vitalArmorEffect.Modifiers, m => m.AttributeId == "MaxHP" && m.Operation == AttributeModifierOp.Add);

        // 4. Character-restricted and min_level-restricted equipment
        EquipmentSpec spiritStaff = catalog.GetEquipment("equip_hand_spirit_staff");
        Assert.Equal(["hero_linger"], spiritStaff.AllowedCharacterIds.ToArray());
        Assert.Equal(3, spiritStaff.MinLevel);

        EquipmentSpec windBoots = catalog.GetEquipment("equip_feet_wind_boots");
        Assert.Empty(windBoots.AllowedCharacterIds);
        Assert.Equal(2, windBoots.MinLevel);

        // 5. Stackable equipment (MaxStack > 1)
        EquipmentSpec luckyCharm = catalog.GetEquipment("equip_wear_lucky_charm");
        Assert.Equal(EquipSlot.Wear, luckyCharm.EquipSlot);
        Assert.True(luckyCharm.Item.MaxStack > 1);

        // 6. All equipment display texts, effects (Infinite), abilities, and allowed_character_ids resolve cleanly
        foreach (EquipmentSpec equip in catalog.OrderedEquipments)
        {
            Assert.False(string.IsNullOrWhiteSpace(db.ResolveText(equip.Item.NameKey, TableDatabase.DefaultLanguage)));
            Assert.False(string.IsNullOrWhiteSpace(db.ResolveText(equip.Item.DescKey, TableDatabase.DefaultLanguage)));
            Assert.Equal(EquipmentSlotCategoryMap.GetExpectedCategoryId(equip.EquipSlot), equip.Item.CategoryId);
            foreach (string effId in equip.EffectIds)
            {
                Assert.Equal(EffectDurationType.Infinite, gas.Registry.GetEffect(effId).DurationType);
            }

            foreach (string abId in equip.AbilityIds)
            {
                Assert.True(gas.Registry.ContainsAbility(abId));
            }

            foreach (string charId in equip.AllowedCharacterIds)
            {
                Assert.True(db.TryGetCharacterProgressionProfile(charId, out _));
            }
        }

        // 7. Fail-closed lookup & immutability
        Assert.True(db.TryGetEquipment("equip_head_circlet", out _));
        Assert.False(db.TryGetEquipment("equip_missing", out _));
        Assert.Throws<KeyNotFoundException>(() => catalog.GetEquipment("equip_missing"));
        Assert.Throws<ArgumentException>(() => catalog.GetEquipment(" "));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, EquipmentSpec>)catalog.Equipments).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<EquipmentSpec>)catalog.OrderedEquipments).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)sword.EffectIds).Add("injected"));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)sword.AbilityIds).Add("injected"));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)sword.AllowedCharacterIds).Add("injected"));
    }

    [Theory]
    [InlineData("eff_instant")]
    [InlineData("eff_duration")]
    public void Load_EquipmentReferencingNonInfiniteEffect_FailsClosed(string badEffectId)
    {
        string equipJson = $$"""
        [
          {"item_id":"item_test_sword","equip_slot":4,"effect_ids":["{{badEffectId}}"],"ability_ids":["ab_x"],"allowed_character_ids":[],"min_level":1}
        ]
        """;

        var ex = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: equipJson));

        Assert.Contains("Infinite", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("item_test_sword", 1)] // equip_hand item placed in Head slot
    [InlineData("item_test_herb", 4)]  // consumable_herb item placed in Hand slot
    public void Load_EquipmentWithSlotCategoryMismatch_FailsClosed(string itemId, int equipSlot)
    {
        string equipJson = $$"""
        [
          {"item_id":"{{itemId}}","equip_slot":{{equipSlot}},"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":[],"min_level":1}
        ]
        """;

        var ex = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: equipJson));

        Assert.Contains("equip_slot", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_EquipmentWithInvalidReferencesOrRange_FailsClosed()
    {
        // Unresolved item_id
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: """[{"item_id":"item_missing","equip_slot":4,"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":[],"min_level":1}]"""));

        // Unresolved effect_id
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":4,"effect_ids":["eff_missing"],"ability_ids":[],"allowed_character_ids":[],"min_level":1}]"""));

        // Unresolved ability_id
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":4,"effect_ids":["eff_infinite"],"ability_ids":["ab_missing"],"allowed_character_ids":[],"min_level":1}]"""));

        // Undefined EquipSlot enum value
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":99,"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":[],"min_level":1}]"""));

        // Out-of-range min_level
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":4,"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":[],"min_level":0}]"""));
    }

    [Fact]
    public void Load_EquipmentWithUnresolvedAllowedCharacterId_FailsClosed()
    {
        // Valid allowed_character_ids referencing an existing TbCharacterGrowth character succeeds.
        TableDatabase validDb = TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            characterGrowthJson: CharacterGrowthJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":4,"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":["hero_a"],"min_level":1}]""");
        Assert.Equal(["hero_a"], validDb.GetEquipment("item_test_sword").AllowedCharacterIds.ToArray());

        // Unresolved allowed_character_ids fails closed against rpg.TbCharacterGrowth.
        var unresolvedEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            characterGrowthJson: CharacterGrowthJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":4,"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":["hero_ghost"],"min_level":1}]"""));
        Assert.Contains("allowed_character_ids", unresolvedEx.Message, StringComparison.Ordinal);
        Assert.Contains("TbCharacterGrowth", unresolvedEx.Message, StringComparison.Ordinal);

        // Unresolved allowed_character_ids also fails closed when TbCharacterGrowth is empty.
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":4,"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":["hero_a"],"min_level":1}]"""));

        // Duplicate allowed_character_ids fails closed.
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: TextsJson,
            attributesJson: AttributesJson,
            itemCategoriesJson: ItemCategoriesJson,
            itemsJson: ItemsJson,
            effectsJson: EffectsJson,
            abilitiesJson: AbilitiesJson,
            characterGrowthJson: CharacterGrowthJson,
            equipmentsJson: """[{"item_id":"item_test_sword","equip_slot":4,"effect_ids":["eff_infinite"],"ability_ids":[],"allowed_character_ids":["hero_a","hero_a"],"min_level":1}]"""));
    }
}
