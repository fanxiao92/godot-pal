using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.rpg;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class CharacterGrowthTableTests
{
    private const string MinimalTextsJson = """
    [
      {"key":"char.hero_test.name","zh_cn":"测试角色"},
      {"key":"char.hero_other.name","zh_cn":"其他角色"},
      {"key":"ability.test.name","zh_cn":"测试技能"},
      {"key":"ability.test.desc","zh_cn":"测试技能描述"}
    ]
    """;

    private const string MinimalAbilitiesJson = """
    [
      {"id":"ability_test","name_key":"ability.test.name","desc_key":"ability.test.desc","icon_path":"icons/placeholder_firebolt.tres","cast_cue_id":null,"flags":4,"activation_match_mode":0,"required_tags":[],"blocked_tags":[],"cost_attribute_id":null,"cost_amount":0,"cooldown_effect_id":null,"self_effect_ids":[],"target_effect_ids":[]}
    ]
    """;

    [Fact]
    public void GetCharacterGrowth_CommittedOutputJson_ReturnsAlignedProfilesCurvesAndUnlocks()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();

        CharacterProgressionCatalogSpec catalog = db.ToCharacterProgressionCatalog();
        Assert.Equal(["hero_linger", "hero_xiaoyao"], catalog.CharacterIds.ToArray());
        Assert.Equal(2, db.CharacterProgressionProfiles.Count);

        CharacterProgressionProfileSpec xiaoyaoProfile = catalog.GetProfile("hero_xiaoyao");
        Assert.Equal("hero_xiaoyao", xiaoyaoProfile.CharacterId);
        Assert.Equal("char.hero_xiaoyao.name", xiaoyaoProfile.NameKey);
        Assert.Equal("青衫剑客", db.ResolveText(xiaoyaoProfile.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal(5, xiaoyaoProfile.MaxLevel);
        Assert.Equal([1, 2, 3, 4, 5], xiaoyaoProfile.Levels.Select(r => r.Level).ToArray());

        CharacterGrowthSpec xiaoyaoLv1 = db.GetCharacterGrowth("hero_xiaoyao", 1);
        Assert.Equal("hero_xiaoyao", xiaoyaoLv1.CharacterId);
        Assert.Equal("char.hero_xiaoyao.name", xiaoyaoLv1.CharacterNameKey);
        Assert.Equal(1, xiaoyaoLv1.Level);
        Assert.Equal(100, xiaoyaoLv1.ExpToNext);
        Assert.Equal(120, xiaoyaoLv1.MaxHp);
        Assert.Equal(40, xiaoyaoLv1.MaxMp);
        Assert.Equal(22, xiaoyaoLv1.Attack);
        Assert.Equal(10, xiaoyaoLv1.MagicPower);
        Assert.Equal(14, xiaoyaoLv1.Defense);
        Assert.Equal(16, xiaoyaoLv1.Dexterity);
        Assert.Equal(12, xiaoyaoLv1.FleeRate);
        Assert.Equal(["ability_sword_slash"], xiaoyaoLv1.UnlockAbilityIds.ToArray());
        Assert.Equal(120.0, xiaoyaoLv1.BaseAttributes[CharacterGrowthAttributeIds.MaxHp]);
        Assert.Equal(40.0, xiaoyaoLv1.BaseAttributes[CharacterGrowthAttributeIds.MaxMp]);
        Assert.Equal(22.0, xiaoyaoLv1.BaseAttributes[CharacterGrowthAttributeIds.Attack]);
        Assert.Equal(10.0, xiaoyaoLv1.BaseAttributes[CharacterGrowthAttributeIds.MagicPower]);
        Assert.Equal(14.0, xiaoyaoLv1.BaseAttributes[CharacterGrowthAttributeIds.Defense]);
        Assert.Equal(16.0, xiaoyaoLv1.BaseAttributes[CharacterGrowthAttributeIds.Dexterity]);
        Assert.Equal(12.0, xiaoyaoLv1.BaseAttributes[CharacterGrowthAttributeIds.FleeRate]);

        CharacterGrowthSpec xiaoyaoLv5 = db.GetCharacterGrowth("hero_xiaoyao", 5);
        Assert.Equal(0, xiaoyaoLv5.ExpToNext);
        Assert.Equal(245, xiaoyaoLv5.MaxHp);
        Assert.Equal(80, xiaoyaoLv5.MaxMp);
        Assert.Equal(46, xiaoyaoLv5.Attack);
        Assert.Equal(22, xiaoyaoLv5.MagicPower);
        Assert.Equal(30, xiaoyaoLv5.Defense);
        Assert.Equal(30, xiaoyaoLv5.Dexterity);
        Assert.Equal(22, xiaoyaoLv5.FleeRate);
        Assert.Equal(["ability_firebolt"], xiaoyaoLv5.UnlockAbilityIds.ToArray());

        Assert.True(db.TryGetCharacterGrowth("hero_linger", 2, out CharacterGrowthSpec? lingerLv2));
        Assert.NotNull(lingerLv2);
        Assert.Equal(108, lingerLv2.MaxHp);
        Assert.Equal(102, lingerLv2.MaxMp);
        Assert.Equal(30, lingerLv2.MagicPower);
        Assert.Equal(["ability_firebolt"], lingerLv2.UnlockAbilityIds.ToArray());

        CharacterProgressionProfileSpec lingerProfile = db.GetCharacterProgressionProfile("hero_linger");
        Assert.Equal("灵泉术士", db.ResolveText(lingerProfile.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal(5, lingerProfile.MaxLevel);
        Assert.Equal([1, 2, 3, 4, 5], db.GetCharacterGrowthCurve("hero_linger").Select(row => row.Level).ToArray());

        // Verify all character growth attributes exist in GAS rpg_character attribute set
        GasCatalogSpec gas = db.ToGasSpec();
        var rpgAttrSet = gas.GetAttributeSet("rpg_character");
        foreach (string attrId in xiaoyaoLv1.BaseAttributes.Keys)
        {
            Assert.True(rpgAttrSet.Contains(attrId), $"Growth attribute '{attrId}' must exist in rpg_character attribute set.");
        }

        // Verify open-set item category registry + closed-set enum alias & flags via immutable TableDatabase API
        ItemSpec herb = db.GetItem("item_healing_herb");
        Assert.Equal("consumable_herb", herb.CategoryId);
        Assert.Equal("草药", db.ResolveText(herb.Category.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal(ItemRarity.Common, herb.Rarity);
        Assert.Equal(ItemFlags.Consumable | ItemFlags.Tradeable | ItemFlags.BattleUsable, herb.Flags);
        Assert.Equal(25, herb.SellPrice);
        Assert.Equal("effect_heal_pulse", herb.UseEffectId);
        Assert.True(db.TryGetItem("item_healing_herb", out _));
        Assert.False(db.TryGetItem("item_missing", out _));

        ShopSpec shop = db.GetShop(db.Shops.Keys.First());
        Assert.NotEmpty(shop.StockItemIds);
        Assert.True(db.TryGetShop(shop.Id, out _));
        Assert.False(db.TryGetShop("shop_missing", out _));

        // Verify profile & growth collections are truly immutable
        Assert.Throws<NotSupportedException>(() => ((IList<CharacterGrowthSpec>)xiaoyaoProfile.Levels).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)xiaoyaoLv1.UnlockAbilityIds).Add("injected"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, double>)xiaoyaoLv1.BaseAttributes).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)catalog.CharacterIds).Clear());
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, CharacterProgressionProfileSpec>)catalog.Profiles).Clear());
    }

    [Fact]
    public void GetCharacterGrowth_InMemoryDelegate_QueriesCompositeKeyAndFailsClosed()
    {
        const string growthJson = """
        [
          {"character_id":"hero_test","character_name_key":"char.hero_test.name","level":2,"exp_to_next":0,"max_hp":130,"max_mp":60,"attack":24,"magic_power":14,"defense":14,"dexterity":16,"flee_rate":12,"unlock_ability_ids":["ability_test"]},
          {"character_id":"hero_test","character_name_key":"char.hero_test.name","level":1,"exp_to_next":120,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]}
        ]
        """;

        TableDatabase db = TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            abilitiesJson: MinimalAbilitiesJson,
            characterGrowthJson: growthJson);

        CharacterGrowthSpec lv1 = db.GetCharacterGrowth("hero_test", 1);
        Assert.Equal(120, lv1.ExpToNext);
        Assert.Empty(lv1.UnlockAbilityIds);

        CharacterGrowthSpec lv2 = db.GetCharacterGrowth("hero_test", 2);
        Assert.Equal(130, lv2.MaxHp);
        Assert.Equal(0, lv2.ExpToNext);
        Assert.Equal(["ability_test"], lv2.UnlockAbilityIds.ToArray());

        IReadOnlyList<CharacterGrowthSpec> curve = db.GetCharacterGrowthCurve("hero_test");
        Assert.Equal([1, 2], curve.Select(r => r.Level).ToArray());

        CharacterProgressionProfileSpec profile = db.GetCharacterProgressionProfile("hero_test");
        Assert.Equal(2, profile.MaxLevel);
        Assert.Equal(lv2, profile.GetLevel(2));
        Assert.False(profile.TryGetLevel(3, out _));

        // Fail-closed lookups
        Assert.False(db.TryGetCharacterGrowth("hero_test", 99, out CharacterGrowthSpec? missing));
        Assert.Null(missing);
        Assert.False(db.TryGetCharacterGrowth("unknown_hero", 1, out _));
        Assert.False(db.TryGetCharacterProgressionProfile("unknown_hero", out _));
        Assert.Throws<KeyNotFoundException>(() => db.GetCharacterGrowth("hero_test", 99));
        Assert.Throws<KeyNotFoundException>(() => db.GetCharacterGrowth("unknown_hero", 1));
        Assert.Throws<KeyNotFoundException>(() => db.GetCharacterGrowthCurve("unknown_hero"));
        Assert.Throws<KeyNotFoundException>(() => db.GetCharacterProgressionProfile("unknown_hero"));
        Assert.Throws<ArgumentException>(() => db.GetCharacterGrowth("", 1));
        Assert.Throws<ArgumentException>(() => db.GetCharacterGrowth("   ", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => db.GetCharacterGrowth("hero_test", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => db.GetCharacterGrowth("hero_test", -2));
        Assert.Throws<ArgumentException>(() => db.GetCharacterGrowthCurve(" "));
    }

    [Fact]
    public void Load_DuplicateCompositeGrowthKeyOrInvalidRange_FailsClosed()
    {
        const string duplicateKeyJson = """
        [
          {"character_id":"hero_dup","character_name_key":"char.hero_test.name","level":1,"exp_to_next":100,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]},
          {"character_id":"hero_dup","character_name_key":"char.hero_test.name","level":1,"exp_to_next":0,"max_hp":125,"max_mp":62,"attack":22,"magic_power":12,"defense":13,"dexterity":16,"flee_rate":12,"unlock_ability_ids":[]}
        ]
        """;
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: duplicateKeyJson));

        const string invalidLevelJson = """
        [
          {"character_id":"hero_bad","character_name_key":"char.hero_test.name","level":0,"exp_to_next":0,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]}
        ]
        """;
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: invalidLevelJson));

        const string invalidHpJson = """
        [
          {"character_id":"hero_bad","character_name_key":"char.hero_test.name","level":1,"exp_to_next":0,"max_hp":0,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]}
        ]
        """;
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: invalidHpJson));
    }

    [Fact]
    public void Load_GrowthCurveWithLevelGapOrMissingLevel1_FailsClosed()
    {
        const string missingLevelOneJson = """
        [
          {"character_id":"hero_gap","character_name_key":"char.hero_test.name","level":2,"exp_to_next":0,"max_hp":120,"max_mp":50,"attack":20,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]}
        ]
        """;
        var ex1 = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: missingLevelOneJson));
        Assert.Contains("contiguous", ex1.Message, StringComparison.OrdinalIgnoreCase);

        const string gapInMiddleJson = """
        [
          {"character_id":"hero_gap","character_name_key":"char.hero_test.name","level":1,"exp_to_next":100,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]},
          {"character_id":"hero_gap","character_name_key":"char.hero_test.name","level":3,"exp_to_next":0,"max_hp":150,"max_mp":70,"attack":26,"magic_power":14,"defense":16,"dexterity":18,"flee_rate":14,"unlock_ability_ids":[]}
        ]
        """;
        var ex2 = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: gapInMiddleJson));
        Assert.Contains("contiguous", ex2.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_GrowthCurveWithInvalidExpToNextSemantics_FailsClosed()
    {
        // Non-max level with exp_to_next == 0 must fail closed
        const string zeroExpBeforeMaxJson = """
        [
          {"character_id":"hero_exp","character_name_key":"char.hero_test.name","level":1,"exp_to_next":0,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]},
          {"character_id":"hero_exp","character_name_key":"char.hero_test.name","level":2,"exp_to_next":0,"max_hp":120,"max_mp":60,"attack":22,"magic_power":12,"defense":12,"dexterity":16,"flee_rate":12,"unlock_ability_ids":[]}
        ]
        """;
        var ex1 = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: zeroExpBeforeMaxJson));
        Assert.Contains("exp_to_next", ex1.Message, StringComparison.Ordinal);

        // Max level with exp_to_next > 0 must fail closed
        const string positiveExpAtMaxJson = """
        [
          {"character_id":"hero_exp","character_name_key":"char.hero_test.name","level":1,"exp_to_next":100,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]},
          {"character_id":"hero_exp","character_name_key":"char.hero_test.name","level":2,"exp_to_next":150,"max_hp":120,"max_mp":60,"attack":22,"magic_power":12,"defense":12,"dexterity":16,"flee_rate":12,"unlock_ability_ids":[]}
        ]
        """;
        var ex2 = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: positiveExpAtMaxJson));
        Assert.Contains("exp_to_next", ex2.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_GrowthCurveWithUnresolvedAbilityOrInconsistentNameKey_FailsClosed()
    {
        const string missingAbilityJson = """
        [
          {"character_id":"hero_bad","character_name_key":"char.hero_test.name","level":1,"exp_to_next":0,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":["ability_nonexistent"]}
        ]
        """;
        var ex1 = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            abilitiesJson: MinimalAbilitiesJson,
            characterGrowthJson: missingAbilityJson));
        Assert.Contains("unlock_ability_ids", ex1.Message, StringComparison.Ordinal);

        const string inconsistentNameKeyJson = """
        [
          {"character_id":"hero_bad","character_name_key":"char.hero_test.name","level":1,"exp_to_next":100,"max_hp":100,"max_mp":50,"attack":18,"magic_power":10,"defense":10,"dexterity":14,"flee_rate":10,"unlock_ability_ids":[]},
          {"character_id":"hero_bad","character_name_key":"char.hero_other.name","level":2,"exp_to_next":0,"max_hp":120,"max_mp":60,"attack":22,"magic_power":12,"defense":12,"dexterity":16,"flee_rate":12,"unlock_ability_ids":[]}
        ]
        """;
        var ex2 = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: MinimalTextsJson,
            characterGrowthJson: inconsistentNameKeyJson));
        Assert.Contains("character_name_key", ex2.Message, StringComparison.Ordinal);
    }
}
