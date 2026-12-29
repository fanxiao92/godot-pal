#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Explicit-root loader for GAS Config Directories using Godot's native
/// <see cref="ResourceLoader.ListDirectory"/> API so traversal works identically on both
/// local Editor filesystems and exported <c>.pck</c> archives without <c>.remap</c> pitfalls.
/// All operations are strictly read-only and load resources via
/// <see cref="ResourceLoader.CacheMode.IgnoreDeep"/>.
/// </summary>
public static class GasConfigDirectoryLoader
{
    /// <summary>
    /// Discovers and loads a GAS Config Directory in a single non-throwing pass, recording missing
    /// files and resource load errors inside the returned <see cref="GasConfigDirectorySnapshot"/>.
    /// </summary>
    public static GasConfigDirectorySnapshot InspectDirectory(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("GAS Config Directory root path cannot be null or whitespace.", nameof(rootDirectory));
        }

        string normalizedRoot = GasConfigDirectoryLayout.NormalizePath(rootDirectory);
        string tagCatalogPath = GasConfigDirectoryLayout.CombinePath(normalizedRoot, GasConfigDirectoryLayout.TagCatalogFileName);
        string attributeSetPath = GasConfigDirectoryLayout.CombinePath(normalizedRoot, GasConfigDirectoryLayout.AttributeSetFileName);

        var loadErrors = new List<string>();
        bool rootExists = DirAccess.DirExistsAbsolute(normalizedRoot);
        if (!rootExists)
        {
            loadErrors.Add($"GAS Config Directory does not exist: '{normalizedRoot}'.");
            return new GasConfigDirectorySnapshot(
                rootDirectory: normalizedRoot,
                rootDirectoryExists: false,
                tagCatalog: new GasLoadedResource<GasTagCatalogResource>(
                    tagCatalogPath,
                    GasConfigDirectoryLayout.TagCatalogFileName,
                    exists: false,
                    resource: null),
                attributeSet: new GasLoadedResource<GasAttributeSetResource>(
                    attributeSetPath,
                    GasConfigDirectoryLayout.AttributeSetFileName,
                    exists: false,
                    resource: null,
                    loadError: $"Missing required attribute set resource: '{attributeSetPath}'."),
                effects: Array.Empty<GasLoadedResource<GasEffectResource>>(),
                abilities: Array.Empty<GasLoadedResource<GasAbilityResource>>(),
                loadErrors: loadErrors);
        }

        string[] rootEntries = ResourceLoader.ListDirectory(normalizedRoot) ?? Array.Empty<string>();
        Array.Sort(rootEntries, StringComparer.Ordinal);
        string? discoveredTagCatalogFile = null;
        string? discoveredAttributeSetFile = null;
        string? discoveredEffectsDir = null;
        string? discoveredAbilitiesDir = null;

        for (int i = 0; i < rootEntries.Length; i++)
        {
            string entry = rootEntries[i];
            if (string.IsNullOrEmpty(entry))
            {
                continue;
            }

            if (entry.EndsWith('/'))
            {
                string dirName = entry[..^1];
                if (dirName.Equals(GasConfigDirectoryLayout.EffectsDirectoryName, StringComparison.OrdinalIgnoreCase))
                {
                    if (discoveredEffectsDir is null ||
                        dirName.Equals(GasConfigDirectoryLayout.EffectsDirectoryName, StringComparison.Ordinal))
                    {
                        discoveredEffectsDir = dirName;
                    }
                }
                else if (dirName.Equals(GasConfigDirectoryLayout.AbilitiesDirectoryName, StringComparison.OrdinalIgnoreCase))
                {
                    if (discoveredAbilitiesDir is null ||
                        dirName.Equals(GasConfigDirectoryLayout.AbilitiesDirectoryName, StringComparison.Ordinal))
                    {
                        discoveredAbilitiesDir = dirName;
                    }
                }

                continue;
            }

            string normalizedFileName = GasConfigDirectoryLayout.StripRemapSuffix(entry);
            if (normalizedFileName.Equals(GasConfigDirectoryLayout.TagCatalogFileName, StringComparison.OrdinalIgnoreCase))
            {
                if (discoveredTagCatalogFile is null ||
                    normalizedFileName.Equals(GasConfigDirectoryLayout.TagCatalogFileName, StringComparison.Ordinal))
                {
                    discoveredTagCatalogFile = normalizedFileName;
                }
            }
            else if (normalizedFileName.Equals(GasConfigDirectoryLayout.AttributeSetFileName, StringComparison.OrdinalIgnoreCase))
            {
                if (discoveredAttributeSetFile is null ||
                    normalizedFileName.Equals(GasConfigDirectoryLayout.AttributeSetFileName, StringComparison.Ordinal))
                {
                    discoveredAttributeSetFile = normalizedFileName;
                }
            }
        }

        string effectiveTagCatalogPath = discoveredTagCatalogFile is not null
            ? GasConfigDirectoryLayout.CombinePath(normalizedRoot, discoveredTagCatalogFile)
            : tagCatalogPath;
        GasLoadedResource<GasTagCatalogResource> tagCatalog = discoveredTagCatalogFile is not null
            ? LoadTypedResource<GasTagCatalogResource>(normalizedRoot, effectiveTagCatalogPath, resolveId: null, loadErrors)
            : new GasLoadedResource<GasTagCatalogResource>(
                tagCatalogPath,
                GasConfigDirectoryLayout.TagCatalogFileName,
                exists: false,
                resource: null);

        GasLoadedResource<GasAttributeSetResource> attributeSet;
        if (discoveredAttributeSetFile is not null)
        {
            string effectiveAttributeSetPath = GasConfigDirectoryLayout.CombinePath(normalizedRoot, discoveredAttributeSetFile);
            attributeSet = LoadTypedResource<GasAttributeSetResource>(normalizedRoot, effectiveAttributeSetPath, resolveId: null, loadErrors);
        }
        else
        {
            string missingMessage = $"Required GAS attribute set resource was not found: '{attributeSetPath}'.";
            loadErrors.Add(missingMessage);
            attributeSet = new GasLoadedResource<GasAttributeSetResource>(
                attributeSetPath,
                GasConfigDirectoryLayout.AttributeSetFileName,
                exists: false,
                resource: null,
                loadError: missingMessage);
        }

        var effects = new List<GasLoadedResource<GasEffectResource>>();
        if (discoveredEffectsDir is not null)
        {
            string effectsDir = GasConfigDirectoryLayout.CombinePath(normalizedRoot, discoveredEffectsDir);
            List<string> effectPaths = EnumerateTresFilesRecursively(effectsDir);
            for (int i = 0; i < effectPaths.Count; i++)
            {
                string effectPath = effectPaths[i];
                effects.Add(LoadTypedResource<GasEffectResource>(
                    normalizedRoot,
                    effectPath,
                    static (res, path) => res.ResolveEffectId(path),
                    loadErrors));
            }
        }

        var abilities = new List<GasLoadedResource<GasAbilityResource>>();
        if (discoveredAbilitiesDir is not null)
        {
            string abilitiesDir = GasConfigDirectoryLayout.CombinePath(normalizedRoot, discoveredAbilitiesDir);
            List<string> abilityPaths = EnumerateTresFilesRecursively(abilitiesDir);
            for (int i = 0; i < abilityPaths.Count; i++)
            {
                string abilityPath = abilityPaths[i];
                abilities.Add(LoadTypedResource<GasAbilityResource>(
                    normalizedRoot,
                    abilityPath,
                    static (res, path) => res.ResolveAbilityId(path),
                    loadErrors));
            }
        }

        return new GasConfigDirectorySnapshot(
            rootDirectory: normalizedRoot,
            rootDirectoryExists: true,
            tagCatalog: tagCatalog,
            attributeSet: attributeSet,
            effects: effects,
            abilities: abilities,
            loadErrors: loadErrors);
    }

    /// <summary>
    /// Loads a GAS Config Directory and throws if the root directory, required <c>attribute_set.tres</c>,
    /// or any discovered resource fails to load.
    /// </summary>
    public static GasConfigDirectorySnapshot LoadDirectory(string rootDirectory)
    {
        GasConfigDirectorySnapshot snapshot = InspectDirectory(rootDirectory);

        if (!snapshot.RootDirectoryExists)
        {
            throw new DirectoryNotFoundException(
                $"GAS Config Directory does not exist: '{snapshot.RootDirectory}'.");
        }

        if (!snapshot.AttributeSet.Exists)
        {
            throw new FileNotFoundException(
                $"Required GAS attribute set resource was not found: '{snapshot.AttributeSet.ResourcePath}'.",
                snapshot.AttributeSet.ResourcePath);
        }

        if (snapshot.HasLoadErrors)
        {
            throw new InvalidOperationException(
                $"Failed to load GAS Config Directory '{snapshot.RootDirectory}': {snapshot.LoadErrors[0]}");
        }

        return snapshot;
    }

    /// <summary>
    /// Loads a GAS Config Directory and converts it into an immutable pure .NET
    /// <see cref="GasConfigSpecBundle"/>, optionally binding external C# ability executors by <c>AbilityId</c>.
    /// </summary>
    public static GasConfigSpecBundle LoadSpec(
        string rootDirectory,
        Func<string, AbilityExecutionCallback?>? executorResolver = null)
        => LoadDirectory(rootDirectory).ToSpec(executorResolver);

    /// <summary>
    /// Recursively enumerates all <c>.tres</c> resource paths under <paramref name="directoryPath"/>
    /// using <see cref="ResourceLoader.ListDirectory"/> in deterministic ordinal order.
    /// </summary>
    public static List<string> EnumerateTresFilesRecursively(string directoryPath)
    {
        var collected = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectTresFiles(GasConfigDirectoryLayout.NormalizePath(directoryPath), collected, seen);
        collected.Sort(StringComparer.Ordinal);
        return collected;
    }

    private static void CollectTresFiles(
        string currentDir,
        List<string> collected,
        HashSet<string> seen)
    {
        string[] entries = ResourceLoader.ListDirectory(currentDir) ?? Array.Empty<string>();
        if (entries.Length == 0)
        {
            return;
        }

        var subDirs = new List<string>();
        var filePaths = new List<string>();

        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i];
            if (string.IsNullOrEmpty(entry) || entry.StartsWith('.'))
            {
                continue;
            }

            if (entry.EndsWith('/'))
            {
                string subDirName = entry[..^1];
                if (!string.IsNullOrEmpty(subDirName) && !subDirName.StartsWith('.'))
                {
                    subDirs.Add(GasConfigDirectoryLayout.CombinePath(currentDir, subDirName));
                }

                continue;
            }

            if (!GasConfigDirectoryLayout.IsTresFile(entry))
            {
                continue;
            }

            string normalizedName = GasConfigDirectoryLayout.StripRemapSuffix(entry);
            string fullPath = GasConfigDirectoryLayout.CombinePath(currentDir, normalizedName);
            if (seen.Add(fullPath))
            {
                filePaths.Add(fullPath);
            }
        }

        filePaths.Sort(StringComparer.Ordinal);
        collected.AddRange(filePaths);

        subDirs.Sort(StringComparer.Ordinal);
        for (int i = 0; i < subDirs.Count; i++)
        {
            CollectTresFiles(subDirs[i], collected, seen);
        }
    }

    private static GasLoadedResource<TResource> LoadTypedResource<TResource>(
        string normalizedRoot,
        string resourcePath,
        Func<TResource, string, string>? resolveId,
        List<string> loadErrors)
        where TResource : Resource
    {
        string relativePath = GasConfigDirectoryLayout.GetRelativePath(normalizedRoot, resourcePath);
        Resource? raw = ResourceLoader.Load(resourcePath, string.Empty, ResourceLoader.CacheMode.IgnoreDeep);
        if (raw is null)
        {
            string error = $"Failed to load resource '{resourcePath}' as {typeof(TResource).Name}.";
            loadErrors.Add(error);
            return new GasLoadedResource<TResource>(
                resourcePath,
                relativePath,
                exists: true,
                resource: null,
                resolvedId: null,
                loadError: error);
        }

        if (raw is not TResource typed)
        {
            string actualType = raw.GetType().Name;
            string error = $"Resource '{resourcePath}' has type '{actualType}', expected '{typeof(TResource).Name}'.";
            loadErrors.Add(error);
            return new GasLoadedResource<TResource>(
                resourcePath,
                relativePath,
                exists: true,
                resource: null,
                resolvedId: null,
                loadError: error);
        }

        string? resolvedId = resolveId is not null ? resolveId(typed, resourcePath) : null;
        return new GasLoadedResource<TResource>(
            resourcePath,
            relativePath,
            exists: true,
            resource: typed,
            resolvedId: resolvedId,
            loadError: null);
    }
}
