#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable read-only tag grant entry exposed by <see cref="GasPlaygroundUnitSnapshot"/>,
/// distinguishing direct tag grants from tags derived from active effects.
/// </summary>
public sealed record GasPlaygroundTagGrantInfo(
    GrantHandle Handle,
    GameplayTag Tag,
    GrantSource Source,
    bool IsDirectGrant);
