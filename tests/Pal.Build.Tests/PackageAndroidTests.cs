using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pal.Build.Assets;
using Pal.Build.Packaging;
using Pal.Build.Tests.Fixtures;
using Pal.Core.Logging;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class PackageAndroidTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const string PinnedVersion = "4.7.2.stable.mono.official.ed1daf0bf";
    private const string PinnedTemplateVersion = "4.7.2.stable.mono";

    [Fact]
    public void ComputeDefaultVersionCode_IsPositiveAndMonotonicWithUtcTime()
    {
        var t1 = new DateTimeOffset(2026, 4, 17, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(1);
        var t3 = t1.AddMinutes(10);

        var c1 = AndroidPackager.ComputeDefaultVersionCode(t1);
        var c2 = AndroidPackager.ComputeDefaultVersionCode(t2);
        var c3 = AndroidPackager.ComputeDefaultVersionCode(t3);

        Assert.InRange(c1, 1, AndroidPackager.MaxVersionCode);
        Assert.InRange(c2, 1, AndroidPackager.MaxVersionCode);
        Assert.InRange(c3, 1, AndroidPackager.MaxVersionCode);
        Assert.True(c2 > c1, $"Expected c2 ({c2}) > c1 ({c1}).");
        Assert.True(c3 > c2, $"Expected c3 ({c3}) > c2 ({c2}).");
    }

    [Fact]
    public void UnpackAndroidBuildTemplate_WritesBuildVersionAndDisablesGradleDaemon()
    {
        using var fixture = new FakeRepoFixture();
        var templatesDir = Path.Combine(fixture.RootDir, "templates");
        Directory.CreateDirectory(templatesDir);
        File.WriteAllText(Path.Combine(templatesDir, "version.txt"), PinnedTemplateVersion + "\n", Utf8NoBom);

        var sourceZipPath = Path.Combine(templatesDir, "android_source.zip");
        using (var archive = ZipFile.Open(sourceZipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("gradle.properties");
            using var writer = new StreamWriter(entry.Open(), Utf8NoBom);
            writer.Write("org.gradle.jvmargs=-Xmx2048m");
        }

        var androidTempDir = Path.Combine(fixture.RootDir, "android");
        var androidBuildDir = Path.Combine(androidTempDir, "build");
        AndroidPackager.UnpackAndroidBuildTemplate(templatesDir, androidTempDir, androidBuildDir);

        Assert.Equal(PinnedTemplateVersion, File.ReadAllText(Path.Combine(androidTempDir, ".build_version"), Utf8NoBom).Trim());
        var gradleProps = File.ReadAllText(Path.Combine(androidBuildDir, "gradle.properties"), Utf8NoBom);
        Assert.Contains("org.gradle.jvmargs=-Xmx2048m", gradleProps, StringComparison.Ordinal);
        Assert.Contains("org.gradle.daemon=false", gradleProps, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2_100_000_001)]
    public void PackageAndroid_InvalidVersionCode_FailsClosedBeforeInvokingToolchain(int badVersionCode)
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var outDir = fixture.CreateArtifactDir("android-bad-vcode");
        var env = CreateCleanAndroidEnv(fixture);

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--version", "v1.0.0",
                "--version-code", badVersionCode.ToString(),
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--version-code", result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
    }

    [Fact]
    public void PackageAndroid_InvalidSigningMode_FailsClosedBeforeInvokingToolchain()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var outDir = fixture.CreateArtifactDir("android-bad-signing");
        var env = CreateCleanAndroidEnv(fixture);

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--signing", "unsigned",
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--signing", result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
    }

    [Theory]
    [InlineData(false, true, true, true, "PAL_ANDROID_KEYSTORE_PATH")]
    [InlineData(true, false, true, true, "PAL_ANDROID_KEYSTORE_USER")]
    [InlineData(true, true, false, true, "PAL_ANDROID_KEYSTORE_PASSWORD")]
    [InlineData(true, true, true, false, "does not exist")]
    public void PackageAndroid_ReleaseSigning_MissingEnvOrFile_FailsClosedNeverFallsBackToDebug(
        bool setPath,
        bool setUser,
        bool setPassword,
        bool createKeystoreFile,
        string expectedDiagnostic)
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);

        var keystorePath = Path.Combine(fixture.RootDir, "release.keystore");
        if (createKeystoreFile)
        {
            FakeRepoFixture.WriteFile(keystorePath, "fake-keystore-bytes");
        }

        const string secretPassword = "super-secret-release-pass-98765";
        var extraEnv = new Dictionary<string, string?>
        {
            ["PAL_ANDROID_KEYSTORE_PATH"] = setPath ? keystorePath : null,
            ["PAL_ANDROID_KEYSTORE_USER"] = setUser ? "pal-release-alias" : null,
            ["PAL_ANDROID_KEYSTORE_PASSWORD"] = setPassword ? secretPassword : null,
        };

        var outDir = fixture.CreateArtifactDir("android-release-fail-closed");
        var env = CreateCleanAndroidEnv(fixture, extra: extraEnv);

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--signing", "release",
                "--version", "v1.2.3",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(expectedDiagnostic, result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretPassword, result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain(secretPassword, result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));
    }

    [Fact]
    public void PackageAndroid_ShellDebugHappyPath_ExportsAuditsHashesAndCleansTempGradleAndPresets()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);

        var outDir = fixture.CreateArtifactDir("android-shell-debug");
        var capturedPresetsPath = Path.Combine(fixture.RootDir, "captured-export-presets.cfg");
        var env = CreateCleanAndroidEnv(fixture, extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_CAPTURE_PRESETS"] = capturedPresetsPath,
        });

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--version", "v1.2.3",
                "--version-code", "42001",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
                "--json",
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");

        var apkName = "godot-pal-v1.2.3-android-arm64-engine.apk";
        var apkPath = Path.Combine(outDir, apkName);
        var shaPath = Path.Combine(outDir, "SHA256SUMS.txt");
        var manifestPath = Path.Combine(outDir, "apk-manifest.txt");

        Assert.True(File.Exists(apkPath), $"Expected APK at {apkPath}");
        Assert.True(File.Exists(shaPath), $"Expected SHA256SUMS.txt at {shaPath}");
        Assert.True(File.Exists(manifestPath), $"Expected apk-manifest.txt at {manifestPath}");

        var actualSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(apkPath))).ToLowerInvariant();
        Assert.Equal($"{actualSha}  {apkName}\n", File.ReadAllText(shaPath, Utf8NoBom));

        var calls = fixture.ReadCalls();
        Assert.Contains(calls, c => c.Contains("--export-debug", StringComparison.Ordinal) && c.Contains("Android", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, c => c.Contains("--export-release", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains("EXPORT_ANDROID_BUILD_GRADLE_EXISTS=1", StringComparison.Ordinal));
        Assert.Contains(calls, c => c == $"EXPORT_ANDROID_BUILD_VERSION={PinnedTemplateVersion}");
        Assert.Contains(calls, c => c.Contains("audit-apk", StringComparison.Ordinal) && c.Contains("--mode shell", StringComparison.Ordinal));

        // During export, version/code and version/name were injected into Android preset while adaptive launcher icons stay bound.
        Assert.True(File.Exists(capturedPresetsPath));
        var duringExportPresets = File.ReadAllText(capturedPresetsPath, Utf8NoBom);
        Assert.Contains("version/code=42001", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("version/name=\"v1.2.3\"", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("launcher_icons/main_192x192=\"res://Icons/Android/main_192x192.png\"", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("launcher_icons/adaptive_foreground_432x432=\"res://Icons/Android/adaptive_foreground_432x432.png\"", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("launcher_icons/adaptive_background_432x432=\"res://Icons/Android/adaptive_background_432x432.png\"", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("launcher_icons/adaptive_monochrome_432x432=\"res://Icons/Android/adaptive_monochrome_432x432.png\"", duringExportPresets, StringComparison.Ordinal);

        // After completion, temporary Gradle build dir (including .build_version) is deleted and export_presets.cfg is restored byte-for-byte.
        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android", ".build_version")));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));
        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));
        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Pal.Game.sln")));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json"), Utf8NoBom));
        Assert.Equal("package android", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void PackageAndroid_ReleaseSigning_FromEnvLocal_UsesExportReleaseRedactsSecretsAndRestoresPresets()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);

        var keystorePath = Path.Combine(fixture.RootDir, "my-release.jks");
        FakeRepoFixture.WriteFile(keystorePath, "fake-jks-bytes");

        const string secretPassword = "top-secret-jks-password-xyz";
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            string.Join("\n", new[]
            {
                $"PAL_ANDROID_KEYSTORE_PATH={keystorePath}",
                "PAL_ANDROID_KEYSTORE_USER=godotpal-release",
                $"PAL_ANDROID_KEYSTORE_PASSWORD={secretPassword}",
            }) + "\n");

        var outDir = fixture.CreateArtifactDir("android-shell-release");
        var capturedPresetsPath = Path.Combine(fixture.RootDir, "captured-release-presets.cfg");
        var env = CreateCleanAndroidEnv(
            fixture,
            disableEnvLocal: false,
            extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_CAPTURE_PRESETS"] = capturedPresetsPath,
            });

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--signing", "release",
                "--version", "v2.0.0",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");

        var calls = fixture.ReadCalls();
        Assert.Contains(calls, c => c.Contains("--export-release", StringComparison.Ordinal) && c.Contains("Android", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, c => c.Contains("--export-debug", StringComparison.Ordinal));

        // During export, release keystore is NEVER written into export_presets.cfg;
        // it is passed exclusively via GODOT_ANDROID_KEYSTORE_RELEASE_* environment variables.
        var duringExportPresets = File.ReadAllText(capturedPresetsPath, Utf8NoBom);
        Assert.Contains("keystore/release=\"\"", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("keystore/release_user=\"\"", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("keystore/release_password=\"\"", duringExportPresets, StringComparison.Ordinal);
        Assert.DoesNotContain(secretPassword, duringExportPresets, StringComparison.Ordinal);
        Assert.DoesNotContain(keystorePath, duringExportPresets, StringComparison.OrdinalIgnoreCase);

        Assert.Contains(calls, c => c == "EXPORT_KEYSTORE_PATH_SET=1");
        Assert.Contains(calls, c => c == "EXPORT_KEYSTORE_USER=godotpal-release");
        Assert.Contains(calls, c => c == "EXPORT_KEYSTORE_PASSWORD_SET=1");

        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));

        // Secret password must never leak to stdout, stderr, or run-summary.json.
        Assert.DoesNotContain(secretPassword, result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain(secretPassword, result.StdErr, StringComparison.Ordinal);
        var summaryText = File.ReadAllText(Path.Combine(outDir, "run-summary.json"), Utf8NoBom);
        Assert.DoesNotContain(secretPassword, summaryText, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildAndroidExportEnv_PrependsJdkBinToPathAndSetsReleaseKeystoreEnvVars()
    {
        var isoEnv = new Dictionary<string, string> { ["HOME"] = "/iso/home" };
        var jdkHome = Path.Combine(Path.GetTempPath(), "fake-jdk-17");
        var sdkRoot = Path.Combine(Path.GetTempPath(), "fake-android-sdk");
        var signing = new AndroidReleaseSigningConfig("/secret/dir/release.jks", "pal-alias", "s3cr3t!");

        var env = AndroidPackager.BuildAndroidExportEnv(isoEnv, jdkHome, sdkRoot, signing);

        var expectedJdkBin = Path.Combine(jdkHome, "bin");
        Assert.True(env.TryGetValue("PATH", out var pathValue));
        Assert.NotNull(pathValue);
        Assert.StartsWith(expectedJdkBin, pathValue!, StringComparison.Ordinal);
        Assert.Equal(jdkHome, env["JAVA_HOME"]);
        Assert.Equal(sdkRoot, env["ANDROID_HOME"]);
        Assert.Equal(sdkRoot, env["ANDROID_SDK_ROOT"]);
        Assert.Equal(signing.KeystorePath, env["GODOT_ANDROID_KEYSTORE_RELEASE_PATH"]);
        Assert.Equal(signing.KeystoreUser, env["GODOT_ANDROID_KEYSTORE_RELEASE_USER"]);
        Assert.Equal(signing.KeystorePassword, env["GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD"]);
    }

    [Fact]
    public void SanitizeDiagnostics_RedactsKeystorePasswordKeystorePathAndHostPaths()
    {
        var repoRoot = Path.Combine(Path.GetTempPath(), "pal-worktree-test");
        var homeRoot = Path.Combine(Path.GetTempPath(), "pal-home-test");
        var keystorePath = Path.Combine(homeRoot, "secrets", "release.jks");
        var signing = new AndroidReleaseSigningConfig(keystorePath, "pal-alias", "SuperSecretPass!42");
        var redactor = new LogPathRedactor(worktreeRoot: repoRoot, homeRoot: homeRoot, caseInsensitive: OperatingSystem.IsWindows());

        var raw = $"Failed signing with {keystorePath} and {keystorePath.Replace('\\', '/')} using pass=SuperSecretPass!42 in {Path.Combine(repoRoot, "src", "Pal.Game")}";
        var sanitized = AndroidPackager.SanitizeDiagnostics(raw, redactor, signing);

        Assert.DoesNotContain("SuperSecretPass!42", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain(keystorePath, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(keystorePath.Replace('\\', '/'), sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(repoRoot, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<redacted>", sanitized, StringComparison.Ordinal);
        Assert.Contains("<redacted-keystore>", sanitized, StringComparison.Ordinal);
        Assert.Contains("<worktree>/src/Pal.Game", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageAndroid_ShellMode_DirtyExportPresets_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");

        void RunGit(params string[] args)
        {
            var r = PalCliProcessRunner.RunProcess("git", args, fixture.RepoDir, timeout: TimeSpan.FromSeconds(30));
            if (r.ExitCode != 0)
            {
                throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({r.ExitCode}): {r.StdErr}");
            }
        }

        RunGit("init");
        RunGit("config", "user.email", "test@example.com");
        RunGit("config", "user.name", "Test User");
        RunGit("add", ".");
        RunGit("commit", "-m", "initial");

        File.AppendAllText(exportPresetsPath, "; uncommitted dirty edit\n", Utf8NoBom);
        var dirtyBytes = File.ReadAllBytes(exportPresetsPath);

        var outDir = fixture.CreateArtifactDir("android-shell-dirty-presets");
        var env = CreateCleanAndroidEnv(fixture);

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--version", "v1.2.3",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("export_presets.cfg", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("uncommitted", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(dirtyBytes, File.ReadAllBytes(exportPresetsPath));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));
    }

    [Fact]
    public void PackageAndroid_ExportFailureInReleaseMode_RedactsKeystorePasswordAndPath()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        var keystorePath = Path.Combine(fixture.RootDir, "private-release.jks");
        FakeRepoFixture.WriteFile(keystorePath, "fake-jks-bytes");

        const string secretPassword = "ultra-secret-release-pw-777";
        var outDir = fixture.CreateArtifactDir("android-release-export-fail");
        var env = CreateCleanAndroidEnv(fixture, extra: new Dictionary<string, string?>
        {
            ["PAL_ANDROID_KEYSTORE_PATH"] = keystorePath,
            ["PAL_ANDROID_KEYSTORE_USER"] = "pal-release",
            ["PAL_ANDROID_KEYSTORE_PASSWORD"] = secretPassword,
            ["PAL_FAKE_ANDROID_EXPORT_FAIL"] = "1",
        });

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--signing", "release",
                "--version", "v1.5.0",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain(secretPassword, result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain(secretPassword, result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(keystorePath, result.StdErr, StringComparison.OrdinalIgnoreCase);
        var summaryText = File.ReadAllText(Path.Combine(outDir, "run-summary.json"), Utf8NoBom);
        Assert.DoesNotContain(secretPassword, summaryText, StringComparison.Ordinal);
        Assert.DoesNotContain(keystorePath, summaryText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PackageAndroid_BenignShutdownAdbNoise_IgnoredAndPasses()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        var outDir = fixture.CreateArtifactDir("android-benign-adb-noise");
        var env = CreateCleanAndroidEnv(fixture, extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_BENIGN_ADB_NOISE"] = "1",
        });

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--version", "v1.2.3",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");
    }

    [Fact]
    public void PackageAndroid_EmbeddedMode_ComposesGuardAuditsEmbeddedEmitsWarningAndCleansUp()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir) = SetupReadyStagingCache(staging.Root);
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);

        var outDir = fixture.CreateArtifactDir("android-embedded");
        var capturedPresetsPath = Path.Combine(fixture.RootDir, "captured-embedded-presets.cfg");
        var env = CreateCleanAndroidEnv(fixture, extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_FAKE_CAPTURE_PRESETS"] = capturedPresetsPath,
        });

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--embed-assets",
                "--version", "v1.5.0",
                "--version-code", "55555",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");

        var apkName = "godot-pal-v1.5.0-android-arm64-local-embedded.apk";
        var apkPath = Path.Combine(outDir, apkName);
        var shaPath = Path.Combine(outDir, "SHA256SUMS.txt");
        var manifestPath = Path.Combine(outDir, "apk-manifest.txt");

        Assert.True(File.Exists(apkPath), $"Expected embedded APK at {apkPath}");
        Assert.True(File.Exists(shaPath));
        Assert.True(File.Exists(manifestPath));
        Assert.Contains("DO NOT DISTRIBUTE", result.StdOut, StringComparison.OrdinalIgnoreCase);

        var calls = fixture.ReadCalls();
        Assert.Contains(calls, c => c.Contains("EXPORT_ASSETS_EXISTS=1", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains("EXPORT_ANDROID_BUILD_GRADLE_EXISTS=1", StringComparison.Ordinal));
        Assert.Contains(calls, c => c == $"EXPORT_ANDROID_BUILD_VERSION={PinnedTemplateVersion}");
        Assert.Contains(calls, c => c.Contains("audit-apk", StringComparison.Ordinal) && c.Contains("--mode embedded", StringComparison.Ordinal));

        // During export, Android preset had Assets/* removed from exclude_filter while Win64 kept it.
        var duringExportPresets = File.ReadAllText(capturedPresetsPath, Utf8NoBom);
        Assert.Contains("version/code=55555", duringExportPresets, StringComparison.Ordinal);
        Assert.Contains("exclude_filter=\"Editor/*, Samples/*, gdunit4_testadapter_v5/*\"", duringExportPresets, StringComparison.Ordinal);

        // After completion, both temporary Assets/ and android/ are removed and export_presets.cfg is byte-for-byte identical.
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));
        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));
    }

    [Fact]
    public void PackageAndroid_ExportFailure_StillCleansTempGradleAssetsAndRestoresExportPresets()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir) = SetupReadyStagingCache(staging.Root);
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);

        var outDir = fixture.CreateArtifactDir("android-export-fail");
        var env = CreateCleanAndroidEnv(fixture, extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_FAKE_ANDROID_EXPORT_FAIL"] = "1",
        });

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--embed-assets",
                "--version", "v1.5.0",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("export failed", result.StdErr, StringComparison.OrdinalIgnoreCase);

        // Critical: finally block cleaned up EVERYTHING even when export failed!
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Pal.Game.sln")));
        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));
    }

    [Fact]
    public void PackageAndroid_MissingToolchain_FailsClosedBeforeInvokingGodot()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, _, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        var missingSdkDir = Path.Combine(fixture.RootDir, "missing-sdk");
        var outDir = fixture.CreateArtifactDir("android-missing-sdk");
        var env = CreateCleanAndroidEnv(fixture);

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--version", "v1.2.3",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", missingSdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Android toolchain check failed", result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));
    }

    [Fact]
    public void PackageAndroid_EmbeddedMode_MissingStaging_FailsClosedWithoutTouchingPresetsOrGradle()
    {
        using var fixture = new FakeRepoFixture();
        var (jdkDir, sdkDir, templatesDir, fakeGodot) = SetupFullFakeAndroidEnvironment(fixture);
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);

        var outDir = fixture.CreateArtifactDir("android-embedded-no-stage");
        var emptyCacheDir = Path.Combine(fixture.RootDir, "empty-cache");
        Directory.CreateDirectory(emptyCacheDir);
        var env = CreateCleanAndroidEnv(fixture, extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = null,
            ["PAL_CACHE_DIR"] = emptyCacheDir,
        });

        var result = PalCliProcessRunner.RunCli(
            [
                "package", "android",
                "--embed-assets",
                "--version", "v1.5.0",
                "--godot-path", fakeGodot,
                "--jdk-home", jdkDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "android")));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));
    }

    private static (string JdkDir, string SdkDir, string TemplatesDir, string FakeGodot) SetupFullFakeAndroidEnvironment(
        FakeRepoFixture fixture)
    {
        var realExportPresets = File.ReadAllText(
            Path.Combine(PalCliProcessRunner.FindRepositoryRoot(), "src", "Pal.Game", "export_presets.cfg"),
            Utf8NoBom);
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg"), realExportPresets);
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Pal.Game.csproj"), "<Project />\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tools", "Pal.Extract", "Pal.Extract.csproj"), "<Project />\n");

        var jdkDir = CreateFakeJdk(Path.Combine(fixture.RootDir, "jdk-17"));
        var sdkDir = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "android-sdk"));
        var templatesDir = CreateFakeTemplatesWithValidAndroidSourceZip(Path.Combine(fixture.RootDir, "templates", PinnedTemplateVersion));
        var fakeGodot = WriteFakeAndroidGodot(fixture);
        WriteFakeAndroidDotnet(fixture);

        return (jdkDir, sdkDir, templatesDir, fakeGodot);
    }

    private static string CreateFakeJdk(string jdkDir)
    {
        var binDir = Path.Combine(jdkDir, "bin");
        Directory.CreateDirectory(binDir);
        if (OperatingSystem.IsWindows())
        {
            FakeRepoFixture.WriteFile(
                Path.Combine(binDir, "java.cmd"),
                "@echo off\r\necho openjdk version \"17.0.12\" 2024-07-16 1>&2\r\nexit /b 0\r\n");
            FakeRepoFixture.WriteFile(Path.Combine(binDir, "javac.cmd"), "@echo off\r\nexit /b 0\r\n");
        }
        else
        {
            FakeRepoFixture.WriteUnixShellScript(
                Path.Combine(binDir, "java"),
                "#!/bin/sh\nprintf 'openjdk version \"17.0.12\" 2024-07-16\\n' >&2\nexit 0\n");
            FakeRepoFixture.WriteUnixShellScript(
                Path.Combine(binDir, "javac"),
                "#!/bin/sh\nexit 0\n");
        }

        return jdkDir;
    }

    private static string CreateFakeAndroidSdk(string sdkDir)
    {
        Directory.CreateDirectory(sdkDir);
        FakeRepoFixture.WriteFile(Path.Combine(sdkDir, "platforms", "android-36", "android.jar"), "fake-jar");
        var btDir = Path.Combine(sdkDir, "build-tools", "36.1.0");
        var ptDir = Path.Combine(sdkDir, "platform-tools");
        Directory.CreateDirectory(btDir);
        Directory.CreateDirectory(ptDir);

        if (OperatingSystem.IsWindows())
        {
            FakeRepoFixture.WriteFile(Path.Combine(btDir, "aapt2.exe"), "fake");
            FakeRepoFixture.WriteFile(Path.Combine(btDir, "zipalign.exe"), "fake");
            FakeRepoFixture.WriteFile(Path.Combine(btDir, "apksigner.bat"), "@echo off\r\nexit /b 0\r\n");
            FakeRepoFixture.WriteFile(Path.Combine(ptDir, "adb.exe"), "fake");
        }
        else
        {
            foreach (var path in new[]
                     {
                         Path.Combine(btDir, "aapt2"),
                         Path.Combine(btDir, "zipalign"),
                         Path.Combine(btDir, "apksigner"),
                         Path.Combine(ptDir, "adb"),
                     })
            {
                FakeRepoFixture.WriteUnixShellScript(path, "#!/bin/sh\nexit 0\n");
            }
        }

        return sdkDir;
    }

    private static string CreateFakeTemplatesWithValidAndroidSourceZip(string templatesDir)
    {
        Directory.CreateDirectory(templatesDir);
        FakeRepoFixture.WriteFile(Path.Combine(templatesDir, "version.txt"), PinnedTemplateVersion + "\n");
        FakeRepoFixture.WriteFile(Path.Combine(templatesDir, "android_debug.apk"), "fake-debug-apk");
        FakeRepoFixture.WriteFile(Path.Combine(templatesDir, "android_release.apk"), "fake-release-apk");

        var sourceZipPath = Path.Combine(templatesDir, "android_source.zip");
        using (var zip = ZipFile.Open(sourceZipPath, ZipArchiveMode.Create))
        {
            var gradleEntry = zip.CreateEntry("build.gradle");
            using (var writer = new StreamWriter(gradleEntry.Open(), Utf8NoBom))
            {
                writer.WriteLine("// fake android_source.zip build.gradle");
            }
        }

        return templatesDir;
    }

    private static string WriteFakeAndroidGodot(FakeRepoFixture fixture)
    {
        var godotDir = Path.Combine(fixture.RootDir, "godot");
        Directory.CreateDirectory(godotDir);

        if (OperatingSystem.IsWindows())
        {
            var exePath = Path.Combine(godotDir, "godot-mono.console.cmd");
            var content = string.Join("\r\n", new[]
            {
                "@echo off",
                "setlocal enabledelayedexpansion",
                ">> \"%PAL_TEST_CALLS_LOG%\" echo godot %*",
                "if \"%~1\"==\"--version\" (",
                $"  echo {PinnedVersion}",
                "  exit /b 0",
                ")",
                "if \"%~4\"==\"--export-debug\" goto do_export",
                "if \"%~4\"==\"--export-release\" goto do_export",
                "exit /b 0",
                ":do_export",
                "set \"PROJ_DIR=%~3\"",
                "set \"EXPORT_APK=%~6\"",
                "if exist \"!PROJ_DIR!\\android\\build\\build.gradle\" (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ANDROID_BUILD_GRADLE_EXISTS=1",
                ") else (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ANDROID_BUILD_GRADLE_EXISTS=0",
                ")",
                "if exist \"!PROJ_DIR!\\android\\.build_version\" (",
                "  set /p BUILD_VER=<\"!PROJ_DIR!\\android\\.build_version\"",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ANDROID_BUILD_VERSION=!BUILD_VER!",
                ") else (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ANDROID_BUILD_VERSION=MISSING",
                ")",
                "if exist \"!PROJ_DIR!\\Assets\\World\\WorldManifest.res\" (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ASSETS_EXISTS=1",
                ") else (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ASSETS_EXISTS=0",
                ")",
                "if not \"%GODOT_ANDROID_KEYSTORE_RELEASE_PATH%\"==\"\" (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_KEYSTORE_PATH_SET=1",
                ") else (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_KEYSTORE_PATH_SET=0",
                ")",
                "if not \"%GODOT_ANDROID_KEYSTORE_RELEASE_USER%\"==\"\" (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_KEYSTORE_USER=%GODOT_ANDROID_KEYSTORE_RELEASE_USER%",
                ")",
                "if not \"%GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD%\"==\"\" (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_KEYSTORE_PASSWORD_SET=1",
                ") else (",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_KEYSTORE_PASSWORD_SET=0",
                ")",
                "if not \"%PAL_FAKE_CAPTURE_PRESETS%\"==\"\" (",
                "  copy /Y \"!PROJ_DIR!\\export_presets.cfg\" \"%PAL_FAKE_CAPTURE_PRESETS%\" >nul",
                ")",
                "if \"%PAL_FAKE_ANDROID_EXPORT_FAIL%\"==\"1\" (",
                "  echo ERROR: Simulated Android export failure for %GODOT_ANDROID_KEYSTORE_RELEASE_PATH% pass=%GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD% 1>&2",
                "  exit /b 1",
                ")",
                "if \"%PAL_FAKE_BENIGN_ADB_NOISE%\"==\"1\" (",
                "  echo ERROR: EditorSettings not instantiated yet when getting setting \"export/android/shutdown_adb_on_exit\". 1>&2",
                "  echo    at: _EDITOR_GET (editor/settings/editor_settings.cpp:1100) 1>&2",
                ")",
                "echo fake-apk-payload > \"!EXPORT_APK!\"",
                "exit /b 0",
            }) + "\r\n";
            FakeRepoFixture.WriteFile(exePath, content);
            return exePath;
        }
        else
        {
            var exePath = Path.Combine(godotDir, "godot-mono");
            var content = string.Join("\n", new[]
            {
                "#!/bin/sh",
                "printf 'godot %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"",
                "if [ \"$1\" = \"--version\" ]; then",
                $"  printf '%s\\n' '{PinnedVersion}'",
                "  exit 0",
                "fi",
                "if [ \"$4\" = \"--export-debug\" ] || [ \"$4\" = \"--export-release\" ]; then",
                "  PROJ_DIR=\"$3\"",
                "  EXPORT_APK=\"$6\"",
                "  if [ -f \"$PROJ_DIR/android/build/build.gradle\" ]; then",
                "    printf 'EXPORT_ANDROID_BUILD_GRADLE_EXISTS=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_ANDROID_BUILD_GRADLE_EXISTS=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -f \"$PROJ_DIR/android/.build_version\" ]; then",
                "    BUILD_VER=$(tr -d '\\r\\n' < \"$PROJ_DIR/android/.build_version\")",
                "    printf 'EXPORT_ANDROID_BUILD_VERSION=%s\\n' \"$BUILD_VER\" >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_ANDROID_BUILD_VERSION=MISSING\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -f \"$PROJ_DIR/Assets/World/WorldManifest.res\" ]; then",
                "    printf 'EXPORT_ASSETS_EXISTS=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_ASSETS_EXISTS=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -n \"${GODOT_ANDROID_KEYSTORE_RELEASE_PATH:-}\" ]; then",
                "    printf 'EXPORT_KEYSTORE_PATH_SET=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_KEYSTORE_PATH_SET=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -n \"${GODOT_ANDROID_KEYSTORE_RELEASE_USER:-}\" ]; then",
                "    printf 'EXPORT_KEYSTORE_USER=%s\\n' \"$GODOT_ANDROID_KEYSTORE_RELEASE_USER\" >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -n \"${GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD:-}\" ]; then",
                "    printf 'EXPORT_KEYSTORE_PASSWORD_SET=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_KEYSTORE_PASSWORD_SET=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -n \"${PAL_FAKE_CAPTURE_PRESETS:-}\" ]; then",
                "    cp \"$PROJ_DIR/export_presets.cfg\" \"$PAL_FAKE_CAPTURE_PRESETS\"",
                "  fi",
                "  if [ \"${PAL_FAKE_ANDROID_EXPORT_FAIL:-}\" = \"1\" ]; then",
                "    printf 'ERROR: Simulated Android export failure for %s pass=%s\\n' \"${GODOT_ANDROID_KEYSTORE_RELEASE_PATH:-}\" \"${GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD:-}\" >&2",
                "    exit 1",
                "  fi",
                "  if [ \"${PAL_FAKE_BENIGN_ADB_NOISE:-}\" = \"1\" ]; then",
                "    printf 'ERROR: EditorSettings not instantiated yet when getting setting \"export/android/shutdown_adb_on_exit\".\\n' >&2",
                "    printf '   at: _EDITOR_GET (editor/settings/editor_settings.cpp:1100)\\n' >&2",
                "  fi",
                "  printf 'fake-apk-payload\\n' > \"$EXPORT_APK\"",
                "  exit 0",
                "fi",
                "exit 0",
            }) + "\n";
            FakeRepoFixture.WriteUnixShellScript(exePath, content);
            return exePath;
        }
    }

    private static void WriteFakeAndroidDotnet(FakeRepoFixture fixture)
    {
        var extractDllDir = Path.Combine(fixture.RepoDir, "tools", "Pal.Extract", "bin", "Release", "net10.0");
        var extractDllPath = Path.Combine(extractDllDir, "Pal.Extract.dll");

        var winContent = string.Join("\r\n", new[]
        {
            "@echo off",
            "setlocal enabledelayedexpansion",
            ">> \"%PAL_TEST_CALLS_LOG%\" echo dotnet %*",
            "if \"%~1\"==\"build\" (",
            "  echo %* | findstr /I \"Pal.Extract.csproj\" >nul",
            "  if !errorlevel! equ 0 (",
            $"    if not exist \"{extractDllDir}\" mkdir \"{extractDllDir}\"",
            $"    echo fake-extract-dll > \"{extractDllPath}\"",
            "  )",
            "  exit /b 0",
            ")",
            "if \"%~1\"==\"exec\" (",
            "  set \"MANIFEST_OUT=\"",
            "  :loop",
            "  if \"%~1\"==\"\" goto done",
            "  if \"%~1\"==\"--manifest-out\" (",
            "    set \"MANIFEST_OUT=%~2\"",
            "    shift",
            "  )",
            "  shift",
            "  goto loop",
            "  :done",
            "  if not \"!MANIFEST_OUT!\"==\"\" (",
            "    echo AndroidManifest.xml > \"!MANIFEST_OUT!\"",
            "  )",
            "  echo APK Package Audit: PASS",
            "  exit /b 0",
            ")",
            "exit /b 0",
        }) + "\r\n";

        var unixContent = string.Join("\n", new[]
        {
            "#!/bin/sh",
            "printf 'dotnet %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"",
            "if [ \"$1\" = \"build\" ]; then",
            "  case \"$*\" in",
            "    *Pal.Extract.csproj*)",
            $"      mkdir -p \"{extractDllDir}\"",
            $"      printf 'fake-extract-dll\\n' > \"{extractDllPath}\"",
            "      ;;",
            "  esac",
            "  exit 0",
            "fi",
            "if [ \"$1\" = \"exec\" ]; then",
            "  MANIFEST_OUT=\"\"",
            "  while [ $# -gt 0 ]; do",
            "    if [ \"$1\" = \"--manifest-out\" ]; then",
            "      MANIFEST_OUT=\"$2\"",
            "      shift 2",
            "      continue",
            "    fi",
            "    shift",
            "  done",
            "  if [ -n \"$MANIFEST_OUT\" ]; then",
            "    printf 'AndroidManifest.xml\\n' > \"$MANIFEST_OUT\"",
            "  fi",
            "  printf 'APK Package Audit: PASS\\n'",
            "  exit 0",
            "fi",
            "exit 0",
        }) + "\n";

        fixture.WriteFakeExecutable("dotnet", winContent, unixContent);
    }

    private static (string RawDir, string CacheDir) SetupReadyStagingCache(string root)
    {
        var rawDir = Path.Combine(root, "raw-data");
        Directory.CreateDirectory(rawDir);
        foreach (var archive in ExternalAssetPackInspector.CoreRawArchives)
        {
            File.WriteAllBytes(Path.Combine(rawDir, archive), Encoding.UTF8.GetBytes("raw-" + archive));
        }

        var cacheDir = Path.Combine(root, "pal-cache");
        var rawHashes = ExternalAssetPackInspector.GetRawArchiveMap(rawDir);
        var aviFingerprint = ExternalAssetPackInspector.GetCutsceneAviFingerprint(rawDir);
        var plan = ExternalAssetPackInspector.GetSubdomainPlan(rawHashes, aviFingerprint);
        var planHash = ExternalAssetPackInspector.ComputeSubdomainPlanHash(plan);
        var rawHash = ExternalAssetPackInspector.GetRawDataHash(rawDir);
        var prepareSignature = $"raw:sha256-{rawHash}";

        var stagingDir = ExternalAssetPackInspector.GetStagingDirectory(cacheDir, rawHash);
        var stampsDir = Path.Combine(stagingDir, ".stamps");
        Directory.CreateDirectory(stampsDir);

        var subdomainHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sub in plan)
        {
            subdomainHashes[sub.Name] = sub.Hash;
            File.WriteAllText(
                Path.Combine(stampsDir, $"{sub.Name}.json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["name"] = sub.Name,
                    ["subdir"] = sub.Subdir,
                    ["hash"] = sub.Hash,
                    ["updatedAtUtc"] = DateTime.UtcNow.ToString("O"),
                }) + "\n",
                Utf8NoBom);

            if (!string.IsNullOrWhiteSpace(sub.MarkerRelPath))
            {
                var markerPath = Path.Combine(stagingDir, sub.MarkerRelPath);
                if (Path.HasExtension(markerPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
                    File.WriteAllBytes(markerPath, Pal.Extract.Tests.GodotBinaryFixture.CompressedResource());
                }
                else
                {
                    Directory.CreateDirectory(markerPath);
                    File.WriteAllBytes(Path.Combine(markerPath, "0.res"), Pal.Extract.Tests.GodotBinaryFixture.CompressedResource());
                }
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(stagingDir, sub.Subdir));
            }
        }

        File.WriteAllText(
            Path.Combine(stagingDir, "cache-manifest.json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["rawHash"] = rawHash,
                ["prepareSignature"] = prepareSignature,
                ["assetRootUri"] = ExternalAssetPackInspector.CanonicalAssetRootUri,
                ["subdomains"] = subdomainHashes,
                ["createdAtUtc"] = DateTime.UtcNow.ToString("O"),
            }) + "\n",
            Utf8NoBom);

        File.WriteAllText(
            Path.Combine(stagingDir, ExternalAssetPackInspector.ClosureAuditStampRelPath),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["rawHash"] = rawHash,
                ["prepareSignature"] = prepareSignature,
                ["assetRootUri"] = ExternalAssetPackInspector.CanonicalAssetRootUri,
                ["planHash"] = planHash,
                ["passed"] = true,
                ["auditedAtUtc"] = DateTime.UtcNow.ToString("O"),
            }) + "\n",
            Utf8NoBom);

        return (rawDir, cacheDir);
    }

    private static Dictionary<string, string?> CreateCleanAndroidEnv(
        FakeRepoFixture fixture,
        bool disableEnvLocal = true,
        IReadOnlyDictionary<string, string?>? extra = null)
    {
        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["JAVA_HOME"] = null,
            ["ANDROID_HOME"] = null,
            ["ANDROID_SDK_ROOT"] = null,
            ["GODOT_TEMPLATES_DIR"] = null,
            ["PAL_ANDROID_KEYSTORE_PATH"] = null,
            ["PAL_ANDROID_KEYSTORE_USER"] = null,
            ["PAL_ANDROID_KEYSTORE_PASSWORD"] = null,
            ["PAL_FAKE_CAPTURE_PRESETS"] = null,
            ["PAL_FAKE_ANDROID_EXPORT_FAIL"] = null,
            ["PAL_FAKE_BENIGN_ADB_NOISE"] = null,
        };

        if (extra is not null)
        {
            foreach (var (k, v) in extra)
            {
                overrides[k] = v;
            }
        }

        return fixture.CreateIsolatedEnv(
            disableEnvLocal: disableEnvLocal,
            extra: overrides);
    }
}
