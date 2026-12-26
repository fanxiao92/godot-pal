using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable deterministic output of <see cref="EffectStackResolver"/> partitioning alive
/// effect handles into the effective stack and the suppressed set, each ordered in ascending
/// <see cref="GrantHandle"/> order.
/// </summary>
public sealed class EffectStackProjection
{
    private readonly HashSet<GrantHandle> _effectiveLookup;
    private readonly HashSet<GrantHandle> _suppressedLookup;

    internal EffectStackProjection(
        GrantHandle[] effectiveHandles,
        GrantHandle[] suppressedHandles)
    {
        EffectiveHandles = effectiveHandles.Length == 0
            ? ReadOnlyCollection<GrantHandle>.Empty
            : Array.AsReadOnly(effectiveHandles);
        SuppressedHandles = suppressedHandles.Length == 0
            ? ReadOnlyCollection<GrantHandle>.Empty
            : Array.AsReadOnly(suppressedHandles);

        _effectiveLookup = new HashSet<GrantHandle>(effectiveHandles);
        _suppressedLookup = new HashSet<GrantHandle>(suppressedHandles);
    }

    public static EffectStackProjection Empty { get; } = new([], []);

    public IReadOnlyList<GrantHandle> EffectiveHandles { get; }

    public IReadOnlyList<GrantHandle> SuppressedHandles { get; }

    public bool IsEffective(GrantHandle handle)
        => handle.IsValid && _effectiveLookup.Contains(handle);

    public bool IsSuppressed(GrantHandle handle)
        => handle.IsValid && _suppressedLookup.Contains(handle);
}
