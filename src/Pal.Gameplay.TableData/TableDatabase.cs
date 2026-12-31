using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.l10n;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Gameplay.TableData;

/// <summary>Immutable, thread-safe snapshot of all loaded Luban tables with fail-closed text resolution.</summary>
public sealed class TableDatabase : ITextResolver
{
    public const string DefaultLanguage = "zh_cn";

    private readonly ReadOnlyDictionary<(string CharacterId, int Level), CharacterGrowthSpec> _characterGrowthByKey;
    private readonly ReadOnlyDictionary<string, IReadOnlyList<CharacterGrowthSpec>> _characterGrowthCurves;

    internal TableDatabase(Tables tables)
    {
        Tables = tables ?? throw new ArgumentNullException(nameof(tables));

        var texts = new Dictionary<string, TextEntrySpec>(tables.TbText.DataList.Count, StringComparer.Ordinal);
        foreach (TextRow row in tables.TbText.DataList)
        {
            texts.Add(row.Key, new TextEntrySpec(row.Key, row.ZhCn));
        }

        Texts = new ReadOnlyDictionary<string, TextEntrySpec>(texts);

        var gameplayTags = new Dictionary<string, GameplayTagEntrySpec>(tables.TbGameplayTag.DataList.Count, StringComparer.Ordinal);
        foreach (GameplayTagRow row in tables.TbGameplayTag.DataList)
        {
            gameplayTags.Add(row.Id, new GameplayTagEntrySpec(row.Id, row.NameKey));
        }

        GameplayTags = new ReadOnlyDictionary<string, GameplayTagEntrySpec>(gameplayTags);

        var cueRefs = new Dictionary<string, CueRefSpec>(tables.TbCueRef.DataList.Count, StringComparer.Ordinal);
        foreach (CueRefRow row in tables.TbCueRef.DataList)
        {
            string resPath = AssetPathHelper.ToGodotResPath(row.AssetPath);
            cueRefs.Add(row.Id, new CueRefSpec(row.Id, row.NameKey, row.AssetPath, resPath));
        }

        CueRefs = new ReadOnlyDictionary<string, CueRefSpec>(cueRefs);

        var itemCategories = new Dictionary<string, ItemCategorySpec>(tables.TbItemCategory.DataList.Count, StringComparer.Ordinal);
        foreach (ItemCategoryRow row in tables.TbItemCategory.DataList)
        {
            itemCategories.Add(row.Id, new ItemCategorySpec(row.Id, row.NameKey, row.DefaultMaxStack));
        }

        ItemCategories = new ReadOnlyDictionary<string, ItemCategorySpec>(itemCategories);

        var items = new Dictionary<string, ItemSpec>(tables.TbItem.DataList.Count, StringComparer.Ordinal);
        foreach (ItemRow row in tables.TbItem.DataList)
        {
            ItemCategorySpec category = itemCategories[row.CategoryId];
            string iconResPath = AssetPathHelper.ToGodotResPath(row.IconPath);
            string? useEffectId = string.IsNullOrEmpty(row.UseEffectId) ? null : row.UseEffectId;
            items.Add(row.Id, new ItemSpec(
                row.Id,
                row.NameKey,
                row.DescKey,
                row.CategoryId,
                category,
                row.Rarity,
                row.Flags,
                row.MaxStack,
                row.BuyPrice,
                row.SellPrice,
                row.IconPath,
                iconResPath,
                useEffectId));
        }

        Items = new ReadOnlyDictionary<string, ItemSpec>(items);

        var shops = new Dictionary<string, ShopSpec>(tables.TbShop.DataList.Count, StringComparer.Ordinal);
        foreach (ShopRow row in tables.TbShop.DataList)
        {
            var stockCopy = row.StockItemIds.ToArray();
            shops.Add(row.Id, new ShopSpec(
                row.Id,
                row.NameKey,
                row.DescKey,
                row.BuyRatePercent,
                row.SellRatePercent,
                new ReadOnlyCollection<string>(stockCopy)));
        }

        Shops = new ReadOnlyDictionary<string, ShopSpec>(shops);

        var allGrowth = new List<CharacterGrowthSpec>(tables.TbCharacterGrowth.DataList.Count);
        var growthByKey = new Dictionary<(string CharacterId, int Level), CharacterGrowthSpec>(tables.TbCharacterGrowth.DataList.Count);
        var curvesRaw = new Dictionary<string, List<CharacterGrowthSpec>>(StringComparer.Ordinal);
        foreach (CharacterGrowthRow row in tables.TbCharacterGrowth.DataList)
        {
            CharacterGrowthSpec spec = MapCharacterGrowth(row);
            allGrowth.Add(spec);
            growthByKey.Add((row.CharacterId, row.Level), spec);
            if (!curvesRaw.TryGetValue(row.CharacterId, out List<CharacterGrowthSpec>? curve))
            {
                curve = new List<CharacterGrowthSpec>();
                curvesRaw.Add(row.CharacterId, curve);
            }

            curve.Add(spec);
        }

        var curves = new Dictionary<string, IReadOnlyList<CharacterGrowthSpec>>(curvesRaw.Count, StringComparer.Ordinal);
        foreach ((string characterId, List<CharacterGrowthSpec> curve) in curvesRaw)
        {
            curve.Sort(static (left, right) => left.Level.CompareTo(right.Level));
            curves.Add(characterId, new ReadOnlyCollection<CharacterGrowthSpec>(curve.ToArray()));
        }

        CharacterGrowth = new ReadOnlyCollection<CharacterGrowthSpec>(allGrowth.ToArray());
        _characterGrowthByKey = new ReadOnlyDictionary<(string CharacterId, int Level), CharacterGrowthSpec>(growthByKey);
        _characterGrowthCurves = new ReadOnlyDictionary<string, IReadOnlyList<CharacterGrowthSpec>>(curves);
    }

    internal Tables Tables { get; }

    public IReadOnlyDictionary<string, TextEntrySpec> Texts { get; }

    public IReadOnlyDictionary<string, GameplayTagEntrySpec> GameplayTags { get; }

    public IReadOnlyDictionary<string, CueRefSpec> CueRefs { get; }

    public IReadOnlyDictionary<string, ItemCategorySpec> ItemCategories { get; }

    public IReadOnlyDictionary<string, ItemSpec> Items { get; }

    public IReadOnlyDictionary<string, ShopSpec> Shops { get; }

    public IReadOnlyList<CharacterGrowthSpec> CharacterGrowth { get; }

    public GasCatalogSpec ToGasSpec(Func<string, AbilityExecutionCallback?>? executorResolver = null) =>
        GasTableMapper.ToSpec(Tables, executorResolver);

    public BattleEncounterCatalogSpec ToBattleEncounterCatalog() => BattleEncounterMapper.ToSpec(Tables);

    public BattleEncounterSpec ToBattleEncounterSpec(string encounterId) =>
        BattleEncounterMapper.ToEncounterSpec(Tables, encounterId);

    public GameplayTagEntrySpec GetGameplayTag(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!GameplayTags.TryGetValue(id, out GameplayTagEntrySpec? tag))
        {
            throw new KeyNotFoundException($"GameplayTag '{id}' does not exist in TbGameplayTag.");
        }

        return tag;
    }

    public bool TryGetGameplayTag(string id, [NotNullWhen(true)] out GameplayTagEntrySpec? tag)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            tag = null;
            return false;
        }

        return GameplayTags.TryGetValue(id, out tag);
    }

    public CueRefSpec GetCueRef(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!CueRefs.TryGetValue(id, out CueRefSpec? cue))
        {
            throw new KeyNotFoundException($"CueRef '{id}' does not exist in TbCueRef.");
        }

        return cue;
    }

    public bool TryGetCueRef(string id, [NotNullWhen(true)] out CueRefSpec? cue)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            cue = null;
            return false;
        }

        return CueRefs.TryGetValue(id, out cue);
    }

    public ItemCategorySpec GetItemCategory(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!ItemCategories.TryGetValue(id, out ItemCategorySpec? category))
        {
            throw new KeyNotFoundException($"ItemCategory '{id}' does not exist in rpg.TbItemCategory.");
        }

        return category;
    }

    public bool TryGetItemCategory(string id, [NotNullWhen(true)] out ItemCategorySpec? category)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            category = null;
            return false;
        }

        return ItemCategories.TryGetValue(id, out category);
    }

    public ItemSpec GetItem(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!Items.TryGetValue(id, out ItemSpec? item))
        {
            throw new KeyNotFoundException($"Item '{id}' does not exist in rpg.TbItem.");
        }

        return item;
    }

    public bool TryGetItem(string id, [NotNullWhen(true)] out ItemSpec? item)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            item = null;
            return false;
        }

        return Items.TryGetValue(id, out item);
    }

    public ShopSpec GetShop(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!Shops.TryGetValue(id, out ShopSpec? shop))
        {
            throw new KeyNotFoundException($"Shop '{id}' does not exist in rpg.TbShop.");
        }

        return shop;
    }

    public bool TryGetShop(string id, [NotNullWhen(true)] out ShopSpec? shop)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            shop = null;
            return false;
        }

        return Shops.TryGetValue(id, out shop);
    }

    public CharacterGrowthSpec GetCharacterGrowth(string characterId, int level)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(level, 0);

        if (!_characterGrowthByKey.TryGetValue((characterId, level), out CharacterGrowthSpec? growth))
        {
            throw new KeyNotFoundException(
                $"Composite key ('{characterId}', {level}) does not exist in rpg.TbCharacterGrowth.");
        }

        return growth;
    }

    public bool TryGetCharacterGrowth(
        string characterId,
        int level,
        [NotNullWhen(true)] out CharacterGrowthSpec? growth)
    {
        if (string.IsNullOrWhiteSpace(characterId) || level <= 0)
        {
            growth = null;
            return false;
        }

        return _characterGrowthByKey.TryGetValue((characterId, level), out growth);
    }

    public IReadOnlyList<CharacterGrowthSpec> GetCharacterGrowthCurve(string characterId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);

        if (!_characterGrowthCurves.TryGetValue(characterId, out IReadOnlyList<CharacterGrowthSpec>? curve))
        {
            throw new KeyNotFoundException(
                $"Character '{characterId}' has no growth curve rows in rpg.TbCharacterGrowth.");
        }

        return curve;
    }

    public string ResolveText(string key, string lang)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(lang);

        if (!string.Equals(lang, DefaultLanguage, StringComparison.Ordinal))
        {
            throw new NotSupportedException($"Unsupported text language '{lang}'. Supported languages: '{DefaultLanguage}'.");
        }

        if (!Texts.TryGetValue(key, out TextEntrySpec? entry))
        {
            throw new KeyNotFoundException($"Stable text key '{key}' does not exist in l10n.TbText.");
        }

        if (string.IsNullOrWhiteSpace(entry.ZhCn))
        {
            throw new InvalidDataException($"Stable text key '{key}' has blank text for language '{lang}'.");
        }

        return entry.ZhCn;
    }

    public bool TryResolveText(string key, string lang, [NotNullWhen(true)] out string? text)
    {
        if (string.IsNullOrWhiteSpace(key) ||
            !string.Equals(lang, DefaultLanguage, StringComparison.Ordinal) ||
            !Texts.TryGetValue(key, out TextEntrySpec? entry) ||
            string.IsNullOrWhiteSpace(entry.ZhCn))
        {
            text = null;
            return false;
        }

        text = entry.ZhCn;
        return true;
    }

    private static CharacterGrowthSpec MapCharacterGrowth(CharacterGrowthRow row) =>
        new(
            row.CharacterId,
            row.Level,
            row.ExpRequired,
            row.MaxHp,
            row.MaxMp,
            row.Atk,
            row.Def,
            row.Spd);
}
