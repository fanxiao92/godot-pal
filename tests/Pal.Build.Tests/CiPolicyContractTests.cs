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

public sealed class CiGradedPlanAndTargetedProofTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static Type BuildType(string name) => typeof(Pal.Build.Arch.AffectedSelector).Assembly.GetType("Pal.Build." + name, throwOnError: true)!;

    [Fact]
    public async Task PrBatch_AdmittedL1BaseLedger_PassesGateAndBlocksPrSelfAdmission()
    {
        // 1. PR touching recovery-ledger.json in its own branch must never self-admit (baseCommit has no admission).
        using (var selfEdit = new FakeRepoFixture())
        {
            await selfEdit.InitializeVerificationRepositoryAsync();
            async Task<string> GitSelfAsync(params string[] args)
            {
                var r = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], selfEdit.RepoDir);
                Assert.True(r.ExitCode == 0, r.StdErr);
                return r.StdOut.Trim();
            }
            var baseTip = await GitSelfAsync("rev-parse", "HEAD");
            await GitSelfAsync("switch", "-c", "self-admit");
            var ledgerPath = Path.Combine(selfEdit.RepoDir, ".github/ci-governance/recovery-ledger.json");
            Directory.CreateDirectory(Path.GetDirectoryName(ledgerPath)!);
            File.WriteAllText(ledgerPath, JsonSerializer.Serialize(new
            {
                version = 1, cases = Array.Empty<object>(), latestMain = (object?)null,
                admissions = new[] { new { module = "GameplayInventory", reviewId = 0L, reviewPullRequest = 875, mergeCommit = new string('7', 40), run = new { commit = new string('7', 40), runId = 1L, attempt = 1 } } },
                candidateIndependentRuns = Array.Empty<object>(),
            }, WebJson));
            var invPath = Path.Combine(selfEdit.RepoDir, "tests/Pal.Gameplay.Inventory.UnitTests/Sample.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(invPath)!);
            File.AppendAllText(invPath, "\n// change\n");
            await GitSelfAsync("add", "--", ".github/ci-governance/recovery-ledger.json", "tests/Pal.Gameplay.Inventory.UnitTests/Sample.cs");
            await GitSelfAsync("commit", "-m", "try self admit");
            var head = await GitSelfAsync("rev-parse", "HEAD");
            await GitSelfAsync("switch", "main");
            await GitSelfAsync("merge", "--no-ff", "-m", "merge", "self-admit");
            var merge = await GitSelfAsync("rev-parse", "HEAD");

            var env = selfEdit.CreateMainJobEnv("preflight", merge);
            env["GITHUB_EVENT_NAME"] = "pull_request";
            env["GITHUB_REF"] = "refs/pull/42/merge";
            env["GITHUB_WORKFLOW_REF"] = "fixture/project/.github/workflows/ci.yml@refs/pull/42/merge";
            env["RUNNER_TEMP"] = selfEdit.RootDir;
            env["PAL_CI_CANCELLED"] = "false";
            File.WriteAllText(env["GITHUB_EVENT_PATH"]!, JsonSerializer.Serialize(new
            {
                action = "synchronize", number = 42, label = new { name = "ci:full" }, repository = new { full_name = "fixture/project" },
                pull_request = new { @base = new { sha = baseTip }, head = new { sha = head }, labels = Array.Empty<object>() },
            }));
            var preOut = selfEdit.CreateArtifactDir("self-admit-pre");
            var pre = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", preOut], selfEdit.RepoDir, env);
            Assert.True(pre.ExitCode == 0, pre.StdErr);
            var outputs = File.ReadAllLines(env["GITHUB_OUTPUT"]!).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            Assert.False(outputs.ContainsKey("ci_fast_path"));
            Assert.Equal("true", outputs["ci_run_prepare"]);
            Assert.Equal("true", outputs["ci_run_game"]);
        }

        // 2. When baseCommit already admits GameplayInventory, PR touching only inventory tests gets L1 + passes ci-gate,
        //    and labeled(ci:full) / unlabeled still escalate back to full L3.
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        async Task<string> GitAsync(params string[] args)
        {
            var r = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], fixture.RepoDir);
            Assert.True(r.ExitCode == 0, r.StdErr);
            return r.StdOut.Trim();
        }
        var baseLedger = Path.Combine(fixture.RepoDir, ".github/ci-governance/recovery-ledger.json");
        Directory.CreateDirectory(Path.GetDirectoryName(baseLedger)!);
        File.WriteAllText(baseLedger, JsonSerializer.Serialize(new
        {
            version = 1, cases = Array.Empty<object>(), latestMain = (object?)null,
            admissions = new[] { new { module = "GameplayInventory", reviewId = 0L, reviewPullRequest = 875, mergeCommit = new string('7', 40), run = new { commit = new string('7', 40), runId = 52785204898L, attempt = 1 } } },
            candidateIndependentRuns = Array.Empty<object>(),
        }, WebJson));
        await GitAsync("add", "--", ".github/ci-governance/recovery-ledger.json");
        await GitAsync("commit", "-m", "admit GameplayInventory on base");
        var admittedBase = await GitAsync("rev-parse", "HEAD");

        await GitAsync("switch", "-c", "feat/inv");
        var changedFile = Path.Combine(fixture.RepoDir, "tests/Pal.Gameplay.Inventory.UnitTests/Sample.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(changedFile)!);
        File.AppendAllText(changedFile, "\n// inventory test change\n");
        await GitAsync("add", "--", "tests/Pal.Gameplay.Inventory.UnitTests/Sample.cs");
        await GitAsync("commit", "-m", "inventory change");
        var prHead = await GitAsync("rev-parse", "HEAD");
        await GitAsync("switch", "main");
        await GitAsync("merge", "--no-ff", "-m", "pr merge", "feat/inv");
        var prMerge = await GitAsync("rev-parse", "HEAD");

        var envL1 = fixture.CreateMainJobEnv("preflight", prMerge);
        envL1["GITHUB_EVENT_NAME"] = "pull_request";
        envL1["GITHUB_REF"] = "refs/pull/42/merge";
        envL1["GITHUB_WORKFLOW_REF"] = "fixture/project/.github/workflows/ci.yml@refs/pull/42/merge";
        envL1["RUNNER_TEMP"] = fixture.RootDir;
        envL1["PAL_CI_CANCELLED"] = "false";
        File.WriteAllText(envL1["GITHUB_EVENT_PATH"]!, JsonSerializer.Serialize(new
        {
            action = "synchronize", number = 42, label = new { name = "ci:full" }, repository = new { full_name = "fixture/project" },
            pull_request = new { @base = new { sha = admittedBase }, head = new { sha = prHead }, labels = Array.Empty<object>() },
        }));
        var preOutL1 = fixture.CreateArtifactDir("l1-pre");
        var preL1 = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", preOutL1], fixture.RepoDir, envL1);
        Assert.True(preL1.ExitCode == 0, preL1.StdErr);
        var preOutputs = File.ReadAllLines(envL1["GITHUB_OUTPUT"]!).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal("l1", preOutputs["ci_fast_path"]);
        Assert.Equal("true", preOutputs["ci_run_dotnet"]);
        Assert.Equal("false", preOutputs["ci_run_prepare"]);
        Assert.Equal("false", preOutputs["ci_run_game"]);

        // Materialize preflight + targeted L1 dotnet artifacts and verify ci-gate passes with prepare & game skipped.
        var download = Path.Combine(fixture.RootDir, "l1-download");
        var preDir = Path.Combine(download, "ci-preflight-123-2");
        Directory.CreateDirectory(preDir);
        var preSummaryPath = Path.Combine(preDir, "run-summary.json");
        File.Copy(Path.Combine(preOutL1, "public", "run-summary.json"), preSummaryPath);
        var preSummaryJson = JsonNode.Parse(File.ReadAllText(preSummaryPath))!;
        var dotnetZip = CiTrustedL1L2AdmissionTests.BuildTargetedL1DotnetZip(preSummaryJson, prMerge, omitInventoryUnit: false);
        var dotnetDir = Path.Combine(download, "ci-dotnet-123-2");
        Directory.CreateDirectory(dotnetDir);
        using (var zipMs = new MemoryStream(dotnetZip))
        using (var archive = new System.IO.Compression.ZipArchive(zipMs, System.IO.Compression.ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                var dest = Path.Combine(dotnetDir, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var src = entry.Open();
                using var dst = File.Create(dest);
                src.CopyTo(dst);
            }
        }
        var dotnetSummaryBytes = File.ReadAllBytes(Path.Combine(dotnetDir, "run-summary.json"));
        var dotnetSummaryJson = JsonNode.Parse(dotnetSummaryBytes)!;
        var dotnetRunId = dotnetSummaryJson["verification"]!["runId"]!.GetValue<string>();
        var dotnetDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(dotnetSummaryBytes));

        envL1["GITHUB_JOB"] = "ci-gate";
        envL1["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, "l1-gate.outputs");
        envL1["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, "l1-gate.md");
        envL1["PAL_CI_NEEDS"] = JsonSerializer.Serialize(new
        {
            preflight = new { result = "success", outputs = preOutputs },
            dotnet = new { result = "success", outputs = new { ci_run_id = dotnetRunId, ci_summary_sha256 = dotnetDigest } },
            prepare = new { result = "skipped" },
            game = new { result = "skipped" },
        });
        var gateOut = fixture.CreateArtifactDir("l1-gate");
        var gateRes = await PalCliProcessRunner.RunInProcessAsync(["ci", "gate", "--from", download, "--out", gateOut], fixture.RepoDir, envL1);
        Assert.True(gateRes.ExitCode == 0, gateRes.StdErr);
        var gateText = File.ReadAllText(Path.Combine(gateOut, "run-summary.json"));
        Assert.Contains("prepare: exempt", gateText);
        Assert.Contains("game: exempt", gateText);

        // Escalation via ci:full or unlabeled must override base admission back to L3.
        foreach (var escalateAction in new[] { "labeled", "unlabeled" })
        {
            var escEnv = fixture.CreateMainJobEnv("preflight", prMerge);
            escEnv["GITHUB_EVENT_NAME"] = "pull_request";
            escEnv["GITHUB_REF"] = "refs/pull/42/merge";
            escEnv["GITHUB_WORKFLOW_REF"] = "fixture/project/.github/workflows/ci.yml@refs/pull/42/merge";
            escEnv["RUNNER_TEMP"] = fixture.RootDir;
            escEnv["PAL_CI_CANCELLED"] = "false";
            escEnv["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, $"l1-esc-{escalateAction}.outputs");
            escEnv["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, $"l1-esc-{escalateAction}.md");
            File.WriteAllText(escEnv["GITHUB_EVENT_PATH"]!, JsonSerializer.Serialize(new
            {
                action = escalateAction, number = 42, label = new { name = "ci:full" }, repository = new { full_name = "fixture/project" },
                pull_request = new { @base = new { sha = admittedBase }, head = new { sha = prHead }, labels = Array.Empty<object>() },
            }));
            var escOut = fixture.CreateArtifactDir("l1-esc-" + escalateAction);
            var escRes = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", escOut], fixture.RepoDir, escEnv);
            Assert.True(escRes.ExitCode == 0, escRes.StdErr);
            var escOutputs = File.ReadAllLines(escEnv["GITHUB_OUTPUT"]!).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            Assert.False(escOutputs.ContainsKey("ci_fast_path"));
            Assert.Equal("true", escOutputs["ci_run_prepare"]);
            Assert.Equal("true", escOutputs["ci_run_game"]);
        }
    }

    [Fact]
    public void TargetedGameSet_ExpandFilterAndForCiJob_ProjectL2MenuAndBattleAccurately()
    {
        var executorType = BuildType("Testing.VerificationExecutor");
        var expand = executorType.GetMethod("ExpandGameCheckFilter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        var menuSmoke = ((string[] Categories, string? Filter))expand.Invoke(null, ["game:Menu|Smoke"])!;
        Assert.Empty(menuSmoke.Categories);
        Assert.NotNull(menuSmoke.Filter);
        Assert.DoesNotContain("TestCategory=Menu", menuSmoke.Filter);
        Assert.Contains("FullyQualifiedName~Pal.Game.Tests.WorldMenuAndConfirmTests.", menuSmoke.Filter);
        Assert.Contains("FullyQualifiedName~Pal.Game.Tests.TitleDefaultLaunchAndResetTests.", menuSmoke.Filter);
        Assert.Contains("FullyQualifiedName~Pal.Game.Tests.Mobile.MobileDirectTouchUiTests.", menuSmoke.Filter);

        var catUnion = ((string[] Categories, string? Filter))expand.Invoke(null, ["game:Category_Rendering|Smoke"])!;
        Assert.Empty(catUnion.Categories);
        Assert.Contains("TestCategory=Rendering", catUnion.Filter);
        Assert.Contains("FullyQualifiedName~Pal.Game.Tests.TitleDefaultLaunchAndResetTests.", catUnion.Filter);

        var planType = BuildType("Testing.VerificationPlan");
        var fromSelection = planType.GetMethod("FromSelection", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!;
        var forCiJob = planType.GetMethod("ForCiJob", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var shadowCandidateType = BuildType("Testing.ShadowCandidate");
        var fromFullPlan = shadowCandidateType.GetMethod("FromFullPlan", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var optionsType = BuildType("Testing.VerificationOptions");
        var options = Activator.CreateInstance(optionsType, true, null, false, null)!;

        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var trustedGit = new Pal.Build.Arch.GitComparison("pull_request", new string('a', 40), new string('a', 40), new string('b', 40), new string('c', 40), []);
        var selections = Pal.Build.Arch.AffectedSelector.ResolveSelections(
            repoRoot,
            [
                (["src/Pal.Game/Scripts/UI/PalMenuView.cs"], false),
                (["src/Pal.Game/Scripts/Battle/PalBattleHudRenderer.cs"], false),
                (["tests/Pal.Gameplay.Inventory.UnitTests/ContainerIdTests.cs"], false),
            ],
            trustedGit);

        var menuFull = fromSelection.Invoke(null, [trustedGit.MergeBase, selections[0], options])!;
        var menuCandidate = fromFullPlan.Invoke(null, [menuFull])!;
        var menuPlan = shadowCandidateType.GetProperty("Plan")!.GetValue(menuCandidate)!;
        Assert.Equal("L2", (string)planType.GetProperty("Level")!.GetValue(menuPlan)!);
        // Pal.Prepare.Tests references Pal.Game.csproj statically, so Pal.Game changes retain prepare.
        Assert.NotNull(forCiJob.Invoke(null, ["prepare", menuPlan, null]));
        var menuGameScope = forCiJob.Invoke(null, ["game", menuPlan, null])!;
        var menuGameReq = (string[])planType.GetProperty("Required")!.GetValue(menuGameScope)!;
        Assert.Equal(["resource-lint", "game:Category_Smoke|Menu|Smoke"], menuGameReq);

        var battleFull = fromSelection.Invoke(null, [trustedGit.MergeBase, selections[1], options])!;
        var battleCandidate = fromFullPlan.Invoke(null, [battleFull])!;
        var battlePlan = shadowCandidateType.GetProperty("Plan")!.GetValue(battleCandidate)!;
        Assert.Equal("L2", (string)planType.GetProperty("Level")!.GetValue(battlePlan)!);
        Assert.NotNull(forCiJob.Invoke(null, ["prepare", battlePlan, null]));
        var battleGameScope = forCiJob.Invoke(null, ["game", battlePlan, null])!;
        var battleGameReq = (string[])planType.GetProperty("Required")!.GetValue(battleGameScope)!;
        Assert.Equal(["resource-lint", "game:Battle|Category_Smoke|Smoke"], battleGameReq);

        var invFull = fromSelection.Invoke(null, [trustedGit.MergeBase, selections[2], options])!;
        var invCandidate = fromFullPlan.Invoke(null, [invFull])!;
        var invPlan = shadowCandidateType.GetProperty("Plan")!.GetValue(invCandidate)!;
        Assert.Equal("L1", (string)planType.GetProperty("Level")!.GetValue(invPlan)!);
        Assert.Null(forCiJob.Invoke(null, ["prepare", invPlan, null]));
        Assert.Null(forCiJob.Invoke(null, ["game", invPlan, null]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TargetedL2Menu_PerSetCollectionProof_AcceptsFullUnionAndRejectsMissingMenuSuite(bool omitMenuOnlyClass)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        async Task<string> GitAsync(params string[] args)
        {
            var r = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], fixture.RepoDir);
            Assert.True(r.ExitCode == 0, r.StdErr);
            return r.StdOut.Trim();
        }

        // Seed base main commit admitting Menu so PR touching MenuFrameInputLatch plans L2 (skip prepare, run game:Menu|Smoke).
        var baseLedger = Path.Combine(fixture.RepoDir, ".github/ci-governance/recovery-ledger.json");
        Directory.CreateDirectory(Path.GetDirectoryName(baseLedger)!);
        File.WriteAllText(baseLedger, JsonSerializer.Serialize(new
        {
            version = 1, cases = Array.Empty<object>(), latestMain = (object?)null,
            admissions = new[] { new { module = "Menu", reviewId = 0L, reviewPullRequest = 875, mergeCommit = new string('7', 40), run = new { commit = new string('7', 40), runId = 52785204898L, attempt = 1 } } },
            candidateIndependentRuns = Array.Empty<object>(),
        }, WebJson));
        await GitAsync("add", "--", ".github/ci-governance/recovery-ledger.json");
        await GitAsync("commit", "-m", "admit Menu on base");
        var admittedBase = await GitAsync("rev-parse", "HEAD");

        await GitAsync("switch", "-c", "feat/menu-l2");
        const string changedRel = "src/Pal.Game/Scripts/UI/PalMenuView.cs";
        var changedFull = Path.Combine(fixture.RepoDir, changedRel);
        Directory.CreateDirectory(Path.GetDirectoryName(changedFull)!);
        File.AppendAllText(changedFull, "\n// L2 menu change\n");
        await GitAsync("add", "--", changedRel);
        await GitAsync("commit", "-m", "menu change");
        var prHead = await GitAsync("rev-parse", "HEAD");
        await GitAsync("switch", "main");
        await GitAsync("merge", "--no-ff", "-m", "pr merge", "feat/menu-l2");
        var prMerge = await GitAsync("rev-parse", "HEAD");

        var env = fixture.CreateMainJobEnv("preflight", prMerge);
        env["GITHUB_EVENT_NAME"] = "pull_request";
        env["GITHUB_REF"] = "refs/pull/42/merge";
        env["GITHUB_WORKFLOW_REF"] = "fixture/project/.github/workflows/ci.yml@refs/pull/42/merge";
        env["RUNNER_TEMP"] = fixture.RootDir;
        env["PAL_CI_CANCELLED"] = "false";
        File.WriteAllText(env["GITHUB_EVENT_PATH"]!, JsonSerializer.Serialize(new
        {
            action = "synchronize", number = 42, label = new { name = "ci:full" }, repository = new { full_name = "fixture/project" },
            pull_request = new { @base = new { sha = admittedBase }, head = new { sha = prHead }, labels = Array.Empty<object>() },
        }));
        var preOut = fixture.CreateArtifactDir("l2-pre");
        var pre = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", preOut], fixture.RepoDir, env);
        Assert.True(pre.ExitCode == 0, pre.StdErr);
        var preOutputs = File.ReadAllLines(env["GITHUB_OUTPUT"]!).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal("l2", preOutputs["ci_fast_path"]);
        Assert.Equal("true", preOutputs["ci_run_dotnet"]);
        Assert.Equal("true", preOutputs["ci_run_prepare"]);
        Assert.Equal("true", preOutputs["ci_run_game"]);

        // Build targeted L2 dotnet (core-unit, analyzers-unit, build-unit) + targeted game (game:Menu|Smoke).
        var download = Path.Combine(fixture.RootDir, "l2-download");
        var preDir = Path.Combine(download, "ci-preflight-123-2");
        Directory.CreateDirectory(preDir);
        File.Copy(Path.Combine(preOut, "public", "run-summary.json"), Path.Combine(preDir, "run-summary.json"));
        var preJson = JsonNode.Parse(File.ReadAllText(Path.Combine(preDir, "run-summary.json")))!;

        var setsType = BuildType("Testing.GameRegressionSets");
        var expandSets = setsType.GetMethod("Expand", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var declaredCats = setsType.GetMethod("DeclaredCategories", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var unionSelection = expandSets.Invoke(null, [new[] { "Menu", "Smoke" }])!;
        var unionClasses = (string[])unionSelection.GetType().GetProperty("GameClasses")!.GetValue(unionSelection)!;
        var allGameRows = unionClasses.Select(cls =>
        {
            var cats = ((string[]?)declaredCats.Invoke(null, [fixture.RepoDir, cls]) ?? ["Smoke"]).Order(StringComparer.Ordinal).ToArray();
            return (ClassName: cls, Categories: cats);
        }).ToArray();

        static string Sha256(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)));
        static Guid XunitFactId(string asm, string type, string method)
        {
            var id = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{asm}\0{type}\0{method}\0")));
            return new(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.Unicode.GetBytes("executor://xunit/VsTestRunner3/netcore/" + id)).AsSpan(0, 16));
        }
        System.Xml.Linq.XNamespace trxNs = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        const string factClass = "Pal.Fixture.Tests.UnitTests";

        (string Check, string Asm)[] allProjects =
        [
            ("core-unit", "Pal.Core.UnitTests"), ("gas-unit", "Pal.Gameplay.GAS.UnitTests"),
            ("inventory-unit", "Pal.Gameplay.Inventory.UnitTests"), ("interaction-unit", "Pal.Gameplay.Interaction.UnitTests"),
            ("narrative-unit", "Pal.Gameplay.Narrative.UnitTests"), ("tabledata-unit", "Pal.Gameplay.TableData.UnitTests"),
            ("rpg-unit", "Pal.Rpg.Tests"), ("analyzers-unit", "Pal.Analyzers.Tests"), ("build-unit", "Pal.Build.Tests"),
            ("extract-unit", "Pal.Extract.UnitTests"), ("solver-unit", "Pal.BattleSolver.UnitTests"),
            ("extract-integration", "Pal.Extract.IntegrationTests"), ("solver-integration", "Pal.BattleSolver.IntegrationTests"),
            ("prepare", "Pal.Prepare.Tests"), ("game:*", "Pal.Game.Tests"),
        ];
        var declarations = JsonSerializer.SerializeToNode(allProjects.Select(p => new
        {
            check = p.Check,
            assemblySha256 = Sha256("asm:" + p.Asm),
            unresolved = 0,
            rows = p.Check == "game:*"
                ? allGameRows.Select(g => (object)new { type = g.ClassName, method = "Plain", parameterized = false, categories = g.Categories, adapterId = (Guid?)null }).ToArray()
                : [new { type = factClass, method = "Check", parameterized = false, categories = Array.Empty<string>(), adapterId = (Guid?)XunitFactId(p.Asm, factClass, "Check") }],
        }))!;

        // 1) Targeted L2 dotnet job: Preflight + solution-build + core-unit, analyzers-unit, build-unit
        var dotnetDir = Path.Combine(download, "ci-dotnet-123-2");
        Directory.CreateDirectory(Path.Combine(dotnetDir, "trx"));
        var dotnetGuid = Guid.NewGuid();
        var dotnetSummary = preJson.DeepClone();
        dotnetSummary["command"] = "ci dotnet";
        dotnetSummary["verification"]!.AsObject().Remove("shadowPlan");
        dotnetSummary["verification"]!["runId"] = dotnetGuid;
        dotnetSummary["verification"]!["declaredRows"] = declarations;
        dotnetSummary["verification"]!["plan"]!["scope"] = "ci dotnet";
        dotnetSummary["verification"]!["plan"]!["options"]!["coverage"] = true;
        dotnetSummary["steps"]![0]!["ciBinding"]!["job"] = "dotnet";
        dotnetSummary["steps"]![0]!["ciBinding"]!["runId"] = dotnetGuid;
        var dnExec = dotnetSummary["verification"]!["executed"]!.AsArray();
        dnExec.Add(JsonSerializer.SerializeToNode(new
        {
            id = "solution-build", durationSec = 1, status = "passed", exitCode = (int?)0,
            processes = Array.Empty<object>(), trx = (string?)null, trxSha256 = (string?)null,
            cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
        }));
        var dnTrxFiles = dotnetSummary["trxFiles"]!.AsArray();
        var dnSteps = dotnetSummary["steps"]!.AsArray();
        var dnTotal = 0;
        foreach (var (chk, asm) in new[] { ("core-unit", "Pal.Core.UnitTests"), ("analyzers-unit", "Pal.Analyzers.Tests"), ("build-unit", "Pal.Build.Tests") })
        {
            var testRunId = Guid.NewGuid();
            var tid = XunitFactId(asm, factClass, "Check");
            var eid = Guid.NewGuid();
            var doc = new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement(trxNs + "TestRun",
                new System.Xml.Linq.XAttribute("id", testRunId),
                new System.Xml.Linq.XElement(trxNs + "Times", new System.Xml.Linq.XAttribute("start", "2026-12-31T10:00:00.0000000+00:00"), new System.Xml.Linq.XAttribute("finish", "2026-12-31T10:00:01.0000000+00:00")),
                new System.Xml.Linq.XElement(trxNs + "TestDefinitions", new System.Xml.Linq.XElement(trxNs + "UnitTest",
                    new System.Xml.Linq.XAttribute("name", "Check"), new System.Xml.Linq.XAttribute("id", tid),
                    new System.Xml.Linq.XElement(trxNs + "Execution", new System.Xml.Linq.XAttribute("id", eid)),
                    new System.Xml.Linq.XElement(trxNs + "TestMethod", new System.Xml.Linq.XAttribute("codeBase", asm + ".dll"), new System.Xml.Linq.XAttribute("className", factClass), new System.Xml.Linq.XAttribute("name", "Check")))),
                new System.Xml.Linq.XElement(trxNs + "Results", new System.Xml.Linq.XElement(trxNs + "UnitTestResult",
                    new System.Xml.Linq.XAttribute("executionId", eid), new System.Xml.Linq.XAttribute("testId", tid),
                    new System.Xml.Linq.XAttribute("testName", $"{factClass}.Check"), new System.Xml.Linq.XAttribute("outcome", "Passed"), new System.Xml.Linq.XAttribute("duration", "00:00:00.1000000"))),
                new System.Xml.Linq.XElement(trxNs + "TestEntries", new System.Xml.Linq.XElement(trxNs + "TestEntry", new System.Xml.Linq.XAttribute("testId", tid), new System.Xml.Linq.XAttribute("executionId", eid))),
                new System.Xml.Linq.XElement(trxNs + "ResultSummary", new System.Xml.Linq.XAttribute("outcome", "Completed"),
                    new System.Xml.Linq.XElement(trxNs + "Counters", new System.Xml.Linq.XAttribute("total", 1), new System.Xml.Linq.XAttribute("executed", 1), new System.Xml.Linq.XAttribute("passed", 1), new System.Xml.Linq.XAttribute("failed", 0), new System.Xml.Linq.XAttribute("notExecuted", 0)))));
            var trxPath = Path.Combine(dotnetDir, "trx", asm + ".trx");
            doc.Save(trxPath);
            var trxDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(trxPath)));
            dnTrxFiles.Add($"trx/{asm}.trx");
            dnTotal++;
            dnSteps.Add(JsonSerializer.SerializeToNode(new { name = asm, durationSec = 1, total = 1, passed = 1, failed = 0, skipped = 0 }));
            dnExec.Add(JsonSerializer.SerializeToNode(new
            {
                id = chk, status = "passed", durationSec = 1, exitCode = 0,
                trx = $"trx/{asm}.trx", trxSha256 = trxDigest, originalTrxSha256 = Sha256("orig:" + chk),
                processes = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
                cases = new[] { new { name = $"{factClass}.Check", outcome = "Passed", durationSec = 0.1, testId = tid.ToString(), executionId = eid.ToString() } },
                rowEvidence = new
                {
                    runId = dotnetGuid, testedCommit = prMerge, stepId = chk, testRunId = testRunId.ToString(),
                    originalTrxSha256 = Sha256("orig:" + chk), trxSha256 = trxDigest,
                    completedFailure = false, linkedFactFailures = false, blameCompleted = false,
                    results = new[] { new { testId = tid.ToString(), executionId = eid.ToString(), className = factClass, methodName = "Check", methodNameSha256 = Sha256("Check"), assertion = false, categories = (string[]?)null } },
                },
            }));
        }
        dotnetSummary["verification"]!["plan"]!["required"] = JsonSerializer.SerializeToNode(dnExec.Select(s => s!["id"]!.GetValue<string>()));
        dotnetSummary["counts"] = JsonSerializer.SerializeToNode(new { total = dnTotal, passed = dnTotal, failed = 0, skipped = 0 });
        var dnBytes = System.Text.Encoding.UTF8.GetBytes(dotnetSummary.ToJsonString());
        File.WriteAllBytes(Path.Combine(dotnetDir, "run-summary.json"), dnBytes);
        var dnDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(dnBytes));

        // 2) Prepare job (required because Pal.Prepare.Tests references Pal.Game.csproj)
        var prepareDir = Path.Combine(download, "ci-prepare-123-2");
        Directory.CreateDirectory(Path.Combine(prepareDir, "trx"));
        var prepareGuid = Guid.NewGuid();
        var prepareSummary = preJson.DeepClone();
        prepareSummary["command"] = "ci prepare";
        prepareSummary["verification"]!.AsObject().Remove("shadowPlan");
        prepareSummary["verification"]!["runId"] = prepareGuid;
        prepareSummary["verification"]!["plan"]!["scope"] = "ci prepare";
        prepareSummary["verification"]!["plan"]!["options"]!["coverage"] = false;
        prepareSummary["steps"]![0]!["ciBinding"]!["job"] = "prepare";
        prepareSummary["steps"]![0]!["ciBinding"]!["runId"] = prepareGuid;
        var pExec = prepareSummary["verification"]!["executed"]!.AsArray();
        pExec.Clear();
        pExec.Add(JsonSerializer.SerializeToNode(new
        {
            id = "resource-lint", durationSec = 1, status = "passed", exitCode = (int?)0,
            processes = Array.Empty<object>(), trx = (string?)null, trxSha256 = (string?)null,
            cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
        }));
        var prepRunId = Guid.NewGuid();
        var prepTid = XunitFactId("Pal.Prepare.Tests", factClass, "Check");
        var prepEid = Guid.NewGuid();
        var prepTrx = new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement(trxNs + "TestRun",
            new System.Xml.Linq.XAttribute("id", prepRunId),
            new System.Xml.Linq.XElement(trxNs + "Times", new System.Xml.Linq.XAttribute("start", "2026-12-31T10:00:00.0000000+00:00"), new System.Xml.Linq.XAttribute("finish", "2026-12-31T10:00:01.0000000+00:00")),
            new System.Xml.Linq.XElement(trxNs + "TestDefinitions", new System.Xml.Linq.XElement(trxNs + "UnitTest",
                new System.Xml.Linq.XAttribute("name", "Check"), new System.Xml.Linq.XAttribute("id", prepTid),
                new System.Xml.Linq.XElement(trxNs + "Execution", new System.Xml.Linq.XAttribute("id", prepEid)),
                new System.Xml.Linq.XElement(trxNs + "TestMethod", new System.Xml.Linq.XAttribute("codeBase", "Pal.Prepare.Tests.dll"), new System.Xml.Linq.XAttribute("className", factClass), new System.Xml.Linq.XAttribute("name", "Check")))),
            new System.Xml.Linq.XElement(trxNs + "Results", new System.Xml.Linq.XElement(trxNs + "UnitTestResult",
                new System.Xml.Linq.XAttribute("executionId", prepEid), new System.Xml.Linq.XAttribute("testId", prepTid),
                new System.Xml.Linq.XAttribute("testName", $"{factClass}.Check"), new System.Xml.Linq.XAttribute("outcome", "Passed"), new System.Xml.Linq.XAttribute("duration", "00:00:00.1000000"))),
            new System.Xml.Linq.XElement(trxNs + "TestEntries", new System.Xml.Linq.XElement(trxNs + "TestEntry", new System.Xml.Linq.XAttribute("testId", prepTid), new System.Xml.Linq.XAttribute("executionId", prepEid))),
            new System.Xml.Linq.XElement(trxNs + "ResultSummary", new System.Xml.Linq.XAttribute("outcome", "Completed"),
                new System.Xml.Linq.XElement(trxNs + "Counters", new System.Xml.Linq.XAttribute("total", 1), new System.Xml.Linq.XAttribute("executed", 1), new System.Xml.Linq.XAttribute("passed", 1), new System.Xml.Linq.XAttribute("failed", 0), new System.Xml.Linq.XAttribute("notExecuted", 0)))));
        var prepTrxPath = Path.Combine(prepareDir, "trx", "Pal.Prepare.Tests.trx");
        prepTrx.Save(prepTrxPath);
        var prepTrxDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(prepTrxPath)));
        prepareSummary["trxFiles"] = new JsonArray("trx/Pal.Prepare.Tests.trx");
        var pSteps = prepareSummary["steps"]!.AsArray();
        pSteps.Add(JsonSerializer.SerializeToNode(new { name = "Build: resource lint", durationSec = 1 }));
        pSteps.Add(JsonSerializer.SerializeToNode(new { name = "Pal.Prepare.Tests", durationSec = 1, total = 1, passed = 1, failed = 0, skipped = 0 }));
        pExec.Add(JsonSerializer.SerializeToNode(new
        {
            id = "prepare", status = "passed", durationSec = 1, exitCode = 0,
            trx = "trx/Pal.Prepare.Tests.trx", trxSha256 = prepTrxDigest, originalTrxSha256 = Sha256("orig:prepare"),
            processes = new[] { new { phase = "godot-import:src/Pal.Game", exitCode = 0 }, new { phase = "godot-import:tests/Pal.Game.Tests", exitCode = 0 } },
            error = (string?)null, failedPhase = (string?)null,
            cases = new[] { new { name = $"{factClass}.Check", outcome = "Passed", durationSec = 0.1, testId = prepTid.ToString(), executionId = prepEid.ToString() } },
            rowEvidence = new
            {
                runId = prepareGuid, testedCommit = prMerge, stepId = "prepare", testRunId = prepRunId.ToString(),
                originalTrxSha256 = Sha256("orig:prepare"), trxSha256 = prepTrxDigest,
                completedFailure = false, linkedFactFailures = false, blameCompleted = false,
                results = new[] { new { testId = prepTid.ToString(), executionId = prepEid.ToString(), className = factClass, methodName = "Check", methodNameSha256 = Sha256("Check"), assertion = false, categories = (string[]?)null } },
            },
        }));
        prepareSummary["verification"]!["plan"]!["required"] = new JsonArray("resource-lint", "prepare");
        prepareSummary["counts"] = JsonSerializer.SerializeToNode(new { total = 1, passed = 1, failed = 0, skipped = 0 });
        var pBytes = System.Text.Encoding.UTF8.GetBytes(prepareSummary.ToJsonString());
        File.WriteAllBytes(Path.Combine(prepareDir, "run-summary.json"), pBytes);
        var pDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pBytes));

        // 3) Targeted L2 game job: resource-lint + game:Category_Smoke|Menu|Smoke
        var gameDir = Path.Combine(download, "ci-game-123-2");
        Directory.CreateDirectory(Path.Combine(gameDir, "trx"));
        var gameGuid = Guid.NewGuid();
        var gameSummary = preJson.DeepClone();
        gameSummary["command"] = "ci game";
        gameSummary["verification"]!.AsObject().Remove("shadowPlan");
        gameSummary["verification"]!["runId"] = gameGuid;
        gameSummary["verification"]!["plan"]!["scope"] = "ci game";
        gameSummary["verification"]!["plan"]!["options"]!["coverage"] = false;
        gameSummary["steps"]![0]!["ciBinding"]!["job"] = "game";
        gameSummary["steps"]![0]!["ciBinding"]!["runId"] = gameGuid;
        var gExec = gameSummary["verification"]!["executed"]!.AsArray();
        gExec.Clear();
        gExec.Add(JsonSerializer.SerializeToNode(new
        {
            id = "resource-lint", durationSec = 1, status = "passed", exitCode = (int?)0,
            processes = Array.Empty<object>(), trx = (string?)null, trxSha256 = (string?)null,
            cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
        }));
        var emittedRows = omitMenuOnlyClass
            ? allGameRows.Where(g => g.ClassName != "Pal.Game.Tests.DesktopSettingsAndAudioMenuTests").ToArray()
            : allGameRows;
        var gameTestRunId = Guid.NewGuid();
        var defs = new System.Xml.Linq.XElement(trxNs + "TestDefinitions");
        var results = new System.Xml.Linq.XElement(trxNs + "Results");
        var entries = new System.Xml.Linq.XElement(trxNs + "TestEntries");
        var caseArr = new JsonArray();
        var revArr = new JsonArray();
        foreach (var (cls, cats) in emittedRows)
        {
            var tid = Guid.NewGuid();
            var eid = Guid.NewGuid();
            defs.Add(new System.Xml.Linq.XElement(trxNs + "UnitTest",
                new System.Xml.Linq.XAttribute("name", "Plain"), new System.Xml.Linq.XAttribute("id", tid),
                new System.Xml.Linq.XElement(trxNs + "Execution", new System.Xml.Linq.XAttribute("id", eid)),
                new System.Xml.Linq.XElement(trxNs + "TestMethod", new System.Xml.Linq.XAttribute("codeBase", "Pal.Game.Tests.dll"), new System.Xml.Linq.XAttribute("className", cls), new System.Xml.Linq.XAttribute("name", "Plain"))));
            results.Add(new System.Xml.Linq.XElement(trxNs + "UnitTestResult",
                new System.Xml.Linq.XAttribute("executionId", eid), new System.Xml.Linq.XAttribute("testId", tid),
                new System.Xml.Linq.XAttribute("testName", $"{cls}.Plain"), new System.Xml.Linq.XAttribute("outcome", "Passed"), new System.Xml.Linq.XAttribute("duration", "00:00:00.2000000")));
            entries.Add(new System.Xml.Linq.XElement(trxNs + "TestEntry", new System.Xml.Linq.XAttribute("testId", tid), new System.Xml.Linq.XAttribute("executionId", eid)));
            caseArr.Add(new JsonObject { ["name"] = $"{cls}.Plain", ["outcome"] = "Passed", ["durationSec"] = 0.2, ["testId"] = tid.ToString(), ["executionId"] = eid.ToString() });
            revArr.Add(new JsonObject { ["testId"] = tid.ToString(), ["executionId"] = eid.ToString(), ["className"] = cls, ["methodName"] = "Plain", ["methodNameSha256"] = Sha256("Plain"), ["assertion"] = false, ["categories"] = new JsonArray(cats.Select(c => JsonValue.Create(c)).ToArray()) });
        }
        var gameTrxDoc = new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement(trxNs + "TestRun",
            new System.Xml.Linq.XAttribute("id", gameTestRunId),
            new System.Xml.Linq.XElement(trxNs + "Times", new System.Xml.Linq.XAttribute("start", "2026-12-31T10:00:00.0000000+00:00"), new System.Xml.Linq.XAttribute("finish", "2026-12-31T10:00:02.0000000+00:00")),
            defs, results, entries,
            new System.Xml.Linq.XElement(trxNs + "ResultSummary", new System.Xml.Linq.XAttribute("outcome", "Completed"),
                new System.Xml.Linq.XElement(trxNs + "Counters", new System.Xml.Linq.XAttribute("total", emittedRows.Length), new System.Xml.Linq.XAttribute("executed", emittedRows.Length), new System.Xml.Linq.XAttribute("passed", emittedRows.Length), new System.Xml.Linq.XAttribute("failed", 0), new System.Xml.Linq.XAttribute("notExecuted", 0)))));
        var gameTrxPath = Path.Combine(gameDir, "trx", "Pal.Game.Tests.trx");
        gameTrxDoc.Save(gameTrxPath);
        var gameTrxDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(gameTrxPath)));
        gameSummary["trxFiles"] = new JsonArray("trx/Pal.Game.Tests.trx");
        var gSteps = gameSummary["steps"]!.AsArray();
        gSteps.Add(JsonSerializer.SerializeToNode(new { name = "Build: resource lint", durationSec = 1 }));
        gSteps.Add(JsonSerializer.SerializeToNode(new { name = "Pal.Game.Tests", durationSec = 2, total = emittedRows.Length, passed = emittedRows.Length, failed = 0, skipped = 0 }));
        gExec.Add(JsonSerializer.SerializeToNode(new
        {
            id = "game:Category_Smoke|Menu|Smoke", status = "passed", durationSec = 2, exitCode = 0,
            trx = "trx/Pal.Game.Tests.trx", trxSha256 = gameTrxDigest, originalTrxSha256 = Sha256("orig:game"),
            processes = new[] { new { phase = "godot-import:src/Pal.Game", exitCode = 0 }, new { phase = "godot-import:tests/Pal.Game.Tests", exitCode = 0 } },
            error = (string?)null, failedPhase = (string?)null, cases = caseArr,
            rowEvidence = new
            {
                runId = gameGuid, testedCommit = prMerge, stepId = "game:Category_Smoke|Menu|Smoke", testRunId = gameTestRunId.ToString(),
                originalTrxSha256 = Sha256("orig:game"), trxSha256 = gameTrxDigest,
                completedFailure = false, linkedFactFailures = false, blameCompleted = false, results = revArr,
            },
        }));
        gameSummary["verification"]!["plan"]!["required"] = new JsonArray("resource-lint", "game:Category_Smoke|Menu|Smoke");
        gameSummary["counts"] = JsonSerializer.SerializeToNode(new { total = emittedRows.Length, passed = emittedRows.Length, failed = 0, skipped = 0 });
        var gBytes = System.Text.Encoding.UTF8.GetBytes(gameSummary.ToJsonString());
        File.WriteAllBytes(Path.Combine(gameDir, "run-summary.json"), gBytes);
        var gDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(gBytes));

        env["GITHUB_JOB"] = "ci-gate";
        env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, "l2-gate.outputs");
        env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, "l2-gate.md");
        env["PAL_CI_NEEDS"] = JsonSerializer.Serialize(new
        {
            preflight = new { result = "success", outputs = preOutputs },
            dotnet = new { result = "success", outputs = new { ci_run_id = dotnetGuid.ToString("D"), ci_summary_sha256 = dnDigest } },
            prepare = new { result = "success", outputs = new { ci_run_id = prepareGuid.ToString("D"), ci_summary_sha256 = pDigest } },
            game = new { result = "success", outputs = new { ci_run_id = gameGuid.ToString("D"), ci_summary_sha256 = gDigest } },
        });
        var gateOut = fixture.CreateArtifactDir("l2-gate");
        var gateRes = await PalCliProcessRunner.RunInProcessAsync(["ci", "gate", "--from", download, "--out", gateOut], fixture.RepoDir, env);
        var gateText = File.ReadAllText(Path.Combine(gateOut, "run-summary.json"));
        if (!omitMenuOnlyClass)
        {
            Assert.True(gateRes.ExitCode == 0, $"Expected L2 gate pass, stderr: {gateRes.StdErr}, summary: {gateText}");
            Assert.Contains("game:Category_Smoke|Menu|Smoke", gateText);
        }
        else
        {
            Assert.Equal(1, gateRes.ExitCode);
            Assert.Contains("MissingRow", gateText);
        }
    }
}
