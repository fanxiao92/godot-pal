using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class AffectedSelectionTests
{
    private static Task<ProcessRunResult> RunExplainWithFakeGitAsync(
        FakeRepoFixture fixture,
        string repoRoot,
        string[] changedFiles,
        params string[] extraArgs)
    {
        var diffFile = Path.Combine(fixture.RootDir, "fake-git-diff.txt");
        var diffLines = changedFiles.Select(f => $"M\t{f}");
        FakeRepoFixture.WriteFile(diffFile, string.Join("\n", diffLines) + (changedFiles.Length > 0 ? "\n" : string.Empty));

        var winCmd = """
            @echo off
            setlocal
            if "%1"=="merge-base" (
              echo deadbeef00000000000000000000000000000000
              exit /b 0
            )
            if "%1"=="rev-parse" (
              echo deadbeef00000000000000000000000000000000
              exit /b 0
            )
            if "%1"=="diff" (
              if exist "%PAL_TEST_FAKE_DIFF_FILE%" type "%PAL_TEST_FAKE_DIFF_FILE%"
              exit /b 0
            )
            if "%1"=="ls-files" (
              exit /b 0
            )
            exit /b 0
            """;

        var unixSh = """
            #!/usr/bin/env sh
            if [ "$1" = "merge-base" ] || [ "$1" = "rev-parse" ]; then
              echo deadbeef00000000000000000000000000000000
              exit 0
            fi
            if [ "$1" = "diff" ]; then
              if [ -f "$PAL_TEST_FAKE_DIFF_FILE" ]; then cat "$PAL_TEST_FAKE_DIFF_FILE"; fi
              exit 0
            fi
            if [ "$1" = "ls-files" ]; then
              exit 0
            fi
            exit 0
            """;

        fixture.WriteFakeExecutable("git", winCmd.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n", unixSh + "\n");

        var outDir = fixture.CreateArtifactDir("explain");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_TEST_FAKE_DIFF_FILE"] = diffFile,
        });

        var args = new List<string> { "test", "affected", "--explain", "--repo-root", repoRoot, "--out", outDir };
        args.AddRange(extraArgs);
        return PalCliProcessRunner.RunCliAsync(args, workingDirectory: repoRoot, environmentOverrides: env);
    }

    private static HashSet<string> ParseSelectedTargets(string stdout)
    {
        foreach (var line in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("Selected targets:", StringComparison.Ordinal))
            {
                var rest = line["Selected targets:".Length..].Trim();
                if (rest.StartsWith("<none", StringComparison.Ordinal))
                {
                    return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                return rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }

        throw new InvalidOperationException($"Could not find 'Selected targets:' in stdout:\n{stdout}");
    }

    private static string ParseMode(string stdout)
    {
        foreach (var line in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf("mode=", StringComparison.Ordinal);
            if (idx >= 0)
            {
                return line[(idx + "mode=".Length)..].Trim();
            }
        }

        throw new InvalidOperationException($"Could not find 'mode=' in stdout:\n{stdout}");
    }

    [Fact]
    public async Task AffectedSelection_EmptyAndPureDocs_ReturnsNoOp()
    {
        using var fixture = new FakeRepoFixture();
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();

        var emptyRes = await RunExplainWithFakeGitAsync(fixture, realRepo, []);
        Assert.Equal(0, emptyRes.ExitCode);
        Assert.Equal("no-op", ParseMode(emptyRes.StdOut));
        Assert.Empty(ParseSelectedTargets(emptyRes.StdOut));

        var docsRes = await RunExplainWithFakeGitAsync(fixture, realRepo, ["docs/README.md", "README.md", "AGENTS.md"]);
        Assert.Equal(0, docsRes.ExitCode);
        Assert.Equal("no-op", ParseMode(docsRes.StdOut));
        Assert.Empty(ParseSelectedTargets(docsRes.StdOut));
    }

    [Fact]
    public async Task AffectedSelection_CoreSolverExtractFixturesAndGameCategories_SelectExactTargets()
    {
        using var fixture = new FakeRepoFixture();
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();

        var cases = new (string Path, string[] ExpectedTargets)[]
        {
            ("src/Pal.Core/Battle/BattleEngine.cs", ["core-unit", "extract-unit", "extract-integration", "solver-unit", "solver-integration", "prepare", "game:Smoke"]),
            ("src/Pal.BattleSolver/BattleSolver.cs", ["solver-unit", "solver-integration", "prepare", "game:*"]),
            ("tools/Pal.BattleSolver.Cli/Program.cs", ["solver-integration"]),
            ("tests/Fixtures/SolverBattleFixture.cs", ["solver-unit", "solver-integration"]),
            ("tests/Pal.BattleSolver.UnitTests/BattleSolverTests.cs", ["solver-unit"]),
            ("tests/Pal.BattleSolver.IntegrationTests/SolverCliTests.cs", ["solver-integration"]),
            ("tools/Pal.Extract/Program.cs", ["extract-unit", "extract-integration", "prepare", "game:*"]),
            ("tests/Fixtures/BattleContextTestFixture.cs", ["core-unit", "prepare", "game:*"]),
            ("src/Pal.Game/Scripts/Profiles/PalExplorationProfile.cs", ["game:*", "prepare"]),
            ("tests/Pal.Game.Tests/Tests/WorldMenuAndConfirmTests.cs", ["game:MultiScene"]),
            ("tests/Pal.Game.Tests/Tests/PalMapSceneTests.cs", ["game:Smoke", "game:Map"]),
        };

        foreach (var (path, expected) in cases)
        {
            var res = await RunExplainWithFakeGitAsync(fixture, realRepo, [path]);
            Assert.Equal(0, res.ExitCode);
            Assert.Equal("targeted", ParseMode(res.StdOut));
            Assert.Equal(
                expected.ToHashSet(StringComparer.OrdinalIgnoreCase),
                ParseSelectedTargets(res.StdOut));
        }
    }

    [Fact]
    public async Task AffectedSelection_InfraUnknownAndForceAll_TriggerFullFallback()
    {
        using var fixture = new FakeRepoFixture();
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var fullTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "core-unit", "extract-unit", "extract-integration", "solver-unit", "solver-integration", "prepare", "game:*",
        };

        string[] infraPaths =
        [
            "GodotPal.sln",
            "src/Pal.Core/Pal.Core.csproj",
            "tests/unit.runsettings",
            "src/Pal.Game/project.godot",
            "src/Pal.Game/export_presets.cfg",
            "Makefile",
            "tools/Pal.Build/Program.cs",
            "tests/affected-map.json",
            ".github/workflows/package.yml",
            ".gitignore",
        ];

        foreach (var path in infraPaths)
        {
            var res = await RunExplainWithFakeGitAsync(fixture, realRepo, [path]);
            Assert.Equal(0, res.ExitCode);
            Assert.Equal("full", ParseMode(res.StdOut));
            Assert.Contains($"  {path} ->", res.StdOut, StringComparison.Ordinal);
        }

        var unknownRes = await RunExplainWithFakeGitAsync(fixture, realRepo, ["unmapped/random.txt"]);
        Assert.Equal(0, unknownRes.ExitCode);
        Assert.Equal("full", ParseMode(unknownRes.StdOut));
        Assert.Equal(fullTargets, ParseSelectedTargets(unknownRes.StdOut));
        Assert.Contains("unmapped/random.txt", unknownRes.StdOut, StringComparison.Ordinal);

        var forceAllRes = await RunExplainWithFakeGitAsync(fixture, realRepo, ["docs/README.md"], "--all");
        Assert.Equal(0, forceAllRes.ExitCode);
        Assert.Equal("full", ParseMode(forceAllRes.StdOut));
        Assert.Equal(fullTargets, ParseSelectedTargets(forceAllRes.StdOut));
    }

    [Fact]
    public async Task AffectedSelection_RealGitRepo_PureDocsNoOpAndRenamedCoreFile()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var fakeRepo = fixture.RepoDir;

        File.Copy(Path.Combine(realRepo, "GodotPal.sln"), Path.Combine(fakeRepo, "GodotPal.sln"));
        Directory.CreateDirectory(Path.Combine(fakeRepo, "tests"));
        File.Copy(Path.Combine(realRepo, "tests", "affected-map.json"), Path.Combine(fakeRepo, "tests", "affected-map.json"));

        var excludedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git",
            ".artifacts",
            ".godot",
            "bin",
            "obj",
            "Assets",
            "T3Real",
            "reference",
        };
        var dirStack = new Stack<string>();
        dirStack.Push(realRepo);
        while (dirStack.Count > 0)
        {
            var cur = dirStack.Pop();
            foreach (var entry in new DirectoryInfo(cur).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    if (!excludedDirs.Contains(entry.Name))
                    {
                        dirStack.Push(entry.FullName);
                    }
                }
                else if (entry.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    var rel = Path.GetRelativePath(realRepo, entry.FullName).Replace('\\', '/');
                    var dest = Path.Combine(fakeRepo, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(entry.FullName, dest, overwrite: true);
                }
            }
        }

        FakeRepoFixture.WriteFile(Path.Combine(fakeRepo, "docs", "note.md"), "# note\n");
        FakeRepoFixture.WriteFile(Path.Combine(fakeRepo, "src", "Pal.Core", "Old.cs"), "class Old {}\n");

        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["init", "-b", "main"], fakeRepo)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["config", "user.email", "test@example.com"], fakeRepo)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["config", "user.name", "Test"], fakeRepo)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["add", "-A"], fakeRepo)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["commit", "-m", "base"], fakeRepo)).ExitCode);

        // Pure docs edit -> exit 0 NO-OP
        FakeRepoFixture.WriteFile(Path.Combine(fakeRepo, "docs", "note.md"), "# updated note\n");
        var noopOut = fixture.CreateArtifactDir("noop-out");
        var gitEnv = FakeRepoFixture.CreateGitEnvironment(fakeRepo);
        var noopRes = await PalCliProcessRunner.RunCliAsync(["test", "affected", "--repo-root", fakeRepo, "--base", "main", "--out", noopOut], fakeRepo, gitEnv);
        Assert.Equal(0, noopRes.ExitCode);
        Assert.Contains("NO-OP", noopRes.StdOut, StringComparison.Ordinal);

        var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(noopOut, "run-summary.json")));
        Assert.Equal("passed", summary.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, summary.RootElement.GetProperty("counts").GetProperty("total").GetInt32());

        // Rename Pal.Core file -> --explain shows core-unit and game:Smoke
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["mv", "src/Pal.Core/Old.cs", "src/Pal.Core/New.cs"], fakeRepo)).ExitCode);
        var expOut = fixture.CreateArtifactDir("explain-out");
        var expRes = await PalCliProcessRunner.RunCliAsync(["test", "affected", "--explain", "--repo-root", fakeRepo, "--base", "main", "--out", expOut], fakeRepo, gitEnv);
        Assert.Equal(0, expRes.ExitCode);
        Assert.Contains("core-unit", expRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("game:Smoke", expRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckMap_PassesOnRealRepository_AndDetectsUnregisteredTestProjectAndUnknownCategory()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);

        var realOut = fixture.CreateArtifactDir("real-check-map");
        var realRes = await PalCliProcessRunner.RunCliAsync(["test", "check-map", "--repo-root", realRepo, "--out", realOut], realRepo, timeout: TimeSpan.FromSeconds(120));
        Assert.Equal(0, realRes.ExitCode);
        Assert.Contains("PASS map self-check:", realRes.StdOut, StringComparison.Ordinal);

        // Temp repo with unregistered test project + unknown game category
        var fakeRepo = fixture.RepoDir;
        FakeRepoFixture.WriteFile(Path.Combine(fakeRepo, "GodotPal.sln"),
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Pal.Extra.Tests\", \"tests\\Pal.Extra.Tests\\Pal.Extra.Tests.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n");
        FakeRepoFixture.WriteFile(Path.Combine(fakeRepo, "tests", "Pal.Extra.Tests", "Pal.Extra.Tests.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
        FakeRepoFixture.WriteFile(Path.Combine(fakeRepo, "tests", "Pal.Game.Tests", "Tests", "SampleTests.cs"),
            "[TestSuite]\n[TestCategory(\"Smoke\")]\npublic class SampleTests {}\n");
        FakeRepoFixture.WriteFile(Path.Combine(fakeRepo, "tests", "affected-map.json"),
            """
            {
              "version": 1,
              "smokeGameCategory": "Smoke",
              "testProjects": {},
              "rules": [
                {
                  "name": "bad-cat",
                  "paths": ["src/**"],
                  "targets": ["game:NonExistentCategory"]
                }
              ]
            }
            """);

        var fakeOut = fixture.CreateArtifactDir("fake-check-map");
        var fakeRes = await PalCliProcessRunner.RunCliAsync(["test", "check-map", "--repo-root", fakeRepo, "--out", fakeOut], fakeRepo, timeout: TimeSpan.FromSeconds(60));
        Assert.Equal(1, fakeRes.ExitCode);
        var combined = fakeRes.StdOut + "\n" + fakeRes.StdErr;
        Assert.Contains("missing from TestProjects", combined, StringComparison.Ordinal);
        Assert.Contains("NonExistentCategory", combined, StringComparison.Ordinal);
    }
}
