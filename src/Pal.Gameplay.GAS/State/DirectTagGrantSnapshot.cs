namespace Pal.Gameplay.GAS;

/// <summary>
/// Pure-memory immutable snapshot entry capturing a direct <see cref="GameplayTag"/> grant
/// (excluding effect-derived tags and internal <see cref="GrantHandle"/> values).
/// </summary>
public readonly record struct DirectTagGrantSnapshot(GameplayTag Tag, GrantSource Source);
