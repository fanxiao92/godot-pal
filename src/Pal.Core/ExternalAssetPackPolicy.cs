using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Pal.Core;

public enum ExternalAssetPackSource
{
    CliArgument,
    EnvironmentVariable,
    ExecutableDirectory,
    WorktreeLocalDirectory,
    AndroidExternalPacksDirectory,
}

public sealed record ExternalAssetPackCliResult(string? AssetsPackDir, string[] RemainingArguments);

public sealed record ExternalAssetPackLocation(ExternalAssetPackSource Source, string LocationPath);

public sealed record ExternalAssetPackEntry(
    string PackFileName,
    string ManifestUri,
    bool Required,
    string? ExpectedPackKind);

public sealed record ExternalAssetPackPlan(
    ExternalAssetPackLocation Location,
    IReadOnlyList<ExternalAssetPackEntry> Packs);

public sealed record ExternalAssetPackManifestSnapshot(
    string PackKind,
    string PrepareSignature);

/// <summary>Pure .NET policy for canonical external native .pck asset discovery, mount ordering,
/// versionless manifest validation, and OS.Alert failure gating (ADR-0017).</summary>
public static class ExternalAssetPackPolicy
{
    public const string CanonicalAssetRootUri = "res://Assets";
    public const string AssetsPackFileName = "pal-assets.pck";
    public const string AudioPackFileName = "pal-audio.pck";
    public const string PatchPackPrefix = "pal-patch-";
    public const string PackExtension = ".pck";
    public const string CliDirFlag = "--assets-pck-dir";
    public const string EnvDirVariable = "PAL_ASSETS_PACK_DIR";
    public const string AlertTitle = "godot-pal";
    public const string AssetsPackKind = "assets";
    public const string AudioPackKind = "audio";
    public const string PatchPackKind = "patch";
    public const string ManifestDirectoryUri = CanonicalAssetRootUri + "/Packs";
    public const string WorktreeLocalRelativeDir = ".artifacts/asset-packs";
    public const string PrepareCommandHint = "make assets-pack";
    public const string RebuildHint = " Re-run `" + PrepareCommandHint + "`.";
    public const string AudioDomainName = "Audio";
    public static readonly IReadOnlySet<string> AssetsDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "World", "Dialogue", "Cutscenes", "CutsceneVideos", "FireEffects", "EffectSprite",
        "UiSprite", "FighterSprites", "EnemySprites", "ItemBitmaps", "CampaignData",
    };
    public const string AndroidPackageName = "io.github.fanxiao92.godotpal";
    public const string AndroidExternalPacksSubdirectory = "packs";
    public const string AndroidDefaultExternalStorageRoot = "/storage/emulated/0";

    /// <summary>Core modern asset manifests that must all be present under <c>res://Assets</c>
    /// for a build to be recognized as natively embedding core campaign assets.</summary>
    public static readonly IReadOnlyList<string> EmbeddedCoreAssetMarkerUris =
    [
        CanonicalAssetRootUri + "/World/WorldManifest.res",
        CanonicalAssetRootUri + "/CampaignData/PalCampaignData.res",
        CanonicalAssetRootUri + "/Audio/PalAudioManifest.res",
        CanonicalAssetRootUri + "/Cutscenes/PalCutsceneManifest.res",
    ];

    /// <summary>Builds the canonical Android app-private external storage <c>packs</c> directory
    /// (<c>&lt;externalStorageRoot&gt;/Android/data/&lt;packageName&gt;/files/packs</c>), which is
    /// permission-free on Android 10+ (API 29+), removed on uninstall, and writable via <c>adb push</c>
    /// in both Debug and Release builds.</summary>
    public static string BuildAndroidExternalPacksDir(
        string? externalStorageRoot = null,
        string packageName = AndroidPackageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            throw new ArgumentException("Android package name cannot be empty.", nameof(packageName));

        string root = string.IsNullOrWhiteSpace(externalStorageRoot)
            ? AndroidDefaultExternalStorageRoot
            : externalStorageRoot.Trim().TrimEnd('/', '\\');
        if (root.Length == 0)
            root = AndroidDefaultExternalStorageRoot;

        return $"{root}/Android/data/{packageName.Trim()}/files/{AndroidExternalPacksSubdirectory}";
    }

    /// <summary>Extracts optional <c>--assets-pck-dir &lt;dir&gt;</c> from user CLI arguments
    /// without altering the remaining flags. Rejects duplicate or valueless occurrences.</summary>
    public static ExternalAssetPackCliResult ExtractCliOption(string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string? assetsPackDir = null;
        var remaining = new List<string>(arguments.Length);

        for (int i = 0; i < arguments.Length; i++)
        {
            if (string.Equals(arguments[i], CliDirFlag, StringComparison.Ordinal))
            {
                if (assetsPackDir is not null)
                    throw new InvalidDataException($"External asset packs: duplicate {CliDirFlag} argument.");
                if (i + 1 >= arguments.Length
                    || string.IsNullOrWhiteSpace(arguments[i + 1])
                    || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"External asset packs: missing directory value for {CliDirFlag}.");
                }
                assetsPackDir = arguments[i + 1].Trim();
                i++;
                continue;
            }
            remaining.Add(arguments[i]);
        }

        return new ExternalAssetPackCliResult(assetsPackDir, remaining.ToArray());
    }

    /// <summary>Failure alert dialog is shown only in exported desktop builds when not running headless.</summary>
    public static bool ShouldShowFailureAlert(bool isTemplateBuild, bool isHeadless) =>
        isTemplateBuild && !isHeadless;

    /// <summary>Resolves the single directory to inspect for external .pck files.
    /// On Android, CLI arguments and environment variables are ignored and the directory resolves
    /// strictly to app-private external storage <c>packs</c>.
    /// On desktop (Win64), preserves strict unified 3-tier priority order:
    /// 1) CLI <c>--assets-pck-dir</c> (fail-closed), 2) env <c>PAL_ASSETS_PACK_DIR</c> (fail-closed),
    /// 3) default directory: executable directory for exported template builds, or worktree-local
    /// <c>.artifacts/asset-packs</c> for editor/dev/test runs.</summary>
    public static ExternalAssetPackLocation ResolveLocation(
        string? cliAssetsPackDir,
        string? envAssetsPackDir,
        bool isTemplateBuild,
        string? executableDir,
        string? worktreeLocalPackDir = null,
        bool isAndroid = false,
        string? androidExternalPacksDir = null)
    {
        if (isAndroid)
        {
            if (androidExternalPacksDir is not null)
            {
                string trimmedAndroid = androidExternalPacksDir.Trim();
                if (trimmedAndroid.Length == 0)
                    throw new InvalidDataException(
                        $"External asset packs: cannot determine Android external packs directory. {FormatRemediationHint(null, ExternalAssetPackSource.AndroidExternalPacksDirectory)}");
                return new ExternalAssetPackLocation(ExternalAssetPackSource.AndroidExternalPacksDirectory, trimmedAndroid);
            }

            return new ExternalAssetPackLocation(
                ExternalAssetPackSource.AndroidExternalPacksDirectory,
                BuildAndroidExternalPacksDir());
        }

        if (cliAssetsPackDir is not null)
        {
            string trimmed = cliAssetsPackDir.Trim();
            if (trimmed.Length == 0)
                throw new InvalidDataException($"External asset packs: {CliDirFlag} cannot be empty. {FormatRemediationHint(trimmed)}");
            return new ExternalAssetPackLocation(ExternalAssetPackSource.CliArgument, trimmed);
        }

        if (!string.IsNullOrEmpty(envAssetsPackDir))
        {
            string trimmed = envAssetsPackDir.Trim();
            if (trimmed.Length == 0)
                throw new InvalidDataException($"External asset packs: {EnvDirVariable} cannot be empty. {FormatRemediationHint(trimmed)}");
            return new ExternalAssetPackLocation(ExternalAssetPackSource.EnvironmentVariable, trimmed);
        }

        if (isTemplateBuild)
        {
            if (string.IsNullOrWhiteSpace(executableDir))
                throw new InvalidDataException($"External asset packs: cannot determine executable directory. {FormatRemediationHint(null)}");
            return new ExternalAssetPackLocation(ExternalAssetPackSource.ExecutableDirectory, executableDir.Trim());
        }

        if (string.IsNullOrWhiteSpace(worktreeLocalPackDir))
            throw new InvalidDataException($"External asset packs: cannot determine worktree-local pack directory ({WorktreeLocalRelativeDir}). {FormatRemediationHint(null)}");

        return new ExternalAssetPackLocation(ExternalAssetPackSource.WorktreeLocalDirectory, worktreeLocalPackDir.Trim());
    }

    /// <summary>Returns the canonical Godot <c>res://</c> manifest URI for a given pack filename.</summary>
    public static string GetManifestUri(string packFileName)
    {
        if (string.IsNullOrWhiteSpace(packFileName))
            throw new ArgumentException("Pack filename cannot be empty.", nameof(packFileName));
        string trimmed = packFileName.Trim();
        string stem = trimmed.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^PackExtension.Length]
            : trimmed;
        if (IsBasePackFileName(trimmed)) stem = stem.ToLowerInvariant();
        return $"{ManifestDirectoryUri}/{stem}.manifest.res";
    }

    public static bool IsBasePackFileName(string packFileName) =>
        string.Equals(packFileName, AssetsPackFileName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(packFileName, AudioPackFileName, StringComparison.OrdinalIgnoreCase);

    public static bool IsTextResource(string path) => path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase);

    public static bool IsResourceRemap(string path) => path.EndsWith(".remap", StringComparison.OrdinalIgnoreCase);

    // Only inspect a single physical name: a literal Unix backslash must never become a URI separator.
    public static bool IsPreparedEntryName(string name) => !name.Contains('\\') && !name.Contains('/');

    public static string RequirePreparedEntryName(string name) => IsPreparedEntryName(name)
        ? name : throw new InvalidDataException($"Invalid prepared entry name.{RebuildHint}");

    // Disk enumeration belongs to the host; apply the same traversal policy in audit and packing.
    public static string? FindPreparedRemap(string root,
        Func<string, IEnumerable<(string Path, string Name, FileAttributes Attributes)>> enumerate)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        try
        {
            while (pending.TryPop(out string? directory))
            {
                foreach (var (path, name, attributes) in enumerate(directory))
                {
                    RequirePreparedEntryName(name);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if ((attributes & FileAttributes.ReparsePoint) == 0) pending.Push(path);
                    }
                    else if (IsResourceRemap(path)) return path;
                }
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Both opening and advancing a host iterator can expose private paths.
            throw new InvalidDataException("Cannot inspect prepared assets for resource remaps.");
        }
    }

    public static string DiagnosticResourcePath(string path) => DiagnosticResourcePath(path, wasRooted: false);

    // GDPC normalization can hide leading slashes or backslashes. Do not display repaired names.
    internal static string DiagnosticResourcePath(string path, bool wasRooted)
    {
        const string omitted = "<omitted>";
        const int maxDisplayLength = 256;
        if (wasRooted || path.Length > maxDisplayLength) return omitted;
        const string resPrefix = "res://";
        string relative = path.StartsWith(resPrefix, StringComparison.Ordinal)
            ? path[resPrefix.Length..] : path;
        if (relative.Contains(':') || relative.Contains('\\') || relative.Contains(PrepareCommandHint, StringComparison.Ordinal)
            || relative.Contains("make assets-stage", StringComparison.Ordinal))
            return omitted;
        foreach (string segment in relative.Split('/'))
        {
            if (segment is "" or "." or ".." || segment.Trim() != segment) return omitted;
            foreach (Rune rune in segment.EnumerateRunes())
            {
                if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return omitted;
            }
        }
        return path;
    }

    public static string RemapViolation(string logicalPath) => RemapViolation(logicalPath, wasRooted: false);

    private static string RemapViolation(string path, bool wasRooted) =>
        $"Forbidden resource remap '{DiagnosticResourcePath(path, wasRooted)}' in prepared assets or base packs.{RebuildHint}";

    public static string? BasePackEntryViolation(string packFileName, string path) =>
        BasePackEntryViolation(packFileName, path, wasRooted: false);

    public static string? BasePackEntryViolation(string packFileName, string path, bool wasRooted)
    {
        if (!IsBasePackFileName(packFileName)) return null;
        if (IsResourceRemap(path)) return $"{packFileName}: {RemapViolation(path, wasRooted)}";
        if (IsTextResource(path))
            return $"{packFileName}: forbidden text resource '{DiagnosticResourcePath(path, wasRooted)}'.{RebuildHint}";

        const string prefix = CanonicalAssetRootUri + "/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return null;
        int end = path.IndexOf('/', prefix.Length);
        if (end < 0) return null;
        string domain = path[prefix.Length..end];
        bool foreign = packFileName.Equals(AudioPackFileName, StringComparison.OrdinalIgnoreCase)
            ? AssetsDomains.Contains(domain)
            : domain.Equals(AudioDomainName, StringComparison.OrdinalIgnoreCase);
        return foreign ? $"{packFileName}: resource '{DiagnosticResourcePath(path, wasRooted)}' belongs to the other base pack.{RebuildHint}" : null;
    }

    public static void ValidateBasePackDirectory(Stream stream, string packFileName)
    {
        if (IsBasePackFileName(packFileName)) InspectPackDirectory(stream, packFileName);
    }

    // Inspect the individual pack before Godot merges it into res://. Only the manifest needs a payload probe.
    public static bool InspectPackDirectory(Stream stream, string packFileName)
    {
        var index = new PackManifestIndex(packFileName);
        var header = GdpcDirectoryReader.Read(stream, (path, offset, size, flags, nonCanonical) =>
        {
            if (BasePackEntryViolation(packFileName, path, nonCanonical) is { } violation)
                throw new InvalidDataException(violation);
            index.Visit(path, offset, size, flags, nonCanonical);
        });
        return index.SeekManifest(stream, header.FileBase) is not null;
    }

    // Shared by the streaming mount preflight and the offline GDPC readers. Patch content can be
    // remapped, but the patch's own optional manifest may not be hidden behind an old name or alias.
    internal sealed class PackManifestIndex
    {
        private const ulong MaxManifestBytes = 16 * 1024 * 1024;
        private readonly string packFileName;
        private readonly string uri;
        private readonly bool patch;
        private readonly string legacy;
        private readonly string remap;
        private bool seen;
        private (ulong Offset, ulong Size, uint Flags)? entry;

        internal PackManifestIndex(string packFileName)
        {
            this.packFileName = packFileName;
            uri = GetManifestUri(packFileName);
            patch = IsPatchPackFileName(packFileName);
            legacy = uri[..^".res".Length] + ".tres";
            remap = uri + ".remap";
        }

        internal void Visit(string path, ulong offset, ulong size, uint flags, bool nonCanonical)
        {
            if (patch && (path.Equals(legacy, StringComparison.OrdinalIgnoreCase)
                || path.Equals(remap, StringComparison.OrdinalIgnoreCase)
                || ((nonCanonical || path != uri) && path.Equals(uri, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException($"{packFileName}: expected optional native manifest at '{uri}' only.{RebuildHint}");
            if (path != uri) return;
            if (seen) throw new InvalidDataException($"{packFileName}: duplicate native manifest '{uri}'.{RebuildHint}");
            seen = true;
            if (!nonCanonical) entry = (offset, size, flags);
        }

        internal int? SeekManifest(Stream stream, ulong fileBase)
        {
            if (entry is not { } item) return null;
            ulong length = (ulong)stream.Length;
            if (item.Flags != 0 || item.Size is < 4 or > MaxManifestBytes || fileBase > length
                || item.Offset > length - fileBase || item.Size > length - fileBase - item.Offset)
                throw InvalidManifest();
            stream.Position = (long)(fileBase + item.Offset);
            Span<byte> magic = stackalloc byte[4];
            stream.ReadExactly(magic);
            if (!magic.SequenceEqual("RSCC"u8)) throw InvalidManifest();
            stream.Position -= magic.Length;
            return (int)item.Size;
        }

        internal InvalidDataException InvalidManifest() => new(
            $"{packFileName}: invalid RSCC PalAssetPackManifest '{uri}' (check script, PackKind, PrepareSignature and AssetRoot).{RebuildHint}");
    }

    /// <summary>Returns true when <paramref name="packFileName"/> matches <c>pal-patch-*.pck</c>
    /// with a non-empty patch suffix.</summary>
    public static bool IsPatchPackFileName(string packFileName)
    {
        if (string.IsNullOrWhiteSpace(packFileName))
            return false;
        return packFileName.Length > PatchPackPrefix.Length + PackExtension.Length
            && packFileName.StartsWith(PatchPackPrefix, StringComparison.OrdinalIgnoreCase)
            && packFileName.EndsWith(PackExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Validates that the resolved directory exists and contains both required base packs
    /// (<c>pal-assets.pck</c>, <c>pal-audio.pck</c>), then orders optional top-level
    /// <c>pal-patch-*.pck</c> files in ascending filename order. Never falls back across sources.</summary>
    public static ExternalAssetPackPlan BuildMountPlan(
        ExternalAssetPackLocation location,
        bool locationExists,
        IEnumerable<string> topLevelFileNames)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(topLevelFileNames);

        string sourceLabel = DescribeSource(location.Source);
        string noFallbackNote = location.Source is ExternalAssetPackSource.ExecutableDirectory
            or ExternalAssetPackSource.WorktreeLocalDirectory
            or ExternalAssetPackSource.AndroidExternalPacksDirectory
            ? string.Empty
            : " Explicit override is fail-closed and will not fall back.";

        if (!locationExists)
        {
            throw new InvalidDataException(
                $"External asset pack directory from {sourceLabel} does not exist: '{location.LocationPath}'.{noFallbackNote} " +
                FormatRemediationHint(location.LocationPath, location.Source));
        }

        var fileNames = topLevelFileNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();

        string? assetsPack = fileNames.FirstOrDefault(
            name => string.Equals(name, AssetsPackFileName, StringComparison.OrdinalIgnoreCase));
        string? audioPack = fileNames.FirstOrDefault(
            name => string.Equals(name, AudioPackFileName, StringComparison.OrdinalIgnoreCase));

        var missing = new List<string>(2);
        if (assetsPack is null) missing.Add(AssetsPackFileName);
        if (audioPack is null) missing.Add(AudioPackFileName);

        if (missing.Count > 0)
        {
            throw new InvalidDataException(
                $"Missing required external asset pack(s) in {sourceLabel} ('{location.LocationPath}'): {string.Join(", ", missing)}.{noFallbackNote} " +
                FormatRemediationHint(location.LocationPath, location.Source));
        }

        var packs = new List<ExternalAssetPackEntry>
        {
            new(assetsPack!, GetManifestUri(AssetsPackFileName), Required: true, ExpectedPackKind: AssetsPackKind),
            new(audioPack!, GetManifestUri(AudioPackFileName), Required: true, ExpectedPackKind: AudioPackKind),
        };

        var patches = fileNames
            .Where(IsPatchPackFileName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(name => name, StringComparer.Ordinal);

        foreach (string patchName in patches)
        {
            packs.Add(new ExternalAssetPackEntry(
                patchName,
                GetManifestUri(patchName),
                Required: false,
                ExpectedPackKind: PatchPackKind));
        }

        return new ExternalAssetPackPlan(location, packs);
    }

    /// <summary>Builds an optional overlay mount plan for builds whose core modern assets are
    /// natively embedded in the main pack. A missing default discovery directory yields an empty
    /// plan instead of failing, while explicit CLI/env overrides pointing to a missing directory
    /// fail closed without falling back. Any canonical external packs present are ordered
    /// deterministically (<c>pal-assets.pck</c>, <c>pal-audio.pck</c>, then ascending
    /// <c>pal-patch-*.pck</c>) with <c>Required = false</c> so they can selectively override
    /// embedded assets.</summary>
    public static ExternalAssetPackPlan BuildOverlayMountPlan(
        ExternalAssetPackLocation location,
        bool locationExists,
        IEnumerable<string> topLevelFileNames)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(topLevelFileNames);

        if (!locationExists)
        {
            if (location.Source is ExternalAssetPackSource.ExecutableDirectory
                or ExternalAssetPackSource.WorktreeLocalDirectory
                or ExternalAssetPackSource.AndroidExternalPacksDirectory)
            {
                return new ExternalAssetPackPlan(location, []);
            }

            string sourceLabel = DescribeSource(location.Source);
            throw new InvalidDataException(
                $"External asset pack overlay directory from {sourceLabel} does not exist: '{location.LocationPath}'. " +
                "Explicit override is fail-closed and will not fall back.");
        }

        var fileNames = topLevelFileNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();

        var packs = new List<ExternalAssetPackEntry>();

        string? assetsPack = fileNames.FirstOrDefault(
            name => string.Equals(name, AssetsPackFileName, StringComparison.OrdinalIgnoreCase));
        if (assetsPack is not null)
        {
            packs.Add(new ExternalAssetPackEntry(
                assetsPack,
                GetManifestUri(AssetsPackFileName),
                Required: false,
                ExpectedPackKind: AssetsPackKind));
        }

        string? audioPack = fileNames.FirstOrDefault(
            name => string.Equals(name, AudioPackFileName, StringComparison.OrdinalIgnoreCase));
        if (audioPack is not null)
        {
            packs.Add(new ExternalAssetPackEntry(
                audioPack,
                GetManifestUri(AudioPackFileName),
                Required: false,
                ExpectedPackKind: AudioPackKind));
        }

        var patches = fileNames
            .Where(IsPatchPackFileName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(name => name, StringComparer.Ordinal);

        foreach (string patchName in patches)
        {
            packs.Add(new ExternalAssetPackEntry(
                patchName,
                GetManifestUri(patchName),
                Required: false,
                ExpectedPackKind: PatchPackKind));
        }

        return new ExternalAssetPackPlan(location, packs);
    }

    /// <summary>Validates a mounted pack's native <c>.res</c> manifest. Supplied base packs must
    /// provide a valid manifest with matching <c>PackKind</c> and non-empty <c>PrepareSignature</c>;
    /// optional patch packs are validated whenever they ship a manifest resource.</summary>
    public static void ValidateManifest(
        ExternalAssetPackEntry entry,
        ExternalAssetPackManifestSnapshot? manifest,
        bool manifestResourceExists)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!manifestResourceExists)
        {
            if (!entry.Required && !IsBasePackFileName(entry.PackFileName))
                return;

            throw new InvalidDataException(
                $"Required external asset pack '{entry.PackFileName}' is missing native manifest '{entry.ManifestUri}'. " +
                $"Re-run `{PrepareCommandHint}` to regenerate compatible asset packs.");
        }

        if (manifest is null)
        {
            throw new InvalidDataException(
                $"External asset pack '{entry.PackFileName}' has an invalid native manifest at '{entry.ManifestUri}' (expected PalAssetPackManifest resource). " +
                $"Re-run `{PrepareCommandHint}` to regenerate compatible asset packs.");
        }

        if (entry.ExpectedPackKind is not null
            && !string.Equals(manifest.PackKind, entry.ExpectedPackKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"External asset pack '{entry.PackFileName}' has mismatched PackKind (expected '{entry.ExpectedPackKind}'). " +
                $"Re-run `{PrepareCommandHint}` to regenerate compatible asset packs.");
        }

        if (string.IsNullOrWhiteSpace(manifest.PrepareSignature))
        {
            throw new InvalidDataException(
                $"External asset pack '{entry.PackFileName}' has an empty PrepareSignature in '{entry.ManifestUri}'. " +
                $"Re-run `{PrepareCommandHint}` to regenerate compatible asset packs.");
        }
    }

    public static string SignatureMismatch(string packFileName) =>
        $"External asset pack '{packFileName}' has a mismatched PrepareSignature.{RebuildHint}";

    public static string FormatLoadPackFailure(
        ExternalAssetPackLocation location,
        ExternalAssetPackEntry entry,
        string fullPackPath)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(entry);
        return $"Failed to mount external asset pack '{entry.PackFileName}' from {DescribeSource(location.Source)} ('{fullPackPath}'). " +
               FormatRemediationHint(location.LocationPath, location.Source);
    }

    public static string DescribeSource(ExternalAssetPackSource source) => source switch
    {
        ExternalAssetPackSource.CliArgument => $"CLI {CliDirFlag}",
        ExternalAssetPackSource.EnvironmentVariable => $"environment variable {EnvDirVariable}",
        ExternalAssetPackSource.ExecutableDirectory => "executable directory",
        ExternalAssetPackSource.WorktreeLocalDirectory => $"worktree-local directory ({WorktreeLocalRelativeDir})",
        ExternalAssetPackSource.AndroidExternalPacksDirectory => "Android external packs directory",
        _ => source.ToString(),
    };

    private static string FormatRemediationHint(string? targetPath, ExternalAssetPackSource? source = null)
    {
        if (source == ExternalAssetPackSource.AndroidExternalPacksDirectory)
        {
            string androidTarget = string.IsNullOrWhiteSpace(targetPath)
                ? BuildAndroidExternalPacksDir()
                : targetPath;
            return $"Place {AssetsPackFileName} and {AudioPackFileName} in '{androidTarget}' (e.g. via adb push). Generate them locally with `{PrepareCommandHint}`.";
        }

        string placement = string.IsNullOrWhiteSpace(targetPath)
            ? $"Place {AssetsPackFileName} and {AudioPackFileName} next to the executable"
            : $"Place {AssetsPackFileName} and {AudioPackFileName} in '{targetPath}'";
        return $"{placement}, or specify {EnvDirVariable} / {CliDirFlag} <dir>. Generate them locally with `{PrepareCommandHint}`.";
    }
}

/// <summary>Visits only GDPC directory metadata. Offline audits retain entries; mounting does not.</summary>
internal static class GdpcDirectoryReader
{
    private const int GdpcReservedHeaderBytes = 16 * 4;
    private const int GdpcMinHeaderBytes = 4 + 4 * 5 + 8 + GdpcReservedHeaderBytes;
    private const int GdpcEntryMetadataBytes = 8 + 8 + 16 + 4;
    private const uint GdpcPackFlagEncryptedDir = 1u;

    internal static (uint FormatVersion, uint Major, uint Minor, uint Patch, uint PackFlags, ulong FileBase) Read(
        Stream stream, Action<string, ulong, ulong, uint, bool> visit)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
            throw new InvalidDataException("GDPC stream must be seekable.");

        stream.Seek(0, SeekOrigin.Begin);
        using var br = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        if (stream.Length < GdpcMinHeaderBytes)
            throw new InvalidDataException($"GDPC stream is too short ({stream.Length} bytes).");

        if (!ReadExact(br, 4, "GDPC magic").AsSpan().SequenceEqual("GDPC"u8))
            throw new InvalidDataException("Invalid GDPC magic header: expected 'GDPC'.");

        uint formatVersion = br.ReadUInt32();
        if (formatVersion is not (2u or 3u or 4u))
            throw new InvalidDataException($"Unsupported GDPC format version: {formatVersion} (expected 2, 3, or 4).");

        uint major = br.ReadUInt32();
        uint minor = br.ReadUInt32();
        uint patch = br.ReadUInt32();
        uint packFlags = br.ReadUInt32();
        if ((packFlags & GdpcPackFlagEncryptedDir) != 0u)
            throw new InvalidDataException("GDPC pack directory is encrypted and cannot be audited.");

        ulong fileBase = br.ReadUInt64();
        if (fileBase > (ulong)stream.Length)
            throw new InvalidDataException($"GDPC file_base {fileBase} exceeds stream length {stream.Length}.");
        long dirOffset = -1;
        if (formatVersion >= 3u)
        {
            ulong rawDirOffset = br.ReadUInt64();
            if (rawDirOffset > (ulong)stream.Length)
                throw new InvalidDataException($"GDPC directory offset {rawDirOffset} exceeds stream length {stream.Length}.");
            dirOffset = checked((long)rawDirOffset);
        }

        _ = ReadExact(br, GdpcReservedHeaderBytes, "GDPC reserved header");
        if (formatVersion >= 3u)
            stream.Seek(dirOffset, SeekOrigin.Begin);

        if (stream.Length - stream.Position < 4)
            throw new InvalidDataException("GDPC stream ended before file count.");

        uint fileCount = br.ReadUInt32();
        if (fileCount > 1_000_000u)
            throw new InvalidDataException($"GDPC file count {fileCount} exceeds sanity limit.");

        for (uint i = 0; i < fileCount; i++)
        {
            if (stream.Length - stream.Position < 4)
                throw new InvalidDataException($"GDPC stream truncated at entry {i} path length.");

            uint pathLen = br.ReadUInt32();
            if (pathLen == 0u || pathLen > 65536u || stream.Length - stream.Position < pathLen + GdpcEntryMetadataBytes)
                throw new InvalidDataException($"GDPC entry {i} has invalid path length {pathLen}.");

            byte[] pathBytes = ReadExact(br, checked((int)pathLen), $"GDPC entry {i} path");
            // Keep the normalized URI for forbidden-name checks, not as proof of an exact key.
            string storedPath = Encoding.UTF8.GetString(pathBytes).TrimEnd('\0');
            bool nonCanonical = storedPath.StartsWith('/') || storedPath.Contains('\\');
            string rawPath = storedPath.Replace('\\', '/');
            string normalizedPath = rawPath.StartsWith("res://", StringComparison.Ordinal)
                ? rawPath
                : "res://" + rawPath.TrimStart('/');

            ulong offset = br.ReadUInt64();
            ulong size = br.ReadUInt64();
            _ = ReadExact(br, 16, $"GDPC entry {i} md5");
            uint flags = br.ReadUInt32();
            visit(normalizedPath, offset, size, flags, nonCanonical);
        }
        return (formatVersion, major, minor, patch, packFlags, fileBase);
    }

    private static byte[] ReadExact(BinaryReader br, int count, string label)
    {
        byte[] bytes = br.ReadBytes(count);
        if (bytes.Length != count)
            throw new InvalidDataException($"Unexpected end of stream while reading {label} (expected {count} bytes, got {bytes.Length}).");
        return bytes;
    }
}
