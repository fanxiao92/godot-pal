using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Battle.Rules;

/// <summary>Immutable merged loot drop entry sorted by <see cref="ItemId"/>.</summary>
public sealed record BattleLootDropEntry(string ItemId, int Quantity);

/// <summary>Immutable post-battle state and exported GAS snapshot for a single party member.</summary>
public sealed record BattlePartyMemberOutcome(
    string UnitId,
    int FormationSlot,
    bool IsAlive,
    int CurrentHp,
    int MaxHp,
    int CurrentMp,
    int MaxMp,
    GasRuntimeStateSnapshot GasRuntimeStateSnapshot);

/// <summary>
/// Immutable, pure-memory terminal battle outcome snapshot automatically settled and cached
/// when a <see cref="BattleSession"/> ends. Contains zero live GAS or inventory references.
/// </summary>
public sealed class BattleOutcomeSnapshot
{
    public BattleOutcomeSnapshot(
        BattleOutcome outcome,
        string encounterId,
        int totalRounds,
        int finalWaveIndex,
        ulong finalRandomState,
        IEnumerable<BattlePartyMemberOutcome>? partyMembers,
        IEnumerable<BattleItemStockState>? remainingItemStock,
        int expReward,
        int goldReward,
        IEnumerable<BattleLootDropEntry>? lootDrops,
        string? terminationReason = null)
    {
        Outcome = outcome;
        EncounterId = encounterId ?? string.Empty;
        TotalRounds = totalRounds;
        FinalWaveIndex = finalWaveIndex;
        FinalRandomState = finalRandomState;
        PartyMembers = FreezeList(partyMembers);
        RemainingItemStock = FreezeList(remainingItemStock);
        ExpReward = Math.Max(0, expReward);
        GoldReward = Math.Max(0, goldReward);
        LootDrops = FreezeList(lootDrops);
        TerminationReason = terminationReason;
    }

    public BattleOutcome Outcome { get; }

    public string EncounterId { get; }

    public int TotalRounds { get; }

    public int FinalWaveIndex { get; }

    public ulong FinalRandomState { get; }

    public IReadOnlyList<BattlePartyMemberOutcome> PartyMembers { get; }

    public IReadOnlyList<BattleItemStockState> RemainingItemStock { get; }

    public int ExpReward { get; }

    public int GoldReward { get; }

    public IReadOnlyList<BattleLootDropEntry> LootDrops { get; }

    public string? TerminationReason { get; }

    public bool TryGetPartyMemberGasState(string unitId, out GasRuntimeStateSnapshot? snapshot)
    {
        if (!string.IsNullOrWhiteSpace(unitId))
        {
            for (int i = 0; i < PartyMembers.Count; i++)
            {
                if (string.Equals(PartyMembers[i].UnitId, unitId, StringComparison.Ordinal))
                {
                    snapshot = PartyMembers[i].GasRuntimeStateSnapshot;
                    return true;
                }
            }
        }

        snapshot = null;
        return false;
    }

    internal static BattleOutcomeSnapshot Settle(
        BattleSession session,
        BattleOutcome outcome,
        int totalRounds,
        string? terminationReason)
    {
        int expReward = 0;
        int goldReward = 0;
        IReadOnlyList<BattleLootDropEntry> lootDrops = ReadOnlyCollection<BattleLootDropEntry>.Empty;

        if (outcome == BattleOutcome.Victory)
        {
            BattleRandom rng = session.Random;
            var dropsByItemId = new Dictionary<string, int>(StringComparer.Ordinal);

            // 1. Defeated enemies (in deterministic defeat order across all waves and reinforcements)
            IReadOnlyList<BattleEnemySpec> defeatedEnemies = session.DefeatedEnemySpecs;
            for (int i = 0; i < defeatedEnemies.Count; i++)
            {
                BattleEnemySpec enemy = defeatedEnemies[i];
                expReward = checked(expReward + Math.Max(0, enemy.ExpReward));
                goldReward = checked(goldReward + Math.Max(0, enemy.GoldReward));

                if (enemy.LootPool is not null)
                {
                    RollLootPool(enemy.LootPool, rng, ref goldReward, dropsByItemId);
                }
            }

            // 2. Active encounter bonus loot pool (respects SwapBonusLootPoolAction)
            if (session.ActiveBonusLootPool is not null)
            {
                RollLootPool(session.ActiveBonusLootPool, rng, ref goldReward, dropsByItemId);
            }

            // 3. Director GrantBonusItemAction grants (merged deterministically)
            IReadOnlyDictionary<string, int> bonusItems = session.BonusItemsGranted;
            if (bonusItems.Count > 0)
            {
                string[] bonusKeys = new string[bonusItems.Count];
                int idx = 0;
                foreach (string key in bonusItems.Keys)
                {
                    bonusKeys[idx++] = key;
                }

                Array.Sort(bonusKeys, StringComparer.Ordinal);
                for (int i = 0; i < bonusKeys.Length; i++)
                {
                    string itemId = bonusKeys[i];
                    int qty = bonusItems[itemId];
                    if (qty > 0 && !string.IsNullOrWhiteSpace(itemId))
                    {
                        dropsByItemId.TryGetValue(itemId, out int existing);
                        dropsByItemId[itemId] = checked(existing + qty);
                    }
                }
            }

            // 4. Sort merged loot drops strictly by ItemId ordinal ascending
            if (dropsByItemId.Count > 0)
            {
                string[] itemIds = new string[dropsByItemId.Count];
                int idx = 0;
                foreach (string key in dropsByItemId.Keys)
                {
                    itemIds[idx++] = key;
                }

                Array.Sort(itemIds, StringComparer.Ordinal);
                var sortedDrops = new BattleLootDropEntry[itemIds.Length];
                for (int i = 0; i < itemIds.Length; i++)
                {
                    sortedDrops[i] = new BattleLootDropEntry(itemIds[i], dropsByItemId[itemIds[i]]);
                }

                lootDrops = Array.AsReadOnly(sortedDrops);
            }
        }

        // Export post-battle party member states in canonical (FormationSlot asc, UnitId ordinal asc) order.
        IReadOnlyList<BattleUnit> runtimeParty = session.GetRuntimePartyUnits();
        var orderedParty = new List<BattleUnit>(runtimeParty.Count);
        for (int i = 0; i < runtimeParty.Count; i++)
        {
            orderedParty.Add(runtimeParty[i]);
        }

        orderedParty.Sort(static (left, right) =>
        {
            int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
            return slotCmp != 0
                ? slotCmp
                : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
        });

        var partyOutcomes = new BattlePartyMemberOutcome[orderedParty.Count];
        for (int i = 0; i < orderedParty.Count; i++)
        {
            BattleUnit member = orderedParty[i];
            partyOutcomes[i] = new BattlePartyMemberOutcome(
                member.UnitId,
                member.FormationSlot,
                member.IsAlive,
                member.CurrentHp,
                member.MaxHp,
                member.CurrentMp,
                member.MaxMp,
                session.ExportPartyMemberGasState(member.UnitId));
        }

        IReadOnlyList<BattleItemStockState> remainingStock = session.GetItemStockStates();

        return new BattleOutcomeSnapshot(
            outcome,
            session.Setup.Encounter!.EncounterId,
            totalRounds,
            session.CurrentWaveIndex,
            session.RandomState,
            partyOutcomes,
            remainingStock,
            expReward,
            goldReward,
            lootDrops,
            terminationReason);
    }

    private static void RollLootPool(
        LootPoolSpec pool,
        BattleRandom rng,
        ref int totalGold,
        Dictionary<string, int> dropsByItemId)
    {
        totalGold = checked(totalGold + Math.Max(0, pool.GuaranteedGold));

        if (pool.RollCount <= 0 || pool.Entries.Count == 0 || pool.TotalWeight <= 0)
        {
            return;
        }

        for (int r = 0; r < pool.RollCount; r++)
        {
            int roll = rng.NextInt(0, pool.TotalWeight);
            int cumulative = 0;
            LootDropEntrySpec? chosen = null;

            for (int i = 0; i < pool.Entries.Count; i++)
            {
                LootDropEntrySpec entry = pool.Entries[i];
                if (entry is null || entry.Weight <= 0)
                {
                    continue;
                }

                cumulative += entry.Weight;
                if (roll < cumulative)
                {
                    chosen = entry;
                    break;
                }
            }

            if (chosen is null || string.IsNullOrWhiteSpace(chosen.ItemId))
            {
                continue;
            }

            int minQty = Math.Max(0, chosen.MinQuantity);
            int maxQty = Math.Max(minQty, chosen.MaxQuantity);
            int quantity = maxQty == minQty
                ? minQty
                : rng.NextInt(minQty, checked(maxQty + 1));

            if (quantity > 0)
            {
                dropsByItemId.TryGetValue(chosen.ItemId, out int existing);
                dropsByItemId[chosen.ItemId] = checked(existing + quantity);
            }
        }
    }

    private static IReadOnlyList<T> FreezeList<T>(IEnumerable<T>? source)
    {
        if (source is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        T[] copy = source.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(copy);
    }
}
