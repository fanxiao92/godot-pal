using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData.Generated.gas;

namespace Pal.Gameplay.TableData;

/// <summary>Read-only presentation and localization metadata projected for a GAS effect row.</summary>
public sealed record GasEffectMetadata(
    string EffectId,
    string NameKey,
    string? CueId,
    string IconResPath);

/// <summary>Read-only presentation, localization, and authoring-flag metadata projected for a GAS ability row.</summary>
public sealed record GasAbilityMetadata(
    string AbilityId,
    string NameKey,
    string DescKey,
    string IconResPath,
    string? CastCueId,
    AbilityFlags Flags);

/// <summary>
/// Immutable, offline-validated projection of GAS configuration tables into pure
/// <see cref="Pal.Gameplay.GAS"/> runtime specifications and presentation metadata.
/// </summary>
public sealed class GasCatalogSpec
{
    private readonly IReadOnlyDictionary<string, AttributeSetDefinition> _attributeSets;

    internal GasCatalogSpec(
        GameplayTagCatalog tagCatalog,
        AttributeSetDefinition attributes,
        Dictionary<string, AttributeSetDefinition> attributeSets,
        GasDefinitionRegistry registry,
        Dictionary<string, GasEffectMetadata> effectMetadata,
        Dictionary<string, GasAbilityMetadata> abilityMetadata,
        GasValidationReport validationReport)
    {
        TagCatalog = tagCatalog ?? throw new ArgumentNullException(nameof(tagCatalog));
        Attributes = attributes ?? throw new ArgumentNullException(nameof(attributes));
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        ValidationReport = validationReport ?? throw new ArgumentNullException(nameof(validationReport));

        _attributeSets = new ReadOnlyDictionary<string, AttributeSetDefinition>(attributeSets);
        AttributeSets = _attributeSets;
        EffectMetadata = new ReadOnlyDictionary<string, GasEffectMetadata>(effectMetadata);
        AbilityMetadata = new ReadOnlyDictionary<string, GasAbilityMetadata>(abilityMetadata);
        DefaultAbilitySystemDefinition = new AbilitySystemDefinition(Attributes, registry: Registry);
    }

    public GameplayTagCatalog TagCatalog { get; }

    public AttributeSetDefinition Attributes { get; }

    public IReadOnlyDictionary<string, AttributeSetDefinition> AttributeSets { get; }

    public GasDefinitionRegistry Registry { get; }

    public IReadOnlyDictionary<string, GasEffectMetadata> EffectMetadata { get; }

    public IReadOnlyDictionary<string, GasAbilityMetadata> AbilityMetadata { get; }

    public GasValidationReport ValidationReport { get; }

    public AbilitySystemDefinition DefaultAbilitySystemDefinition { get; }

    public AttributeSetDefinition GetAttributeSet(string attributeSetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attributeSetId);

        if (_attributeSets.TryGetValue(attributeSetId, out AttributeSetDefinition? set))
        {
            return set;
        }

        throw new KeyNotFoundException($"Attribute set '{attributeSetId}' does not exist in gas.TbAttributeSet.");
    }

    public AbilitySystemDefinition CreateAbilitySystemDefinition(
        string attributeSetId,
        IAttributeClampPolicy? clampPolicy = null,
        int maxReentrancyRounds = GasReentrancyLimitExceededException.DefaultMaxRounds)
    {
        AttributeSetDefinition attributeSet = GetAttributeSet(attributeSetId);
        return new AbilitySystemDefinition(attributeSet, clampPolicy, maxReentrancyRounds, Registry);
    }
}
