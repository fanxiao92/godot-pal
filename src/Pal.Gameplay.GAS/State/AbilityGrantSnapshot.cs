namespace Pal.Gameplay.GAS;

/// <summary>
/// Pure-memory immutable snapshot entry capturing a granted ability provenance record
/// without internal <see cref="GrantHandle"/> values.
/// </summary>
public readonly record struct AbilityGrantSnapshot(string AbilityId, GrantSource Source);
