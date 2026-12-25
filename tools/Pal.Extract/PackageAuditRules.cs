namespace Pal.Extract;

/// <summary>Shared zero-copyright (shell) and embedded-completeness path matching rules
/// consumed by both <see cref="ShellPackageAuditor"/> (Win64) and <see cref="ApkPackageAuditor"/> (Android).</summary>
internal static class PackageAuditRules
{
    public static readonly string[] RequiredEmbeddedAssetFiles =
    [
        "Dialogue/Dialogue/Font.res",
        "Dialogue/Dialogue/Language.zh-Hans.res",
        "Dialogue/Dialogue/Prompt-00.res",
        "Dialogue/Dialogue/Prompt-01.res",
        "Dialogue/Dialogue/Prompt-02.res",
        "World/WorldManifest.res",
        "Audio/PalAudioManifest.res",
        "Cutscenes/PalCutsceneManifest.res",
        "CampaignData/PalCampaignData.res",
        "UiSprite/Sprites/9.res",
        "EffectSprite/Sprites/10.res",
    ];

    public static readonly string[] RequiredEmbeddedAssetDirectories =
    [
        "FireEffects/Sprites/",
        "FighterSprites/Sprites/",
        "EnemySprites/Sprites/",
        "ItemBitmaps/Sprites/",
    ];

    // ZstdSharp.Port ships ZstdSharp.dll. Neither it nor its offline hosts belong in a client.
    private static readonly HashSet<string> OfflineAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "ZstdSharp.dll", "ZstdSharp.Port.dll", "Pal.Extract.dll", "Pal.Build.dll",
    };

    private static readonly string[] ShellForbiddenDirectorySegments = ["Assets", "Samples", "Editor"];
    private static readonly string[] ShellForbiddenExtensions = [".mkf", ".slf", ".ogg", ".wav", ".ogv"];
    private static readonly string[] ShellForbiddenExactFileNames = ["m.msg", "word.dat"];

    private static readonly string[] EmbeddedForbiddenDirectorySegments = ["Samples", "Editor", ".stamps"];
    private static readonly string[] EmbeddedForbiddenExtensions = [".mkf", ".slf", ".msg", ".avi", ".pat", ".wor"];
    private static readonly string[] EmbeddedForbiddenExactFileNames =
    [
        "m.msg",
        "word.dat",
        ".gdignore",
        "cache-manifest.json",
        "golden-manifest.json",
        "closure-audit.json",
    ];

    public static string? MatchShellForbiddenPath(string path) =>
        MatchForbiddenPath(path, ShellForbiddenDirectorySegments, ShellForbiddenExactFileNames, ShellForbiddenExtensions);

    public static string? MatchEmbeddedForbiddenPath(string path) =>
        MatchForbiddenPath(path, EmbeddedForbiddenDirectorySegments, EmbeddedForbiddenExactFileNames, EmbeddedForbiddenExtensions);

    public static void ValidateEmbeddedCoreAssets(
        IReadOnlySet<string> virtualAssetPaths,
        string containerLabel,
        string pathPrefix,
        List<string> violations)
    {
        foreach (string requiredFile in RequiredEmbeddedAssetFiles)
        {
            string expectedPath = "Assets/" + requiredFile;
            string expectedRemapPath = expectedPath + ".remap";
            if (!virtualAssetPaths.Contains(expectedPath) && !virtualAssetPaths.Contains(expectedRemapPath))
            {
                violations.Add($"{containerLabel} is missing required core modern asset: '{pathPrefix}{expectedPath}'");
            }
        }

        foreach (string requiredDir in RequiredEmbeddedAssetDirectories)
        {
            string expectedPrefix = "Assets/" + requiredDir;
            bool hasAny = virtualAssetPaths.Any(path =>
                path.StartsWith(expectedPrefix, StringComparison.Ordinal)
                && !path.AsSpan(expectedPrefix.Length).ContainsAny('/', '\\')
                && (path.EndsWith(".res", StringComparison.Ordinal)
                    || path.EndsWith(".res.remap", StringComparison.Ordinal)));
            if (!hasAny)
            {
                violations.Add($"{containerLabel} is missing required core modern asset domain files under: '{pathPrefix}{expectedPrefix}'");
            }
        }
    }

    private static string? MatchForbiddenPath(
        string path,
        string[] forbiddenDirs,
        string[] forbiddenExactFiles,
        string[] forbiddenExts)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["res://".Length..];

        bool isDirectoryOnly = normalized.EndsWith('/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return null;

        int dirSegmentLimit = isDirectoryOnly ? segments.Length : segments.Length - 1;
        for (int i = 0; i < dirSegmentLimit; i++)
        {
            foreach (string forbiddenDir in forbiddenDirs)
            {
                if (string.Equals(segments[i], forbiddenDir, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden directory '{forbiddenDir}/'";
            }
        }

        if (!isDirectoryOnly)
        {
            string fileName = segments[^1];
            if (OfflineAssemblies.Contains(fileName))
                return $"offline-only assembly '{fileName}'";
            foreach (string forbiddenExact in forbiddenExactFiles)
            {
                if (string.Equals(fileName, forbiddenExact, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden file '{forbiddenExact}'";
            }

            foreach (string forbiddenExt in forbiddenExts)
            {
                if (fileName.EndsWith(forbiddenExt, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden extension '*{forbiddenExt}'";
            }
        }

        return null;
    }
}
