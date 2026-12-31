namespace Pal.Gameplay.TableData;

/// <summary>Canonical Release 2.0 godot-pal battle attribute identifiers backed by gas.TbAttribute.</summary>
public static class BattleAttributeIds
{
    public const string CombatDefaultAttributeSetId = "combat_default";

    public const string MaxHp = "MaxHP";
    public const string Hp = "HP";
    public const string MaxMp = "MaxMP";
    public const string Mp = "MP";
    public const string Atk = "ATK";
    public const string Mag = "MAG";
    public const string Def = "DEF";
    public const string Spd = "SPD";
    public const string Flee = "FLEE";

    public const string ResWind = "RES_WIND";
    public const string ResThunder = "RES_THUNDER";
    public const string ResWater = "RES_WATER";
    public const string ResFire = "RES_FIRE";
    public const string ResEarth = "RES_EARTH";
    public const string ResPoison = "RES_POISON";

    public const int MinResistanceValue = 0;
    public const int MaxResistanceValue = 100;

    private static readonly IReadOnlyList<string> CanonicalCombatAttributesInternal = Array.AsReadOnly(
    [
        MaxHp,
        Hp,
        MaxMp,
        Mp,
        Atk,
        Mag,
        Def,
        Spd,
        Flee,
        ResWind,
        ResThunder,
        ResWater,
        ResFire,
        ResEarth,
        ResPoison,
    ]);

    private static readonly IReadOnlyList<string> ResistanceAttributesInternal = Array.AsReadOnly(
    [
        ResWind,
        ResThunder,
        ResWater,
        ResFire,
        ResEarth,
        ResPoison,
    ]);

    public static IReadOnlyList<string> CanonicalCombatAttributes => CanonicalCombatAttributesInternal;

    public static IReadOnlyList<string> ResistanceAttributes => ResistanceAttributesInternal;

    public static bool IsResistanceAttribute(string? attributeId)
    {
        if (string.IsNullOrWhiteSpace(attributeId))
        {
            return false;
        }

        return string.Equals(attributeId, ResWind, StringComparison.OrdinalIgnoreCase)
            || string.Equals(attributeId, ResThunder, StringComparison.OrdinalIgnoreCase)
            || string.Equals(attributeId, ResWater, StringComparison.OrdinalIgnoreCase)
            || string.Equals(attributeId, ResFire, StringComparison.OrdinalIgnoreCase)
            || string.Equals(attributeId, ResEarth, StringComparison.OrdinalIgnoreCase)
            || string.Equals(attributeId, ResPoison, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Canonical Release 2.0 battle GameplayTag identifiers backed by TbGameplayTag.</summary>
public static class BattleTagIds
{
    public const string StateStatusPoison = "State.Status.Poison";
    public const string StateStatusStun = "State.Status.Stun";
    public const string StateBuffFocus = "State.Buff.Focus";
    public const string StateBuffDoubleStrike = "State.Buff.DoubleStrike";
    public const string StateBuffDefending = "State.Buff.Defending";
    public const string StateBossEnraged = "State.Boss.Enraged";

    public const string BattleRuleNoEscape = "Battle.Rule.NoEscape";
    public const string BattleRuleBossEncounter = "Battle.Rule.BossEncounter";
    public const string BattleRuleNoItem = "Battle.Rule.NoItem";

    public const string AbilityElementWind = "Ability.Element.Wind";
    public const string AbilityElementThunder = "Ability.Element.Thunder";
    public const string AbilityElementWater = "Ability.Element.Water";
    public const string AbilityElementFire = "Ability.Element.Fire";
    public const string AbilityElementEarth = "Ability.Element.Earth";
    public const string AbilityElementPoison = "Ability.Element.Poison";
    public const string AbilityElementHeal = "Ability.Element.Heal";

    public const string BattleImmuneElementWind = "Battle.Immune.Element.Wind";
    public const string BattleImmuneElementThunder = "Battle.Immune.Element.Thunder";
    public const string BattleImmuneElementWater = "Battle.Immune.Element.Water";
    public const string BattleImmuneElementFire = "Battle.Immune.Element.Fire";
    public const string BattleImmuneElementEarth = "Battle.Immune.Element.Earth";
    public const string BattleImmuneElementPoison = "Battle.Immune.Element.Poison";

    public const string BattleWeaknessElementWind = "Battle.Weakness.Element.Wind";
    public const string BattleWeaknessElementThunder = "Battle.Weakness.Element.Thunder";
    public const string BattleWeaknessElementWater = "Battle.Weakness.Element.Water";
    public const string BattleWeaknessElementFire = "Battle.Weakness.Element.Fire";
    public const string BattleWeaknessElementEarth = "Battle.Weakness.Element.Earth";
    public const string BattleWeaknessElementPoison = "Battle.Weakness.Element.Poison";

    public const string BattleResistElementWind = "Battle.Resist.Element.Wind";
    public const string BattleResistElementThunder = "Battle.Resist.Element.Thunder";
    public const string BattleResistElementWater = "Battle.Resist.Element.Water";
    public const string BattleResistElementFire = "Battle.Resist.Element.Fire";
    public const string BattleResistElementEarth = "Battle.Resist.Element.Earth";
    public const string BattleResistElementPoison = "Battle.Resist.Element.Poison";
}
