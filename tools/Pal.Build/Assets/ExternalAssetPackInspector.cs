using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pal.Build.Core;
using Pal.Core;
using Pal.Extract;

namespace Pal.Build.Assets;

public sealed record ExternalPackManifestInfo(
    bool Found,
    string PackKind,
    string PrepareSignature,
    int FileCount);

public sealed record ExternalAssetPackConfig(
    bool Enabled,
    string Source,
    string PackDir,
    string[] Packs,
    string PrepareSignature,
    string CacheKey,
    string GoldensDir,
    bool GoldensHit,
    string AudioManifestUri,
    string CutsceneManifestUri,
    string CampaignDataUri);

public sealed record T3StagingInfo(
    bool Configured,
    string? RawHash,
    string? PrepareSignature,
    string CacheRoot,
    string? StagingDir,
    string? GoldensDir,
    bool StagingHit,
    bool GoldensHit,
    string? GoldenManifest,
    bool PreparedNow = false,
    string[]? RebuiltSubdomains = null,
    string CutsceneVideosStatus = "cached");

public sealed record T3SubdomainSpec(
    string Name,
    string Subdir,
    string MarkerRelPath,
    string Hash);

public sealed record StagingReadinessResult(
    bool IsReady,
    T3StagingInfo StagingInfo,
    string[] MissingOrStaleSubdomains,
    bool ClosureAuditReady,
    string? Reason);

public static partial class ExternalAssetPackInspector
{
    public const string CanonicalAssetRootUri = "res://Assets";
    public const string ClosureAuditStampRelPath = ".stamps/closure-audit.json";
    public const string ExternalAssetsPackFileName = "pal-assets.pck";
    public const string ExternalAudioPackFileName = "pal-audio.pck";
    public const string ExternalPatchPackPrefix = "pal-patch-";
    public const string ExternalPackManifestUriPrefix = "res://Assets/Packs";
    public const string ExternalWorktreeLocalPackRelDir = ".artifacts/asset-packs";

    public static readonly string[] CoreRawArchives =
    [
        "sss.mkf", "data.mkf", "map.mkf", "gop.mkf", "mgo.mkf",
        "pat.mkf", "rgm.mkf", "m_chs.slf", "m_eng.slf",
        "mus.mkf", "sounds.mkf",
    ];

    public static readonly string[] OptionalRawArchives =
    [
        "m.msg", "word.dat", "abc.mkf", "f.mkf", "fbp.mkf", "fire.mkf", "ball.mkf", "rng.mkf",
    ];

    [GeneratedRegex(@"(?m)^\s*PackKind\s*=\s*""([^""]*)""\s*$", RegexOptions.Compiled)]
    private static partial Regex PackKindRegex();

    [GeneratedRegex(@"(?m)^\s*PrepareSignature\s*=\s*""([^""]*)""\s*$", RegexOptions.Compiled)]
    private static partial Regex PrepareSignatureRegex();

    [GeneratedRegex(@"raw:sha256-([0-9a-fA-F]+)", RegexOptions.Compiled)]
    private static partial Regex RawSha256Regex();

    public static string GetRawDataDirectory()
    {
        var rawDir = Environment.GetEnvironmentVariable("PAL_RAW_DATA_DIR");
        if (string.IsNullOrWhiteSpace(rawDir))
        {
            throw new InvalidOperationException(
                "PAL_RAW_DATA_DIR is not set. Set PAL_RAW_DATA_DIR to the local directory containing original PAL game archives (SSS.MKF, DATA.MKF, MAP.MKF, GOP.MKF, MGO.MKF, PAT.MKF, RGM.MKF, m_chs.slf, m_eng.slf).");
        }

        var full = Path.GetFullPath(rawDir);
        if (!Directory.Exists(full))
        {
            throw new InvalidOperationException("PAL_RAW_DATA_DIR does not point to an existing directory (private path omitted).");
        }

        return full;
    }

    public static string ComputeFileSha256Lower(string path)
    {
        using var fs = File.OpenRead(path);
        var hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string ComputeStringSha256Short(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    public static SortedDictionary<string, string> GetRawArchiveMap(string rawDataDir)
    {
        var byLower = new Dictionary<string, FileInfo>(StringComparer.Ordinal);
        foreach (var filePath in Directory.EnumerateFiles(rawDataDir))
        {
            var fi = new FileInfo(filePath);
            byLower[fi.Name.ToLowerInvariant()] = fi;
        }

        var missing = CoreRawArchives.Where(name => !byLower.ContainsKey(name)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"PAL_RAW_DATA_DIR is missing required archive(s): {string.Join(", ", missing)}.");
        }

        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in CoreRawArchives.Concat(OptionalRawArchives).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (byLower.TryGetValue(name, out var fi))
            {
                var h = ComputeFileSha256Lower(fi.FullName);
                hashes[name] = $"{name}|{fi.Length}|{h}";
            }
        }

        return hashes;
    }

    public static string GetCutsceneAviFingerprint(string? rawDataDir)
    {
        if (string.IsNullOrWhiteSpace(rawDataDir) || !Directory.Exists(rawDataDir))
        {
            return "avi:none";
        }

        var searchDirs = new List<string> { rawDataDir };
        var aviSubdir = Directory.EnumerateDirectories(rawDataDir)
            .FirstOrDefault(d => string.Equals(Path.GetFileName(d), "avi", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(aviSubdir))
        {
            searchDirs.Add(aviSubdir);
        }

        var parts = new List<string>();
        for (var i = 1; i <= 6; i++)
        {
            var name = $"{i}.avi";
            FileInfo? match = null;
            foreach (var dir in searchDirs)
            {
                var file = Directory.EnumerateFiles(dir)
                    .FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
                if (file is not null)
                {
                    match = new FileInfo(file);
                    break;
                }
            }

            if (match is not null)
            {
                var h = ComputeFileSha256Lower(match.FullName);
                parts.Add($"{name}|{match.Length}|{h}");
            }
        }

        return parts.Count == 0 ? "avi:none" : string.Join(';', parts);
    }

    public static string GetRawDataHash(string rawDataDir)
    {
        var hashes = GetRawArchiveMap(rawDataDir);
        return ComputeStringSha256Short(string.Join('\n', hashes.Values));
    }

    public static IReadOnlyList<T3SubdomainSpec> GetSubdomainPlan(
        IReadOnlyDictionary<string, string> rawFileHashes,
        string aviFingerprint = "avi:none")
    {
        string ComputeHash(string name, string[] archives, string paramsText)
        {
            var parts = new List<string>
            {
                $"name={name}",
                $"root={CanonicalAssetRootUri}",
                $"params={paramsText}",
            };

            foreach (var arch in archives.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
            {
                parts.Add(rawFileHashes.TryGetValue(arch, out var entry) ? entry : $"{arch}|<absent>");
            }

            return ComputeStringSha256Short(string.Join('\n', parts));
        }

        return
        [
            new T3SubdomainSpec("dialogue", "Dialogue", "Dialogue/Dialogue/Font.res",
                ComputeHash("dialogue", ["m_chs.slf", "m_eng.slf", "rgm.mkf", "data.mkf"], "extract-dialogue-all-portraits-mobile-ui-v2;resource=rscc-v1")),
            new T3SubdomainSpec("world", "World", "World/WorldManifest.res",
                ComputeHash("world", ["sss.mkf", "data.mkf", "map.mkf", "gop.mkf", "mgo.mkf", "pat.mkf"], "scenes=all;palette=0;lighting=day;no-preview;map=u32;resource=rscc-v1")),
            new T3SubdomainSpec("audio", "Audio", "Audio/PalAudioManifest.res",
                ComputeHash("audio", ["mus.mkf", "sounds.mkf"], "bgm=all;sfx=qoa;fmt=2;resource=rscc-v1")),
            new T3SubdomainSpec("cutscenes", "Cutscenes", "Cutscenes/PalCutsceneManifest.res",
                ComputeHash("cutscenes", ["rng.mkf", "fbp.mkf", "mgo.mkf"], "rng=all;fbp=all;mgo=default;resource=rscc-v1")),
            new T3SubdomainSpec("cutscene-videos", "CutsceneVideos", string.Empty,
                ComputeHash("cutscene-videos", [], $"avi-1..6:yuv420p;{aviFingerprint}")),
            new T3SubdomainSpec("fire-effects", "FireEffects", "FireEffects/Sprites",
                ComputeHash("fire-effects", ["fire.mkf", "pat.mkf"], "mode=fire")),
            new T3SubdomainSpec("effect-sprite", "EffectSprite", "EffectSprite/Sprites/10.res",
                ComputeHash("effect-sprite", ["data.mkf", "pat.mkf"], "mode=effect")),
            new T3SubdomainSpec("ui-sprite", "UiSprite", "UiSprite/Sprites/9.res",
                ComputeHash("ui-sprite", ["data.mkf", "pat.mkf"], "mode=ui")),
            new T3SubdomainSpec("fighter-sprites", "FighterSprites", "FighterSprites/Sprites",
                ComputeHash("fighter-sprites", ["f.mkf", "pat.mkf"], "mode=f")),
            new T3SubdomainSpec("enemy-sprites", "EnemySprites", "EnemySprites/Sprites",
                ComputeHash("enemy-sprites", ["abc.mkf", "pat.mkf"], "mode=abc")),
            new T3SubdomainSpec("item-bitmaps", "ItemBitmaps", "ItemBitmaps/Sprites",
                ComputeHash("item-bitmaps", ["ball.mkf", "pat.mkf"], "archive=ball")),
            new T3SubdomainSpec("campaign-data", "CampaignData", "CampaignData/PalCampaignData.res",
                ComputeHash("campaign-data", ["sss.mkf", "data.mkf", "m_chs.slf", "m_eng.slf", "word.dat"], "export-campaign-data;resource=rscc-v1")),
        ];
    }

    public static string ComputeSubdomainPlanHash(IReadOnlyList<T3SubdomainSpec> subdomainPlan)
    {
        var lines = subdomainPlan
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .Select(s => $"{s.Name}={s.Hash}");
        return ComputeStringSha256Short(string.Join('\n', lines));
    }

    // A text-format worktree can replace whole subdomains after our audit. Never share
    // its staging directory, even for identical raw data and prepare signatures.
    public static string GetStagingDirectory(string cacheRoot, string rawHash) =>
        Path.GetFullPath(Path.Combine(cacheRoot, "staging", rawHash + "-rscc-v1"));

    public static T3StagingInfo GetStagingInfo(bool requireRawData)
    {
        var cacheRoot = SingleDomainPrepareExecutor.ResolveCacheRoot();
        var rawEnv = Environment.GetEnvironmentVariable("PAL_RAW_DATA_DIR");
        var rawPresent = !string.IsNullOrWhiteSpace(rawEnv) && Directory.Exists(rawEnv);

        string rawDir;
        if (requireRawData)
        {
            rawDir = GetRawDataDirectory();
        }
        else if (rawPresent)
        {
            rawDir = Path.GetFullPath(rawEnv!);
        }
        else
        {
            return new T3StagingInfo(
                Configured: false,
                RawHash: null,
                PrepareSignature: null,
                CacheRoot: cacheRoot,
                StagingDir: null,
                GoldensDir: null,
                StagingHit: false,
                GoldensHit: false,
                GoldenManifest: null);
        }

        var rawHash = GetRawDataHash(rawDir);
        var stagingDir = GetStagingDirectory(cacheRoot, rawHash);
        var goldensDir = Path.GetFullPath(Path.Combine(cacheRoot, "goldens", rawHash));
        var stagingManifest = Path.Combine(stagingDir, "cache-manifest.json");
        var goldenManifest = Path.Combine(goldensDir, "golden-manifest.json");

        return new T3StagingInfo(
            Configured: true,
            RawHash: rawHash,
            PrepareSignature: $"raw:sha256-{rawHash}",
            CacheRoot: cacheRoot,
            StagingDir: stagingDir,
            GoldensDir: goldensDir,
            StagingHit: IsPlainCachePath(stagingManifest),
            GoldensHit: File.Exists(goldenManifest),
            GoldenManifest: goldenManifest);
    }

    private enum CacheLeaf { File, Directory, ReplaceableMarker }

    internal static bool IsPlainCachePath(string path, bool directory = false, bool allowMissing = false) =>
        IsPlainCachePath(path, directory ? CacheLeaf.Directory : CacheLeaf.File, allowMissing);

    // Check ancestors before querying even the attributes of a descendant. Only the
    // writer may accept a missing suffix; a link is never an ordinary cache miss there.
    private static bool IsPlainCachePath(string path, CacheLeaf leaf, bool allowMissing)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string current = Path.GetPathRoot(full)!;
            foreach (string segment in full[current.Length..].Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, segment);
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
                // Publication replaces the whole domain, never the marker in isolation.
                if (current == full && leaf == CacheLeaf.ReplaceableMarker) return true;
                bool expectDirectory = current != full || leaf == CacheLeaf.Directory;
                if (((attributes & FileAttributes.Directory) != 0) != expectDirectory) return false;
            }
            return true;
        }
        catch (FileNotFoundException) { return allowMissing; }
        catch (DirectoryNotFoundException) { return allowMissing; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void ValidateStagingPathsForWrite(string stagingDir, IEnumerable<T3SubdomainSpec> plan)
    {
        void Check(string relative, CacheLeaf leaf = CacheLeaf.File)
        {
            if (!IsPlainCachePath(Path.Combine(stagingDir, relative), leaf, allowMissing: true))
                throw new InvalidOperationException("Unsafe staging path. Check cache directories and links (private paths omitted).");
        }

        Check("cache-manifest.json");
        Check(".gdignore");
        Check(ClosureAuditStampRelPath);
        foreach (var sub in plan)
        {
            Check($".stamps/{sub.Name}.json");
            Check(sub.Subdir, CacheLeaf.Directory);
            if (!string.IsNullOrWhiteSpace(sub.MarkerRelPath)) Check(sub.MarkerRelPath, CacheLeaf.ReplaceableMarker);
        }
    }

    // Probe actual names only below the caller's staging root, after excluding links.
    private static bool HasExactMarkerPath(string stagingDir, string relative, bool directory)
    {
        if (!IsPlainCachePath(Path.Combine(stagingDir, relative), directory)) return false;
        string parent = stagingDir;
        foreach (string segment in relative.Split('/'))
        {
            if (!Directory.EnumerateFileSystemEntries(parent, segment)
                .Any(entry => string.Equals(Path.GetFileName(entry), segment, StringComparison.Ordinal)))
                return false;
            parent = Path.Combine(parent, segment);
        }
        return true;
    }

    public static bool IsSubdomainStaged(string stagingDir, T3SubdomainSpec subdomain)
    {
        var stampPath = Path.Combine(stagingDir, ".stamps", $"{subdomain.Name}.json");
        if (!IsPlainCachePath(stampPath))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(stampPath, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("hash", out var hashProp)
                || !string.Equals(hashProp.GetString(), subdomain.Hash, StringComparison.Ordinal))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(subdomain.MarkerRelPath)) return true;
            bool directory = !subdomain.MarkerRelPath.EndsWith(".res", StringComparison.Ordinal);
            if (!HasExactMarkerPath(stagingDir, subdomain.MarkerRelPath, directory)) return false;
            if (directory) return true;

            // Readiness is a cheap probe; full frame validation belongs to the closure audit.
            using var marker = File.OpenRead(Path.Combine(stagingDir, subdomain.MarkerRelPath));
            GodotBinaryResourceReader.ValidateRsccEnvelope(marker, (ulong)marker.Length);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return false;
        }
    }

    public static StagingReadinessResult InspectStagingReadiness(bool requireRawData = true)
    {
        var info = GetStagingInfo(requireRawData);
        if (!info.Configured || string.IsNullOrWhiteSpace(info.StagingDir))
        {
            return new StagingReadinessResult(
                IsReady: false,
                StagingInfo: info,
                MissingOrStaleSubdomains: [],
                ClosureAuditReady: false,
                Reason: "PAL_RAW_DATA_DIR is not configured or does not exist.");
        }

        var rawDir = GetRawDataDirectory();
        var rawFileHashes = GetRawArchiveMap(rawDir);
        var aviFingerprint = GetCutsceneAviFingerprint(rawDir);
        var subdomainPlan = GetSubdomainPlan(rawFileHashes, aviFingerprint);
        var planHash = ComputeSubdomainPlanHash(subdomainPlan);
        var stagingDir = info.StagingDir;

        var manifestPath = Path.Combine(stagingDir, "cache-manifest.json");
        if (!info.StagingHit)
        {
            return new StagingReadinessResult(
                IsReady: false,
                StagingInfo: info,
                MissingOrStaleSubdomains: subdomainPlan.Select(s => s.Name).ToArray(),
                ClosureAuditReady: false,
                Reason: "Staged 12-domain modern assets are missing for the current PAL_RAW_DATA_DIR.");
        }

        if (!IsCacheManifestValid(manifestPath, info.RawHash!, info.PrepareSignature!))
        {
            return new StagingReadinessResult(
                IsReady: false,
                StagingInfo: info,
                MissingOrStaleSubdomains: subdomainPlan.Select(s => s.Name).ToArray(),
                ClosureAuditReady: false,
                Reason: $"Staged cache-manifest.json is stale or uses an incompatible asset root (expected '{CanonicalAssetRootUri}').");
        }

        if (CampaignClosureAuditor.FindPreparedRemap(stagingDir) is { } remap)
        {
            return new StagingReadinessResult(
                IsReady: false,
                StagingInfo: info,
                MissingOrStaleSubdomains: [],
                ClosureAuditReady: false,
                Reason: $"Forbidden resource remap '{ExternalAssetPackPolicy.DiagnosticResourcePath(remap)}' in staged assets.");
        }

        var missingOrStale = subdomainPlan
            .Where(sub => !IsSubdomainStaged(stagingDir, sub))
            .Select(sub => sub.Name)
            .ToArray();

        var closureAuditReady = IsClosureAuditStampValid(
            Path.Combine(stagingDir, ClosureAuditStampRelPath),
            info.RawHash!,
            info.PrepareSignature!,
            planHash);

        if (missingOrStale.Length > 0)
        {
            return new StagingReadinessResult(
                IsReady: false,
                StagingInfo: info,
                MissingOrStaleSubdomains: missingOrStale,
                ClosureAuditReady: closureAuditReady,
                Reason: $"Staged subdomain(s) missing or stale: {string.Join(", ", missingOrStale)}.");
        }

        if (!closureAuditReady)
        {
            return new StagingReadinessResult(
                IsReady: false,
                StagingInfo: info,
                MissingOrStaleSubdomains: [],
                ClosureAuditReady: false,
                Reason: "Staged assets have not passed raw-asset closure audit for the current subdomain plan.");
        }

        return new StagingReadinessResult(
            IsReady: true,
            StagingInfo: info,
            MissingOrStaleSubdomains: [],
            ClosureAuditReady: true,
            Reason: null);
    }

    public static T3StagingInfo ValidateStagingReadyOrThrow()
    {
        var readiness = InspectStagingReadiness(requireRawData: true);
        if (!readiness.IsReady)
        {
            throw new InvalidOperationException(
                $"{readiness.Reason} Run `make assets-stage` first to stage and audit the 12-domain modern assets (private paths omitted).");
        }

        return readiness.StagingInfo;
    }

    private static bool IsCacheManifestValid(string manifestPath, string expectedRawHash, string expectedPrepareSignature)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
            var root = doc.RootElement;
            if (!root.TryGetProperty("rawHash", out var rawHashProp)
                || !string.Equals(rawHashProp.GetString(), expectedRawHash, StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("prepareSignature", out var sigProp)
                || !string.Equals(sigProp.GetString(), expectedPrepareSignature, StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("assetRootUri", out var rootUriProp)
                || !string.Equals(rootUriProp.GetString(), CanonicalAssetRootUri, StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static bool IsClosureAuditStampValid(
        string auditStampPath,
        string expectedRawHash,
        string expectedPrepareSignature,
        string expectedPlanHash)
    {
        if (!IsPlainCachePath(auditStampPath))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(auditStampPath, Encoding.UTF8));
            var root = doc.RootElement;
            if (!root.TryGetProperty("passed", out var passedProp)
                || passedProp.ValueKind != JsonValueKind.True)
            {
                return false;
            }

            if (!root.TryGetProperty("rawHash", out var rawHashProp)
                || !string.Equals(rawHashProp.GetString(), expectedRawHash, StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("prepareSignature", out var sigProp)
                || !string.Equals(sigProp.GetString(), expectedPrepareSignature, StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("assetRootUri", out var rootUriProp)
                || !string.Equals(rootUriProp.GetString(), CanonicalAssetRootUri, StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("planHash", out var planHashProp)
                || !string.Equals(planHashProp.GetString(), expectedPlanHash, StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    public static ExternalPackManifestInfo ReadPackManifest(string packPath, string manifestUri)
    {
        var packName = Path.GetFileName(packPath);
        const uint maxFileCount = 1_000_000;
        const ulong maxManifestBytes = 16UL * 1024 * 1024;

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
            throw new InvalidOperationException(
                $"External asset pack '{packName}' is truncated while reading GDPC header. Re-run `make assets-pack`.");
        }

        var magic = Encoding.ASCII.GetString(magicBytes);
        if (!string.Equals(magic, "GDPC", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has invalid GDPC magic '{magic}'. Re-run `make assets-pack` to regenerate compatible asset packs.");
        }

        var gdpcVersion = br.ReadUInt32();
        if (gdpcVersion is not (2u or 3u or 4u))
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has unsupported GDPC container format version {gdpcVersion}. Re-run `make assets-pack` to regenerate compatible asset packs.");
        }

        var minHeaderAndCount = gdpcVersion >= 3u ? 108L : 100L;
        if (fileLen < minHeaderAndCount)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' is truncated (length {fileLen} < minimum GDPC v{gdpcVersion} header size {minHeaderAndCount}). Re-run `make assets-pack`.");
        }

        _ = br.ReadUInt32(); // major
        _ = br.ReadUInt32(); // minor
        _ = br.ReadUInt32(); // patch
        var packFlags = br.ReadUInt32();
        if ((packFlags & 1u) != 0)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has an encrypted directory, which is unsupported. Re-run `make assets-pack`.");
        }

        var fileBaseU64 = br.ReadUInt64();
        if (fileBaseU64 > fileLenU64)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has an out-of-range file_base ({fileBaseU64} > {fileLenU64}). Re-run `make assets-pack`.");
        }

        var dirOffsetU64 = gdpcVersion >= 3u ? br.ReadUInt64() : 0UL;
        fs.Seek(16 * 4, SeekOrigin.Current); // reserved[16]

        if (gdpcVersion >= 3u)
        {
            if (dirOffsetU64 >= fileLenU64 || (fileLenU64 - dirOffsetU64) < 4UL)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' has an out-of-range directory offset ({dirOffsetU64}). Re-run `make assets-pack`.");
            }

            fs.Seek(checked((long)dirOffsetU64), SeekOrigin.Begin);
        }
        else if ((fileLen - fs.Position) < 4)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' is truncated before directory file count. Re-run `make assets-pack`.");
        }

        var fileCount = br.ReadUInt32();
        if (fileCount > maxFileCount)
        {
            throw new InvalidOperationException(
                $"External asset pack '{packName}' has an unreasonable directory entry count ({fileCount} > {maxFileCount}). Re-run `make assets-pack`.");
        }

        bool basePack = ExternalAssetPackPolicy.IsBasePackFileName(packName);
        var markers = new Dictionary<string, GdpcEntry?>(StringComparer.Ordinal);
        ExternalPackManifestInfo? manifest = null;
        for (uint i = 0; i < fileCount; i++)
        {
            if ((fileLen - fs.Position) < 4)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated in directory entry {i} (path length). Re-run `make assets-pack`.");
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
                    $"External asset pack '{packName}' is truncated in directory entry {i}. Re-run `make assets-pack`.");
            }

            var pathBytes = br.ReadBytes(pathLen);
            if (pathBytes.Length != pathLen)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated while reading path in directory entry {i}.");
            }

            var storedPath = Encoding.UTF8.GetString(pathBytes).TrimEnd('\0');
            var rawPath = storedPath.Replace('\\', '/');
            var normPath = rawPath.StartsWith("res://", StringComparison.Ordinal) ? rawPath : "res://" + rawPath.TrimStart('/');
            var entryOffsetU64 = br.ReadUInt64();
            var entrySizeU64 = br.ReadUInt64();
            var md5Bytes = br.ReadBytes(16);
            if (md5Bytes.Length != 16)
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packName}' is truncated while reading MD5 in directory entry {i}.");
            }

            var entryFlags = br.ReadUInt32();

            bool nonCanonical = storedPath.StartsWith('/') || storedPath.Contains('\\');
            if (ExternalAssetPackPolicy.BasePackEntryViolation(packName, normPath, nonCanonical) is { } violation)
                throw new InvalidOperationException(violation);

            if (basePack && ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris.Contains(normPath, StringComparer.Ordinal))
            {
                // GDPC may omit res://. Never repair rooted paths or backslashes into a marker.
                // A duplicate stays invalid even if a later entry would otherwise be usable.
                if (nonCanonical || markers.ContainsKey(normPath))
                    markers[normPath] = null;
                else
                    markers.Add(normPath, new GdpcEntry(normPath, entryOffsetU64, entrySizeU64, entryFlags));
            }

            if (manifest is null && !nonCanonical && string.Equals(normPath, manifestUri,
                basePack ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            {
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

                var absOffset = checked((long)(fileBaseU64 + entryOffsetU64));
                var remainingFromOffset = (ulong)(fileLen - absOffset);
                if (entrySizeU64 > remainingFromOffset || entrySizeU64 > maxManifestBytes)
                {
                    throw new InvalidOperationException(
                        $"External asset pack '{packName}' has corrupt manifest bounds for '{manifestUri}'.");
                }

                var manifestLen = (int)entrySizeU64;
                long nextEntry = fs.Position;
                fs.Seek(absOffset, SeekOrigin.Begin);
                var manifestBytes = br.ReadBytes(manifestLen);
                if (manifestBytes.Length != manifestLen)
                {
                    throw new InvalidOperationException(
                        $"External asset pack '{packName}' is truncated while reading manifest '{manifestUri}'.");
                }

                var manifestText = Encoding.UTF8.GetString(manifestBytes);
                var packKindMatch = PackKindRegex().Match(manifestText);
                var packKind = packKindMatch.Success ? packKindMatch.Groups[1].Value : string.Empty;
                var prepSigMatch = PrepareSignatureRegex().Match(manifestText);
                var prepSig = prepSigMatch.Success ? prepSigMatch.Groups[1].Value : string.Empty;

                manifest = new ExternalPackManifestInfo(true, packKind, prepSig, (int)fileCount);
                if (!basePack) return manifest;
                // The packer writes the manifest first. Check every remaining base-pack name.
                fs.Position = nextEntry;
            }
        }

        if (manifest is null) return new ExternalPackManifestInfo(false, string.Empty, string.Empty, (int)fileCount);

        // Keep the caller's top-level manifest diagnostics. A raw signature alone cannot
        // distinguish a pack rebuilt with ONLY from one still using text resources.
        bool audio = packName.Equals(ExternalAudioPackFileName, StringComparison.OrdinalIgnoreCase);
        string kind = audio ? ExternalAssetPackPolicy.AudioPackKind : ExternalAssetPackPolicy.AssetsPackKind;
        if (manifest.PackKind.Equals(kind, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(manifest.PrepareSignature))
        {
            const string audioPrefix = CanonicalAssetRootUri + "/" + ExternalAssetPackPolicy.AudioDomainName + "/";
            foreach (string uri in ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris)
            {
                if (uri.StartsWith(audioPrefix, StringComparison.Ordinal) != audio) continue;
                if (!markers.TryGetValue(uri, out var entry) || entry is null || !IsValidCoreMarker(fs, fileBaseU64, entry))
                {
                    string canonicalPack = audio ? ExternalAudioPackFileName : ExternalAssetsPackFileName;
                    throw new InvalidOperationException(
                        $"{canonicalPack}: missing or invalid RSCC core marker '{uri}'. Rebuild both base packs with `make assets-pack`.");
                }
            }
        }
        return manifest;
    }

    private static bool IsValidCoreMarker(Stream stream, ulong fileBase, GdpcEntry entry)
    {
        try
        {
            ulong length = (ulong)stream.Length;
            if (entry.Flags != 0 || fileBase > length || entry.Offset > length - fileBase) return false;
            ulong offset = fileBase + entry.Offset;
            if (entry.Size > length - offset) return false;
            stream.Position = (long)offset;
            GodotBinaryResourceReader.ValidateRsccEnvelope(stream, entry.Size);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static (string PackDir, string[] Packs, string PrepareSignature) ValidatePackDirectory(
        string packDir,
        string sourceLabel,
        bool isExplicit)
    {
        var noFallback = isExplicit ? " Explicit override is fail-closed and will not fall back." : string.Empty;
        var hint = $"Place {ExternalAssetsPackFileName} and {ExternalAudioPackFileName} in the pack directory, or specify PAL_ASSETS_PACK_DIR / --assets-pck-dir <dir>. Generate them locally with `make assets-pack`.";

        if (!Directory.Exists(packDir))
        {
            throw new InvalidOperationException(
                $"External asset pack directory from {sourceLabel} does not exist.{noFallback} {hint}");
        }

        var topFiles = Directory.EnumerateFiles(packDir).Select(p => new FileInfo(p)).ToList();
        var assetsFile = topFiles.FirstOrDefault(f => string.Equals(f.Name, ExternalAssetsPackFileName, StringComparison.OrdinalIgnoreCase));
        var audioFile = topFiles.FirstOrDefault(f => string.Equals(f.Name, ExternalAudioPackFileName, StringComparison.OrdinalIgnoreCase));

        var missing = new List<string>();
        if (assetsFile is null) missing.Add(ExternalAssetsPackFileName);
        if (audioFile is null) missing.Add(ExternalAudioPackFileName);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Missing required external asset pack(s) in {sourceLabel}: {string.Join(", ", missing)}.{noFallback} {hint}");
        }

        var checks = new List<(FileInfo File, string ManifestUri, bool Required, string ExpectedKind)>
        {
            (assetsFile!, $"{ExternalPackManifestUriPrefix}/pal-assets.manifest.tres", true, "assets"),
            (audioFile!, $"{ExternalPackManifestUriPrefix}/pal-audio.manifest.tres", true, "audio"),
        };

        var patchFiles = topFiles
            .Where(f => f.Name.Length > ExternalPatchPackPrefix.Length + 4
                && f.Name.StartsWith(ExternalPatchPackPrefix, StringComparison.OrdinalIgnoreCase)
                && f.Name.EndsWith(".pck", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(f => f.Name, StringComparer.Ordinal);

        foreach (var pf in patchFiles)
        {
            var stem = Path.GetFileNameWithoutExtension(pf.Name);
            checks.Add((pf, $"{ExternalPackManifestUriPrefix}/{stem}.manifest.tres", false, "patch"));
        }

        var prepareSignature = string.Empty;
        var validatedNames = new List<string>();
        foreach (var (packFile, manifestUri, required, expectedKind) in checks)
        {
            var manifest = ReadPackManifest(packFile.FullName, manifestUri);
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
                    $"External asset pack '{packFile.Name}' has mismatched PackKind '{manifest.PackKind}' (expected '{expectedKind}').{noFallback} Re-run `make assets-pack` to regenerate compatible asset packs.");
            }

            if (string.IsNullOrWhiteSpace(manifest.PrepareSignature))
            {
                throw new InvalidOperationException(
                    $"External asset pack '{packFile.Name}' has an empty PrepareSignature in '{manifestUri}'.{noFallback} Re-run `make assets-pack` to regenerate compatible asset packs.");
            }

            if (string.Equals(expectedKind, "assets", StringComparison.Ordinal))
            {
                prepareSignature = manifest.PrepareSignature;
            }

            validatedNames.Add(packFile.Name);
        }

        return (packDir, validatedNames.ToArray(), prepareSignature);
    }

    public static ExternalAssetPackConfig ResolveExternalAssetPackConfig(
        string repoRoot,
        string? explicitPackDir,
        string? envPackDirOverride = null,
        bool useEnvOverride = false)
    {
        var effectiveEnv = useEnvOverride ? envPackDirOverride : Environment.GetEnvironmentVariable("PAL_ASSETS_PACK_DIR");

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
            resolvedDir = RepoRootResolver.ResolvePathUnderRoot(repoRoot, trimmed);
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
            resolvedDir = RepoRootResolver.ResolvePathUnderRoot(repoRoot, trimmed);
            isExplicit = true;
        }
        else
        {
            source = "worktree-local";
            sourceLabel = $"worktree-local directory ({ExternalWorktreeLocalPackRelDir})";
            resolvedDir = Path.GetFullPath(Path.Combine(repoRoot, ExternalWorktreeLocalPackRelDir));
            isExplicit = false;
        }

        var validated = ValidatePackDirectory(resolvedDir, sourceLabel, isExplicit);

        var cacheRoot = SingleDomainPrepareExecutor.ResolveCacheRoot();
        var match = RawSha256Regex().Match(validated.PrepareSignature);
        var goldenKey = match.Success
            ? match.Groups[1].Value.ToLowerInvariant()
            : ComputeStringSha256Short(validated.PrepareSignature);

        var goldensDir = Path.GetFullPath(Path.Combine(cacheRoot, "goldens", goldenKey));
        var goldenManifest = Path.GetFullPath(Path.Combine(goldensDir, "golden-manifest.json"));

        return new ExternalAssetPackConfig(
            Enabled: true,
            Source: source,
            PackDir: validated.PackDir,
            Packs: validated.Packs,
            PrepareSignature: validated.PrepareSignature,
            CacheKey: $"pck:{validated.PrepareSignature}",
            GoldensDir: goldensDir,
            GoldensHit: File.Exists(goldenManifest),
            AudioManifestUri: "res://Assets/Audio/PalAudioManifest.res",
            CutsceneManifestUri: "res://Assets/Cutscenes/PalCutsceneManifest.res",
            CampaignDataUri: "res://Assets/CampaignData/PalCampaignData.res");
    }
}
