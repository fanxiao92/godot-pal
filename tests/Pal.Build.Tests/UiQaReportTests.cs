using System.Security.Cryptography;
using System.Text.Json;
using Pal.Build.Cli;
using Pal.Build.Testing;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class UiQaReportTests
{
    private static PalCommandContext Context(FakeRepoFixture fixture) => new()
    {
        RepoRoot = fixture.RepoDir, CommandLabel = "test ui-qa", EmitJsonSummaryPath = false,
        ArtifactsDir = Directory.CreateDirectory(Path.Combine(fixture.RepoDir, ".artifacts", "ui-qa", "example")).FullName
    };

    private static void WriteEvidence(string dir, bool approved)
    {
        const string id = "UI-STATUS-001";
        string shot = Path.Combine(dir, "screenshots", "ui-qa", id + ".png");
        FakeRepoFixture.WriteFile(shot, "mock");
        FakeRepoFixture.WriteFile(Path.Combine(dir, "probes", "ui-qa", id + ".json"), "{}");
        string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(shot)));
        if (approved) FakeRepoFixture.WriteFile(Path.Combine(dir, "review", id + "-baseline.png"), "mock");
        var observation = new
        {
            Id = id, Label = "<script>unsafe()</script>", Mode = "Status", Actual = "Status", ContentIdentity = "fixture",
            Sha256 = hash, GoldenSha256 = approved ? hash : null, DiffPercent = approved ? 0 : (double?)null,
            RegionDiff = new { portrait = 0 }, Errors = Array.Empty<string>(), RejectedStatusFindings = Array.Empty<string>()
        };
        File.WriteAllText(Path.Combine(dir, "ui-observations.json"), JsonSerializer.Serialize(new[] { observation }));
    }

    [Fact]
    public void Pending_is_never_a_pass_and_strict_mode_requires_manual_approval()
    {
        using var fixture = new FakeRepoFixture();
        var ctx = Context(fixture);
        string dir = ctx.ArtifactsDir;
        WriteEvidence(dir, approved: false);
        UiQaReport.Publish(ctx, dir, strict: false);
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "coverage.json")));
        var counts = report.RootElement.GetProperty("counts");
        Assert.Equal(1, counts.GetProperty("pending").GetInt32());
        Assert.Equal(0, counts.GetProperty("passed").GetInt32());
        var page = File.ReadAllText(Path.Combine(dir, "index.html"));
        Assert.DoesNotContain("<script>", page);
        Assert.Contains("UI-STATUS-001.approved.json", page);
        Assert.Empty(Directory.GetFiles(dir, "*.approved.json", SearchOption.AllDirectories));
        Assert.Throws<InvalidOperationException>(() => UiQaReport.Publish(ctx, dir, strict: true));
        using var queue = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "local-review.json")));
        Assert.True(queue.RootElement.GetProperty("advisoryOnly").GetBoolean());
        Assert.Equal(JsonValueKind.Null, queue.RootElement.GetProperty("cases")[0].GetProperty("Baseline").ValueKind);
    }

    [Fact]
    public async Task Offline_rebuild_detects_replaced_screenshot_and_does_not_touch_capture_summary()
    {
        using var fixture = new FakeRepoFixture();
        var ctx = Context(fixture);
        string dir = ctx.ArtifactsDir;
        WriteEvidence(dir, approved: true);
        UiQaReport.Publish(ctx, dir, strict: true);
        Assert.Equal(1, UiQaReport.Render(dir)["passed"]);
        File.WriteAllText(Path.Combine(dir, "run-summary.json"), "original");
        File.WriteAllText(Path.Combine(dir, "screenshots", "ui-qa", "UI-STATUS-001.png"), "changed");
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "ui-qa-report", "--repo-root", fixture.RepoDir, "--from", dir],
            workingDirectory: fixture.RepoDir, environmentOverrides: fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("original", File.ReadAllText(Path.Combine(dir, "run-summary.json")));
        Assert.Contains("failed", File.ReadAllText(Path.Combine(dir, "issues.json")));
    }

    [Theory]
    [InlineData("--strict")]
    [InlineData("--update-golden")]
    public async Task Existing_run_is_protected_even_on_option_errors(string option)
    {
        using var fixture = new FakeRepoFixture();
        string dir = Context(fixture).ArtifactsDir;
        string summary = Path.Combine(dir, "run-summary.json");
        File.WriteAllText(summary, "original");
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "ui-qa", "--repo-root", fixture.RepoDir, "--out", dir, option],
            workingDirectory: fixture.RepoDir, environmentOverrides: fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("original", File.ReadAllText(summary));
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.RepoDir, ".artifacts", "pal"), "run-summary.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void Unreached_cases_stay_in_denominator_and_never_enter_the_review_queue()
    {
        using var fixture = new FakeRepoFixture();
        var ctx = Context(fixture);
        string dir = ctx.ArtifactsDir;
        File.WriteAllText(Path.Combine(dir, "ui-observations.json"), """
            [{"Id":"UI-SHOP-001","Label":"Buy","Mode":"BuyList","Errors":[],"RejectedStatusFindings":[],"RegionDiff":{}}]
            """);
        Assert.Throws<InvalidOperationException>(() => UiQaReport.Publish(ctx, dir, strict: false));
        Assert.Contains("uncovered", File.ReadAllText(Path.Combine(dir, "issues.json")));
        Assert.DoesNotContain("UI-SHOP-001", File.ReadAllText(Path.Combine(dir, "local-review.json")));
    }
}
