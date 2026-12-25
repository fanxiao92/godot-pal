using System.Text;
using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class TestReportAndConsumedAssetsTests
{
    [Fact]
    public async Task Report_SingleDir_PrComment_RendersSummaryTableCoverageAndTrxFailures()
    {
        using var fixture = new FakeRepoFixture();
        var artDir = fixture.CreateArtifactDir("run1");
        var trxDir = Path.Combine(artDir, "trx");
        Directory.CreateDirectory(trxDir);

        var trxPath = Path.Combine(trxDir, "sample.trx");
        FakeRepoFixture.WriteFile(trxPath, """
            <?xml version="1.0" encoding="utf-8"?>
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="Pal.Core.UnitTests.SamplePass" outcome="Passed" duration="00:00:00.125" />
                <UnitTestResult testName="Pal.Core.UnitTests.SampleFail" outcome="Failed" duration="00:00:00.250">
                  <Output>
                    <ErrorInfo>
                      <Message>Expected 1 but got 2</Message>
                      <StackTrace>at SampleTests.cs:line 42</StackTrace>
                    </ErrorInfo>
                  </Output>
                </UnitTestResult>
              </Results>
              <ResultSummary outcome="Failed">
                <Counters total="2" executed="2" passed="1" failed="1" error="0" timeout="0" aborted="0" />
              </ResultSummary>
            </TestRun>
            """);

        var summaryJson = """
            {
              "command": "test unit",
              "status": "failed",
              "errorMsg": "Test step 'sample' failed with exit code 1.",
              "durationSec": 1.5,
              "counts": { "total": 2, "passed": 1, "failed": 1, "skipped": 0 },
              "steps": [
                { "name": "sample", "total": 2, "passed": 1, "failed": 1, "skipped": 0, "durationSec": 1.5 }
              ],
              "trxFiles": ["trx/sample.trx"],
              "coverageFiles": [],
              "coverage": [
                { "package": "Pal.Core", "lineRate": 82.4, "branchRate": 71.0 }
              ],
              "artifactsDir": ".artifacts/pal/run1"
            }
            """;
        FakeRepoFixture.WriteFile(Path.Combine(artDir, "run-summary.json"), summaryJson);

        var reportOut = Path.Combine(fixture.RootDir, "pr-report.md");
        var result = await PalCliProcessRunner.RunCliAsync(
            ["report", "--repo-root", fixture.RepoDir, "--from", artDir, "--format", "pr-comment", "--out", reportOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(reportOut), $"Expected report file at {reportOut}");

        var md = File.ReadAllText(reportOut, Encoding.UTF8);
        Assert.Contains("FAIL", md, StringComparison.Ordinal);
        Assert.Contains("test unit", md, StringComparison.Ordinal);
        Assert.Contains("Pal.Core", md, StringComparison.Ordinal);
        Assert.Contains("82.4%", md, StringComparison.Ordinal);
        Assert.Contains("Pal.Core.UnitTests.SampleFail", md, StringComparison.Ordinal);
        Assert.Contains("Expected 1 but got 2", md, StringComparison.Ordinal);
        Assert.Contains("GPU 端到端", md, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_MultiDir_SummaryFormat_AggregatesToStdout()
    {
        using var fixture = new FakeRepoFixture();
        var artDir1 = fixture.CreateArtifactDir("run-a");
        var artDir2 = fixture.CreateArtifactDir("run-b");

        FakeRepoFixture.WriteFile(Path.Combine(artDir1, "run-summary.json"), """
            {
              "command": "test unit",
              "status": "passed",
              "errorMsg": null,
              "durationSec": 2.0,
              "counts": { "total": 10, "passed": 10, "failed": 0, "skipped": 0 },
              "steps": [],
              "trxFiles": [],
              "coverageFiles": [],
              "coverage": [],
              "artifactsDir": ".artifacts/pal/run-a"
            }
            """);

        FakeRepoFixture.WriteFile(Path.Combine(artDir2, "run-summary.json"), """
            {
              "command": "test game",
              "status": "passed",
              "errorMsg": null,
              "durationSec": 3.5,
              "counts": { "total": 5, "passed": 5, "failed": 0, "skipped": 0 },
              "steps": [],
              "trxFiles": [],
              "coverageFiles": [],
              "coverage": [],
              "artifactsDir": ".artifacts/pal/run-b"
            }
            """);

        var result = await PalCliProcessRunner.RunCliAsync(
            ["report", "--repo-root", fixture.RepoDir, "--from", artDir1, "--from", artDir2, "--format", "summary"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("PASS", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("5.5s", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("test unit", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("test game", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_WithoutFrom_ExitsOneAndEmitsSummaryJson()
    {
        using var fixture = new FakeRepoFixture();
        var result = await PalCliProcessRunner.RunCliAsync(
            ["report", "--repo-root", fixture.RepoDir, "--json"],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut, StringComparison.Ordinal);
        var line = result.StdOut.Split('\n').First(l => l.TrimStart().StartsWith("PAL_SUMMARY_JSON=", StringComparison.Ordinal));
        var summaryPath = line.Trim()["PAL_SUMMARY_JSON=".Length..];
        Assert.True(File.Exists(summaryPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Encoding.UTF8));
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
    }
}
