using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Pal.Build.Assets;
using Pal.Build.Commands;
using Pal.Build.Core;
using Pal.Core.Logging;

namespace Pal.Build.Packaging;

public sealed record Win64PackageOptions(
    string RepoRoot,
    string OutDir,
    string? Version,
    string? GodotPath,
    string? TemplatesDir,
    bool PrepareAssets,
    int TimeoutSeconds,
    bool EmbedAssets = false);

public static partial class Win64Packager
{
    public const string DefaultOutRelativePath = ".artifacts/package/win64";

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeVersionRegex();

    // A name match is not proof of parentage. Never inspect arguments, paths or other process data.
    public static string DescribeExportProcesses(string godotExe, Func<string, IEnumerable<int>> findPids)
    {
        var launcher = Path.GetFileNameWithoutExtension(godotExe);
        var engine = launcher.EndsWith("_console", StringComparison.OrdinalIgnoreCase) ||
                     launcher.EndsWith(".console", StringComparison.OrdinalIgnoreCase)
            ? launcher[..^8]
            : launcher;
        string[] names = [launcher, engine, "adb", "dotnet", "MSBuild", "VBCSCompiler"];
        return string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase).Select(name =>
        {
            var ids = string.Join(",", findPids(name).Order());
            return $"{name}=[{ids}]";
        }));
    }

    private static IEnumerable<int> FindProcessIds(string name)
    {
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                yield return process.Id;
            }
        }
    }

    public static string ValidateSafeVersion(string version, string optionName = "--version")
    {
        var trimmed = (version ?? string.Empty).Trim();
        if (trimmed.Length == 0 || !SafeVersionRegex().IsMatch(trimmed) || trimmed.Contains("..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Invalid {optionName} '{trimmed}'. Expected a safe version token matching ^[A-Za-z0-9][A-Za-z0-9._-]*$ without '..'.");
        }

        return trimmed;
    }

    public static async Task<string> ResolveDefaultDevVersionAsync(string repoRoot, CancellationToken cancellationToken = default)
    {
        try
        {
            // Android resolves the default version before signing validation; Git inherits the signing environment.
            var res = await ProcessRunner.RunCaptureWithTimeoutAsync(
                "git",
                ["rev-parse", "--short", "HEAD"],
                repoRoot,
                timeoutSeconds: 15,
                environmentOverrides: null,
                cancellationToken,
                sanitizeDiagnostics: static _ => "<git rev-parse output omitted>", killTreeOnTimeout: true).ConfigureAwait(false);
            var sha = res.StdOut.Trim();
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(sha) && SafeVersionRegex().IsMatch(sha))
            {
                return $"v0.0.0-dev.{sha}";
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
        {
            // Fallback when git is unavailable or directory is not a git repo.
        }

        return "v0.0.0-dev.local";
    }

    public static async Task PackageAsync(
        Win64PackageOptions options,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.LoggerFactory.CreateLogger(typeof(Win64Packager).FullName!);
        if (options.TimeoutSeconds < 30 || options.TimeoutSeconds > 7200)
        {
            throw new InvalidOperationException(
                $"--timeout-seconds must be between 30 and 7200 (got {options.TimeoutSeconds}).");
        }

        if (options.EmbedAssets && options.PrepareAssets)
        {
            throw new InvalidOperationException(
                "--embed-assets cannot be combined with --prepare-assets (embedded packaging never implicitly extracts assets). Run `make assets-stage` first, then run `make package-win64 EMBED_ASSETS=1`.");
        }

        var resolvedVersion = options.Version is not null
            ? ValidateSafeVersion(options.Version)
            : await ResolveDefaultDevVersionAsync(options.RepoRoot, cancellationToken).ConfigureAwait(false);

        var resolvedOutDir = Path.GetFullPath(options.OutDir);
        if (File.Exists(resolvedOutDir))
        {
            throw new InvalidOperationException("Output path is an existing file.");
        }

        var repoRoot = Path.GetFullPath(options.RepoRoot);
        var pathRedactor = LogPathRedactor.CreateFromEnvironment(repoRoot);
        Func<string, string> sanitize = text => pathRedactor.RedactText(text);
        var gameProjectDir = Path.Combine(repoRoot, "src", "Pal.Game");
        var gameCsproj = Path.Combine(gameProjectDir, "Pal.Game.csproj");
        var extractCsproj = Path.Combine(repoRoot, "tools", "Pal.Extract", "Pal.Extract.csproj");
        var ephemeralSlnPath = Path.Combine(gameProjectDir, "Pal.Game.sln");

        string? stagingBase = null;
        string? smokeBase = null;
        var createdEphemeralSln = false;

        try
        {
            if (!options.EmbedAssets)
            {
                // Step 1: Mandatory Release resource-loading compile lint
                logger.LogInformation("Win64 package step 1/7: running mandatory Release resource-loading compile lint");
                await LintCommandModule.RunResourceLintAsync(repoRoot, "Release", cancellationToken, effectiveIo).ConfigureAwait(false);
            }

            using var engineLock = PalLockManager.AcquireEngineLock(repoRoot, "package-win64");
            EmbeddedAssetsGuard? embeddedGuard = null;
            Exception? primary = null;

            string topDirName;
            string zipFileName;
            string stagingZipRoot;
            string stagingTopDir;
            IReadOnlyDictionary<string, string> isoEnv;

            try
            {
                if (options.EmbedAssets)
                {
                    logger.LogInformation("Win64 embedded package: entering atomic embedded-assets guard inside engine lock");
                    embeddedGuard = await EmbeddedAssetsGuard.EnterAsync(repoRoot, "Windows Desktop", logger, cancellationToken).ConfigureAwait(false);

                    // Step 1: Mandatory Release resource-loading compile lint (after fail-closed guard checks)
                    logger.LogInformation("Win64 package step 1/7: running mandatory Release resource-loading compile lint");
                    await LintCommandModule.RunResourceLintAsync(repoRoot, "Release", cancellationToken, effectiveIo).ConfigureAwait(false);
                }

                // Step 2: Optional native asset auto-prepare (shell mode only)
                if (options.PrepareAssets)
                {
                    logger.LogInformation("Win64 package step 2/7: preparing offline native assets (--prepare-assets)");
                    await AssetStagingPipeline.InitializeStagingAsync(
                        repoRoot,
                        options.GodotPath,
                        runResourceLint: false,
                        cancellationToken,
                        effectiveIo).ConfigureAwait(false);
                }
                else
                {
                    logger.LogInformation("Win64 package step 2/7: skipping optional asset auto-prepare");
                }

                // Step 3: Verify pinned Godot 4.7.2 .NET & 4.7.2.stable.mono export templates BEFORE redirecting user://
                logger.LogInformation("Win64 package step 3/7: verifying pinned Godot .NET and export templates");
                var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(
                    options.GodotPath,
                    repoRoot,
                    cancellationToken).ConfigureAwait(false);
                var templatesDir = AssertExportTemplatesReady(options.TemplatesDir, godotExe);
                isoEnv = await PalUserIsolation.GetIsolatedUserEnvWithTemplatesAsync(
                    repoRoot, godotExe, templatesDir, cancellationToken).ConfigureAwait(false);
                var importEnv = BuildWin64GodotEnv(isoEnv, disableDotnetBuildServers: false);
                logger.LogInformation("Godot toolchain ready: GodotVersion={GodotVersion}, TemplateVersion={TemplateVersion}", GodotToolchain.PinnedGodotVersion, GodotToolchain.PinnedTemplateVersionDirName);

                // Step 4: Godot headless import warmup + Release builds of Pal.Game and Pal.Extract
                logger.LogInformation("Win64 package step 4/7: running Godot headless import and Release dotnet builds");
                var importRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, "--editor", "--import"],
                    repoRoot,
                    options.TimeoutSeconds,
                    importEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                if (importRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"Godot import failed (exit {importRes.ExitCode}):\n{sanitize(importRes.StdOut)}\n{sanitize(importRes.StdErr)}");
                }

                var buildTimeout = Math.Min(options.TimeoutSeconds, 300);
                var gameBuildRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    "dotnet",
                    ["build", gameCsproj, "-c", "Release", "--disable-build-servers", "--nologo"],
                    repoRoot,
                    buildTimeout,
                    environmentOverrides: null,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                if (gameBuildRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"dotnet build Pal.Game.csproj (Release) failed (exit {gameBuildRes.ExitCode}):\n{sanitize(gameBuildRes.StdOut)}\n{sanitize(gameBuildRes.StdErr)}");
                }

                var extractBuildRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    "dotnet",
                    ["build", extractCsproj, "-c", "Release", "--disable-build-servers", "--nologo", "--verbosity", "quiet"],
                    repoRoot,
                    buildTimeout,
                    environmentOverrides: null,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                if (extractBuildRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"dotnet build Pal.Extract.csproj (Release) failed (exit {extractBuildRes.ExitCode}):\n{sanitize(extractBuildRes.StdOut)}\n{sanitize(extractBuildRes.StdErr)}");
                }

                // Step 5: Stage top-level directory and run headless Windows Desktop Release export
                topDirName = options.EmbedAssets
                    ? $"godot-pal-{resolvedVersion}-win-x64-local-embedded"
                    : $"godot-pal-{resolvedVersion}-win-x64";
                zipFileName = options.EmbedAssets
                    ? $"godot-pal-{resolvedVersion}-win-x64-local-embedded.zip"
                    : $"godot-pal-{resolvedVersion}-win-x64-engine.zip";
                stagingBase = Path.Combine(Path.GetTempPath(), $"pal-win64-stage-{Guid.NewGuid():N}");
                stagingZipRoot = Path.Combine(stagingBase, "ziproot");
                stagingTopDir = Path.Combine(stagingZipRoot, topDirName);
                Directory.CreateDirectory(stagingTopDir);

                var exportExePath = Path.Combine(stagingTopDir, "Pal.Game.exe");
                logger.LogInformation("Win64 package step 5/7: exporting headless Windows Desktop Release package: TopDirName={TopDirName}, EmbedAssets={EmbedAssets}", topDirName, options.EmbedAssets);

                if (!File.Exists(ephemeralSlnPath))
                {
                    Directory.CreateDirectory(gameProjectDir);
                    File.WriteAllText(ephemeralSlnPath, PackagingHelper.EphemeralSlnContent + "\n", PackagingHelper.Utf8NoBom);
                    createdEphemeralSln = true;
                }

                var exportEnv = BuildWin64GodotEnv(isoEnv, disableDotnetBuildServers: true);

                var exportRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, "--export-release", "Windows Desktop", exportExePath],
                    repoRoot,
                    options.TimeoutSeconds,
                    exportEnv,
                    cancellationToken,
                    sanitize,
                    killTreeOnTimeout: true,
                    onSlowProcess: OperatingSystem.IsWindows()
                        ? (pid, elapsed) => logger.LogWarning(
                            "Win64 export still waiting after {ElapsedSeconds:F1}s. Launcher PID={LauncherPid}. Host candidates (name and PID only, ownership unknown): {Candidates}",
                            elapsed.TotalSeconds, pid, DescribeExportProcesses(godotExe, FindProcessIds))
                        : null).ConfigureAwait(false);

                var exportRawCombined = exportRes.StdOut + "\n" + exportRes.StdErr;
                if (exportRes.ExitCode != 0 || PackagingHelper.HasFatalExportErrors(exportRawCombined))
                {
                    var sanitizedCombined = sanitize(PackagingHelper.StripAnsiEscapes(exportRawCombined));
                    throw new InvalidOperationException(
                        $"Godot headless export failed (exit {exportRes.ExitCode}):\n{sanitizedCombined}");
                }
            }
            catch (Exception error)
            {
                primary = error;
                throw;
            }
            finally
            {
                if (embeddedGuard is not null)
                {
                    PackagingHelper.RestoreWorkspace(primary, embeddedGuard.Dispose, logger);
                }
            }

            var extractDll = Path.Combine(repoRoot, "tools", "Pal.Extract", "bin", "Release", "net10.0", "Pal.Extract.dll");
            if (!File.Exists(extractDll))
            {
                throw new InvalidOperationException("Expected built Pal.Extract.dll not found under tools/Pal.Extract/bin/Release/net10.0.");
            }

            if (options.EmbedAssets)
            {
                var readmePath = Path.Combine(stagingTopDir, "README-LOCAL-EMBEDDED.txt");
                File.WriteAllText(readmePath, BuildReadmeLocalEmbeddedContent(resolvedVersion), PackagingHelper.Utf8NoBom);
            }
            else
            {
                var readmePath = Path.Combine(stagingTopDir, "README-ASSETS.txt");
                File.WriteAllText(readmePath, BuildReadmeAssetsContent(resolvedVersion), PackagingHelper.Utf8NoBom);
            }

            // Step 6: Native ZipFile creation, GDPC/Zip audit, native SHA256SUMS.txt, publish
            logger.LogInformation("Win64 package step 6/7: creating portable zip, running GDPC/Zip audit, and computing SHA256SUMS.txt");
            var stagedZipPath = Path.Combine(stagingBase, zipFileName);
            var stagedManifestPath = Path.Combine(stagingBase, "pck-manifest.txt");
            ZipFile.CreateFromDirectory(stagingZipRoot, stagedZipPath, CompressionLevel.Optimal, includeBaseDirectory: false);

            var auditArgs = new List<string>
            {
                "exec", extractDll,
                "audit-shell-package",
                "--export-dir", stagingTopDir,
                "--zip", stagedZipPath,
                "--top-level", topDirName,
                "--manifest-out", stagedManifestPath,
            };
            if (options.EmbedAssets)
            {
                auditArgs.Add("--mode");
                auditArgs.Add("embedded");
            }

            var auditRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
                "dotnet",
                auditArgs,
                repoRoot,
                timeoutSeconds: 120,
                environmentOverrides: null,
                cancellationToken,
                sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(auditRes.StdOut))
            {
                effectiveIo.StdOut.WriteLine(auditRes.StdOut.TrimEnd());
            }

            if (auditRes.ExitCode != 0)
            {
                var auditLabel = options.EmbedAssets ? "Embedded GDPC/Zip integrity audit" : "Zero-copyright GDPC/Zip audit";
                throw new InvalidOperationException(
                    $"{auditLabel} failed (exit {auditRes.ExitCode}):\n{sanitize(auditRes.StdErr)}");
            }

            Directory.CreateDirectory(resolvedOutDir);
            var finalZipPath = Path.Combine(resolvedOutDir, zipFileName);
            var finalManifestPath = Path.Combine(resolvedOutDir, "pck-manifest.txt");
            var finalShaPath = Path.Combine(resolvedOutDir, "SHA256SUMS.txt");

            File.Copy(stagedZipPath, finalZipPath, overwrite: true);
            File.Copy(stagedManifestPath, finalManifestPath, overwrite: true);

            var zipSha256 = await PackagingHelper.ComputeSha256LowerHexAsync(finalZipPath, cancellationToken).ConfigureAwait(false);
            File.WriteAllText(finalShaPath, $"{zipSha256}  {zipFileName}\n", PackagingHelper.Utf8NoBom);
            effectiveIo.StdOut.WriteLine($"SHA256 ({zipFileName}): {zipSha256}");

            // Step 7: Extract to an independent temp dir and run headless smokes
            smokeBase = Path.Combine(Path.GetTempPath(), $"pal-win64-smoke-{Guid.NewGuid():N}");
            Directory.CreateDirectory(smokeBase);
            ZipFile.ExtractToDirectory(finalZipPath, smokeBase);

            var smokeTopDir = Path.Combine(smokeBase, topDirName);
            var consoleExe = Path.Combine(smokeTopDir, "Pal.Game.console.exe");
            if (!File.Exists(consoleExe))
            {
                throw new InvalidOperationException("Extracted zip is missing expected console wrapper: Pal.Game.console.exe");
            }

            var smokeEnv = ToNullableDict(isoEnv);
            smokeEnv["PAL_ASSETS_PACK_DIR"] = null;

            if (options.EmbedAssets)
            {
                logger.LogInformation("Win64 package step 7/7: running embedded direct-boot and version headless smokes from extracted zip");

                // Embedded Smoke 1: Direct boot without any external .pck packs -> exit 0 + PAL_WORLD_MANIFEST_LOADED + PAL_GAME_READY
                logger.LogInformation("Win64 embedded smoke 1/2: Pal.Game.console.exe --headless --quit-after 4 (expect exit 0 + direct boot markers)");
                var embeddedSmoke1 = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    consoleExe,
                    ["--headless", "--quit-after", "4"],
                    smokeTopDir,
                    timeoutSeconds: 60,
                    smokeEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                var embeddedCombined = embeddedSmoke1.StdOut + "\n" + embeddedSmoke1.StdErr;
                if (embeddedSmoke1.ExitCode != 0
                    || !embeddedCombined.Contains("PAL_WORLD_MANIFEST_LOADED:", StringComparison.Ordinal)
                    || !embeddedCombined.Contains("PAL_GAME_READY:", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Embedded smoke 1 failed: expected exit 0 and direct-boot markers ('PAL_WORLD_MANIFEST_LOADED:' and 'PAL_GAME_READY:'), got exit {embeddedSmoke1.ExitCode}.\nstdout:\n{sanitize(embeddedSmoke1.StdOut)}\nstderr:\n{sanitize(embeddedSmoke1.StdErr)}");
                }

                logger.LogInformation("PASS embedded smoke 1/2 (direct boot without external .pck)");

                // Embedded Smoke 2: Version check -> exit 0 + exact pinned Godot version string
                logger.LogInformation("Win64 embedded smoke 2/2: Pal.Game.console.exe --version (expect exit 0 + pinned Godot version)");
                var embeddedSmoke2 = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    consoleExe,
                    ["--version"],
                    smokeTopDir,
                    timeoutSeconds: 30,
                    smokeEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                var embeddedSmoke2Version = (embeddedSmoke2.StdOut + "\n" + embeddedSmoke2.StdErr).Trim();
                if (embeddedSmoke2.ExitCode != 0 || !string.Equals(embeddedSmoke2Version, GodotToolchain.PinnedGodotVersion, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Embedded smoke 2 failed: expected exit 0 and version '{GodotToolchain.PinnedGodotVersion}', got exit {embeddedSmoke2.ExitCode} and output '{sanitize(embeddedSmoke2Version)}'.");
                }

                logger.LogInformation("PASS embedded smoke 2/2: Version={Version}", embeddedSmoke2Version);
                logger.LogWarning("PRIVATE LOCAL BUILD ONLY — DO NOT DISTRIBUTE: ZipFileName={ZipFileName}", zipFileName);
                effectiveIo.StdOut.WriteLine("WARNING: PRIVATE LOCAL BUILD ONLY — DO NOT DISTRIBUTE (contains embedded derived game assets; 仅限本地自用，严禁上传或分发).");
                effectiveIo.StdOut.WriteLine($"PASS package win64 --embed-assets: {zipFileName} (all 7 steps passed)");
            }
            else
            {
                logger.LogInformation("Win64 package step 7/7: running 3 headless smoke checks from extracted zip");

                // Smoke 1: Default no-arg headless -> exit 1 + missing-assets stderr
                logger.LogInformation("Win64 smoke 1/3: Pal.Game.console.exe --headless (expect exit 1 + missing-assets stderr)");
                var smoke1 = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    consoleExe,
                    ["--headless"],
                    smokeTopDir,
                    timeoutSeconds: 60,
                    smokeEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                if (smoke1.ExitCode != 1)
                {
                    throw new InvalidOperationException(
                        $"Smoke 1 failed: expected exit code 1, got {smoke1.ExitCode}.\nstdout:\n{sanitize(smoke1.StdOut)}\nstderr:\n{sanitize(smoke1.StdErr)}");
                }

                if (!smoke1.StdErr.Contains("pal-assets.pck", StringComparison.OrdinalIgnoreCase) ||
                    !smoke1.StdErr.Contains("Missing required external asset pack", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Smoke 1 failed: stderr did not contain expected missing-assets diagnostic.\nstderr:\n{sanitize(smoke1.StdErr)}");
                }

                logger.LogInformation("PASS smoke 1/3 (default no-arg fail-closed on missing external .pck)");

                // Smoke 2: Invalid user CLI flag -> exit 1 + flag-specific diagnostic (not missing-assets)
                logger.LogInformation("Win64 smoke 2/3: Pal.Game.console.exe --headless -- --unknown-smoke-flag (expect exit 1 + diagnostic stderr)");
                var smoke2 = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    consoleExe,
                    ["--headless", "--", "--unknown-smoke-flag"],
                    smokeTopDir,
                    timeoutSeconds: 60,
                    smokeEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                if (smoke2.ExitCode != 1)
                {
                    throw new InvalidOperationException(
                        $"Smoke 2 failed: expected exit code 1, got {smoke2.ExitCode}.\nstdout:\n{sanitize(smoke2.StdOut)}\nstderr:\n{sanitize(smoke2.StdErr)}");
                }

                if (!smoke2.StdErr.Contains("Unsupported launch arguments", StringComparison.Ordinal) ||
                    !smoke2.StdErr.Contains("--assets-pck-dir", StringComparison.Ordinal) ||
                    smoke2.StdErr.Contains("--unknown-smoke-flag", StringComparison.Ordinal) ||
                    smoke2.StdErr.Contains("Missing required external asset pack", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Smoke 2 failed: expected sanitized unsupported-launch-arguments diagnostic mentioning '--assets-pck-dir' (without echoing '--unknown-smoke-flag' or missing-assets error).\nstderr:\n{sanitize(smoke2.StdErr)}");
                }

                logger.LogInformation("PASS smoke 2/3 (invalid flag fail-closed)");

                // Smoke 3: Version check -> exit 0 + exact pinned Godot version string
                logger.LogInformation("Win64 smoke 3/3: Pal.Game.console.exe --version (expect exit 0 + pinned Godot version)");
                var smoke3 = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    consoleExe,
                    ["--version"],
                    smokeTopDir,
                    timeoutSeconds: 30,
                    smokeEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                var smoke3Version = (smoke3.StdOut + "\n" + smoke3.StdErr).Trim();
                if (smoke3.ExitCode != 0 || !string.Equals(smoke3Version, GodotToolchain.PinnedGodotVersion, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Smoke 3 failed: expected exit 0 and version '{GodotToolchain.PinnedGodotVersion}', got exit {smoke3.ExitCode} and output '{sanitize(smoke3Version)}'.");
                }

                logger.LogInformation("PASS smoke 3/3: Version={Version}", smoke3Version);
                effectiveIo.StdOut.WriteLine($"PASS package win64: {zipFileName} (all 7 steps passed)");
            }
        }
        finally
        {
            if (createdEphemeralSln && File.Exists(ephemeralSlnPath))
            {
                try { File.Delete(ephemeralSlnPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            foreach (var tempDir in new[] { smokeBase, stagingBase })
            {
                if (!string.IsNullOrWhiteSpace(tempDir) && Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
    }

    private static string AssertExportTemplatesReady(string? explicitDir, string godotExe)
    {
        var dir = string.IsNullOrWhiteSpace(explicitDir)
            ? PalUserIsolation.ResolveGodotExportTemplateDirectory(godotExe)
            : Path.GetFullPath(explicitDir);

        if (!GodotToolchain.IsCompleteExportTemplatesDirectory(dir))
        {
            throw new InvalidOperationException(
                $"Godot export templates ({GodotToolchain.PinnedTemplateVersionDirName}) not ready. Run `make godot-install-templates` first.");
        }

        return dir;
    }

    /// <summary>
    /// Builds the isolated environment for headless Win64 Godot import/export.
    /// Explicitly strips Android SDK variables so Godot's Android export plugin does not spawn
    /// a background <c>adb</c> daemon on Windows that inherits redirected stdio pipes and
    /// deadlocks headless Godot shutdown after <c>savepack</c>.
    /// </summary>
    public static Dictionary<string, string?> BuildWin64GodotEnv(
        IReadOnlyDictionary<string, string> isoEnv,
        bool disableDotnetBuildServers)
    {
        var result = ToNullableDict(isoEnv);
        result["ANDROID_HOME"] = null;
        result["ANDROID_SDK_ROOT"] = null;
        result["ANDROID_NDK_HOME"] = null;
        result["ANDROID_NDK_ROOT"] = null;

        if (disableDotnetBuildServers)
        {
            result["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1";
            result["MSBUILDDISABLENODEREUSE"] = "1";
            result["UseSharedCompilation"] = "false";
        }

        return result;
    }

    private static Dictionary<string, string?> ToNullableDict(IReadOnlyDictionary<string, string> source)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (k, v) in source)
        {
            result[k] = v;
        }

        return result;
    }

    private static string BuildReadmeAssetsContent(string packageVersion)
    {
        const string template = """
            godot-pal (__VERSION__) — Windows x64 Pure-Engine Shell Package
            ====================================================================

            1. Zero-Copyright Declaration / 零版权声明
            -------------------------------------------
            This portable package contains ONLY the godot-pal engine runtime and scripts.
            It contains ZERO original copyrighted game archives (*.MKF, *.SLF, M.MSG, WORD.DAT)
            and ZERO derived modern Godot assets, audio, or videos.

            本便携发行包仅包含 godot-pal 纯引擎运行时与脚本，不包含任何原版游戏数据（*.MKF、
            *.SLF、M.MSG、WORD.DAT）或任何派生美术、音频、过场视频资产。

            2. Required External Asset Packs / 必需外部原生资产包
            ------------------------------------------------------
            To play, you must generate the following two required external packs locally from
            your own legally obtained original game data:

              - pal-assets.pck  (scenes, sprites, dialogue, data tables, cutscenes)
              - pal-audio.pck   (full BGM & SFX audio)

            Optional incremental override packs named `pal-patch-*.pck` placed in the same
            directory are mounted automatically in ascending filename order.

            3. How to Generate External Packs / 本机生成外部资产包命令
            ----------------------------------------------------------
            From the godot-pal repository root, set PAL_RAW_DATA_DIR to your local original
            game data directory, then run:

              make assets-pack

            Output files will be written to `.artifacts/asset-packs/`.

            4. Placement & Lookup Order / 放置路径与查找优先级
            ---------------------------------------------------
            At startup, the exported client looks for `pal-assets.pck` and `pal-audio.pck`
            in the following strict fail-closed priority order (no silent fallback):

              1) CLI argument:           Pal.Game.exe -- --assets-pck-dir <dir>
              2) Environment variable:   PAL_ASSETS_PACK_DIR=<dir>
              3) Executable directory:   Same folder as Pal.Game.exe (top-level only)

            5. Saves & Settings / 存档与设置落盘位置
            -----------------------------------------
            Player saves and desktop settings are stored in Godot's `user://` directory:
              %APPDATA%\Godot\app_userdata\godot-pal\
            This package directory can remain read-only after extraction.
            """;

        return template.Replace("__VERSION__", packageVersion, StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static string BuildReadmeLocalEmbeddedContent(string packageVersion)
    {
        const string template = """
            godot-pal (__VERSION__) — Windows x64 Local Embedded Package (PRIVATE / DO NOT DISTRIBUTE)
            ==========================================================================================

            !!! WARNING: PRIVATE LOCAL BUILD ONLY — DO NOT DISTRIBUTE !!!
            !!! 警告：仅限本地个人自用，严禁上传、共享或二次分发 !!!

            1. Private Usage & Copyright Notice / 私有自用与版权警告
            ---------------------------------------------------------
            This local embedded package contains derived modern Godot assets generated from
            your own locally owned original PAL game archives (PAL_RAW_DATA_DIR).
            It is strictly for personal local execution and testing ONLY.
            NEVER commit, upload to GitHub Releases/CI artifacts, or redistribute this archive.

            本本地内嵌完整包包含从您个人合法持有的原版游戏数据（PAL_RAW_DATA_DIR）派生的
            现代引擎资产。仅限本机个人自用与调试，严禁提交到仓库、上传至发行版/CI 或对外分发。

            2. Direct Launch & Optional Overlay Packs / 直启与可选外部覆盖包
            -----------------------------------------------------------------
            Run `Pal.Game.exe` directly — no external `pal-assets.pck` or `pal-audio.pck` is
            required. Optional override packs (`pal-patch-*.pck`) placed alongside `Pal.Game.exe`
            or pointed to via `PAL_ASSETS_PACK_DIR` / `-- --assets-pck-dir <dir>` are still
            mounted on top in deterministic ascending filename order.

            3. Saves & Settings / 存档与设置落盘位置
            -----------------------------------------
            Player saves and desktop settings are stored in Godot's `user://` directory:
              %APPDATA%\Godot\app_userdata\godot-pal\
            """;

        return template.Replace("__VERSION__", packageVersion, StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }
}
