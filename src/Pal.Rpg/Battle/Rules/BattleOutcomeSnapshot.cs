using Pal.Gameplay.GAS;
using Pal.Rpg.Battle.Setup;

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
        PartyMembers = BattleSetupCollectionHelper.FreezeList(partyMembers);
        RemainingItemStock = BattleSetupCollectionHelper.FreezeList(remainingItemStock);
        ExpReward = Math.Max(0, expReward);
        GoldReward = Math.Max(0, goldReward);
        LootDrops = BattleSetupCollectionHelper.FreezeList(lootDrops);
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
}
