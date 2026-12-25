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

    [GeneratedRegex(@"^\uFEFF?\s*\[([^\]]+)\]\s*(?:;.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SectionHeaderRegex();

    [GeneratedRegex(@"^preset\.[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetSectionRegex();

    [GeneratedRegex("""^[^=]*=\s*(?<value>"(?:\\.|[^"\\])*"|[^";\s]+)\s*(?<comment>;[^\r\n]*)?\s*$""", RegexOptions.CultureInvariant)]
    private static partial Regex PresetScalarRegex();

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
        var isoEnv = await PalUserIsolation.GetIsolatedUserEnvWithTemplatesAsync(
            repoRoot, godotExe, templatesDir, cancellationToken).ConfigureAwait(false);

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
            Exception? primary = null;

            try
            {
                if (options.EmbedAssets)
                {
                    logger.LogInformation("Android embedded package: entering atomic embedded-assets guard inside engine lock");
                    embeddedGuard = await EmbeddedAssetsGuard.EnterAsync(repoRoot, AndroidPresetName, logger, cancellationToken).ConfigureAwait(false);

                    logger.LogInformation("Android package step 2/6: running mandatory Release resource-loading compile lint");
                    await LintCommandModule.RunResourceLintAsync(repoRoot, "Release", cancellationToken, effectiveIo).ConfigureAwait(false);
                }
                else
                {
                    await EmbeddedAssetsGuard.AssertExportPresetsCleanAsync(
                        repoRoot, exportPresetsPath, cancellationToken, "package android").ConfigureAwait(false);
                }

                // Step 3: Snapshot export_presets.cfg, disable device discovery and override versions temporarily, and unpack android_source.zip.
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

                var importRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, "--editor", "--import"],
                    repoRoot,
                    options.TimeoutSeconds,
                    exportEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);
                if (importRes.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"Godot import failed (exit {importRes.ExitCode}):\n{sanitize(importRes.StdOut)}\n{sanitize(importRes.StdErr)}");
                }

                var buildTimeout = Math.Min(options.TimeoutSeconds, 300);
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

                var exportRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
                    godotExe,
                    ["--headless", "--path", gameProjectDir, exportFlag, AndroidPresetName, stagedApkPath],
                    repoRoot,
                    options.TimeoutSeconds,
                    exportEnv,
                    cancellationToken,
                    sanitize, killTreeOnTimeout: true).ConfigureAwait(false);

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
            catch (Exception error)
            {
                primary = error;
                throw;
            }
            finally
            {
                PackagingHelper.RestoreWorkspace(primary, RestoreAndroidWorkspace, logger);
            }

            void RestoreAndroidWorkspace()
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
                        const string message = "Failed to restore pre-override src/Pal.Game/export_presets.cfg.";
                        if (primary is null)
                        {
                            PackagingHelper.WarnRestoreFailure(logger, message);
                        }

                        restoreErrors.Add(new IOException(message, ex));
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
                        PackagingHelper.WarnRestoreFailure(logger, "Failed to delete temporary src/Pal.Game/android directory.");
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
            var auditRes = await ProcessRunner.RunCaptureWithTimeoutAsync(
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
                sanitize, killTreeOnTimeout: true).ConfigureAwait(false);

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

    private static IEnumerable<(string Name, int Start, int End)> PresetSections(IReadOnlyList<string> lines)
    {
        string? section = null;
        var start = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var header = SectionHeaderRegex().Match(lines[i]);
            if (!header.Success) continue;
            if (section is not null) yield return (section, start, i);
            section = header.Groups[1].Value.Trim();
            start = i + 1;
        }
        if (section is not null) yield return (section, start, lines.Count);
    }

    // Godot 4.7 accepts both the platform mapping and legacy flags. A false flag does not
    // revoke a mapping, and another Android preset can enable discovery during either launch.
    private static string DisableAndroidDeviceDiscovery(
        List<string> lines, IEnumerable<(string Name, int Start, int End)> sections)
    {
        const string androidPlatform = "Android";
        string? target = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, first, end) in sections)
        {
            if (name == "runnable_presets")
            {
                for (var i = first; i < end; i++)
                {
                    if (PresetKey(lines[i]) != androidPlatform) continue;
                    var comment = PresetScalar(lines[i]).Groups["comment"];
                    lines[i] = comment.Success ? lines[i][comment.Index..] : string.Empty;
                }
                continue;
            }

            if (!PresetSectionRegex().IsMatch(name)) continue;
            if (!seen.Add(name)) throw AmbiguousPreset();
            string? presetName = null;
            string? platform = null;
            for (var i = first; i < end; i++)
            {
                switch (PresetKey(lines[i]))
                {
                    case "name":
                        if (presetName is not null) throw AmbiguousPreset();
                        presetName = PresetScalar(lines[i]).Groups["value"].Value;
                        break;
                    case "platform":
                        if (platform is not null) throw AmbiguousPreset();
                        platform = PresetScalar(lines[i]).Groups["value"].Value;
                        break;
                }
            }

            var isAndroid = platform == $"\"{androidPlatform}\"";
            if (presetName == $"\"{AndroidPresetName}\"")
            {
                if (target is not null || !isAndroid) throw AmbiguousPreset();
                target = name;
            }
            if (!isAndroid) continue;
            for (var i = first; i < end; i++)
            {
                if (PresetKey(lines[i]) == "runnable") lines[i] = ReplacePresetValue(lines[i], "false");
            }
        }

        return target ?? throw new InvalidOperationException(
            $"Export preset '{AndroidPresetName}' was not found in src/Pal.Game/export_presets.cfg.");
    }

    internal static byte[] PatchAndroidPresetOptionsBytes(
        byte[] originalBytes,
        string versionName,
        int versionCode)
    {
        var text = PackagingHelper.Utf8NoBom.GetString(originalBytes);
        // Keep each line's terminator with it, including mixed LF/CRLF and an unterminated last line.
        var lines = Regex.Split(text, @"(?<=\n)").ToList();
        var sections = PresetSections(lines).ToArray();
        var target = DisableAndroidDeviceDiscovery(lines, sections);
        var options = sections.Where(s => s.Name == target + ".options").ToArray();
        if (options.Length == 0)
        {
            throw new InvalidOperationException(
                $"Export preset options section '[{target}.options]' was not found in src/Pal.Game/export_presets.cfg.");
        }
        if (options.Length > 1) throw AmbiguousPreset();

        var updates = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version/code"] = versionCode.ToString(CultureInfo.InvariantCulture),
            ["version/name"] = $"\"{EscapeGodotConfigString(versionName)}\"",
        };
        var (_, optionsStart, optionsEnd) = options[0];
        var applied = new HashSet<string>(StringComparer.Ordinal);
        for (var i = optionsStart; i < optionsEnd; i++)
        {
            var key = PresetKey(lines[i]);
            if (updates.TryGetValue(key, out var newValue))
            {
                lines[i] = ReplacePresetValue(lines[i], newValue);
                applied.Add(key);
            }
        }

        var insertAt = optionsEnd;
        while (insertAt > optionsStart && string.IsNullOrWhiteSpace(lines[insertAt - 1])) insertAt--;
        var newline = lines[optionsStart - 1].EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        foreach (var (key, value) in updates)
        {
            if (applied.Contains(key)) continue;
            var entry = $"{key}={value}";
            lines.Insert(insertAt, lines[insertAt - 1].EndsWith('\n') ? entry + newline : newline + entry);
            insertAt++;
        }

        return PackagingHelper.Utf8NoBom.GetBytes(string.Concat(lines));
    }

    private static string PresetKey(string line)
    {
        var equals = line.IndexOf('=');
        if (equals < 1) return string.Empty;
        var key = line[..equals].Trim();
        return key.Length >= 2 && key[0] == '"' && key[^1] == '"' ? key[1..^1] : key;
    }

    private static Match PresetScalar(string line)
    {
        var match = PresetScalarRegex().Match(line);
        return match.Success ? match : throw AmbiguousPreset();
    }

    private static string ReplacePresetValue(string line, string replacement)
    {
        var value = PresetScalar(line).Groups["value"];
        return line[..value.Index] + replacement + line[(value.Index + value.Length)..];
    }

    private static InvalidOperationException AmbiguousPreset() => new(
        "Cannot safely identify Android export preset settings in src/Pal.Game/export_presets.cfg.");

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
