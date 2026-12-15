using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pal.Cli.Testing;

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
    private const uint MaxFileCount = 200_000;
    private const ulong MaxManifestBytes = 16UL * 1024UL * 1024UL;

    [GeneratedRegex(@"^\s*PackKind\s*=\s*""([^""]*)""\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PackKindRegex();

    [GeneratedRegex(@"^\s*PrepareSignature\s*=\s*""([^""]*)""\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PrepareSignatureRegex();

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
            resolvedDir = ResolvePathUnderRoot(repositoryRoot, trimmed);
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
            resolvedDir = ResolvePathUnderRoot(repositoryRoot, trimmed);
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
            : ComputeSha256Short(prepareSignature);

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
        var packName = Path.GetFileName(packPath);
        using var fs = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

        var fileLen = fs.Length;
        var fileLenU64 = (ulong)fileLen;
        if (fileLen < 24)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' is truncated or invalid (not a valid GDPC .pck file). Re-run `make assets-pack` to regenerate compatible asset packs.");
        }

        var magicBytes = br.ReadBytes(4);
        if (magicBytes.Length != 4)
        {
            throw new InvalidOperationException($"External asset pack '{packName}' is truncated while reading GDPC header.");
        }

        var magic = Encoding.ASCII.GetString(magicBytes);
        if (!string.Equals(magic, "GDPC", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"External asset pack '{packName}' has invalid GDPC magic '{magic}'.");
        }

        var gdpcVersion = br.ReadUInt32();
        if (gdpcVersion is not (2u or 3u or 4u))
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has unsupported GDPC container format version {gdpcVersion}.");
        }

        var minHeaderAndCount = gdpcVersion >= 3u ? 108L : 100L;
        if (fileLen < minHeaderAndCount)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' is truncated (length {fileLen} < minimum GDPC v{gdpcVersion} header size {minHeaderAndCount}).");
        }

        _ = br.ReadUInt32(); // major
        _ = br.ReadUInt32(); // minor
        _ = br.ReadUInt32(); // patch
        var packFlags = br.ReadUInt32();
        if ((packFlags & 1u) != 0)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has an encrypted directory, which is unsupported.");
        }

        var fileBaseU64 = br.ReadUInt64();
        if (fileBaseU64 > fileLenU64)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has an out-of-range file_base ({fileBaseU64} > {fileLenU64}).");
        }

        var dirOffsetU64 = gdpcVersion >= 3u ? br.ReadUInt64() : 0UL;
        fs.Seek(16 * 4, SeekOrigin.Current); // reserved[16]

        if (gdpcVersion >= 3u)
        {
            if (dirOffsetU64 >= fileLenU64 || (fileLenU64 - dirOffsetU64) < 4UL)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' has an out-of-range directory offset ({dirOffsetU64}).");
            }

            fs.Seek((long)dirOffsetU64, SeekOrigin.Begin);
        }
        else if ((fileLen - fs.Position) < 4)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' is truncated before directory file count.");
        }

        var fileCount = br.ReadUInt32();
        if (fileCount > MaxFileCount)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has an unreasonable directory entry count ({fileCount} > {MaxFileCount}).");
        }

        for (uint i = 0; i < fileCount; i++)
        {
            if ((fileLen - fs.Position) < 4)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated in directory entry {i} (path length).");
            }

            var pathLenU32 = br.ReadUInt32();
            if (pathLenU32 == 0 || pathLenU32 > 65536u)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' has corrupt directory entry path length ({pathLenU32}).");
            }

            var pathLen = (int)pathLenU32;
            if ((fileLen - fs.Position) < (pathLen + 36L))
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated in directory entry {i}.");
            }

            var pathBytes = br.ReadBytes(pathLen);
            if (pathBytes.Length != pathLen)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated while reading path in directory entry {i}.");
            }

            var rawPath = Encoding.UTF8.GetString(pathBytes).TrimEnd('\0');
            var normPath = rawPath.StartsWith("res://", StringComparison.Ordinal) ? rawPath : "res://" + rawPath;
            var entryOffsetU64 = br.ReadUInt64();
            var entrySizeU64 = br.ReadUInt64();
            var md5Bytes = br.ReadBytes(16);
            if (md5Bytes.Length != 16)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated while reading MD5 in directory entry {i}.");
            }

            var entryFlags = br.ReadUInt32();
            if (!string.Equals(normPath, manifestUri, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if ((entryFlags & 1u) != 0)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' has an encrypted manifest '{manifestUri}', which is unsupported.");
            }

            if (entryOffsetU64 > (fileLenU64 - fileBaseU64))
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' has corrupt manifest offset for '{manifestUri}'.");
            }

            var absOffset = (long)(fileBaseU64 + entryOffsetU64);
            var remainingFromOffset = (ulong)(fileLen - absOffset);
            if (entrySizeU64 > remainingFromOffset || entrySizeU64 > MaxManifestBytes)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' has corrupt manifest bounds for '{manifestUri}'.");
            }

            var manifestLen = (int)entrySizeU64;
            fs.Seek(absOffset, SeekOrigin.Begin);
            var manifestBytes = br.ReadBytes(manifestLen);
            if (manifestBytes.Length != manifestLen)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated while reading manifest '{manifestUri}'.");
            }

            var manifestText = Encoding.UTF8.GetString(manifestBytes);
            var packKindMatch = PackKindRegex().Match(manifestText);
            var prepSigMatch = PrepareSignatureRegex().Match(manifestText);

            return new ExternalAssetPackManifest(
                Found: true,
                PackKind: packKindMatch.Success ? packKindMatch.Groups[1].Value : string.Empty,
                PrepareSignature: prepSigMatch.Success ? prepSigMatch.Groups[1].Value : string.Empty,
                FileCount: (int)fileCount);
        }

        return new ExternalAssetPackManifest(false, string.Empty, string.Empty, (int)fileCount);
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

    private static string ResolvePathUnderRoot(string root, string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(root, path));
    }

    private static string ComputeSha256Short(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }
}
