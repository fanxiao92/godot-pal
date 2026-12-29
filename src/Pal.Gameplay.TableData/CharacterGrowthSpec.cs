namespace Pal.Gameplay.TableData;

/// <summary>
/// Immutable, read-only character level growth snapshot keyed by natural composite key
/// (<see cref="CharacterId"/>, <see cref="Level"/>).
/// </summary>
public sealed record CharacterGrowthSpec(
    string CharacterId,
    int Level,
    int ExpRequired,
    int MaxHp,
    int MaxMp,
    int Atk,
    int Def,
    int Spd);
