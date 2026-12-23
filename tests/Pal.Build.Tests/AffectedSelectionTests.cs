using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class AffectedSelectionTests
{
    private static ProcessRunResult RunExplainWithFakeGit(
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

        var outDir = fixture.CreateArtifactDir($"explain-{Guid.NewGuid():N}");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_TEST_FAKE_DIFF_FILE"] = diffFile,
        });

        var args = new List<string> { "test", "affected", "--explain", "--repo-root", repoRoot, "--out", outDir };
        args.AddRange(extraArgs);
        return PalCliProcessRunner.RunCli(args, workingDirectory: repoRoot, environmentOverrides: env);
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
    public void AffectedPreview_BindsDecisionToGitWithoutClaimingExecution()
    {
        using var fixture = new FakeRepoFixture();
        var root = fixture.RepoDir;
        var sha = fixture.InitializeVerificationRepository();
        FakeRepoFixture.WriteFile(Path.Combine(root, "Makefile"), "help:\n");
        fixture.WriteFakeDotnet(1);
        JsonElement Preview(string name)
        {
            var output = fixture.CreateArtifactDir(name);
            var result = PalCliProcessRunner.RunCli(["test", "affected", "--base", "main", "--explain", "--out", output], root, fixture.CreateIsolatedEnv());
            Assert.Equal(0, result.ExitCode);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
            Assert.Equal("preview", doc.RootElement.GetProperty("status").GetString());
            var verification = doc.RootElement.GetProperty("verification");
            Assert.Empty(verification.GetProperty("executed").EnumerateArray());
            Assert.Equal(sha, verification.GetProperty("testedCommit").GetString());
            return verification.Clone();
        }

        var first = Preview("one");
        var second = Preview("two");
        Assert.NotEqual(first.GetProperty("runId").GetString(), second.GetProperty("runId").GetString());
        var plan = first.GetProperty("plan");
        Assert.Equal(plan.GetRawText(), second.GetProperty("plan").GetRawText());
        Assert.Equal(1, plan.GetProperty("version").GetInt32());
        Assert.Equal(sha, plan.GetProperty("baseCommit").GetString());
        Assert.Equal("L3", plan.GetProperty("level").GetString());
        Assert.Contains("build-and-infra-full", plan.GetProperty("escalationReasons").ToString());
        Assert.Contains("Makefile", plan.GetProperty("changes").ToString());
        Assert.Contains("solution-build", plan.GetProperty("required").ToString());
        Assert.Contains("gpu", plan.GetProperty("independent").ToString());
        Assert.Empty(fixture.ReadCalls());
    }

    [Fact]
    public void AffectedForcedFull_PreservesMatchedRulesAndDisallowsFilterDowngrade()
    {
        using var fixture = new FakeRepoFixture();
        fixture.InitializeVerificationRepository();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests/Pal.BattleSolver.UnitTests/Case.cs"), "class Case {}\n");
        var output = fixture.CreateArtifactDir();
        var result = PalCliProcessRunner.RunCli(["test", "affected", "--all", "--filter", "Case", "--explain", "--out", output], fixture.RepoDir);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("L3", result.StdOut);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var plan = doc.RootElement.GetProperty("verification").GetProperty("plan");
        Assert.Contains("tests-solver-unit", plan.GetProperty("modules").ToString());
        Assert.Contains("tests-solver-unit", plan.GetProperty("changes").GetProperty("fileDecisions").ToString());
        Assert.False(plan.GetProperty("options").GetProperty("filtered").GetBoolean());
        Assert.Empty(plan.GetProperty("allowedSkips").EnumerateObject());
    }

    [Fact]
    public void Affected_PublicCiCannotRequestLocalAssets()
    {
        using var fixture = new FakeRepoFixture();
        fixture.InitializeVerificationRepository();
        var output = fixture.CreateArtifactDir();
        var result = PalCliProcessRunner.RunCli(["test", "affected", "--all", "--explain", "--include-real-assets", "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["GITHUB_ACTIONS"] = "true" }));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("local-only", result.StdErr);
        Assert.Empty(fixture.ReadCalls());
    }

    [Fact]
    public void AffectedReport_PreservesPreviewIdentityAfterHeadMovesWithoutPublishingPassOrFail()
    {
        using var fixture = new FakeRepoFixture();
        var sha = fixture.InitializeVerificationRepository();
        var output = fixture.CreateArtifactDir();
        var root = fixture.RepoDir;
        var preview = PalCliProcessRunner.RunCli(["test", "affected", "--explain", "--out", output], root);
        Assert.Equal(0, preview.ExitCode);
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-m", "next"], root).ExitCode);
        var report = PalCliProcessRunner.RunCli(["report", "--from", output], root);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains(sha, report.StdOut);
        Assert.Contains("PREVIEW", report.StdOut);
        Assert.Contains("L0", report.StdOut);
        Assert.Contains("check-map", report.StdOut);
        Assert.DoesNotContain("PASS", report.StdOut);
        Assert.DoesNotContain("FAIL", report.StdOut);
    }

    [Fact]
    public void Verification_RefusesToOverwriteEvidenceFromPreviousRun()
    {
        using var fixture = new FakeRepoFixture();
        fixture.InitializeVerificationRepository();
        var output = fixture.CreateArtifactDir();
        var previous = Path.Combine(output, "run-summary.json");
        FakeRepoFixture.WriteFile(previous, "{\"status\":\"failed\"}");
        var result = PalCliProcessRunner.RunCli(["test", "affected", "--explain", "--json", "--out", output], fixture.RepoDir);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("{\"status\":\"failed\"}", File.ReadAllText(previous));
        Assert.Contains("new output", result.StdErr);
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut);
    }

    [Fact]
    public void AffectedParseFailure_PersistsExitAndStageWithoutPrivateArgumentOrOutputPath()
    {
        using var fixture = new FakeRepoFixture();
        var output = fixture.CreateArtifactDir("private-output");
        var privateArgument = Path.Combine(fixture.RootDir, "private-input");
        var result = PalCliProcessRunner.RunCli(["test", "affected", "--explain", privateArgument, "--out", output], fixture.RepoDir);
        Assert.Equal(1, result.ExitCode);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal(1, summary.GetProperty("exitCode").GetInt32());
        Assert.Equal("error", summary.GetProperty("status").GetString());
        Assert.Contains("argument", summary.GetProperty("errorMsg").GetString());
        Assert.DoesNotContain("private-input", result.StdErr + summary.ToString());
        Assert.DoesNotContain("private-output", summary.ToString());
    }

    [Fact]
    public void AffectedPlanningFailure_PersistsRedactedStageAndNoTestEvidence()
    {
        using var fixture = new FakeRepoFixture();
        var output = fixture.CreateArtifactDir();
        var result = PalCliProcessRunner.RunCli(["test", "affected", "--base", fixture.RootDir, "--out", output], fixture.RepoDir);
        Assert.Equal(1, result.ExitCode);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal("error", summary.GetProperty("status").GetString());
        Assert.Contains("planning", summary.GetProperty("errorMsg").GetString());
        Assert.DoesNotContain(fixture.RootDir, summary.GetProperty("errorMsg").GetString());
        Assert.DoesNotContain(fixture.RootDir, result.StdErr);
        Assert.Equal(1, summary.GetProperty("exitCode").GetInt32());
        Assert.Empty(summary.GetProperty("trxFiles").EnumerateArray());
    }

    [Fact]
    public void AffectedSelection_EmptyAndPureDocs_ReturnsNoOp()
    {
        using var fixture = new FakeRepoFixture();
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();

        var emptyRes = RunExplainWithFakeGit(fixture, realRepo, []);
        Assert.Equal(0, emptyRes.ExitCode);
        Assert.Equal("no-op", ParseMode(emptyRes.StdOut));
        Assert.Empty(ParseSelectedTargets(emptyRes.StdOut));

        var docsRes = RunExplainWithFakeGit(fixture, realRepo, ["docs/README.md", "README.md", "AGENTS.md"]);
        Assert.Equal(0, docsRes.ExitCode);
        Assert.Equal("no-op", ParseMode(docsRes.StdOut));
        Assert.Empty(ParseSelectedTargets(docsRes.StdOut));
    }

    [Fact]
    public void AffectedSelection_CoreSolverExtractFixturesAndGameCategories_SelectExactTargets()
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
            var res = RunExplainWithFakeGit(fixture, realRepo, [path]);
            Assert.Equal(0, res.ExitCode);
            Assert.Equal("targeted", ParseMode(res.StdOut));
            Assert.Equal(
                expected.ToHashSet(StringComparer.OrdinalIgnoreCase),
                ParseSelectedTargets(res.StdOut));
        }
    }

    [Fact]
    public void AffectedSelection_InfraUnknownAndForceAll_TriggerFullFallback()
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
            var res = RunExplainWithFakeGit(fixture, realRepo, [path]);
            Assert.Equal(0, res.ExitCode);
            Assert.Equal("full", ParseMode(res.StdOut));
            Assert.Contains($"  {path} ->", res.StdOut, StringComparison.Ordinal);
        }

        var unknownRes = RunExplainWithFakeGit(fixture, realRepo, ["unmapped/random.txt"]);
        Assert.Equal(0, unknownRes.ExitCode);
        Assert.Equal("full", ParseMode(unknownRes.StdOut));
        Assert.Equal(fullTargets, ParseSelectedTargets(unknownRes.StdOut));
        Assert.Contains("unmapped/random.txt", unknownRes.StdOut, StringComparison.Ordinal);

        var forceAllRes = RunExplainWithFakeGit(fixture, realRepo, ["docs/README.md"], "--all");
        Assert.Equal(0, forceAllRes.ExitCode);
        Assert.Equal("full", ParseMode(forceAllRes.StdOut));
        Assert.Equal(fullTargets, ParseSelectedTargets(forceAllRes.StdOut));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AffectedSelection_RealGitRepo_EmptyAndDocsRunPreflightOnly(bool docs)
    {
        using var fixture = new FakeRepoFixture();
        fixture.InitializeVerificationRepository();
        if (docs) File.AppendAllText(Path.Combine(fixture.RepoDir, "docs/README.md"), "# note\n");
        var output = fixture.CreateArtifactDir();
        var result = PalCliProcessRunner.RunCli(["test", "affected", "--base", "main", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.True(result.ExitCode == 0, result.StdErr);
        Assert.Contains("NO-OP", result.StdOut, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal("no-tests", summary.GetProperty("status").GetString());
        Assert.Equal(0, summary.GetProperty("counts").GetProperty("total").GetInt32());
        var run = summary.GetProperty("verification");
        Assert.Equal("L0", run.GetProperty("plan").GetProperty("level").GetString());
        Assert.Equal(docs ? 1 : 0, run.GetProperty("plan").GetProperty("changes").GetProperty("changedFiles").GetArrayLength());
        Assert.NotEmpty(run.GetProperty("plan").GetProperty("allowedSkips").GetProperty("prepare").GetString()!);
        Assert.Equal(["unit-boundary", "repo-hygiene", "check-map"], run.GetProperty("executed").EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        Assert.Empty(summary.GetProperty("trxFiles").EnumerateArray());
    }

    [Fact]
    public void AffectedSelection_RealGitRepo_RenamedCoreFile()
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

        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["init", "-b", "main"], fakeRepo).ExitCode);
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["config", "user.email", "test@example.com"], fakeRepo).ExitCode);
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["config", "user.name", "Test"], fakeRepo).ExitCode);
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["add", "-A"], fakeRepo).ExitCode);
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["commit", "-m", "base"], fakeRepo).ExitCode);

        // Rename Pal.Core file -> --explain shows core-unit and game:Smoke
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["mv", "src/Pal.Core/Old.cs", "src/Pal.Core/New.cs"], fakeRepo).ExitCode);
        var expOut = fixture.CreateArtifactDir("explain-out");
        var expRes = PalCliProcessRunner.RunCli(["test", "affected", "--explain", "--repo-root", fakeRepo, "--base", "main", "--out", expOut], fakeRepo);
        Assert.Equal(0, expRes.ExitCode);
        Assert.Contains("core-unit", expRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("game:Smoke", expRes.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void CheckMap_PassesOnRealRepository_AndDetectsUnregisteredTestProjectAndUnknownCategory()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);

        var realOut = fixture.CreateArtifactDir("real-check-map");
        var realRes = PalCliProcessRunner.RunCli(["test", "check-map", "--repo-root", realRepo, "--out", realOut], realRepo, timeout: TimeSpan.FromSeconds(120));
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
        var fakeRes = PalCliProcessRunner.RunCli(["test", "check-map", "--repo-root", fakeRepo, "--out", fakeOut], fakeRepo, timeout: TimeSpan.FromSeconds(60));
        Assert.Equal(1, fakeRes.ExitCode);
        var combined = fakeRes.StdOut + "\n" + fakeRes.StdErr;
        Assert.Contains("missing from TestProjects", combined, StringComparison.Ordinal);
        Assert.Contains("NonExistentCategory", combined, StringComparison.Ordinal);
    }
}
