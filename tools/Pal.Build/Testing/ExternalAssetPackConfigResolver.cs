using System.Text.RegularExpressions;
using Pal.Build.Assets;
using Pal.Build.Core;

namespace Pal.Build.Testing;

public sealed record ExternalAssetPackManifest(bool Found, string PackKind, string PrepareSignature, int FileCount);

public sealed record ExternalAssetPackConfig(
    string Source,
    string PackDir,
    IReadOnlyList<string> Packs,
    string PrepareSignature,
    string CacheKey,
    string GoldensDir,
    bool GoldensHit,
    string AudioManifestUri,
    string CutsceneManifestUri,
    string CampaignDataUri);

public static partial class ExternalAssetPackConfigResolver
{
    private const string WorktreeLocalPackRelDir = ".artifacts/asset-packs";

    [GeneratedRegex(@"raw:sha256-([0-9a-fA-F]+)", RegexOptions.CultureInvariant)]
    private static partial Regex RawSha256Regex();

    public static ExternalAssetPackConfig Resolve(
        string repositoryRoot,
        string? explicitPackDir = null,
        string? envPackDirOverride = null)
    {
        var effectiveEnv = envPackDirOverride ?? Environment.GetEnvironmentVariable("PAL_ASSETS_PACK_DIR");

        string source;
        string sourceLabel;
        string resolvedDir;
        bool isExplicit;

        if (explicitPackDir is not null)
        {
            var trimmed = explicitPackDir.Trim();
            if (trimmed.Length == 0)
            {
                throw new InvalidOperationException(
                    "External asset packs: --assets-pck-dir cannot be empty. Explicit override is fail-closed and will not fall back. Generate them locally with `make assets-pack`.");
            }

            source = "cli";
            sourceLabel = "CLI --assets-pck-dir";
            resolvedDir = RepoRootResolver.ResolvePathUnderRoot(repositoryRoot, trimmed);
            isExplicit = true;
        }
        else if (!string.IsNullOrEmpty(effectiveEnv))
        {
            var trimmed = effectiveEnv.Trim();
            if (trimmed.Length == 0)
            {
                throw new InvalidOperationException(
                    "External asset packs: PAL_ASSETS_PACK_DIR cannot be empty. Explicit override is fail-closed and will not fall back. Generate them locally with `make assets-pack`.");
            }

            source = "env";
            sourceLabel = "environment variable PAL_ASSETS_PACK_DIR";
            resolvedDir = RepoRootResolver.ResolvePathUnderRoot(repositoryRoot, trimmed);
            isExplicit = true;
        }
        else
        {
            source = "worktree-local";
            sourceLabel = $"worktree-local directory ({WorktreeLocalPackRelDir})";
            resolvedDir = Path.GetFullPath(Path.Combine(repositoryRoot, WorktreeLocalPackRelDir));
            isExplicit = false;
        }

        var (_, packs, prepareSignature) = ExternalAssetPackInspector.ValidatePackDirectory(resolvedDir, sourceLabel, isExplicit);

        var cacheRoot = ResolveCacheRoot();
        var rawMatch = RawSha256Regex().Match(prepareSignature);
        var goldenKey = rawMatch.Success
            ? rawMatch.Groups[1].Value.ToLowerInvariant()
            : ExternalAssetPackInspector.ComputeStringSha256Short(prepareSignature);

        var goldensDir = Path.GetFullPath(Path.Combine(cacheRoot, "goldens", goldenKey));
        var goldenManifest = Path.Combine(goldensDir, "golden-manifest.json");

        return new ExternalAssetPackConfig(
            Source: source,
            PackDir: resolvedDir,
            Packs: packs,
            PrepareSignature: prepareSignature,
            CacheKey: $"pck:{prepareSignature}",
            GoldensDir: goldensDir,
            GoldensHit: File.Exists(goldenManifest),
            AudioManifestUri: "res://Assets/Audio/PalAudioManifest.res",
            CutsceneManifestUri: "res://Assets/Cutscenes/PalCutsceneManifest.res",
            CampaignDataUri: "res://Assets/CampaignData/PalCampaignData.res");
    }

    public static ExternalAssetPackManifest ReadManifest(string packPath, string manifestUri)
    {
        var info = ExternalAssetPackInspector.ReadPackManifest(packPath, manifestUri);
        return new ExternalAssetPackManifest(info.Found, info.PackKind, info.PrepareSignature, info.FileCount);
    }

    private static string ResolveCacheRoot()
    {
        var cacheEnv = Environment.GetEnvironmentVariable("PAL_CACHE_DIR");
        if (!string.IsNullOrWhiteSpace(cacheEnv))
        {
            return Path.GetFullPath(cacheEnv);
        }

        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.GetFullPath(Path.Combine(localAppData, "godot-pal-cache"));
        }

        var homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(homeDir))
        {
            homeDir = Path.GetTempPath();
        }

        return Path.GetFullPath(Path.Combine(homeDir, ".cache", "godot-pal-cache"));
    }
}
