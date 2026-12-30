#nullable enable
using System;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable pure .NET specification bundle produced by converting a loaded GAS Config Directory.
/// </summary>
public sealed class GasConfigSpecBundle
{
    public GasConfigSpecBundle(
        string rootDirectory,
        GameplayTagCatalog? tagCatalog,
        AttributeSetDefinition attributes,
        GasDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(registry);

        RootDirectory = rootDirectory;
        TagCatalog = tagCatalog;
        Attributes = attributes;
        Registry = registry;
    }

    public string RootDirectory { get; }

    public GameplayTagCatalog? TagCatalog { get; }

    public AttributeSetDefinition Attributes { get; }

    public GasDefinitionRegistry Registry { get; }

    /// <summary>
    /// Creates an immutable pure .NET <see cref="AbilitySystemDefinition"/> combining this bundle's
    /// <see cref="Attributes"/> and <see cref="Registry"/>.
    /// </summary>
    public AbilitySystemDefinition CreateAbilitySystemDefinition(
        IAttributeClampPolicy? clampPolicy = null,
        int maxReentrancyRounds = 64)
        => new(Attributes, clampPolicy, maxReentrancyRounds, Registry);
}
