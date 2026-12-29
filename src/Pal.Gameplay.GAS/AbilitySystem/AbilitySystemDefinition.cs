namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable, shareable static configuration for constructing <see cref="AbilitySystem"/> instances.
/// Encapsulates the schema-first <see cref="AttributeSetDefinition"/> together with optional pure
/// clamping policy, bounded reentrancy configuration, and optional <see cref="GasDefinitionRegistry"/>
/// without holding any mutable runtime state.
/// </summary>
public sealed class AbilitySystemDefinition
{
    public AbilitySystemDefinition(
        AttributeSetDefinition attributes,
        IAttributeClampPolicy? clampPolicy = null,
        int maxReentrancyRounds = GasReentrancyLimitExceededException.DefaultMaxRounds,
        GasDefinitionRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(attributes);

        if (maxReentrancyRounds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReentrancyRounds),
                maxReentrancyRounds,
                "Maximum reentrancy rounds must be greater than zero.");
        }

        Attributes = attributes;
        ClampPolicy = clampPolicy;
        MaxReentrancyRounds = maxReentrancyRounds;
        Registry = registry ?? GasDefinitionRegistry.Empty;
    }

    public AttributeSetDefinition Attributes { get; }

    public IAttributeClampPolicy? ClampPolicy { get; }

    public int MaxReentrancyRounds { get; }

    public GasDefinitionRegistry Registry { get; }
}