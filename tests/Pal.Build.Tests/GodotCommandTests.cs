using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class GodotCommandTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const string PinnedVersion = "4.7.2.stable.mono.official.ed1daf0bf";
    private const string PinnedTemplateVersion = "4.7.2.stable.mono";

    private static string WriteFakeGodot(
        FakeRepoFixture fixture,
        string subDir = "godot",
        string versionOutput = PinnedVersion,
        int exitCode = 0,
        bool dumpIsolationEnv = false)
    {
        var godotDir = Path.Combine(fixture.RootDir, subDir);
        Directory.CreateDirectory(godotDir);

        if (OperatingSystem.IsWindows())
        {
            var exePath = Path.Combine(godotDir, "godot-mono.console.cmd");
            var lines = new List<string>
            {
                "@echo off",
                "setlocal",
                ">> \"%PAL_TEST_CALLS_LOG%\" echo godot %*",
            };
            if (dumpIsolationEnv)
            {
                lines.Add(">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:APPDATA=%APPDATA%");
                lines.Add(">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:LOCALAPPDATA=%LOCALAPPDATA%");
                lines.Add(">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:XDG_DATA_HOME=%XDG_DATA_HOME%");
                lines.Add(">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:PAL_CACHE_DIR=%PAL_CACHE_DIR%");
            }
            lines.Add("if \"%~1\"==\"--version\" (");
            lines.Add($"  echo {versionOutput}");
            lines.Add($"  exit /b {exitCode}");
            lines.Add(")");
            lines.Add($"exit /b {exitCode}");

            FakeRepoFixture.WriteFile(exePath, string.Join("\r\n", lines) + "\r\n");
            return exePath;
        }
        else
        {
            var exePath = Path.Combine(godotDir, "godot-mono");
            var lines = new List<string>
            {
                "#!/usr/bin/env sh",
                "printf 'godot %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"",
            };
            if (dumpIsolationEnv)
            {
                lines.Add("printf 'ENV:APPDATA=%s\\n' \"${APPDATA:-}\" >> \"$PAL_TEST_CALLS_LOG\"");
                lines.Add("printf 'ENV:LOCALAPPDATA=%s\\n' \"${LOCALAPPDATA:-}\" >> \"$PAL_TEST_CALLS_LOG\"");
                lines.Add("printf 'ENV:XDG_DATA_HOME=%s\\n' \"${XDG_DATA_HOME:-}\" >> \"$PAL_TEST_CALLS_LOG\"");
                lines.Add("printf 'ENV:PAL_CACHE_DIR=%s\\n' \"${PAL_CACHE_DIR:-}\" >> \"$PAL_TEST_CALLS_LOG\"");
            }
            lines.Add("if [ \"$1\" = \"--version\" ]; then");
            lines.Add($"  printf '%s\\n' '{versionOutput}'");
            lines.Add($"  exit {exitCode}");
            lines.Add("fi");
            lines.Add($"exit {exitCode}");

            FakeRepoFixture.WriteFile(exePath, string.Join("\n", lines) + "\n");
            File.SetUnixFileMode(
                exePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            return exePath;
        }
    }

    private static string ComputeSha512Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA512.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    [Fact]
    public async Task GodotLocate_ValidFakeGodot_PrintsPathAndVersionAndPersistsSummary()
    {
        using var fixture = new FakeRepoFixture();
        var fakeGodot = WriteFakeGodot(fixture);
        var outDir = fixture.CreateArtifactDir("godot-locate-pass");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "locate", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir, "--json"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains($"{Path.GetFullPath(fakeGodot)} ({PinnedVersion})", result.StdOut, StringComparison.Ordinal);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("godot locate", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task GodotLocate_VersionMismatch_FailsClosedWithErrorSummary()
    {
        using var fixture = new FakeRepoFixture();
        var fakeGodot = WriteFakeGodot(fixture, versionOutput: "4.6.0.stable.mono.official.000000000");
        var outDir = fixture.CreateArtifactDir("godot-locate-bad-ver");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "locate", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("version mismatch", result.StdErr, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json")));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("_sc_")]
    [InlineData("._sc_")]
    public async Task GodotLocate_SelfContainedMarker_FailsClosedBeforeInvokingGodot(string markerFile)
    {
        using var fixture = new FakeRepoFixture();
        var fakeGodot = WriteFakeGodot(fixture, subDir: $"godot-{markerFile}");
        FakeRepoFixture.WriteFile(Path.Combine(Path.GetDirectoryName(fakeGodot)!, markerFile), string.Empty);
        var outDir = fixture.CreateArtifactDir($"godot-sc-{markerFile}");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "locate", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("self-contained", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user://", result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
    }

    [Fact]
    public async Task GodotImport_RunsLintAcquiresEngineLockIsolatesUserEnvAndImportsBothProjects()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var fakeGodot = WriteFakeGodot(fixture, dumpIsolationEnv: true);

        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "project.godot"), "config_version=5\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests", "Pal.Game.Tests", "project.godot"), "config_version=5\n");

        var lockPath = Path.Combine(fixture.RootDir, "import-engine.lock");
        var outDir = fixture.CreateArtifactDir("godot-import-pass");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_ENGINE_LOCK_PATH"] = lockPath,
            ["PAL_WORKTREE_LOCK_HELD_PATH"] = null,
            ["PAL_WORKTREE_LOCK_TOKEN"] = null,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "import", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Contains(calls, c => c.StartsWith("dotnet build ", StringComparison.Ordinal) && c.Contains("Pal.Game.Tests.csproj", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains("--headless --path ", StringComparison.Ordinal) && c.Contains("Pal.Game", StringComparison.Ordinal) && c.Contains("--editor --import", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains("--headless --path ", StringComparison.Ordinal) && c.Contains("Pal.Game.Tests", StringComparison.Ordinal) && c.Contains("--editor --import", StringComparison.Ordinal));

        var expectedIsoBase = Path.GetFullPath(Path.Combine(fixture.RepoDir, ".artifacts", "pal", "user-home"));
        Assert.Contains(calls, c => c.Contains($"ENV:APPDATA={Path.Combine(expectedIsoBase, "appdata")}", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains($"ENV:XDG_DATA_HOME={Path.Combine(expectedIsoBase, "xdg-data")}", StringComparison.Ordinal));

        // Engine lock sidecar cleaned up after command exits
        Assert.False(File.Exists(lockPath + ".owner.json"));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json")));
        Assert.Equal("godot import", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task GodotImport_CrossProcessEngineLockContention_FailsClosedBeforeRunningGodot()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var fakeGodot = WriteFakeGodot(fixture);
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "project.godot"), "config_version=5\n");

        var lockPath = Path.Combine(fixture.RootDir, "busy-engine.lock");
        var holder = new CrossProcessLockHolder(lockPath, ownerLabel: "busy-peer");
        await holder.RunAsync(async () =>
        {
            var outDir = fixture.CreateArtifactDir("godot-import-busy");
            var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_ENGINE_LOCK_PATH"] = lockPath,
                ["PAL_WORKTREE_LOCK_HELD_PATH"] = null,
                ["PAL_WORKTREE_LOCK_TOKEN"] = null,
            });

            var result = await PalCliProcessRunner.RunInProcessAsync(
                ["godot", "import", "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir, "--out", outDir],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: env);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Worktree engine serial lock is already held", result.StdErr, StringComparison.Ordinal);
            Assert.Contains($"pid={holder.Pid}", result.StdErr, StringComparison.Ordinal);
            Assert.Contains("owner=busy-peer", result.StdErr, StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.ReadCalls(), c => c.StartsWith("godot ", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task GodotInstall_ExistingDestination_FailsClosedWithoutNetwork()
    {
        using var fixture = new FakeRepoFixture();
        var existingDest = Path.Combine(fixture.RootDir, "existing-godot");
        Directory.CreateDirectory(existingDest);
        var outDir = fixture.CreateArtifactDir("godot-install-existing");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "install", "--destination", existingDest, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Use a new destination directory", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GodotInstall_BadArchiveSha512_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        var badZip = Path.Combine(fixture.RootDir, "bad-godot.zip");
        File.WriteAllText(badZip, "not-a-valid-godot-archive", Utf8NoBom);
        var destDir = Path.Combine(fixture.RootDir, "new-godot-dest");
        var outDir = fixture.CreateArtifactDir("godot-install-bad-sha");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "install", "--platform", "win64", "--destination", destDir, "--archive", badZip, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("SHA512", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GodotToolchain_InstallGodotAsync_VerifiesSha512ExtractsAndAppendsGithubEnv()
    {
        using var fixture = new FakeRepoFixture();
        var stageDir = Path.Combine(fixture.RootDir, "zip-stage");
        var innerDir = Path.Combine(stageDir, "Godot_v4.7.2-stable_mono_win64");
        Directory.CreateDirectory(innerDir);
        File.WriteAllText(Path.Combine(innerDir, "Godot_v4.7.2-stable_mono_win64_console.exe"), "fake-exe", Utf8NoBom);

        var archivePath = Path.Combine(fixture.RootDir, "synthetic-godot.zip");
        ZipFile.CreateFromDirectory(stageDir, archivePath);
        var expectedSha = ComputeSha512Hex(archivePath);

        var destDir = Path.Combine(fixture.RootDir, "installed-godot");
        var githubEnvFile = Path.Combine(fixture.RootDir, "github.env");
        var prevGithubEnv = Environment.GetEnvironmentVariable("GITHUB_ENV");
        Environment.SetEnvironmentVariable("GITHUB_ENV", githubEnvFile);
        try
        {
            var spec = new GodotPackageSpec(
                Platform: "win64",
                AssetName: "synthetic-godot.zip",
                Sha512: expectedSha,
                ExecutablePattern: "*console.exe",
                NeedsChmod: false);

            var installedExe = await GodotToolchain.InstallGodotAsync(
                destination: destDir,
                platform: "win64",
                archivePath: archivePath,
                packageSpecOverride: spec);

            Assert.True(File.Exists(installedExe));
            Assert.EndsWith("Godot_v4.7.2-stable_mono_win64_console.exe", installedExe, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(githubEnvFile));
            Assert.Contains($"GODOT_BIN={installedExe}", File.ReadAllText(githubEnvFile, Utf8NoBom), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_ENV", prevGithubEnv);
        }
    }

    [Fact]
    public async Task GodotInstallTemplates_CompleteDirSkipsIdempotentlyAndBadArchiveFailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        var readyDir = Path.Combine(fixture.RootDir, "templates-ready", PinnedTemplateVersion);
        Directory.CreateDirectory(readyDir);
        FakeRepoFixture.WriteFile(Path.Combine(readyDir, "version.txt"), PinnedTemplateVersion + "\n");
        FakeRepoFixture.WriteFile(Path.Combine(readyDir, "windows_release_x86_64.exe"), "stub");
        FakeRepoFixture.WriteFile(Path.Combine(readyDir, "windows_debug_x86_64.exe"), "stub");
        FakeRepoFixture.WriteFile(Path.Combine(readyDir, "windows_release_x86_64_console.exe"), "stub");
        FakeRepoFixture.WriteFile(Path.Combine(readyDir, "windows_debug_x86_64_console.exe"), "stub");

        var outDir = fixture.CreateArtifactDir("godot-tpl-idem");
        var env = fixture.CreateIsolatedEnv();

        var idemResult = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "install-templates", "--destination", readyDir, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, idemResult.ExitCode);
        Assert.Contains(Path.GetFullPath(readyDir), idemResult.StdOut, StringComparison.Ordinal);

        // Bad archive fails closed without leaving partial destination
        var badTpz = Path.Combine(fixture.RootDir, "bad.tpz");
        File.WriteAllText(badTpz, "corrupt-tpz", Utf8NoBom);
        var failDest = Path.Combine(fixture.RootDir, "templates-fail", PinnedTemplateVersion);
        var failOut = fixture.CreateArtifactDir("godot-tpl-bad");

        var badResult = await PalCliProcessRunner.RunInProcessAsync(
            ["godot", "install-templates", "--destination", failDest, "--archive", badTpz, "--repo-root", fixture.RepoDir, "--out", failOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, badResult.ExitCode);
        Assert.Contains("SHA512", badResult.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(failDest));
    }

    [Fact]
    public async Task GodotToolchain_InstallExportTemplatesAsync_AtomicallyInstallsVerifiedArchive()
    {
        using var fixture = new FakeRepoFixture();
        var stageDir = Path.Combine(fixture.RootDir, "tpz-stage");
        var templatesSub = Path.Combine(stageDir, "templates");
        Directory.CreateDirectory(templatesSub);
        FakeRepoFixture.WriteFile(Path.Combine(templatesSub, "version.txt"), PinnedTemplateVersion + "\n");
        FakeRepoFixture.WriteFile(Path.Combine(templatesSub, "windows_release_x86_64.exe"), "rel");
        FakeRepoFixture.WriteFile(Path.Combine(templatesSub, "windows_debug_x86_64.exe"), "dbg");
        FakeRepoFixture.WriteFile(Path.Combine(templatesSub, "windows_release_x86_64_console.exe"), "rel-c");
        FakeRepoFixture.WriteFile(Path.Combine(templatesSub, "windows_debug_x86_64_console.exe"), "dbg-c");

        var tpzPath = Path.Combine(fixture.RootDir, "synthetic.tpz");
        ZipFile.CreateFromDirectory(stageDir, tpzPath);
        var expectedSha = ComputeSha512Hex(tpzPath);

        var targetDir = Path.Combine(fixture.RootDir, "installed-templates", PinnedTemplateVersion);
        var spec = new GodotTemplateSpec(
            VersionDirName: PinnedTemplateVersion,
            AssetName: "synthetic.tpz",
            Sha512: expectedSha);

        var installed = await GodotToolchain.InstallExportTemplatesAsync(
            destination: targetDir,
            archivePath: tpzPath,
            force: false,
            templateSpecOverride: spec);

        Assert.Equal(Path.GetFullPath(targetDir), installed);
        Assert.True(GodotToolchain.IsCompleteExportTemplatesDirectory(targetDir));
    }
}
