using System.Text.Json;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Pal.Core.Logging;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class AndroidDoctorTests
{
    private const string PinnedTemplateVersion = "4.7.2.stable.mono";

    private static string CreateFakeJdk(
        string jdkDir,
        string versionLine = "openjdk version \"17.0.12\" 2024-07-16",
        int javaExitCode = 0,
        bool includeJavac = true,
        bool writeToStdOut = false)
    {
        var binDir = Path.Combine(jdkDir, "bin");
        Directory.CreateDirectory(binDir);

        if (OperatingSystem.IsWindows())
        {
            var redirect = writeToStdOut ? string.Empty : " 1>&2";
            var javaCmd = string.Join(
                "\r\n",
                "@echo off",
                $"echo {versionLine}{redirect}",
                $"exit /b {javaExitCode}") + "\r\n";
            FakeRepoFixture.WriteFile(Path.Combine(binDir, "java.cmd"), javaCmd);

            if (includeJavac)
            {
                FakeRepoFixture.WriteFile(Path.Combine(binDir, "javac.cmd"), "@echo off\r\nexit /b 0\r\n");
            }
        }
        else
        {
            var redirect = writeToStdOut ? string.Empty : " >&2";
            var javaSh = string.Join(
                "\n",
                "#!/usr/bin/env sh",
                $"printf '%s\\n' '{versionLine}'{redirect}",
                $"exit {javaExitCode}") + "\n";
            var javaPath = Path.Combine(binDir, "java");
            FakeRepoFixture.WriteFile(javaPath, javaSh);
            MakeUnixExecutable(javaPath);

            if (includeJavac)
            {
                var javacPath = Path.Combine(binDir, "javac");
                FakeRepoFixture.WriteFile(javacPath, "#!/usr/bin/env sh\nexit 0\n");
                MakeUnixExecutable(javacPath);
            }
        }

        return jdkDir;
    }

    private static string CreateFakeAndroidSdk(
        string sdkDir,
        bool includePlatform36 = true,
        bool includeBuildTools = true,
        bool includePlatformTools = true,
        string buildToolsVersion = "36.1.0")
    {
        Directory.CreateDirectory(sdkDir);

        if (includePlatform36)
        {
            FakeRepoFixture.WriteFile(Path.Combine(sdkDir, "platforms", "android-36", "android.jar"), "fake-android-jar");
        }

        if (includeBuildTools)
        {
            var btDir = Path.Combine(sdkDir, "build-tools", buildToolsVersion);
            Directory.CreateDirectory(btDir);
            if (OperatingSystem.IsWindows())
            {
                FakeRepoFixture.WriteFile(Path.Combine(btDir, "aapt2.exe"), "fake");
                FakeRepoFixture.WriteFile(Path.Combine(btDir, "zipalign.exe"), "fake");
                FakeRepoFixture.WriteFile(Path.Combine(btDir, "apksigner.bat"), "@echo off\r\nexit /b 0\r\n");
            }
            else
            {
                foreach (var tool in new[] { "aapt2", "zipalign", "apksigner" })
                {
                    var toolPath = Path.Combine(btDir, tool);
                    FakeRepoFixture.WriteFile(toolPath, "#!/usr/bin/env sh\nexit 0\n");
                    MakeUnixExecutable(toolPath);
                }
            }
        }

        if (includePlatformTools)
        {
            var ptDir = Path.Combine(sdkDir, "platform-tools");
            Directory.CreateDirectory(ptDir);
            if (OperatingSystem.IsWindows())
            {
                FakeRepoFixture.WriteFile(Path.Combine(ptDir, "adb.exe"), "fake");
            }
            else
            {
                var adbPath = Path.Combine(ptDir, "adb");
                FakeRepoFixture.WriteFile(adbPath, "#!/usr/bin/env sh\nexit 0\n");
                MakeUnixExecutable(adbPath);
            }
        }

        return sdkDir;
    }

    private static string CreateFakeTemplates(
        string templatesDir,
        string versionText = PinnedTemplateVersion,
        bool includeAndroidSource = true,
        bool includeDebugApk = true,
        bool includeReleaseApk = true)
    {
        Directory.CreateDirectory(templatesDir);
        FakeRepoFixture.WriteFile(Path.Combine(templatesDir, "version.txt"), versionText + "\n");
        if (includeAndroidSource)
        {
            FakeRepoFixture.WriteFile(Path.Combine(templatesDir, "android_source.zip"), "fake-zip");
        }

        if (includeDebugApk)
        {
            FakeRepoFixture.WriteFile(Path.Combine(templatesDir, "android_debug.apk"), "fake-apk");
        }

        if (includeReleaseApk)
        {
            FakeRepoFixture.WriteFile(Path.Combine(templatesDir, "android_release.apk"), "fake-apk");
        }

        return templatesDir;
    }

    private static Dictionary<string, string?> CreateCleanAndroidEnv(
        FakeRepoFixture fixture,
        bool disableEnvLocal = true,
        IReadOnlyDictionary<string, string?>? extra = null)
    {
        var isoHome = Path.Combine(fixture.RootDir, "iso-home");
        var isoLocalAppData = Path.Combine(fixture.RootDir, "iso-localappdata");
        var isoAppData = Path.Combine(fixture.RootDir, "iso-appdata");
        var isoProgramFiles = Path.Combine(fixture.RootDir, "iso-programfiles");
        var isoXdgData = Path.Combine(fixture.RootDir, "iso-xdg-data");
        var emptyBin = Path.Combine(fixture.RootDir, "empty-bin");

        foreach (var dir in new[] { isoHome, isoLocalAppData, isoAppData, isoProgramFiles, isoXdgData, emptyBin })
        {
            Directory.CreateDirectory(dir);
        }

        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["JAVA_HOME"] = null,
            ["ANDROID_HOME"] = null,
            ["ANDROID_SDK_ROOT"] = null,
            ["GODOT_TEMPLATES_DIR"] = null,
            ["USERPROFILE"] = isoHome,
            ["HOME"] = isoHome,
            ["LOCALAPPDATA"] = isoLocalAppData,
            ["APPDATA"] = isoAppData,
            ["ProgramFiles"] = isoProgramFiles,
            ["XDG_DATA_HOME"] = isoXdgData,
            ["PATH"] = emptyBin,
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
            prependFakeBinToPath: false,
            extra: overrides);
    }

    private static string StripProtocolLines(string stdout)
    {
        var lines = stdout
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith("PAL_SUMMARY_JSON=", StringComparison.Ordinal));
        return string.Join('\n', lines);
    }

    private static void AssertNoHostUserProfileLeak(string text)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            Assert.DoesNotContain(userProfile, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void MakeUnixExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    [Fact]
    public void AndroidDoctor_AllExplicitArgsValid_PassesAndPersistsSummary()
    {
        using var fixture = new FakeRepoFixture();
        var jdkDir = CreateFakeJdk(Path.Combine(fixture.RootDir, "jdk-17"));
        var sdkDir = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "android-sdk"));
        var templatesDir = CreateFakeTemplates(Path.Combine(fixture.RootDir, "templates", PinnedTemplateVersion));
        var outDir = fixture.CreateArtifactDir("android-doctor-pass");
        var env = CreateCleanAndroidEnv(fixture);

        var result = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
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
        var reportOutput = StripProtocolLines(result.StdOut);
        Assert.Contains("JDK 17", reportOutput, StringComparison.Ordinal);
        Assert.Contains("android-36", reportOutput, StringComparison.Ordinal);
        Assert.Contains("36.1.0", reportOutput, StringComparison.Ordinal);
        Assert.Contains("platform-tools", reportOutput, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PinnedTemplateVersion, reportOutput, StringComparison.Ordinal);
        Assert.Contains("cli:--jdk-home", reportOutput, StringComparison.Ordinal);
        Assert.Contains("cli:--android-sdk", reportOutput, StringComparison.Ordinal);
        Assert.Contains("cli:--templates-dir", reportOutput, StringComparison.Ordinal);
        Assert.Contains("Result: READY", reportOutput, StringComparison.Ordinal);

        AssertNoHostUserProfileLeak(reportOutput);
        AssertNoHostUserProfileLeak(result.StdErr);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("android doctor", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(6, doc.RootElement.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(6, doc.RootElement.GetProperty("counts").GetProperty("passed").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("counts").GetProperty("failed").GetInt32());
    }

    [Fact]
    public void AndroidDoctor_ProbePriority_CliOverridesEnvOverridesLocalEnvOverridesDefaults()
    {
        using var fixture = new FakeRepoFixture();
        var cliJdk = CreateFakeJdk(Path.Combine(fixture.RootDir, "cli-jdk"), "openjdk version \"17.0.1\" 2024-01-01");
        var envJdk = CreateFakeJdk(Path.Combine(fixture.RootDir, "env-jdk"), "openjdk version \"17.0.2\" 2024-02-01");
        var localEnvJdk = CreateFakeJdk(Path.Combine(fixture.RootDir, "local-env-jdk"), "openjdk version \"17.0.3\" 2024-03-01");

        var cliSdk = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "cli-sdk"));
        var envSdk = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "env-sdk"));
        var localEnvSdk = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "local-env-sdk"));

        var cliTpl = CreateFakeTemplates(Path.Combine(fixture.RootDir, "cli-tpl"));
        var envTpl = CreateFakeTemplates(Path.Combine(fixture.RootDir, "env-tpl"));
        var localEnvTpl = CreateFakeTemplates(Path.Combine(fixture.RootDir, "local-env-tpl"));

        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, ".env.local"),
            $"JAVA_HOME=\"{localEnvJdk}\"\nANDROID_SDK_ROOT=\"{localEnvSdk}\"\nGODOT_TEMPLATES_DIR=\"{localEnvTpl}\"\n");

        // 1. Explicit CLI wins over process env and .env.local
        var envWithProcessOverrides = CreateCleanAndroidEnv(
            fixture,
            disableEnvLocal: false,
            extra: new Dictionary<string, string?>
            {
                ["JAVA_HOME"] = envJdk,
                ["ANDROID_HOME"] = envSdk,
                ["GODOT_TEMPLATES_DIR"] = envTpl,
            });
        var cliResult = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--jdk-home", cliJdk,
                "--android-sdk", cliSdk,
                "--templates-dir", cliTpl,
                "--repo-root", fixture.RepoDir,
                "--out", fixture.CreateArtifactDir("priority-cli"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: envWithProcessOverrides);

        Assert.Equal(0, cliResult.ExitCode);
        Assert.Contains("version 17.0.1", cliResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("cli:--jdk-home", cliResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("cli:--android-sdk", cliResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("cli:--templates-dir", cliResult.StdOut, StringComparison.Ordinal);

        // 2. Explicit CLI bad path fails closed (never falls back to env)
        var cliBadResult = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--jdk-home", Path.Combine(fixture.RootDir, "nonexistent-jdk"),
                "--android-sdk", cliSdk,
                "--templates-dir", cliTpl,
                "--repo-root", fixture.RepoDir,
                "--out", fixture.CreateArtifactDir("priority-cli-bad"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: envWithProcessOverrides);

        Assert.Equal(1, cliBadResult.ExitCode);
        Assert.Contains("cli:--jdk-home", cliBadResult.StdOut, StringComparison.Ordinal);

        // 3. Process env wins over .env.local
        var envResult = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--repo-root", fixture.RepoDir,
                "--out", fixture.CreateArtifactDir("priority-env"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: envWithProcessOverrides);

        Assert.Equal(0, envResult.ExitCode);
        Assert.Contains("version 17.0.2", envResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:JAVA_HOME", envResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:ANDROID_HOME", envResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:GODOT_TEMPLATES_DIR", envResult.StdOut, StringComparison.Ordinal);

        // 4. .env.local wins when process env is unset (including ANDROID_SDK_ROOT alias)
        var envLocalOnly = CreateCleanAndroidEnv(fixture, disableEnvLocal: false);
        var localEnvResult = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--repo-root", fixture.RepoDir,
                "--out", fixture.CreateArtifactDir("priority-local-env"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: envLocalOnly);

        Assert.Equal(0, localEnvResult.ExitCode);
        Assert.Contains("version 17.0.3", localEnvResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:JAVA_HOME", localEnvResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:ANDROID_SDK_ROOT", localEnvResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:GODOT_TEMPLATES_DIR", localEnvResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void AndroidDoctor_AutoDetectsAndroidStudioDefaultSdkAndJbr_WhenNoEnvConfigured()
    {
        using var fixture = new FakeRepoFixture();
        var env = CreateCleanAndroidEnv(fixture);

        var isoHome = env["USERPROFILE"]!;
        var isoLocalAppData = env["LOCALAPPDATA"]!;
        var isoAppData = env["APPDATA"]!;
        var isoProgramFiles = env["ProgramFiles"]!;
        var isoXdgData = env["XDG_DATA_HOME"]!;

        string studioJbrDir;
        string studioSdkDir;
        string defaultTemplatesDir;

        if (OperatingSystem.IsWindows())
        {
            studioJbrDir = Path.Combine(isoLocalAppData, "Programs", "Android Studio", "jbr");
            studioSdkDir = Path.Combine(isoLocalAppData, "Android", "Sdk");
            defaultTemplatesDir = Path.Combine(isoAppData, "Godot", "export_templates", PinnedTemplateVersion);
        }
        else if (OperatingSystem.IsMacOS())
        {
            studioJbrDir = Path.Combine(isoHome, "Applications", "Android Studio.app", "Contents", "jbr", "Contents", "Home");
            studioSdkDir = Path.Combine(isoHome, "Library", "Android", "sdk");
            defaultTemplatesDir = Path.Combine(isoHome, "Library", "Application Support", "Godot", "export_templates", PinnedTemplateVersion);
        }
        else
        {
            studioJbrDir = Path.Combine(isoHome, "android-studio", "jbr");
            studioSdkDir = Path.Combine(isoHome, "Android", "Sdk");
            defaultTemplatesDir = Path.Combine(isoXdgData, "godot", "export_templates", PinnedTemplateVersion);
        }

        CreateFakeJdk(studioJbrDir, "openjdk version \"17.0.10\" 2024-01-16");
        CreateFakeAndroidSdk(studioSdkDir);
        CreateFakeTemplates(defaultTemplatesDir);

        var outDir = fixture.CreateArtifactDir("android-studio-autodetect");
        var result = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");
        Assert.Contains("default:android-studio-jbr", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("default:android-studio-sdk", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("default:godot-templates", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Result: READY", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void AndroidDoctor_LightweightCliToolchainWithoutAndroidStudio_PassesViaPathAndEnv()
    {
        using var fixture = new FakeRepoFixture();
        var temurinDir = CreateFakeJdk(Path.Combine(fixture.RootDir, "temurin-17"), "openjdk version \"17.0.13\" 2024-10-15");
        var cliSdkDir = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "cli-android-sdk"));
        var templatesDir = CreateFakeTemplates(Path.Combine(fixture.RootDir, "godot-templates"));

        var env = CreateCleanAndroidEnv(
            fixture,
            extra: new Dictionary<string, string?>
            {
                ["PATH"] = Path.Combine(temurinDir, "bin"),
                ["ANDROID_HOME"] = cliSdkDir,
                ["GODOT_TEMPLATES_DIR"] = templatesDir,
            });

        var result = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--repo-root", fixture.RepoDir,
                "--out", fixture.CreateArtifactDir("lightweight-cli"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");
        Assert.Contains("default:path", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:ANDROID_HOME", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("env:GODOT_TEMPLATES_DIR", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Result: READY", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void AndroidDoctor_WrongJdkVersionOrJreOnly_FailsClosedWithRedactedDiagnosticsAndGuidance()
    {
        using var fixture = new FakeRepoFixture();
        var jdk21Dir = CreateFakeJdk(Path.Combine(fixture.RootDir, "jdk-21"), "openjdk version \"21.0.4\" 2024-07-16");
        var jreOnlyDir = CreateFakeJdk(Path.Combine(fixture.RootDir, "jre-17"), "openjdk version \"17.0.12\" 2024-07-16", includeJavac: false);
        var sdkDir = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "sdk"));
        var templatesDir = CreateFakeTemplates(Path.Combine(fixture.RootDir, "templates"));
        var env = CreateCleanAndroidEnv(fixture);

        var outJdk21 = fixture.CreateArtifactDir("fail-jdk21");
        var res21 = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--jdk-home", jdk21Dir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outJdk21,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, res21.ExitCode);
        Assert.Contains("JDK version mismatch", res21.StdOut, StringComparison.Ordinal);
        Assert.Contains("JAVA_HOME", res21.StdOut, StringComparison.Ordinal);
        Assert.Contains("Result: NOT READY", res21.StdOut, StringComparison.Ordinal);
        AssertNoHostUserProfileLeak(res21.StdOut);
        AssertNoHostUserProfileLeak(res21.StdErr);

        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outJdk21, "run-summary.json"))))
        {
            Assert.Equal("failed", doc.RootElement.GetProperty("status").GetString());
            AssertNoHostUserProfileLeak(doc.RootElement.GetProperty("errorMsg").GetString() ?? string.Empty);
        }

        var resJre = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--jdk-home", jreOnlyDir,
                "--android-sdk", sdkDir,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", fixture.CreateArtifactDir("fail-jre"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, resJre.ExitCode);
        Assert.Contains("javac", resJre.StdOut, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AndroidDoctor_MissingSdkArtifactsAndTemplates_FailsClosedWithCliGuidance()
    {
        using var fixture = new FakeRepoFixture();
        var jdkDir = CreateFakeJdk(Path.Combine(fixture.RootDir, "jdk-17"));
        var partialSdkDir = CreateFakeAndroidSdk(
            Path.Combine(fixture.RootDir, "partial-sdk"),
            includePlatform36: false,
            includeBuildTools: true,
            includePlatformTools: false,
            buildToolsVersion: "35.0.0");
        var badTemplatesDir = CreateFakeTemplates(
            Path.Combine(fixture.RootDir, "bad-templates"),
            versionText: "4.6.0.stable.mono",
            includeAndroidSource: false);
        var env = CreateCleanAndroidEnv(fixture);

        var outDir = fixture.CreateArtifactDir("fail-partial");
        var result = PalCliProcessRunner.RunCli(
            [
                "android", "doctor",
                "--jdk-home", jdkDir,
                "--android-sdk", partialSdkDir,
                "--templates-dir", badTemplatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Missing platforms/android-36/android.jar", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Missing build-tools/36.1.0", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Missing platform-tools/adb", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("android_source.zip", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("sdkmanager \"platforms;android-36\" \"build-tools;36.1.0\" \"platform-tools\"", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("make godot-install-templates", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("no automatic downloads performed", result.StdOut, StringComparison.OrdinalIgnoreCase);

        AssertNoHostUserProfileLeak(result.StdOut);
        AssertNoHostUserProfileLeak(result.StdErr);

        // Verify read-only: did not create missing directories/files
        Assert.False(Directory.Exists(Path.Combine(partialSdkDir, "platforms", "android-36")));
        Assert.False(Directory.Exists(Path.Combine(partialSdkDir, "build-tools", "36.1.0")));
    }

    [Fact]
    public async Task AndroidToolchain_ReusableProbeAndEnsureReady_ReturnsResolvedPathsAndThrowsOnFailure()
    {
        using var fixture = new FakeRepoFixture();
        var jdkDir = CreateFakeJdk(Path.Combine(fixture.RootDir, "jdk-17"));
        var sdkDir = CreateFakeAndroidSdk(Path.Combine(fixture.RootDir, "sdk"));
        var templatesDir = CreateFakeTemplates(Path.Combine(fixture.RootDir, "templates"));
        var redactor = new LogPathRedactor(worktreeRoot: fixture.RepoDir, homeRoot: fixture.RootDir, caseInsensitive: OperatingSystem.IsWindows());

        var report = await AndroidToolchain.EnsureReadyAsync(
            new AndroidToolchainProbeOptions(
                JdkHome: jdkDir,
                AndroidSdkRoot: sdkDir,
                TemplatesDir: templatesDir,
                WorkingDirectory: fixture.RepoDir),
            redactor);

        Assert.True(report.IsReady);
        Assert.Equal(Path.GetFullPath(jdkDir), report.JdkHome);
        Assert.Equal("17.0.12", report.JdkVersion);
        Assert.Equal(Path.GetFullPath(sdkDir), report.AndroidSdkRoot);
        Assert.NotNull(report.AdbPath);
        Assert.True(File.Exists(report.AdbPath));
        Assert.Equal(Path.GetFullPath(templatesDir), report.TemplatesDir);
        Assert.All(report.Checks, c => Assert.StartsWith("<home>/", c.RedactedPath, StringComparison.Ordinal));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => AndroidToolchain.EnsureReadyAsync(
            new AndroidToolchainProbeOptions(
                JdkHome: Path.Combine(fixture.RootDir, "missing-jdk"),
                AndroidSdkRoot: sdkDir,
                TemplatesDir: templatesDir,
                WorkingDirectory: fixture.RepoDir),
            redactor));

        Assert.Contains("Android toolchain check failed", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.RootDir, ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
