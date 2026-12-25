using System;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Game.Resources;

namespace Pal.Game;

/// <summary>Runtime adapter that discovers, mounts, and manifest-validates canonical external native
/// <c>.pck</c> asset packs before <see cref="Main._Ready"/> validates required campaign assets
/// (ADR-0017). Supports both pure-engine shell mode (fail-closed dual base packs + optional patches)
/// and natively embedded asset builds (optional external overlay <c>.pck</c> chain).</summary>
public static class ExternalAssetPackMounter
{
    public static bool HasEmbeddedCoreAssets()
    {
        foreach (string markerUri in ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris)
        {
            if (!ResourceLoader.Exists(markerUri))
                return false;
        }
        return true;
    }

    public static string ResolveDefaultAndroidExternalPacksDir()
    {
        string? storageRoot = OS.GetEnvironment("EXTERNAL_STORAGE");
        if (string.IsNullOrWhiteSpace(storageRoot))
            storageRoot = System.Environment.GetEnvironmentVariable("EXTERNAL_STORAGE");
        return ExternalAssetPackPolicy.BuildAndroidExternalPacksDir(storageRoot);
    }

    public static ExternalAssetPackPlan Mount(
        string? cliAssetsPackDir,
        string? envAssetsPackDir,
        bool isTemplateBuild,
        string? executableDir,
        string? worktreeLocalPackDir = null,
        bool isAndroid = false,
        string? androidExternalPacksDir = null)
    {
        ExternalAssetPackLocation location = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir,
            envAssetsPackDir,
            isTemplateBuild,
            executableDir,
            worktreeLocalPackDir,
            isAndroid,
            androidExternalPacksDir);

        if (HasEmbeddedCoreAssets())
            return MountOverlayLocation(location);

        // The shipped shell process starts without embedded core assets. Godot merges new packs into
        // res:// and cannot unmount them, so even a single old or loose sprite could satisfy a later gate.
        const string root = ExternalAssetPackPolicy.CanonicalAssetRootUri;
        if (DirAccess.DirExistsAbsolute(root) || Directory.Exists(ProjectSettings.GlobalizePath(root)))
            throw new InvalidDataException(
                $"Unexpected content at '{root}' before mounting external packs. " +
                "Remove loose assets and restart with a clean game shell. " +
                $"For outdated or incomplete embedded assets, run `{ExternalAssetPackPolicy.PrepareCommandHint}` " +
                "and rebuild the embedded package.");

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
        string[] topLevelFiles = EnumerateTopLevelFiles(location.LocationPath, locationExists);

        ExternalAssetPackPlan plan = ExternalAssetPackPolicy.BuildMountPlan(
            location,
            locationExists,
            topLevelFiles);

        MountPlanEntries(plan);
        return plan;
    }

    public static ExternalAssetPackPlan MountOverlayLocation(ExternalAssetPackLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);

        bool locationExists = Directory.Exists(location.LocationPath);
        string[] topLevelFiles = EnumerateTopLevelFiles(location.LocationPath, locationExists);

        ExternalAssetPackPlan plan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            location,
            locationExists,
            topLevelFiles);

        MountPlanEntries(plan);
        return plan;
    }

    private static string[] EnumerateTopLevelFiles(string locationPath, bool locationExists) =>
        locationExists
            ? Directory.EnumerateFiles(locationPath, "*", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToArray()
            : [];

    private static void MountPlanEntries(ExternalAssetPackPlan plan)
    {
        ExternalAssetPackLocation location = plan.Location;
        string? baseSignature = null;
        foreach (ExternalAssetPackEntry entry in plan.Packs)
        {
            // LoadResourcePack overlays res://. An earlier pack must never supply the next base manifest.
            if (entry.Required && baseSignature is not null && ResourceLoader.Exists(entry.ManifestUri))
                throw new InvalidDataException(
                    $"Manifest '{entry.ManifestUri}' already exists before mounting '{entry.PackFileName}'. " +
                    $"Re-run `{ExternalAssetPackPolicy.PrepareCommandHint}` to regenerate both packs together.");

            string fullPath = Path.Combine(location.LocationPath, entry.PackFileName);
            // Optional base overlays obey the same policy. Export and patch remaps remain legal.
            if (ExternalAssetPackPolicy.IsBasePackFileName(entry.PackFileName))
            {
                try
                {
                    using var stream = File.OpenRead(fullPath);
                    ExternalAssetPackPolicy.ValidateBasePackDirectory(stream, entry.PackFileName);
                }
                catch (InvalidDataException error)
                {
                    throw new InvalidDataException(NativeContentDependencies.WithRebuildHint(error.Message), error);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidDataException(NativeContentDependencies.WithRebuildHint(
                        $"Cannot read GDPC directory for '{entry.PackFileName}'."), error);
                }
            }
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
    }
}
