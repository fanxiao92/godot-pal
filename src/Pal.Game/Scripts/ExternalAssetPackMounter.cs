using System;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Game.Resources;

namespace Pal.Game;

/// <summary>Runtime adapter that discovers, mounts, and manifest-validates external native
/// <c>.pck</c> asset packs before <see cref="Main._Ready"/> validates default launch assets
/// (M11-1 #357, ADR-0010).</summary>
public static class ExternalAssetPackMounter
{
    public static ExternalAssetPackPlan Mount(
        string? cliAssetsPackDir,
        string? envAssetsPackDir,
        string? executableDir)
    {
        ExternalAssetPackLocation location = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir,
            envAssetsPackDir,
            executableDir);

        return MountLocation(location);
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

        foreach (ExternalAssetPackEntry entry in plan.Packs)
        {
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
                        manifest.FormatVersion,
                        manifest.PackKind ?? string.Empty,
                        manifest.PrepareSignature ?? string.Empty);
                }
            }

            ExternalAssetPackPolicy.ValidateManifest(entry, snapshot, manifestExists);
        }

        return plan;
    }
}
