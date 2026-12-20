using System;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Game.Resources;

namespace Pal.Game;

/// <summary>Runtime adapter that discovers, mounts, and manifest-validates canonical external native
/// <c>.pck</c> asset packs before <see cref="Main._Ready"/> validates required campaign assets
/// (ADR-0017).</summary>
public static class ExternalAssetPackMounter
{
    public static ExternalAssetPackPlan Mount(
        string? cliAssetsPackDir,
        string? envAssetsPackDir,
        bool isTemplateBuild,
        string? executableDir,
        string? worktreeLocalPackDir = null)
    {
        ExternalAssetPackLocation location = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir,
            envAssetsPackDir,
            isTemplateBuild,
            executableDir,
            worktreeLocalPackDir);

        // The shipped process starts with a bare shell. Godot merges new packs into res://
        // and cannot unmount them, so even a single old or loose sprite could satisfy a later gate.
        const string root = ExternalAssetPackPolicy.CanonicalAssetRootUri;
        if (DirAccess.DirExistsAbsolute(root) || Directory.Exists(ProjectSettings.GlobalizePath(root)))
            throw new InvalidDataException(
                $"Unexpected content at '{root}' before mounting external packs. " +
                "Remove loose assets and restart with a clean game shell.");

        return MountLocation(location);
    }

    public static string? ResolveDefaultWorktreeLocalPackDir()
    {
        string projectDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ProjectSettings.GlobalizePath("res://")));
        string repoRoot = Path.GetFullPath(Path.Combine(projectDir, "..", ".."));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(
            repoRoot,
            ExternalAssetPackPolicy.WorktreeLocalRelativeDir.Replace('/', Path.DirectorySeparatorChar))));
    }

    public static ExternalAssetPackPlan MountLocation(ExternalAssetPackLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);

        bool locationExists = Directory.Exists(location.LocationPath);
        string[] topLevelFiles = locationExists
            ? Directory.EnumerateFiles(location.LocationPath, "*", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToArray()
            : [];

        ExternalAssetPackPlan plan = ExternalAssetPackPolicy.BuildMountPlan(
            location,
            locationExists,
            topLevelFiles);

        string? baseSignature = null;
        foreach (ExternalAssetPackEntry entry in plan.Packs)
        {
            // LoadResourcePack overlays res://. An earlier pack must never supply the next base manifest.
            if (entry.Required && baseSignature is not null && ResourceLoader.Exists(entry.ManifestUri))
                throw new InvalidDataException(
                    $"Manifest '{entry.ManifestUri}' already exists before mounting '{entry.PackFileName}'. " +
                    $"Re-run `{ExternalAssetPackPolicy.PrepareCommandHint}` to regenerate both packs together.");

            string fullPath = Path.Combine(location.LocationPath, entry.PackFileName);
            if (!ProjectSettings.LoadResourcePack(fullPath, replaceFiles: true))
                throw new InvalidDataException(ExternalAssetPackPolicy.FormatLoadPackFailure(location, entry, fullPath));

            bool manifestExists = ResourceLoader.Exists(entry.ManifestUri);
            ExternalAssetPackManifestSnapshot? snapshot = null;
            if (manifestExists)
            {
                Resource? loaded = ResourceLoader.Load(
                    entry.ManifestUri,
                    cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                if (loaded is PalAssetPackManifest manifest)
                {
                    snapshot = new ExternalAssetPackManifestSnapshot(
                        manifest.PackKind ?? string.Empty,
                        manifest.PrepareSignature ?? string.Empty);
                }
            }

            ExternalAssetPackPolicy.ValidateManifest(entry, snapshot, manifestExists);
            if (entry.Required)
            {
                baseSignature ??= snapshot!.PrepareSignature;
                if (!string.Equals(baseSignature, snapshot!.PrepareSignature, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"External asset pack '{entry.PackFileName}' has a mismatched PrepareSignature. " +
                        $"Re-run `{ExternalAssetPackPolicy.PrepareCommandHint}` to regenerate both packs together.");
            }
        }

        return plan;
    }
}
