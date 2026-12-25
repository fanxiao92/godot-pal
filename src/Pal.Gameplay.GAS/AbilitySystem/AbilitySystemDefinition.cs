namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable, shareable static configuration for constructing <see cref="AbilitySystem"/> instances.
/// Encapsulates the schema-first <see cref="AttributeSetDefinition"/> together with optional pure
/// clamping policy, optional tag catalog, and bounded reentrancy configuration without holding any
/// mutable runtime state.
/// </summary>
public sealed class AbilitySystemDefinition
{
    public AbilitySystemDefinition(
        AttributeSetDefinition attributes,
        IAttributeClampPolicy? clampPolicy = null,
        GameplayTagCatalog? tagCatalog = null,
        int maxReentrancyRounds = GasReentrancyLimitExceededException.DefaultMaxRounds)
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
        TagCatalog = tagCatalog;
        MaxReentrancyRounds = maxReentrancyRounds;
    }

    public AttributeSetDefinition Attributes { get; }

    public IAttributeClampPolicy? ClampPolicy { get; }

    public GameplayTagCatalog? TagCatalog { get; }

    public int MaxReentrancyRounds { get; }
}