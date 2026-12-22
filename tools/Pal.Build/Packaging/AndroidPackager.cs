using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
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
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"^\s*(ERROR:|Unhandled exception)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ExportErrorRegex();

    [GeneratedRegex(@"^\[preset\.(\d+)\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetHeaderRegex();

    [GeneratedRegex(@"^\[preset\.(\d+)\.options\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetOptionsHeaderRegex();

    [GeneratedRegex(@"^name=""([^""]*)""\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetNameRegex();

    private const string EphemeralSlnContent = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        # Visual Studio Version 17
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Pal.Game", "Pal.Game.csproj", "{A9DDA4B9-98B1-438F-A942-1779F3663AA6}"
        EndProject
        Global
        	GlobalSection(SolutionConfigurationPlatforms) = preSolution
        		Debug|Any CPU = Debug|Any CPU
        		ExportDebug|Any CPU = ExportDebug|Any CPU
        		ExportRelease|Any CPU = ExportRelease|Any CPU
        		Release|Any CPU = Release|Any CPU
        	EndGlobalSection
        	GlobalSection(ProjectConfigurationPlatforms) = postSolution
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Debug|Any CPU.Build.0 = Debug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportDebug|Any CPU.ActiveCfg = ExportDebug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportDebug|Any CPU.Build.0 = ExportDebug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportRelease|Any CPU.ActiveCfg = ExportRelease|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportRelease|Any CPU.Build.0 = ExportRelease|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Release|Any CPU.ActiveCfg = Release|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Release|Any CPU.Build.0 = Release|Any CPU
        	EndGlobalSection
        EndGlobal
        """;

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

                // Step 3: Snapshot export_presets.cfg, inject transient version/signing overrides, and unpack android_source.zip.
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
                    resolvedVersionCode,
                    releaseSigning);
                WriteBytesAtomically(exportPresetsPath, patchedPresetsBytes);
                exportPresetsOverridden = true;

                UnpackAndroidBuildTemplate(templatesDir, androidTempDir, androidBuildDir);
                unpackedAndroidBuildDir = true;

                // Step 4: Godot headless import warmup + Release build of Pal.Extract.
                logger.LogInformation("Android package step 4/6: running Godot headless import and building Pal.Extract (Release)");
                var exportEnv = BuildAndroidExportEnv(isoEnv, jdkHome, androidSdkRoot, releaseSigning);

                var importRes = await RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, "--editor", "--import"],
                    repoRoot,
                    options.TimeoutSeconds,
                    exportEnv,
                    cancellationToken).ConfigureAwait(false);
                if (importRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"Godot import failed (exit {importRes.ExitCode}):\n{SanitizeSecrets(importRes.StdOut, releaseSigning)}\n{SanitizeSecrets(importRes.StdErr, releaseSigning)}");
                }

                var buildTimeout = Math.Min(options.TimeoutSeconds, 300);
                var extractBuildRes = await RunCaptureWithTimeoutAsync(
                    "dotnet",
                    ["build", extractCsproj, "-c", "Release", "--disable-build-servers", "--nologo", "--verbosity", "quiet"],
                    repoRoot,
                    buildTimeout,
                    environmentOverrides: null,
                    cancellationToken).ConfigureAwait(false);
                if (extractBuildRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"dotnet build Pal.Extract.csproj (Release) failed (exit {extractBuildRes.ExitCode}):\n{extractBuildRes.StdOut}\n{extractBuildRes.StdErr}");
                }

                // Step 5: Export Android APK (--export-debug for debug signing, --export-release for release signing).
                if (!File.Exists(ephemeralSlnPath))
                {
                    Directory.CreateDirectory(gameProjectDir);
                    File.WriteAllText(ephemeralSlnPath, EphemeralSlnContent + "\n", Utf8NoBom);
                    createdEphemeralSln = true;
                }

                var exportFlag = signingMode == AndroidSigningMode.Release ? "--export-release" : "--export-debug";
                logger.LogInformation(
                    "Android package step 5/6: exporting Android APK via Godot {ExportFlag} (ApkFileName={ApkFileName})",
                    exportFlag,
                    apkFileName);

                var exportRes = await RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, exportFlag, AndroidPresetName, stagedApkPath],
                    repoRoot,
                    options.TimeoutSeconds,
                    exportEnv,
                    cancellationToken).ConfigureAwait(false);

                var exportCombined = SanitizeSecrets(
                    AnsiEscapeRegex().Replace(exportRes.StdOut + "\n" + exportRes.StdErr, string.Empty),
                    releaseSigning);
                if (exportRes.ExitCode != 0 || ExportErrorRegex().IsMatch(exportCombined))
                {
                    throw new InvalidOperationException(
                        $"Godot headless Android export failed (exit {exportRes.ExitCode}):\n{exportCombined}");
                }

                if (!File.Exists(stagedApkPath))
                {
                    throw new InvalidOperationException(
                        $"Godot headless Android export completed without producing expected APK '{apkFileName}'.");
                }
            }
            finally
            {
                if (exportPresetsOverridden && preOverrideExportPresetsBytes is not null)
                {
                    try
                    {
                        WriteBytesAtomically(exportPresetsPath, preOverrideExportPresetsBytes);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogWarning(ex, "Failed to restore pre-override src/Pal.Game/export_presets.cfg.");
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

                embeddedGuard?.Dispose();

                if (createdEphemeralSln && File.Exists(ephemeralSlnPath))
                {
                    try { File.Delete(ephemeralSlnPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    createdEphemeralSln = false;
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
            var auditRes = await RunCaptureWithTimeoutAsync(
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
                cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(auditRes.StdOut))
            {
                effectiveIo.StdOut.WriteLine(auditRes.StdOut.TrimEnd());
            }

            if (auditRes.ExitCode != 0)
            {
                var auditLabel = options.EmbedAssets ? "Embedded APK integrity audit" : "Zero-copyright shell APK audit";
                throw new InvalidOperationException(
                    $"{auditLabel} failed (exit {auditRes.ExitCode}):\n{auditRes.StdErr}");
            }

            Directory.CreateDirectory(resolvedOutDir);
            var finalApkPath = Path.Combine(resolvedOutDir, apkFileName);
            var finalManifestPath = Path.Combine(resolvedOutDir, "apk-manifest.txt");
            var finalShaPath = Path.Combine(resolvedOutDir, "SHA256SUMS.txt");

            File.Copy(stagedApkPath, finalApkPath, overwrite: true);
            File.Copy(stagedManifestPath, finalManifestPath, overwrite: true);

            var apkSha256 = await ComputeSha256LowerHexAsync(finalApkPath, cancellationToken).ConfigureAwait(false);
            File.WriteAllText(finalShaPath, $"{apkSha256}  {apkFileName}\n", Utf8NoBom);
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
        int versionCode,
        AndroidReleaseSigningConfig? releaseSigning)
    {
        var text = Utf8NoBom.GetString(originalBytes);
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

        if (releaseSigning is not null)
        {
            updates["keystore/release"] = $"\"{EscapeGodotConfigString(releaseSigning.KeystorePath.Replace('\\', '/'))}\"";
            updates["keystore/release_user"] = $"\"{EscapeGodotConfigString(releaseSigning.KeystoreUser)}\"";
            updates["keystore/release_password"] = $"\"{EscapeGodotConfigString(releaseSigning.KeystorePassword)}\"";
        }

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

        return Utf8NoBom.GetBytes(string.Join(lineEnding, lines));
    }

    private static string EscapeGodotConfigString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static void UnpackAndroidBuildTemplate(string templatesDir, string androidTempDir, string androidBuildDir)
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

    private static Dictionary<string, string?> BuildAndroidExportEnv(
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

    private static string SanitizeSecrets(string text, AndroidReleaseSigningConfig? releaseSigning)
    {
        if (string.IsNullOrEmpty(text) || releaseSigning is null || string.IsNullOrEmpty(releaseSigning.KeystorePassword))
        {
            return text;
        }

        return text.Replace(releaseSigning.KeystorePassword, "<redacted>", StringComparison.Ordinal);
    }

    private static void WriteBytesAtomically(string targetPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(targetPath) ?? ".";
        var tmpPath = Path.Combine(dir, $".{Path.GetFileName(targetPath)}.tmp.{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(tmpPath, bytes);
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task<string> ComputeSha256LowerHexAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<CapturedProcessResult> RunCaptureWithTimeoutAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        int timeoutSeconds,
        IReadOnlyDictionary<string, string?>? environmentOverrides,
        CancellationToken cancellationToken)
    {
        var resolved = ProcessRunner.ResolveExecutableOnPath(executable);
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };

        var ext = Path.GetExtension(resolved);
        if (OperatingSystem.IsWindows() &&
            (string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase)))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(resolved);
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }
        else
        {
            psi.FileName = resolved;
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }

        if (environmentOverrides is not null)
        {
            foreach (var (key, value) in environmentOverrides)
            {
                if (value is null)
                {
                    psi.Environment.Remove(key);
                }
                else
                {
                    psi.Environment[key] = value;
                }
            }
        }

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{Path.GetFileName(executable)}'.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            try { process.WaitForExit(5000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            var partialOut = stdoutTask.Wait(2000) ? stdoutTask.Result : "<stdout unavailable>";
            var partialErr = stderrTask.Wait(2000) ? stderrTask.Result : "<stderr unavailable>";
            throw new TimeoutException(
                $"Process '{Path.GetFileName(executable)}' timed out after {timeoutSeconds} seconds (process tree killed).\nPartial stdout:\n{partialOut}\nPartial stderr:\n{partialErr}");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new CapturedProcessResult(process.ExitCode, stdout, stderr);
    }
}
