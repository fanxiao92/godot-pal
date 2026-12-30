using System.Text;
using Pal.Build.Arch;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class RepoHygieneTests : IAsyncLifetime
{
    private FixtureDirectory _fixture = new();
    private string _root => _fixture.Root;

    public Task InitializeAsync() => WriteFixtureAsync(initGit: true);

    public Task DisposeAsync()
    {
        _fixture.Dispose();
        return Task.CompletedTask;
    }

    private void Put(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        FakeRepoFixture.WriteFile(full, content);
    }

    private Task ResetFixtureAsync(bool initGit = true)
    {
        _fixture.Dispose();
        _fixture = new FixtureDirectory();
        return WriteFixtureAsync(initGit);
    }

    private async Task WriteFixtureAsync(bool initGit = true)
    {
        Put("README.md", "# Root\n\nSee [Docs](docs/README.md) and [Arch](ARCHITECTURE.md#overview).\n");
        Put("AGENTS.md", "# Agents\n\nSee [Docs](docs/README.md).\n");
        Put("ARCHITECTURE.md", "# Architecture\n\n## Overview\n\nDetails.\n");
        Put("docs/README.md", "# Docs\n\n- [Guide](design/guide.md#section-one)\n- [Archive](archive/README.md)\n");
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nSee [self](#section-one).\n");
        Put("docs/archive/README.md", "# Archive Index\n");
        Put("docs/archive/design/old.md", "# Old Archived Doc\n");
        if (initGit)
        {
            await GitAsync("init", "-q", "-b", "main");
        }
    }

    private Task<ProcessRunResult> RunHygieneAsync(bool allDocs = true, string? repoRoot = null)
    {
        repoRoot ??= _root;
        var args = new List<string>
        {
            "test",
            "check-hygiene",
            "--repo-root",
            repoRoot,
            "--out",
            Path.Combine(_root, ".artifacts", $"hygiene-{Guid.NewGuid():N}"),
        };
        if (allDocs)
        {
            args.Add("--all-docs");
        }

        return PalCliProcessRunner.RunInProcessAsync(args, workingDirectory: repoRoot,
            environmentOverrides: FakeRepoFixture.CreateGitEnvironment(_root));
    }

    [Fact]
    public async Task CliCheckHygiene_ProcessBoundaryRoundTrip_EnforcesExitCodeAndStdout()
    {
        var okArgs = new[]
        {
            "test", "check-hygiene", "--repo-root", _root, "--all-docs",
            "--out", Path.Combine(_root, ".artifacts", $"hygiene-cli-ok-{Guid.NewGuid():N}"),
        };
        var ok = await PalCliProcessRunner.RunCliAsync(okArgs, workingDirectory: Path.GetTempPath(),
            environmentOverrides: FakeRepoFixture.CreateGitEnvironment(_root));
        Assert.True(ok.ExitCode == 0, Combined(ok));
        Assert.Contains("PASS repo-hygiene", ok.StdOut, StringComparison.Ordinal);

        Put("_stray_cli_smoke.py", "# stray\n");
        var badArgs = new[]
        {
            "test", "check-hygiene", "--repo-root", _root, "--all-docs",
            "--out", Path.Combine(_root, ".artifacts", $"hygiene-cli-bad-{Guid.NewGuid():N}"),
        };
        var bad = await PalCliProcessRunner.RunCliAsync(badArgs, workingDirectory: Path.GetTempPath(),
            environmentOverrides: FakeRepoFixture.CreateGitEnvironment(_root));
        Assert.NotEqual(0, bad.ExitCode);
        Assert.Contains("[hygiene:root-entries] Unexpected root file: _stray_cli_smoke.py", Combined(bad), StringComparison.Ordinal);
    }

    private static string Combined(ProcessRunResult result) => result.StdOut + "\n" + result.StdErr;

    [Theory]
    [InlineData("src/Assets/private-marker")]
    [InlineData("tests/Pal.Other.Tests/private-marker")]
    [InlineData("reference")]
    [InlineData("reference/sdlpal")]
    [InlineData("reference/sdlpal/private-marker")]
    [InlineData("docs/design/private-marker")]
    public async Task LinkedScanDirectories_FailWithoutReadingOrReportingTargets(string relative)
    {
        Put(".gitignore", "synthetic/\n");
        Put("synthetic/private-marker/Leak.cs", "// Assets/" + "T3Real");
        if (relative.StartsWith("docs/", StringComparison.Ordinal))
            Put("README.md", "[linked](docs/design/private-marker/Leak.cs)");
        await _fixture.CreateDirectoryLinkAsync(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar)),
            Path.Combine(_root, "synthetic", "private-marker"));
        await AssertLinkRejected();
    }

    [Fact]
    public async Task TrackedSource_RejectsLinkedAncestorOutsideRecursiveScanRoots()
    {
        Put(".gitignore", "synthetic/\n");
        Put(".github/private-marker/源.cs", "class Plain {}");
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["add", ".github"], _root)).ExitCode);
        await RepoHygieneChecker.VerifyAsync(_root);
        var original = Path.Combine(_root, ".github", "private-marker");
        var moved = Path.Combine(_root, "synthetic");
        Directory.Move(original, moved);
        await _fixture.CreateDirectoryLinkAsync(original, moved);
        await AssertLinkRejected();
    }

    private async Task AssertLinkRejected()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RepoHygieneChecker.VerifyAsync(_root));
        Assert.Contains("[hygiene:linked-path]", error.Message);
        Assert.DoesNotContain("private-marker", error.ToString());
        Assert.DoesNotContain(_root, error.ToString());
    }

    [Fact]
    public async Task OrdinarySourceAndReference_PassButMissingMarkdownTargetIsNotALink()
    {
        Put("src/Assets/binoculars/Plain.cs", "class Plain {}");
        Put("reference/sdlpal/plain.c", "/* synthetic */");
        await GitAsync("add", "reference/sdlpal/plain.c");
        await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "-qm", "Track synthetic reference file");
        await RepoHygieneChecker.VerifyAsync(_root, allDocs: true);
        Put("README.md", "[missing](docs/design/absent.md)");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RepoHygieneChecker.VerifyAsync(_root));
        Assert.Contains("[hygiene:broken-link]", error.Message);
    }

    private async Task GitAsync(params string[] args)
    {
        var result = await PalCliProcessRunner.RunProcessAsync("git", args, _root);
        Assert.True(result.ExitCode == 0, Combined(result));
    }

    [Theory]
    [InlineData("src/Pal.Game/icon.svg")]
    [InlineData("src/Pal.Game/Icons/Android/main_192x192.png")]
    [InlineData("src/Pal.Game/UI/new.png")]
    [InlineData("tests/Pal.Game.Tests/Tests/Fixtures/example.png")]
    public async Task LfsAttributes_ImagesUseTheSharedFilter(string path)
    {
        var repo = PalCliProcessRunner.FindRepositoryRoot();
        var result = await PalCliProcessRunner.RunProcessAsync("git", ["check-attr", "filter", "--", path], repo);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"{path}: filter: lfs", result.StdOut.Trim());
    }

    [Fact]
    public async Task LfsStorage_RejectsOrdinaryGitBlobsBeforeAndAfterCommit()
    {
        const string icon = "src/Pal.Game/Icons/Android/main.png";
        await GitAsync("init", "-q");
        await GitAsync("lfs", "install", "--local");
        Put(icon, "unfiltered image bytes");
        await GitAsync("add", icon);
        Put(".gitattributes", "*.png filter=lfs diff=lfs merge=lfs -text\n");
        await GitAsync("add", ".gitattributes");

        var staged = await RunHygieneAsync();
        Assert.NotEqual(0, staged.ExitCode);
        Assert.Contains("[hygiene:lfs-storage]", Combined(staged), StringComparison.Ordinal);
        Assert.Contains(icon, Combined(staged), StringComparison.Ordinal);

        await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "-qm", "Unfiltered image");
        var committed = await RunHygieneAsync();
        Assert.NotEqual(0, committed.ExitCode);
        Assert.Contains("[hygiene:lfs-storage]", Combined(committed), StringComparison.Ordinal);
        Assert.Contains(icon, Combined(committed), StringComparison.Ordinal);

        await GitAsync("add", "--renormalize", "--", icon);
        var repaired = await RunHygieneAsync();
        Assert.True(repaired.ExitCode == 0, Combined(repaired));
    }

    [Fact]
    public async Task LfsCheckout_RequiresResolvedBuildFilesButAllowsPointersInIndexAndReference()
    {
        const string icon = "src/Pal.Game/Icons/Android/main.png";
        var pointer = $"version https://git-lfs.github.com/spec/v1\noid sha256:{new string('a', 64)}\nsize 8\n";
        Put(icon, pointer);
        Put("reference/example.png", pointer);
        await GitAsync("init", "-q");
        await GitAsync("add", "src", "reference");

        // Reproduce the checkout boundary without needing an LFS server.
        File.WriteAllBytes(Path.Combine(_root, icon), [137, 80, 78, 71, 13, 10, 26, 10]);
        var resolved = await RunHygieneAsync();
        Assert.True(resolved.ExitCode == 0, Combined(resolved));

        Put(icon, pointer);
        var unresolved = await RunHygieneAsync();
        Assert.NotEqual(0, unresolved.ExitCode);
        Assert.Contains("[hygiene:lfs-checkout]", Combined(unresolved), StringComparison.Ordinal);
        Assert.Contains(icon, Combined(unresolved), StringComparison.Ordinal);
        Assert.DoesNotContain("reference/example.png", Combined(unresolved), StringComparison.Ordinal);
    }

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

        await ResetFixtureAsync();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nSee [bad](#nonexistent).\n");
        Assert.Contains("[hygiene:broken-anchor]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("docs/design/orphan.md", "# Orphan\n\nNobody links here.\n");
        Assert.Contains("[hygiene:orphan-doc]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\n```markdown\n[fake](missing.md#bad)\n```\n");
        Assert.Equal(0, (await RunHygieneAsync()).ExitCode);

        await ResetFixtureAsync();
        Put("data/raw/README.md", "# Raw\n\nSee [Broken](../../README.md#nonexistent-heading).\n");
        await GitAsync("add", "data/raw/README.md");
        Assert.Contains("[hygiene:broken-anchor]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("data/raw/README.md", "# Raw\n\nPath: C:/Users/alice/scoop/godot.exe\n");
        await GitAsync("add", "data/raw/README.md");
        Assert.Contains("[hygiene:private-path]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetiredScriptsProcessPrivacyAndRunsettings_Enforced()
    {
        Put("scripts/Test-M0.ps1", "# retired\n");
        Assert.Contains("[hygiene:retired-script]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        foreach (var retiredPrep in new[] { "Prepare-BattleContext.ps1", "Prepare-BattleData.ps1", "Prepare-GameScene.ps1", "Prepare-StoryPackage.ps1" })
        {
            await ResetFixtureAsync();
            Put($"scripts/{retiredPrep}", "# retired\n");
            Assert.Contains("[hygiene:retired-script]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
        }

        await ResetFixtureAsync();
        Put("scripts/CheckProc.ps1", "Get-CimInstance Win32_Process\n");
        Assert.Contains("[hygiene:process-privacy]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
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

        await ResetFixtureAsync();
        Put("src/Pal.Game/Scripts/NoUid.cs", "namespace Pal.Game; public class NoUid {}");
        Assert.Contains("[hygiene:missing-cs-uid]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("src/Pal.Game/Isolated/.gdignore", "");
        Put("src/Pal.Game/Isolated/Stray.cs.uid", "uid://stray");
        Assert.Contains("[hygiene:stray-uid]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("src/Pal.Game/export_presets.cfg", "export_path=\"C:/bad/out.exe\"\n");
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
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
        await ResetFixtureAsync();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets);
        Assert.DoesNotContain("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 2. Non-empty release keystore is rejected.
        await ResetFixtureAsync();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets.Replace("keystore/release=\"\"", "keystore/release=\"release.keystore\"", StringComparison.Ordinal));
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 3. Enabled Android permission is rejected.
        await ResetFixtureAsync();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets + "\npermissions/internet=true\n");
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 4. Enabling desktop texture format or disabling arm64-v8a is rejected.
        await ResetFixtureAsync();
        Put("src/Pal.Game/export_presets.cfg", realExportPresets.Replace("architectures/arm64-v8a=true", "architectures/arm64-v8a=false", StringComparison.Ordinal));
        Assert.Contains("[hygiene:export-presets]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // 5. Dropping Assets/* from Android preset exclude_filter is rejected.
        await ResetFixtureAsync();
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
    [InlineData(".godot", "tests/Pal.Game.Tests", "Bad.tscn", "[ext_resource type=\"Script\" path=\"res://Tests/Bad.cs\" id=\"1\"]", "observer-mount")]
    public async Task RepoIsolation_ExcludesDirectorySegmentsOnlyInsideRepository(
        string segment, string scanDir, string file, string content, string rule)
    {
        var repo = Path.Combine(_root, segment, "repo");
        FakeRepoFixture.WriteFile(Path.Combine(repo, scanDir, segment, file), content);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["init", "-q", "-b", "main"], repo)).ExitCode);
        await RepoHygieneChecker.VerifyAsync(repo);

        FakeRepoFixture.WriteFile(Path.Combine(repo, scanDir, file), content);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RepoHygieneChecker.VerifyAsync(repo));
        Assert.Contains($"[hygiene:{rule}]", error.Message, StringComparison.Ordinal);
        Assert.Contains($"{scanDir}/{file}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetiredLiterals_RepoUnderArtifacts_ExcludesOnlyGeneratedPathsInsideRepo()
    {
        var repo = Path.Combine(_root, ".artifacts", "repo");
        const string retired = "// Assets/" + "T3Real\n";
        foreach (var generated in new[] { "bin", "obj", ".godot", ".artifacts", "TestResults" })
        {
            Put($".artifacts/repo/src/{generated}/Generated.cs", retired);
        }

        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["init", "-q", "-b", "main"], repo)).ExitCode);
        Assert.Equal(0, (await RunHygieneAsync(repoRoot: repo)).ExitCode);

        Put(".artifacts/repo/src/Leak.cs", retired);
        var result = await RunHygieneAsync(repoRoot: repo);
        Assert.Contains("[hygiene:retired-literal] src/Leak.cs", Combined(result), StringComparison.Ordinal);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task RetiredLiterals_PrunesAssetLinksButStillChecksOrdinarySourceDirectories()
    {
        const string retired = "// Assets/" + "T3Real\n";
        Put(".gitignore", "synthetic/\n");
        Put("synthetic/Skipped.cfg", retired);
        string target = Path.Combine(_root, "synthetic");
        await _fixture.CreateDirectoryLinkAsync(Path.Combine(_root, "src", "Pal.Game", "Assets"), target);

        Assert.Equal(0, (await RunHygieneAsync()).ExitCode);
        Put("src/Assets/binoculars/Leak.cs", retired);
        var leak = await RunHygieneAsync();
        Assert.Equal(1, leak.ExitCode);
        Assert.Contains("[hygiene:retired-literal] src/Assets/binoculars/Leak.cs", Combined(leak), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetiredDirectoriesAndRetiredLiterals_Rejected()
    {
        foreach (var retiredDir in new[] { "samples", "src/Pal.Game/Samples", "src/Pal.Core/Legacy", "tests/Pal.Game.Tests/Tests/Fixtures" })
        {
            await ResetFixtureAsync();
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
            await ResetFixtureAsync();
            Put("src/Pal.Game/Scripts/Leak.cs", $"namespace Pal.Game; class Leak {{ const string X = \"{lit}\"; }}\n");
            Put("src/Pal.Game/Scripts/Leak.cs.uid", "uid://1234");
            Assert.Contains("[hygiene:retired-literal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
        }

        await ResetFixtureAsync();
        Put(".agents/skills/sample/SKILL.md", "# Sample\nUse " + "Assets/" + "T3Real\n");
        Assert.Contains("[hygiene:retired-literal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("docs/design/guide.md", "# Guide\n\n## Section One\n\nLegacy root `" + "res://Assets/" + "Pal`.\n");
        Assert.Contains("[hygiene:retired-literal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SymlinkGuardReferenceArtifactsE2eYamlAndUtf8Bom_Enforced()
    {
        Put("tests/UnsafeLinkTests.cs", "class T { void M() { Directory.CreateSymbolicLink(\"a\", \"b\"); Directory.Delete(\"a\"); } }\n");
        Assert.Contains("[hygiene:unsafe-symlink-delete]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("reference/sdlpal/CMakeCache.txt", "cached\n");
        Assert.Contains("[hygiene:reference-readonly]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("tests/Pal.Game.Tests/E2E/Scenarios/bad.yaml",
            "steps:\n  - action: world_battle_rounds\n    condition: worldBattle.lastOutcome == Won\n");
        Assert.Contains("[hygiene:e2e-battle-goal]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("tests/Pal.Game.Tests/E2E/Scenarios/deadlock.yaml",
            "steps:\n  - action: walk_to\n    autoBattleOnEncounter: true\n    battleGoal: win-or-escape\n    condition: worldBattle.active == true\n");
        Assert.Contains("[hygiene:e2e-walk-battle-deadlock]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Tracked UTF-8 BOM guard in a real git repo
        await ResetFixtureAsync();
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
        await ResetFixtureAsync();
        Put("Makefile", "SHA := $(shell git rev-parse HEAD)\n");
        Assert.Contains("[hygiene:makefile-portable]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Non-dotnet shell command rejected
        await ResetFixtureAsync();
        Put("Makefile", "clean:\n\trm -rf bin obj\n");
        Assert.Contains("[hygiene:makefile-portable]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Shell operator chaining rejected
        await ResetFixtureAsync();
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
            await ResetFixtureAsync();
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
        await ResetFixtureAsync();
        PutValidAdrSet();
        Put("docs/adr/0002-new.md", "# ADR-0002 without frontmatter\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Invalid status rejected
        await ResetFixtureAsync();
        PutValidAdrSet();
        Put("docs/adr/0002-new.md", "---\nstatus: Draft\ndate: 2026-02-01\n---\n\n# ADR-0002\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Invalid date rejected
        await ResetFixtureAsync();
        PutValidAdrSet();
        Put("docs/adr/0002-new.md", "---\nstatus: Accepted\ndate: 2026/02/01\n---\n\n# ADR-0002\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Superseded pointing to nonexistent ADR rejected
        await ResetFixtureAsync();
        PutValidAdrSet();
        Put("docs/adr/0001-old.md", "---\nstatus: Superseded\ndate: 2026-01-01\nsuperseded_by: ADR-9999\n---\n\n# ADR-0001\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Deprecated without reason rejected
        await ResetFixtureAsync();
        PutValidAdrSet();
        Put("docs/adr/0003-dep.md", "---\nstatus: Deprecated\ndate: 2026-03-01\n---\n\n# ADR-0003\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Accepted ADR placed in Historical section rejected
        await ResetFixtureAsync();
        PutValidAdrSet();
        Put("docs/adr/README.md",
            "# ADR\n\n## 活跃 ADR（Accepted）\n\n## 历史 ADR（Superseded / Deprecated）\n\n- [ADR-0001](0001-old.md)\n- [ADR-0002](0002-new.md)\n- [ADR-0003](0003-dep.md)\n");
        Assert.Contains("[hygiene:adr-contract]", Combined(await RunHygieneAsync()), StringComparison.Ordinal);

        // Accepted ADR omitted from index rejected
        await ResetFixtureAsync();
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

    [Fact]
    public async Task RootEntries_NonGitOrBrokenGitRepository_FailsExplicitly()
    {
        // Non-Git directory must not pass silently.
        await ResetFixtureAsync(initGit: false);
        var nonGit = await RunHygieneAsync();
        Assert.NotEqual(0, nonGit.ExitCode);
        Assert.Contains("[hygiene:root-entries]", Combined(nonGit), StringComparison.Ordinal);

        // Corrupted .git pointer causing Git query failure must report [hygiene:root-entries].
        await ResetFixtureAsync(initGit: false);
        Put(".git", "gitdir: ./nonexistent-git-dir\n");
        var brokenGit = await RunHygieneAsync();
        Assert.NotEqual(0, brokenGit.ExitCode);
        Assert.Contains("[hygiene:root-entries]", Combined(brokenGit), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootEntries_AllowlistedPassesAndUnauthorizedTrackedOrUnignoredRejected()
    {
        // Allowlisted root files and directories (both committed and untracked) pass.
        Put(".editorconfig", "root = true\n");
        Put(".gitignore", "/.artifacts/\n");
        Put("src/placeholder.txt", "ok\n");
        Put("tools/placeholder.txt", "ok\n");
        Put(".packages/cached.txt", "ok\n");
        await GitAsync("add", ".editorconfig", ".gitignore", "README.md", "AGENTS.md", "ARCHITECTURE.md", "docs", "src/placeholder.txt");
        await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "-qm", "Allowlisted baseline");
        var baseline = await RunHygieneAsync();
        Assert.True(baseline.ExitCode == 0, Combined(baseline));

        // Unauthorized untracked root files are rejected.
        foreach (var strayFile in new[] { "_pb2.py", "pal.ps1", "Directory.Build.targets", "临时脚本.py" })
        {
            await ResetFixtureAsync();
            Put(strayFile, "# stray\n");
            var res = await RunHygieneAsync();
            Assert.NotEqual(0, res.ExitCode);
            Assert.Contains($"[hygiene:root-entries] Unexpected root file: {strayFile}", Combined(res), StringComparison.Ordinal);
        }

        // Unauthorized tracked root file is rejected even if listed in .gitignore (git add -f).
        await ResetFixtureAsync();
        Put(".gitignore", "forced-stray.py\n");
        Put("forced-stray.py", "# tracked despite gitignore\n");
        await GitAsync("add", ".gitignore");
        await GitAsync("add", "-f", "forced-stray.py");
        await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "-qm", "Tracked stray file");
        var trackedFileRes = await RunHygieneAsync();
        Assert.NotEqual(0, trackedFileRes.ExitCode);
        Assert.Contains("[hygiene:root-entries] Unexpected root file: forced-stray.py", Combined(trackedFileRes), StringComparison.Ordinal);

        // Unauthorized untracked root directory is rejected.
        await ResetFixtureAsync();
        Put("scratch/helper.txt", "temp\n");
        var untrackedDirRes = await RunHygieneAsync();
        Assert.NotEqual(0, untrackedDirRes.ExitCode);
        Assert.Contains("[hygiene:root-entries] Unexpected root directory: scratch", Combined(untrackedDirRes), StringComparison.Ordinal);

        // Unauthorized tracked root directory is rejected.
        await ResetFixtureAsync();
        Put("scratch/committed.txt", "committed\n");
        await GitAsync("add", "scratch/committed.txt");
        await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "-qm", "Tracked stray dir");
        var trackedDirRes = await RunHygieneAsync();
        Assert.NotEqual(0, trackedDirRes.ExitCode);
        Assert.Contains("[hygiene:root-entries] Unexpected root directory: scratch", Combined(trackedDirRes), StringComparison.Ordinal);

        // Type spoofing: root file impersonating allowlisted directory, and root directory impersonating allowlisted file.
        await ResetFixtureAsync();
        Put(".packages", "a file cannot impersonate an allowlisted directory\n");
        var spoofFileRes = await RunHygieneAsync();
        Assert.NotEqual(0, spoofFileRes.ExitCode);
        Assert.Contains("[hygiene:root-entries] Unexpected root file: .packages", Combined(spoofFileRes), StringComparison.Ordinal);

        await ResetFixtureAsync();
        Put("Makefile/nested.txt", "a directory cannot impersonate an allowlisted file\n");
        var spoofDirRes = await RunHygieneAsync();
        Assert.NotEqual(0, spoofDirRes.ExitCode);
        Assert.Contains("[hygiene:root-entries] Unexpected root directory: Makefile", Combined(spoofDirRes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootEntries_GitIgnoredLocalDirectoriesAndWorktree_Allowed()
    {
        Put(".gitignore", "/.artifacts/\nlocal-worktree/\n.worktrees/\nlocal-tools/*\nlocal-scratch.py\nlocal-notes.md\n");
        await GitAsync("add", ".gitignore", "README.md", "AGENTS.md", "ARCHITECTURE.md", "docs");
        await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "-qm", "Baseline with gitignore");

        // Ignored root directories (including a real nested git worktree and local tools) and files must pass.
        var worktreePath = Path.Combine(_root, "local-worktree");
        await GitAsync("worktree", "add", "-q", "-b", "wt-branch", worktreePath);
        Put(".worktrees/scratch/notes.md", "# Local Worktree Notes\n\nSee [broken](missing.md) and C:/Users/alice/private.\n");
        Put("local-tools/helper.ps1", "Write-Host 'local tool'\n");
        Put("local-scratch.py", "# ignored local script\n");
        Put("local-notes.md", "# Ignored Local Notes\n\nSee [broken](missing.md) and C:/Users/alice/private.\n");

        var mainRepoRes = await RunHygieneAsync();
        Assert.True(mainRepoRes.ExitCode == 0, Combined(mainRepoRes));

        // Running check-hygiene directly against the Git worktree (where .git is a pointer file) also works.
        Assert.True(File.Exists(Path.Combine(worktreePath, ".git")));
        var worktreeRes = await RunHygieneAsync(repoRoot: worktreePath);
        Assert.True(worktreeRes.ExitCode == 0, Combined(worktreeRes));

        // An unignored stray root file inside the worktree is still caught.
        FakeRepoFixture.WriteFile(Path.Combine(worktreePath, "_stray_in_wt.py"), "# stray\n");
        var worktreeStrayRes = await RunHygieneAsync(repoRoot: worktreePath);
        Assert.NotEqual(0, worktreeStrayRes.ExitCode);
        Assert.Contains("[hygiene:root-entries] Unexpected root file: _stray_in_wt.py", Combined(worktreeStrayRes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArchPatrolCalibrationBudgets_EnforcesRequiredFilesPlaybookLimitsAndEntryCount()
    {
        void SeedValidArchPatrol()
        {
            Put("AGENTS.md", "# Agents\n\nSee [Docs](docs/README.md) and [Arch Patrol](docs/agents/arch-patrol/README.md).\n");
            Put("docs/agents/arch-patrol/README.md",
                "# Arch Patrol\n\n" +
                "- [Scout Playbook](scout/playbook.md)\n" +
                "- [Scout FP](scout/false-positives.md)\n" +
                "- [Scout TP](scout/true-positives.md)\n" +
                "- [Refactorer Playbook](refactorer/playbook.md)\n" +
                "- [Refactorer FP](refactorer/false-positives.md)\n" +
                "- [Refactorer TP](refactorer/true-positives.md)\n");
            Put("docs/agents/arch-patrol/scout/playbook.md", "# Scout Playbook\n\n- Rule 1\n");
            Put("docs/agents/arch-patrol/refactorer/playbook.md", "# Refactorer Playbook\n\n- Rule 1\n");
            Put("docs/agents/arch-patrol/scout/false-positives.md", "# Scout FP\n\n```markdown\n### [SFP-000] Fenced Example\n```\n");
            Put("docs/agents/arch-patrol/scout/true-positives.md", "# Scout TP\n");
            Put("docs/agents/arch-patrol/refactorer/false-positives.md", "# Refactorer FP\n");
            Put("docs/agents/arch-patrol/refactorer/true-positives.md", "# Refactorer TP\n");
        }

        // 1. Valid skeleton (including fenced ### example) passes.
        SeedValidArchPatrol();
        var okRes = await RunHygieneAsync();
        Assert.True(okRes.ExitCode == 0, Combined(okRes));

        // 2. Missing required calibration file fails closed.
        await ResetFixtureAsync();
        SeedValidArchPatrol();
        File.Delete(Path.Combine(_root, "docs", "agents", "arch-patrol", "refactorer", "true-positives.md"));
        var missingRes = await RunHygieneAsync();
        Assert.NotEqual(0, missingRes.ExitCode);
        Assert.Contains("[hygiene:arch-patrol-budget] Missing required Arch Patrol calibration set: docs/agents/arch-patrol/refactorer/true-positives.md", Combined(missingRes), StringComparison.Ordinal);

        // 3. Playbook exceeding 60 lines fails.
        await ResetFixtureAsync();
        SeedValidArchPatrol();
        var longPlaybook = new StringBuilder("# Scout Playbook\n");
        for (var i = 0; i < 62; i++)
        {
            longPlaybook.AppendLine($"- Rule {i}");
        }

        Put("docs/agents/arch-patrol/scout/playbook.md", longPlaybook.ToString());
        var lineOverflowRes = await RunHygieneAsync();
        Assert.NotEqual(0, lineOverflowRes.ExitCode);
        Assert.Contains("[hygiene:arch-patrol-budget] docs/agents/arch-patrol/scout/playbook.md", Combined(lineOverflowRes), StringComparison.Ordinal);

        // 4. Playbook exceeding 4096 bytes even within 60 lines fails.
        await ResetFixtureAsync();
        SeedValidArchPatrol();
        Put("docs/agents/arch-patrol/refactorer/playbook.md", "# Refactorer Playbook\n" + new string('a', 4200) + "\n");
        var byteOverflowRes = await RunHygieneAsync();
        Assert.NotEqual(0, byteOverflowRes.ExitCode);
        Assert.Contains("[hygiene:arch-patrol-budget] docs/agents/arch-patrol/refactorer/playbook.md", Combined(byteOverflowRes), StringComparison.Ordinal);

        // 5. Exactly 25 unfenced entries + fenced example passes; 26 unfenced entries fails.
        await ResetFixtureAsync();
        SeedValidArchPatrol();
        var twentyFive = new StringBuilder("# Scout FP\n\n```markdown\n### [EXAMPLE] Ignored In Fence\n```\n\n");
        for (var i = 1; i <= 25; i++)
        {
            twentyFive.AppendLine($"### [SFP-{i:D3}] Case {i}");
            twentyFive.AppendLine("- Reason: test");
        }

        Put("docs/agents/arch-patrol/scout/false-positives.md", twentyFive.ToString());
        var boundaryOkRes = await RunHygieneAsync();
        Assert.True(boundaryOkRes.ExitCode == 0, Combined(boundaryOkRes));

        twentyFive.AppendLine("### [SFP-026] Case 26");
        Put("docs/agents/arch-patrol/scout/false-positives.md", twentyFive.ToString());
        var entryOverflowRes = await RunHygieneAsync();
        Assert.NotEqual(0, entryOverflowRes.ExitCode);
        Assert.Contains("[hygiene:arch-patrol-budget] docs/agents/arch-patrol/scout/false-positives.md has 26 entries (hard limit: 25)", Combined(entryOverflowRes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TopLevelTableDataDirectory_IsAllowlisted_WithoutWeakeningDataRawCopyrightIsolation()
    {
        Put("tabledata/luban.conf", "{}\n");
        Put("tabledata/assets/cues/placeholder.tres", "[gd_resource type=\"Resource\" format=3]\n");
        await GitAsync("add", "tabledata/luban.conf", "tabledata/assets/cues/placeholder.tres");
        var okRes = await RunHygieneAsync();
        Assert.True(okRes.ExitCode == 0, Combined(okRes));

        Put("data/raw/copyright.mkf", "raw-bytes");
        await GitAsync("add", "data/raw/copyright.mkf");
        var blockedRes = await RunHygieneAsync();
        Assert.NotEqual(0, blockedRes.ExitCode);
        Assert.Contains("data/raw/copyright.mkf", Combined(blockedRes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StandaloneAddonDirectory_AllowedAtRoot_AndEnforcesCsUidAndRunSettings()
    {
        Put("addons/pal_gameplay_gas/plugin.cfg", "[plugin]\nname=\"Pal Gameplay GAS\"\n");
        Put("addons/pal_gameplay_gas/GasEditorPlugin.cs", "namespace Pal.Gameplay.GAS.Godot;\npublic partial class GasEditorPlugin {}\n");
        Put("addons/pal_gameplay_gas/GasEditorPlugin.cs.uid", "uid://gas-plugin\n");
        Put("tests/Pal.Gameplay.GAS.GodotTests/Tests/SmokeTests.cs", "namespace Pal.Gameplay.GAS.GodotTests;\npublic sealed class SmokeTests {}\n");
        Put("tests/Pal.Gameplay.GAS.GodotTests/Tests/SmokeTests.cs.uid", "uid://gas-smoke\n");
        Put("tests/Pal.Gameplay.GAS.GodotTests/gas-godot.runsettings", "<RunSettings><RunConfiguration><TreatNoTestsAsError>true</TreatNoTestsAsError></RunConfiguration></RunSettings>\n");

        var okRes = await RunHygieneAsync();
        Assert.True(okRes.ExitCode == 0, Combined(okRes));

        File.Delete(Path.Combine(_root, "addons", "pal_gameplay_gas", "GasEditorPlugin.cs.uid"));
        var missingUidRes = await RunHygieneAsync();
        Assert.NotEqual(0, missingUidRes.ExitCode);
        Assert.Contains("[hygiene:missing-cs-uid]", Combined(missingUidRes), StringComparison.Ordinal);
        Assert.Contains("addons/pal_gameplay_gas/GasEditorPlugin.cs", Combined(missingUidRes), StringComparison.Ordinal);

        Put("addons/pal_gameplay_gas/GasEditorPlugin.cs.uid", "uid://gas-plugin\n");
        Put("tests/Pal.Gameplay.GAS.GodotTests/gas-godot.runsettings", "<RunSettings><RunConfiguration><TreatNoTestsAsError>false</TreatNoTestsAsError></RunConfiguration></RunSettings>\n");
        var weakSettingsRes = await RunHygieneAsync();
        Assert.NotEqual(0, weakSettingsRes.ExitCode);
        Assert.Contains("[hygiene:runsettings-strict]", Combined(weakSettingsRes), StringComparison.Ordinal);
        Assert.Contains("tests/Pal.Gameplay.GAS.GodotTests/gas-godot.runsettings", Combined(weakSettingsRes), StringComparison.Ordinal);
    }
}
