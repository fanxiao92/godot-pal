using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Pal.Build.Core;

public sealed record GodotPackageSpec(
    string Platform,
    string AssetName,
    string Sha512,
    string ExecutablePattern,
    bool NeedsChmod);

public sealed record GodotTemplateSpec(
    string VersionDirName,
    string AssetName,
    string Sha512);

public static class GodotToolchain
{
    public const string PinnedGodotVersion = "4.7.2.stable.mono.official.ed1daf0bf";
    public const string PinnedTemplateVersionDirName = PalUserIsolation.PinnedGodotTemplateVersionDirName;
    private const string ReleaseBaseUrl = "https://github.com/godotengine/godot-builds/releases/download/4.7.2-stable";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly HttpClient SharedHttpClient = new();

    private static readonly string[] RequiredExportTemplateFiles =
    [
        "version.txt",
        "windows_release_x86_64.exe",
        "windows_debug_x86_64.exe",
        "windows_release_x86_64_console.exe",
        "windows_debug_x86_64_console.exe",
    ];

    // Pinned from the official 4.7.2-stable SHA512-SUMS.txt, never fetched alongside each run.
    public static readonly IReadOnlyDictionary<string, GodotPackageSpec> PinnedPackages =
        new Dictionary<string, GodotPackageSpec>(StringComparer.Ordinal)
        {
            ["win64"] = new GodotPackageSpec(
                Platform: "win64",
                AssetName: "Godot_v4.7.2-stable_mono_win64.zip",
                Sha512: "79229fd112b0c9cbeab82363a4ef7be18ea70f1caf86bf912789335b136fbe7e01db0053a33461438c5da1c680c17bbb10040bd09bedc51221cd4423d0367757",
                ExecutablePattern: "*console.exe",
                NeedsChmod: false),
            ["linux"] = new GodotPackageSpec(
                Platform: "linux",
                AssetName: "Godot_v4.7.2-stable_mono_linux_x86_64.zip",
                Sha512: "1855960b27ee3ef5e66e5e228cced69d55637b24334a7411162687dcd077d8f9f645348cdb8eae984bec8135d49ed855a1e3a16476786b8bce60774fd8402d13",
                ExecutablePattern: "Godot_v4.7.2-stable_mono_linux.x86_64",
                NeedsChmod: true),
        };

    public static readonly GodotTemplateSpec PinnedTemplates = new(
        VersionDirName: PinnedTemplateVersionDirName,
        AssetName: "Godot_v4.7.2-stable_mono_export_templates.tpz",
        Sha512: "bb5c41d72370ed743660361f6228006f808ab04ca33abdc545d740b044f3fe057f32ae8cb7873a1bc86ddcd82ae683b9f6dfdfe4179852f2c0f1acde2ff6bd5a");

    public static string ResolveGodotBinary(string? explicitPath)
    {
        var candidate = !string.IsNullOrWhiteSpace(explicitPath)
            ? explicitPath
            : Environment.GetEnvironmentVariable("GODOT_BIN");

        if (string.IsNullOrWhiteSpace(candidate))
        {
            candidate = Environment.GetEnvironmentVariable("PAL_TEST_GODOT");
        }

        if (!string.IsNullOrWhiteSpace(candidate))
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            var resolved = ProcessRunner.ResolveExecutableOnPath(candidate);
            if (!string.Equals(resolved, candidate, StringComparison.Ordinal) && File.Exists(resolved))
            {
                return Path.GetFullPath(resolved);
            }

            throw new InvalidOperationException($"Configured Godot executable not found: {candidate}");
        }

        foreach (var name in new[] { "godot-mono.console.exe", "godot-mono.exe", "godot-mono", "godot" })
        {
            var resolved = ProcessRunner.ResolveExecutableOnPath(name);
            if (!string.Equals(resolved, name, StringComparison.Ordinal) && File.Exists(resolved))
            {
                return Path.GetFullPath(resolved);
            }
        }

        throw new InvalidOperationException(
            "Godot executable not found. Pass --godot-path, set GODOT_BIN, or run `make godot-install`.");
    }

    public static async Task<string> AssertPinnedGodotVersionAsync(
        string godotExe,
        string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner.RunCaptureAsync(
            godotExe,
            ["--version"],
            workingDirectory,
            cancellationToken).ConfigureAwait(false);

        var combined = string.IsNullOrWhiteSpace(result.StdOut) ? result.StdErr : result.StdOut;
        var version = combined.Trim();
        if (result.ExitCode != 0 || !string.Equals(version, PinnedGodotVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Godot version mismatch: expected '{PinnedGodotVersion}', got '{version}' (exit {result.ExitCode}).");
        }

        return version;
    }

    public static async Task<(string ExecutablePath, string Version)> ResolveReadyGodotBinaryAsync(
        string? explicitPath,
        string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        var godotExe = ResolveGodotBinary(explicitPath);
        PalUserIsolation.AssertNotGodotSelfContainedMode(godotExe);
        var version = await AssertPinnedGodotVersionAsync(godotExe, workingDirectory, cancellationToken).ConfigureAwait(false);
        return (godotExe, version);
    }

    public static bool IsCompleteExportTemplatesDirectory(string dirPath, string expectedVersion = PinnedTemplateVersionDirName)
    {
        if (!Directory.Exists(dirPath))
        {
            return false;
        }

        foreach (var marker in RequiredExportTemplateFiles)
        {
            if (!File.Exists(Path.Combine(dirPath, marker)))
            {
                return false;
            }
        }

        var versionText = File.ReadAllText(Path.Combine(dirPath, "version.txt"), Encoding.UTF8).Trim();
        return string.Equals(versionText, expectedVersion, StringComparison.Ordinal);
    }

    public static async Task<string> InstallGodotAsync(
        string? destination,
        string platform = "auto",
        string? archivePath = null,
        GodotPackageSpec? packageSpecOverride = null,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.LoggerFactory.CreateLogger(typeof(GodotToolchain).FullName!);
        var resolvedDest = string.IsNullOrWhiteSpace(destination)
            ? Path.Combine(Path.GetTempPath(), $"godot-4.7.2-{Guid.NewGuid():N}")
            : Path.GetFullPath(destination);

        if (Directory.Exists(resolvedDest) || File.Exists(resolvedDest))
        {
            throw new InvalidOperationException("Use a new destination directory to avoid mixing engine versions.");
        }

        var resolvedPlatform = ResolvePlatform(platform);
        var spec = packageSpecOverride ?? PinnedPackages[resolvedPlatform];

        Directory.CreateDirectory(resolvedDest);
        resolvedDest = Path.GetFullPath(resolvedDest);

        string archiveFile;
        if (!string.IsNullOrWhiteSpace(archivePath))
        {
            var fullArchive = Path.GetFullPath(archivePath);
            if (!File.Exists(fullArchive))
            {
                throw new InvalidOperationException($"Provided Godot archive does not exist: {fullArchive}");
            }

            archiveFile = fullArchive;
        }
        else
        {
            archiveFile = Path.Combine(resolvedDest, spec.AssetName);
            var url = $"{ReleaseBaseUrl}/{spec.AssetName}";
            logger.LogInformation("Downloading Godot archive: Url={Url}", url);
            await DownloadFileAsync(url, archiveFile, cancellationToken).ConfigureAwait(false);
        }

        var actualHash = await ComputeSha512Async(archiveFile, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, spec.Sha512, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Godot archive SHA512 does not match the pinned official checksum ({spec.Platform}).");
        }

        var engineDir = Path.Combine(resolvedDest, "engine");
        Directory.CreateDirectory(engineDir);
        ZipFile.ExtractToDirectory(archiveFile, engineDir, overwriteFiles: true);

        var executables = Directory.EnumerateFiles(engineDir, spec.ExecutablePattern, SearchOption.AllDirectories).ToList();
        if (executables.Count != 1)
        {
            throw new InvalidOperationException(
                $"Expected exactly one Godot executable matching '{spec.ExecutablePattern}', found {executables.Count}.");
        }

        var executablePath = Path.GetFullPath(executables[0]);
        if (spec.NeedsChmod && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                executablePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        logger.LogInformation("Verified official Godot .NET archive: Platform={Platform}, Sha512={Sha512}", spec.Platform, spec.Sha512);
        effectiveIo.StdOut.WriteLine(executablePath);

        var githubEnv = Environment.GetEnvironmentVariable("GITHUB_ENV");
        if (!string.IsNullOrWhiteSpace(githubEnv))
        {
            File.AppendAllText(githubEnv, $"GODOT_BIN={executablePath}\n", Utf8NoBom);
        }

        return executablePath;
    }

    public static async Task<string> InstallExportTemplatesAsync(
        string? destination,
        string? archivePath = null,
        bool force = false,
        GodotTemplateSpec? templateSpecOverride = null,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.LoggerFactory.CreateLogger(typeof(GodotToolchain).FullName!);
        var spec = templateSpecOverride ?? PinnedTemplates;
        var targetDir = string.IsNullOrWhiteSpace(destination)
            ? PalUserIsolation.ResolveGodotExportTemplateDirectory()
            : Path.GetFullPath(destination);

        if (!force && IsCompleteExportTemplatesDirectory(targetDir, spec.VersionDirName))
        {
            logger.LogInformation("Godot export templates already installed and complete; skipping download: VersionDirName={VersionDirName}", spec.VersionDirName);
            effectiveIo.StdOut.WriteLine(targetDir);
            return targetDir;
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), $"godot-export-templates-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            string tpzFile;
            if (!string.IsNullOrWhiteSpace(archivePath))
            {
                var resolvedArchive = Path.GetFullPath(archivePath);
                if (!File.Exists(resolvedArchive))
                {
                    throw new InvalidOperationException($"Provided export templates archive does not exist: {resolvedArchive}");
                }

                tpzFile = resolvedArchive;
            }
            else
            {
                tpzFile = Path.Combine(stagingDir, spec.AssetName);
                var url = $"{ReleaseBaseUrl}/{spec.AssetName}";
                logger.LogInformation("Downloading Godot export templates archive: Url={Url}", url);
                await DownloadFileAsync(url, tpzFile, cancellationToken).ConfigureAwait(false);
            }

            var actualHash = await ComputeSha512Async(tpzFile, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, spec.Sha512, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Godot export templates archive SHA512 does not match the pinned official checksum.");
            }

            logger.LogInformation("Verified official Godot export templates archive: VersionDirName={VersionDirName}, Sha512={Sha512}", spec.VersionDirName, spec.Sha512);

            var extractRoot = Path.Combine(stagingDir, "extracted");
            Directory.CreateDirectory(extractRoot);
            ZipFile.ExtractToDirectory(tpzFile, extractRoot, overwriteFiles: true);

            var templatesSource = Path.Combine(extractRoot, "templates");
            if (!Directory.Exists(templatesSource))
            {
                templatesSource = extractRoot;
            }

            if (!IsCompleteExportTemplatesDirectory(templatesSource, spec.VersionDirName))
            {
                throw new InvalidOperationException(
                    $"Extracted export templates archive is incomplete or version.txt does not match '{spec.VersionDirName}'.");
            }

            var parentDir = Path.GetDirectoryName(targetDir);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var siblingStaging = $"{targetDir}.staging-{Guid.NewGuid():N}";
            var backupDir = $"{targetDir}.bak-{Guid.NewGuid():N}";
            Directory.CreateDirectory(siblingStaging);
            try
            {
                CopyDirectoryRecursive(templatesSource, siblingStaging);
                if (!IsCompleteExportTemplatesDirectory(siblingStaging, spec.VersionDirName))
                {
                    throw new InvalidOperationException(
                        $"Staged export templates directory failed completeness verification: {siblingStaging}");
                }

                var movedExisting = false;
                try
                {
                    if (Directory.Exists(targetDir))
                    {
                        Directory.Move(targetDir, backupDir);
                        movedExisting = true;
                    }

                    Directory.Move(siblingStaging, targetDir);
                }
                catch
                {
                    if (movedExisting && !Directory.Exists(targetDir) && Directory.Exists(backupDir))
                    {
                        try { Directory.Move(backupDir, targetDir); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }

                    throw;
                }
                finally
                {
                    if (movedExisting && Directory.Exists(backupDir))
                    {
                        try { Directory.Delete(backupDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
            }
            finally
            {
                if (Directory.Exists(siblingStaging))
                {
                    try { Directory.Delete(siblingStaging, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }

            if (!IsCompleteExportTemplatesDirectory(targetDir, spec.VersionDirName))
            {
                throw new InvalidOperationException(
                    $"Installed export templates directory failed completeness verification: {targetDir}");
            }

            logger.LogInformation("Installed Godot export templates: VersionDirName={VersionDirName}, TargetDir={TargetDir}", spec.VersionDirName, effectiveIo.PathRedactor.Redact(targetDir));
            effectiveIo.StdOut.WriteLine(targetDir);
            return targetDir;
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static string ResolvePlatform(string platform)
    {
        if (!string.Equals(platform, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var lowered = platform.ToLowerInvariant();
            if (!PinnedPackages.ContainsKey(lowered))
            {
                throw new InvalidOperationException($"Unsupported platform '{platform}'. Expected: auto, win64, linux.");
            }

            return lowered;
        }

        if (OperatingSystem.IsLinux())
        {
            return "linux";
        }

        if (OperatingSystem.IsWindows())
        {
            return "win64";
        }

        throw new InvalidOperationException(
            "Unsupported OS for automatic Godot download; pass --platform win64 or linux explicitly.");
    }

    private static async Task DownloadFileAsync(string url, string destinationPath, CancellationToken cancellationToken)
    {
        using var response = await SharedHttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ComputeSha512Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA512.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var destSub = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub);
        }
    }
}
