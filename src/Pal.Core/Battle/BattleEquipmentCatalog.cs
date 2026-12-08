namespace Pal.Core.Battle;

public sealed record BattleEquipmentCandidate(int ObjectId, int Price, int? BagCount, int EquippedCount,
    IReadOnlyList<int> EligibleRoleIds, IReadOnlyList<int> StoreIds, IReadOnlyList<BattleEquipmentEffect> NumericSummary)
{
    public bool ProgressReachabilityVerified => false;
    public string Availability => StoreIds.Count == 0 ? "owned_only" : "owned_or_store_quote_progress_unverified";
    public string SummaryMeaning => "Static declared equip-script projection, not a replay or a promise of effective stats; scripts can have additional or conditional effects.";
}
public sealed record BattleEquipmentCatalog(uint? Cash, IReadOnlyList<BattleEquipmentCandidate> Candidates);

public sealed partial class BattleDataRepository
{
    /// <summary>Only actual Item records, present stock/worn copies or matching real store quotes.
    /// Store membership does not establish current story access. No world pathfinding is implied.</summary>
    public BattleEquipmentCatalog GetEquipmentCatalog(BattleSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        var fixedData = Resolve(setup.DataVersion);
        var candidates = new List<BattleEquipmentCandidate>();
        foreach (var record in fixedData.Objects?.Records ?? [])
        {
            if (record.Kind != State.ObjectUnionKind.Item || record.Item is not { IsEquipable: true } item) continue;
            int[] eligible = setup.State.Roles.Select(r => r.RoleId).Where(item.CanRoleEquip).Order().ToArray();
            if (eligible.Length == 0) continue;
            int? bag = setup.State.Inventory is null ? null : setup.State.Inventory.Where(i => i.ItemId == record.ObjectId).Sum(i => i.Amount);
            int worn = setup.State.Roles.Sum(r => r.Equipment.Count(id => id == record.ObjectId));
            int[] stores = fixedData.Content.Stores.Values.Where(s => s.Items.Contains(record.ObjectId) &&
                fixedData.Content.ShopObjects.TryGetValue(record.ObjectId, out var quote) && quote.Price == item.Price)
                .Select(s => s.StoreId).Order().ToArray();
            if (bag.GetValueOrDefault() == 0 && worn == 0 && stores.Length == 0) continue;
            IReadOnlyList<BattleEquipmentEffect> summary = [];
            int entry = fixedData.Objects!.GetScriptSlot(record.ObjectId, 1,
                setup.State.ObjectScripts.ToDictionary(s => (s.ObjectId, s.SlotIndex), s => s.Entry));
            if (entry != 0 && fixedData.Scripts is not null)
                summary = fixedData.Scripts.ResolveEquipmentScript(record.ObjectId, entry, item.EquipableRoleMask).Object.Effects;
            else if (fixedData.Content.EquipmentObjects.TryGetValue(record.ObjectId, out var declared)) summary = declared.Effects;
            candidates.Add(new(record.ObjectId, item.Price, bag, worn, eligible, stores, summary));
        }
        return new(setup.State.Cash, candidates.OrderBy(c => c.ObjectId).ToArray());
    }
}
