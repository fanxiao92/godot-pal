using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CiPolicyContractTests
{
    private static string Digest(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    [Fact]
    public async Task MainReceipt_PinsPublicBytesAndCannotBecomeAnOfflineBatchPass()
    {
        using var fixture = new FakeRepoFixture();
        var commit = await fixture.InitializeVerificationRepositoryAsync();
        var env = fixture.CreateMainJobEnv("preflight", commit);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunCliAsync(["ci", "preflight", "--out", output], fixture.RepoDir, env);
        Assert.True(result.ExitCode == 0, result.StdErr);
        var published = Path.Combine(output, "public");
        var file = Path.Combine(published, "run-summary.json");
        var text = File.ReadAllText(file);
        var summary = JsonNode.Parse(text)!;
        var binding = summary["steps"]![0]!["ciBinding"]!;
        var id = summary["verification"]!["runId"]!.GetValue<Guid>();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(id, binding["runId"]!.GetValue<Guid>());
        Assert.Equal("preflight", binding["job"]!.GetValue<string>());
        Assert.Equal(commit, binding["identity"]!["testedCommit"]!.GetValue<string>());
        Assert.Equal("push", binding["identity"]!["eventName"]!.GetValue<string>());
        Assert.Null(binding["identity"]!["pullRequest"]);
        Assert.Equal(".", summary["artifactsDir"]!.GetValue<string>());
        var hash = Digest(file);
        Assert.NotEqual(Digest(Path.Combine(output, "run-summary.json")), hash);
        Assert.Equal([$"ci_run_id={id:D}", $"ci_summary_sha256={hash}"], File.ReadAllLines(env["GITHUB_OUTPUT"]!));
        Assert.Equal(["passed 1", $"{hash}  run-summary.json"], File.ReadAllLines(Path.Combine(output, "ci-upload.sha256")));
        Assert.Equal([file], Directory.GetFiles(published, "*", SearchOption.AllDirectories));

        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", published], fixture.RepoDir);
        Assert.True(report.ExitCode == 0, report.StdErr);
        Assert.Contains("PASS（仅分项）", report.StdOut);
        Assert.Contains("离线批次核对 · push main", report.StdOut);
        Assert.Contains("未认证来源", report.StdOut);
        var duplicate = await PalCliProcessRunner.RunCliAsync(["report", "--from", published, "--from", published], fixture.RepoDir);
        Assert.Equal(1, duplicate.ExitCode);
        Assert.DoesNotContain("PASS", duplicate.StdOut);

        var other = fixture.CreateArtifactDir("other");
        var otherFile = Path.Combine(other, "run-summary.json");
        summary["steps"]!.AsArray().RemoveAt(0);
        summary["verification"]!["runId"] = Guid.NewGuid();
        File.WriteAllText(otherFile, summary.ToJsonString());
        var mixed = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", other, "--from", published], fixture.RepoDir);
        Assert.Equal(1, mixed.ExitCode);
        Assert.Contains("cannot be combined", mixed.StdErr);
        Assert.DoesNotContain("PASS", mixed.StdOut);
        File.WriteAllText(otherFile, text.Replace("\"eventName\":\"push\"", "\"eventName\":\"push\",\"eventName\":\"push\""));
        var invalid = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", other], fixture.RepoDir);
        Assert.Equal(1, invalid.ExitCode);
        Assert.DoesNotContain("PASS", invalid.StdOut);
        Assert.Equal(hash, Digest(file));
    }

    [Theory]
    [InlineData("workflow")]
    [InlineData("duplicate-event")]
    [InlineData("dirty")]
    [InlineData("receipt-write")]
    public async Task MainReceipt_InvalidSourceOrFailedPublicationNeverIssuesSuccess(string problem)
    {
        using var fixture = new FakeRepoFixture();
        var commit = await fixture.InitializeVerificationRepositoryAsync();
        var env = fixture.CreateMainJobEnv("preflight", commit);
        var output = fixture.CreateArtifactDir();
        var actions = env["GITHUB_STEP_SUMMARY"]!;
        File.WriteAllText(actions, "earlier step\n");
        switch (problem)
        {
            case "workflow": env["GITHUB_WORKFLOW_SHA"] = new string('b', 40); break;
            case "duplicate-event":
                var payload = env["GITHUB_EVENT_PATH"]!;
                File.WriteAllText(payload, File.ReadAllText(payload).Replace("\"deleted\":false", "\"deleted\":true,\"deleted\":false"));
                break;
            case "dirty": File.AppendAllText(Path.Combine(fixture.RepoDir, "docs/README.md"), "dirty\n"); break;
            case "receipt-write": env["GITHUB_OUTPUT"] = fixture.RootDir; break;
        }
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", output], fixture.RepoDir, env);
        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(env["GITHUB_OUTPUT"]));
        var markdown = File.ReadAllText(actions);
        Assert.StartsWith("earlier step", markdown);
        Assert.DoesNotContain("PASS", markdown);
        Assert.DoesNotContain(fixture.RootDir, markdown);
        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")))!;
        Assert.Equal(1, summary["exitCode"]!.GetValue<int>());
        if (problem == "receipt-write")
        {
            Assert.NotEmpty(summary["verification"]!["executed"]!.AsArray());
            Assert.False(Directory.Exists(Path.Combine(output, "public")));
            Assert.False(File.Exists(Path.Combine(output, "ci-upload.sha256")));
            Assert.Single(Directory.GetDirectories(output, "withdrawn-*"));
            Assert.Contains("FAIL", markdown);
        }
        else
        {
            Assert.Empty(summary["verification"]!["executed"]!.AsArray());
            Assert.StartsWith("failed 1", File.ReadAllText(Path.Combine(output, "ci-upload.sha256")));
        }
    }

    internal static async Task<(string Base, string Head, string Merge, string Download, Dictionary<string, string?> Environment,
        Dictionary<string, string> Outputs, string Receipt)> PrCheckoutAsync(FakeRepoFixture fixture, string action,
        string changedFile = "docs/README.md", params string[] otherFiles)
    {
        var baseTip = await fixture.InitializeVerificationRepositoryAsync();
        async Task<string> GitAsync(params string[] args)
        {
            var git = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], fixture.RepoDir);
            Assert.True(git.ExitCode == 0, git.StdErr);
            return git.StdOut.Trim();
        }
        // Only the synthetic repository has a merge: the two parents must differ from the tested tree.
        await GitAsync("switch", "-c", "fixture-change");
        foreach (var file in otherFiles.Prepend(changedFile))
        {
            var fullPath = Path.Combine(fixture.RepoDir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.AppendAllText(fullPath, "\n// Fixture change.\n");
            await GitAsync("add", "--", file);
        }
        await GitAsync("commit", "-m", "change");
        var head = await GitAsync("rev-parse", "HEAD");
        await GitAsync("switch", "main");
        await GitAsync("merge", "--no-ff", "-m", "fixture merge", "fixture-change");
        var merge = await GitAsync("rev-parse", "HEAD");
        var download = Path.Combine(fixture.RootDir, "download");
        var env = fixture.CreateMainJobEnv("preflight", merge);
        env["GITHUB_EVENT_NAME"] = "pull_request";
        env["GITHUB_REF"] = "refs/pull/42/merge";
        env["GITHUB_WORKFLOW_REF"] = "fixture/project/.github/workflows/ci.yml@refs/pull/42/merge";
        env["RUNNER_TEMP"] = fixture.RootDir;
        env["PAL_CI_CANCELLED"] = "false";
        File.WriteAllText(env["GITHUB_EVENT_PATH"]!, JsonSerializer.Serialize(new
        {
            action, number = 42, label = new { name = "ci:full" }, repository = new { full_name = "fixture/project" },
            pull_request = new { @base = new { sha = baseTip }, head = new { sha = head }, labels = Array.Empty<object>() },
        }));
        var first = fixture.CreateArtifactDir("preflight");
        var preflight = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", first], fixture.RepoDir, env);
        Assert.True(preflight.ExitCode == 0, preflight.StdErr);
        var outputs = File.ReadAllLines(env["GITHUB_OUTPUT"]!).Select(line => line.Split('=', 2)).ToDictionary(fields => fields[0], fields => fields[1]);
        var artifact = Path.Combine(download, "ci-preflight-123-2");
        Directory.CreateDirectory(artifact);
        var receipt = Path.Combine(artifact, "run-summary.json");
        File.Copy(Path.Combine(first, "public/run-summary.json"), receipt);
        Assert.Equal(Digest(receipt), outputs["ci_summary_sha256"]);
        return (baseTip, head, merge, download, env, outputs, receipt);
    }

    [Fact]
    public async Task PrBatch_SameHeadNewEventsKeepFullPlanAndRejectPreviousRunReceipt()
    {
        using var fixture = new FakeRepoFixture();
        var pr = await PrCheckoutAsync(fixture, "labeled");
        var original = JsonNode.Parse(File.ReadAllText(pr.Receipt))!;
        var identity = original["steps"]![0]!["ciBinding"]!["identity"]!;
        var env = pr.Environment;
        var path = env["GITHUB_EVENT_PATH"]!;
        var payload = JsonNode.Parse(File.ReadAllText(path))!;
        var number = 123;
        foreach (var action in new[] { "unlabeled", "reopened", "ready_for_review", "synchronize", "labeled" })
        {
            payload["action"] = action;
            if (action == "synchronize") payload["pull_request"]!["labels"] = new JsonArray(new JsonObject { ["name"] = "ci:full" });
            File.WriteAllText(path, payload.ToJsonString());
            env["GITHUB_RUN_ID"] = (++number).ToString(System.Globalization.CultureInfo.InvariantCulture);
            env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, action + ".outputs");
            env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, action + ".md");
            var output = fixture.CreateArtifactDir(action);
            var run = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", output], fixture.RepoDir, env);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var receipt = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "public/run-summary.json")))!;
            var current = receipt["steps"]![0]!["ciBinding"]!["identity"]!;
            Assert.Equal(pr.Head, current["headCommit"]!.GetValue<string>());
            Assert.Equal(pr.Merge, current["testedCommit"]!.GetValue<string>());
            var expectedReason = action is "synchronize" or "labeled"
                ? "ci:full"
                : action == "unlabeled" ? "observation-no-trusted-history" : "l0-docs-fast-path";
            Assert.Equal(expectedReason, current["fullReason"]!.GetValue<string>());
            if (expectedReason != "l0-docs-fast-path")
                Assert.Equal(identity["planSha256"]!.GetValue<string>(), current["planSha256"]!.GetValue<string>());
            else
                Assert.Contains("ci_fast_path=l0", File.ReadAllLines(env["GITHUB_OUTPUT"]!));
        }
        // Same event, head, tested tree, full reason, plan and attempt, but an older Actions run.
        var download = Path.Combine(fixture.RootDir, "same-head");
        var stale = Directory.CreateDirectory(Path.Combine(download, $"ci-preflight-{number}-2"));
        File.Copy(pr.Receipt, Path.Combine(stale.FullName, "run-summary.json"));
        env["GITHUB_JOB"] = "ci-gate";
        env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, "gate.outputs");
        env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, "gate.md");
        env["PAL_CI_NEEDS"] = JsonSerializer.Serialize(new
        {
            preflight = new { result = "success", outputs = pr.Outputs }, dotnet = new { result = "failure" },
            prepare = new { result = "skipped" }, game = new { result = "skipped" },
        });
        var gate = fixture.CreateArtifactDir("gate");
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "gate", "--from", download, "--out", gate], fixture.RepoDir, env);
        Assert.Equal(1, result.ExitCode);
        var steps = JsonNode.Parse(File.ReadAllText(Path.Combine(gate, "run-summary.json")))!["steps"]!.AsArray();
        Assert.Empty(steps[0]!["allowedSkips"]!.AsObject());
        Assert.Contains(steps, s => s!["job"]?.GetValue<string>() == "preflight" && s["stage"]?.GetValue<string>() == "artifact-receipt");
    }

    [Fact]
    public async Task PrBatch_L0DocsFastPath_EmitsFastPathOutputAndPassesGateWithSkippedJobs()
    {
        using var fixture = new FakeRepoFixture();
        var pr = await PrCheckoutAsync(fixture, "synchronize", ".agents/skills/change-verify/SKILL.md");
        Assert.Equal("l0", pr.Outputs["ci_fast_path"]);
        var receipt = JsonNode.Parse(File.ReadAllText(pr.Receipt))!;
        var identity = receipt["steps"]![0]!["ciBinding"]!["identity"]!;
        Assert.Equal("l0-docs-fast-path", identity["fullReason"]!.GetValue<string>());
        Assert.Equal("L0", receipt["verification"]!["shadowPlan"]!["level"]!.GetValue<string>());

        var env = pr.Environment;
        env["GITHUB_JOB"] = "ci-gate";
        env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, "l0-gate.outputs");
        env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, "l0-gate.md");
        env["PAL_CI_NEEDS"] = JsonSerializer.Serialize(new
        {
            preflight = new { result = "success", outputs = pr.Outputs },
            dotnet = new { result = "skipped" },
            prepare = new { result = "skipped" },
            game = new { result = "skipped" },
        });
        var gateOut = fixture.CreateArtifactDir("l0-gate");
        var gateRes = await PalCliProcessRunner.RunInProcessAsync(["ci", "gate", "--from", pr.Download, "--out", gateOut], fixture.RepoDir, env);
        Assert.True(gateRes.ExitCode == 0, gateRes.StdErr);
        var gateSummary = JsonNode.Parse(File.ReadAllText(Path.Combine(gateOut, "run-summary.json")))!;
        Assert.Equal("passed", gateSummary["status"]!.GetValue<string>());
        var gateSteps = gateSummary["steps"]!.AsArray().ToString();
        Assert.Contains("dotnet: exempt", gateSteps);
        Assert.Contains("prepare: exempt", gateSteps);
        Assert.Contains("game: exempt", gateSteps);
        Assert.Contains("L0 纯文档快车道", File.ReadAllText(env["GITHUB_STEP_SUMMARY"]!));
    }

    [Theory]
    [InlineData("labeled", "ci:full")]
    [InlineData("unlabeled", "observation-no-trusted-history")]
    public async Task PrBatch_PreservesPreflightButCannotCreditAbsentJobsOrReuseAnotherAttempt(string action, string reason)
    {
        using var fixture = new FakeRepoFixture();
        var (baseTip, head, merge, download, env, outputs, receipt) = await PrCheckoutAsync(fixture, action);
        var summary = JsonNode.Parse(File.ReadAllText(receipt))!;
        var identity = summary["steps"]![0]!["ciBinding"]!["identity"]!;
        Assert.Equal(reason, identity["fullReason"]!.GetValue<string>());
        Assert.Equal(baseTip, identity["baseCommit"]!.GetValue<string>());
        Assert.Equal(head, identity["headCommit"]!.GetValue<string>());
        Assert.Equal(merge, identity["testedCommit"]!.GetValue<string>());
        var stamp = summary["verification"]!["shadowPlan"]!;
        Assert.Equal("L0", stamp["level"]!.GetValue<string>());
        env["PAL_CI_NEEDS"] = JsonSerializer.Serialize(new
        {
            preflight = new { result = "success", outputs }, dotnet = new { result = "failure" },
            prepare = new { result = "skipped" }, game = new { result = "skipped" },
        });
        async Task<JsonNode> AggregateAsync(string command, string label, int exit)
        {
            env["GITHUB_JOB"] = "ci-" + command;
            env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, label + ".outputs");
            env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, label + ".md");
            var output = fixture.CreateArtifactDir(label);
            var result = await PalCliProcessRunner.RunInProcessAsync(["ci", command, "--from", download, "--out", output], fixture.RepoDir, env);
            Assert.True(result.ExitCode == exit, result.StdErr);
            var run = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")))!;
            Assert.Equal(command == "shadow" ? "preview" : "failed", run["status"]!.GetValue<string>());
            Assert.Equal(0, run["counts"]!["passed"]!.GetValue<int>());
            return command == "shadow" ? JsonNode.Parse(File.ReadAllText(Path.Combine(output, "ci-shadow.json")))! : run;
        }
        var observation = await AggregateAsync("shadow", "shadow", 0);
        Assert.Equal("unverified", observation["status"]!.GetValue<string>());
        Assert.Equal(stamp["candidateSha256"]!.GetValue<string>(), observation["candidate"]!["planSha256"]!.GetValue<string>());
        var actual = observation["actual"]!;
        Assert.Equal("Incomplete", actual["state"]!.GetValue<string>());
        var jobs = actual["jobs"]!.AsArray();
        Assert.Equal(4, jobs.Count);
        Assert.Equal("preflight", Assert.Single(jobs, j => j!["replayed"]!.GetValue<bool>())!["job"]!.GetValue<string>());
        var dotnet = Assert.Single(jobs, j => j!["job"]!.GetValue<string>() == "dotnet")!;
        Assert.Contains("unit-boundary", dotnet["unverified"]!["items"]!.ToString());
        Assert.Null(dotnet["commandSec"]);
        var gate = await AggregateAsync("gate", "gate", 1);
        var steps = gate["steps"]!.AsArray();
        Assert.Contains("preflight: verified", steps.ToString());
        Assert.Contains("UpstreamFailed", steps.ToString());
        Assert.Contains("UnplannedSkip", steps.ToString());
        Assert.Contains("MissingChecks", steps.ToString());
        Assert.Contains("game:*", steps[0]!["required"]!.ToString());
        Assert.StartsWith($"Observation: L3 ({reason}) at {merge}", steps[0]!["name"]!.GetValue<string>());
        Assert.Empty(steps[0]!["allowedSkips"]!.AsObject());

        // A correct digest for the same PR and commit does not authorize cross-attempt reuse.
        env["GITHUB_RUN_ATTEMPT"] = "3";
        var stale = Path.Combine(download, "ci-preflight-123-3");
        Directory.CreateDirectory(stale);
        File.Copy(receipt, Path.Combine(stale, "run-summary.json"));
        var staleGate = await AggregateAsync("gate", "stale", 1);
        Assert.DoesNotContain("preflight: verified", staleGate["steps"]!.ToString());
        Assert.Contains(staleGate["steps"]!.AsArray(), s => s!["job"]?.GetValue<string>() == "preflight" &&
            s["stage"]?.GetValue<string>() == "artifact-receipt" && s["errorCode"]?.GetValue<string>() == "InvalidEvidence");
    }

    private const string Suite = "Pal.Core.Tests.SampleTests";
    private static Guid SampleId(string method, int? value = null)
    {
        var fields = $"Pal.Core.UnitTests\0{Suite}\0{method}\0";
        if (value != null) fields += Xunit.Sdk.SerializationHelper.Serialize(new object[] { value.Value }) + "\0";
        var unique = Convert.ToHexStringLower(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(fields)));
        return new Guid(SHA1.HashData(System.Text.Encoding.Unicode.GetBytes("executor://xunit/VsTestRunner3/netcore/" + unique)).AsSpan(0, 16));
    }

    internal static async Task<string> FailedProjectAsync(FakeRepoFixture fixture, Dictionary<string, string?> env, string problem, string? tag = null)
    {
        var suffix = string.IsNullOrEmpty(tag) ? string.Empty : "-" + tag;
        if (string.IsNullOrEmpty(tag))
            TestOrchestrationTests.WriteFakeSmartDotnet(fixture);
        var id = SampleId("Check");
        var other = SampleId("Theory", 7);
        var execution = Guid.NewGuid();
        var second = Guid.NewGuid();
        var info = $"<RunInfo outcome=\"Error\"><Text>[xUnit.net 00:00:03.30]     {Suite}.Check [FAIL]</Text></RunInfo>";
        var notices = problem switch
        {
            "unrelated" => info.Replace(".Check ", ".Other "),
            "duplicate" => info + info,
            "session" => info + "<RunInfo outcome=\"Error\"><Text>private-sentinel</Text></RunInfo>",
            "parameter" => info.Replace(".Check ", ".Check(value: 7) "),
            "forged-link" => $"<RunInfo outcome=\"Error\" testId=\"{id}\" executionId=\"{execution}\"/>",
            _ => info,
        };
        var xml = $"""
            <TestRun id="{Guid.NewGuid()}" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="decoy" outcome="Failed" duration="00:00:00.001" testId="{id}" executionId="{execution}">
                  <Output><ErrorInfo><Message>Assert.Equal() Failure: private-sentinel</Message><StackTrace>   at {Suite}.Check() in private-sentinel</StackTrace></ErrorInfo></Output>
                </UnitTestResult>
                <UnitTestResult testName="decoy" outcome="Passed" duration="00:00:00.002" testId="{other}" executionId="{second}" />
              </Results>
              <TestDefinitions>
                <UnitTest id="{other}"><Execution id="{second}"/><TestMethod className="{Suite}" name="Theory"/></UnitTest>
                <UnitTest id="{id}"><Execution id="{execution}"/><TestMethod className="{Suite}" name="Check"/></UnitTest>
              </TestDefinitions>
              <ResultSummary outcome="Failed"><Counters total="2" executed="2" passed="1" failed="1" error="0" timeout="0" aborted="0"/>
                <RunInfos>{notices}</RunInfos>
              </ResultSummary>
            </TestRun>
            """;
        xml = problem switch
        {
            "invalid-counter" => xml.Replace("timeout=\"0\"", "timeout=\"invalid\""),
            "missing-counter" => xml.Replace(" executed=\"2\"", ""),
            "duplicate-summary" => xml.Replace("</TestRun>", "<ResultSummary outcome=\"Completed\"/></TestRun>"),
            "wrong-guid" => xml.Replace(id.ToString(), Guid.NewGuid().ToString()),
            _ => xml,
        };
        if (problem == "wrong-execution") xml = xml.Replace($"<Execution id=\"{execution}\"", $"<Execution id=\"{second}\"");
        env["GITHUB_JOB"] = "dotnet";
        env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, $"dotnet{suffix}.outputs");
        env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, $"dotnet{suffix}.md");
        var source = Path.Combine(fixture.RootDir, $"original{suffix}.trx");
        File.WriteAllText(source, xml);
        env["PAL_FAKE_TRX_SRC"] = source;
        env["PAL_FAKE_TEST_EXIT"] = "1";
        var dir = fixture.CreateArtifactDir("dotnet" + suffix);
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", dir], fixture.RepoDir, env);
        Assert.True(result.ExitCode == 1, result.StdErr);
        Assert.False(File.Exists(env["GITHUB_OUTPUT"]));
        Assert.StartsWith("failed 2", File.ReadAllText(Path.Combine(dir, "ci-upload.sha256")));
        var published = Path.Combine(dir, "public");
        var text = File.ReadAllText(Path.Combine(published, "run-summary.json"));
        var trx = File.ReadAllText(Path.Combine(published, "trx/Pal.Core.UnitTests.trx"));
        Assert.DoesNotContain("private-sentinel", text + trx);
        Assert.DoesNotContain("[FAIL]", trx);
        var summary = JsonNode.Parse(text)!;
        var evidence = summary["verification"]!["executed"]!.AsArray().Last()!["rowEvidence"]!;
        Assert.Equal(problem == "valid", evidence["completedFailure"]!.GetValue<bool>());
        Assert.Equal(problem == "valid", evidence["linkedFactFailures"]!.GetValue<bool>());
        Assert.Equal(problem == "valid", evidence["results"]![0]!["assertion"]!.GetValue<bool>());
        return published;
    }

    internal static Task RunPrFailureShadowScenarioAsync() => RunPrFailureShadowScenarioCoreAsync();

    private static async Task RunPrFailureShadowScenarioCoreAsync()
    {
        using var fixture = new FakeRepoFixture();
        var (_, _, _, download, env, outputs, _) = await PrCheckoutAsync(fixture, "unlabeled", "src/Pal.Core/Menu/MenuFrameInputLatch.cs");
        // Independent synthetic declarations for the fake build, unrelated to the private/public XML or result order.
        var expected = new[]
        {
            new { type = Suite, method = "Theory", parameterized = true, categories = Array.Empty<string>(), adapterId = SampleId("Theory", 7) },
            new { type = Suite, method = "Check", parameterized = false, categories = Array.Empty<string>(), adapterId = SampleId("Check") },
        };
        var published = await FailedProjectAsync(fixture, env, "valid");
        var dir = Path.Combine(download, "ci-dotnet-123-2");
        Directory.CreateDirectory(Path.Combine(dir, "trx"));
        var receipt = Path.Combine(dir, "run-summary.json");
        var file = Path.Combine(dir, "trx/Pal.Core.UnitTests.trx");
        var original = File.ReadAllText(Path.Combine(published, "trx/Pal.Core.UnitTests.trx"));
        var baseline = JsonNode.Parse(File.ReadAllText(Path.Combine(published, "run-summary.json")))!;
        var core = baseline["verification"]!["declaredRows"]!.AsArray().Single(i => i!["check"]!.GetValue<string>() == "core-unit")!;
        core["assemblySha256"] = new string('A', 64);
        core["unresolved"] = 0;
        core["rows"] = JsonSerializer.SerializeToNode(expected);
        foreach (var variant in new[] { "valid", "replaced", "fallback", "duplicate", "missing", "public-link", "removed-link", "original-flag", "public-outcome", "fact-as-theory" })
        {
            var summary = baseline.DeepClone();
            var step = summary["verification"]!["executed"]!.AsArray().Last()!;
            var xml = original;
            if (variant == "public-outcome")
            {
                var doc = System.Xml.Linq.XDocument.Parse(xml);
                doc.Descendants().Single(n => n.Name.LocalName == "ResultSummary").SetAttributeValue("outcome", "Completed");
                xml = doc.ToString();
            }
            if (variant is "public-link" or "removed-link")
            {
                var doc = System.Xml.Linq.XDocument.Parse(xml);
                var info = doc.Descendants().Single(n => n.Name.LocalName == "RunInfo");
                if (variant == "removed-link") info.Remove();
                else info.SetAttributeValue("executionId", Guid.NewGuid());
                xml = doc.ToString();
            }
            if (variant == "original-flag") step["rowEvidence"]!["completedFailure"] = false;
            if (variant is "replaced" or "fallback" or "duplicate")
            {
                var change = variant == "duplicate" ? SampleId("Check") : SampleId("Theory", variant == "replaced" ? 8 : null);
                xml = xml.Replace(expected[0].adapterId.ToString(), change.ToString());
                step["cases"]![1]!["testId"] = change;
                step["rowEvidence"]!["results"]![1]!["testId"] = change;
            }
            if (variant is "missing" or "fact-as-theory")
            {
                var declarations = summary["verification"]!["declaredRows"]!.AsArray().Single(i => i!["check"]!.GetValue<string>() == "core-unit")!;
                if (variant == "fact-as-theory") declarations["rows"]![1]!["parameterized"] = true;
                else declarations["rows"]!.AsArray().Add(JsonSerializer.SerializeToNode(expected[0] with { adapterId = SampleId("Theory", 8) }));
            }
            File.WriteAllText(file, xml);
            step["trxSha256"] = Digest(file);
            step["rowEvidence"]!["trxSha256"] = Digest(file);
            File.WriteAllText(receipt, summary.ToJsonString());
            env["GITHUB_JOB"] = "ci-shadow";
            env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, variant + ".outputs");
            env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, variant + ".md");
            env["PAL_CI_NEEDS"] = JsonSerializer.Serialize(new
            {
                preflight = new { result = "success", outputs },
                dotnet = new { result = "failure", outputs = new { ci_failure_sha256 = Digest(receipt) } },
                prepare = new { result = "skipped" }, game = new { result = "skipped" },
            });
            var output = fixture.CreateArtifactDir(variant);
            var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "shadow", "--from", download, "--out", output], fixture.RepoDir, env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "ci-shadow.json")))!;
            Assert.Equal("unverified", report["status"]!.GetValue<string>());
            Assert.Equal("L2", report["candidate"]!["level"]!.GetValue<string>());
            var cases = report["cases"]!;
            Assert.True(cases["failedInside"]!.GetValue<int>() == (variant == "valid" ? 1 : 0),
                $"{variant}: {cases} {report["actual"]!["diagnostics"]}");
            Assert.Equal(0, cases["possibleMisses"]!.GetValue<int>());
            // Reusing the failed Fact ID makes the notification itself ambiguous: reject the entire project,
            // unlike a well-formed replay whose observed Theory key disagrees with the independent inventory.
            if (variant is "public-link" or "removed-link" or "original-flag" or "public-outcome" or "duplicate" or "fact-as-theory")
            {
                Assert.Equal(0, cases["rows"]!.GetValue<int>());
                var error = variant == "fact-as-theory" ? "MissingCollectionProof" : "InvalidEvidence";
                Assert.Contains("dotnet/failure-replay: " + error, report["actual"]!["diagnostics"]!.ToString());
            }
            else
            {
                Assert.Equal(2, cases["rows"]!.GetValue<int>());
                Assert.Equal(variant == "valid" ? 0 : 1, cases["uncertainFailures"]!.GetValue<int>());
            }
        }
    }

    [Theory]
    [InlineData("gate")]
    [InlineData("shadow")]
    public async Task Aggregates_RejectMainAsPrInputAndKeepDiagnosticChannelsSeparate(string command)
    {
        using var fixture = new FakeRepoFixture();
        var env = fixture.CreateMainJobEnv("ci-" + command, new string('c', 40));
        env["PAL_CI_CANCELLED"] = "false";
        env["PAL_CI_NEEDS"] = "private-needs-sentinel";
        var output = fixture.CreateArtifactDir();
        var source = fixture.CreateArtifactDir("private-source-sentinel");
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", command, "--from", source, "--out", output], fixture.RepoDir, env);
        Assert.Equal(1, result.ExitCode);
        var json = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        var summary = JsonNode.Parse(json)!;
        Assert.Equal("failed", summary["status"]!.GetValue<string>());
        Assert.Equal("ActionsContext", summary["steps"]![0]!["errorCode"]!.GetValue<string>());
        Assert.Null(summary["verification"]);
        var markdown = File.ReadAllText(env["GITHUB_STEP_SUMMARY"]!);
        Assert.DoesNotContain("private-needs-sentinel", json + markdown + result.StdErr);
        Assert.DoesNotContain("private-source-sentinel", json + markdown + result.StdErr);
        Assert.DoesNotContain("PASS", markdown);
        var shadow = Path.Combine(output, "ci-shadow.json");
        var manifest = Path.Combine(output, "ci-upload.sha256");
        if (command == "shadow")
        {
            var observation = JsonNode.Parse(File.ReadAllText(shadow))!;
            Assert.Equal("retain-full", observation["review"]!.GetValue<string>());
            Assert.Equal("unverified", observation["comparison"]!.GetValue<string>());
            Assert.Equal($"shadow_sha256={Digest(shadow)}", Assert.Single(File.ReadAllLines(env["GITHUB_OUTPUT"]!)));
            Assert.False(File.Exists(manifest));
        }
        else
        {
            Assert.False(File.Exists(shadow));
            Assert.False(File.Exists(env["GITHUB_OUTPUT"]));
            Assert.StartsWith("failed 1", File.ReadAllText(manifest));
            Assert.Contains("未通过", markdown);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_PreservesEveryMainHoldAndUnionsShadowRestrictionsInEitherOrder(bool reverse)
    {
        using var fixture = new FakeRepoFixture();
        var output = Path.Combine(fixture.RepoDir, ".artifacts/ci-recovery/mixed");
        string[] incidents = [
            $"101:51:2:{new string('a', 40)}:Shadow:SelectionMiss:Menu,Shop",
            $"102:52:1:{new string('b', 40)}:Failed:SelectionMiss:Shop,Mobile",
            $"103:53:3:{new string('c', 40)}:Hung:Environment",
            $"104:54:1:{new string('d', 40)}:Shadow:SharedMechanism",
        ];
        if (reverse) Array.Reverse(incidents);
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "recovery", "--out", output, "--affected", "Mobile", "Audio", "--incident", .. incidents], fixture.RepoDir);
        Assert.Equal(1, result.ExitCode);
        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")))!;
        var decision = Assert.Single(summary["steps"]!.AsArray())!["decision"]!;
        Assert.Equal("Blocked", decision["merge"]!.GetValue<string>());
        Assert.True(decision["globalL3"]!.GetValue<bool>());
        Assert.True(decision["requireL3"]!.GetValue<bool>());
        Assert.Equal([102, 103], decision["openIncidents"]!.AsArray().Select(i => i!["issue"]!.GetValue<int>()).Order());
        Assert.Equal(["Menu", "Mobile", "Shop"], decision["fusedModules"]!.AsArray().Select(m => m!.GetValue<string>()));
        Assert.Equal(["Audio", "Mobile"], decision["missingAdmission"]!.AsArray().Select(m => m!.GetValue<string>()));
        Assert.False(File.Exists(Path.Combine(output, "ci-upload.sha256")));
    }

    [Theory]
    [InlineData("", "Unknown", false, false)]
    [InlineData("Failed:SelectionMiss:Menu", "RecoveryOnly", true, false)]
    [InlineData("Hung:Environment", "RecoveryOnly", false, false)]
    [InlineData("TimedOut:Stability", "RecoveryOnly", false, false)]
    [InlineData("Aborted:Unclassified", "RecoveryOnly", false, false)]
    [InlineData("Crashed:SharedMechanism", "Blocked", false, true)]
    [InlineData("Shadow:SelectionMiss:Menu", "Unknown", true, false)]
    [InlineData("Shadow:SharedMechanism", "Blocked", false, true)]
    public async Task Recovery_OnlyAddsRestrictionsAndNeverGrantsAdmission(string incident, string merge, bool fused, bool global)
    {
        using var fixture = new FakeRepoFixture();
        var output = Path.Combine(fixture.RepoDir, ".artifacts/ci-recovery/preview");
        var args = new List<string> { "ci", "recovery", "--out", output, "--affected", "Menu" };
        if (incident.Length > 0) args.AddRange(["--incident", $"744:42:1:{new string('a', 40)}:{incident}"]);
        var result = await PalCliProcessRunner.RunInProcessAsync(args, fixture.RepoDir);
        Assert.Equal(merge == "Unknown" ? 0 : 1, result.ExitCode);
        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")))!;
        Assert.Equal(merge == "Unknown" ? "preview" : "error", summary["status"]!.GetValue<string>());
        var preview = Assert.Single(summary["steps"]!.AsArray())!;
        Assert.Equal("preview", preview["mode"]!.GetValue<string>());
        var decision = preview["decision"]!;
        Assert.Equal(merge, decision["merge"]!.GetValue<string>());
        Assert.True(decision["requireL3"]!.GetValue<bool>());
        Assert.Equal(global, decision["globalL3"]!.GetValue<bool>());
        Assert.Equal("Menu", Assert.Single(decision["missingAdmission"]!.AsArray())!.GetValue<string>());
        Assert.Equal(fused ? new[] { "Menu" } : [], decision["fusedModules"]!.Deserialize<string[]>());
        Assert.Equal(incident.Length == 0 || incident.StartsWith("Shadow:") ? 0 : 1, decision["openIncidents"]!.AsArray().Count);
        Assert.False(File.Exists(Path.Combine(output, "ci-upload.sha256")));
    }
}

public sealed class CiFailureRepoFixture : IAsyncLifetime
{
    internal FakeRepoFixture Repo { get; } = new();
    internal string CommitSha { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        CommitSha = await Repo.InitializeVerificationRepositoryAsync();
        TestOrchestrationTests.WriteFakeSmartDotnet(Repo);
    }

    public Task DisposeAsync()
    {
        Repo.Dispose();
        return Task.CompletedTask;
    }
}

public sealed class CiFailureContractTests(CiFailureRepoFixture shared) : IClassFixture<CiFailureRepoFixture>
{
    [Theory]
    [InlineData("invalid-counter")]
    [InlineData("missing-counter")]
    [InlineData("duplicate-summary")]
    [InlineData("unrelated")]
    [InlineData("duplicate")]
    [InlineData("session")]
    [InlineData("parameter")]
    [InlineData("forged-link")]
    [InlineData("wrong-guid")]
    [InlineData("wrong-execution")]
    public async Task CiFailure_RefusesUnboundAdapterNotifications(string problem)
    {
        var env = shared.Repo.CreateMainJobEnv("dotnet", shared.CommitSha);
        await CiPolicyContractTests.FailedProjectAsync(shared.Repo, env, problem, tag: problem);
    }
}

public sealed class CiPrFailureShadowContractTests
{
    [Fact]
    public Task PrFailure_RequiresIndependentRowsAndBothNotificationLinksEvenWithFreshReceipts() =>
        CiPolicyContractTests.RunPrFailureShadowScenarioAsync();
}
