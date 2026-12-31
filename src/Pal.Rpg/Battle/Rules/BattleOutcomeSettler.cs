using System.Collections.ObjectModel;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Battle.Rules;

/// <summary>
/// Deterministic post-battle outcome settlement service extracted from <see cref="BattleOutcomeSnapshot"/>.
/// Aggregates defeated enemy rewards, rolls loot pools via the session's <see cref="BattleRandom"/>,
/// merges director bonus items, and exports canonical post-battle party GAS state snapshots.
/// </summary>
internal static class BattleOutcomeSettler
{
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

        orderedParty.Sort(BattleUnit.CompareCanonicalOrder);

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
}
