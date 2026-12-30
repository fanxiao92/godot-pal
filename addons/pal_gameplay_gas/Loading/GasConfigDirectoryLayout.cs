#nullable enable
using System;
using System.IO;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Canonical GAS Config Directory file/subdirectory conventions and path normalization helpers.
/// Reusable across <see cref="GasConfigDirectoryLoader"/>, resource ID resolution, and offline validation.
/// </summary>
public static class GasConfigDirectoryLayout
{
    public const string TagCatalogFileName = "tag_catalog.tres";
    public const string AttributeSetFileName = "attribute_set.tres";
    public const string EffectsDirectoryName = "effects";
    public const string AbilitiesDirectoryName = "abilities";
    public const string ResourceExtension = ".tres";
    public const string RemapSuffix = ".remap";

    /// <summary>
    /// Normalizes a Godot resource or directory path to forward slashes with no trailing slash
    /// (except scheme roots such as <c>res://</c> or <c>user://</c>).
    /// </summary>
    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string normalized = path.Trim().Replace('\\', '/');
        if (normalized.Equals("res://", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("user://", StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }

        while (normalized.Length > 1 && normalized.EndsWith('/'))
        {
            if (normalized.Equals("res://", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("user://", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            normalized = normalized[..^1];
        }

        return normalized;
    }

    /// <summary>
    /// Combines a normalized directory path with a child segment using forward slashes.
    /// </summary>
    public static string CombinePath(string directoryPath, string childSegment)
    {
        string normalizedDir = NormalizePath(directoryPath);
        string trimmedChild = childSegment.Trim().Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrEmpty(normalizedDir))
        {
            return trimmedChild;
        }

        if (normalizedDir.EndsWith('/'))
        {
            return normalizedDir + trimmedChild;
        }

        return $"{normalizedDir}/{trimmedChild}";
    }

    /// <summary>
    /// Strips a trailing Godot export <c>.remap</c> suffix if present.
    /// </summary>
    public static string StripRemapSuffix(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        return path.EndsWith(RemapSuffix, StringComparison.OrdinalIgnoreCase)
            ? path[..^RemapSuffix.Length]
            : path;
    }

    /// <summary>
    /// Returns <see langword="true"/> if the normalized entry (after stripping <c>.remap</c>)
    /// refers to a <c>.tres</c> resource file.
    /// </summary>
    public static bool IsTresFile(string pathOrEntryName)
    {
        if (string.IsNullOrWhiteSpace(pathOrEntryName) || pathOrEntryName.EndsWith('/'))
        {
            return false;
        }

        string stripped = StripRemapSuffix(pathOrEntryName);
        return stripped.EndsWith(ResourceExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Extracts the filename stem (without <c>.remap</c> and resource extension) from a resource path.
    /// For example, <c>"res://config/effects/111.tres"</c> or <c>".../111.tres.remap"</c> yields <c>"111"</c>.
    /// </summary>
    public static string ExtractFileNameStem(string? resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
        {
            return string.Empty;
        }

        string normalized = StripRemapSuffix(NormalizePath(resourcePath));
        int lastSlash = normalized.LastIndexOf('/');
        string fileName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
        return Path.GetFileNameWithoutExtension(fileName);
    }

    /// <summary>
    /// Resolves an explicit identifier if non-empty; otherwise falls back to the filename stem
    /// derived from <paramref name="resourcePathOverride"/> or <paramref name="fallbackResourcePath"/>.
    /// </summary>
    public static string ResolveIdWithFilenameFallback(
        string? explicitId,
        string? resourcePathOverride,
        string? fallbackResourcePath)
    {
        if (!string.IsNullOrEmpty(explicitId))
        {
            return explicitId;
        }

        string? effectivePath = !string.IsNullOrWhiteSpace(resourcePathOverride)
            ? resourcePathOverride
            : fallbackResourcePath;

        return ExtractFileNameStem(effectivePath);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="resourcePath"/> lies strictly inside
    /// <paramref name="rootDirectory"/> (boundary-aware on <c>'/'</c>).
    /// </summary>
    public static bool IsPathWithinRoot(string rootDirectory, string? resourcePath)
    {
        string normalizedRoot = NormalizePath(rootDirectory);
        string normalizedResource = StripRemapSuffix(NormalizePath(resourcePath ?? string.Empty));
        if (string.IsNullOrEmpty(normalizedRoot) || string.IsNullOrEmpty(normalizedResource))
        {
            return false;
        }

        string prefix = normalizedRoot.EndsWith('/') ? normalizedRoot : normalizedRoot + "/";
        return normalizedResource.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="resourcePath"/> lies strictly inside
    /// the <c>effects/</c> subdirectory of <paramref name="rootDirectory"/> (case-insensitive,
    /// boundary-aware on <c>'/'</c>).
    /// </summary>
    public static bool IsPathWithinEffectsDirectory(string rootDirectory, string? resourcePath)
    {
        string normalizedRoot = NormalizePath(rootDirectory);
        if (string.IsNullOrEmpty(normalizedRoot))
        {
            return false;
        }

        string effectsRoot = CombinePath(normalizedRoot, EffectsDirectoryName);
        return IsPathWithinRoot(effectsRoot, resourcePath);
    }

    /// <summary>
    /// Computes the path of <paramref name="resourcePath"/> relative to <paramref name="rootDirectory"/>
    /// when inside root; otherwise returns the normalized resource path.
    /// </summary>
    public static string GetRelativePath(string rootDirectory, string resourcePath)
    {
        string normalizedRoot = NormalizePath(rootDirectory);
        string normalizedResource = StripRemapSuffix(NormalizePath(resourcePath));
        string prefix = normalizedRoot.EndsWith('/') ? normalizedRoot : normalizedRoot + "/";
        if (normalizedResource.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return normalizedResource[prefix.Length..];
        }

        return normalizedResource;
    }
}
