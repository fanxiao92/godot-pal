using System.Text.RegularExpressions;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CiWorkflowContractTests
{
    private static readonly string Workflow = File.ReadAllText(Path.Combine(
        PalCliProcessRunner.FindRepositoryRoot(), ".github", "workflows", "ci.yml")).ReplaceLineEndings("\n");

    private static Dictionary<string, string> Jobs() =>
        Regex.Matches(Workflow.Split("\njobs:\n")[1], @"(?ms)^  ([\w-]+):\n(.*?)(?=^  [\w-]+:\n|\z)")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);

    [Fact]
    public void Build_IsMeasuredSeparatelyFromPreflightAndTests()
    {
        var jobs = Jobs();
        Assert.Contains("dotnet build tools/Pal.Build/Pal.Build.csproj", jobs["preflight"], StringComparison.Ordinal);
        foreach (var job in new[] { "preflight", "dotnet", "prepare", "game" })
        {
            Assert.Matches(@"(?s)(dotnet build |\*build-pal).*dotnet run --no-build .*-- ci " + job, jobs[job]);
        }
    }

    [Fact]
    public void PullRequests_RequirePreflightBeforeParallelFullChecks_AndFailDotnetOnNonSuccess()
    {
        Assert.Contains("pull_request:", Workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", Workflow, StringComparison.Ordinal);
        var jobs = Jobs();
        Assert.True(jobs.TryGetValue("preflight", out var preflight));
        Assert.Contains("lfs: true", preflight, StringComparison.Ordinal);
        Assert.Contains("-- ci preflight", preflight, StringComparison.Ordinal);
        Assert.DoesNotContain("godot install", preflight, StringComparison.Ordinal);
        foreach (var job in new[] { "dotnet", "prepare", "game" })
        {
            var (header, steps) = SplitJob(jobs[job]);
            Assert.Matches(@"(?m)^    needs: preflight$", header);
            Assert.Contains($"-- ci {job} ", steps, StringComparison.Ordinal);
            Assert.Contains("actions/upload-artifact@", steps, StringComparison.Ordinal);
            if (job == "dotnet")
            {
                Assert.Contains("if: always()", header, StringComparison.Ordinal);
                var guard = steps.Split("- *checkout")[0];
                Assert.Contains("needs.preflight.result != 'success'", guard, StringComparison.Ordinal);
                Assert.Contains("exit 1", guard, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain("if:", header, StringComparison.Ordinal);
                Assert.Contains("-- godot install", steps, StringComparison.Ordinal);
                Assert.Contains("-- godot import", steps, StringComparison.Ordinal);
            }
        }
    }

    private static (string Header, string Steps) SplitJob(string job)
    {
        var parts = job.Split("    steps:\n");
        return (parts[0], parts[1]);
    }
}
