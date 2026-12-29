namespace Pal.Gameplay.GAS;

/// <summary>
/// Pure, side-effect-free stacking projection rule (ADR-0024). Groups alive
/// <see cref="ActiveEffectInstance"/> entries by <c>EffectId</c> (<see cref="StringComparer.OrdinalIgnoreCase"/>)
/// and deterministically selects up to <see cref="EffectDefinition.MaxStacks"/> oldest handles
/// (ascending <see cref="GrantHandle"/>) into the effective stack while marking excess instances
/// as suppressed.
/// </summary>
public static class EffectStackResolver
{
    public static EffectStackProjection Resolve(
        IEnumerable<ActiveEffectInstance> instances,
        GasDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentNullException.ThrowIfNull(registry);

        var groups = new Dictionary<string, List<GrantHandle>>(StringComparer.OrdinalIgnoreCase);
        var seenHandles = new HashSet<GrantHandle>();

        foreach (var instance in instances)
        {
            if (instance is null)
            {
                throw new ArgumentException("ActiveEffectInstance sequence cannot contain null entries.", nameof(instances));
            }

            if (!seenHandles.Add(instance.Handle))
            {
                throw new ArgumentException(
                    $"Duplicate GrantHandle {instance.Handle} supplied to EffectStackResolver.",
                    nameof(instances));
            }

            if (!groups.TryGetValue(instance.EffectId, out var group))
            {
                group = [];
                groups.Add(instance.EffectId, group);
            }

            group.Add(instance.Handle);
        }

        if (groups.Count == 0)
        {
            return EffectStackProjection.Empty;
        }

        var effective = new List<GrantHandle>(seenHandles.Count);
        var suppressed = new List<GrantHandle>();

        foreach (var pair in groups)
        {
            var groupHandles = pair.Value;
            groupHandles.Sort(static (a, b) => a.CompareTo(b));

            int? maxStacks = registry.TryGetEffect(pair.Key, out var definition)
                ? definition.MaxStacks
                : null;

            if (maxStacks.HasValue && maxStacks.Value <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(registry),
                    maxStacks.Value,
                    $"Effect '{pair.Key}' declares invalid MaxStacks ({maxStacks.Value}); must be greater than zero when specified.");
            }

            var limit = maxStacks ?? groupHandles.Count;
            for (var i = 0; i < groupHandles.Count; i++)
            {
                if (i < limit)
                {
                    effective.Add(groupHandles[i]);
                }
                else
                {
                    suppressed.Add(groupHandles[i]);
                }
            }
        }

        effective.Sort(static (a, b) => a.CompareTo(b));
        suppressed.Sort(static (a, b) => a.CompareTo(b));

        return new EffectStackProjection(
            effective.Count == 0 ? [] : effective.ToArray(),
            suppressed.Count == 0 ? [] : suppressed.ToArray());
    }

    public static EffectStackProjection ResolveGroup(
        IEnumerable<GrantHandle> groupHandles,
        int? maxStacks)
    {
        ArgumentNullException.ThrowIfNull(groupHandles);

        if (maxStacks.HasValue && maxStacks.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxStacks),
                maxStacks.Value,
                "MaxStacks must be greater than zero when specified.");
        }

        var sorted = new List<GrantHandle>();
        var seen = new HashSet<GrantHandle>();

        foreach (var handle in groupHandles)
        {
            if (!handle.IsValid)
            {
                throw new ArgumentException("Group handles cannot contain GrantHandle.Invalid.", nameof(groupHandles));
            }

            if (!seen.Add(handle))
            {
                throw new ArgumentException(
                    $"Duplicate GrantHandle {handle} supplied to EffectStackResolver.ResolveGroup.",
                    nameof(groupHandles));
            }

            sorted.Add(handle);
        }

        if (sorted.Count == 0)
        {
            return EffectStackProjection.Empty;
        }

        sorted.Sort(static (a, b) => a.CompareTo(b));

        var effectiveCount = maxStacks.HasValue
            ? Math.Min(maxStacks.Value, sorted.Count)
            : sorted.Count;
        var suppressedCount = sorted.Count - effectiveCount;

        var effective = new GrantHandle[effectiveCount];
        sorted.CopyTo(0, effective, 0, effectiveCount);

        var suppressed = suppressedCount == 0 ? [] : new GrantHandle[suppressedCount];
        if (suppressedCount > 0)
        {
            sorted.CopyTo(effectiveCount, suppressed, 0, suppressedCount);
        }

        return new EffectStackProjection(effective, suppressed);
    }
}
