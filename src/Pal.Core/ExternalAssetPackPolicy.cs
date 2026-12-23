using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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
    public const string AndroidPackageName = "io.github.fanxiao92.godotpal";
    public const string AndroidExternalPacksSubdirectory = "packs";
    public const string AndroidDefaultExternalStorageRoot = "/storage/emulated/0";

    /// <summary>Core modern asset manifests that must all be present under <c>res://Assets</c>
    /// for a build to be recognized as natively embedding core campaign assets.</summary>
    public static readonly IReadOnlyList<string> EmbeddedCoreAssetMarkerUris =
    [
        CanonicalAssetRootUri + "/World/WorldManifest.tres",
        CanonicalAssetRootUri + "/CampaignData/PalCampaignData.tres",
        CanonicalAssetRootUri + "/Audio/PalAudioManifest.tres",
        CanonicalAssetRootUri + "/Cutscenes/PalCutsceneManifest.tres",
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
        return $"{ManifestDirectoryUri}/{stem}.manifest.tres";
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

    /// <summary>Validates a mounted pack's native <c>.tres</c> manifest. Required base packs must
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
            if (!entry.Required)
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
                $"External asset pack '{entry.PackFileName}' has mismatched PackKind '{manifest.PackKind}' (expected '{entry.ExpectedPackKind}'). " +
                $"Re-run `{PrepareCommandHint}` to regenerate compatible asset packs.");
        }

        if (string.IsNullOrWhiteSpace(manifest.PrepareSignature))
        {
            throw new InvalidDataException(
                $"External asset pack '{entry.PackFileName}' has an empty PrepareSignature in '{entry.ManifestUri}'. " +
                $"Re-run `{PrepareCommandHint}` to regenerate compatible asset packs.");
        }
    }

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
