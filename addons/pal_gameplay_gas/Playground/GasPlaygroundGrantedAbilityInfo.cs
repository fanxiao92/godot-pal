#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable read-only summary of one deduplicated granted ability on a playground unit,
/// exposing all per-source <see cref="AbilityGrantRecord"/> entries and its live
/// <see cref="AbilityContainer.CanActivateAbility"/> pre-check result.
/// </summary>
public sealed class GasPlaygroundGrantedAbilityInfo
{
    public GasPlaygroundGrantedAbilityInfo(
        string abilityId,
        IReadOnlyList<AbilityGrantRecord> grants,
        GasResult canActivate)
    {
        ArgumentNullException.ThrowIfNull(abilityId);
        ArgumentNullException.ThrowIfNull(grants);

        AbilityId = abilityId;
        Grants = grants.Count == 0
            ? ReadOnlyCollection<AbilityGrantRecord>.Empty
            : grants;
        CanActivate = canActivate;
    }

    public string AbilityId { get; }

    public IReadOnlyList<AbilityGrantRecord> Grants { get; }

    public int GrantCount => Grants.Count;

    public GasResult CanActivate { get; }
}
