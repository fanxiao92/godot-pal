using System.Text.Json;
using Pal.Gameplay.TableData;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class TableDataLoaderTests
{
    [Fact]
    public void LoadFromDirectory_CommittedOutputJson_LoadsAllBaseMasterTablesAndResolvesText()
    {
        string jsonDir = Path.Combine(FindRepositoryRoot(), "tabledata", "output", "json");

        TableDatabase db = TableDataLoader.LoadFromDirectory(jsonDir);
        ITextResolver resolver = db;

        Assert.NotEmpty(db.Tables.TbText.DataList);
        Assert.Equal("中毒", resolver.ResolveText("tag.state.status.poison.name", "zh_cn"));
        Assert.Equal("受击提示", db.ResolveText("cue.combat.hit.name", "zh_cn"));

        var poisonTag = db.Tables.TbGameplayTag.Get("State.Status.Poison");
        Assert.Equal("tag.state.status.poison.name", poisonTag.NameKey);
        Assert.NotNull(poisonTag.NameKey_Ref);
        Assert.Equal("中毒", poisonTag.NameKey_Ref.ZhCn);

        var hitCue = db.Tables.TbCueRef.Get("cue.combat.hit");
        Assert.Equal("cues/placeholder_hit.tres", hitCue.AssetPath);
        Assert.Equal("res://cues/placeholder_hit.tres", AssetPathHelper.ToGodotResPath(hitCue.AssetPath));
        Assert.NotNull(hitCue.NameKey_Ref);
        Assert.Equal("受击提示", hitCue.NameKey_Ref.ZhCn);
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
        string jsonDir = Path.Combine(FindRepositoryRoot(), "tabledata", "output", "json");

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
                    Assert.Equal("res://cues/placeholder_heal.tres",
                        AssetPathHelper.ToGodotResPath(diskDb.Tables.TbCueRef.Get("cue.combat.heal").AssetPath));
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
        string fixturesDir = Path.Combine(FindRepositoryRoot(), "tests", "Pal.Gameplay.TableData.UnitTests", "Fixtures");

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

        // Non-array root JSON
        Assert.Throws<TableDataLoadException>(() => TableDataLoader.Load(_ => ParseJson("{}")));

        // Blank text entry fails closed
        Assert.Throws<TableDataLoadException>(() => LoadFromMemory(textZhCn: "   "));

        // Broken foreign key reference fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataLoader.Load(name => name switch
        {
            "l10n_tbtext" => ParseJson("""[{"key":"k1","zh_cn":"文本"}]"""),
            "tbgameplaytag" => ParseJson("""[{"id":"Tag.A","name_key":"missing.key"}]"""),
            "tbcueref" => ParseJson("[]"),
            "gas_tbattribute" => ParseJson("[]"),
            "gas_tbattributeset" => ParseJson("[]"),
            "gas_tbeffect" => ParseJson("[]"),
            "gas_tbability" => ParseJson("[]"),
            "rpg_tbitemcategory" => ParseJson("[]"),
            "rpg_tbitem" => ParseJson("[]"),
            "rpg_tbcharactergrowth" => ParseJson("[]"),
            "rpg_tbshop" => ParseJson("[]"),
            "battle_tblootpool" => ParseJson("[]"),
            "battle_tbenemy" => ParseJson("[]"),
            "battle_tbencounter" => ParseJson("[]"),
            _ => throw new TableDataLoadException($"Unknown table '{name}'."),
        }));

        // Invalid cue asset path fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataLoader.Load(name => name switch
        {
            "l10n_tbtext" => ParseJson("""[{"key":"k1","zh_cn":"文本"}]"""),
            "tbgameplaytag" => ParseJson("[]"),
            "tbcueref" => ParseJson("""[{"id":"cue.bad","name_key":"k1","asset_path":"../escape.tres"}]"""),
            "gas_tbattribute" => ParseJson("[]"),
            "gas_tbattributeset" => ParseJson("[]"),
            "gas_tbeffect" => ParseJson("[]"),
            "gas_tbability" => ParseJson("[]"),
            "rpg_tbitemcategory" => ParseJson("[]"),
            "rpg_tbitem" => ParseJson("[]"),
            "rpg_tbcharactergrowth" => ParseJson("[]"),
            "rpg_tbshop" => ParseJson("[]"),
            "battle_tblootpool" => ParseJson("[]"),
            "battle_tbenemy" => ParseJson("[]"),
            "battle_tbencounter" => ParseJson("[]"),
            _ => throw new TableDataLoadException($"Unknown table '{name}'."),
        }));

        // Broken open-set item category reference fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataLoader.Load(name => name switch
        {
            "l10n_tbtext" => ParseJson("""[{"key":"k1","zh_cn":"文本"}]"""),
            "tbgameplaytag" => ParseJson("[]"),
            "tbcueref" => ParseJson("[]"),
            "gas_tbattribute" => ParseJson("[]"),
            "gas_tbattributeset" => ParseJson("[]"),
            "gas_tbeffect" => ParseJson("[]"),
            "gas_tbability" => ParseJson("[]"),
            "rpg_tbitemcategory" => ParseJson("[]"),
            "rpg_tbitem" => ParseJson("""[{"id":"item_bad","name_key":"k1","desc_key":"k1","category_id":"missing_cat","rarity":1,"flags":1,"max_stack":10,"buy_price":10,"sell_price":5,"icon_path":"icons/a.tres"}]"""),
            "rpg_tbcharactergrowth" => ParseJson("[]"),
            "rpg_tbshop" => ParseJson("[]"),
            "battle_tblootpool" => ParseJson("[]"),
            "battle_tbenemy" => ParseJson("[]"),
            "battle_tbencounter" => ParseJson("[]"),
            _ => throw new TableDataLoadException($"Unknown table '{name}'."),
        }));

        // Broken shop stock item reference fails closed
        Assert.Throws<TableDataLoadException>(() => TableDataLoader.Load(name => name switch
        {
            "l10n_tbtext" => ParseJson("""[{"key":"k1","zh_cn":"文本"}]"""),
            "tbgameplaytag" => ParseJson("[]"),
            "tbcueref" => ParseJson("[]"),
            "gas_tbattribute" => ParseJson("[]"),
            "gas_tbattributeset" => ParseJson("[]"),
            "gas_tbeffect" => ParseJson("[]"),
            "gas_tbability" => ParseJson("[]"),
            "rpg_tbitemcategory" => ParseJson("[]"),
            "rpg_tbitem" => ParseJson("[]"),
            "rpg_tbcharactergrowth" => ParseJson("[]"),
            "rpg_tbshop" => ParseJson("""[{"id":"shop_bad","name_key":"k1","desc_key":"k1","buy_rate_percent":100,"sell_rate_percent":50,"stock_item_ids":["missing_item"]}]"""),
            "battle_tblootpool" => ParseJson("[]"),
            "battle_tbenemy" => ParseJson("[]"),
            "battle_tbencounter" => ParseJson("[]"),
            _ => throw new TableDataLoadException($"Unknown table request '{name}'."),
        }));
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

        return TableDataLoader.Load(tableName => tableName switch
        {
            "l10n_tbtext" => ParseJson(textJson),
            "tbgameplaytag" => ParseJson(tagJson),
            "tbcueref" => ParseJson(cueJson),
            "gas_tbattribute" => ParseJson("[]"),
            "gas_tbattributeset" => ParseJson("[]"),
            "gas_tbeffect" => ParseJson("[]"),
            "gas_tbability" => ParseJson("[]"),
            "rpg_tbitemcategory" => ParseJson("[]"),
            "rpg_tbitem" => ParseJson("[]"),
            "rpg_tbcharactergrowth" => ParseJson("[]"),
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
