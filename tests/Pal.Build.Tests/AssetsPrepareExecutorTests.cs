using System.Text;
using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class AssetsPrepareExecutorTests
{
    private const string PinnedGodotVersion = "4.7.2.stable.mono.official.ed1daf0bf";

    [Theory]
    [InlineData("missing-output")]
    [InlineData("unknown-option")]
    [InlineData("bad-timeout")]
    [InlineData("bad-mode")]
    public async Task SingleDomainPrepare_InvalidArguments_ExitCodeTwoBeforeToolResolution(string kind)
    {
        using var fixture = new FakeRepoFixture();
        var inputDir = Path.Combine(fixture.RootDir, "input");
        var outputDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets", "TestOut");
        Directory.CreateDirectory(inputDir);
        var unavailableGodot = Path.Combine(fixture.RootDir, "must-not-start.exe");

        string[] args = kind switch
        {
            "missing-output" => ["assets", "prepare", "--domain", "audio", "--input", inputDir, "--godot-path", unavailableGodot, "--repo-root", fixture.RepoDir],
            "unknown-option" => ["assets", "prepare", "--domain", "audio", "--input", inputDir, "--output", outputDir, "--bogus-flag", "1", "--repo-root", fixture.RepoDir],
            "bad-timeout" => ["assets", "prepare", "--domain", "audio", "--input", inputDir, "--output", outputDir, "--timeout-seconds", "601", "--repo-root", fixture.RepoDir],
            _ => ["assets", "prepare", "--domain", "fire-effects", "--input", inputDir, "--output", outputDir, "--mode", "bogus", "--repo-root", fixture.RepoDir],
        };

        var result = await PalCliProcessRunner.RunCliAsync(args, fixture.RepoDir, fixture.CreateIsolatedEnv());

        Assert.Equal(2, result.ExitCode);
        Assert.DoesNotContain(unavailableGodot, result.StdOut + result.StdErr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(outputDir));
    }

    [Theory]
    [InlineData("outside-assets")]
    [InlineData("input-inside-project")]
    [InlineData("output-inside-input")]
    [InlineData("input-inside-output")]
    [InlineData("same-path")]
    [InlineData("nonempty-output")]
    [InlineData("target-file")]
    public async Task SingleDomainPrepare_SafetyGuards_BlockBeforeStartingGodot(string kind)
    {
        using var fixture = new FakeRepoFixture();
        var gameDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        var assetsDir = Path.Combine(gameDir, "Assets");
        Directory.CreateDirectory(assetsDir);

        var inputDir = Path.Combine(fixture.RootDir, "input");
        var outputDir = Path.Combine(assetsDir, "SafeTestOut");
        Directory.CreateDirectory(inputDir);
        FakeRepoFixture.WriteFile(Path.Combine(inputDir, "data.txt"), "source");

        switch (kind)
        {
            case "outside-assets":
                outputDir = Path.Combine(fixture.RootDir, "outside-out");
                break;
            case "input-inside-project":
                inputDir = Path.Combine(assetsDir, "InputInsideProject");
                Directory.CreateDirectory(inputDir);
                break;
            case "output-inside-input":
                inputDir = Path.Combine(assetsDir, "OverlapParent");
                outputDir = Path.Combine(inputDir, "ChildOut");
                Directory.CreateDirectory(inputDir);
                break;
            case "input-inside-output":
                outputDir = Path.Combine(assetsDir, "OverlapParent");
                inputDir = Path.Combine(outputDir, "ChildIn");
                Directory.CreateDirectory(inputDir);
                break;
            case "same-path":
                inputDir = outputDir;
                Directory.CreateDirectory(inputDir);
                break;
            case "nonempty-output":
                Directory.CreateDirectory(outputDir);
                FakeRepoFixture.WriteFile(Path.Combine(outputDir, "keep.txt"), "keep");
                break;
            case "target-file":
                FakeRepoFixture.WriteFile(outputDir, "keep-file");
                break;
        }

        var unavailableGodot = Path.Combine(fixture.RootDir, "must-not-start.exe");
        var result = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "world", "--input", inputDir, "--output", outputDir, "--godot-path", unavailableGodot, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            fixture.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
        var combined = result.StdOut + "\n" + result.StdErr;
        Assert.DoesNotContain(unavailableGodot, combined, StringComparison.Ordinal);

        if (kind == "nonempty-output")
        {
            Assert.Equal("keep", File.ReadAllText(Path.Combine(outputDir, "keep.txt")));
            Assert.Contains("new or empty", combined, StringComparison.OrdinalIgnoreCase);
        }
        else if (kind == "target-file")
        {
            Assert.Equal("keep-file", File.ReadAllText(outputDir));
        }
        else if (kind is "output-inside-input" or "input-inside-output" or "same-path")
        {
            Assert.Contains("overlap", combined, StringComparison.OrdinalIgnoreCase);
        }
        else if (kind == "input-inside-project")
        {
            Assert.Contains("InputPath must be outside src/Pal.Game", combined, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("input-ancestor")]
    [InlineData("input-descendant")]
    [InlineData("output-ancestor")]
    public async Task SingleDomainPrepare_SymlinkOrJunction_IsRejected(string kind)
    {
        using var fixture = new FakeRepoFixture();
        var assetsDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets");
        Directory.CreateDirectory(assetsDir);

        var realInput = Path.Combine(fixture.RootDir, "real-input");
        Directory.CreateDirectory(Path.Combine(realInput, "sub"));
        var outputDir = Path.Combine(assetsDir, "LinkTestOut");

        var linkPath = kind switch
        {
            "input-ancestor" => Path.Combine(fixture.RootDir, "linked-in"),
            "input-descendant" => Path.Combine(realInput, "linked-sub"),
            _ => outputDir,
        };
        var linkTarget = kind == "input-descendant" ? fixture.BinDir : realInput;

        await CreateDirectoryLinkAsync(linkPath, linkTarget);
        try
        {
            var effectiveInput = kind == "input-ancestor" ? Path.Combine(linkPath, "sub") : realInput;
            var effectiveOutput = kind == "output-ancestor" ? Path.Combine(linkPath, "nested") : outputDir;
            var unavailableGodot = Path.Combine(fixture.RootDir, "must-not-start.exe");

            var result = await PalCliProcessRunner.RunCliAsync(
                ["assets", "prepare", "--domain", "world", "--input", effectiveInput, "--output", effectiveOutput, "--godot-path", unavailableGodot, "--repo-root", fixture.RepoDir],
                fixture.RepoDir,
                fixture.CreateIsolatedEnv());

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("link", result.StdOut + result.StdErr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteDirectoryLink(linkPath);
        }
    }

    [Fact]
    public async Task SingleDomainPrepare_SubprocessTimeout_ConfirmsProcessExitAndFails()
    {
        using var fixture = new FakeRepoFixture();
        var gameDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Assets"));
        FakeRepoFixture.WriteFile(Path.Combine(gameDir, "Pal.Game.csproj"), "<Project />\n");

        var inputDir = Path.Combine(fixture.RootDir, "input");
        var outputDir = Path.Combine(gameDir, "Assets", "TimeoutOut");
        Directory.CreateDirectory(inputDir);

        var fakeGodot = WriteFakeGodot(
            fixture,
            winBody: """
                if "%~1"=="--version" (
                    echo 4.7.2.stable.mono.official.ed1daf0bf
                    exit /b 0
                )
                powershell -NoProfile -Command "Start-Sleep -Seconds 30"
                exit /b 0
                """,
            unixBody: """
                if [ "$1" = "--version" ]; then
                    echo "4.7.2.stable.mono.official.ed1daf0bf"
                    exit 0
                fi
                sleep 30
                exit 0
                """);

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_PREPARE_SKIP_BUILD"] = "1",
        });

        var result = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "audio", "--input", inputDir, "--output", outputDir, "--godot-path", fakeGodot, "--timeout-seconds", "1", "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(15));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("timed out", result.StdOut + result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("process exit confirmed", result.StdOut + result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("process tree killed", result.StdOut + result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("audio", "timeout")]
    [InlineData("world", "timeout")]
    [InlineData("cutscene-videos", "timeout")]
    [InlineData("world", "build")]
    [InlineData("world", "nonzero")]
    [InlineData("audio", "fatal")]
    [InlineData("world", "missing-marker")]
    [InlineData("cutscene-videos", "nonzero")]
    public async Task SingleDomainPrepare_RedactsExplicitRootsInFailureDiagnostics(string domain, string failure)
    {
        using var fixture = new FakeRepoFixture();
        var game = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        FakeRepoFixture.WriteFile(Path.Combine(game, "Pal.Game.csproj"), "<Project />");
        var input = Directory.CreateDirectory(Path.Combine(fixture.RootDir, "probe-in")).FullName;
        var output = Path.Combine(game, "Assets", "probe-out");
        var events = Directory.CreateDirectory(Path.Combine(fixture.RootDir, "probe-events")).FullName;
        var pack = Path.Combine(fixture.RootDir, "probe-env");
        var video = domain == "cutscene-videos";
        if (video) File.WriteAllBytes(Path.Combine(input, "1.avi"), [1]);
        var timeout = failure == "timeout";
        var lease = Path.Combine(fixture.RootDir, "prepare.lock");
        await using var control = timeout ? ProcessFixtureControl.WithLeaseReady(lease, expectInterruption: true) : null;
        var env = fixture.CreateIsolatedEnv(extra: control?.EnvironmentOverrides);
        env["PAL_PREPARE_SKIP_BUILD"] = failure == "build" ? null : "1";
        env["PAL_ASSETS_PACK_DIR"] = pack;

        static string Mixed(string path)
        {
            if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
            return Path.GetDirectoryName(path)!.Replace('\\', '/') + "\\" + Path.GetFileName(path) + "/leaf";
        }
        var stdout = $"in={Mixed(input)}";
        if (domain == "world") stdout += $" events={Mixed(events)}";
        var stderr = $"out={Mixed(output)} env={Mixed(pack)}";
        if (video) stderr += $" in={input}/1.avi";
        if (failure == "fatal") stderr = "ERROR: " + stderr;
        int? exit = failure switch { "timeout" => null, "fatal" or "missing-marker" => 0, _ => 27 };
        var tool = fixture.WriteDiagnosticTool(failure == "build" ? "dotnet" : "prepare-tool", env, stdout, stderr, exit);
        if (failure == "build")
            tool = WriteFakeGodot(fixture, $"echo {PinnedGodotVersion}\r\nexit /b 0", $"echo {PinnedGodotVersion}\nexit 0");
        var dir = fixture.CreateArtifactDir();
        var args = new List<string> { "assets", "prepare", "--domain", domain, "--input", input, "--output", output,
            video ? "--ffmpeg-path" : "--godot-path", tool, "--timeout-seconds", "3", "--repo-root", fixture.RepoDir, "--out", dir };
        if (domain == "world") args.AddRange(["--events", events]);
        var result = await PalCliProcessRunner.RunCliAsync(args, fixture.RepoDir, env);

        Assert.Equal(1, result.ExitCode);
        if (control is not null)
        {
            await control.ConfirmAsync();
            Assert.Equal(0, new FileInfo(lease).Length);
        }
        var summary = File.ReadAllText(Path.Combine(dir, "run-summary.json"));
        using var json = JsonDocument.Parse(summary);
        var message = json.RootElement.GetProperty("errorMsg").GetString()!;
        Assert.False((result.StdOut + result.StdErr + summary + message).Contains("probe-", StringComparison.OrdinalIgnoreCase),
            "Prepare diagnostics exposed a private path component.");
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.True(result.StdErr.ReplaceLineEndings().Contains(message.ReplaceLineEndings(), StringComparison.Ordinal),
            "stderr must include the summary error.");
        var reason = failure switch
        {
            "timeout" => "timed out after 3 seconds during process execution (process exit confirmed",
            "missing-marker" => "did not confirm PAL_PREPARE_WORLD_NATIVE",
            "fatal" => "Preparation process failed (exit 0)",
            _ => video ? "ffmpeg exit=27" : "Preparation process failed (exit 27)",
        };
        Assert.True(message.Contains(reason, StringComparison.Ordinal), "Original failure reason was lost.");
        Assert.True(message.Contains("out=<external-assets>/leaf env=<external-assets>/leaf", StringComparison.Ordinal));
        Assert.True(message.Contains(video && !timeout ? "in=<external-assets>/1.avi" : "in=<external-assets>/leaf", StringComparison.Ordinal));
        if (domain == "world") Assert.True(message.Contains("events=<external-assets>/leaf", StringComparison.Ordinal));
        if (timeout) Assert.True(message.Contains("Partial stdout:") && message.Contains("Partial stderr:"));
    }

    [Fact]
    public async Task CutsceneVideos_SkipsWhenNoAviFiles_AndFailsClosedWhenAviPresentWithoutWorkingFfmpeg()
    {
        using var fixture = new FakeRepoFixture();
        var outputDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets", "CutsceneVideosOut");
        var missingFfmpeg = Path.Combine(fixture.RootDir, "missing-ffmpeg.exe");
        var env = fixture.CreateIsolatedEnv();

        // 1. Missing input directory -> legal skip
        var missingDirRes = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "cutscene-videos", "--input", Path.Combine(fixture.RootDir, "absent-dir"), "--output", outputDir, "--ffmpeg-path", missingFfmpeg, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);
        Assert.Equal(0, missingDirRes.ExitCode);
        Assert.Contains("PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=avi-input-missing", missingDirRes.StdOut, StringComparison.Ordinal);

        // 2. Empty input directory -> legal skip
        var emptyAviDir = Path.Combine(fixture.RootDir, "empty-avi");
        Directory.CreateDirectory(emptyAviDir);
        var noAviRes = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "cutscene-videos", "--input", emptyAviDir, "--output", outputDir, "--ffmpeg-path", missingFfmpeg, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);
        Assert.Equal(0, noAviRes.ExitCode);
        Assert.Contains("PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=no-avi-files", noAviRes.StdOut, StringComparison.Ordinal);

        // 3. AVI present in avi/ subdir, ffmpeg missing -> fail-closed
        var hasAviDir = Path.Combine(fixture.RootDir, "has-avi");
        Directory.CreateDirectory(Path.Combine(hasAviDir, "avi"));
        File.WriteAllBytes(Path.Combine(hasAviDir, "avi", "1.avi"), [0, 1, 2, 3]);
        var failMissingFfmpeg = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "cutscene-videos", "--input", hasAviDir, "--output", outputDir, "--ffmpeg-path", missingFfmpeg, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);
        Assert.Equal(1, failMissingFfmpeg.ExitCode);
        Assert.Contains("ffmpeg", failMissingFfmpeg.StdOut + failMissingFfmpeg.StdErr, StringComparison.OrdinalIgnoreCase);

        // 4. AVI present, fake ffmpeg succeeds and writes non-empty .ogv -> exit 0
        var fakeFfmpeg = WriteFakeFfmpeg(fixture, shouldSucceed: true);
        var okRes = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "cutscene-videos", "--input", hasAviDir, "--output", outputDir, "--ffmpeg-path", fakeFfmpeg, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);
        Assert.Equal(0, okRes.ExitCode);
        Assert.Contains("PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=1;skipped=false;status=transcoded", okRes.StdOut, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outputDir, "1.ogv")));

        // 5. AVI present, fake ffmpeg fails -> fail-closed
        var failingFfmpeg = WriteFakeFfmpeg(fixture, shouldSucceed: false);
        var outputDir2 = Path.Combine(fixture.RepoDir, "src", "Pal.Game", "Assets", "CutsceneVideosOut2");
        var failExecRes = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "cutscene-videos", "--input", hasAviDir, "--output", outputDir2, "--ffmpeg-path", failingFfmpeg, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);
        Assert.Equal(1, failExecRes.ExitCode);
    }

    [Fact]
    public async Task SingleDomainPrepare_FireEffectsModeAndMarkerCheck_WorksWithFakeGodot()
    {
        using var fixture = new FakeRepoFixture();
        var gameDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Assets"));
        FakeRepoFixture.WriteFile(Path.Combine(gameDir, "Pal.Game.csproj"), "<Project />\n");

        var inputDir = Path.Combine(fixture.RootDir, "effect-in");
        var outputDir = Path.Combine(gameDir, "Assets", "EffectOut");
        Directory.CreateDirectory(inputDir);

        var fakeGodot = WriteFakeGodot(
            fixture,
            winBody: """
                if "%~1"=="--version" (
                    echo 4.7.2.stable.mono.official.ed1daf0bf
                    exit /b 0
                )
                >> "%PAL_TEST_CALLS_LOG%" echo godot %*
                >> "%PAL_TEST_CALLS_LOG%" echo ENV:APPDATA=%APPDATA%
                echo PAL_PREPARE_FIRE_EFFECTS:1
                exit /b 0
                """,
            unixBody: """
                if [ "$1" = "--version" ]; then
                    echo "4.7.2.stable.mono.official.ed1daf0bf"
                    exit 0
                fi
                printf 'godot %s\n' "$*" >> "$PAL_TEST_CALLS_LOG"
                printf 'ENV:XDG_DATA_HOME=%s\n' "$XDG_DATA_HOME" >> "$PAL_TEST_CALLS_LOG"
                echo "PAL_PREPARE_FIRE_EFFECTS:1"
                exit 0
                """);

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_PREPARE_SKIP_BUILD"] = "1",
        });

        var result = await PalCliProcessRunner.RunCliAsync(
            ["assets", "prepare", "--domain", "fire-effects", "--mode", "effect", "--input", inputDir, "--output", outputDir, "--godot-path", fakeGodot, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("PAL_PREPARE_FIRE_EFFECTS:1", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Prepared native Godot fire effects sprites.", result.StdOut, StringComparison.Ordinal);

        var calls = string.Join("\n", fixture.ReadCalls());
        Assert.Contains("--effect-input", calls, StringComparison.Ordinal);
        Assert.Contains("--effect-output", calls, StringComparison.Ordinal);
        Assert.Contains("user-home", calls, StringComparison.OrdinalIgnoreCase);
    }

    private static string WriteFakeGodot(FakeRepoFixture fixture, string winBody, string unixBody)
    {
        var name = "fake-godot-" + Guid.NewGuid().ToString("N")[..8];
        fixture.WriteFakeExecutable(
            name,
            "@echo off\r\nsetlocal\r\n" + winBody.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n",
            "#!/usr/bin/env sh\n" + unixBody.Replace("\r\n", "\n") + "\n");
        return Path.Combine(fixture.BinDir, OperatingSystem.IsWindows() ? $"{name}.cmd" : name);
    }

    private static string WriteFakeFfmpeg(FakeRepoFixture fixture, bool shouldSucceed)
    {
        var name = "fake-ffmpeg-" + Guid.NewGuid().ToString("N")[..8];
        var winContent = shouldSucceed
            ? "@echo off\r\nsetlocal\r\nset LAST=\r\n:loop\r\nif \"%~1\"==\"\" goto done\r\nset LAST=%~1\r\nshift\r\ngoto loop\r\n:done\r\n> \"%LAST%\" echo OGGS_FAKE\r\nexit /b 0\r\n"
            : "@echo off\r\n>&2 echo fake ffmpeg error\r\nexit /b 1\r\n";
        var unixContent = shouldSucceed
            ? "#!/usr/bin/env sh\nlast=\"\"\nfor arg in \"$@\"; do last=\"$arg\"; done\nprintf 'OGGS_FAKE\\n' > \"$last\"\nexit 0\n"
            : "#!/usr/bin/env sh\nprintf 'fake ffmpeg error\\n' >&2\nexit 1\n";

        fixture.WriteFakeExecutable(name, winContent, unixContent);
        return Path.Combine(fixture.BinDir, OperatingSystem.IsWindows() ? $"{name}.cmd" : name);
    }

    private static async Task CreateDirectoryLinkAsync(string linkPath, string targetPath)
    {
        var parent = Path.GetDirectoryName(linkPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        if (OperatingSystem.IsWindows())
        {
            var res = await PalCliProcessRunner.RunProcessAsync("cmd.exe", ["/d", "/c", "mklink", "/J", linkPath, targetPath], Path.GetTempPath());
            Assert.True(res.ExitCode == 0, res.StdOut + res.StdErr);
        }
        else
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
        }
    }

    private static void DeleteDirectoryLink(string linkPath)
    {
        if (OperatingSystem.IsWindows())
        {
            if (Directory.Exists(linkPath)) Directory.Delete(linkPath);
        }
        else
        {
            if (File.Exists(linkPath) || Directory.Exists(linkPath)) File.Delete(linkPath);
        }
    }
}
