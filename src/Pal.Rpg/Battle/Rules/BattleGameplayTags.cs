using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Battle.Rules;

/// <summary>
/// Pre-parsed immutable <see cref="GameplayTag"/> instances for hot-path battle rules checks,
/// avoiding repeated string splitting and parsing inside per-action combat loops.
/// </summary>
internal static class BattleGameplayTags
{
    internal static readonly GameplayTag StateStatusPoison = GameplayTag.Parse(BattleTagIds.StateStatusPoison);
    internal static readonly GameplayTag StateStatusStun = GameplayTag.Parse(BattleTagIds.StateStatusStun);
    internal static readonly GameplayTag StateBuffFocus = GameplayTag.Parse(BattleTagIds.StateBuffFocus);
    internal static readonly GameplayTag StateBuffDoubleStrike = GameplayTag.Parse(BattleTagIds.StateBuffDoubleStrike);
    internal static readonly GameplayTag StateBuffDefending = GameplayTag.Parse(BattleTagIds.StateBuffDefending);
    internal static readonly GameplayTag StateBossEnraged = GameplayTag.Parse(BattleTagIds.StateBossEnraged);

    internal static readonly GameplayTag BattleImmuneElementWind = GameplayTag.Parse(BattleTagIds.BattleImmuneElementWind);
    internal static readonly GameplayTag BattleImmuneElementThunder = GameplayTag.Parse(BattleTagIds.BattleImmuneElementThunder);
    internal static readonly GameplayTag BattleImmuneElementWater = GameplayTag.Parse(BattleTagIds.BattleImmuneElementWater);
    internal static readonly GameplayTag BattleImmuneElementFire = GameplayTag.Parse(BattleTagIds.BattleImmuneElementFire);
    internal static readonly GameplayTag BattleImmuneElementEarth = GameplayTag.Parse(BattleTagIds.BattleImmuneElementEarth);
    internal static readonly GameplayTag BattleImmuneElementPoison = GameplayTag.Parse(BattleTagIds.BattleImmuneElementPoison);

    internal static readonly GameplayTag BattleWeaknessElementWind = GameplayTag.Parse(BattleTagIds.BattleWeaknessElementWind);
    internal static readonly GameplayTag BattleWeaknessElementThunder = GameplayTag.Parse(BattleTagIds.BattleWeaknessElementThunder);
    internal static readonly GameplayTag BattleWeaknessElementWater = GameplayTag.Parse(BattleTagIds.BattleWeaknessElementWater);
    internal static readonly GameplayTag BattleWeaknessElementFire = GameplayTag.Parse(BattleTagIds.BattleWeaknessElementFire);
    internal static readonly GameplayTag BattleWeaknessElementEarth = GameplayTag.Parse(BattleTagIds.BattleWeaknessElementEarth);
    internal static readonly GameplayTag BattleWeaknessElementPoison = GameplayTag.Parse(BattleTagIds.BattleWeaknessElementPoison);

    internal static readonly GameplayTag BattleResistElementWind = GameplayTag.Parse(BattleTagIds.BattleResistElementWind);
    internal static readonly GameplayTag BattleResistElementThunder = GameplayTag.Parse(BattleTagIds.BattleResistElementThunder);
    internal static readonly GameplayTag BattleResistElementWater = GameplayTag.Parse(BattleTagIds.BattleResistElementWater);
    internal static readonly GameplayTag BattleResistElementFire = GameplayTag.Parse(BattleTagIds.BattleResistElementFire);
    internal static readonly GameplayTag BattleResistElementEarth = GameplayTag.Parse(BattleTagIds.BattleResistElementEarth);
    internal static readonly GameplayTag BattleResistElementPoison = GameplayTag.Parse(BattleTagIds.BattleResistElementPoison);

    internal static (GameplayTag? ImmuneTag, GameplayTag? WeaknessTag, GameplayTag? ResistTag) GetElementOverrideTags(
        BattleElement element)
        => element switch
        {
            BattleElement.Wind => (BattleImmuneElementWind, BattleWeaknessElementWind, BattleResistElementWind),
            BattleElement.Thunder => (BattleImmuneElementThunder, BattleWeaknessElementThunder, BattleResistElementThunder),
            BattleElement.Water => (BattleImmuneElementWater, BattleWeaknessElementWater, BattleResistElementWater),
            BattleElement.Fire => (BattleImmuneElementFire, BattleWeaknessElementFire, BattleResistElementFire),
            BattleElement.Earth => (BattleImmuneElementEarth, BattleWeaknessElementEarth, BattleResistElementEarth),
            BattleElement.Poison => (BattleImmuneElementPoison, BattleWeaknessElementPoison, BattleResistElementPoison),
            _ => (null, null, null),
        };
}
