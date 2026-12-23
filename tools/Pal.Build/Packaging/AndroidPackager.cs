using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Pal.Build.Commands;
using Pal.Build.Core;
using Pal.Core.Logging;

namespace Pal.Build.Packaging;

public enum AndroidSigningMode
{
    Debug,
    Release,
}

public sealed record AndroidReleaseSigningConfig(
    string KeystorePath,
    string KeystoreUser,
    string KeystorePassword);

public sealed record AndroidPackageOptions(
    string RepoRoot,
    string OutDir,
    string? Version,
    int? VersionCode,
    string? Signing,
    bool EmbedAssets,
    string? GodotPath,
    string? JdkHome,
    string? AndroidSdkRoot,
    string? TemplatesDir,
    int TimeoutSeconds);

public static partial class AndroidPackager
{
    public const string DefaultOutRelativePath = ".artifacts/package/android";
    public const string AndroidPresetName = "Android";
    public const int MaxVersionCode = 2_100_000_000;

    public const string EnvKeystorePath = "PAL_ANDROID_KEYSTORE_PATH";
    public const string EnvKeystoreUser = "PAL_ANDROID_KEYSTORE_USER";
    public const string EnvKeystorePassword = "PAL_ANDROID_KEYSTORE_PASSWORD";

    private static readonly DateTimeOffset VersionCodeEpochUtc = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [GeneratedRegex(@"^\[preset\.(\d+)\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetHeaderRegex();

    [GeneratedRegex(@"^\[preset\.(\d+)\.options\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetOptionsHeaderRegex();

    [GeneratedRegex(@"^name=""([^""]*)""\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetNameRegex();

    public static AndroidSigningMode ParseSigningMode(string? signing)
    {
        var normalized = (signing ?? "debug").Trim();
        if (string.Equals(normalized, "debug", StringComparison.OrdinalIgnoreCase))
        {
            return AndroidSigningMode.Debug;
        }

        if (string.Equals(normalized, "release", StringComparison.OrdinalIgnoreCase))
        {
            return AndroidSigningMode.Release;
        }

        throw new InvalidOperationException(
            $"Invalid --signing value '{normalized}'. Expected 'debug' or 'release'.");
    }

    public static int ComputeDefaultVersionCode(DateTimeOffset utcNow)
    {
        var elapsedSeconds = (long)(utcNow.ToUniversalTime() - VersionCodeEpochUtc).TotalSeconds;
        if (elapsedSeconds < 1)
        {
            return 1;
        }

        if (elapsedSeconds > MaxVersionCode)
        {
            return MaxVersionCode;
        }

        return (int)elapsedSeconds;
    }

    public static int ValidateVersionCode(int versionCode)
    {
        if (versionCode < 1 || versionCode > MaxVersionCode)
        {
            throw new InvalidOperationException(
                $"Invalid --version-code '{versionCode}'. Expected a positive integer between 1 and {MaxVersionCode}.");
        }

        return versionCode;
    }

    public static AndroidReleaseSigningConfig? ResolveReleaseSigningConfig(AndroidSigningMode signingMode)
    {
        if (signingMode == AndroidSigningMode.Debug)
        {
            return null;
        }

        var missing = new List<string>();
        var rawPath = Environment.GetEnvironmentVariable(EnvKeystorePath)?.Trim();
        var user = Environment.GetEnvironmentVariable(EnvKeystoreUser)?.Trim();
        var password = Environment.GetEnvironmentVariable(EnvKeystorePassword);

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            missing.Add(EnvKeystorePath);
        }

        if (string.IsNullOrWhiteSpace(user))
        {
            missing.Add(EnvKeystoreUser);
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            missing.Add(EnvKeystorePassword);
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Release signing (--signing release) requires environment or .env.local variable(s): {string.Join(", ", missing)}. " +
                "Refusing to fall back to debug signing.");
        }

        var fullPath = Path.GetFullPath(rawPath!);
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException(
                $"Release signing keystore file configured via {EnvKeystorePath} does not exist. Refusing to fall back to debug signing.");
        }

        return new AndroidReleaseSigningConfig(fullPath, user!, password!);
    }

    public static async Task PackageAsync(
        AndroidPackageOptions options,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.LoggerFactory.CreateLogger(typeof(AndroidPackager).FullName!);

        if (options.TimeoutSeconds < 30 || options.TimeoutSeconds > 7200)
        {
            throw new InvalidOperationException(
                $"--timeout-seconds must be between 30 and 7200 (got {options.TimeoutSeconds}).");
        }

        var signingMode = ParseSigningMode(options.Signing);
        var resolvedVersion = options.Version is not null
            ? Win64Packager.ValidateSafeVersion(options.Version)
            : await Win64Packager.ResolveDefaultDevVersionAsync(options.RepoRoot, cancellationToken).ConfigureAwait(false);
        var resolvedVersionCode = options.VersionCode.HasValue
            ? ValidateVersionCode(options.VersionCode.Value)
            : ComputeDefaultVersionCode(DateTimeOffset.UtcNow);

        var resolvedOutDir = Path.GetFullPath(options.OutDir);
        if (File.Exists(resolvedOutDir))
        {
            throw new InvalidOperationException("Output path is an existing file.");
        }

        // Fail-closed Release signing validation BEFORE touching toolchain, lock, or workspace.
        var releaseSigning = ResolveReleaseSigningConfig(signingMode);

        var repoRoot = Path.GetFullPath(options.RepoRoot);
        var gameProjectDir = Path.Combine(repoRoot, "src", "Pal.Game");
        var exportPresetsPath = Path.Combine(gameProjectDir, "export_presets.cfg");
        var androidTempDir = Path.Combine(gameProjectDir, "android");
        var androidBuildDir = Path.Combine(androidTempDir, "build");
        var extractCsproj = Path.Combine(repoRoot, "tools", "Pal.Extract", "Pal.Extract.csproj");
        var ephemeralSlnPath = Path.Combine(gameProjectDir, "Pal.Game.sln");

        if (!File.Exists(exportPresetsPath))
        {
            throw new InvalidOperationException(
                "Required Godot export preset file src/Pal.Game/export_presets.cfg does not exist.");
        }

        // Step 1: Pre-flight Android toolchain verification (JDK 17, Android SDK 36, Godot 4.7.2.stable.mono Android templates).
        logger.LogInformation("Android package step 1/6: verifying Android toolchain via android-doctor");
        var pathRedactor = LogPathRedactor.CreateFromEnvironment(repoRoot);
        Func<string, string> sanitize = text => SanitizeDiagnostics(text, pathRedactor, releaseSigning);
        var toolchainReport = await AndroidToolchain.EnsureReadyAsync(
            new AndroidToolchainProbeOptions(
                JdkHome: options.JdkHome,
                AndroidSdkRoot: options.AndroidSdkRoot,
                TemplatesDir: options.TemplatesDir,
                WorkingDirectory: repoRoot),
            pathRedactor,
            cancellationToken).ConfigureAwait(false);

        var templatesDir = toolchainReport.TemplatesDir
            ?? throw new InvalidOperationException("Verified Android toolchain report is missing TemplatesDir.");
        var jdkHome = toolchainReport.JdkHome
            ?? throw new InvalidOperationException("Verified Android toolchain report is missing JdkHome.");
        var androidSdkRoot = toolchainReport.AndroidSdkRoot
            ?? throw new InvalidOperationException("Verified Android toolchain report is missing AndroidSdkRoot.");

        var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(
            options.GodotPath,
            repoRoot,
            cancellationToken).ConfigureAwait(false);
        var isoEnv = PalUserIsolation.GetIsolatedUserEnv(
            repoRoot,
            godotExe,
            linkExportTemplates: true,
            explicitExportTemplatesDir: templatesDir);

        string? stagingBase = null;
        var createdEphemeralSln = false;

        try
        {
            if (!options.EmbedAssets)
            {
                logger.LogInformation("Android package step 2/6: running mandatory Release resource-loading compile lint");
                await LintCommandModule.RunResourceLintAsync(repoRoot, "Release", cancellationToken, effectiveIo).ConfigureAwait(false);
            }

            var apkFileName = options.EmbedAssets
                ? $"godot-pal-{resolvedVersion}-android-arm64-local-embedded.apk"
                : $"godot-pal-{resolvedVersion}-android-arm64-engine.apk";
            stagingBase = Path.Combine(Path.GetTempPath(), $"pal-android-stage-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingBase);
            var stagedApkPath = Path.Combine(stagingBase, apkFileName);
            var stagedManifestPath = Path.Combine(stagingBase, "apk-manifest.txt");

            using var engineLock = PalLockManager.AcquireEngineLock(repoRoot, "package-android");
            EmbeddedAssetsGuard? embeddedGuard = null;
            byte[]? preOverrideExportPresetsBytes = null;
            var exportPresetsOverridden = false;
            var unpackedAndroidBuildDir = false;

            try
            {
                if (options.EmbedAssets)
                {
                    logger.LogInformation("Android embedded package: entering atomic embedded-assets guard inside engine lock");
                    embeddedGuard = EmbeddedAssetsGuard.Enter(repoRoot, AndroidPresetName);

                    logger.LogInformation("Android package step 2/6: running mandatory Release resource-loading compile lint");
                    await LintCommandModule.RunResourceLintAsync(repoRoot, "Release", cancellationToken, effectiveIo).ConfigureAwait(false);
                }
                else
                {
                    EmbeddedAssetsGuard.AssertExportPresetsClean(repoRoot, exportPresetsPath, "package android");
                }

                // Step 3: Snapshot export_presets.cfg, inject transient version overrides, and unpack android_source.zip.
                // Release signing credentials are NEVER written into export_presets.cfg; they are passed exclusively via env vars.
                logger.LogInformation(
                    "Android package step 3/6: preparing temporary Gradle build source and preset overrides (Version={Version}, VersionCode={VersionCode}, Signing={Signing}, EmbedAssets={EmbedAssets})",
                    resolvedVersion,
                    resolvedVersionCode,
                    signingMode,
                    options.EmbedAssets);

                preOverrideExportPresetsBytes = File.ReadAllBytes(exportPresetsPath);
                var patchedPresetsBytes = PatchAndroidPresetOptionsBytes(
                    preOverrideExportPresetsBytes,
                    resolvedVersion,
                    resolvedVersionCode);
                PackagingHelper.WriteBytesAtomically(exportPresetsPath, patchedPresetsBytes);
                exportPresetsOverridden = true;

                UnpackAndroidBuildTemplate(templatesDir, androidTempDir, androidBuildDir);
                unpackedAndroidBuildDir = true;

                // Step 4: Godot headless import warmup + Release build of Pal.Extract.
                logger.LogInformation("Android package step 4/6: running Godot headless import and building Pal.Extract (Release)");
                var exportEnv = BuildAndroidExportEnv(isoEnv, jdkHome, androidSdkRoot, releaseSigning);
                await EnsureWindowsAdbServerWarmAsync(androidSdkRoot, logger, cancellationToken).ConfigureAwait(false);

                var importRes = await PackagingHelper.RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, "--editor", "--import"],
                    repoRoot,
                    options.TimeoutSeconds,
                    exportEnv,
                    cancellationToken,
                    sanitize).ConfigureAwait(false);
                if (importRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"Godot import failed (exit {importRes.ExitCode}):\n{sanitize(importRes.StdOut)}\n{sanitize(importRes.StdErr)}");
                }

                var buildTimeout = Math.Min(options.TimeoutSeconds, 300);
                var extractBuildRes = await PackagingHelper.RunCaptureWithTimeoutAsync(
                    "dotnet",
                    ["build", extractCsproj, "-c", "Release", "--disable-build-servers", "--nologo", "--verbosity", "quiet"],
                    repoRoot,
                    buildTimeout,
                    environmentOverrides: null,
                    cancellationToken,
                    sanitize).ConfigureAwait(false);
                if (extractBuildRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"dotnet build Pal.Extract.csproj (Release) failed (exit {extractBuildRes.ExitCode}):\n{sanitize(extractBuildRes.StdOut)}\n{sanitize(extractBuildRes.StdErr)}");
                }

                // Step 5: Export Android APK (--export-debug for debug signing, --export-release for release signing).
                if (!File.Exists(ephemeralSlnPath))
                {
                    Directory.CreateDirectory(gameProjectDir);
                    File.WriteAllText(ephemeralSlnPath, PackagingHelper.EphemeralSlnContent + "\n", PackagingHelper.Utf8NoBom);
                    createdEphemeralSln = true;
                }

                var exportFlag = signingMode == AndroidSigningMode.Release ? "--export-release" : "--export-debug";
                logger.LogInformation(
                    "Android package step 5/6: exporting Android APK via Godot {ExportFlag} (ApkFileName={ApkFileName})",
                    exportFlag,
                    apkFileName);

                var exportRes = await PackagingHelper.RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, exportFlag, AndroidPresetName, stagedApkPath],
                    repoRoot,
                    options.TimeoutSeconds,
                    exportEnv,
                    cancellationToken,
                    sanitize).ConfigureAwait(false);

                var exportRawCombined = exportRes.StdOut + "\n" + exportRes.StdErr;
                if (exportRes.ExitCode != 0 || PackagingHelper.HasFatalExportErrors(exportRawCombined))
                {
                    var sanitizedCombined = sanitize(PackagingHelper.StripAnsiEscapes(exportRawCombined));
                    throw new InvalidOperationException(
                        $"Godot headless Android export failed (exit {exportRes.ExitCode}):\n{sanitizedCombined}");
                }

                if (!File.Exists(stagedApkPath))
                {
                    throw new InvalidOperationException(
                        $"Godot headless Android export completed without producing expected APK '{apkFileName}'.");
                }
            }
            finally
            {
                var restoreErrors = new List<Exception>();

                if (exportPresetsOverridden && preOverrideExportPresetsBytes is not null)
                {
                    try
                    {
                        PackagingHelper.WriteBytesAtomically(exportPresetsPath, preOverrideExportPresetsBytes);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogWarning(ex, "Failed to restore pre-override src/Pal.Game/export_presets.cfg.");
                        restoreErrors.Add(new IOException("Failed to restore pre-override src/Pal.Game/export_presets.cfg.", ex));
                    }
                }

                if (unpackedAndroidBuildDir && Directory.Exists(androidTempDir))
                {
                    try
                    {
                        Directory.Delete(androidTempDir, recursive: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogWarning(ex, "Failed to delete temporary src/Pal.Game/android directory.");
                    }
                }

                try
                {
                    embeddedGuard?.Dispose();
                }
                catch (Exception ex)
                {
                    restoreErrors.Add(ex);
                }

                if (createdEphemeralSln && File.Exists(ephemeralSlnPath))
                {
                    try { File.Delete(ephemeralSlnPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    createdEphemeralSln = false;
                }

                if (restoreErrors.Count > 0)
                {
                    throw new AggregateException("AndroidPackager failed to cleanly restore workspace state.", restoreErrors);
                }
            }

            // Step 6: Pure .NET ApkPackageAuditor + SHA256SUMS.txt + redacted apk-manifest.txt.
            logger.LogInformation("Android package step 6/6: running pure-.NET APK audit and computing SHA256SUMS.txt");
            var extractDll = Path.Combine(repoRoot, "tools", "Pal.Extract", "bin", "Release", "net10.0", "Pal.Extract.dll");
            if (!File.Exists(extractDll))
            {
                throw new InvalidOperationException("Expected built Pal.Extract.dll not found under tools/Pal.Extract/bin/Release/net10.0.");
            }

            var auditMode = options.EmbedAssets ? "embedded" : "shell";
            var auditRes = await PackagingHelper.RunCaptureWithTimeoutAsync(
                "dotnet",
                [
                    "exec", extractDll,
                    "audit-apk",
                    "--apk", stagedApkPath,
                    "--mode", auditMode,
                    "--manifest-out", stagedManifestPath,
                ],
                repoRoot,
                timeoutSeconds: 120,
                environmentOverrides: null,
                cancellationToken,
                sanitize).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(auditRes.StdOut))
            {
                effectiveIo.StdOut.WriteLine(auditRes.StdOut.TrimEnd());
            }

            if (auditRes.ExitCode != 0)
            {
                var auditLabel = options.EmbedAssets ? "Embedded APK integrity audit" : "Zero-copyright shell APK audit";
                throw new InvalidOperationException(
                    $"{auditLabel} failed (exit {auditRes.ExitCode}):\n{sanitize(auditRes.StdErr)}");
            }

            Directory.CreateDirectory(resolvedOutDir);
            var finalApkPath = Path.Combine(resolvedOutDir, apkFileName);
            var finalManifestPath = Path.Combine(resolvedOutDir, "apk-manifest.txt");
            var finalShaPath = Path.Combine(resolvedOutDir, "SHA256SUMS.txt");

            File.Copy(stagedApkPath, finalApkPath, overwrite: true);
            File.Copy(stagedManifestPath, finalManifestPath, overwrite: true);

            var apkSha256 = await PackagingHelper.ComputeSha256LowerHexAsync(finalApkPath, cancellationToken).ConfigureAwait(false);
            File.WriteAllText(finalShaPath, $"{apkSha256}  {apkFileName}\n", PackagingHelper.Utf8NoBom);
            effectiveIo.StdOut.WriteLine($"SHA256 ({apkFileName}): {apkSha256}");

            if (options.EmbedAssets)
            {
                logger.LogWarning("PRIVATE LOCAL BUILD ONLY — DO NOT DISTRIBUTE: ApkFileName={ApkFileName}", apkFileName);
                effectiveIo.StdOut.WriteLine("WARNING: PRIVATE LOCAL BUILD ONLY — DO NOT DISTRIBUTE (contains embedded derived game assets; 仅限本地自用，严禁上传或分发).");
                effectiveIo.StdOut.WriteLine($"PASS package android --embed-assets: {apkFileName} (versionCode={resolvedVersionCode}, signing={signingMode.ToString().ToLowerInvariant()})");
            }
            else
            {
                effectiveIo.StdOut.WriteLine($"PASS package android: {apkFileName} (versionCode={resolvedVersionCode}, signing={signingMode.ToString().ToLowerInvariant()})");
            }
        }
        finally
        {
            if (createdEphemeralSln && File.Exists(ephemeralSlnPath))
            {
                try { File.Delete(ephemeralSlnPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            if (!string.IsNullOrWhiteSpace(stagingBase) && Directory.Exists(stagingBase))
            {
                try { Directory.Delete(stagingBase, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal static byte[] PatchAndroidPresetOptionsBytes(
        byte[] originalBytes,
        string versionName,
        int versionCode)
    {
        var text = PackagingHelper.Utf8NoBom.GetString(originalBytes);
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n').ToList();

        string? androidPresetIndex = null;
        string? currentPresetIndex = null;

        for (var i = 0; i < lines.Count; i++)
        {
            var headerMatch = PresetHeaderRegex().Match(lines[i]);
            if (headerMatch.Success)
            {
                currentPresetIndex = headerMatch.Groups[1].Value;
                continue;
            }

            if (lines[i].StartsWith('['))
            {
                currentPresetIndex = null;
                continue;
            }

            if (currentPresetIndex is not null)
            {
                var nameMatch = PresetNameRegex().Match(lines[i]);
                if (nameMatch.Success && string.Equals(nameMatch.Groups[1].Value, AndroidPresetName, StringComparison.Ordinal))
                {
                    androidPresetIndex = currentPresetIndex;
                    break;
                }
            }
        }

        if (androidPresetIndex is null)
        {
            throw new InvalidOperationException(
                $"Export preset '{AndroidPresetName}' was not found in src/Pal.Game/export_presets.cfg.");
        }

        var optionsStart = -1;
        var optionsEnd = lines.Count;
        for (var i = 0; i < lines.Count; i++)
        {
            var optMatch = PresetOptionsHeaderRegex().Match(lines[i]);
            if (optMatch.Success && string.Equals(optMatch.Groups[1].Value, androidPresetIndex, StringComparison.Ordinal))
            {
                optionsStart = i + 1;
                for (var j = optionsStart; j < lines.Count; j++)
                {
                    if (lines[j].StartsWith('['))
                    {
                        optionsEnd = j;
                        break;
                    }
                }

                break;
            }
        }

        if (optionsStart < 0)
        {
            throw new InvalidOperationException(
                $"Export preset options section '[preset.{androidPresetIndex}.options]' was not found in src/Pal.Game/export_presets.cfg.");
        }

        var updates = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version/code"] = versionCode.ToString(CultureInfo.InvariantCulture),
            ["version/name"] = $"\"{EscapeGodotConfigString(versionName)}\"",
        };

        var applied = new HashSet<string>(StringComparer.Ordinal);
        for (var i = optionsStart; i < optionsEnd; i++)
        {
            var eqIdx = lines[i].IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = lines[i][..eqIdx].Trim();
            if (updates.TryGetValue(key, out var newValue))
            {
                lines[i] = $"{key}={newValue}";
                applied.Add(key);
            }
        }

        var insertAt = optionsEnd;
        while (insertAt > optionsStart && string.IsNullOrWhiteSpace(lines[insertAt - 1]))
        {
            insertAt--;
        }

        foreach (var (key, value) in updates)
        {
            if (!applied.Contains(key))
            {
                lines.Insert(insertAt++, $"{key}={value}");
            }
        }

        return PackagingHelper.Utf8NoBom.GetBytes(string.Join(lineEnding, lines));
    }

    private static string EscapeGodotConfigString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    public static void UnpackAndroidBuildTemplate(string templatesDir, string androidTempDir, string androidBuildDir)
    {
        var sourceZipPath = Path.Combine(templatesDir, "android_source.zip");
        if (!File.Exists(sourceZipPath))
        {
            throw new InvalidOperationException(
                $"Godot Android Gradle build template 'android_source.zip' was not found under verified templates directory. Run `make godot-install-templates`.");
        }

        if (Directory.Exists(androidTempDir))
        {
            Directory.Delete(androidTempDir, recursive: true);
        }

        Directory.CreateDirectory(androidBuildDir);
        ZipFile.ExtractToDirectory(sourceZipPath, androidBuildDir, overwriteFiles: true);

        var versionFilePath = Path.Combine(templatesDir, "version.txt");
        var templateVersion = File.Exists(versionFilePath)
            ? File.ReadAllText(versionFilePath, PackagingHelper.Utf8NoBom).Trim()
            : string.Empty;
        if (string.IsNullOrWhiteSpace(templateVersion))
        {
            templateVersion = GodotToolchain.PinnedTemplateVersionDirName;
        }

        File.WriteAllText(
            Path.Combine(androidTempDir, ".build_version"),
            templateVersion,
            PackagingHelper.Utf8NoBom);

        // Disable the Gradle daemon for headless exports so background Java daemons
        // cannot inherit redirected stdout/stderr pipes on Windows and hang WaitForExit.
        var gradlePropsPath = Path.Combine(androidBuildDir, "gradle.properties");
        var existingGradleProps = File.Exists(gradlePropsPath)
            ? File.ReadAllText(gradlePropsPath, PackagingHelper.Utf8NoBom)
            : string.Empty;
        if (!existingGradleProps.Contains("org.gradle.daemon=", StringComparison.Ordinal))
        {
            var prefix = existingGradleProps.Length > 0 && !existingGradleProps.EndsWith('\n') ? "\n" : string.Empty;
            File.WriteAllText(
                gradlePropsPath,
                existingGradleProps + prefix + "org.gradle.daemon=false\n",
                PackagingHelper.Utf8NoBom);
        }

        if (!OperatingSystem.IsWindows())
        {
            var gradlewPath = Path.Combine(androidBuildDir, "gradlew");
            if (File.Exists(gradlewPath))
            {
                File.SetUnixFileMode(
                    gradlewPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
    }

    /// <summary>
    /// On Windows, Godot's headless Android export plugin polls <c>adb devices</c> from a background
    /// thread; if no adb daemon is running yet, <c>adb</c> forks a daemon that inherits Godot's
    /// redirected stdout/stderr pipe handles and deadlocks Godot shutdown. Starting <c>adb</c>
    /// up front with unredirected stdio keeps the daemon outside Godot's pipe tree.
    /// </summary>
    private static async Task EnsureWindowsAdbServerWarmAsync(
        string androidSdkRoot,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var adbPath = Path.Combine(androidSdkRoot, "platform-tools", "adb.exe");
        if (!File.Exists(adbPath))
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adbPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
            };
            psi.ArgumentList.Add("start-server");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { proc.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
                logger.LogWarning("Best-effort Windows adb start-server warmup timed out after 15s; continuing.");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            logger.LogWarning(ex, "Best-effort Windows adb start-server warmup failed; continuing.");
        }
    }

    public static Dictionary<string, string?> BuildAndroidExportEnv(
        IReadOnlyDictionary<string, string> isoEnv,
        string jdkHome,
        string androidSdkRoot,
        AndroidReleaseSigningConfig? releaseSigning)
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (k, v) in isoEnv)
        {
            env[k] = v;
        }

        var jdkBinDir = Path.Combine(jdkHome, "bin");
        var existingPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        env["PATH"] = string.IsNullOrWhiteSpace(existingPath)
            ? jdkBinDir
            : jdkBinDir + Path.PathSeparator + existingPath;

        env["JAVA_HOME"] = jdkHome;
        env["ANDROID_HOME"] = androidSdkRoot;
        env["ANDROID_SDK_ROOT"] = androidSdkRoot;
        env["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        env["UseSharedCompilation"] = "false";

        if (releaseSigning is not null)
        {
            env["GODOT_ANDROID_KEYSTORE_RELEASE_PATH"] = releaseSigning.KeystorePath;
            env["GODOT_ANDROID_KEYSTORE_RELEASE_USER"] = releaseSigning.KeystoreUser;
            env["GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD"] = releaseSigning.KeystorePassword;
        }

        return env;
    }

    public static string SanitizeDiagnostics(
        string text,
        LogPathRedactor pathRedactor,
        AndroidReleaseSigningConfig? releaseSigning)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var sanitized = text;
        if (releaseSigning is not null)
        {
            if (!string.IsNullOrEmpty(releaseSigning.KeystorePassword))
            {
                sanitized = sanitized.Replace(releaseSigning.KeystorePassword, "<redacted>", StringComparison.Ordinal);
            }

            if (!string.IsNullOrEmpty(releaseSigning.KeystorePath))
            {
                sanitized = sanitized.Replace(releaseSigning.KeystorePath, "<redacted-keystore>", StringComparison.OrdinalIgnoreCase);
                var forwardSlashPath = releaseSigning.KeystorePath.Replace('\\', '/');
                if (!string.Equals(forwardSlashPath, releaseSigning.KeystorePath, StringComparison.Ordinal))
                {
                    sanitized = sanitized.Replace(forwardSlashPath, "<redacted-keystore>", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        return pathRedactor.RedactText(sanitized);
    }
}
