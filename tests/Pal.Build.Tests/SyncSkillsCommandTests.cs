using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class SyncSkillsCommandTests
{
    [Fact]
    public async Task SyncSkills_MissingCanonicalSkillsDir_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false);

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["sync-skills", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("missing-skills")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Canonical skills directory not found", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyncSkills_CreatesNativeLink_AndIsIdempotentOnRepeatRun()
    {
        using var fixture = new FakeRepoFixture();
        var canonicalSkillFile = Path.Combine(fixture.RepoDir, ".agents", "skills", "demo", "SKILL.md");
        FakeRepoFixture.WriteFile(canonicalSkillFile, "# demo skill\n");
        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false);

        var first = await PalCliProcessRunner.RunInProcessAsync(
            ["sync-skills", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("sync-1")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, first.ExitCode);
        Assert.Contains("CREATED agent-skills link", first.StdOut, StringComparison.Ordinal);

        var linkPath = Path.Combine(fixture.RepoDir, ".claude", "skills");
        Assert.True(Directory.Exists(linkPath), $"Expected link at {linkPath}");
        Assert.True(
            (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0,
            $"Expected '{linkPath}' to be a reparse point / symlink.");
        Assert.True(File.Exists(Path.Combine(linkPath, "demo", "SKILL.md")));

        var second = await PalCliProcessRunner.RunInProcessAsync(
            ["sync-skills", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("sync-2")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, second.ExitCode);
        Assert.Contains("OK agent-skills link already up-to-date", second.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyncSkills_RefusesToOverwriteExistingRegularDirectoryOrFile()
    {
        using var fixture = new FakeRepoFixture();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, ".agents", "skills", "demo", "SKILL.md"), "# demo\n");
        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false);

        // 1. Existing regular directory at .claude/skills
        var regularDir = Path.Combine(fixture.RepoDir, ".claude", "skills");
        var sentinelFile = Path.Combine(regularDir, "keep.txt");
        FakeRepoFixture.WriteFile(sentinelFile, "do-not-delete");

        var dirConflict = await PalCliProcessRunner.RunInProcessAsync(
            ["sync-skills", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("conflict-dir")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, dirConflict.ExitCode);
        Assert.Contains("Refusing to overwrite non-link", dirConflict.StdErr, StringComparison.Ordinal);
        Assert.True(File.Exists(sentinelFile), "Existing regular directory content must not be deleted.");

        // 2. Existing regular file at .claude/skills
        Directory.Delete(regularDir, recursive: true);
        FakeRepoFixture.WriteFile(regularDir, "regular-file-content");

        var fileConflict = await PalCliProcessRunner.RunInProcessAsync(
            ["sync-skills", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("conflict-file")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, fileConflict.ExitCode);
        Assert.Contains("Refusing to overwrite non-link", fileConflict.StdErr, StringComparison.Ordinal);
        Assert.Equal("regular-file-content", File.ReadAllText(regularDir));
    }

    [Fact]
    public async Task SyncSkills_DoesNotPolluteGitTrackingStatus()
    {
        using var fixture = new FakeRepoFixture();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, ".gitignore"), "/.claude/\n/.artifacts/\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, ".agents", "skills", "demo", "SKILL.md"), "# demo\n");

        var gitInit = await PalCliProcessRunner.RunProcessAsync("git", ["init", "-q"], fixture.RepoDir);
        Assert.Equal(0, gitInit.ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["config", "user.email", "test@example.com"], fixture.RepoDir)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["config", "user.name", "Test"], fixture.RepoDir)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["add", "."], fixture.RepoDir)).ExitCode);
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["commit", "-q", "-m", "init"], fixture.RepoDir)).ExitCode);

        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false);
        var sync = await PalCliProcessRunner.RunInProcessAsync(
            ["sync-skills", "--repo-root", fixture.RepoDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(0, sync.ExitCode);

        var gitStatus = await PalCliProcessRunner.RunProcessAsync("git", ["status", "--porcelain"], fixture.RepoDir);
        Assert.Equal(0, gitStatus.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(gitStatus.StdOut), $"Expected clean git status, got:\n{gitStatus.StdOut}");
    }
}
