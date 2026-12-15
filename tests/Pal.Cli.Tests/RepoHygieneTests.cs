using System.Text;
using Pal.Cli.Tests.Fixtures;
using Xunit;

namespace Pal.Cli.Tests;

public sealed class RepoHygieneTests : IDisposable
{
    private readonly string _root;

    public RepoHygieneTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "repo-hygiene-tests-" + Guid.NewGuid().ToString("N"));
        ResetFixture();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    private void Put(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        FakeRepoFixture.WriteFile(full, content);
    }

    private void ResetFixture()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        Directory.CreateDirectory(_root);
        Put("README.md", "# Root\n\nSee [Docs](docs/README.md) and [Arch](ARCHITECTURE.md#overview).\n");
        Put("AGENTS.md", "# Agents\n\nSee [Docs](docs/README.md).\n");
        Put("ARCHITECTURE.md", "# Architecture\n\n## Overview\n\nDetails.\n");
        Put("docs/README.md", "# Docs\n\n- [Guide](design/guide.md#section-one)\n- [Archive](archive/README.md)\n");
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nSee [self](#section-one).\n");
        Put("docs/archive/README.md", "# Archive Index\n");
        Put("docs/archive/design/old.md", "# Old Archived Doc\n");
    }

    private ProcessRunResult RunHygiene(bool allDocs = true)
    {
        var args = new List<string>
        {
            "test",
            "check-hygiene",
            "--repo-root",
            _root,
            "--out",
            Path.Combine(_root, ".artifacts", "hygiene-out"),
        };
        if (allDocs)
        {
            args.Add("--all-docs");
        }

        return PalCliProcessRunner.RunCli(args, workingDirectory: Path.GetTempPath());
    }

    private static string Combined(ProcessRunResult result) => result.StdOut + "\n" + result.StdErr;

    [Fact]
    public void ValidLinksAnchorsAndExemptArchive_Pass()
    {
        var result = RunHygiene();
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("PASS repo-hygiene", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownBrokenLinksAnchorsOrphansAndFencedBlocks_Enforced()
    {
        Put("docs/README.md", "# Docs\n\n- [Guide](design/guide.md#missing-anchor)\n- [Archive](archive/README.md)\n");
        Assert.Contains("[hygiene:broken-anchor]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nSee [bad](#nonexistent).\n");
        Assert.Contains("[hygiene:broken-anchor]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("docs/design/orphan.md", "# Orphan\n\nNobody links here.\n");
        Assert.Contains("[hygiene:orphan-doc]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\n```markdown\n[fake](missing.md#bad)\n```\n");
        Assert.Equal(0, RunHygiene().ExitCode);

        ResetFixture();
        Put("data/raw/README.md", "# Raw\n\nSee [Broken](../../README.md#nonexistent-heading).\n");
        Assert.Contains("[hygiene:broken-anchor]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("data/raw/README.md", "# Raw\n\nPath: C:/Users/alice/scoop/godot.exe\n");
        Assert.Contains("[hygiene:private-path]", Combined(RunHygiene()), StringComparison.Ordinal);
    }

    [Fact]
    public void RetiredScriptsProcessPrivacyAndRunsettings_Enforced()
    {
        Put("scripts/Test-M0.ps1", "# retired\n");
        Assert.Contains("[hygiene:retired-script]", Combined(RunHygiene()), StringComparison.Ordinal);

        foreach (var retiredPrep in new[] { "Prepare-BattleContext.ps1", "Prepare-BattleData.ps1", "Prepare-GameScene.ps1", "Prepare-StoryPackage.ps1" })
        {
            ResetFixture();
            Put($"scripts/{retiredPrep}", "# retired\n");
            Assert.Contains("[hygiene:retired-script]", Combined(RunHygiene()), StringComparison.Ordinal);
        }

        ResetFixture();
        Put("scripts/CheckProc.ps1", "Get-CimInstance Win32_Process\n");
        Assert.Contains("[hygiene:process-privacy]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/unit.runsettings", "<RunSettings><RunConfiguration><TreatNoTestsAsError>false</TreatNoTestsAsError></RunConfiguration></RunSettings>\n");
        Assert.Contains("[hygiene:runsettings-strict]", Combined(RunHygiene()), StringComparison.Ordinal);
    }

    [Fact]
    public void GodotObserversUidPairingGdignoreAndExportPresets_Enforced()
    {
        Put("tests/Pal.Game.Tests/Tests/BadObserver.tscn",
            "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://Tests/BadObserver.cs\" id=\"1\"]\n[node name=\"Bad\" type=\"Node\"]\nscript = ExtResource(\"1\")\n");
        Put("tests/Pal.Game.Tests/Tests/BadObserver.cs", "namespace Pal.Game.Tests; public class BadObserver {}");
        Put("tests/Pal.Game.Tests/Tests/BadObserver.cs.uid", "uid://1234");
        Assert.Contains("[hygiene:observer-mount]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Game/Scripts/NoUid.cs", "namespace Pal.Game; public class NoUid {}");
        Assert.Contains("[hygiene:missing-cs-uid]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Game/Isolated/.gdignore", "");
        Put("src/Pal.Game/Isolated/Stray.cs.uid", "uid://stray");
        Assert.Contains("[hygiene:stray-uid]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Game/export_presets.cfg", "export_path=\"C:/bad/out.exe\"\n");
        Assert.Contains("[hygiene:export-presets]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Game.Tests/Tests/MissingCategoryTests.cs", "[TestSuite]\npublic class MissingCategoryTests {}\n");
        Put("tests/Pal.Game.Tests/Tests/MissingCategoryTests.cs.uid", "uid://cat");
        Assert.Contains("[hygiene:game-test-category]", Combined(RunHygiene()), StringComparison.Ordinal);
    }

    [Fact]
    public void RetiredDirectoriesAndRetiredLiterals_Rejected()
    {
        foreach (var retiredDir in new[] { "samples", "src/Pal.Game/Samples", "src/Pal.Core/Legacy", "tests/Pal.Game.Tests/Tests/Fixtures" })
        {
            ResetFixture();
            Directory.CreateDirectory(Path.Combine(_root, retiredDir.Replace('/', Path.DirectorySeparatorChar)));
            Assert.Contains("[hygiene:retired-dir]", Combined(RunHygiene()), StringComparison.Ordinal);
        }

        string[] retiredLiterals =
        [
            "Assets/" + "T3Real",
            "IncludeLegacy" + "Slices",
            "MountNative" + "Imports",
            "--story-" + "profile",
            "--dynamic-" + "profile",
            "--world-" + "manifest",
            "assets " + "prepare",
        ];

        foreach (var lit in retiredLiterals)
        {
            ResetFixture();
            Put("src/Pal.Game/Scripts/Leak.cs", $"namespace Pal.Game; class Leak {{ const string X = \"{lit}\"; }}\n");
            Put("src/Pal.Game/Scripts/Leak.cs.uid", "uid://1234");
            Assert.Contains("[hygiene:retired-literal]", Combined(RunHygiene()), StringComparison.Ordinal);
        }

        ResetFixture();
        Put(".agents/skills/sample/SKILL.md", "# Sample\nRun ./pal.ps1 " + "assets " + "prepare\n");
        Assert.Contains("[hygiene:retired-literal]", Combined(RunHygiene()), StringComparison.Ordinal);
    }

    [Fact]
    public void SymlinkGuardReferenceArtifactsE2eYamlAndUtf8Bom_Enforced()
    {
        Put("tests/UnsafeLinkTests.cs", "class T { void M() { Directory.CreateSymbolicLink(\"a\", \"b\"); Directory.Delete(\"a\"); } }\n");
        Assert.Contains("[hygiene:unsafe-symlink-delete]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("reference/sdlpal/CMakeCache.txt", "cached\n");
        Assert.Contains("[hygiene:reference-readonly]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Game.Tests/E2E/Scenarios/bad.yaml",
            "steps:\n  - action: world_battle_rounds\n    condition: worldBattle.lastOutcome == Won\n");
        Assert.Contains("[hygiene:e2e-battle-goal]", Combined(RunHygiene()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Game.Tests/E2E/Scenarios/deadlock.yaml",
            "steps:\n  - action: walk_to\n    autoBattleOnEncounter: true\n    battleGoal: win-or-escape\n    condition: worldBattle.active == true\n");
        Assert.Contains("[hygiene:e2e-walk-battle-deadlock]", Combined(RunHygiene()), StringComparison.Ordinal);

        // Tracked UTF-8 BOM guard in a real git repo
        ResetFixture();
        var bomFile = Path.Combine(_root, "README.md");
        File.WriteAllText(bomFile, "# Root\n\nSee [Docs](docs/README.md) and [Arch](ARCHITECTURE.md#overview).\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["init", "-b", "main"], _root).ExitCode);
        Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["add", "README.md"], _root).ExitCode);
        Assert.Contains("[hygiene:utf8-no-bom]", Combined(RunHygiene()), StringComparison.Ordinal);
    }
}
