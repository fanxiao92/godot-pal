namespace Pal.Gameplay.GAS;

/// <summary>
/// Read-only provenance snapshot describing a single active tag grant inside a <see cref="GameplayTagSet"/>.
/// </summary>
public readonly record struct TagGrantRecord(GrantHandle Handle, GameplayTag Tag, GrantSource Source);