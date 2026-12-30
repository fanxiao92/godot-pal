using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class ResourceLintTests
{
    [Fact]
    public async Task Lint_DefaultDebug_InvokesRebuildWithMandatoryAnalyzersAndLintTargets()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var outDir = fixture.CreateArtifactDir("lint-pass");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["RunAnalyzers"] = "false",
            ["RunAnalyzersDuringBuild"] = "false",
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["lint", "--repo-root", fixture.RepoDir, "--out", outDir, "--json"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Single(calls);
        var call = calls[0];
        Assert.StartsWith("dotnet build ", call, StringComparison.Ordinal);
        Assert.Contains("Pal.Game.Tests.csproj", call, StringComparison.Ordinal);
        Assert.Contains("--configuration Debug", call, StringComparison.Ordinal);
        Assert.Contains("-t:Rebuild", call, StringComparison.Ordinal);
        Assert.Contains("-p:BuildProjectReferences=true", call, StringComparison.Ordinal);
        Assert.Contains("-p:RunAnalyzers=true", call, StringComparison.Ordinal);
        Assert.Contains("-p:RunAnalyzersDuringBuild=true", call, StringComparison.Ordinal);
        Assert.Contains("-p:EnableNETAnalyzers=true", call, StringComparison.Ordinal);
        Assert.Contains("-p:NoWarn=NU1605", call, StringComparison.Ordinal);
        Assert.Contains("-p:WarningsAsErrors=PAL0007", call, StringComparison.Ordinal);

        var expectedTargets = Path.Combine(fixture.RepoDir, "tools", "Pal.Build", "Lint.targets");
        Assert.Contains($"-p:CustomAfterMicrosoftCommonTargets={expectedTargets}", call, StringComparison.Ordinal);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        Assert.Contains($"PAL_SUMMARY_JSON={summaryPath}", result.StdOut, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("lint", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("errorMsg").ValueKind);
    }

    [Fact]
    public async Task Lint_ReleaseConfiguration_PassesReleaseToDotnetBuild()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var outDir = fixture.CreateArtifactDir("lint-release");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["lint", "--configuration", "Release", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Single(calls);
        Assert.Contains("--configuration Release", calls[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lint_InvalidConfiguration_FailsBeforeInvokingDotnet()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 0);
        var outDir = fixture.CreateArtifactDir("lint-bad-config");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["lint", "--configuration", "Bogus", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(fixture.ReadCalls());
        Assert.False(string.IsNullOrWhiteSpace(result.StdErr));

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Lint_NonZeroDotnetExit_FailsClosedAndPersistsErrorSummary()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 72);
        var outDir = fixture.CreateArtifactDir("lint-fail");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["lint", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(fixture.ReadCalls());
        Assert.Contains("lint failed", result.StdErr, StringComparison.OrdinalIgnoreCase);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        Assert.Contains("lint failed", doc.RootElement.GetProperty("errorMsg").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestLintGuard_StopsImmediatelyIfLintFails()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 72);
        var outDir = fixture.CreateArtifactDir("lint-guard-fail");
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "lint-guard", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        var calls = fixture.ReadCalls();
        Assert.Single(calls);
        Assert.StartsWith("dotnet build ", calls[0], StringComparison.Ordinal);
        Assert.Contains("lint failed", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }
}
