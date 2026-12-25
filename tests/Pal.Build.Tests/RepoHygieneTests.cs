using System.Text;
using Pal.Build.Arch;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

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

    private Task<ProcessRunResult> RunHygieneAsync(bool allDocs = true)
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

        return PalCliProcessRunner.RunCliAsync(args, workingDirectory: Path.GetTempPath(),
            environmentOverrides: FakeRepoFixture.CreateGitEnvironment(_root));
    }

    private static string Combined(ProcessRunResult result) => result.StdOut + "\n" + result.StdErr;

    [Fact]
    public async Task ValidLinksAnchorsAndExemptArchive_Pass()
    {
        var result = await RunHygieneAsync();
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("PASS repo-hygiene", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MarkdownBrokenLinksAnchorsOrphansAndFencedBlocks_Enforced()
    {
        Put("docs/README.md", "# Docs\n\n- [Guide](design/guide.md#missing-anchor)\n- [Archive](archive/README.md)\n");
        Assert.Contains("[hygiene:broken-anchor]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nSee [bad](#nonexistent).\n");
        Assert.Contains("[hygiene:broken-anchor]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("docs/design/orphan.md", "# Orphan\n\nNobody links here.\n");
        Assert.Contains("[hygiene:orphan-doc]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\n```markdown\n[fake](missing.md#bad)\n```\n");
        Assert.Equal(0, (await RunHygieneAsync()).ExitCode);

        ResetFixture();
        Put("data/raw/README.md", "# Raw\n\nSee [Broken](../../README.md#nonexistent-heading).\n");
        Assert.Contains("[hygiene:broken-anchor]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("data/raw/README.md", "# Raw\n\nPath: C:/Users/alice/scoop/godot.exe\n");
        Assert.Contains("[hygiene:private-path]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetiredScriptsProcessPrivacyAndRunsettings_Enforced()
    {
        Put("scripts/Test-M0.ps1", "# retired\n");
        Assert.Contains("[hygiene:retired-script]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        foreach (var retiredPrep in new[] { "Prepare-BattleContext.ps1", "Prepare-BattleData.ps1", "Prepare-GameScene.ps1", "Prepare-StoryPackage.ps1" })
        {
            ResetFixture();
            Put($"scripts/{retiredPrep}", "# retired\n");
            Assert.Contains("[hygiene:retired-script]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
        }

        ResetFixture();
        Put("scripts/CheckProc.ps1", "Get-CimInstance Win32_Process\n");
        Assert.Contains("[hygiene:process-privacy]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/unit.runsettings", "<RunSettings><RunConfiguration><TreatNoTestsAsError>false</TreatNoTestsAsError></RunConfiguration></RunSettings>\n");
        Assert.Contains("[hygiene:runsettings-strict]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GodotObserversUidPairingGdignoreAndExportPresets_Enforced()
    {
        Put("tests/Pal.Game.Tests/Tests/BadObserver.tscn",
            "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://Tests/BadObserver.cs\" id=\"1\"]\n[node name=\"Bad\" type=\"Node\"]\nscript = ExtResource(\"1\")\n");
        Put("tests/Pal.Game.Tests/Tests/BadObserver.cs", "namespace Pal.Game.Tests; public class BadObserver {}");
        Put("tests/Pal.Game.Tests/Tests/BadObserver.cs.uid", "uid://1234");
        Assert.Contains("[hygiene:observer-mount]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Game/Scripts/NoUid.cs", "namespace Pal.Game; public class NoUid {}");
        Assert.Contains("[hygiene:missing-cs-uid]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Game/Isolated/.gdignore", "");
        Put("src/Pal.Game/Isolated/Stray.cs.uid", "uid://stray");
        Assert.Contains("[hygiene:stray-uid]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Game/export_presets.cfg", "export_path=\"C:/bad/out.exe\"\n");
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Game.Tests/Tests/MissingCategoryTests.cs", "[TestSuite]\npublic class MissingCategoryTests {}\n");
        Put("tests/Pal.Game.Tests/Tests/MissingCategoryTests.cs.uid", "uid://cat");
        Assert.Contains("[hygiene:game-test-category]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AndroidExportPresetInvariants_Enforced()
    {
        var realExportPresets = File.ReadAllText(
            Path.Combine(PalCliProcessRunner.FindRepositoryRoot(), "src", "Pal.Game", "export_presets.cfg"));

        // 1. Real repo export_presets.cfg passes all invariants.
        ResetFixture();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets);
        Assert.DoesNotContain("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 2. Non-empty release keystore is rejected.
        ResetFixture();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets.Replace("keystore/release=\"\"", "keystore/release=\"release.keystore\"", StringComparison.Ordinal));
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 3. Enabled Android permission is rejected.
        ResetFixture();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets + "\npermissions/internet=true\n");
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 4. Enabling desktop texture format or disabling arm64-v8a is rejected.
        ResetFixture();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets.Replace("architectures/arm64-v8a=true", "architectures/arm64-v8a=false", StringComparison.Ordinal));
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 5. Dropping Assets/* from Android preset exclude_filter is rejected.
        ResetFixture();
        var androidMarker = "name=\"Android\"";
        var androidIdx = realExportPresets.IndexOf(androidMarker, StringComparison.Ordinal);
        Assert.True(androidIdx >= 0, "Expected Android preset in src/Pal.Game/export_presets.cfg.");
        var androidExcludedRemoved = realExportPresets[..androidIdx] + realExportPresets[androidIdx..].Replace(
            "exclude_filter=\"Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*\"",
            "exclude_filter=\"Editor/*, Samples/*, gdunit4_testadapter_v5/*\"",
            StringComparison.Ordinal);
        Put("src/Pal.Game/export_presets.cfg", androidExcludedRemoved);
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".artifacts", "src", "Leak.cs", "IncludeLegacy" + "Slices", "retired-literal")]
    [InlineData("bin", "tools/Pal.Build", "Probe.cs", "Win32_Process", "process-privacy")]
    [InlineData("obj", "tests", "Link.cs", "CreateSymbolicLink(); Directory.Delete();", "unsafe-symlink-delete")]
    [InlineData(".godot", "src", "Bad.csproj", "reference/sdlpal", "reference-readonly")]
    [InlineData("Assets", "tests/Pal.Game.Tests", "Bad.tscn", "[ext_resource type=\"Script\" path=\"res://Tests/Bad.cs\" id=\"1\"]", "observer-mount")]
    public async Task RepoIsolation_ExcludesDirectorySegmentsOnlyInsideRepository(
        string segment, string scanDir, string file, string content, string rule)
    {
        var repo = Path.Combine(_root, segment, "repo");
        FakeRepoFixture.WriteFile(Path.Combine(repo, scanDir, segment, file), content);
        await RepoHygieneChecker.VerifyAsync(repo);

        FakeRepoFixture.WriteFile(Path.Combine(repo, scanDir, file), content);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RepoHygieneChecker.VerifyAsync(repo));
        Assert.Contains($"[hygiene:{rule}]", error.Message, StringComparison.Ordinal);
        Assert.Contains($"{scanDir}/{file}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetiredDirectoriesAndRetiredLiterals_Rejected()
    {
        foreach (var retiredDir in new[] { "samples", "src/Pal.Game/Samples", "src/Pal.Core/Legacy", "tests/Pal.Game.Tests/Tests/Fixtures" })
        {
            ResetFixture();
            Directory.CreateDirectory(Path.Combine(_root, retiredDir.Replace('/', Path.DirectorySeparatorChar)));
            Assert.Contains("[hygiene:retired-dir]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
        }

        string[] retiredLiterals =
        [
            "Assets/" + "T3Real",
            "IncludeLegacy" + "Slices",
            "MountNative" + "Imports",
            "--story-" + "profile",
            "--dynamic-" + "profile",
            "--world-" + "manifest",
            "res://Assets/" + "Pal",
        ];

        foreach (var lit in retiredLiterals)
        {
            ResetFixture();
            Put("src/Pal.Game/Scripts/Leak.cs", $"namespace Pal.Game; class Leak {{ const string X = \"{lit}\"; }}\n");
            Put("src/Pal.Game/Scripts/Leak.cs.uid", "uid://1234");
            Assert.Contains("[hygiene:retired-literal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
        }

        ResetFixture();
        Put(".agents/skills/sample/SKILL.md", "# Sample\nUse " + "Assets/" + "T3Real\n");
        Assert.Contains("[hygiene:retired-literal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nLegacy root `" + "res://Assets/" + "Pal`.\n");
        Assert.Contains("[hygiene:retired-literal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SymlinkGuardReferenceArtifactsE2eYamlAndUtf8Bom_Enforced()
    {
        Put("tests/UnsafeLinkTests.cs", "class T { void M() { Directory.CreateSymbolicLink(\"a\", \"b\"); Directory.Delete(\"a\"); } }\n");
        Assert.Contains("[hygiene:unsafe-symlink-delete]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("reference/sdlpal/CMakeCache.txt", "cached\n");
        Assert.Contains("[hygiene:reference-readonly]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Game.Tests/E2E/Scenarios/bad.yaml",
            "steps:\n  - action: world_battle_rounds\n    condition: worldBattle.lastOutcome == Won\n");
        Assert.Contains("[hygiene:e2e-battle-goal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Game.Tests/E2E/Scenarios/deadlock.yaml",
            "steps:\n  - action: walk_to\n    autoBattleOnEncounter: true\n    battleGoal: win-or-escape\n    condition: worldBattle.active == true\n");
        Assert.Contains("[hygiene:e2e-walk-battle-deadlock]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Tracked UTF-8 BOM guard in a real git repo
        ResetFixture();
        var bomFile = Path.Combine(_root, "README.md");
        File.WriteAllText(bomFile, "# Root\n\nSee [Docs](docs/README.md) and [Arch](ARCHITECTURE.md#overview).\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["init", "-b", "main"], _root)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["add", "README.md"], _root)).ExitCode);
        Assert.Contains("[hygiene:utf8-no-bom]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakefilePortable_Enforced()
    {
        // Valid portable Makefile passes
        Put("Makefile", "DOTNET ?= dotnet\nhelp:\n\t$(info CONFIG=Debug|Release)\nunit:\n\t$(DOTNET) test tests/Foo.csproj\nfail:\n\t$(error bad)\n");
        var ok = await RunHygieneAsync();
        Assert.Equal(0, ok.ExitCode);

        // $(shell ...) function rejected
        ResetFixture();
        Put("Makefile", "SHA := $(shell git rev-parse HEAD)\n");
        Assert.Contains("[hygiene:makefile-portable]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Non-dotnet shell command rejected
        ResetFixture();
        Put("Makefile", "clean:\n\trm -rf bin obj\n");
        Assert.Contains("[hygiene:makefile-portable]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Shell operator chaining rejected
        ResetFixture();
        Put("Makefile", "unit:\n\t$(DOTNET) build && $(DOTNET) test\n");
        Assert.Contains("[hygiene:makefile-portable]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadmeNoAgent_Enforced()
    {
        // Ordinary prose words 'skill' and 'agent' are allowed in README.md
        Put("README.md", "# Root\n\nThis RPG features character skill trees and an agent of the court.\nSee [Docs](docs/README.md) and [Arch](ARCHITECTURE.md#overview).\n");
        Assert.Equal(0, (await RunHygieneAsync()).ExitCode);

        string[] forbiddenIdentifiers =
        [
            "AGENTS.md",
            "CODING_STANDARDS.md",
            "CLAUDE.md",
            ".agents/skills/demo",
            "docs/agents/domain.md",
            "SKILL.md",
            "wayfinder",
        ];

        foreach (var id in forbiddenIdentifiers)
        {
            ResetFixture();
            Put("README.md", $"# Root\n\nSee [Docs](docs/README.md) and [Arch](ARCHITECTURE.md#overview).\nRef: `{id}`.\n");
            var res = await RunHygieneAsync();
            Assert.NotEqual(0, res.ExitCode);
            Assert.Contains("[hygiene:readme-no-agent]", Combined(res), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AdrContract_Enforced()
    {
        void PutValidAdrSet()
        {
            Put("docs/README.md", "# Docs\n\n- [Guide](design/guide.md#section-one)\n- [ADR](adr/README.md)\n- [Archive](archive/README.md)\n");
            Put("docs/adr/README.md",
                "# ADR\n\n## 活跃 ADR（Accepted）\n\n- [ADR-0002](0002-new.md)\n\n## 历史 ADR（Superseded / Deprecated）\n\n- [ADR-0001](0001-old.md)\n- [ADR-0003](0003-dep.md)\n");
            Put("docs/adr/0001-old.md", "---\nstatus: Superseded\ndate: 2026-01-01\nsuperseded_by: ADR-0002\n---\n\n# ADR-0001\n");
            Put("docs/adr/0002-new.md", "---\nstatus: Accepted\ndate: 2026-02-01\n---\n\n# ADR-0002\n");
            Put("docs/adr/0003-dep.md", "---\nstatus: Deprecated\ndate: 2026-03-01\ndeprecated_reason: No longer applicable\n---\n\n# ADR-0003\n");
        }

        // Valid three-state ADR set passes
        PutValidAdrSet();
        Assert.Equal(0, (await RunHygieneAsync()).ExitCode);

        // Missing frontmatter rejected
        ResetFixture();
        PutValidAdrSet();
        Put("docs/adr/0002-new.md", "# ADR-0002 without frontmatter\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Invalid status rejected
        ResetFixture();
        PutValidAdrSet();
        Put("docs/adr/0002-new.md", "---\nstatus: Draft\ndate: 2026-02-01\n---\n\n# ADR-0002\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Invalid date rejected
        ResetFixture();
        PutValidAdrSet();
        Put("docs/adr/0002-new.md", "---\nstatus: Accepted\ndate: 2026/02/01\n---\n\n# ADR-0002\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Superseded pointing to nonexistent ADR rejected
        ResetFixture();
        PutValidAdrSet();
        Put("docs/adr/0001-old.md", "---\nstatus: Superseded\ndate: 2026-01-01\nsuperseded_by: ADR-9999\n---\n\n# ADR-0001\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Deprecated without reason rejected
        ResetFixture();
        PutValidAdrSet();
        Put("docs/adr/0003-dep.md", "---\nstatus: Deprecated\ndate: 2026-03-01\n---\n\n# ADR-0003\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Accepted ADR placed in Historical section rejected
        ResetFixture();
        PutValidAdrSet();
        Put("docs/adr/README.md",
            "# ADR\n\n## 活跃 ADR（Accepted）\n\n## 历史 ADR（Superseded / Deprecated）\n\n- [ADR-0001](0001-old.md)\n- [ADR-0002](0002-new.md)\n- [ADR-0003](0003-dep.md)\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Accepted ADR omitted from index rejected
        ResetFixture();
        PutValidAdrSet();
        Put("docs/adr/README.md",
            "# ADR\n\n## 活跃 ADR（Accepted）\n\n## 历史 ADR（Superseded / Deprecated）\n\n- [ADR-0001](0001-old.md)\n- [ADR-0003](0003-dep.md)\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeTargetRef_Enforced()
    {
        Put("Makefile", ".PHONY: help unit check-arch\nhelp:\n\t$(info ok)\nunit:\n\t$(DOTNET) test tests/Foo.csproj\ncheck-arch:\n\t$(DOTNET) run --project tools/Pal.Build/Pal.Build.csproj -- test check-arch\n");
        Put("docs/README.md", "# Docs\n\n- [Guide](design/guide.md#section-one)\n- [ADR](adr/README.md)\n- [Archive](archive/README.md)\n");
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nRun `make unit PROJECT=core` or `make <target>`.\n");
        Put("docs/adr/README.md", "# ADR\n\n## 活跃 ADR（Accepted）\n\n## 历史 ADR（Superseded / Deprecated）\n\n- [ADR-0001](0001-old.md)\n");
        Put("docs/adr/0001-old.md", "---\nstatus: Deprecated\ndate: 2026-01-01\ndeprecated_reason: Historical snapshot\n---\n\n# ADR-0001\n\nLegacy command `make deleted-legacy-target`.\n");

        // Valid target, placeholder, and retired ADR snapshot all pass
        Assert.Equal(0, (await RunHygieneAsync()).ExitCode);

        // Unknown target in active doc fails
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nRun `make ghost-target`.\n");
        var res = await RunHygieneAsync();
        Assert.NotEqual(0, res.ExitCode);
        Assert.Contains("[hygiene:make-target-ref]", Combined(res), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AgentsBudgetWarning_NonBlocking()
    {
        var sb = new StringBuilder("# Agents\n\nSee [Docs](docs/README.md).\n");
        for (var i = 0; i < 85; i++)
        {
            sb.AppendLine($"- Rule line {i}");
        }

        Put("AGENTS.md", sb.ToString());
        var res = await RunHygieneAsync();
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("WARN [hygiene:agents-budget]", res.StdOut, StringComparison.Ordinal);
        Assert.Contains("PASS repo-hygiene", res.StdOut, StringComparison.Ordinal);
    }
}
