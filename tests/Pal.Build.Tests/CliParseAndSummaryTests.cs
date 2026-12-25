using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CliParseAndSummaryTests
{
    [Fact]
    public async Task UnknownCommand_FailsClosed_WritesDiagnosticAndPersistsErrorRunSummary()
    {
        using var fixture = new FakeRepoFixture();
        var outDir = fixture.CreateArtifactDir("unknown-cmd");
        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false);

        var result = await PalCliProcessRunner.RunCliAsync(
            ["bogus-command", "--repo-root", fixture.RepoDir, "--out", outDir, "--json"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.StdErr));
        Assert.Contains("bogus-command", result.StdErr, StringComparison.OrdinalIgnoreCase);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath), $"Expected run-summary.json at {summaryPath}");
        AssertUtf8WithoutBom(summaryPath);
        Assert.Contains($"PAL_SUMMARY_JSON={summaryPath}", result.StdOut, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        var root = doc.RootElement;
        Assert.Equal("error", root.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("errorMsg").GetString()));
        Assert.Equal(0, root.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("steps").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("trxFiles").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("coverageFiles").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("coverage").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("artifactsDir").GetString()));
    }

    [Fact]
    public async Task InvalidOption_FailsClosed_AndPersistsErrorRunSummary()
    {
        using var fixture = new FakeRepoFixture();
        var outDir = fixture.CreateArtifactDir("invalid-opt");
        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false);

        var result = await PalCliProcessRunner.RunCliAsync(
            ["lint", "--nonexistent-option", "value", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--nonexistent-option", result.StdErr, StringComparison.Ordinal);

        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath), $"Expected run-summary.json at {summaryPath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        Assert.Contains("--nonexistent-option", doc.RootElement.GetProperty("errorMsg").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelpOption_ExitsZero_AndPrintsCommandsWithoutInvokingDotnet()
    {
        using var fixture = new FakeRepoFixture();
        fixture.WriteFakeDotnet(exitCode: 99);
        var env = fixture.CreateIsolatedEnv();

        var result = await PalCliProcessRunner.RunCliAsync(
            ["--help"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("lint", result.StdOut, StringComparison.Ordinal);
        Assert.Empty(fixture.ReadCalls());
    }

    private static void AssertUtf8WithoutBom(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        Assert.False(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            $"File '{filePath}' must be UTF-8 without BOM.");
    }
}
