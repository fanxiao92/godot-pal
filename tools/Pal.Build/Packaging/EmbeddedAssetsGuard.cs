using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Pal.Build.Assets;
using Pal.Build.Core;

namespace Pal.Build.Packaging;

/// <summary>
/// Dual-platform (Win64 &amp; Android) atomic guard for local <c>--embed-assets</c> exports.
/// Must be entered inside the worktree-level engine serial lock (<see cref="PalLockManager.AcquireEngineLock"/>).
/// Pre-validates that <c>src/Pal.Game/export_presets.cfg</c> has no uncommitted changes and that
/// the shared 12-domain staging cache is ready and closure-audited, temporarily stages the 12-domain
/// whitelist into <c>src/Pal.Game/Assets</c>, patches <c>exclude_filter</c> for the target preset only,
/// and atomically restores both in <see cref="Dispose"/> even on failure.
/// </summary>
public sealed partial class EmbeddedAssetsGuard : IDisposable
{
    public static readonly string[] AllowedDomainSubdirs =
    [
        "Dialogue",
        "World",
        "Audio",
        "Cutscenes",
        "CutsceneVideos",
        "FireEffects",
        "EffectSprite",
        "UiSprite",
        "FighterSprites",
        "EnemySprites",
        "ItemBitmaps",
        "CampaignData",
    ];

    private static readonly HashSet<string> SkippedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".stamps",
        ".godot",
        "Packs",
    };

    private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gdignore",
        "cache-manifest.json",
        "golden-manifest.json",
        "closure-audit.json",
        "m.msg",
        "word.dat",
    };

    private static readonly string[] SkippedFileExtensions =
    [
        ".tmp",
        ".mkf",
        ".slf",
        ".msg",
        ".avi",
        ".pat",
        ".wor",
    ];

    [GeneratedRegex(@"^\[preset\.(\d+)\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetHeaderRegex();

    [GeneratedRegex(@"^\[preset\.(\d+)\.options\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetOptionsHeaderRegex();

    [GeneratedRegex(@"^name=""([^""]*)""\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetNameRegex();

    [GeneratedRegex(@"^exclude_filter=""([^""]*)""\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ExcludeFilterRegex();

    private readonly string _exportPresetsPath;
    private readonly byte[] _originalExportPresetsBytes;
    private bool _exportPresetsPatched;
    private bool _assetsStaged;
    private bool _disposed;

    private EmbeddedAssetsGuard(
        string stagedAssetsDir,
        string exportPresetsPath,
        byte[] originalExportPresetsBytes,
        T3StagingInfo stagingInfo,
        int stagedFileCount)
    {
        StagedAssetsDir = stagedAssetsDir;
        _exportPresetsPath = exportPresetsPath;
        _originalExportPresetsBytes = originalExportPresetsBytes;
        StagingInfo = stagingInfo;
        StagedFileCount = stagedFileCount;
    }

    public string StagedAssetsDir { get; }

    public T3StagingInfo StagingInfo { get; }

    public int StagedFileCount { get; }

    public static EmbeddedAssetsGuard Enter(string repoRoot, string targetPresetName)
    {
        if (string.IsNullOrWhiteSpace(repoRoot))
        {
            throw new ArgumentException("Repository root cannot be empty.", nameof(repoRoot));
        }

        if (string.IsNullOrWhiteSpace(targetPresetName))
        {
            throw new ArgumentException("Target export preset name cannot be empty.", nameof(targetPresetName));
        }

        var fullRepoRoot = Path.GetFullPath(repoRoot);
        var gameProjectDir = Path.Combine(fullRepoRoot, "src", "Pal.Game");
        var exportPresetsPath = Path.Combine(gameProjectDir, "export_presets.cfg");
        var stagedAssetsDir = Path.Combine(gameProjectDir, "Assets");

        // Precondition 1: export_presets.cfg exists and has zero uncommitted dirty changes.
        AssertExportPresetsClean(fullRepoRoot, exportPresetsPath);

        // Precondition 2: upstream shared staging is ready & closure-audited (never implicitly extracts).
        var stagingInfo = ExternalAssetPackInspector.ValidateStagingReadyOrThrow();
        var stagingDir = stagingInfo.StagingDir
            ?? throw new InvalidOperationException("Validated staging info is missing StagingDir. Run `make assets-stage` first.");

        var originalBytes = File.ReadAllBytes(exportPresetsPath);
        var patchedBytes = PatchExportPresetsBytes(originalBytes, targetPresetName);

        var guard = new EmbeddedAssetsGuard(
            stagedAssetsDir,
            exportPresetsPath,
            originalBytes,
            stagingInfo,
            stagedFileCount: 0);

        try
        {
            if (Directory.Exists(stagedAssetsDir))
            {
                Directory.Delete(stagedAssetsDir, recursive: true);
            }

            Directory.CreateDirectory(stagedAssetsDir);
            guard._assetsStaged = true;

            var copiedCount = CopyAllowedDomains(stagingDir, stagedAssetsDir);

            PackagingHelper.WriteBytesAtomically(exportPresetsPath, patchedBytes);
            guard._exportPresetsPatched = true;

            return new EmbeddedAssetsGuard(
                stagedAssetsDir,
                exportPresetsPath,
                originalBytes,
                stagingInfo,
                copiedCount)
            {
                _assetsStaged = true,
                _exportPresetsPatched = true,
            };
        }
        catch
        {
            guard.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var errors = new List<Exception>();

        if (_exportPresetsPatched)
        {
            try
            {
                PackagingHelper.WriteBytesAtomically(_exportPresetsPath, _originalExportPresetsBytes);
                _exportPresetsPatched = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(new IOException("Failed to restore original src/Pal.Game/export_presets.cfg.", ex));
            }
        }

        if (_assetsStaged && Directory.Exists(StagedAssetsDir))
        {
            try
            {
                Directory.Delete(StagedAssetsDir, recursive: true);
                _assetsStaged = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(new IOException("Failed to remove temporary src/Pal.Game/Assets directory.", ex));
            }
        }

        if (errors.Count > 0)
        {
            throw new AggregateException("EmbeddedAssetsGuard failed to cleanly restore workspace state.", errors);
        }
    }

    internal static void AssertExportPresetsClean(
        string repoRoot,
        string exportPresetsPath,
        string operationLabel = "--embed-assets")
    {
        if (!File.Exists(exportPresetsPath))
        {
            throw new InvalidOperationException(
                "Required Godot export preset file src/Pal.Game/export_presets.cfg does not exist.");
        }

        var dotGitPath = Path.Combine(repoRoot, ".git");
        if (!Directory.Exists(dotGitPath) && !File.Exists(dotGitPath))
        {
            return;
        }

        var gitRes = RunGitStatus(repoRoot, "src/Pal.Game/export_presets.cfg");
        if (gitRes.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Unable to verify git cleanliness of src/Pal.Game/export_presets.cfg (git status exited {gitRes.ExitCode}): {gitRes.StdErr.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(gitRes.StdOut))
        {
            throw new InvalidOperationException(
                $"Refusing to run {operationLabel}: src/Pal.Game/export_presets.cfg has uncommitted changes. Commit, stash, or revert local changes to export_presets.cfg first.");
        }
    }

    private static CapturedProcessResult RunGitStatus(string repoRoot, string relativePath)
    {
        var resolvedGit = ProcessRunner.ResolveExecutableOnPath("git");
        var psi = new ProcessStartInfo
        {
            FileName = resolvedGit,
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = PackagingHelper.Utf8NoBom,
            StandardErrorEncoding = PackagingHelper.Utf8NoBom,
        };
        psi.ArgumentList.Add("status");
        psi.ArgumentList.Add("--porcelain");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(relativePath);

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start git to verify export_presets.cfg cleanliness.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15_000))
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            throw new TimeoutException("Timed out waiting for git status on src/Pal.Game/export_presets.cfg.");
        }

        return new CapturedProcessResult(process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static int CopyAllowedDomains(string stagingDir, string targetAssetsDir)
    {
        try
        {
            var copiedCount = 0;
            foreach (var domainSubdir in AllowedDomainSubdirs)
            {
                var srcDomainDir = Path.Combine(stagingDir, domainSubdir);
                if (!Directory.Exists(srcDomainDir))
                {
                    continue;
                }

                var dstDomainDir = Path.Combine(targetAssetsDir, domainSubdir);
                copiedCount += CopyDirectoryFiltered(stagingDir, srcDomainDir, dstDomainDir);
            }

            return copiedCount;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Cannot copy prepared assets for embedding. Run `make assets-stage`.");
        }
    }

    private static int CopyDirectoryFiltered(string stagingDir, string sourceDir, string destinationDir)
    {
        if ((File.GetAttributes(sourceDir) & FileAttributes.ReparsePoint) != 0) return 0;
        Directory.CreateDirectory(destinationDir);
        var copiedCount = 0;

        foreach (var filePath in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(filePath);
            if (Pal.Core.ExternalAssetPackPolicy.IsResourceRemap(fileName))
            {
                string relative = Path.GetRelativePath(stagingDir, filePath).Replace('\\', '/');
                string display = Pal.Core.ExternalAssetPackPolicy.DiagnosticResourcePath(relative);
                throw new InvalidOperationException($"Forbidden resource remap '{display}' in staged assets. Run `make assets-stage`.");
            }
            if (IsSkippedFile(fileName) || (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            var dstFile = Path.Combine(destinationDir, fileName);
            File.Copy(filePath, dstFile, overwrite: true);
            copiedCount++;
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var dirName = Path.GetFileName(subDir);
            if (SkippedDirNames.Contains(dirName))
            {
                continue;
            }

            copiedCount += CopyDirectoryFiltered(stagingDir, subDir, Path.Combine(destinationDir, dirName));
        }

        return copiedCount;
    }

    private static bool IsSkippedFile(string fileName)
    {
        if (SkippedFileNames.Contains(fileName))
        {
            return true;
        }

        foreach (var ext in SkippedFileExtensions)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static byte[] PatchExportPresetsBytes(byte[] originalBytes, string targetPresetName)
    {
        var text = PackagingHelper.Utf8NoBom.GetString(originalBytes);
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n');

        var inTargetPresetHeader = false;
        var currentPresetStart = -1;
        var targetPresetStart = -1;
        var targetExcludeLineIndex = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (PresetHeaderRegex().IsMatch(line))
            {
                if (inTargetPresetHeader)
                {
                    break;
                }

                currentPresetStart = i;
                continue;
            }

            if (PresetOptionsHeaderRegex().IsMatch(line) || line.StartsWith('['))
            {
                if (inTargetPresetHeader)
                {
                    break;
                }

                currentPresetStart = -1;
                continue;
            }

            if (currentPresetStart >= 0)
            {
                var nameMatch = PresetNameRegex().Match(line);
                if (nameMatch.Success && string.Equals(nameMatch.Groups[1].Value, targetPresetName, StringComparison.Ordinal))
                {
                    inTargetPresetHeader = true;
                    targetPresetStart = currentPresetStart;
                }
            }

            if (inTargetPresetHeader && ExcludeFilterRegex().IsMatch(line))
            {
                targetExcludeLineIndex = i;
            }
        }

        // Handle case where exclude_filter appeared before name= inside the same [preset.N] block.
        if (targetPresetStart >= 0 && targetExcludeLineIndex < 0)
        {
            for (var i = targetPresetStart + 1; i < lines.Length; i++)
            {
                if (lines[i].StartsWith('['))
                {
                    break;
                }

                if (ExcludeFilterRegex().IsMatch(lines[i]))
                {
                    targetExcludeLineIndex = i;
                    break;
                }
            }
        }

        if (targetPresetStart < 0)
        {
            throw new InvalidOperationException(
                $"Export preset '{targetPresetName}' was not found in src/Pal.Game/export_presets.cfg.");
        }

        if (targetExcludeLineIndex < 0)
        {
            throw new InvalidOperationException(
                $"Export preset '{targetPresetName}' in src/Pal.Game/export_presets.cfg is missing an exclude_filter entry.");
        }

        var match = ExcludeFilterRegex().Match(lines[targetExcludeLineIndex]);
        var originalFilters = match.Groups[1].Value
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(f => f.Trim())
            .Where(f => f.Length > 0)
            .ToList();

        var filtered = originalFilters
            .Where(f => !IsAssetsExcludeToken(f))
            .ToList();

        if (filtered.Count == originalFilters.Count)
        {
            throw new InvalidOperationException(
                $"Export preset '{targetPresetName}' exclude_filter does not exclude 'Assets/*'; refusing to patch unexpected configuration.");
        }

        lines[targetExcludeLineIndex] = $"exclude_filter=\"{string.Join(", ", filtered)}\"";
        var patchedText = string.Join(lineEnding, lines);
        return PackagingHelper.Utf8NoBom.GetBytes(patchedText);
    }

    private static bool IsAssetsExcludeToken(string token)
    {
        var norm = token.Replace('\\', '/').Trim();
        return string.Equals(norm, "Assets/*", StringComparison.OrdinalIgnoreCase)
            || string.Equals(norm, "Assets/**", StringComparison.OrdinalIgnoreCase)
            || string.Equals(norm, "Assets", StringComparison.OrdinalIgnoreCase);
    }
}
