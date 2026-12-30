#nullable enable
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Read-only metadata wrapper for a single resource slot or discovered file inside a GAS Config Directory.
/// Preserves exact <see cref="ResourcePath"/>, <see cref="RelativePath"/>, resolved logical identifier,
/// loaded <see cref="Resource"/>, and any load error without mutating the underlying resource.
/// </summary>
public sealed class GasLoadedResource<TResource>
    where TResource : Resource
{
    public GasLoadedResource(
        string resourcePath,
        string relativePath,
        bool exists,
        TResource? resource,
        string? resolvedId = null,
        string? loadError = null)
    {
        ResourcePath = resourcePath;
        RelativePath = relativePath;
        Exists = exists;
        Resource = resource;
        ResolvedId = resolvedId;
        LoadError = loadError;
    }

    public string ResourcePath { get; }

    public string RelativePath { get; }

    public bool Exists { get; }

    public TResource? Resource { get; }

    public string? ResolvedId { get; }

    public string? LoadError { get; }

    public bool IsLoaded => Exists && Resource is not null && string.IsNullOrEmpty(LoadError);
}
