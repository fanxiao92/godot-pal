namespace Pal.Gameplay.GAS;

/// <summary>
/// Read-only provenance snapshot describing a single active ability grant inside an
/// <see cref="AbilityContainer"/>.
/// </summary>
public readonly record struct AbilityGrantRecord(GrantHandle Handle, string AbilityId, GrantSource Source);
