using System.Reflection;
using System.Text.Json;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class TableDataLoaderTests
{
    [Fact]
    public void LoadFromDirectory_CommittedOutputJson_LoadsAllBaseMasterTablesAndResolvesText()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();
        ITextResolver resolver = db;

        Assert.NotEmpty(db.Texts);
        Assert.Equal("中毒", resolver.ResolveText("tag.state.status.poison.name", "zh_cn"));
        Assert.Equal("受击提示", db.ResolveText("cue.combat.hit.name", "zh_cn"));
        Assert.True(db.TryResolveText("cue.combat.hit.name", "zh_cn", out string? resolvedHit));
        Assert.Equal("受击提示", resolvedHit);
        Assert.False(db.TryResolveText("missing.key", "zh_cn", out _));
        Assert.False(db.TryResolveText("cue.combat.hit.name", "en_us", out _));

        GameplayTagEntrySpec poisonTag = db.GetGameplayTag("State.Status.Poison");
        Assert.Equal("tag.state.status.poison.name", poisonTag.NameKey);
        Assert.Equal("中毒", db.ResolveText(poisonTag.NameKey, TableDatabase.DefaultLanguage));
        Assert.True(db.TryGetGameplayTag("State.Status.Poison", out _));
        Assert.False(db.TryGetGameplayTag("State.Missing", out _));

        CueRefSpec hitCue = db.GetCueRef("cue.combat.hit");
        Assert.Equal("cues/placeholder_hit.tres", hitCue.AssetPath);
        Assert.Equal("res://cues/placeholder_hit.tres", hitCue.AssetResPath);
        Assert.Equal("受击提示", db.ResolveText(hitCue.NameKey, TableDatabase.DefaultLanguage));
        Assert.True(db.TryGetCueRef("cue.combat.hit", out _));
        Assert.False(db.TryGetCueRef("cue.missing", out _));

        Assert.NotEmpty(db.ItemCategories);
        Assert.NotEmpty(db.Items);
        Assert.NotEmpty(db.Shops);
        Assert.NotEmpty(db.CharacterGrowth);
        Assert.NotEmpty(db.CharacterProgressionProfiles);
        Assert.NotEmpty(db.Equipments);
    }

    [Fact]
    public void LoadFromDirectory_CommittedOutputJson_ContainsExplorationInputBlockTagAndResolvesText()
    {
        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();

        Assert.Equal("Input.Block.Exploration", ExplorationTagIds.InputBlockExploration);
        GameplayTagEntrySpec explorationBlockTag = db.GetGameplayTag(ExplorationTagIds.InputBlockExploration);
        Assert.Equal("Input.Block.Exploration", explorationBlockTag.Id);
        Assert.Equal("tag.input.block.exploration.name", explorationBlockTag.NameKey);
        Assert.Equal("探索输入屏蔽", db.ResolveText(explorationBlockTag.NameKey, TableDatabase.DefaultLanguage));

        GameplayTag parsed = GameplayTag.Parse(explorationBlockTag.Id);
        Assert.True(parsed.IsValid);
        Assert.Equal("Input.Block.Exploration", parsed.Value);
    }

    [Fact]
    public void TableDatabase_PublicSurfaceIsTrulyImmutable_DoesNotExposeMutableLubanTablesOrCollections()
    {
        Type dbType = typeof(TableDatabase);

        // Mutable Luban Tables container must NOT be publicly accessible.
        Assert.Null(dbType.GetProperty("Tables", BindingFlags.Public | BindingFlags.Instance));

        foreach (PropertyInfo prop in dbType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            AssertNoMutableOrGeneratedReferenceType(prop.PropertyType, prop.Name);
        }

        foreach (MethodInfo method in dbType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            if (method.IsSpecialName)
            {
                continue;
            }

            AssertNoMutableOrGeneratedReferenceType(method.ReturnType, method.Name);
        }

        TableDatabase db = TableDataTestFixtures.LoadCommittedDatabase();

        Assert.False(db.Texts is Dictionary<string, TextEntrySpec>);
        Assert.False(db.GameplayTags is Dictionary<string, GameplayTagEntrySpec>);
        Assert.False(db.CueRefs is Dictionary<string, CueRefSpec>);
        Assert.False(db.ItemCategories is Dictionary<string, ItemCategorySpec>);
        Assert.False(db.Items is Dictionary<string, ItemSpec>);
        Assert.False(db.Shops is Dictionary<string, ShopSpec>);
        Assert.False(db.CharacterGrowth is List<CharacterGrowthSpec>);
        Assert.False(db.CharacterProgressionProfiles is Dictionary<string, CharacterProgressionProfileSpec>);
        Assert.False(db.Equipments is Dictionary<string, EquipmentSpec>);

        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, TextEntrySpec>)db.Texts).Clear());
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, GameplayTagEntrySpec>)db.GameplayTags).Clear());
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, ItemSpec>)db.Items).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<CharacterGrowthSpec>)db.CharacterGrowth).Clear());
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, CharacterProgressionProfileSpec>)db.CharacterProgressionProfiles).Clear());
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, EquipmentSpec>)db.Equipments).Clear());

        ShopSpec firstShop = db.Shops.Values.First();
        Assert.False(firstShop.StockItemIds is List<string>);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)firstShop.StockItemIds).Add("injected"));
    }

    [Fact]
    public void Load_InMemoryDelegate_ReturnsIndependentImmutableSnapshot()
    {
        TableDatabase db1 = LoadFromMemory(textZhCn: "火焰一");
        TableDatabase db2 = LoadFromMemory(textZhCn: "火焰二");

        Assert.Equal("火焰一", db1.ResolveText("tag.fire.name", "zh_cn"));
        Assert.Equal("火焰二", db2.ResolveText("tag.fire.name", "zh_cn"));
    }

    [Fact]
    public async Task Load_ConcurrentMultiThreadedIndependentLoads_HaveZeroSharedStateInterference()
    {
        string jsonDir = TableDataTestFixtures.CommittedJsonDirectory;

        Task[] workers = Enumerable.Range(0, 16)
            .Select(index => Task.Run(() =>
            {
                string expectedText = $"并发文案_{index}";
                TableDatabase memDb = LoadFromMemory(textZhCn: expectedText);
                TableDatabase diskDb = TableDataLoader.LoadFromDirectory(jsonDir);

                for (int i = 0; i < 20; i++)
                {
                    Assert.Equal(expectedText, memDb.ResolveText("tag.fire.name", "zh_cn"));
                    Assert.Equal("中毒", diskDb.ResolveText("tag.state.status.poison.name", "zh_cn"));
                    Assert.Equal("res://cues/placeholder_heal.tres", diskDb.GetCueRef("cue.combat.heal").AssetResPath);
                }
            }))
            .ToArray();

        await Task.WhenAll(workers);
    }

    [Fact]
    public void ResolveText_UnknownKeyUnsupportedLangOrBlankInput_FailsClosed()
    {
        TableDatabase db = LoadFromMemory(textZhCn: "火焰");

        Assert.Throws<KeyNotFoundException>(() => db.ResolveText("unknown.key", "zh_cn"));
        Assert.Throws<NotSupportedException>(() => db.ResolveText("tag.fire.name", "en_us"));
        Assert.Throws<NotSupportedException>(() => db.ResolveText("tag.fire.name", "ZH_CN"));
        Assert.Throws<ArgumentException>(() => db.ResolveText("", "zh_cn"));
        Assert.Throws<ArgumentException>(() => db.ResolveText("   ", "zh_cn"));
        Assert.Throws<ArgumentException>(() => db.ResolveText("tag.fire.name", ""));
        Assert.Throws<ArgumentException>(() => db.ResolveText("tag.fire.name", "   "));
    }

    [Fact]
    public void LoadFromDirectory_MissingDirectoryMissingTableCorruptJsonOrInvalidRow_FailsClosed()
    {
        string fixturesDir = Path.Combine(TableDataTestFixtures.FindRepositoryRoot(), "tests", "Pal.Gameplay.TableData.UnitTests", "Fixtures");

        Assert.Throws<ArgumentException>(() => TableDataLoader.LoadFromDirectory(""));
        Assert.Throws<TableDataLoadException>(() =>
            TableDataLoader.LoadFromDirectory(Path.Combine(fixturesDir, "does-not-exist")));
        Assert.Throws<TableDataLoadException>(() =>
            TableDataLoader.LoadFromDirectory(Path.Combine(fixturesDir, "missing-table")));
        Assert.Throws<TableDataLoadException>(() =>
            TableDataLoader.LoadFromDirectory(Path.Combine(fixturesDir, "corrupt-json")));
        Assert.Throws<TableDataLoadException>(() =>
            TableDataLoader.LoadFromDirectory(Path.Combine(fixturesDir, "invalid-row")));
    }

    [Fact]
    public void Load_InMemoryDelegateInvalidPayloads_FailsClosed()
    {
        Assert.Throws<ArgumentNullException>(() => TableDataLoader.Load(null!));

        // Non-array root JSON fails closed
        Assert.Throws<TableDataLoadException>(() =>
            TableDataLoader.Load(_ => TableDataTestFixtures.ParseJson("{}")));

        // Broken tag -> text ref fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: """[{"key":"k1","zh_cn":"文本"}]""",
            tagsJson: """[{"id":"State.Bad","name_key":"missing.key"}]"""));

        // Invalid cue asset path fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: """[{"key":"k1","zh_cn":"文本"}]""",
            cuesJson: """[{"id":"cue.bad","name_key":"k1","asset_path":"../escape.tres"}]"""));

        // Broken open-set item category reference fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: """[{"key":"k1","zh_cn":"文本"}]""",
            itemsJson: """[{"id":"item_bad","name_key":"k1","desc_key":"k1","category_id":"missing_cat","rarity":1,"flags":1,"max_stack":10,"buy_price":10,"sell_price":5,"icon_path":"icons/a.tres"}]"""));

        // Broken shop stock item reference fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: """[{"key":"k1","zh_cn":"文本"}]""",
            shopsJson: """[{"id":"shop_bad","name_key":"k1","desc_key":"k1","buy_rate_percent":100,"sell_rate_percent":50,"stock_item_ids":["missing_item"]}]"""));
    }

    [Fact]
    public void Load_RpgEnumFlagsAndSchemaUpperBoundViolations_FailClosed()
    {
        const string texts = """[{"key":"k1","zh_cn":"文本"}]""";
        const string categories = """[{"id":"cat_a","name_key":"k1","default_max_stack":99}]""";
        const string validItem = """[{"id":"item_a","name_key":"k1","desc_key":"k1","category_id":"cat_a","rarity":1,"flags":1,"max_stack":10,"buy_price":10,"sell_price":5,"icon_path":"icons/a.tres"}]""";

        // Undefined ItemRarity
        var badRarityEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            itemCategoriesJson: categories,
            itemsJson: """[{"id":"item_bad_rarity","name_key":"k1","desc_key":"k1","category_id":"cat_a","rarity":99,"flags":1,"max_stack":10,"buy_price":10,"sell_price":5,"icon_path":"icons/a.tres"}]"""));
        Assert.Contains("rarity", badRarityEx.Message, StringComparison.Ordinal);

        // Undefined ItemFlags bit (valid bits are 1|2|4|8 = 15)
        var badFlagsEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            itemCategoriesJson: categories,
            itemsJson: """[{"id":"item_bad_flags","name_key":"k1","desc_key":"k1","category_id":"cat_a","rarity":1,"flags":16,"max_stack":10,"buy_price":10,"sell_price":5,"icon_path":"icons/a.tres"}]"""));
        Assert.Contains("flags", badFlagsEx.Message, StringComparison.Ordinal);

        // ItemCategory default_max_stack > 999
        var badCatStackEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            itemCategoriesJson: """[{"id":"cat_bad","name_key":"k1","default_max_stack":1000}]"""));
        Assert.Contains("default_max_stack", badCatStackEx.Message, StringComparison.Ordinal);

        // Item max_stack > 999
        var badMaxStackEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            itemCategoriesJson: categories,
            itemsJson: """[{"id":"item_big_stack","name_key":"k1","desc_key":"k1","category_id":"cat_a","rarity":1,"flags":1,"max_stack":1000,"buy_price":10,"sell_price":5,"icon_path":"icons/a.tres"}]"""));
        Assert.Contains("max_stack", badMaxStackEx.Message, StringComparison.Ordinal);

        // Item buy_price > 999999
        var badBuyPriceEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            itemCategoriesJson: categories,
            itemsJson: """[{"id":"item_big_price","name_key":"k1","desc_key":"k1","category_id":"cat_a","rarity":1,"flags":1,"max_stack":10,"buy_price":1000000,"sell_price":5,"icon_path":"icons/a.tres"}]"""));
        Assert.Contains("buy_price", badBuyPriceEx.Message, StringComparison.Ordinal);

        // CharacterGrowth level > 99
        var badLevelEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            characterGrowthJson: """[{"character_id":"hero_a","character_name_key":"k1","level":100,"exp_to_next":0,"max_hp":100,"max_mp":50,"attack":10,"magic_power":10,"defense":10,"dexterity":10,"flee_rate":10,"unlock_ability_ids":[]}]"""));
        Assert.Contains("level", badLevelEx.Message, StringComparison.Ordinal);

        // Shop buy_rate_percent > 300
        var badBuyRateEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            itemCategoriesJson: categories,
            itemsJson: validItem,
            shopsJson: """[{"id":"shop_bad_buy","name_key":"k1","desc_key":"k1","buy_rate_percent":301,"sell_rate_percent":50,"stock_item_ids":["item_a"]}]"""));
        Assert.Contains("buy_rate_percent", badBuyRateEx.Message, StringComparison.Ordinal);

        // Shop sell_rate_percent > 100
        var badSellRateEx = Assert.Throws<TableDataLoadException>(() => TableDataTestFixtures.LoadInMemory(
            textsJson: texts,
            itemCategoriesJson: categories,
            itemsJson: validItem,
            shopsJson: """[{"id":"shop_bad_sell","name_key":"k1","desc_key":"k1","buy_rate_percent":100,"sell_rate_percent":101,"stock_item_ids":["item_a"]}]"""));
        Assert.Contains("sell_rate_percent", badSellRateEx.Message, StringComparison.Ordinal);
    }

    private static void AssertNoMutableOrGeneratedReferenceType(Type type, string memberName)
    {
        if (type == typeof(void))
        {
            return;
        }

        Assert.False(type == typeof(Tables), $"Public member '{memberName}' must not expose mutable Luban Tables.");

        if (type.IsGenericType)
        {
            Type genericDef = type.GetGenericTypeDefinition();
            Assert.False(genericDef == typeof(List<>), $"Public member '{memberName}' must not expose mutable List<T>.");
            Assert.False(genericDef == typeof(Dictionary<,>), $"Public member '{memberName}' must not expose mutable Dictionary<K,V>.");

            foreach (Type arg in type.GetGenericArguments())
            {
                AssertNoMutableOrGeneratedReferenceType(arg, memberName);
            }
        }

        if (!type.IsEnum && type.Namespace is not null &&
            type.Namespace.StartsWith("Pal.Gameplay.TableData.Generated", StringComparison.Ordinal))
        {
            Assert.Fail($"Public member '{memberName}' must not expose mutable Luban generated type '{type.FullName}'.");
        }
    }

    private static TableDatabase LoadFromMemory(string textZhCn)
    {
        string textJson = JsonSerializer.Serialize(new[]
        {
            new { key = "tag.fire.name", zh_cn = textZhCn },
            new { key = "cue.fire.name", zh_cn = textZhCn },
        });
        const string tagJson = """[{"id":"Ability.Fire","name_key":"tag.fire.name"}]""";
        const string cueJson = """[{"id":"cue.fire","name_key":"cue.fire.name","asset_path":"cues/fire.tres"}]""";

        return TableDataTestFixtures.LoadInMemory(
            textsJson: textJson,
            tagsJson: tagJson,
            cuesJson: cueJson);
    }
}
