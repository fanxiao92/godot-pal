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
    private const string AssetsPackFileName = "pal-assets.pck";
    private const string AudioPackFileName = "pal-audio.pck";
    private const string PatchPackPrefix = "pal-patch-";
    private const string ManifestUriPrefix = "res://Assets/Pal/Packs";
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

        var (packs, prepareSignature) = ValidatePackDirectory(resolvedDir, sourceLabel, isExplicit);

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
            AudioManifestUri: "res://Assets/Pal/Audio/PalAudioManifest.tres",
            CutsceneManifestUri: "res://Assets/Pal/Cutscenes/PalCutsceneManifest.tres",
            CampaignDataUri: "res://Assets/Pal/CampaignData/PalCampaignData.tres");
    }

    public static ExternalAssetPackManifest ReadManifest(string packPath, string manifestUri)
    {
        var info = ExternalAssetPackInspector.ReadPackManifest(packPath, manifestUri);
        return new ExternalAssetPackManifest(info.Found, info.PackKind, info.PrepareSignature, info.FileCount);
    }

    private static (IReadOnlyList<string> Packs, string PrepareSignature) ValidatePackDirectory(
        string packDir,
        string sourceLabel,
        bool isExplicit)
    {
        var noFallback = isExplicit ? " Explicit override is fail-closed and will not fall back." : string.Empty;
        var hint = $"Place {AssetsPackFileName} and {AudioPackFileName} in '{packDir}', or specify PAL_ASSETS_PACK_DIR / --assets-pck-dir <dir>. Generate them locally with `make assets-pack`.";

        if (!Directory.Exists(packDir))
        {
            throw new InvalidOperationException(
                $"External asset pack directory from {sourceLabel} does not exist: '{packDir}'.{noFallback} {hint}");
        }

        var topFiles = Directory.EnumerateFiles(packDir).Select(p => new FileInfo(p)).ToList();
        var assetsFile = topFiles.FirstOrDefault(f => string.Equals(f.Name, AssetsPackFileName, StringComparison.OrdinalIgnoreCase));
        var audioFile = topFiles.FirstOrDefault(f => string.Equals(f.Name, AudioPackFileName, StringComparison.OrdinalIgnoreCase));

        var missing = new List<string>();
        if (assetsFile is null) missing.Add(AssetsPackFileName);
        if (audioFile is null) missing.Add(AudioPackFileName);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Missing required external asset pack(s) in {sourceLabel} ('{packDir}'): {string.Join(", ", missing)}.{noFallback} {hint}");
        }

        var checks = new List<(FileInfo File, string ManifestUri, bool Required, string ExpectedKind)>
        {
            (assetsFile!, $"{ManifestUriPrefix}/pal-assets.manifest.tres", true, "assets"),
            (audioFile!, $"{ManifestUriPrefix}/pal-audio.manifest.tres", true, "audio"),
        };

        var patchFiles = topFiles
            .Where(f =>
                f.Name.Length > PatchPackPrefix.Length + 4 &&
                f.Name.StartsWith(PatchPackPrefix, StringComparison.OrdinalIgnoreCase) &&
                f.Name.EndsWith(".pck", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(f => f.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var pf in patchFiles)
        {
            var stem = Path.GetFileNameWithoutExtension(pf.Name);
            checks.Add((pf, $"{ManifestUriPrefix}/{stem}.manifest.tres", false, "patch"));
        }

        var prepareSignature = string.Empty;
        var validatedNames = new List<string>();
        foreach (var (packFile, manifestUri, required, expectedKind) in checks)
        {
            var manifest = ReadManifest(packFile.FullName, manifestUri);
            if (!manifest.Found)
            {
                if (required)
                {
                    throw new InvalidOperationException(
                        $"Required external asset pack '{packFile.Name}' is missing native manifest '{manifestUri}'.{noFallback} Re-run `make assets-pack` to regenerate compatible asset packs.");
                }

                validatedNames.Add(packFile.Name);
                continue;
            }

            if (!string.Equals(manifest.PackKind, expectedKind, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packFile.Name}' has mismatched PackKind '{manifest.PackKind}' (expected '{expectedKind}').{noFallback}");
            }

            if (string.IsNullOrWhiteSpace(manifest.PrepareSignature))
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packFile.Name}' has an empty PrepareSignature in '{manifestUri}'.{noFallback}");
            }

            if (string.Equals(expectedKind, "assets", StringComparison.Ordinal))
            {
                prepareSignature = manifest.PrepareSignature;
            }

            validatedNames.Add(packFile.Name);
        }

        return (validatedNames, prepareSignature);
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
