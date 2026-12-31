using System.Text.Json;
using System.Text.Json.Nodes;
using Pal.Build.Arch;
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
        FakeRepoFixture.WriteFile(diffFile, string.Concat(changedFiles.Select(f => $"M\0{f}\0")));

        var winCmd = """
            @echo off
            setlocal
            if "%~1"=="for-each-ref" (
              echo refs/heads/main deadbeef00000000000000000000000000000000
              exit /b 0
            )
            if "%~2"=="--show-prefix" (
              echo.
              exit /b 0
            )
            if "%~2"=="--is-shallow-repository" (
              echo false
              exit /b 0
            )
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
            if [ "$1" = "for-each-ref" ]; then echo 'refs/heads/main deadbeef00000000000000000000000000000000'; exit 0; fi
            if [ "$2" = "--show-prefix" ]; then echo; exit 0; fi
            if [ "$2" = "--is-shallow-repository" ]; then echo false; exit 0; fi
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
    public async Task AffectedPreview_BindsDecisionToGitWithoutClaimingExecution()
    {
        using var fixture = new FakeRepoFixture();
        var root = fixture.RepoDir;
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        FakeRepoFixture.WriteFile(Path.Combine(root, "Makefile"), "help:\n");
        fixture.WriteFakeDotnet(1);
        async Task<JsonElement> PreviewAsync(string name)
        {
            var output = fixture.CreateArtifactDir(name);
            var result = await PalCliProcessRunner.RunCliAsync(["test", "affected", "--base", "main", "--explain", "--out", output], root, fixture.CreateIsolatedEnv());
            Assert.Equal(0, result.ExitCode);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
            Assert.Equal("preview", doc.RootElement.GetProperty("status").GetString());
            var verification = doc.RootElement.GetProperty("verification");
            Assert.Empty(verification.GetProperty("executed").EnumerateArray());
            Assert.Equal(sha, verification.GetProperty("testedCommit").GetString());
            return verification.Clone();
        }

        var first = await PreviewAsync("one");
        var second = await PreviewAsync("two");
        Assert.NotEqual(first.GetProperty("runId").GetString(), second.GetProperty("runId").GetString());
        var plan = first.GetProperty("plan");
        Assert.Equal(plan.GetRawText(), second.GetProperty("plan").GetRawText());
        Assert.Equal(2, plan.GetProperty("version").GetInt32());
        Assert.Equal(2, plan.GetProperty("changes").GetProperty("mapVersion").GetInt32());
        Assert.Equal(sha, plan.GetProperty("baseCommit").GetString());
        Assert.Equal("L3", plan.GetProperty("level").GetString());
        Assert.Contains("build-and-infra-full", plan.GetProperty("escalationReasons").ToString());
        Assert.Contains("Makefile", plan.GetProperty("changes").ToString());
        Assert.Contains("solution-build", plan.GetProperty("required").ToString());
        Assert.Contains("gpu", plan.GetProperty("independent").ToString());
        Assert.Empty(fixture.ReadCalls());
    }

    [Fact]
    public async Task AffectedForcedFull_PreservesMatchedRulesAndDisallowsFilterDowngrade()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests/Pal.BattleSolver.UnitTests/Case.cs"), "class Case {}\n");
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunCliAsync(["test", "affected", "--all", "--filter", "Case", "--explain", "--out", output], fixture.RepoDir);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("L3", result.StdOut);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var plan = doc.RootElement.GetProperty("verification").GetProperty("plan");
        Assert.Equal(["BattleSolver"], plan.GetProperty("modules").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("L1", plan.GetProperty("changes").GetProperty("candidateLevel").GetString());
        Assert.Contains("Explicit full", plan.GetProperty("escalationReasons").ToString());
        Assert.Contains("tests-solver-unit", plan.GetProperty("changes").GetProperty("fileDecisions").ToString());
        Assert.False(plan.GetProperty("options").GetProperty("filtered").GetBoolean());
        Assert.Empty(plan.GetProperty("allowedSkips").EnumerateObject());
    }

    [Fact]
    public async Task Affected_PublicCiCannotRequestLocalAssets()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--all", "--explain", "--include-real-assets", "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["GITHUB_ACTIONS"] = "true" }));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("local-only", result.StdErr);
        Assert.Empty(fixture.ReadCalls());
    }

    [Fact]
    public async Task AffectedReport_PreservesPreviewIdentityAfterHeadMovesWithoutPublishingPassOrFail()
    {
        using var fixture = new FakeRepoFixture();
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        var output = fixture.CreateArtifactDir();
        var root = fixture.RepoDir;
        var preview = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--explain", "--out", output], root);
        Assert.Equal(0, preview.ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-m", "next"], root)).ExitCode);
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], root);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains(sha, report.StdOut);
        Assert.Contains("PREVIEW", report.StdOut);
        Assert.Contains("L0", report.StdOut);
        Assert.Contains("check-map", report.StdOut);
        Assert.DoesNotContain("PASS", report.StdOut);
        Assert.DoesNotContain("FAIL", report.StdOut);
    }

    [Fact]
    public async Task Verification_RefusesToOverwriteEvidenceFromPreviousRun()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var output = fixture.CreateArtifactDir();
        var previous = Path.Combine(output, "run-summary.json");
        FakeRepoFixture.WriteFile(previous, "{\"status\":\"failed\"}");
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--explain", "--json", "--out", output], fixture.RepoDir);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("{\"status\":\"failed\"}", File.ReadAllText(previous));
        Assert.Contains("new output", result.StdErr);
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut);
    }

    [Fact]
    public async Task AffectedParseFailure_PersistsExitAndStageWithoutPrivateArgumentOrOutputPath()
    {
        using var fixture = new FakeRepoFixture();
        var output = fixture.CreateArtifactDir("private-output");
        var privateArgument = Path.Combine(fixture.RootDir, "private-input");
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--explain", privateArgument, "--out", output], fixture.RepoDir);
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
    public async Task AffectedPlanningFailure_PersistsRedactedStageAndNoTestEvidence()
    {
        using var fixture = new FakeRepoFixture();
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--base", fixture.RootDir, "--out", output], fixture.RepoDir);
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

    private static readonly GitComparison SyntheticTrustedGit = new(
        "worktree",
        "deadbeef00000000000000000000000000000000",
        "deadbeef00000000000000000000000000000000",
        null,
        "deadbeef00000000000000000000000000000000",
        []);

    [Fact]
    public async Task AffectedSelection_EmptyAndPureDocs_ReturnsNoOp()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var batch = AffectedSelector.ResolveSelections(
            realRepo,
            [
                ([], false),
                (["docs/README.md", "README.md", "AGENTS.md"], false),
                ([".agents/skills/change-verify/SKILL.md"], false),
            ],
            SyntheticTrustedGit);

        foreach (var selection in batch)
        {
            Assert.Equal("no-op", selection.Mode);
            Assert.Equal("L0", selection.CandidateLevel);
            Assert.Empty(selection.Targets);
        }

        // End-to-end CLI --explain process boundary smoke check with fake Git.
        using var fixture = new FakeRepoFixture();
        var docsRes = await RunExplainWithFakeGitAsync(fixture, realRepo, ["docs/README.md", "README.md", "AGENTS.md"]);
        Assert.True(docsRes.ExitCode == 0, docsRes.StdErr);
        Assert.Equal("no-op", ParseMode(docsRes.StdOut));
        Assert.Empty(ParseSelectedTargets(docsRes.StdOut));
    }

    [Fact]
    public async Task AffectedSelection_CoreSolverExtractFixturesAndGameCategories_SelectExactTargets()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var fullTargets = FullTargets.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var cases = new (string Path, string Level, string[] Targets)[]
        {
            ("src/Pal.Core/Battle/BattleEngine.cs", "L3", FullTargets),
            ("src/Pal.Core/Battle/BattleCommand.cs", "L2", ["build-unit", "core-unit", "extract-unit", "extract-integration", "solver-unit", "solver-integration", "prepare", "game:Smoke"]),
            ("src/Pal.BattleSolver/BattleSolver.cs", "L2", ["solver-unit", "solver-integration", "prepare", "game:Smoke"]),
            ("tools/Pal.BattleSolver.Cli/Program.cs", "L1", ["solver-unit", "solver-integration"]),
            ("tests/Fixtures/SolverBattleFixture.cs", "L3", FullTargets),
            ("tests/Pal.BattleSolver.UnitTests/BattleSolverTests.cs", "L1", ["solver-unit"]),
            ("tests/Pal.BattleSolver.IntegrationTests/SolverCliTests.cs", "L1", ["solver-integration"]),
            ("src/Pal.Gameplay.GAS/GrantSource.cs", "L1", ["gas-unit", "rpg-unit", "tabledata-unit"]),
            ("src/Pal.Gameplay.GAS/Effects/NewEffectSpec.cs", "L1", ["gas-unit", "rpg-unit", "tabledata-unit"]),
            ("tests/Pal.Gameplay.GAS.UnitTests/GrantSourceTests.cs", "L1", ["gas-unit"]),
            ("src/Pal.Gameplay.Inventory/ItemId.cs", "L1", ["inventory-unit", "rpg-unit"]),
            ("src/Pal.Gameplay.Inventory/NewExchangeSnapshot.cs", "L1", ["inventory-unit", "rpg-unit"]),
            ("tests/Pal.Gameplay.Inventory.UnitTests/ItemIdTests.cs", "L1", ["inventory-unit"]),
            ("src/Pal.Gameplay.Interaction/InteractableId.cs", "L1", ["interaction-unit", "rpg-unit"]),
            ("src/Pal.Gameplay.Interaction/InteractableSpecValidator.cs", "L1", ["interaction-unit", "rpg-unit"]),
            ("tests/Pal.Gameplay.Interaction.UnitTests/InteractableSpecValidatorTests.cs", "L1", ["interaction-unit"]),
            ("src/Pal.Gameplay.Narrative/NarrativeCompiler.cs", "L1", ["narrative-unit"]),
            ("tests/Pal.Gameplay.Narrative.UnitTests/StandaloneLibraryBoundaryTests.cs", "L1", ["narrative-unit"]),
            ("src/Pal.Gameplay.TableData/TableDataLoader.cs", "L1", ["rpg-unit", "tabledata-unit"]),
            ("src/Pal.Gameplay.TableData/GasTableMapper.cs", "L1", ["rpg-unit", "tabledata-unit"]),
            ("src/Pal.Gameplay.TableData/BattleEncounterMapper.cs", "L1", ["rpg-unit", "tabledata-unit"]),
            ("src/Pal.Gameplay.TableData/NewGeneratedMapper.cs", "L1", ["rpg-unit", "tabledata-unit"]),
            ("tests/Pal.Gameplay.TableData.UnitTests/TableDataLoaderTests.cs", "L1", ["tabledata-unit"]),
            ("src/Pal.Rpg/Battle/TurnScheduling/TurnActionScheduler.cs", "L1", ["rpg-unit"]),
            ("tests/Pal.Rpg.Tests/Battle/TurnScheduling/TurnActionSchedulerTests.cs", "L1", ["rpg-unit"]),
            ("tabledata/data/cue_refs.csv", "L3", FullTargets),
            ("tools/Luban/VERSION.json", "L3", FullTargets),
            ("tools/Pal.Extract/Program.cs", "L2", ["build-unit", "extract-unit", "extract-integration", "prepare", "solver-integration", "game:Smoke"]),
            ("tests/Fixtures/BattleContextTestFixture.cs", "L3", FullTargets),
            ("tests/Fixtures/OwnedFixtureDirectory.cs", "L3", FullTargets),
            ("src/Pal.Game/Scripts/Profiles/PalExplorationProfile.cs", "L3", FullTargets),
            ("tests/Pal.Game.Tests/Tests/WorldMenuAndConfirmTests.cs", "L2", ["game:MultiScene", "game:Smoke"]),
            ("tests/Pal.Game.Tests/Tests/PalMapSceneTests.cs", "L3", FullTargets),
            (".agents/skills/change-verify/script.py", "L3", FullTargets),
        };

        var results = AffectedSelector.ResolveSelections(
            realRepo,
            cases.Select(c => ((IReadOnlyList<string>)[c.Path], false)),
            SyntheticTrustedGit);

        for (var i = 0; i < cases.Length; i++)
        {
            var (_, level, targets) = cases[i];
            var sel = results[i];
            Assert.Equal("full", sel.Mode);
            Assert.Equal(fullTargets, sel.Targets.ToHashSet(StringComparer.OrdinalIgnoreCase));
            Assert.Equal(level, sel.CandidateLevel);
            Assert.Equal(targets.Order(StringComparer.Ordinal), sel.CandidateTargets.Order(StringComparer.Ordinal));
            if (level != "L3") Assert.Contains("admitted", sel.Reason, StringComparison.OrdinalIgnoreCase);
        }

        // End-to-end CLI --explain formatting smoke test.
        using var fixture = new FakeRepoFixture();
        var cliRes = await RunExplainWithFakeGitAsync(fixture, realRepo, ["src/Pal.Gameplay.Inventory/ItemId.cs"]);
        Assert.True(cliRes.ExitCode == 0, cliRes.StdErr);
        Assert.Equal("full", ParseMode(cliRes.StdOut));
        Assert.Equal(fullTargets, ParseSelectedTargets(cliRes.StdOut));
        var candidate = Assert.Single(cliRes.StdOut.Split('\n'), s => s.StartsWith("Candidate ", StringComparison.Ordinal));
        Assert.StartsWith("Candidate L1: ", candidate, StringComparison.Ordinal);
        Assert.Equal(["inventory-unit", "rpg-unit"], candidate["Candidate L1: ".Length..].Trim().Split(", "));
        Assert.Contains("admitted", cliRes.StdOut, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] FullTargets = ["core-unit", "gas-unit", "inventory-unit", "interaction-unit", "narrative-unit", "tabledata-unit", "rpg-unit", "extract-unit", "extract-integration", "solver-unit",
        "solver-integration", "prepare", "game:*", "build-unit", "analyzers-unit"];

    [Fact]
    public async Task AffectedSelection_InfraUnknownAndForceAll_TriggerFullFallback()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var fullTargets = FullTargets.ToHashSet(StringComparer.OrdinalIgnoreCase);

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

        var allQueries = infraPaths.Select(p => ((IReadOnlyList<string>)[p], false))
            .Append(((IReadOnlyList<string>)["unmapped/random.txt"], false))
            .Append(((IReadOnlyList<string>)["docs/README.md"], true))
            .ToArray();
        var results = AffectedSelector.ResolveSelections(realRepo, allQueries, SyntheticTrustedGit);

        for (var i = 0; i < infraPaths.Length; i++)
        {
            var path = infraPaths[i];
            var sel = results[i];
            Assert.Equal("full", sel.Mode);
            Assert.Equal("L3", sel.CandidateLevel);
            Assert.Equal(fullTargets, sel.Targets.ToHashSet(StringComparer.OrdinalIgnoreCase));
            Assert.Contains(sel.FileDecisions, d => d.File == path);
        }

        var unknownSel = results[^2];
        Assert.Equal("full", unknownSel.Mode);
        Assert.Equal(fullTargets, unknownSel.Targets.ToHashSet(StringComparer.OrdinalIgnoreCase));
        Assert.Contains("unmapped/random.txt", unknownSel.UnmatchedFiles, StringComparer.Ordinal);

        var forceAllSel = results[^1];
        Assert.Equal("full", forceAllSel.Mode);
        Assert.Equal(fullTargets, forceAllSel.Targets.ToHashSet(StringComparer.OrdinalIgnoreCase));

        // End-to-end CLI --explain --all smoke test.
        using var fixture = new FakeRepoFixture();
        var forceAllRes = await RunExplainWithFakeGitAsync(fixture, realRepo, ["docs/README.md"], "--all");
        Assert.Equal(0, forceAllRes.ExitCode);
        Assert.Equal("full", ParseMode(forceAllRes.StdOut));
        Assert.Equal(fullTargets, ParseSelectedTargets(forceAllRes.StdOut));
    }

    private static (string Source, string Destination) WriteSolutionInputs(FixtureDirectory fixture, string project)
    {
        var source = Path.Combine(fixture.Root, "source");
        var destination = Directory.CreateDirectory(Path.Combine(fixture.Root, "destination")).FullName;
        FakeRepoFixture.WriteFile(Path.Combine(source, "GodotPal.sln"),
            $"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"Listed\", \"{project}\", \"{{11111111-1111-1111-1111-111111111111}}\"\nEndProject\n");
        FakeRepoFixture.WriteFile(Path.Combine(source, AffectedSelector.DefaultMapPath), "{}\n");
        return (source, destination);
    }

    [Fact]
    public void CopyAffectedInputs_CopiesOnlySolutionProjects()
    {
        using var fixture = new FixtureDirectory();
        const string listed = "src/deep/nested/Listed.csproj";
        const string unlisted = "tests/temporary/repo/nested/Unlisted.csproj";
        var (source, destination) = WriteSolutionInputs(fixture, listed.Replace('/', '\\'));
        FakeRepoFixture.WriteFile(Path.Combine(source, listed), "<Project />\n");
        FakeRepoFixture.WriteFile(Path.Combine(source, unlisted), "<Project />\n");

        CopyAffectedInputs(source, destination);

        Assert.Equal("<Project />\n", File.ReadAllText(Path.Combine(destination, listed)));
        Assert.False(File.Exists(Path.Combine(destination, unlisted)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("../Outside.csproj")]
    [InlineData(@"nested\..\Listed.csproj")]
    public void CopyAffectedInputs_RejectsAbsolutePathsAndTraversal(string? relativePath)
    {
        using var fixture = new FixtureDirectory();
        var project = relativePath ?? Path.Combine(fixture.Root, "Outside.csproj");
        var (source, destination) = WriteSolutionInputs(fixture, project);

        Assert.Throws<InvalidDataException>(() => CopyAffectedInputs(source, destination));
    }

    [Theory]
    [InlineData("src/Pal.Game/Assets/Extra.csproj")]
    [InlineData("src/pal.game/ASSETS/Extra.csproj")]
    [InlineData("data/Extra.csproj")]
    [InlineData("tests/pal-fixture-0123456789abcdef0123456789abcdef/Extra.csproj")]
    [InlineData("tests/repo-hygiene-0123456789abcdef0123456789abcdef/Extra.csproj")]
    public void CopyAffectedInputs_RejectsProtectedProjectsBeforeCopy(string project)
    {
        using var fixture = new FixtureDirectory();
        var (source, destination) = WriteSolutionInputs(fixture, project);
        FakeRepoFixture.WriteFile(Path.Combine(source, project), "<Project />\n");

        var error = Assert.Throws<InvalidDataException>(() => CopyAffectedInputs(source, destination));
        Assert.DoesNotContain(fixture.Root, error.ToString());
        Assert.DoesNotContain("Extra.csproj", error.ToString());
        Assert.False(Path.Exists(Path.GetDirectoryName(Path.Combine(destination, project))));
    }

    [Fact]
    public void CopyAffectedInputs_RejectsMissingStagingProjectBeforeProbing()
    {
        using var fixture = new FixtureDirectory();
        string project = OperatingSystem.IsWindows()
            ? "tests/PAL-Fixture-0123456789ABCDEF0123456789ABCDEF/Extra.csproj"
            : "tests/pal-fixture-0123456789abcdef0123456789abcdef/Extra.csproj";
        var (source, destination) = WriteSolutionInputs(fixture, project);

        Assert.Throws<InvalidDataException>(() => CopyAffectedInputs(source, destination));
        Assert.False(Path.Exists(Path.GetDirectoryName(Path.Combine(destination, project))));
    }

    [Fact]
    public async Task CopyAffectedInputs_RejectsLinkedProjectParent()
    {
        using var fixture = new FixtureDirectory();
        var (source, destination) = WriteSolutionInputs(fixture, "src/linked/nested/Listed.csproj");
        var target = Path.Combine(fixture.Root, "target");
        FakeRepoFixture.WriteFile(Path.Combine(target, "nested", "Listed.csproj"), "<Project />\n");
        await fixture.CreateDirectoryLinkAsync(Path.Combine(source, "src", "linked"), target);

        Assert.Throws<InvalidDataException>(() => CopyAffectedInputs(source, destination));
    }

    [Fact]
    public void CopyAffectedInputs_FailsForMissingSolutionProject()
    {
        using var fixture = new FixtureDirectory();
        var (source, destination) = WriteSolutionInputs(fixture, "src/Missing.csproj");
        Directory.CreateDirectory(Path.Combine(source, "src"));

        Assert.Throws<FileNotFoundException>(() => CopyAffectedInputs(source, destination));
    }

    [Fact]
    public void AffectedSelection_SamplePalRpgDemo_IncludesGameplayInteractionModuleAndTarget()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        var map = AffectedSelector.LoadMap(realRepo);
        var demoRule = Assert.Single(map.Rules, r => string.Equals(r.Name, "sample-pal-rpg-demo", StringComparison.Ordinal));
        Assert.NotNull(demoRule.Modules);
        Assert.NotNull(demoRule.Targets);
        Assert.Contains("GameplayInteraction", demoRule.Modules, StringComparer.Ordinal);
        Assert.Contains("interaction-unit", demoRule.Targets, StringComparer.Ordinal);

        var result = AffectedSelector.ResolveSelections(
            realRepo,
            [((IReadOnlyList<string>)["samples/Pal.Rpg.Demo/Scripts/DemoMainController.cs"], false)],
            SyntheticTrustedGit)[0];
        Assert.Equal("full", result.Mode);
        Assert.Contains("GameplayInteraction", result.Modules, StringComparer.Ordinal);
        Assert.Contains("interaction-unit", result.Targets, StringComparer.Ordinal);
    }

    private static void CopyAffectedInputs(string source, string destination)
    {
        RejectLink(source);
        RejectLink(destination);
        CopyFile("GodotPal.sln");
        CopyFile(AffectedSelector.DefaultMapPath);
        // Read the same solution snapshot as the CLI, never enumerate unrelated test fixtures.
        foreach (var project in AffectedSelector.GetSolutionProjects(destination))
        {
            // Apply the CLI's protected-path policy before probing or creating any project directory.
            try
            {
                _ = AffectedSelector.CheckedProjectPath(source, project);
            }
            catch (IOException ex) when (ex is not FileNotFoundException)
            {
                throw new InvalidDataException("Unsafe solution project path.");
            }
            CopyFile(project);
        }

        void CopyFile(string relativePath)
        {
            var parts = relativePath.Split('/');
            var from = source;
            var to = destination;
            foreach (var part in parts[..^1])
            {
                from = Path.Combine(from, part);
                RejectLink(from);
                to = Path.Combine(to, part);
                Directory.CreateDirectory(to);
                RejectLink(to);
            }

            var file = Path.Combine(from, parts[^1]);
            RejectLink(file);
            File.Copy(file, Path.Combine(to, parts[^1]));
        }

        static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Solution inputs must not cross reparse points.");
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AffectedSelection_RealGitRepo_EmptyAndDocsRunPreflightOnly(bool docs)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        if (docs) File.AppendAllText(Path.Combine(fixture.RepoDir, "docs/README.md"), "# note\n");
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--base", "main", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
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
    public async Task AffectedSelection_RealGitRepo_RenamedCoreFile()
    {
        using var fixture = new FakeRepoFixture();
        var fakeRepo = fixture.RepoDir;
        await fixture.InitializeVerificationRepositoryAsync();
        const string before = "src/Pal.Core/Menu/MenuFrameInputLatch.cs";
        const string after = "src/Pal.Core/Input/TouchJoystickController.cs";
        // The new name is registered by the current map, but must not already exist at the comparison base.
        File.Move(Path.Combine(fakeRepo, after), Path.Combine(fixture.RootDir, "old-target.cs"));
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com",
            "commit", "-am", "base before move"], fakeRepo)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["mv", before, after], fakeRepo)).ExitCode);
        var expOut = fixture.CreateArtifactDir("explain-out");
        var expRes = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--explain", "--repo-root", fakeRepo, "--base", "main", "--out", expOut], fakeRepo);
        Assert.True(expRes.ExitCode == 0, expRes.StdErr);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(expOut, "run-summary.json")));
        var changes = doc.RootElement.GetProperty("verification").GetProperty("plan").GetProperty("changes");
        Assert.Contains(before, changes.GetProperty("git").GetProperty("removedPaths").ToString());
        Assert.Contains(after, changes.GetProperty("changedFiles").ToString());
        Assert.Equal(["Menu", "Mobile"], changes.GetProperty("modules").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["Menu", "Mobile", "Smoke"], changes.GetProperty("requiredSets").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("core-unit", changes.GetProperty("candidateTargets").ToString());
        Assert.Contains("game:Smoke", changes.GetProperty("candidateTargets").ToString());
        Assert.Equal("L3", changes.GetProperty("actualLevel").GetString());
    }

    [Theory]
    [InlineData("../../../outside.cs")]
    [InlineData("..\\..\\..\\outside.cs")]
    [InlineData("../../.git/config.cs")]
    [InlineData("/tests/outside.cs")]
    [InlineData("C:/tests/outside.cs")]
    [InlineData("$(Output)/sample.cs")]
    [InlineData("../Fixtures/Other.csproj")]
    public void RepositoryFixture_OnlyStagesLiteralInputsInsideTheRepository(string path)
    {
        using var fixture = new FakeRepoFixture();
        var from = Path.Combine(fixture.RepoDir, "tests", "Pal.Build.Tests");
        Assert.Throws<InvalidDataException>(() => FakeRepoFixture.CheckedInput(fixture.RepoDir, from, path, ".cs"));
        Assert.Equal(Path.Combine(fixture.RepoDir, "tests", "Fixtures", "Sample.cs"),
            FakeRepoFixture.CheckedInput(fixture.RepoDir, from, "../Fixtures/Sample.cs", ".cs"));
    }

    [Theory]
    [InlineData("missing-suite", "public Game suite")]
    [InlineData("duplicate-suite", "public Game suite")]
    [InlineData("conflicting-owner", "Overlaps rule")]
    [InlineData("missing-input", "missing mapped input")]
    public async Task CheckMap_RejectsStaleCatalogAndCompetingOwners(string problem, string expected)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var suites = Path.Combine(fixture.RepoDir, "tests/Pal.Game.Tests/Tests/SyntheticSuites.cs");
        var map = Path.Combine(fixture.RepoDir, "tests/affected-map.json");
        switch (problem)
        {
            case "missing-suite": File.WriteAllText(suites, File.ReadAllText(suites).Replace("WorldMenuAndConfirmTests", "RenamedTests")); break;
            case "duplicate-suite": File.AppendAllText(suites, "[TestSuite][TestCategory(\"Smoke\")] public class WorldMenuAndConfirmTests {}\n"); break;
            case "conflicting-owner": File.WriteAllText(map, File.ReadAllText(map).Replace("src/Pal.Core/Input/TouchJoystickController.cs", "src/Pal.Core/Menu/MenuFrameInputLatch.cs")); break;
            case "missing-input": File.WriteAllText(map, File.ReadAllText(map).Replace("MenuFrameInputLatch.cs", "MissingLatch.cs")); break;
        }
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "check-map", "--out", fixture.CreateArtifactDir()], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(expected, result.StdOut + result.StdErr);
    }

    [Fact]
    public async Task AffectedSelection_RealGitForkKeepsBothCopyEndpointsAndAllLocalLayers()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var root = fixture.RepoDir;
        async Task<string> GitAsync(params string[] args)
        {
            var result = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], root);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.Trim();
        }
        const string source = "src/Pal.Core/Menu/MenuFrameInputLatch.cs";
        const string copy = "src/Pal.Core/Input/TouchJoystickController.cs";
        const string removed = "src/Pal.Core/Menu/MenuWindowTheme.cs";
        const string staged = "src/Pal.Core/Menu/SelectedBlinkClock.cs";
        const string untracked = "docs/new file.md";
        File.WriteAllText(Path.Combine(root, source), "class UniqueCopySource {}\n");
        File.Delete(Path.Combine(root, copy));
        await GitAsync("commit", "-am", "fork point");
        var common = await GitAsync("rev-parse", "HEAD");
        File.AppendAllText(Path.Combine(root, "docs/README.md"), "base only\n");
        await GitAsync("commit", "-am", "base only");
        var baseTip = await GitAsync("rev-parse", "HEAD");
        await GitAsync("switch", "-c", "feature", common);
        File.Copy(Path.Combine(root, source), Path.Combine(root, copy));
        await GitAsync("add", copy);
        await GitAsync("commit", "-m", "copy");
        var original = File.ReadAllBytes(Path.Combine(root, staged));
        File.AppendAllText(Path.Combine(root, staged), "staged\n");
        await GitAsync("add", staged);
        File.WriteAllBytes(Path.Combine(root, staged), original);
        File.Delete(Path.Combine(root, removed));
        File.WriteAllText(Path.Combine(root, untracked), "new\n");
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--explain", "--base", "main", "--out", output], root, fixture.CreateIsolatedEnv());
        Assert.True(result.ExitCode == 0, result.StdErr);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var changes = doc.RootElement.GetProperty("verification").GetProperty("plan").GetProperty("changes");
        var git = changes.GetProperty("git");
        Assert.Equal(common, git.GetProperty("mergeBase").GetString());
        Assert.Equal(baseTip, git.GetProperty("baseTip").GetString());
        Assert.Equal([removed], git.GetProperty("removedPaths").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(new[] { source, copy, removed, staged, untracked }.Order(StringComparer.Ordinal),
            changes.GetProperty("changedFiles").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(["Menu", "Mobile"], changes.GetProperty("modules").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal("L3", changes.GetProperty("actualLevel").GetString());
    }

    [Theory]
    [InlineData("missing-default", "No trustworthy Git comparison base.")]
    [InlineData("missing-explicit", "No trustworthy Git comparison base.")]
    [InlineData("ambiguous", "Ambiguous Git comparison base.")]
    [InlineData("unrelated", "No common Git ancestor.")]
    public async Task AffectedSelection_UntrustedBaseCannotAuthorizeDocsOnly(string problem, string reason)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var root = fixture.RepoDir;
        async Task<string> GitAsync(params string[] args)
        {
            var result = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], root);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.Trim();
        }
        string[] comparison = problem switch
        {
            "missing-default" => [],
            "missing-explicit" => ["--base", "no-such-base"],
            "unrelated" => ["--base", await GitAsync("commit-tree", "HEAD^{tree}", "-m", "independent root")],
            _ => ["--base", "main"],
        };
        if (problem == "missing-default") await GitAsync("branch", "-m", "topic");
        if (problem == "ambiguous") await GitAsync("tag", "main");
        File.AppendAllText(Path.Combine(root, "docs/README.md"), "docs only\n");
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--explain", .. comparison, "--out", output], root, fixture.CreateIsolatedEnv());
        Assert.True(result.ExitCode == 0, result.StdErr);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var run = doc.RootElement.GetProperty("verification");
        var plan = run.GetProperty("plan");
        Assert.Equal("L3", plan.GetProperty("level").GetString());
        Assert.Empty(plan.GetProperty("allowedSkips").EnumerateObject());
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("baseCommit").ValueKind);
        Assert.Contains(reason, plan.GetProperty("changes").GetProperty("git").GetProperty("trustFailures").ToString());
        Assert.Empty(run.GetProperty("executed").EnumerateArray());
    }

    [Fact]
    public async Task AffectedSelection_ForcedFullCannotHideAnUnownedTestSource()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        const string privateName = "PrivateSentinelTests.cs";
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests", "Unregistered", privateName), "class Unregistered {}\n");
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--all", "--explain", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        Assert.Equal(1, doc.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains("No registered owner", result.StdErr);
        Assert.DoesNotContain(privateName, result.StdErr + doc.RootElement.GetProperty("errorMsg").GetString());
        Assert.Empty(doc.RootElement.GetProperty("trxFiles").EnumerateArray());
    }

    [Fact]
    public async Task AffectedSelection_ShallowBoundaryNeverAuthorizesDocumentationExemption()
    {
        using var fixture = new FakeRepoFixture();
        var head = await fixture.InitializeVerificationRepositoryAsync();
        File.WriteAllText(Path.Combine(fixture.RepoDir, ".git/shallow"), head + "\n");
        File.AppendAllText(Path.Combine(fixture.RepoDir, "docs/README.md"), "docs only\n");
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--explain", "--base", "main", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.True(result.ExitCode == 0, result.StdErr);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var plan = doc.RootElement.GetProperty("verification").GetProperty("plan");
        Assert.Equal("L3", plan.GetProperty("level").GetString());
        Assert.Contains("Shallow Git history.", plan.GetProperty("changes").GetProperty("git").GetProperty("trustFailures").ToString());
        Assert.Empty(doc.RootElement.GetProperty("trxFiles").EnumerateArray());
    }

    [Fact]
    public async Task CheckMap_PassesOnRealRepository_AndDetectsUnregisteredTestProjectAndUnknownCategory()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);

        var realOut = fixture.CreateArtifactDir("real-check-map");
        var realRes = await PalCliProcessRunner.RunInProcessAsync(["test", "check-map", "--repo-root", realRepo, "--out", realOut], realRepo, timeout: TimeSpan.FromSeconds(120));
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
        var fakeRes = await PalCliProcessRunner.RunInProcessAsync(["test", "check-map", "--repo-root", fakeRepo, "--out", fakeOut], fakeRepo, timeout: TimeSpan.FromSeconds(60));
        Assert.Equal(1, fakeRes.ExitCode);
        var combined = fakeRes.StdOut + "\n" + fakeRes.StdErr;
        Assert.Contains("missing from TestProjects", combined, StringComparison.Ordinal);
        Assert.Contains("NonExistentCategory", combined, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AffectedRules_SkipsConcurrentTestStagingDirectories_ButRejectsUnownedTests()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests", "pal-fixture-0123456789abcdef0123456789abcdef", "Transient.cs"), "class Transient {}\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests", "repo-hygiene-fedcba9876543210fedcba9876543210", "Transient.cs"), "class Transient {}\n");

        var ok = AffectedSelector.ResolveSelections(fixture.RepoDir, [(["docs/README.md"], false)], SyntheticTrustedGit)[0];
        Assert.Equal("no-op", ok.Mode);

        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests", "Unowned", "Leak.cs"), "class Leak {}\n");
        var ex = Assert.Throws<AffectedAnalysisException>(() =>
            AffectedSelector.ResolveSelections(fixture.RepoDir, [(["docs/README.md"], false)], SyntheticTrustedGit));
        Assert.Contains("No registered owner for test source", ex.SafeMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AffectedSelection_RetiredDeletedTestSource_EscalatesToFullL3AndPassesReplay()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var root = fixture.RepoDir;
        async Task<string> GitAsync(params string[] args)
        {
            var res = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], root);
            Assert.True(res.ExitCode == 0, res.StdErr);
            return res.StdOut.Trim();
        }

        const string retiredSource = "tests/Pal.Retired.Tests/RetiredContractTests.cs";
        var retiredFullPath = Path.Combine(root, retiredSource.Replace('/', Path.DirectorySeparatorChar));
        FakeRepoFixture.WriteFile(retiredFullPath, "public sealed class RetiredContractTests {}\n");
        await GitAsync("add", retiredSource);
        await GitAsync("commit", "-m", "base with retired test source");

        await GitAsync("switch", "-c", "feature");
        File.Delete(retiredFullPath);
        await GitAsync("commit", "-am", "retire test project");

        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "affected", "--explain", "--base", "main", "--out", output],
            root,
            fixture.CreateIsolatedEnv());
        Assert.True(result.ExitCode == 0, result.StdErr);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var planElement = doc.RootElement.GetProperty("verification").GetProperty("plan");
        Assert.Equal("L3", planElement.GetProperty("level").GetString());

        var changes = planElement.GetProperty("changes");
        Assert.Equal("full", changes.GetProperty("mode").GetString());
        Assert.Equal("L3", changes.GetProperty("candidateLevel").GetString());
        Assert.Equal([retiredSource], changes.GetProperty("git").GetProperty("removedPaths").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal([retiredSource], changes.GetProperty("unmatchedFiles").EnumerateArray().Select(p => p.GetString()));

        var decision = Assert.Single(changes.GetProperty("fileDecisions").EnumerateArray());
        Assert.Equal(retiredSource, decision.GetProperty("file").GetString());
        Assert.Empty(decision.GetProperty("rules").EnumerateArray());
        Assert.Equal("full", decision.GetProperty("action").GetString());
        Assert.Equal("Unmatched path: unknown production or shared input.", decision.GetProperty("reason").GetString());

        // Execute full verification with fake tools so report exercises VerificationPlan.ReadForReplay -> AffectedRules.ReplayV2.
        TestOrchestrationTestBase.SeedWarmGodotImportCache(root);
        TestOrchestrationTestBase.WriteFakeSmartDotnet(fixture);
        var trx = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trx, TestOrchestrationTestBase.PassingTrxXml);
        var runOutput = fixture.CreateArtifactDir("run-replay");
        var runResult = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "affected", "--base", "main", "--godot-path", TestOrchestrationTestBase.WriteFakeGodot(fixture), "--out", runOutput],
            root,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_TRX_SRC"] = trx,
                ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
            }));
        Assert.True(runResult.ExitCode == 0, runResult.StdErr);

        // ReplayV2 accepts the recorded deleted-test fallback decision when Git RemovedPaths witnesses deletion.
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", runOutput], root);
        Assert.True(report.ExitCode == 0, report.StdErr);
        Assert.Contains("PASS", report.StdOut, StringComparison.Ordinal);
        Assert.Contains("L3", report.StdOut, StringComparison.Ordinal);

        // Negative guard: ReplayV2 rejects an unmatched tests/**/*.cs decision if removedPaths no longer witnesses it.
        var summaryPath = Path.Combine(runOutput, "run-summary.json");
        var forgedSummary = JsonNode.Parse(File.ReadAllText(summaryPath))!;
        forgedSummary["verification"]!["plan"]!["changes"]!["git"]!["removedPaths"] = new JsonArray();
        File.WriteAllText(summaryPath, forgedSummary.ToJsonString());
        var forgedReport = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", runOutput], root);
        Assert.Equal(1, forgedReport.ExitCode);
        Assert.Contains("InvalidDataException", forgedReport.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void AffectedSelection_UnownedTestSourceNotInRemovedPaths_StillThrowsTestOwner()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        const string unownedSource = "tests/Pal.Retired.Tests/UnownedActiveTests.cs";

        var withEmptyRemoved = Assert.Throws<AffectedAnalysisException>(() =>
            AffectedSelector.ResolveSelections(realRepo, [([unownedSource], false)], SyntheticTrustedGit));
        Assert.Equal("affected.test-owner", withEmptyRemoved.Code);

        var withoutGit = Assert.Throws<AffectedAnalysisException>(() =>
            AffectedSelector.ResolveSelections(realRepo, [([unownedSource], false)], git: null));
        Assert.Equal("affected.test-owner", withoutGit.Code);
    }
}
