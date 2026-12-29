#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable point-in-time read-only inspection snapshot of a single <see cref="AbilitySystem"/>
/// unit inside <see cref="GasPlaygroundSession"/>, directly reflecting pure .NET GAS state
/// without reimplementing any formula or rule.
/// </summary>
public sealed class GasPlaygroundUnitSnapshot
{
    private readonly Dictionary<string, AttributeBreakdown> _breakdownsByAttributeId;

    public GasPlaygroundUnitSnapshot(
        string unitId,
        string displayName,
        GasPlaygroundUnitKind kind,
        bool isSelectedForTargeting,
        IReadOnlyList<AttributeBreakdown> attributes,
        IReadOnlyList<GameplayTag> activeTags,
        IReadOnlyList<GasPlaygroundTagGrantInfo> tagGrants,
        IReadOnlyList<ActiveEffectInstance> activeEffects,
        IReadOnlyList<ActiveEffectInstance> effectiveEffects,
        IReadOnlyList<ActiveEffectInstance> suppressedEffects,
        IReadOnlyList<GasPlaygroundGrantedAbilityInfo> grantedAbilities,
        IReadOnlyList<AbilityGrantRecord> allAbilityGrants)
    {
        ArgumentNullException.ThrowIfNull(unitId);
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(activeTags);
        ArgumentNullException.ThrowIfNull(tagGrants);
        ArgumentNullException.ThrowIfNull(activeEffects);
        ArgumentNullException.ThrowIfNull(effectiveEffects);
        ArgumentNullException.ThrowIfNull(suppressedEffects);
        ArgumentNullException.ThrowIfNull(grantedAbilities);
        ArgumentNullException.ThrowIfNull(allAbilityGrants);

        UnitId = unitId;
        DisplayName = displayName;
        Kind = kind;
        IsSelectedForTargeting = isSelectedForTargeting;
        Attributes = attributes.Count == 0 ? ReadOnlyCollection<AttributeBreakdown>.Empty : attributes;
        ActiveTags = activeTags.Count == 0 ? ReadOnlyCollection<GameplayTag>.Empty : activeTags;
        TagGrants = tagGrants.Count == 0 ? ReadOnlyCollection<GasPlaygroundTagGrantInfo>.Empty : tagGrants;
        ActiveEffects = activeEffects.Count == 0 ? ReadOnlyCollection<ActiveEffectInstance>.Empty : activeEffects;
        EffectiveEffects = effectiveEffects.Count == 0 ? ReadOnlyCollection<ActiveEffectInstance>.Empty : effectiveEffects;
        SuppressedEffects = suppressedEffects.Count == 0 ? ReadOnlyCollection<ActiveEffectInstance>.Empty : suppressedEffects;
        GrantedAbilities = grantedAbilities.Count == 0 ? ReadOnlyCollection<GasPlaygroundGrantedAbilityInfo>.Empty : grantedAbilities;
        AllAbilityGrants = allAbilityGrants.Count == 0 ? ReadOnlyCollection<AbilityGrantRecord>.Empty : allAbilityGrants;

        _breakdownsByAttributeId = new Dictionary<string, AttributeBreakdown>(
            Attributes.Count,
            StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Attributes.Count; i++)
        {
            AttributeBreakdown breakdown = Attributes[i];
            _breakdownsByAttributeId[breakdown.AttributeId] = breakdown;
        }
    }

    public string UnitId { get; }

    public string DisplayName { get; }

    public GasPlaygroundUnitKind Kind { get; }

    public bool IsSelectedForTargeting { get; }

    public IReadOnlyList<AttributeBreakdown> Attributes { get; }

    public IReadOnlyList<GameplayTag> ActiveTags { get; }

    public IReadOnlyList<GasPlaygroundTagGrantInfo> TagGrants { get; }

    public IReadOnlyList<ActiveEffectInstance> ActiveEffects { get; }

    public IReadOnlyList<ActiveEffectInstance> EffectiveEffects { get; }

    public IReadOnlyList<ActiveEffectInstance> SuppressedEffects { get; }

    public IReadOnlyList<GasPlaygroundGrantedAbilityInfo> GrantedAbilities { get; }

    public IReadOnlyList<AbilityGrantRecord> AllAbilityGrants { get; }

    public bool TryGetAttributeBreakdown(string attributeId, out AttributeBreakdown? breakdown)
    {
        if (string.IsNullOrWhiteSpace(attributeId))
        {
            breakdown = null;
            return false;
        }

        return _breakdownsByAttributeId.TryGetValue(attributeId, out breakdown);
    }
}
