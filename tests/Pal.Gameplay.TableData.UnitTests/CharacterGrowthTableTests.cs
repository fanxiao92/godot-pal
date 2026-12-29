using System.Text.Json;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.rpg;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class CharacterGrowthTableTests
{
    [Fact]
    public void GetCharacterGrowth_CommittedOutputJson_ReturnsExactFormulaValuesAndOrderedCurve()
    {
        string jsonDir = Path.Combine(FindRepositoryRoot(), "tabledata", "output", "json");
        TableDatabase db = TableDataLoader.LoadFromDirectory(jsonDir);

        CharacterGrowthSpec xiaoyaoLv1 = db.GetCharacterGrowth("hero_xiaoyao", 1);
        Assert.Equal("hero_xiaoyao", xiaoyaoLv1.CharacterId);
        Assert.Equal(1, xiaoyaoLv1.Level);
        Assert.Equal(0, xiaoyaoLv1.ExpRequired);
        Assert.Equal(100, xiaoyaoLv1.MaxHp);
        Assert.Equal(50, xiaoyaoLv1.MaxMp);
        Assert.Equal(18, xiaoyaoLv1.Atk);
        Assert.Equal(10, xiaoyaoLv1.Def);
        Assert.Equal(14, xiaoyaoLv1.Spd);

        CharacterGrowthSpec xiaoyaoLv3 = db.GetCharacterGrowth("hero_xiaoyao", 3);
        Assert.Equal(300, xiaoyaoLv3.ExpRequired);
        Assert.Equal(150, xiaoyaoLv3.MaxHp);
        Assert.Equal(74, xiaoyaoLv3.MaxMp);
        Assert.Equal(26, xiaoyaoLv3.Atk);
        Assert.Equal(16, xiaoyaoLv3.Def);
        Assert.Equal(18, xiaoyaoLv3.Spd);

        Assert.True(db.TryGetCharacterGrowth("hero_linger", 2, out CharacterGrowthSpec? lingerLv2));
        Assert.NotNull(lingerLv2);
        Assert.Equal(103, lingerLv2.MaxHp);
        Assert.Equal(100, lingerLv2.MaxMp);

        IReadOnlyList<CharacterGrowthSpec> lingerCurve = db.GetCharacterGrowthCurve("hero_linger");
        Assert.Equal([1, 2, 3], lingerCurve.Select(row => row.Level).ToArray());

        // Verify open-set item category registry + closed-set enum alias & flags on committed RPG tables
        ItemRow herb = db.Tables.TbItem.Get("item_healing_herb");
        Assert.Equal("consumable_herb", herb.CategoryId);
        Assert.NotNull(herb.CategoryId_Ref);
        Assert.Equal("草药", db.ResolveText(herb.CategoryId_Ref.NameKey, TableDatabase.DefaultLanguage));
        Assert.Equal(ItemRarity.Common, herb.Rarity);
        Assert.Equal(ItemFlags.Consumable | ItemFlags.Tradeable | ItemFlags.BattleUsable, herb.Flags);
        Assert.Equal(25, herb.SellPrice);
        Assert.Equal("effect_heal_pulse", herb.UseEffectId);
        Assert.NotNull(herb.UseEffectId_Ref);
    }

    [Fact]
    public void GetCharacterGrowth_InMemoryDelegate_QueriesCompositeKeyAndFailsClosed()
    {
        const string growthJson = """
        [
          {"character_id":"hero_test","level":2,"exp_required":120,"max_hp":130,"max_mp":60,"atk":24,"def":14,"spd":16},
          {"character_id":"hero_test","level":1,"exp_required":0,"max_hp":100,"max_mp":50,"atk":18,"def":10,"spd":14}
        ]
        """;

        TableDatabase db = LoadWithGrowth(growthJson);

        CharacterGrowthSpec lv2 = db.GetCharacterGrowth("hero_test", 2);
        Assert.Equal(130, lv2.MaxHp);
        Assert.Equal(120, lv2.ExpRequired);

        IReadOnlyList<CharacterGrowthSpec> curve = db.GetCharacterGrowthCurve("hero_test");
        Assert.Equal([1, 2], curve.Select(r => r.Level).ToArray());

        // Fail-closed lookups
        Assert.False(db.TryGetCharacterGrowth("hero_test", 99, out CharacterGrowthSpec? missing));
        Assert.Null(missing);
        Assert.False(db.TryGetCharacterGrowth("unknown_hero", 1, out _));
        Assert.Throws<KeyNotFoundException>(() => db.GetCharacterGrowth("hero_test", 99));
        Assert.Throws<KeyNotFoundException>(() => db.GetCharacterGrowth("unknown_hero", 1));
        Assert.Throws<KeyNotFoundException>(() => db.GetCharacterGrowthCurve("unknown_hero"));
        Assert.Throws<ArgumentException>(() => db.GetCharacterGrowth("", 1));
        Assert.Throws<ArgumentException>(() => db.GetCharacterGrowth("   ", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => db.GetCharacterGrowth("hero_test", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => db.GetCharacterGrowth("hero_test", -2));
        Assert.Throws<ArgumentException>(() => db.GetCharacterGrowthCurve(" "));
    }

    [Fact]
    public void Load_DuplicateCompositeGrowthKeyOrInvalidGrowthRow_FailsClosed()
    {
        const string duplicateKeyJson = """
        [
          {"character_id":"hero_dup","level":1,"exp_required":0,"max_hp":100,"max_mp":50,"atk":18,"def":10,"spd":14},
          {"character_id":"hero_dup","level":1,"exp_required":100,"max_hp":125,"max_mp":62,"atk":22,"def":13,"spd":16}
        ]
        """;
        Assert.Throws<TableDataLoadException>(() => LoadWithGrowth(duplicateKeyJson));

        const string invalidLevelJson = """
        [
          {"character_id":"hero_bad","level":0,"exp_required":0,"max_hp":100,"max_mp":50,"atk":18,"def":10,"spd":14}
        ]
        """;
        Assert.Throws<TableDataLoadException>(() => LoadWithGrowth(invalidLevelJson));

        const string invalidHpJson = """
        [
          {"character_id":"hero_bad","level":1,"exp_required":0,"max_hp":0,"max_mp":50,"atk":18,"def":10,"spd":14}
        ]
        """;
        Assert.Throws<TableDataLoadException>(() => LoadWithGrowth(invalidHpJson));
    }

    private static TableDatabase LoadWithGrowth(string growthJson)
    {
        return TableDataLoader.Load(tableName => tableName switch
        {
            "l10n_tbtext" => ParseJson("[]"),
            "tbgameplaytag" => ParseJson("[]"),
            "tbcueref" => ParseJson("[]"),
            "gas_tbattribute" => ParseJson("[]"),
            "gas_tbattributeset" => ParseJson("[]"),
            "gas_tbeffect" => ParseJson("[]"),
            "gas_tbability" => ParseJson("[]"),
            "rpg_tbitemcategory" => ParseJson("[]"),
            "rpg_tbitem" => ParseJson("[]"),
            "rpg_tbcharactergrowth" => ParseJson(growthJson),
            "rpg_tbshop" => ParseJson("[]"),
            "battle_tblootpool" => ParseJson("[]"),
            "battle_tbenemy" => ParseJson("[]"),
            "battle_tbencounter" => ParseJson("[]"),
            _ => throw new TableDataLoadException($"Unexpected table request '{tableName}'."),
        });
    }

    private static JsonElement ParseJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string FindRepositoryRoot()
    {
        string? current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "GodotPal.sln")))
            {
                return current;
            }

            current = Path.GetDirectoryName(current);
        }

        throw new InvalidOperationException("Could not locate repository root containing GodotPal.sln.");
    }
}
