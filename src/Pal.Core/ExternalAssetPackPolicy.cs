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
    int FormatVersion,
    string PackKind,
    string PrepareSignature);

/// <summary>Pure .NET policy for external native .pck asset discovery, mount ordering,
/// manifest FormatVersion validation, and OS.Alert failure gating (M11-1 #357, ADR-0010).</summary>
public static class ExternalAssetPackPolicy
{
    public const int SupportedFormatVersion = 2;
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
    public const string ManifestDirectoryUri = "res://Assets/T3Real/Packs";
    public const string WorktreeLocalRelativeDir = ".artifacts/asset-packs";
    public const string PrepareCommandHint = "./pal.ps1 assets pack";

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

    /// <summary>External .pck mounting is enabled by default only in exported template builds
    /// (<c>OS.HasFeature("template")</c>); editor and GdUnit runs keep reading workspace
    /// <c>res://Assets/T3Real</c> unless explicitly opted in via <c>--assets-pck-dir</c>
    /// or <c>PAL_ASSETS_PACK_DIR</c> (including whitespace-only env values, which fail closed).</summary>
    public static bool ShouldMountExternalPacks(
        bool isTemplateBuild,
        string? cliAssetsPackDir,
        string? envAssetsPackDir = null) =>
        isTemplateBuild
        || !string.IsNullOrWhiteSpace(cliAssetsPackDir)
        || !string.IsNullOrEmpty(envAssetsPackDir);

    /// <summary>Failure alert dialog is shown only in exported desktop builds when not running headless.</summary>
    public static bool ShouldShowFailureAlert(bool isTemplateBuild, bool isHeadless) =>
        isTemplateBuild && !isHeadless;

    /// <summary>Resolves the single directory to inspect for external .pck files in strict priority order:
    /// 1) CLI <c>--assets-pck-dir</c>, 2) env <c>PAL_ASSETS_PACK_DIR</c>, 3) executable directory.</summary>
    public static ExternalAssetPackLocation ResolveLocation(
        string? cliAssetsPackDir,
        string? envAssetsPackDir,
        string? executableDir)
    {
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

        if (string.IsNullOrWhiteSpace(executableDir))
            throw new InvalidDataException($"External asset packs: cannot determine executable directory. {FormatRemediationHint(null)}");

        return new ExternalAssetPackLocation(ExternalAssetPackSource.ExecutableDirectory, executableDir.Trim());
    }

    /// <summary>Resolves an external .pck directory for test/E2E runners in strict priority order:
    /// 1) explicit override (fail-closed), 2) <c>PAL_ASSETS_PACK_DIR</c> env var (fail-closed),
    /// 3) worktree-local <c>.artifacts/asset-packs</c> ONLY when both required base packs exist.
    /// Returns <c>null</c> when none apply so callers preserve loose shared-cache backward compatibility.</summary>
    public static ExternalAssetPackLocation? ResolveTestRunnerLocation(
        string? explicitAssetsPackDir,
        string? envAssetsPackDir,
        string? worktreeLocalPackDir,
        bool worktreeLocalHasCompleteBasePacks)
    {
        if (explicitAssetsPackDir is not null)
        {
            string trimmed = explicitAssetsPackDir.Trim();
            if (trimmed.Length == 0)
                throw new InvalidDataException($"External asset packs: {CliDirFlag} cannot be empty. {FormatRemediationHint(trimmed)}");
            return new ExternalAssetPackLocation(ExternalAssetPackSource.CliArgument, trimmed);
        }

        if (envAssetsPackDir is not null && envAssetsPackDir.Length > 0)
        {
            string trimmed = envAssetsPackDir.Trim();
            if (trimmed.Length == 0)
                throw new InvalidDataException($"External asset packs: {EnvDirVariable} cannot be empty. {FormatRemediationHint(trimmed)}");
            return new ExternalAssetPackLocation(ExternalAssetPackSource.EnvironmentVariable, trimmed);
        }

        if (!string.IsNullOrWhiteSpace(worktreeLocalPackDir) && worktreeLocalHasCompleteBasePacks)
        {
            return new ExternalAssetPackLocation(
                ExternalAssetPackSource.WorktreeLocalDirectory,
                worktreeLocalPackDir.Trim());
        }

        return null;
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
            ? string.Empty
            : " Explicit override is fail-closed and will not fall back.";

        if (!locationExists)
        {
            throw new InvalidDataException(
                $"External asset pack directory from {sourceLabel} does not exist: '{location.LocationPath}'.{noFallbackNote} " +
                FormatRemediationHint(location.LocationPath));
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
                FormatRemediationHint(location.LocationPath));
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
                ExpectedPackKind: null));
        }

        return new ExternalAssetPackPlan(location, packs);
    }

    /// <summary>Validates a mounted pack's native <c>.tres</c> manifest. Required base packs must
    /// provide a valid manifest with <c>FormatVersion == 1</c> and matching <c>PackKind</c>;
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

        if (manifest.FormatVersion != SupportedFormatVersion)
        {
            throw new InvalidDataException(
                $"External asset pack '{entry.PackFileName}' has unsupported manifest FormatVersion {manifest.FormatVersion} (expected {SupportedFormatVersion}). " +
                $"Re-run `{PrepareCommandHint}` to regenerate compatible asset packs.");
        }

        if (entry.ExpectedPackKind is not null
            && !string.Equals(manifest.PackKind, entry.ExpectedPackKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"External asset pack '{entry.PackFileName}' has mismatched PackKind '{manifest.PackKind}' (expected '{entry.ExpectedPackKind}'). " +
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
               FormatRemediationHint(location.LocationPath);
    }

    public static string DescribeSource(ExternalAssetPackSource source) => source switch
    {
        ExternalAssetPackSource.CliArgument => $"CLI {CliDirFlag}",
        ExternalAssetPackSource.EnvironmentVariable => $"environment variable {EnvDirVariable}",
        ExternalAssetPackSource.ExecutableDirectory => "executable directory",
        ExternalAssetPackSource.WorktreeLocalDirectory => $"worktree-local directory ({WorktreeLocalRelativeDir})",
        _ => source.ToString(),
    };

    private static string FormatRemediationHint(string? targetPath)
    {
        string placement = string.IsNullOrWhiteSpace(targetPath)
            ? $"Place {AssetsPackFileName} and {AudioPackFileName} next to the executable"
            : $"Place {AssetsPackFileName} and {AudioPackFileName} in '{targetPath}'";
        return $"{placement}, or specify {EnvDirVariable} / {CliDirFlag} <dir>. Generate them locally with `{PrepareCommandHint}`.";
    }
}
