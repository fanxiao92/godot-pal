using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pal.Build.Assets;
using Pal.Build.Core;
using Pal.Build.Packaging;
using Pal.Build.Tests.Fixtures;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class FakeConsoleExeFixture : IAsyncLifetime
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _rootDir = Path.Combine(Path.GetTempPath(), $"pal-fake-console-{Guid.NewGuid():N}");

    public async Task InitializeAsync()
    {
        var projDir = Path.Combine(_rootDir, "proj");
        Directory.CreateDirectory(projDir);
        Directory.CreateDirectory(OutputDir);

        var csproj = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>Pal.Game.console</AssemblyName>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <UseAppHost>true</UseAppHost>
              </PropertyGroup>
            </Project>
            """;

        var programCs = """
            using System.IO.Pipes;

            if (Environment.GetEnvironmentVariable("PAL_FAKE_HOLD_EXPORT") is { } game)
            {
                if (args is ["--version"])
                {
                    Console.WriteLine("4.7.2.stable.mono.official.ed1daf0bf");
                    return 0;
                }
                if (args is ["--headless", "--path", _, "--editor", "--import"]) return 0;
                if (args is not ["--headless", "--path", _, "--export-release", "Windows Desktop", _] || args[2] != game)
                    return 96;

                var preset = Path.Combine(game, "export_presets.cfg");
                File.Delete(preset);
                Directory.CreateDirectory(preset);
                Console.WriteLine($"export stdout {game}");
                Console.Error.WriteLine($"export stderr {game}");
                using var pipe = new NamedPipeClientStream(".", Environment.GetEnvironmentVariable("PAL_PROCESS_FIXTURE_PIPE")!,
                    PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                // The packager's minimum execution timeout is 30s; controller EOF also releases a stranded fixture.
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                await pipe.ConnectAsync(2000, stop.Token);
                var signal = new byte[1];
                await pipe.ReadExactlyAsync(signal, stop.Token);
                if (signal[0] != 'G') return 95;
                using var lease = new FileStream(Environment.GetEnvironmentVariable("PAL_PROCESS_FIXTURE_LEASE")!,
                    FileMode.CreateNew, FileAccess.Write, FileShare.None);
                try { await pipe.ReadAsync(signal, stop.Token); }
                catch (OperationCanceledException) { }
                finally { lease.WriteByte(1); }
                return 94;
            }

            var mode = Environment.GetEnvironmentVariable("PAL_FAKE_SMOKE_MODE") ?? "pass";
            var packDir = Environment.GetEnvironmentVariable("PAL_ASSETS_PACK_DIR");
            if (!string.IsNullOrEmpty(packDir))
            {
                Console.Error.WriteLine($"ERR: PAL_ASSETS_PACK_DIR was not removed ({packDir})");
                return 99;
            }

            var isoProbe = OperatingSystem.IsWindows()
                ? Environment.GetEnvironmentVariable("APPDATA")
                : Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrEmpty(isoProbe) || !isoProbe.Contains("user-home", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"ERR: isolated user:// env not applied ({isoProbe})");
                return 98;
            }

            if (args.Length == 1 && args[0] == "--version")
            {
                if (mode == "fail-smoke3-version")
                {
                    Console.WriteLine("4.6.0.stable.mono.official.000000000");
                    return 0;
                }
                if (mode == "fail-smoke3-exit")
                {
                    Console.WriteLine("4.7.2.stable.mono.official.ed1daf0bf");
                    return 2;
                }
                Console.WriteLine("4.7.2.stable.mono.official.ed1daf0bf");
                return 0;
            }

            if (args.Length == 3 && args[0] == "--headless" && args[1] == "--quit-after")
            {
                if (mode == "fail-embedded-exit")
                {
                    Console.WriteLine("PAL_WORLD_MANIFEST_LOADED:res://Assets/World/WorldManifest.res; scene=1; map=1; language=zh-CN");
                    Console.WriteLine("PAL_GAME_READY:Core ready");
                    return 1;
                }
                if (mode == "fail-embedded-marker")
                {
                    Console.WriteLine("booted without marker");
                    return 0;
                }
                Console.WriteLine("PAL_WORLD_MANIFEST_LOADED:res://Assets/World/WorldManifest.res; scene=1; map=1; language=zh-CN");
                Console.WriteLine("PAL_GAME_READY:Core ready");
                return 0;
            }

            if (args.Length == 1 && args[0] == "--headless")
            {
                if (mode == "fail-smoke1-exit")
                {
                    Console.Error.WriteLine("Missing required external asset pack: pal-assets.pck");
                    return 0;
                }
                if (mode == "fail-smoke1-stderr")
                {
                    Console.Error.WriteLine("unrelated failure");
                    return 1;
                }
                Console.Error.WriteLine("Missing required external asset pack: pal-assets.pck");
                return 1;
            }

            if (args.Contains("--unknown-smoke-flag", StringComparer.Ordinal))
            {
                if (mode == "fail-smoke2-exit")
                {
                    Console.Error.WriteLine("Startup failed (mode=launch, assets-root=res://Assets): Unsupported launch arguments. Only --assets-pck-dir <dir> is accepted.");
                    return 0;
                }
                if (mode == "fail-smoke2-missing-assets")
                {
                    Console.Error.WriteLine("Missing required external asset pack: pal-assets.pck (Unsupported launch arguments, --assets-pck-dir)");
                    return 1;
                }
                if (mode == "fail-smoke2-echoed-flag")
                {
                    Console.Error.WriteLine("Unsupported launch arguments: --unknown-smoke-flag. Only --assets-pck-dir <dir> is accepted.");
                    return 1;
                }
                if (mode == "fail-smoke2-stderr")
                {
                    Console.Error.WriteLine("generic failure");
                    return 1;
                }
                Console.Error.WriteLine("Startup failed (mode=launch, assets-root=res://Assets): Unsupported launch arguments. Only --assets-pck-dir <dir> is accepted.");
                return 1;
            }

            Console.Error.WriteLine($"Unexpected args: {string.Join(' ', args)}");
            return 97;
            """;

        File.WriteAllText(Path.Combine(projDir, "Pal.Game.console.csproj"), csproj, Utf8NoBom);
        File.WriteAllText(Path.Combine(projDir, "Program.cs"), programCs, Utf8NoBom);

        var buildRes = await PalCliProcessRunner.RunProcessAsync(
            PalCliProcessRunner.GetRealDotnetPath(),
            ["build", Path.Combine(projDir, "Pal.Game.console.csproj"), "-c", "Release", "-o", OutputDir, "--nologo", "-v", "quiet", "--disable-build-servers"],
            projDir,
            timeout: TimeSpan.FromSeconds(120));
        if (buildRes.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Failed to build fake Pal.Game.console.exe (exit {buildRes.ExitCode}):\n{buildRes.StdOut}\n{buildRes.StdErr}");
        }

        if (!OperatingSystem.IsWindows())
        {
            var unixHost = Path.Combine(OutputDir, "Pal.Game.console");
            var exeAlias = Path.Combine(OutputDir, "Pal.Game.console.exe");
            File.Copy(unixHost, exeAlias, overwrite: true);
            File.SetUnixFileMode(
                exeAlias,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    public string OutputDir => Path.Combine(_rootDir, "out");

    public Task DisposeAsync()
    {
        TestCleanupHelper.TryDeleteDirectory(_rootDir);
        return Task.CompletedTask;
    }
}

[Collection("PalEnvSerial")]
public sealed class PackageWin64Tests : IClassFixture<FakeConsoleExeFixture>
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const string PinnedVersion = "4.7.2.stable.mono.official.ed1daf0bf";
    private const string PinnedTemplateVersion = "4.7.2.stable.mono";

    private readonly FakeConsoleExeFixture _fakeConsole;

    public PackageWin64Tests(FakeConsoleExeFixture fakeConsole)
    {
        _fakeConsole = fakeConsole;
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("v1..2")]
    [InlineData("bad version")]
    [InlineData("-leading-dash")]
    [InlineData("v1/2")]
    [InlineData("   ")]
    public async Task PackageWin64_InvalidVersion_FailsClosedBeforeInvokingDotnetOrGodot(string badVersion)
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var outDir = fixture.CreateArtifactDir("pkg-invalid-ver");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["package", "win64", "--version", badVersion, "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Invalid --version", result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath), $"Expected run-summary.json at {summaryPath}");
        AssertNoUtf8Bom(summaryPath);

        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Utf8NoBom));
        Assert.Equal("package win64", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        Assert.Contains("Invalid --version", doc.RootElement.GetProperty("errorMsg").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PackageWin64_HappyPath_RunsReleaseLintExportsZipsAuditsHashesAndPassesAllThreeSmokes()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-happy");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_CONSOLE_DIR"] = _fakeConsole.OutputDir,
            ["PAL_FAKE_SMOKE_MODE"] = "pass",
            ["PAL_ASSETS_PACK_DIR"] = Path.Combine(fixture.RootDir, "should-be-stripped"),
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--version", "v1.2.3-rc.1",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
                "--json",
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");

        var calls = fixture.ReadCalls();
        // 1. Release resource lint
        Assert.Contains(calls, c => c.Contains("build", StringComparison.Ordinal)
            && c.Contains("Pal.Game.Tests.csproj", StringComparison.Ordinal)
            && c.Contains("--configuration Release", StringComparison.Ordinal)
            && c.Contains("WarningsAsErrors=PAL0007", StringComparison.Ordinal));
        // 2. Godot import & export with ephemeral Pal.Game.sln and MSBuild isolation env vars
        Assert.Contains(calls, c => c.StartsWith("godot ", StringComparison.Ordinal) && c.Contains("--editor --import", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.StartsWith("godot ", StringComparison.Ordinal) && c.Contains("--export-release", StringComparison.Ordinal));
        Assert.Contains(calls, c => c == "EXPORT_SLN_EXISTS=1");
        Assert.Contains(calls, c => c == "EXPORT_MSBUILD_SERVER=1");
        Assert.Contains(calls, c => c == "EXPORT_NODEREUSE=1");
        Assert.Contains(calls, c => c == "EXPORT_SHARED=false");
        // Ephemeral Pal.Game.sln must be cleaned up after export
        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Pal.Game.sln")));
        // 3. Release dotnet builds + audit-shell-package
        Assert.Contains(calls, c => c.Contains("Pal.Game.csproj", StringComparison.Ordinal) && c.Contains("-c Release", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains("Pal.Extract.csproj", StringComparison.Ordinal) && c.Contains("-c Release", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.Contains("audit-shell-package", StringComparison.Ordinal));

        // 4. Published artifacts: zip, pck-manifest.txt, SHA256SUMS.txt, run-summary.json
        var zipFileName = "godot-pal-v1.2.3-rc.1-win-x64-engine.zip";
        var zipPath = Path.Combine(outDir, zipFileName);
        var manifestPath = Path.Combine(outDir, "pck-manifest.txt");
        var shaPath = Path.Combine(outDir, "SHA256SUMS.txt");
        var summaryPath = Path.Combine(outDir, "run-summary.json");

        Assert.True(File.Exists(zipPath), $"Missing zip: {zipPath}");
        Assert.True(File.Exists(manifestPath), $"Missing manifest: {manifestPath}");
        Assert.True(File.Exists(shaPath), $"Missing SHA256SUMS.txt: {shaPath}");
        Assert.True(File.Exists(summaryPath), $"Missing run-summary.json: {summaryPath}");

        AssertNoUtf8Bom(shaPath);
        AssertNoUtf8Bom(summaryPath);

        // Verify SHA256SUMS.txt exact format & hash match
        var expectedSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipPath))).ToLowerInvariant();
        var shaText = File.ReadAllText(shaPath, Utf8NoBom);
        Assert.Equal($"{expectedSha}  {zipFileName}\n", shaText);
        Assert.Matches(new Regex(@"^[0-9a-f]{64}  godot-pal-v1\.2\.3-rc\.1-win-x64-engine\.zip\n$"), shaText);

        // Verify zip contents including README-ASSETS.txt (UTF-8 no BOM)
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var readmeEntry = archive.GetEntry("godot-pal-v1.2.3-rc.1-win-x64/README-ASSETS.txt");
            Assert.NotNull(readmeEntry);
            using var ms = new MemoryStream();
            using (var s = readmeEntry!.Open())
            {
                s.CopyTo(ms);
            }

            var readmeBytes = ms.ToArray();
            Assert.False(readmeBytes.Length >= 3 && readmeBytes[0] == 0xEF && readmeBytes[1] == 0xBB && readmeBytes[2] == 0xBF);
            var readmeText = Utf8NoBom.GetString(readmeBytes);
            Assert.Contains("godot-pal (v1.2.3-rc.1)", readmeText, StringComparison.Ordinal);
            Assert.Contains("pal-assets.pck", readmeText, StringComparison.Ordinal);
            Assert.Contains("pal-audio.pck", readmeText, StringComparison.Ordinal);
            Assert.NotNull(archive.GetEntry("godot-pal-v1.2.3-rc.1-win-x64/Pal.Game.console.exe"));
        }

        // Verify run-summary.json status and no leaked absolute paths
        var summaryRaw = File.ReadAllText(summaryPath, Utf8NoBom);
        Assert.DoesNotContain(fixture.RootDir, summaryRaw, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(summaryRaw);
        Assert.Equal("package win64", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("fail-smoke1-exit", "Smoke 1 failed")]
    [InlineData("fail-smoke1-stderr", "Smoke 1 failed")]
    [InlineData("fail-smoke2-exit", "Smoke 2 failed")]
    [InlineData("fail-smoke2-missing-assets", "Smoke 2 failed")]
    [InlineData("fail-smoke2-echoed-flag", "Smoke 2 failed")]
    [InlineData("fail-smoke2-stderr", "Smoke 2 failed")]
    [InlineData("fail-smoke3-version", "Smoke 3 failed")]
    [InlineData("fail-smoke3-exit", "Smoke 3 failed")]
    public async Task PackageWin64_SmokeFailure_FailsClosedWithErrorSummary(string smokeMode, string expectedDiagnostic)
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir($"pkg-{smokeMode}");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_CONSOLE_DIR"] = _fakeConsole.OutputDir,
            ["PAL_FAKE_SMOKE_MODE"] = smokeMode,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--version", "v1.0.0-smoke",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(expectedDiagnostic, result.StdErr, StringComparison.Ordinal);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        AssertNoUtf8Bom(summaryPath);
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Utf8NoBom));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        Assert.Contains(expectedDiagnostic, doc.RootElement.GetProperty("errorMsg").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PackageWin64_GodotExportErrorOutput_FailsClosedAndCleansUpEphemeralSln()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-export-err");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_CONSOLE_DIR"] = _fakeConsole.OutputDir,
            ["PAL_FAKE_EXPORT_ERROR"] = "1",
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--version", "v1.0.0-err",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Godot headless export failed", result.StdErr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Pal.Game.sln")));
    }

    [Fact]
    public async Task PackageWin64_MissingExportTemplates_FailsClosedBeforeGodotImport()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var emptyTemplatesDir = Path.Combine(fixture.RootDir, "templates-empty");
        Directory.CreateDirectory(emptyTemplatesDir);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-no-tpl");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--version", "v1.0.0-notpl",
                "--godot-path", fakeGodot,
                "--templates-dir", emptyTemplatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("export templates", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fixture.ReadCalls(), c => c.Contains("--editor --import", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, 0, "v0.0.0-dev.abc1234")]
    [InlineData(false, 0, "v0.0.0-dev.local")]
    [InlineData(true, 23, "v0.0.0-dev.local")]
    public async Task ResolveDefaultDevVersionAsync_UsesOnlySuccessfulSafeGitOutput(bool valid, int exitCode, string expected)
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var env = fixture.CreateIsolatedEnv();
        if (OperatingSystem.IsWindows()) env["PATHEXT"] = ".CMD;.EXE";
        fixture.WriteDiagnosticTool("git", env, valid ? "abc1234" : "invalid/sha", "ignored stderr", exitCode);
        using var scope = new EmbeddedAssetsGuardTests.ScopedEnvVars(env.Select(pair => (pair.Key, pair.Value)).ToArray());

        var version = await Win64Packager.ResolveDefaultDevVersionAsync(fixture.RepoDir);

        Assert.True(fixture.ReadCalls().SequenceEqual(["rev-parse --short HEAD"]), "Expected the fake version probe.");
        Assert.True(expected == version, "Unexpected default version or fallback.");
    }

    [Fact]
    public async Task PackageWin64_DefaultOutAndVersion_PublishesToDefaultPackageDir()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_CONSOLE_DIR"] = _fakeConsole.OutputDir,
            ["PAL_FAKE_SMOKE_MODE"] = "pass",
            // Exercise the no-repository fallback even when the temp directory is inside a worktree.
            ["GIT_DIR"] = null,
            ["GIT_WORK_TREE"] = null,
            ["GIT_COMMON_DIR"] = null,
            ["GIT_INDEX_FILE"] = null,
            ["GIT_CEILING_DIRECTORIES"] = fixture.RootDir,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");

        var defaultOutDir = Path.Combine(fixture.RepoDir, ".artifacts", "package", "win64");
        var zipPath = Path.Combine(defaultOutDir, "godot-pal-v0.0.0-dev.local-win-x64-engine.zip");
        var shaPath = Path.Combine(defaultOutDir, "SHA256SUMS.txt");
        var summaryPath = Path.Combine(defaultOutDir, "run-summary.json");

        Assert.True(File.Exists(zipPath), $"Expected default zip at {zipPath}");
        Assert.True(File.Exists(shaPath), $"Expected SHA256SUMS.txt at {shaPath}");
        Assert.True(File.Exists(summaryPath), $"Expected run-summary.json at {summaryPath}");
        AssertNoUtf8Bom(summaryPath);

        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Utf8NoBom));
        Assert.Equal(".artifacts/package/win64", doc.RootElement.GetProperty("artifactsDir").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task PackageWin64_EmbedAssets_HappyPath_StagesExportsAuditsHashesWarnsAndPassesDirectBootSmoke()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var exportPresetsPath = await WriteExportPresetsAndCommitGitAsync(fixture);
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);
        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, _) = CreateFullyStagedFixture(staging.Root);

        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-embed-happy");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_FAKE_CONSOLE_DIR"] = _fakeConsole.OutputDir,
            ["PAL_FAKE_SMOKE_MODE"] = "embedded-pass",
            ["PAL_ASSETS_PACK_DIR"] = Path.Combine(fixture.RootDir, "should-be-stripped"),
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--embed-assets",
                "--version", "v1.2.3-rc.1",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.True(result.ExitCode == 0, $"Expected exit 0, got {result.ExitCode}.\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");

        var calls = fixture.ReadCalls();
        Assert.Contains(calls, c => c == "EXPORT_ASSETS_EXISTS=1");
        Assert.Contains(calls, c => c == "EXPORT_ASSETS_STAMPS_EXISTS=0");
        Assert.Contains(calls, c => c == "EXPORT_PRESETS_HAS_ASSETS_EXCLUDE=0");
        Assert.Contains(calls, c => c.Contains("audit-shell-package", StringComparison.Ordinal) && c.Contains("--mode embedded", StringComparison.Ordinal));

        // Atomic cleanup after export
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));

        // Distinct local-only output naming & private warning
        var zipFileName = "godot-pal-v1.2.3-rc.1-win-x64-local-embedded.zip";
        var zipPath = Path.Combine(outDir, zipFileName);
        var manifestPath = Path.Combine(outDir, "pck-manifest.txt");
        var shaPath = Path.Combine(outDir, "SHA256SUMS.txt");
        var summaryPath = Path.Combine(outDir, "run-summary.json");

        Assert.True(File.Exists(zipPath), $"Missing zip: {zipPath}");
        Assert.True(File.Exists(manifestPath), $"Missing manifest: {manifestPath}");
        Assert.True(File.Exists(shaPath), $"Missing SHA256SUMS.txt: {shaPath}");
        Assert.True(File.Exists(summaryPath), $"Missing run-summary.json: {summaryPath}");
        Assert.Contains("DO NOT DISTRIBUTE", result.StdOut, StringComparison.OrdinalIgnoreCase);

        var expectedSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipPath))).ToLowerInvariant();
        Assert.Equal($"{expectedSha}  {zipFileName}\n", File.ReadAllText(shaPath, Utf8NoBom));

        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var readmeEntry = archive.GetEntry("godot-pal-v1.2.3-rc.1-win-x64-local-embedded/README-LOCAL-EMBEDDED.txt");
            Assert.NotNull(readmeEntry);
            using var ms = new MemoryStream();
            using (var s = readmeEntry!.Open())
            {
                s.CopyTo(ms);
            }

            var readmeBytes = ms.ToArray();
            Assert.False(readmeBytes.Length >= 3 && readmeBytes[0] == 0xEF && readmeBytes[1] == 0xBB && readmeBytes[2] == 0xBF);
            var readmeText = Utf8NoBom.GetString(readmeBytes);
            Assert.Contains("DO NOT DISTRIBUTE", readmeText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("严禁上传、共享或二次分发", readmeText, StringComparison.Ordinal);
        }

        var summaryRaw = File.ReadAllText(summaryPath, Utf8NoBom);
        Assert.DoesNotContain(fixture.RootDir, summaryRaw, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(summaryRaw);
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task PackageWin64_EmbedAssets_MissingStaging_FailsClosedWithoutImplicitExtraction()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        await WriteExportPresetsAndCommitGitAsync(fixture);
        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, stagingDir) = CreateFullyStagedFixture(staging.Root);
        Directory.Delete(stagingDir, recursive: true);

        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-embed-missing-staging");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--embed-assets",
                "--version", "v1.0.0-nostage",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("make assets-stage", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.ReadCalls(), c => c.StartsWith("godot ", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
    }

    [Fact]
    public async Task PackageWin64_EmbedAssets_WithPrepareAssets_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-embed-conflict");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--embed-assets",
                "--prepare-assets",
                "--version", "v1.0.0-conflict",
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("make assets-stage", result.StdErr, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
    }

    [Fact]
    public async Task PackageWin64_EmbedAssets_DirtyExportPresets_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var exportPresetsPath = await WriteExportPresetsAndCommitGitAsync(fixture);
        File.AppendAllText(exportPresetsPath, "; uncommitted dirty line\n", Utf8NoBom);
        var dirtyBytes = File.ReadAllBytes(exportPresetsPath);
        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, _) = CreateFullyStagedFixture(staging.Root);

        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-embed-dirty");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--embed-assets",
                "--version", "v1.0.0-dirty",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("export_presets.cfg", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("uncommitted", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fixture.ReadCalls(), c => c.StartsWith("godot ", StringComparison.Ordinal));
        Assert.Equal(dirtyBytes, File.ReadAllBytes(exportPresetsPath));
    }

    [Fact]
    public async Task PackageWin64_EmbedAssets_ExportFailure_RestoresAssetsAndExportPresetsAtomically()
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var exportPresetsPath = await WriteExportPresetsAndCommitGitAsync(fixture);
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);
        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, _) = CreateFullyStagedFixture(staging.Root);

        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir("pkg-embed-export-err");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_FAKE_CONSOLE_DIR"] = _fakeConsole.OutputDir,
            ["PAL_FAKE_EXPORT_ERROR"] = "1",
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--embed-assets",
                "--version", "v1.0.0-err",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Godot headless export failed", result.StdErr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackageWin64_RestoreFailure_PreservesExportCancellationOrTimeout(bool cancelExport)
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        await WriteExportPresetsAndCommitGitAsync(fixture);
        var (raw, cache, _) = CreateFullyStagedFixture(fixture.RootDir);
        WriteFakePackagingDotnet(fixture);
        var game = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        var leasePath = Path.Combine(fixture.RootDir, "export.lock");
        var engineLock = Path.Combine(fixture.RootDir, "engine.lock");
        await using var control = new ProcessFixtureControl(interruptedLease: leasePath);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>(control.EnvironmentOverrides)
        {
            ["PAL_RAW_DATA_DIR"] = raw,
            ["PAL_CACHE_DIR"] = cache,
            ["PAL_FAKE_HOLD_EXPORT"] = game,
            ["PAL_ENGINE_LOCK_PATH"] = engineLock,
        });
        using var scope = new EmbeddedAssetsGuardTests.ScopedEnvVars(env.Select(pair => (pair.Key, pair.Value)).ToArray());
        using var cancel = new CancellationTokenSource();
        using var watcher = new FileSystemWatcher(fixture.RootDir, Path.GetFileName(leasePath));
        watcher.Created += (_, _) => cancel.Cancel();
        watcher.EnableRaisingEvents = cancelExport;
        var options = new Win64PackageOptions(fixture.RepoDir, fixture.CreateArtifactDir(), "v1",
            Path.Combine(_fakeConsole.OutputDir, "Pal.Game.console.exe"), CreateCompleteTemplatesDir(fixture),
            PrepareAssets: false, TimeoutSeconds: 30, EmbedAssets: true);

        var error = await Record.ExceptionAsync(() => Win64Packager.PackageAsync(options, cancel.Token));

        if (cancelExport)
        {
            var canceled = Assert.IsAssignableFrom<OperationCanceledException>(error);
            Assert.Equal(cancel.Token, canceled.CancellationToken);
        }
        else
        {
            var timeout = Assert.IsType<TimeoutException>(error);
            Assert.Contains("during process execution", timeout.Message);
            Assert.Contains("export stdout <worktree>", timeout.Message);
            Assert.Contains("export stderr <worktree>", timeout.Message);
            Assert.DoesNotContain(Path.GetFileName(fixture.RootDir), timeout.Message);
        }

        Assert.Contains("process exit confirmed", error!.Message);
        Assert.Contains(nameof(ProcessRunner.RunCaptureWithTimeoutAsync), error.StackTrace);
        var diagnostic = Assert.IsType<string>(error.Data["PackagingRestore"]);
        Assert.Contains("Exception (0x", diagnostic);
        Assert.DoesNotContain(Path.GetFileName(fixture.RootDir), diagnostic);
        Assert.True(Directory.Exists(Path.Combine(game, "export_presets.cfg")));
        Assert.False(Directory.Exists(Path.Combine(game, "Assets")));
        Assert.False(File.Exists(Path.Combine(game, "Pal.Game.sln")));
        Assert.Empty(Directory.EnumerateFiles(game, ".export_presets.cfg.tmp.*"));
        await control.ConfirmAsync();
        using var lease = File.Open(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(0, lease.Length);
        using var released = File.Open(engineLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.False(File.Exists(engineLock + ".owner.json"));
    }

    [Theory]
    [InlineData("fail-embedded-exit")]
    [InlineData("fail-embedded-marker")]
    public async Task PackageWin64_EmbedAssets_DirectBootSmokeFailure_FailsClosedWithErrorSummary(string smokeMode)
    {
        using var fixture = new FakeRepoFixture();
        SetupFakeRepoProjects(fixture);
        var exportPresetsPath = await WriteExportPresetsAndCommitGitAsync(fixture);
        var originalPresetsBytes = File.ReadAllBytes(exportPresetsPath);
        using var staging = new OwnedFixtureDirectory();
        var (rawDir, cacheDir, _) = CreateFullyStagedFixture(staging.Root);

        var templatesDir = CreateCompleteTemplatesDir(fixture);
        var fakeGodot = WriteFakePackagingGodot(fixture);
        WriteFakePackagingDotnet(fixture);

        var outDir = fixture.CreateArtifactDir($"pkg-embed-{smokeMode}");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_FAKE_CONSOLE_DIR"] = _fakeConsole.OutputDir,
            ["PAL_FAKE_SMOKE_MODE"] = smokeMode,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            [
                "package", "win64",
                "--embed-assets",
                "--version", "v1.0.0-smoke",
                "--godot-path", fakeGodot,
                "--templates-dir", templatesDir,
                "--repo-root", fixture.RepoDir,
                "--out", outDir,
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Embedded smoke 1 failed", result.StdErr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets")));
        Assert.Equal(originalPresetsBytes, File.ReadAllBytes(exportPresetsPath));

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Utf8NoBom));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void PackagingHelper_HasFatalExportErrors_IgnoresKnownBenignShutdownAdbNoiseOnly()
    {
        const string benignOnly =
            "Godot Engine v4.7.2.stable.mono\n" +
            "ERROR: EditorSettings not instantiated yet when getting setting \"export/android/shutdown_adb_on_exit\".\n" +
            "   at: _EDITOR_GET (editor/settings/editor_settings.cpp:1123)\n";
        Assert.False(PackagingHelper.HasFatalExportErrors(benignOnly));

        const string benignWithSdkPathTeardown =
            "Godot Engine v4.7.2.stable.mono\n" +
            "ERROR: EditorSettings not instantiated yet when getting setting \"export/android/android_sdk_path\".\n" +
            "   at: _EDITOR_GET (editor/settings/editor_settings.cpp:1656)\n" +
            "ERROR: EditorSettings not instantiated yet when getting setting \"export/android/shutdown_adb_on_exit\".\n" +
            "   at: _EDITOR_GET (editor/settings/editor_settings.cpp:1656)\n";
        Assert.False(PackagingHelper.HasFatalExportErrors(benignWithSdkPathTeardown));

        const string benignWithAnsi =
            "\x1B[31mERROR: EditorSettings not instantiated yet when getting setting \"export/android/shutdown_adb_on_exit\".\x1B[0m\n" +
            "   at: _EDITOR_GET (editor/settings/editor_settings.cpp:1123)\n";
        Assert.False(PackagingHelper.HasFatalExportErrors(benignWithAnsi));

        const string benignPlusRealError =
            benignOnly +
            "ERROR: Failed to export project template.\n";
        Assert.True(PackagingHelper.HasFatalExportErrors(benignPlusRealError));

        const string otherEditorSettingError =
            "ERROR: EditorSettings not instantiated yet when getting setting \"export/android/other_setting\".\n";
        Assert.True(PackagingHelper.HasFatalExportErrors(otherEditorSettingError));

        const string unhandledException =
            "Unhandled exception. System.InvalidOperationException: boom\n";
        Assert.True(PackagingHelper.HasFatalExportErrors(unhandledException));
    }

    [Fact]
    public void Win64Packager_BuildWin64GodotEnv_ClearsAndroidSdkVarsAndTogglesDotnetBuildServers()
    {
        var isoEnv = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APPDATA"] = @"C:\isolated\appdata",
            ["XDG_DATA_HOME"] = "/isolated/data",
        };

        var importEnv = Win64Packager.BuildWin64GodotEnv(isoEnv, disableDotnetBuildServers: false);
        Assert.Equal(@"C:\isolated\appdata", importEnv["APPDATA"]);
        Assert.Equal("/isolated/data", importEnv["XDG_DATA_HOME"]);
        Assert.Null(importEnv["ANDROID_HOME"]);
        Assert.Null(importEnv["ANDROID_SDK_ROOT"]);
        Assert.Null(importEnv["ANDROID_NDK_HOME"]);
        Assert.Null(importEnv["ANDROID_NDK_ROOT"]);
        Assert.False(importEnv.ContainsKey("DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"));

        var exportEnv = Win64Packager.BuildWin64GodotEnv(isoEnv, disableDotnetBuildServers: true);
        Assert.Equal(@"C:\isolated\appdata", exportEnv["APPDATA"]);
        Assert.Null(exportEnv["ANDROID_HOME"]);
        Assert.Null(exportEnv["ANDROID_SDK_ROOT"]);
        Assert.Null(exportEnv["ANDROID_NDK_HOME"]);
        Assert.Null(exportEnv["ANDROID_NDK_ROOT"]);
        Assert.Equal("1", exportEnv["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"]);
        Assert.Equal("1", exportEnv["MSBUILDDISABLENODEREUSE"]);
        Assert.Equal("false", exportEnv["UseSharedCompilation"]);
    }

    private static async Task<string> WriteExportPresetsAndCommitGitAsync(FakeRepoFixture fixture)
    {
        var exportPresetsPath = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "export_presets.cfg");
        const string content = """
            [preset.0]

            name="Windows Desktop"
            platform="Windows Desktop"
            export_filter="all_resources"
            exclude_filter="Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*"
            """;
        FakeRepoFixture.WriteFile(exportPresetsPath, content + "\n");

        await fixture.InitGitRepoAndCommitAsync();
        return exportPresetsPath;
    }

    private static (string RawDir, string CacheDir, string StagingDir) CreateFullyStagedFixture(string root)
    {
        var rawDir = Path.Combine(root, "secret-raw-win64");
        var cacheDir = Path.Combine(root, "secret-cache-win64");
        Directory.CreateDirectory(rawDir);
        foreach (var archive in ExternalAssetPackInspector.CoreRawArchives)
        {
            File.WriteAllBytes(Path.Combine(rawDir, archive), Encoding.UTF8.GetBytes("raw-" + archive));
        }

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

        return (rawDir, cacheDir, stagingDir);
    }

    private static void SetupFakeRepoProjects(FakeRepoFixture fixture)
    {
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Pal.Game.csproj"), "<Project />\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tools", "Pal.Extract", "Pal.Extract.csproj"), "<Project />\n");
    }

    private static string CreateCompleteTemplatesDir(FakeRepoFixture fixture)
    {
        var dir = Path.Combine(fixture.RootDir, "templates", PinnedTemplateVersion);
        Directory.CreateDirectory(dir);
        FakeRepoFixture.WriteFile(Path.Combine(dir, "version.txt"), PinnedTemplateVersion + "\n");
        FakeRepoFixture.WriteFile(Path.Combine(dir, "windows_release_x86_64.exe"), "tpl");
        FakeRepoFixture.WriteFile(Path.Combine(dir, "windows_debug_x86_64.exe"), "tpl");
        FakeRepoFixture.WriteFile(Path.Combine(dir, "windows_release_x86_64_console.exe"), "tpl");
        FakeRepoFixture.WriteFile(Path.Combine(dir, "windows_debug_x86_64_console.exe"), "tpl");
        return dir;
    }

    private static string WriteFakePackagingGodot(FakeRepoFixture fixture)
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
                "if \"%~4\"==\"--export-release\" (",
                "  set \"PROJ_DIR=%~3\"",
                "  set \"EXPORT_EXE=%~6\"",
                "  if exist \"!PROJ_DIR!\\Pal.Game.sln\" (",
                "    >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_SLN_EXISTS=1",
                "  ) else (",
                "    >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_SLN_EXISTS=0",
                "  )",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_MSBUILD_SERVER=%DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER%",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_NODEREUSE=%MSBUILDDISABLENODEREUSE%",
                "  >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_SHARED=%UseSharedCompilation%",
                "  if exist \"!PROJ_DIR!\\Assets\\World\\WorldManifest.res\" (",
                "    >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ASSETS_EXISTS=1",
                "  ) else (",
                "    >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ASSETS_EXISTS=0",
                "  )",
                "  if exist \"!PROJ_DIR!\\Assets\\.stamps\" (",
                "    >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ASSETS_STAMPS_EXISTS=1",
                "  ) else (",
                "    >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_ASSETS_STAMPS_EXISTS=0",
                "  )",
                "  if exist \"!PROJ_DIR!\\export_presets.cfg\" (",
                "    findstr /C:\"Assets/*\" \"!PROJ_DIR!\\export_presets.cfg\" >nul",
                "    if !errorlevel! equ 0 (",
                "      >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_PRESETS_HAS_ASSETS_EXCLUDE=1",
                "    ) else (",
                "      >> \"%PAL_TEST_CALLS_LOG%\" echo EXPORT_PRESETS_HAS_ASSETS_EXCLUDE=0",
                "    )",
                "  )",
                "  if \"%PAL_FAKE_EXPORT_ERROR%\"==\"1\" (",
                "    echo ERROR: Simulated headless export failure",
                "    exit /b 0",
                "  )",
                "  for %%I in (\"!EXPORT_EXE!\") do set \"EXPORT_DIR=%%~dpI\"",
                "  if not exist \"!EXPORT_DIR!data_Pal.Game_windows_x86_64\" mkdir \"!EXPORT_DIR!data_Pal.Game_windows_x86_64\"",
                "  echo fake-exe > \"!EXPORT_EXE!\"",
                "  echo fake-pck > \"!EXPORT_DIR!Pal.Game.pck\"",
                "  echo fake-dll > \"!EXPORT_DIR!data_Pal.Game_windows_x86_64\\Pal.Game.dll\"",
                "  copy /Y \"%PAL_FAKE_CONSOLE_DIR%\\Pal.Game.console.*\" \"!EXPORT_DIR!\" >nul",
                "  exit /b 0",
                ")",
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
                "if [ \"$4\" = \"--export-release\" ]; then",
                "  PROJ_DIR=\"$3\"",
                "  EXPORT_EXE=\"$6\"",
                "  if [ -f \"$PROJ_DIR/Pal.Game.sln\" ]; then",
                "    printf 'EXPORT_SLN_EXISTS=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_SLN_EXISTS=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  printf 'EXPORT_MSBUILD_SERVER=%s\\n' \"${DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER:-}\" >> \"$PAL_TEST_CALLS_LOG\"",
                "  printf 'EXPORT_NODEREUSE=%s\\n' \"${MSBUILDDISABLENODEREUSE:-}\" >> \"$PAL_TEST_CALLS_LOG\"",
                "  printf 'EXPORT_SHARED=%s\\n' \"${UseSharedCompilation:-}\" >> \"$PAL_TEST_CALLS_LOG\"",
                "  if [ -f \"$PROJ_DIR/Assets/World/WorldManifest.res\" ]; then",
                "    printf 'EXPORT_ASSETS_EXISTS=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_ASSETS_EXISTS=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -d \"$PROJ_DIR/Assets/.stamps\" ]; then",
                "    printf 'EXPORT_ASSETS_STAMPS_EXISTS=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  else",
                "    printf 'EXPORT_ASSETS_STAMPS_EXISTS=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "  fi",
                "  if [ -f \"$PROJ_DIR/export_presets.cfg\" ]; then",
                "    if grep -q 'Assets/\\*' \"$PROJ_DIR/export_presets.cfg\"; then",
                "      printf 'EXPORT_PRESETS_HAS_ASSETS_EXCLUDE=1\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "    else",
                "      printf 'EXPORT_PRESETS_HAS_ASSETS_EXCLUDE=0\\n' >> \"$PAL_TEST_CALLS_LOG\"",
                "    fi",
                "  fi",
                "  if [ \"${PAL_FAKE_EXPORT_ERROR:-}\" = \"1\" ]; then",
                "    printf 'ERROR: Simulated headless export failure\\n'",
                "    exit 0",
                "  fi",
                "  EXPORT_DIR=\"$(dirname \"$EXPORT_EXE\")\"",
                "  mkdir -p \"$EXPORT_DIR/data_Pal.Game_windows_x86_64\"",
                "  printf 'fake-exe\\n' > \"$EXPORT_EXE\"",
                "  printf 'fake-pck\\n' > \"$EXPORT_DIR/Pal.Game.pck\"",
                "  printf 'fake-dll\\n' > \"$EXPORT_DIR/data_Pal.Game_windows_x86_64/Pal.Game.dll\"",
                "  cp \"$PAL_FAKE_CONSOLE_DIR\"/Pal.Game.console.* \"$EXPORT_DIR/\"",
                "  exit 0",
                "fi",
                "exit 0",
            }) + "\n";
            FakeRepoFixture.WriteUnixShellScript(exePath, content);
            return exePath;
        }
    }

    private static void WriteFakePackagingDotnet(FakeRepoFixture fixture)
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
            "    echo res://project.godot > \"!MANIFEST_OUT!\"",
            "  )",
            "  echo PASS audit-shell-package",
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
            "    printf 'res://project.godot\\n' > \"$MANIFEST_OUT\"",
            "  fi",
            "  printf 'PASS audit-shell-package\\n'",
            "  exit 0",
            "fi",
            "exit 0",
        }) + "\n";

        fixture.WriteFakeExecutable("dotnet", winContent, unixContent);
    }

    private static void AssertNoUtf8Bom(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.False(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            $"Expected UTF-8 without BOM for {path}");
    }
}
