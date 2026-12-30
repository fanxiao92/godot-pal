#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Read-only snapshot of a discovered and loaded GAS Config Directory.
/// Reusable by both direct <see cref="ToSpec"/> conversion and non-throwing offline validators.
/// </summary>
public sealed class GasConfigDirectorySnapshot
{
    public GasConfigDirectorySnapshot(
        string rootDirectory,
        bool rootDirectoryExists,
        GasLoadedResource<GasTagCatalogResource> tagCatalog,
        GasLoadedResource<GasAttributeSetResource> attributeSet,
        IReadOnlyList<GasLoadedResource<GasEffectResource>> effects,
        IReadOnlyList<GasLoadedResource<GasAbilityResource>> abilities,
        IReadOnlyList<string> loadErrors)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        ArgumentNullException.ThrowIfNull(tagCatalog);
        ArgumentNullException.ThrowIfNull(attributeSet);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(abilities);
        ArgumentNullException.ThrowIfNull(loadErrors);

        RootDirectory = rootDirectory;
        RootDirectoryExists = rootDirectoryExists;
        TagCatalog = tagCatalog;
        AttributeSet = attributeSet;
        Effects = new ReadOnlyCollection<GasLoadedResource<GasEffectResource>>(new List<GasLoadedResource<GasEffectResource>>(effects));
        Abilities = new ReadOnlyCollection<GasLoadedResource<GasAbilityResource>>(new List<GasLoadedResource<GasAbilityResource>>(abilities));
        LoadErrors = new ReadOnlyCollection<string>(new List<string>(loadErrors));
    }

    public string RootDirectory { get; }

    public bool RootDirectoryExists { get; }

    public GasLoadedResource<GasTagCatalogResource> TagCatalog { get; }

    public GasLoadedResource<GasAttributeSetResource> AttributeSet { get; }

    public IReadOnlyList<GasLoadedResource<GasEffectResource>> Effects { get; }

    public IReadOnlyList<GasLoadedResource<GasAbilityResource>> Abilities { get; }

    public IReadOnlyList<string> LoadErrors { get; }

    public bool HasLoadErrors => LoadErrors.Count > 0;

    /// <summary>
    /// Explicitly converts all loaded Godot resources in this snapshot into immutable pure .NET GAS specs
    /// without mutating any resource instance or file on disk.
    /// </summary>
    public GasConfigSpecBundle ToSpec(Func<string, AbilityExecutionCallback?>? executorResolver = null)
    {
        if (!RootDirectoryExists)
        {
            throw new DirectoryNotFoundException(
                $"GAS Config Directory does not exist: '{RootDirectory}'.");
        }

        if (!AttributeSet.Exists)
        {
            throw new FileNotFoundException(
                $"Required GAS attribute set resource was not found: '{AttributeSet.ResourcePath}'.",
                AttributeSet.ResourcePath);
        }

        if (HasLoadErrors)
        {
            throw new InvalidOperationException(
                $"Cannot convert GAS Config Directory '{RootDirectory}' to specs because {LoadErrors.Count} load error(s) occurred: {LoadErrors[0]}");
        }

        if (AttributeSet.Resource is null)
        {
            throw new InvalidOperationException(
                $"Required GAS attribute set resource could not be loaded: '{AttributeSet.ResourcePath}'.");
        }

        GameplayTagCatalog? tagCatalog = TagCatalog.Exists && TagCatalog.Resource is not null
            ? TagCatalog.Resource.ToSpec()
            : null;

        AttributeSetDefinition attributes = AttributeSet.Resource.ToSpec();

        var effectSpecs = new EffectDefinition[Effects.Count];
        for (int i = 0; i < Effects.Count; i++)
        {
            GasLoadedResource<GasEffectResource> entry = Effects[i];
            if (entry.Resource is null)
            {
                throw new InvalidOperationException(
                    $"Effect resource could not be loaded: '{entry.ResourcePath}'.");
            }

            effectSpecs[i] = entry.Resource.ToSpec(entry.ResourcePath);
        }

        var abilitySpecs = new AbilityDefinition[Abilities.Count];
        for (int i = 0; i < Abilities.Count; i++)
        {
            GasLoadedResource<GasAbilityResource> entry = Abilities[i];
            if (entry.Resource is null)
            {
                throw new InvalidOperationException(
                    $"Ability resource could not be loaded: '{entry.ResourcePath}'.");
            }

            abilitySpecs[i] = entry.Resource.ToSpec(executorResolver, entry.ResourcePath);
        }

        var registry = new GasDefinitionRegistry(effectSpecs, abilitySpecs);
        return new GasConfigSpecBundle(RootDirectory, tagCatalog, attributes, registry);
    }
}
