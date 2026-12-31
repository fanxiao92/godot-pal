using System.Collections.ObjectModel;
using Pal.Gameplay.TableData;
using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.AI;

/// <summary>Canonical target affiliation of a battle ability.</summary>
public enum BattleAbilityTargetKind
{
    Enemy = 0,
    Ally = 1,
    Self = 2,
}

/// <summary>High-level tactical category derived deterministically from an ability's GAS effects.</summary>
public enum BattleAbilityCategory
{
    Damage = 0,
    Debuff = 1,
    Heal = 2,
    Buff = 3,
    Utility = 4,
}

/// <summary>
/// Immutable read-only decision view of one granted ability on a unit, including live GAS activation
/// eligibility, MP cost, active cooldown steps, and deterministic tactical classification.
/// </summary>
public sealed record BattleAbilityCandidateView(
    string AbilityId,
    bool CanActivate,
    string? UnavailableReason,
    int MpCost,
    int CooldownRemainingSteps,
    BattleAbilityTargetKind TargetKind,
    BattleAbilityCategory Category,
    int BasePower,
    IReadOnlyList<string> GrantedEffectTags)
{
    public bool HasGrantedEffectTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        for (int i = 0; i < GrantedEffectTags.Count; i++)
        {
            if (string.Equals(GrantedEffectTags[i], tag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Immutable read-only decision view of a single combatant inside a <see cref="BattleSnapshotView"/>.
/// Exposes zero mutable runtime references.
/// </summary>
public sealed class BattleUnitView
{
    public BattleUnitView(
        BattleUnitSnapshot snapshot,
        IReadOnlyList<BattleAbilityCandidateView> grantedAbilities)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(grantedAbilities);

        Snapshot = snapshot;

        BattleAbilityCandidateView[] sortedGranted = grantedAbilities.Count == 0
            ? []
            : grantedAbilities.ToArray();
        if (sortedGranted.Length > 1)
        {
            Array.Sort(sortedGranted, static (left, right) => StringComparer.Ordinal.Compare(left.AbilityId, right.AbilityId));
        }

        GrantedAbilities = sortedGranted.Length == 0
            ? ReadOnlyCollection<BattleAbilityCandidateView>.Empty
            : Array.AsReadOnly(sortedGranted);

        var usable = new List<BattleAbilityCandidateView>(sortedGranted.Length);
        for (int i = 0; i < sortedGranted.Length; i++)
        {
            if (sortedGranted[i].CanActivate)
            {
                usable.Add(sortedGranted[i]);
            }
        }

        UsableAbilities = usable.Count == 0
            ? ReadOnlyCollection<BattleAbilityCandidateView>.Empty
            : Array.AsReadOnly(usable.ToArray());

        HpPercent = (int)((long)Math.Max(0, snapshot.CurrentHp) * 100L / Math.Max(1, snapshot.MaxHp));
        ThreatScore = ComputeThreatScore(snapshot);
    }

    public BattleUnitSnapshot Snapshot { get; }

    public string UnitId => Snapshot.UnitId;

    public BattleTeam Team => Snapshot.Team;

    public int FormationSlot => Snapshot.FormationSlot;

    public string DisplayNameKey => Snapshot.DisplayNameKey;

    public string? EnemyId => Snapshot.EnemyId;

    public int EffectiveLevel => Snapshot.EffectiveLevel;

    public string? ActiveAiPolicyId => Snapshot.ActiveAiPolicyId;

    public bool IsAlive => Snapshot.IsAlive;

    public int CurrentHp => Snapshot.CurrentHp;

    public int MaxHp => Snapshot.MaxHp;

    public int HpPercent { get; }

    public int CurrentMp => Snapshot.CurrentMp;

    public int MaxMp => Snapshot.MaxMp;

    public int Atk => Snapshot.Atk;

    public int Mag => Snapshot.Mag;

    public int Def => Snapshot.Def;

    public int Spd => Snapshot.Spd;

    public int Flee => Snapshot.Flee;

    public int ResWind => Snapshot.ResWind;

    public int ResThunder => Snapshot.ResThunder;

    public int ResWater => Snapshot.ResWater;

    public int ResFire => Snapshot.ResFire;

    public int ResEarth => Snapshot.ResEarth;

    public int ResPoison => Snapshot.ResPoison;

    public int ThreatScore { get; }

    public IReadOnlyList<string> ActiveTags => Snapshot.ActiveTags;

    public IReadOnlyList<BattleAbilityCandidateView> GrantedAbilities { get; }

    public IReadOnlyList<BattleAbilityCandidateView> UsableAbilities { get; }

    public bool HasTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        IReadOnlyList<string> tags = Snapshot.ActiveTags;
        for (int i = 0; i < tags.Count; i++)
        {
            if (string.Equals(tags[i], tag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Deterministic pure-integer threat score derived from live combat attributes and active status/buff tags.
    /// </summary>
    public static int ComputeThreatScore(BattleUnitSnapshot unit)
    {
        ArgumentNullException.ThrowIfNull(unit);

        int offensive = Math.Max(unit.Atk, unit.Mag) * 4 + (unit.Atk + unit.Mag) * 2 + unit.Spd;
        int bonus = 0;
        int penalty = 0;

        for (int i = 0; i < unit.ActiveTags.Count; i++)
        {
            string tag = unit.ActiveTags[i];
            if (string.Equals(tag, BattleTagIds.StateBuffFocus, StringComparison.Ordinal))
            {
                bonus += 25;
            }
            else if (string.Equals(tag, BattleTagIds.StateBuffDoubleStrike, StringComparison.Ordinal))
            {
                bonus += 40;
            }
            else if (string.Equals(tag, BattleTagIds.StateBossEnraged, StringComparison.Ordinal))
            {
                bonus += 30;
            }
            else if (string.Equals(tag, BattleTagIds.StateStatusStun, StringComparison.Ordinal))
            {
                penalty += 30;
            }
            else if (string.Equals(tag, BattleTagIds.StateBuffDefending, StringComparison.Ordinal))
            {
                penalty += 15;
            }
        }

        return offensive + bonus - penalty;
    }
}

/// <summary>
/// Immutable read-only battlefield snapshot exposed to <see cref="IBattleDecisionProvider"/> implementations.
/// Captures only decision-relevant state (units, GAS-filtered abilities, item stock/soft reservation,
/// round/wave, and battlefield rule tags) and never exposes mutable <see cref="BattleSession"/> internals.
/// </summary>
public sealed class BattleSnapshotView
{
    private readonly Dictionary<string, BattleUnitView> _unitsById;

    public BattleSnapshotView(
        string encounterId,
        int currentRound,
        int currentWaveIndex,
        int totalWaveCount,
        bool canEscape,
        IReadOnlyList<string> battlefieldRuleTags,
        IReadOnlyList<BattleUnitView> partyUnits,
        IReadOnlyList<BattleUnitView> enemyUnits,
        IReadOnlyList<BattleItemStockState> itemStocks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encounterId);
        ArgumentNullException.ThrowIfNull(battlefieldRuleTags);
        ArgumentNullException.ThrowIfNull(partyUnits);
        ArgumentNullException.ThrowIfNull(enemyUnits);
        ArgumentNullException.ThrowIfNull(itemStocks);

        EncounterId = encounterId;
        CurrentRound = currentRound;
        CurrentWaveIndex = currentWaveIndex;
        TotalWaveCount = totalWaveCount;
        CanEscape = canEscape;

        string[] sortedTags = battlefieldRuleTags.Count == 0 ? [] : battlefieldRuleTags.ToArray();
        if (sortedTags.Length > 1)
        {
            Array.Sort(sortedTags, StringComparer.Ordinal);
        }

        BattlefieldRuleTags = sortedTags.Length == 0
            ? ReadOnlyCollection<string>.Empty
            : Array.AsReadOnly(sortedTags);

        BattleUnitView[] sortedParty = FreezeAndSortUnits(partyUnits);
        BattleUnitView[] sortedEnemies = FreezeAndSortUnits(enemyUnits);

        PartyUnits = sortedParty.Length == 0
            ? ReadOnlyCollection<BattleUnitView>.Empty
            : Array.AsReadOnly(sortedParty);
        EnemyUnits = sortedEnemies.Length == 0
            ? ReadOnlyCollection<BattleUnitView>.Empty
            : Array.AsReadOnly(sortedEnemies);

        var allUnits = new BattleUnitView[sortedParty.Length + sortedEnemies.Length];
        sortedParty.CopyTo(allUnits, 0);
        sortedEnemies.CopyTo(allUnits, sortedParty.Length);
        AllUnits = allUnits.Length == 0
            ? ReadOnlyCollection<BattleUnitView>.Empty
            : Array.AsReadOnly(allUnits);

        _unitsById = new Dictionary<string, BattleUnitView>(allUnits.Length, StringComparer.Ordinal);
        for (int i = 0; i < allUnits.Length; i++)
        {
            _unitsById[allUnits[i].UnitId] = allUnits[i];
        }

        BattleItemStockState[] sortedItems = itemStocks.Count == 0 ? [] : itemStocks.ToArray();
        if (sortedItems.Length > 1)
        {
            Array.Sort(sortedItems, static (left, right) => StringComparer.Ordinal.Compare(left.ItemId, right.ItemId));
        }

        ItemStocks = sortedItems.Length == 0
            ? ReadOnlyCollection<BattleItemStockState>.Empty
            : Array.AsReadOnly(sortedItems);
    }

    public string EncounterId { get; }

    public int CurrentRound { get; }

    public int CurrentWaveIndex { get; }

    public int TotalWaveCount { get; }

    public bool CanEscape { get; }

    public IReadOnlyList<string> BattlefieldRuleTags { get; }

    public IReadOnlyList<BattleUnitView> PartyUnits { get; }

    public IReadOnlyList<BattleUnitView> EnemyUnits { get; }

    public IReadOnlyList<BattleUnitView> AllUnits { get; }

    public IReadOnlyList<BattleItemStockState> ItemStocks { get; }

    public bool HasBattlefieldRuleTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        for (int i = 0; i < BattlefieldRuleTags.Count; i++)
        {
            if (string.Equals(BattlefieldRuleTags[i], tag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public BattleUnitView GetUnit(string unitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitId);
        if (!_unitsById.TryGetValue(unitId, out BattleUnitView? unit))
        {
            throw new KeyNotFoundException($"Battle unit '{unitId}' does not exist in this snapshot.");
        }

        return unit;
    }

    public bool TryGetUnit(string unitId, out BattleUnitView? unit)
    {
        if (!string.IsNullOrWhiteSpace(unitId) && _unitsById.TryGetValue(unitId, out unit))
        {
            return true;
        }

        unit = null;
        return false;
    }

    public IReadOnlyList<BattleUnitView> GetAliveUnits(BattleTeam team)
    {
        IReadOnlyList<BattleUnitView> pool = team == BattleTeam.Party ? PartyUnits : EnemyUnits;
        var alive = new List<BattleUnitView>(pool.Count);
        for (int i = 0; i < pool.Count; i++)
        {
            if (pool[i].IsAlive)
            {
                alive.Add(pool[i]);
            }
        }

        return alive.Count == 0
            ? ReadOnlyCollection<BattleUnitView>.Empty
            : Array.AsReadOnly(alive.ToArray());
    }

    public IReadOnlyList<BattleUnitView> GetAliveAllies(BattleTeam actorTeam)
        => GetAliveUnits(actorTeam);

    public IReadOnlyList<BattleUnitView> GetAliveOpponents(BattleTeam actorTeam)
        => GetAliveUnits(actorTeam == BattleTeam.Party ? BattleTeam.Enemy : BattleTeam.Party);

    private static BattleUnitView[] FreezeAndSortUnits(IReadOnlyList<BattleUnitView> source)
    {
        if (source.Count == 0)
        {
            return [];
        }

        BattleUnitView[] copy = source.ToArray();
        if (copy.Length > 1)
        {
            Array.Sort(copy, CompareCanonicalUnitOrder);
        }

        return copy;
    }

    internal static int CompareCanonicalUnitOrder(BattleUnitView left, BattleUnitView right)
    {
        int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
        return slotCmp != 0
            ? slotCmp
            : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
    }
}
