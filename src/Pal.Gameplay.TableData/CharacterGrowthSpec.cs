namespace Pal.Gameplay.TableData;

/// <summary>Canonical GAS attribute identifiers aligned with <see cref="CharacterGrowthSpec"/> columns.</summary>
public static class CharacterGrowthAttributeIds
{
    public const string MaxHp = "MaxHP";
    public const string MaxMp = "MaxMP";
    public const string Attack = "ATK";
    public const string MagicPower = "MagicPower";
    public const string Defense = "DEF";
    public const string Dexterity = "Dexterity";
    public const string FleeRate = "FleeRate";
}

/// <summary>
/// Immutable, read-only character level growth snapshot keyed by natural composite key
/// (<see cref="CharacterId"/>, <see cref="Level"/>).
/// </summary>
public sealed record CharacterGrowthSpec(
    string CharacterId,
    string CharacterNameKey,
    int Level,
    int ExpToNext,
    int MaxHp,
    int MaxMp,
    int Attack,
    int MagicPower,
    int Defense,
    int Dexterity,
    int FleeRate,
    IReadOnlyList<string> UnlockAbilityIds,
    IReadOnlyDictionary<string, double> BaseAttributes);
