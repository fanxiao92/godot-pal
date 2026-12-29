using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Gameplay.TableData;

/// <summary>Immutable snapshot of an l10n.TbText row.</summary>
public sealed record TextEntrySpec(string Key, string ZhCn);

/// <summary>Immutable snapshot of a TbGameplayTag row.</summary>
public sealed record GameplayTagEntrySpec(string Id, string NameKey);

/// <summary>Immutable snapshot of a TbCueRef row with normalized res:// path.</summary>
public sealed record CueRefSpec(
    string Id,
    string NameKey,
    string AssetPath,
    string AssetResPath);

/// <summary>Immutable snapshot of an rpg.TbItemCategory open-set category row.</summary>
public sealed record ItemCategorySpec(
    string Id,
    string NameKey,
    int DefaultMaxStack);

/// <summary>Immutable snapshot of an rpg.TbItem row with resolved category metadata and res:// icon path.</summary>
public sealed record ItemSpec(
    string Id,
    string NameKey,
    string DescKey,
    string CategoryId,
    ItemCategorySpec Category,
    ItemRarity Rarity,
    ItemFlags Flags,
    int MaxStack,
    int BuyPrice,
    int SellPrice,
    string IconPath,
    string IconResPath,
    string? UseEffectId);

/// <summary>Immutable snapshot of an rpg.TbShop row.</summary>
public sealed record ShopSpec(
    string Id,
    string NameKey,
    string DescKey,
    int BuyRatePercent,
    int SellRatePercent,
    IReadOnlyList<string> StockItemIds);
