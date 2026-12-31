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
        Assert.Contains("dotnet build tools/Pal.Build/Pal.Build.csproj --artifacts-path .artifacts/pal-build-host", jobs["preflight"], StringComparison.Ordinal);
        foreach (var job in new[] { "preflight", "dotnet", "prepare", "game" })
        {
            Assert.Matches(@"(?s)dotnet build tools/Pal\.Build/Pal\.Build\.csproj --artifacts-path \.artifacts/pal-build-host.*dotnet run --no-build --project tools/Pal\.Build/Pal\.Build\.csproj --artifacts-path \.artifacts/pal-build-host -- ci " + job, jobs[job]);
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
            Assert.Contains("needs.preflight.outputs.ci_fast_path == 'l0'", header, StringComparison.Ordinal);
            if (job == "dotnet")
            {
                Assert.Contains("if: always() && !(github.event_name == 'pull_request' && needs.preflight.result == 'success' && needs.preflight.outputs.ci_fast_path == 'l0')", header, StringComparison.Ordinal);
                var guard = steps.Split("name: Checkout")[0];
                Assert.Contains("needs.preflight.result != 'success'", guard, StringComparison.Ordinal);
                Assert.Contains("exit 1", guard, StringComparison.Ordinal);
            }
            else
            {
                var runFlag = job == "prepare" ? "ci_run_prepare" : "ci_run_game";
                Assert.Contains($"if: needs.preflight.result == 'success' && !(github.event_name == 'pull_request' && (needs.preflight.outputs.ci_fast_path == 'l0' || needs.preflight.outputs.{runFlag} == 'false'))", header, StringComparison.Ordinal);
                Assert.Contains("-- godot install", steps, StringComparison.Ordinal);
                Assert.Equal(1, Regex.Count(steps, "-- godot import"));
                Assert.Matches(@"(?s)-- godot install.*workflow_dispatch.*-- godot import.*-- ci " + job, steps);
            }
        }
        foreach (var outKey in new[] { "ci_fast_path", "ci_run_dotnet", "ci_run_prepare", "ci_run_game" })
        {
            var outputLine = Assert.Single(preflight.Split('\n'), line => line.TrimStart().StartsWith(outKey + ":"));
            Assert.Contains("steps.verify.outcome == 'success'", outputLine);
            Assert.Contains("steps.evidence.outcome == 'success'", outputLine);
            Assert.Contains("steps.upload.outcome == 'success'", outputLine);
            Assert.Contains("steps.upload.outputs.artifact-id != ''", outputLine);
            Assert.Contains("steps.verify.outputs." + outKey, outputLine);
        }
    }

    [Fact]
    public void PublicReceipts_RequireUploadAndKeepTheShadowSeparateFromRequiredJobs()
    {
        var jobs = Jobs();
        foreach (var job in new[] { "preflight", "dotnet", "prepare", "game" })
        {
            var body = jobs[job];
            foreach (var key in new[] { "ci_run_id", "ci_summary_sha256" })
            {
                var output = Assert.Single(body.Split('\n'), line => line.TrimStart().StartsWith(key + ":"));
                Assert.Contains("steps.verify.outcome == 'success'", output);
                Assert.Contains("steps.evidence.outcome == 'success'", output);
                Assert.Contains("steps.upload.outcome == 'success'", output);
                Assert.Contains("steps.upload.outputs.artifact-id != ''", output);
                Assert.Contains("steps.verify.outputs." + key, output);
            }
            Assert.Contains("name: Stage confirmed evidence or isolated failure diagnostics", body);
            Assert.Contains("name: Require current evidence upload", body);
            Assert.DoesNotContain("ci-shadow", body);
        }
        var shadow = jobs["ci-shadow"];
        Assert.Contains("always() && !cancelled() && github.event_name == 'pull_request' && needs.preflight.outputs.ci_fast_path == ''", shadow);
        Assert.Contains("needs: [preflight, dotnet, prepare, game]", shadow);
        Assert.Contains("merge-multiple: false", shadow);
        Assert.Contains("pattern: ci-*-${{ github.run_id }}-${{ github.run_attempt }}", shadow);
        Assert.Contains("-- ci shadow --from", shadow);
        Assert.DoesNotContain("-- ci gate", shadow);
        Assert.DoesNotContain("dotnet test", shadow);
        Assert.Contains("$OUT/ci-shadow.json", shadow);
        Assert.Contains("steps.observe.outputs.shadow_sha256", shadow);
    }

    [Fact]
    public void Gate_ObservesEveryPrAttemptWithoutConsumingShadowOrReplacingChecks()
    {
        var jobs = Jobs();
        var (header, steps) = SplitJob(jobs["ci-gate"]);
        Assert.Contains("types: [opened, synchronize, reopened, ready_for_review, labeled, unlabeled]", Workflow);
        Assert.DoesNotContain("pull_request_target", Workflow);
        Assert.Contains("permissions:\n  contents: read\n", Workflow);
        Assert.Contains("name: ci-gate\n", header);
        Assert.Contains("if: always() && !cancelled() && github.event_name == 'pull_request'", header);
        Assert.Matches(@"(?m)^    needs: \[preflight, dotnet, prepare, game\]$", header);
        Assert.DoesNotContain("outputs:", header);
        Assert.DoesNotContain("ci-shadow", steps);
        Assert.DoesNotContain("dotnet test", steps);
        Assert.DoesNotContain("godot install", steps);
        Assert.Contains("id: download", jobs["ci-shadow"]);
        Assert.Contains("PAL_CI_NEEDS: ${{ toJSON(needs) }}", steps);
        Assert.Contains("PAL_CI_CANCELLED: ${{ job.status == 'cancelled' }}", steps);
        Assert.Contains("if: always() && !cancelled() && steps.download.outcome == 'success'", steps);
        Assert.Matches(@"(?s)name: Checkout.*name: Setup \.NET SDK.*name: Build Pal\.Build.*id: dirs.*id: download.*id: verify.*-- ci gate --from .*id: evidence.*id: upload.*name: Require current evidence upload", steps);
        Assert.Contains("name: gate-${{ github.run_id }}-${{ github.run_attempt }}", steps);
        Assert.Contains("path: ${{ steps.evidence.outputs.files }}", steps);
        Assert.Contains("if-no-files-found: error", steps);
        Assert.Contains("if [[ \"$GITHUB_JOB\" == ci-gate ]]; then\n              [[ \"$count\" == 1 ]]", steps);
        foreach (var job in new[] { "dotnet", "prepare", "game", "ci-shadow" })
            Assert.DoesNotContain("ci-gate", SplitJob(jobs[job]).Header);
    }

    [Fact]
    public void AllWorkflows_ForbidStatusFunctionsInEnv()
    {
        var dir = Path.Combine(PalCliProcessRunner.FindRepositoryRoot(), ".github", "workflows");
        var files = Directory.GetFiles(dir, "*.yml");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file).ReplaceLineEndings("\n");
            Assert.DoesNotMatch(@"(?m)^\s+[A-Z0-9_]+:\s+\$\{\{\s*(?:cancelled|always|success|failure)\(\)\s*\}\}", text);
        }
    }

    private static (string Header, string Steps) SplitJob(string job)
    {
        var parts = job.Split("    steps:\n");
        return (parts[0], parts[1]);
    }

    [Fact]
    public void TrustedVerify_RunsFromDefaultBranchReadOnlyWithoutCheckingOutPrCode()
    {
        var trustedPath = Path.Combine(PalCliProcessRunner.FindRepositoryRoot(), ".github", "workflows", "ci-trusted-verify.yml");
        Assert.True(File.Exists(trustedPath));
        var yaml = File.ReadAllText(trustedPath).ReplaceLineEndings("\n");
        Assert.Contains("workflow_run:", yaml, StringComparison.Ordinal);
        Assert.Contains("workflows: [\"CI\"]", yaml, StringComparison.Ordinal);
        Assert.Contains("types: [completed]", yaml, StringComparison.Ordinal);
        Assert.Contains("github.event.workflow_run.conclusion != 'cancelled'", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("pull_request_target", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("write", yaml, StringComparison.Ordinal);
        Assert.Contains("contents: read", yaml, StringComparison.Ordinal);
        Assert.Contains("actions: read", yaml, StringComparison.Ordinal);
        Assert.Contains("issues: read", yaml, StringComparison.Ordinal);
        Assert.Contains("pull-requests: read", yaml, StringComparison.Ordinal);
        Assert.Contains("checks: read", yaml, StringComparison.Ordinal);
        Assert.Contains("ref: main", yaml, StringComparison.Ordinal);
        Assert.Contains("persist-credentials: false", yaml, StringComparison.Ordinal);
        Assert.Contains("fetch-depth: 0", yaml, StringComparison.Ordinal);
        Assert.Contains("-- ci verify --out", yaml, StringComparison.Ordinal);
        Assert.Contains("name: trusted-verify-${{ github.event.workflow_run.id }}-${{ github.event.workflow_run.run_attempt }}", yaml, StringComparison.Ordinal);
        Assert.Contains("if-no-files-found: error", yaml, StringComparison.Ordinal);
        Assert.Contains("steps.upload.outputs.artifact-id == ''", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet test", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("godot install", yaml, StringComparison.Ordinal);
    }
}
