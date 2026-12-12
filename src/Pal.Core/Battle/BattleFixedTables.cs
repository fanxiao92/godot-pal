using System.Text.Json;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Battle;

// This transport is a separate versioned fixed package, never part of BattleSetup.
internal sealed record BattleDataEnvelope(int FormatVersion, string DataVersion, BattleFixedTables? Tables);
internal sealed record BattleScriptPackage(string IndexText, IReadOnlyDictionary<string, string> EventTexts);
internal sealed record BattleDialogueBlock(int StartMessageId, int EndMessageId, IReadOnlyList<string?> Parts);
internal sealed record BattleFixedTables(BattleContentTables Content,
    BattleScriptPackage? Scripts, string? Language, IReadOnlyList<BattleDialogueBlock>? Dialogue,
    IReadOnlyList<ObjectUnionRecord>? Objects, IReadOnlyList<ClassicBattleEnemy> EnemyTemplates,
    IReadOnlyList<int>? BattlefieldMagicEffects, IReadOnlyList<int>? StoreZeroItems)
{
    internal static BattleFixedTables Capture(BattleFixedData data)
    {
        BattleScriptPackage? scripts = null;
        if (data.Scripts is not null)
        {
            var texts = data.Scripts.CaptureTexts();
            static string CanonicalJson(string text)
            {
                using var document = JsonDocument.Parse(text);
                return BattleSetupJson.Canonical(document.RootElement);
            }
            scripts = new(CanonicalJson(texts.IndexText), texts.EventTexts.ToDictionary(
                pair => pair.Key, pair => CanonicalJson(pair.Value), StringComparer.Ordinal));
        }
        return new(BattleContentTables.Capture(data.Content), scripts, data.Language?.Language,
            data.Language?.CaptureBlocks().Select(block => new BattleDialogueBlock(block.StartMessageId,
                block.EndMessageId, block.Parts.Select(part => part.IsClear ? null : part.Text).ToArray())).ToArray(),
            data.Objects?.Records, data.EnemyTemplates.CaptureRecords(), data.BattlefieldMagicEffects, data.StoreZeroItems);
    }

    internal BattleFixedData Restore() => new(Content.Restore(),
        Scripts is null ? null : TriggerEventCollection.Parse(Scripts.IndexText, Scripts.EventTexts),
        Language is null ? null : new DialogueLanguagePackage(Language,
            (Dialogue ?? throw new InvalidDataException("Battle data package has no dialogue table."))
            .Select(block => new DialogueMessageBlock(block.StartMessageId, block.EndMessageId,
                block.Parts.Select(part => part is null ? DialogueMessagePart.Clear : DialogueMessagePart.FromText(part))))),
        Objects is null ? null : new RuntimeObjectUnionTable(Objects), EnemyTemplates, BattlefieldMagicEffects, StoreZeroItems);
}

internal sealed record BattleContentTables(IReadOnlyList<BattleRoleSnapshot> Roles,
    IReadOnlyList<ClassicBattlePlayer> Players, IReadOnlyDictionary<int, ClassicBattleGrowthData> Growth,
    IReadOnlyDictionary<int, IReadOnlyList<ClassicBattleEnemy>> Teams,
    IReadOnlyList<IReadOnlyList<int>> RoleEquipment, IReadOnlyList<BattleEquipmentObject> EquipmentObjects,
    IReadOnlyList<int> PanelDeclaredRoles, IReadOnlyList<InventorySlot> Inventory,
    IReadOnlyList<BattleEquipMenuBinding> EquipMenu, IReadOnlyList<BattleUseMenuBinding> UseMenu,
    IReadOnlyList<BattleMagicMenuBinding> MagicMenu, IReadOnlyList<BattleShopObjectBinding> ShopObjects,
    IReadOnlyList<BattleShopStoreBinding> Stores, uint? Cash, IReadOnlyList<BattleMagicRecord> Magics, bool IsFullRoster,
    IReadOnlyList<int>? BoundEquipmentBattleSpriteIds = null)
{
    internal static BattleContentTables Capture(TriggerBattleContent content) => new(
        content.InitialRoles.Values.OrderBy(r => r.RoleId).ToArray(), content.Players, content.GrowthByRole,
        content.EnemyTeams, content.RoleEquipment, content.EquipmentObjects.Values.OrderBy(e => e.ObjectId).ToArray(),
        content.PanelDeclaredRoles.Order().ToArray(), content.InitialInventory, content.EquipMenu, content.UseMenu,
        content.MagicMenu, content.ShopObjects.Values.OrderBy(s => s.ObjectId).ToArray(),
        content.Stores.Values.OrderBy(s => s.StoreId).ToArray(), content.InitialCash,
        content.CreateMagicTable().CaptureRecords(), content.IsFullRoster,
        content.BoundEquipmentBattleSpriteIds.Count == 0 ? null : content.BoundEquipmentBattleSpriteIds.Order().ToArray());

    internal TriggerBattleContent Restore() => new(Roles, Players, Growth, Teams, RoleEquipment,
        EquipmentObjects, PanelDeclaredRoles, Inventory, EquipMenu, UseMenu, MagicMenu, ShopObjects,
        Stores, Cash, Magics, IsFullRoster, BoundEquipmentBattleSpriteIds);
}
