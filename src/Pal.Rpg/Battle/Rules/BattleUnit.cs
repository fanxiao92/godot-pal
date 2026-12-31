using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Battle.Rules;

/// <summary>Instance-scoped mutable combatant runtime container owned by a single <see cref="BattleSession"/>.</summary>
internal sealed class BattleUnit
{
    public BattleUnit(
        string unitId,
        BattleTeam team,
        int formationSlot,
        string displayNameKey,
        AbilitySystem abilitySystem,
        string? enemyId = null,
        int effectiveLevel = 1,
        string? activeAiPolicyId = null,
        BattleEnemySpec? enemySpec = null)
    {
        UnitId = unitId;
        Team = team;
        FormationSlot = formationSlot;
        DisplayNameKey = displayNameKey;
        AbilitySystem = abilitySystem;
        EnemyId = enemyId;
        EffectiveLevel = effectiveLevel;
        ActiveAiPolicyId = activeAiPolicyId;
        EnemySpec = enemySpec;
    }

    public string UnitId { get; }

    public BattleTeam Team { get; }

    public int FormationSlot { get; }

    public string DisplayNameKey { get; }

    public AbilitySystem AbilitySystem { get; }

    public string? EnemyId { get; }

    public int EffectiveLevel { get; }

    public string? ActiveAiPolicyId { get; set; }

    public BattleEnemySpec? EnemySpec { get; }

    public int CurrentHp => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.Hp, 0);

    public int MaxHp
    {
        get
        {
            if (AbilitySystem.Attributes.Contains(BattleAttributeIds.MaxHp))
            {
                return Math.Max(1, BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.MaxHp, 1));
            }

            return Math.Max(1, CurrentHp);
        }
    }

    public int CurrentMp => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.Mp, 0);

    public int MaxMp => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.MaxMp, CurrentMp);

    public int Atk => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.Atk, 0);

    public int Mag => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.Mag, 0);

    public int Def => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.Def, 0);

    public int Spd => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.Spd, 0);

    public int Flee => BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.Flee, 0);

    public bool IsAlive => CurrentHp > 0;

    public bool HasTag(GameplayTag tag)
        => AbilitySystem.Tags.HasTag(tag);

    public bool HasTag(string tagString)
        => GameplayTag.TryParse(tagString, out GameplayTag tag) && AbilitySystem.Tags.HasTag(tag);

    internal static int CompareCanonicalOrder(BattleUnit left, BattleUnit right)
    {
        int slotCmp = left.FormationSlot.CompareTo(right.FormationSlot);
        return slotCmp != 0
            ? slotCmp
            : StringComparer.Ordinal.Compare(left.UnitId, right.UnitId);
    }

    public BattleUnitSnapshot ToSnapshot()
    {
        IReadOnlyList<GameplayTag> rawTags = AbilitySystem.Tags.GetActiveTags();
        string[] sortedTags;
        if (rawTags.Count == 0)
        {
            sortedTags = [];
        }
        else
        {
            sortedTags = new string[rawTags.Count];
            for (int i = 0; i < rawTags.Count; i++)
            {
                sortedTags[i] = rawTags[i].Value;
            }

            Array.Sort(sortedTags, StringComparer.Ordinal);
        }

        IReadOnlyList<ActiveEffectInstance> activeEffects = AbilitySystem.Effects.GetActiveEffects();

        return new BattleUnitSnapshot(
            UnitId,
            Team,
            FormationSlot,
            DisplayNameKey,
            EnemyId,
            EffectiveLevel,
            ActiveAiPolicyId,
            IsAlive,
            CurrentHp,
            MaxHp,
            CurrentMp,
            MaxMp,
            Atk,
            Mag,
            Def,
            Spd,
            Flee,
            BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.ResWind, 0),
            BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.ResThunder, 0),
            BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.ResWater, 0),
            BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.ResFire, 0),
            BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.ResEarth, 0),
            BattleFormulas.ReadIntAttribute(AbilitySystem, BattleAttributeIds.ResPoison, 0),
            Array.AsReadOnly(sortedTags),
            activeEffects);
    }
}
