using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Pal.Build.Arch;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

// Read-only synthetic checkouts and preflight receipts shared across trusted-verify scenarios.
public sealed class CiTrustedVerifyRepoFixture : IAsyncLifetime
{
    internal const string Repository = "fixture/project";
    internal const long TargetRunId = 123;
    internal const int TargetAttempt = 2;

    internal FakeRepoFixture Repo { get; } = new();
    internal FakeRepoFixture DocsRepo { get; } = new();
    internal string MainHead { get; private set; } = string.Empty;
    internal string PrHead { get; private set; } = string.Empty;
    internal string TestedCommit { get; private set; } = string.Empty;
    internal Dictionary<string, byte[]> PrArtifacts { get; private set; } = [];
    internal Dictionary<string, byte[]> MainArtifacts { get; private set; } = [];
    internal string DocsMainHead { get; private set; } = string.Empty;
    internal string DocsPrHead { get; private set; } = string.Empty;
    internal string DocsTestedCommit { get; private set; } = string.Empty;
    internal Dictionary<string, byte[]> DocsArtifacts { get; private set; } = [];

    public async Task InitializeAsync()
    {
        var prSetup = await CiPolicyContractTests.PrCheckoutAsync(Repo, "synchronize", "tests/Pal.BattleSolver.UnitTests/Sample.cs");
        MainHead = prSetup.Base;
        PrHead = prSetup.Head;
        TestedCommit = prSetup.Merge;

        // Checkout clean main HEAD (trusted default-branch verifier NEVER checks out PR code).
        var checkoutMain = await PalCliProcessRunner.RunProcessAsync("git", ["checkout", "--detach", MainHead], Repo.RepoDir);
        Assert.True(checkoutMain.ExitCode == 0, checkoutMain.StdErr);

        PrArtifacts = CiTrustedVerificationTests.BuildPrArtifactZips(prSetup, TargetRunId, TargetAttempt);
        MainArtifacts = await CiTrustedVerificationTests.BuildMainArtifactZipsAsync(Repo, Repository, MainHead, TargetRunId, TargetAttempt);

        var docsPrSetup = await CiPolicyContractTests.PrCheckoutAsync(DocsRepo, "synchronize", "docs/README.md");
        DocsMainHead = docsPrSetup.Base;
        DocsPrHead = docsPrSetup.Head;
        DocsTestedCommit = docsPrSetup.Merge;
        var checkoutDocsMain = await PalCliProcessRunner.RunProcessAsync("git", ["checkout", "--detach", DocsMainHead], DocsRepo.RepoDir);
        Assert.True(checkoutDocsMain.ExitCode == 0, checkoutDocsMain.StdErr);
        DocsArtifacts = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"ci-preflight-{TargetRunId}-{TargetAttempt}"] = CiTrustedVerificationTests.BuildPreflightOnlyZip(docsPrSetup),
        };
    }

    public Task DisposeAsync()
    {
        Repo.Dispose();
        DocsRepo.Dispose();
        return Task.CompletedTask;
    }
}

public sealed class CiTrustedVerificationTests(CiTrustedVerifyRepoFixture sharedRepo) : IClassFixture<CiTrustedVerifyRepoFixture>
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
    private static readonly XNamespace Trx = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    private static Type BuildType(string name) => typeof(AffectedSelectionResult).Assembly.GetType("Pal.Build." + name, throwOnError: true)!;
    private static object ConvertData(Type type, object value) => JsonSerializer.SerializeToElement(value, WebJson).Deserialize(type, WebJson)!;
    private static string Sha(char c) => new(c, 40);
    private static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static Guid FactId(string assembly, string type, string method)
    {
        var id = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes($"{assembly}\0{type}\0{method}\0")));
        return new Guid(SHA1.HashData(Encoding.Unicode.GetBytes("executor://xunit/VsTestRunner3/netcore/" + id)).AsSpan(0, 16));
    }

    [Fact]
    public void CheckedInRecoveryLedger_ParsesUnderStrictGovernanceSchema()
    {
        var loaderType = BuildType("Testing.CiTrustedGovernanceLoader");
        var ledgerRelPath = (string)loaderType.GetField("RecoveryLedgerPath", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        var strictOptions = (JsonSerializerOptions)loaderType.GetField("StrictLedgerJson", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var docType = BuildType("Testing.RecoveryLedgerDocument");

        var ledgerPath = Path.Combine(PalCliProcessRunner.FindRepositoryRoot(), ledgerRelPath);
        Assert.True(File.Exists(ledgerPath), $"Expected checked-in governance ledger at {ledgerRelPath}.");

        var bytes = File.ReadAllBytes(ledgerPath);
        var doc = JsonSerializer.Deserialize(bytes, docType, strictOptions);
        Assert.NotNull(doc);
        Assert.Equal(1, (int)docType.GetProperty("Version")!.GetValue(doc)!);
        Assert.NotNull(docType.GetProperty("Cases")!.GetValue(doc));
        var admissions = (Array)docType.GetProperty("Admissions")!.GetValue(doc)!;
        Assert.NotNull(admissions);
        var admittedModules = admissions.Cast<object>()
            .Select(a => (string)a.GetType().GetProperty("Module")!.GetValue(a)!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["GameplayInventory", "TableData"], admittedModules);
        foreach (var entry in admissions.Cast<object>())
        {
            var t = entry.GetType();
            Assert.True((int)t.GetProperty("ReviewPullRequest")!.GetValue(entry)! > 0);
            var reviewId = (long)t.GetProperty("ReviewId")!.GetValue(entry)!;
            var mergeCommit = (string?)t.GetProperty("MergeCommit")!.GetValue(entry);
            Assert.True(reviewId > 0 || (mergeCommit is { Length: 40 } && mergeCommit.All(char.IsAsciiHexDigitLower)));
        }
        Assert.NotNull(docType.GetProperty("CandidateIndependentRuns")!.GetValue(doc));
    }

    [Theory]
    [InlineData("GameplayInventory")]
    [InlineData("TableData")]
    public void CheckedInShadowLedgers_ParseUnderStrictSchemaAndMatchSourceSha256(string module)
    {
        var loaderType = BuildType("Testing.CiTrustedGovernanceLoader");
        var shadowDir = (string)loaderType.GetField("ShadowLedgerDirectory", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        var strictOptions = (JsonSerializerOptions)loaderType.GetField("StrictLedgerJson", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var docType = BuildType("Testing.ShadowModuleLedgerDocument");

        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var ledgerPath = Path.Combine(repoRoot, shadowDir.Replace('/', Path.DirectorySeparatorChar), $"{module}.json");
        Assert.True(File.Exists(ledgerPath), $"Expected checked-in shadow ledger at {shadowDir}/{module}.json.");

        var doc = JsonSerializer.Deserialize(File.ReadAllBytes(ledgerPath), docType, strictOptions);
        Assert.NotNull(doc);
        Assert.Equal(1, (int)docType.GetProperty("Version")!.GetValue(doc)!);
        Assert.Equal(module, (string)docType.GetProperty("Module")!.GetValue(doc)!);
        Assert.Equal("LowRisk", (string)docType.GetProperty("Boundary")!.GetValue(doc)!);
        Assert.NotEmpty((string[])docType.GetProperty("RuleTestKeys")!.GetValue(doc)!);
        Assert.NotEmpty((string[])docType.GetProperty("RegressionKeys")!.GetValue(doc)!);
        Assert.NotEmpty((Array)docType.GetProperty("Filtered")!.GetValue(doc)!);
        Assert.Empty((int[])docType.GetProperty("OpenMissIssues")!.GetValue(doc)!);

        foreach (var (pathProp, shaProp) in new[]
        {
            ("RulesSourcePath", "RulesSourceSha256"),
            ("HistorySourcePath", "HistorySourceSha256"),
            ("FilterSourcePath", "FilterSourceSha256"),
            ("ReviewSourcePath", "ReviewSourceSha256"),
        })
        {
            var relPath = (string)docType.GetProperty(pathProp)!.GetValue(doc)!;
            var expectedSha = (string)docType.GetProperty(shaProp)!.GetValue(doc)!;
            var fullPath = Path.Combine(repoRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Missing shadow source file: {relPath}");
            var normalizedBytes = File.ReadAllText(fullPath, Encoding.UTF8).ReplaceLineEndings("\n");
            var actualSha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedBytes)));
            Assert.Equal(actualSha, expectedSha);
        }
    }

    [Theory]
    [InlineData("none", false, "no-ci-full")]
    [InlineData("current", true, "ci:full-current")]
    [InlineData("added-then-removed-same-head", true, "ci:full-monotone-history")]
    [InlineData("inherited-then-removed-on-head", true, "ci:full-monotone-history")]
    [InlineData("removed-before-new-head", false, "no-ci-full")]
    [InlineData("truncated-timeline", true, "ci:full-timeline-incomplete")]
    [InlineData("unlocated-head-with-history", true, "ci:full-head-unlocated-conservative")]
    public void MonotoneFullPolicy_EnforcesPerHeadMonotonicityAndFailsClosed(string scenario, bool expectedRequired, string expectedReason)
    {
        var eval = BuildType("Testing.CiMonotoneFullPolicy").GetMethod("Evaluate", BindingFlags.NonPublic | BindingFlags.Static)!;
        var args = eval.GetParameters().Select(p => p.ParameterType).ToArray();
        var t0 = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var oldHead = Sha('1');
        var curHead = Sha('2');
        string[] labels = scenario == "current" ? ["ci:full"] : [];
        var pr = new
        {
            number = 42L, state = "open", baseRef = "main", baseSha = Sha('0'), headSha = curHead,
            mergeCommitSha = Sha('9'), labels, createdAt = t0,
        };
        object[] timeline = scenario switch
        {
            "none" => [new { @event = "committed", createdAt = t0.AddMinutes(1), commitId = curHead }],
            "current" => [new { @event = "committed", createdAt = t0.AddMinutes(1), commitId = curHead },
                new { @event = "labeled", createdAt = t0.AddMinutes(2), labelName = "ci:full" }],
            "added-then-removed-same-head" => [
                new { @event = "committed", createdAt = t0.AddMinutes(1), commitId = curHead },
                new { @event = "labeled", createdAt = t0.AddMinutes(2), labelName = "ci:full" },
                new { @event = "unlabeled", createdAt = t0.AddMinutes(3), labelName = "ci:full" },
            ],
            "inherited-then-removed-on-head" => [
                new { @event = "committed", createdAt = t0.AddMinutes(1), commitId = oldHead },
                new { @event = "labeled", createdAt = t0.AddMinutes(2), labelName = "ci:full" },
                new { @event = "committed", createdAt = t0.AddMinutes(3), commitId = curHead },
                new { @event = "unlabeled", createdAt = t0.AddMinutes(4), labelName = "ci:full" },
            ],
            "removed-before-new-head" => [
                new { @event = "committed", createdAt = t0.AddMinutes(1), commitId = oldHead },
                new { @event = "labeled", createdAt = t0.AddMinutes(2), labelName = "ci:full" },
                new { @event = "unlabeled", createdAt = t0.AddMinutes(3), labelName = "ci:full" },
                new { @event = "head_ref_force_pushed", createdAt = t0.AddMinutes(4), afterSha = curHead },
            ],
            "unlocated-head-with-history" => [
                new { @event = "labeled", createdAt = t0.AddMinutes(2), labelName = "ci:full" },
                new { @event = "unlabeled", createdAt = t0.AddMinutes(3), labelName = "ci:full" },
            ],
            _ => [],
        };
        var complete = scenario != "truncated-timeline";
        var result = eval.Invoke(null, [ConvertData(args[0], pr), ConvertData(args[1], timeline), complete]);
        var json = JsonSerializer.SerializeToNode(result, WebJson)!;
        Assert.Equal(expectedRequired, json["required"]!.GetValue<bool>());
        Assert.Equal(expectedReason, json["reason"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("L0", true, "NoHold", true, "L3")]
    [InlineData("L1", true, "RecoveryOnly", false, "L3")]
    [InlineData("L2", false, "NoHold", false, "L2")]
    [InlineData("L3", false, "NoHold", false, "L3")]
    public void VerificationPlan_ApplyRecovery_OnlyEscalatesAndNeverDowngrades(
        string initialLevel, bool requireL3, string merge, bool globalL3, string expectedLevel)
    {
        var planType = BuildType("Testing.VerificationPlan");
        var apply = planType.GetMethod("ApplyRecovery", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var decisionType = apply.GetParameters()[0].ParameterType;

        var mode = initialLevel switch { "L0" => "no-op", "L3" => "full", _ => "targeted" };
        string[] targets = initialLevel switch
        {
            "L0" => [],
            "L1" => ["core-unit"],
            "L2" => ["core-unit", "game:Menu"],
            _ => ["core-unit", "extract-unit", "extract-integration", "solver-unit", "solver-integration", "prepare", "game:*"],
        };
        var selection = new AffectedSelectionResult(2, mode, "test", [], [], [], targets)
        {
            CandidateLevel = initialLevel,
            Modules = initialLevel is "L1" or "L2" ? ["Menu"] : [],
            MandatoryReasons = initialLevel == "L3" ? ["explicit-full"] : [],
        };
        var optsType = BuildType("Testing.VerificationOptions");
        var opts = Activator.CreateInstance(optsType, true, null, false, null)!;
        var fromSelection = planType.GetMethod("FromSelection", BindingFlags.Public | BindingFlags.Static)!;
        var plan = fromSelection.Invoke(null, [Sha('a'), selection, opts])!;
        var decision = ConvertData(decisionType, new
        {
            merge,
            openIncidents = Array.Empty<object>(),
            globalL3,
            fusedModules = requireL3 && !globalL3 ? new[] { "Menu" } : Array.Empty<string>(),
            missingAdmission = Array.Empty<string>(),
            requireL3,
        });

        var updated = apply.Invoke(plan, [decision])!;
        var updatedJson = JsonSerializer.SerializeToNode(updated, WebJson)!;
        Assert.Equal(expectedLevel, updatedJson["level"]!.GetValue<string>());
        if (expectedLevel == "L3")
        {
            Assert.Empty(updatedJson["allowedSkips"]!.AsObject());
            Assert.Contains("game:*", updatedJson["required"]!.AsArray().Select(n => n!.GetValue<string>()));
            if (initialLevel != "L3")
                Assert.NotEmpty(updatedJson["escalationReasons"]!.AsArray());
        }
    }

    [Theory]
    [InlineData("pr-clean-pass")]
    [InlineData("pr-l0-fast-path-pass")]
    [InlineData("pr-new-test-project-outside-main-map-pass")]
    [InlineData("pr-main-incident-authorized")]
    [InlineData("pr-shared-distrust-independent-l3")]
    [InlineData("pr-shadow-open-miss-blocks-admission")]
    [InlineData("main-push-pass")]
    public Task CiVerify_EndToEndTrustedVerificationAgainstLoopbackGitHubApi(string scenario) =>
        RunTrustedVerifyScenarioAsync(sharedRepo, scenario);

    internal static async Task RunTrustedVerifyScenarioAsync(CiTrustedVerifyRepoFixture sharedRepo, string scenario)
    {
        var isL0Scenario = scenario is "pr-l0-fast-path-pass" or "pr-l0-monotone-escalated-rejects-skip";
        var repo = isL0Scenario ? sharedRepo.DocsRepo : sharedRepo.Repo;
        var mainHead = isL0Scenario ? sharedRepo.DocsMainHead : sharedRepo.MainHead;
        var prHead = isL0Scenario ? sharedRepo.DocsPrHead : sharedRepo.PrHead;
        var testedCommit = isL0Scenario ? sharedRepo.DocsTestedCommit : sharedRepo.TestedCommit;

        const string repository = CiTrustedVerifyRepoFixture.Repository;
        const long targetRunId = CiTrustedVerifyRepoFixture.TargetRunId;
        const int targetAttempt = CiTrustedVerifyRepoFixture.TargetAttempt;
        const long prNumber = 42;
        var t0 = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        var isMainPush = scenario == "main-push-pass";
        var artifacts = isMainPush
            ? sharedRepo.MainArtifacts
            : isL0Scenario
                ? sharedRepo.DocsArtifacts
                : sharedRepo.PrArtifacts;

        await using var server = new LoopbackGitHubServer();
        server.AddJson($"/repos/{repository}/git/ref/heads/main", new { @ref = "refs/heads/main", @object = new { sha = mainHead } });

        var effectivePrHead = scenario == "pr-stale-head" ? Sha('e') : prHead;
        server.AddJson($"/repos/{repository}/pulls/{prNumber}", new
        {
            number = prNumber,
            state = "open",
            @base = new { @ref = "main", sha = mainHead },
            head = new { sha = effectivePrHead },
            merge_commit_sha = testedCommit,
            labels = Array.Empty<object>(),
            created_at = t0.AddMinutes(-10),
        });

        var targetRunObj = new
        {
            id = targetRunId,
            run_attempt = targetAttempt,
            run_number = 100L,
            path = ".github/workflows/ci.yml",
            @event = isMainPush ? "push" : "pull_request",
            head_branch = isMainPush ? "main" : "feat/test",
            head_sha = isMainPush ? mainHead : prHead,
            status = "completed",
            conclusion = "success",
            created_at = t0,
            updated_at = t0.AddMinutes(6),
            pull_requests = isMainPush ? Array.Empty<object>() : [new { number = prNumber }],
        };
        server.AddJson($"/repos/{repository}/actions/runs/{targetRunId}/attempts/{targetAttempt}", targetRunObj);

        object[] runsList = scenario == "pr-superseded-run"
            ? [targetRunObj, new
            {
                id = targetRunId + 1, run_attempt = 1, run_number = 101L, path = ".github/workflows/ci.yml",
                @event = "pull_request", head_branch = "feat/test", head_sha = prHead, status = "completed",
                conclusion = "success", created_at = t0.AddMinutes(7), updated_at = t0.AddMinutes(12),
                pull_requests = new[] { new { number = prNumber } },
            }]
            : [targetRunObj];
        server.AddJson($"/repos/{repository}/actions/workflows/ci.yml/runs?event=pull_request&head_sha={prHead}&per_page=100",
            new { workflow_runs = runsList });

        var downstreamConclusion = isL0Scenario ? "skipped" : "success";
        server.AddJson($"/repos/{repository}/actions/runs/{targetRunId}/attempts/{targetAttempt}/jobs?per_page=100", new
        {
            jobs = new[]
            {
                new { id = 1L, name = "preflight", status = "completed", conclusion = "success", started_at = t0.AddSeconds(5), completed_at = t0.AddSeconds(35) },
                new { id = 2L, name = "dotnet", status = "completed", conclusion = downstreamConclusion, started_at = t0.AddSeconds(40), completed_at = t0.AddSeconds(160) },
                new { id = 3L, name = "prepare", status = "completed", conclusion = downstreamConclusion, started_at = t0.AddSeconds(40), completed_at = t0.AddSeconds(130) },
                new { id = 4L, name = "game", status = "completed", conclusion = downstreamConclusion, started_at = t0.AddSeconds(40), completed_at = t0.AddSeconds(300) },
            },
        });

        var artifactEntries = new List<object>();
        long nextArtifactId = 500;
        foreach (var (name, zipBytes) in artifacts)
        {
            var id = nextArtifactId++;
            artifactEntries.Add(new { id, name, expired = false, size_in_bytes = zipBytes.Length });
            server.AddBytes($"/repos/{repository}/actions/artifacts/{id}/zip", zipBytes, "application/zip");
        }
        server.AddJson($"/repos/{repository}/actions/runs/{targetRunId}/artifacts?per_page=100", new { artifacts = artifactEntries });

        // Timeline for monotone ci:full
        object[] timeline = scenario is "pr-monotone-escalated-after-run" or "pr-l0-monotone-escalated-rejects-skip"
            ? [
                new { @event = "committed", created_at = t0.AddMinutes(-5), sha = prHead },
                new { @event = "labeled", created_at = t0.AddMinutes(1), label = new { name = "ci:full" } },
                new { @event = "unlabeled", created_at = t0.AddMinutes(2), label = new { name = "ci:full" } },
            ]
            : [new { @event = "committed", created_at = t0.AddMinutes(-5), sha = prHead }];
        server.AddJson($"/repos/{repository}/issues/{prNumber}/timeline?per_page=100", timeline);

        // PR files & compare
        var prFilePath = scenario == "pr-new-test-project-outside-main-map-pass"
            ? "tests/Pal.Gameplay.Narrative.UnitTests/SampleTests.cs"
            : isL0Scenario
                ? "docs/README.md"
                : "tests/Pal.BattleSolver.UnitTests/Sample.cs";
        server.AddJson($"/repos/{repository}/pulls/{prNumber}/files?per_page=100", new[]
        {
            new { filename = prFilePath, status = "modified" },
        });
        server.AddJson($"/repos/{repository}/compare/{mainHead}...{prHead}", new
        {
            status = "ahead", ahead_by = 1, behind_by = 0, merge_base_commit = new { sha = mainHead },
        });

        // Open selection miss issues
        object[] openMissIssues = scenario == "pr-shadow-open-miss-blocks-admission"
            ? [new { number = 888, state = "open", labels = new[] { new { name = "ci:selection-miss" }, new { name = "ci:module:BattleSolver" } } }]
            : [];
        server.AddJson($"/repos/{repository}/issues?state=open&labels=ci%3Aselection-miss&per_page=100", openMissIssues);

        // Protected main governance ledger
        if (scenario != "pr-no-ledger-unknown")
        {
            var failedMainCommit = Sha('d');
            const long failedRunId = 7000;
            const long indRunId = 9500;
            server.AddJson($"/repos/{repository}/issues/744", new { number = 744, state = "open", labels = Array.Empty<object>() });
            server.AddJson($"/repos/{repository}/actions/runs/{failedRunId}/attempts/1", new
            {
                id = failedRunId, run_attempt = 1, run_number = 50L, path = ".github/workflows/ci.yml",
                @event = "push", head_branch = "main", head_sha = failedMainCommit, status = "completed",
                conclusion = "failure", created_at = t0.AddHours(-2), updated_at = t0.AddHours(-1), pull_requests = Array.Empty<object>(),
            });
            server.AddJson($"/repos/{repository}/pulls/{prNumber}/reviews/300", new
            {
                id = 300L, state = "APPROVED", commit_id = prHead,
                user = new { login = scenario == "pr-main-incident-non-maintainer-rejected" ? "external-contributor" : "fanxiao92" },
            });
            server.AddJson($"/repos/{repository}/collaborators/fanxiao92/permission", new { permission = "admin" });
            server.AddJson($"/repos/{repository}/collaborators/external-contributor/permission", new { permission = "read" });

            if (scenario == "pr-shared-distrust-independent-l3")
            {
                server.AddJson($"/repos/{repository}/actions/runs/{indRunId}/attempts/1", new
                {
                    id = indRunId, run_attempt = 1, run_number = 10L, path = ".github/workflows/ci-independent-l3.yml",
                    @event = "workflow_dispatch", head_branch = "feat/test", head_sha = testedCommit, status = "completed",
                    conclusion = "success", created_at = t0.AddMinutes(1), updated_at = t0.AddMinutes(5), pull_requests = Array.Empty<object>(),
                });
                server.AddJson($"/repos/{repository}/actions/runs/{indRunId}/attempts/1/jobs?per_page=100", new
                {
                    jobs = new[] { new { id = 99L, name = "independent-l3", status = "completed", conclusion = "success", started_at = t0.AddMinutes(1), completed_at = t0.AddMinutes(5) } },
                });
            }

            object[] cases = scenario switch
            {
                "pr-main-incident-blocked" => [new
                {
                    issue = 744, origin = "Main", failedRun = new { commit = failedMainCommit, runId = failedRunId, attempt = 1 },
                    failure = "Failed", cause = "Environment", modules = Array.Empty<string>(),
                }],
                "pr-main-incident-authorized" or "pr-main-incident-non-maintainer-rejected" => [new
                {
                    issue = 744, origin = "Main", failedRun = new { commit = failedMainCommit, runId = failedRunId, attempt = 1 },
                    failure = "Failed", cause = "Environment", modules = Array.Empty<string>(),
                    authorization = new { reviewId = 300L, change = new { pullRequest = (int)prNumber, head = prHead, testedCommit } },
                }],
                "pr-shared-distrust-blocked" or "pr-shared-distrust-independent-l3" => [new
                {
                    issue = 744, origin = "Shadow", failedRun = new { commit = failedMainCommit, runId = failedRunId, attempt = 1 },
                    cause = "SharedMechanism", modules = Array.Empty<string>(),
                }],
                _ => [],
            };
            object[] candidateRuns = scenario == "pr-shared-distrust-independent-l3"
                ? [new { change = new { pullRequest = (int)prNumber, head = prHead, testedCommit }, run = new { commit = testedCommit, runId = indRunId, attempt = 1 } }]
                : [];
            var ledgerBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, cases, admissions = Array.Empty<object>(), candidateIndependentRuns = candidateRuns,
            }, WebJson);
            server.AddFile($"/repos/{repository}/contents/.github/ci-governance/recovery-ledger.json?ref={mainHead}", ledgerBytes);
        }

        if (scenario == "pr-shadow-open-miss-blocks-admission")
        {
            var rulesBytes = Encoding.UTF8.GetBytes("{\"rules\":true}");
            var histBytes = Encoding.UTF8.GetBytes("{\"history\":true}");
            var filtBytes = Encoding.UTF8.GetBytes("{\"filter\":true}");
            var revBytes = Encoding.UTF8.GetBytes("{\"review\":true}");
            server.AddFile($"/repos/{repository}/contents/.github/ci-governance/shadow/rules.json?ref={mainHead}", rulesBytes);
            server.AddFile($"/repos/{repository}/contents/.github/ci-governance/shadow/history.json?ref={mainHead}", histBytes);
            server.AddFile($"/repos/{repository}/contents/.github/ci-governance/shadow/filter.json?ref={mainHead}", filtBytes);
            server.AddFile($"/repos/{repository}/contents/.github/ci-governance/shadow/review.json?ref={mainHead}", revBytes);

            var shadowDocBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1,
                module = "BattleSolver",
                boundary = "LowRisk",
                rulesSourcePath = ".github/ci-governance/shadow/rules.json",
                rulesSourceSha256 = Convert.ToHexString(SHA256.HashData(rulesBytes)),
                ruleTestKeys = new[] { "build-unit::Pal.Fixture.Tests.UnitTests.Check" },
                historySourcePath = ".github/ci-governance/shadow/history.json",
                historySourceSha256 = Convert.ToHexString(SHA256.HashData(histBytes)),
                regressionKeys = new[] { "solver-unit::Pal.Fixture.Tests.UnitTests.Check" },
                filterSourcePath = ".github/ci-governance/shadow/filter.json",
                filterSourceSha256 = Convert.ToHexString(SHA256.HashData(filtBytes)),
                filtered = Array.Empty<object>(),
                reviewSourcePath = ".github/ci-governance/shadow/review.json",
                reviewSourceSha256 = Convert.ToHexString(SHA256.HashData(revBytes)),
                openMissIssues = Array.Empty<int>(),
                moduleExtraWorkSec = 10.0,
            }, WebJson);
            server.AddFile($"/repos/{repository}/contents/.github/ci-governance/shadow/BattleSolver.json?ref={mainHead}", shadowDocBytes);
        }

        var scenarioDir = Path.Combine(repo.RootDir, $"scenario-{scenario}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scenarioDir);
        var eventPath = Path.Combine(scenarioDir, "workflow_run.json");
        File.WriteAllText(eventPath, JsonSerializer.Serialize(new
        {
            action = "completed",
            repository = new { full_name = repository },
            workflow_run = targetRunObj,
        }, WebJson));

        var actionsSummary = Path.Combine(scenarioDir, "step-summary.md");
        var actionsOutput = Path.Combine(scenarioDir, "github-output.txt");
        var outDir = Path.Combine(scenarioDir, "trusted-out");
        var secretToken = "ghs_secret_must_never_leak_737";
        var env = new Dictionary<string, string?>
        {
            ["GITHUB_ACTIONS"] = "true",
            ["GITHUB_EVENT_NAME"] = "workflow_run",
            ["GITHUB_EVENT_PATH"] = eventPath,
            ["GITHUB_REPOSITORY"] = repository,
            ["GITHUB_WORKSPACE"] = repo.RepoDir,
            ["GITHUB_REF"] = "refs/heads/main",
            ["GITHUB_SHA"] = mainHead,
            ["GITHUB_WORKFLOW_REF"] = $"{repository}/.github/workflows/ci-trusted-verify.yml@refs/heads/main",
            ["GITHUB_WORKFLOW_SHA"] = mainHead,
            ["GITHUB_API_URL"] = server.BaseUrl,
            ["GITHUB_TOKEN"] = secretToken,
            ["GITHUB_STEP_SUMMARY"] = actionsSummary,
            ["GITHUB_OUTPUT"] = actionsOutput,
            ["PAL_CI_CANCELLED"] = "false",
        };

        // Keep pr-clean-pass exercising the full CLI subprocess boundary; run remaining scenarios in-process.
        var result = scenario == "pr-clean-pass"
            ? await PalCliProcessRunner.RunCliAsync(["ci", "verify", "--out", outDir], repo.RepoDir, env)
            : await PalCliProcessRunner.RunInProcessAsync(["ci", "verify", "--out", outDir], repo.RepoDir, env);
        var summaryText = File.ReadAllText(Path.Combine(outDir, "run-summary.json"));
        var summary = JsonNode.Parse(summaryText)!;
        var md = File.ReadAllText(actionsSummary);

        // Secret token and host root path must never leak into summary, markdown or stderr.
        Assert.DoesNotContain(secretToken, summaryText);
        Assert.DoesNotContain(secretToken, md);
        Assert.DoesNotContain(secretToken, result.StdErr);
        Assert.DoesNotContain(repo.RootDir, md);

        var expectPass = scenario is "pr-clean-pass" or "pr-l0-fast-path-pass" or "pr-new-test-project-outside-main-map-pass"
            or "pr-main-incident-authorized" or "pr-shared-distrust-independent-l3" or "pr-shadow-open-miss-blocks-admission" or "main-push-pass";
        if (expectPass)
        {
            Assert.True(result.ExitCode == 0, $"Expected pass for {scenario}, stderr: {result.StdErr}");
            Assert.Equal("passed", summary["status"]!.GetValue<string>());
            Assert.StartsWith("passed 1", File.ReadAllText(Path.Combine(outDir, "ci-upload.sha256")));
            Assert.Contains("可信核验通过", md);

            if (scenario == "pr-l0-fast-path-pass")
            {
                Assert.Contains("dotnet: exempt", summaryText);
                Assert.Contains("prepare: exempt", summaryText);
                Assert.Contains("game: exempt", summaryText);
            }
            if (scenario == "pr-shadow-open-miss-blocks-admission")
            {
                var shadowPath = Path.Combine(outDir, "ci-shadow.json");
                Assert.True(File.Exists(shadowPath));
                var shadowJson = JsonNode.Parse(File.ReadAllText(shadowPath))!;
                Assert.True(shadowJson["cost"]!["measuredWallSec"]!.GetValue<double>() > 0);
                Assert.True(shadowJson["cost"]!["measuredRunnerMinutes"]!.GetValue<double>() > 0);
                var solverMod = Assert.Single(shadowJson["modules"]!.AsArray(), m => m!["module"]!.GetValue<string>() == "BattleSolver")!;
                Assert.Equal("retain-full", solverMod["review"]!.GetValue<string>());
                Assert.Contains("miss-review-open-or-missing", solverMod["gaps"]!.AsArray().Select(g => g!.GetValue<string>()));
                Assert.Contains(888, solverMod["misses"]!["openMissIssues"]!.AsArray().Select(n => n!.GetValue<int>()));
            }
        }
        else
        {
            Assert.Equal(1, result.ExitCode);
            Assert.StartsWith("failed 1", File.ReadAllText(Path.Combine(outDir, "ci-upload.sha256")));
            var expectedCode = scenario switch
            {
                "pr-no-ledger-unknown" => "RecoveryTrustUnknown",
                "pr-stale-head" => "StalePullRequestHead",
                "pr-superseded-run" => "SupersededRun",
                "pr-monotone-escalated-after-run" => "MonotoneFullRequired",
                "pr-l0-monotone-escalated-rejects-skip" => "UnplannedSkip",
                "pr-main-incident-blocked" or "pr-main-incident-non-maintainer-rejected" or "pr-shared-distrust-blocked" => "RecoveryBlocked",
                _ => throw new InvalidOperationException(),
            };
            Assert.Contains(expectedCode, summaryText);
            Assert.Contains(expectedCode, md);
        }
    }

    [Fact]
    public void SupersetScopeReplay_AllowsNewPrChecksWhileRejectingMissingBaselineChecks()
    {
        var planType = BuildType("Testing.VerificationPlan");
        var forScope = planType.GetMethod("ForScope", BindingFlags.Public | BindingFlags.Static)!;
        var superset = planType.GetMethod("ReadForSupersetReplay", BindingFlags.NonPublic | BindingFlags.Static)!;

        var baseline = forScope.Invoke(null, ["ci dotnet", null])!;
        var json = JsonSerializer.SerializeToNode(baseline, WebJson)!;
        var extended = json.DeepClone();
        extended["required"]!.AsArray().Add("future-unit");
        using var extendedDoc = JsonDocument.Parse(extended.ToJsonString());
        var parsed = superset.Invoke(null, ["ci dotnet", extendedDoc.RootElement]);
        Assert.NotNull(parsed);

        var reduced = json.DeepClone();
        reduced["required"]!.AsArray().RemoveAt(reduced["required"]!.AsArray().Count - 1);
        using var reducedDoc = JsonDocument.Parse(reduced.ToJsonString());
        var ex = Assert.Throws<TargetInvocationException>(() => superset.Invoke(null, ["ci dotnet", reducedDoc.RootElement]));
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    internal static byte[] BuildPreflightOnlyZip(
        (string Base, string Head, string Merge, string Download, Dictionary<string, string?> Environment, Dictionary<string, string> Outputs, string Receipt) prSetup)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("run-summary.json");
            using var s = entry.Open();
            var bytes = File.ReadAllBytes(prSetup.Receipt);
            s.Write(bytes, 0, bytes.Length);
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task CiVerify_RejectsLocalNonWorkflowRunInvocation()
    {
        using var repo = new FakeRepoFixture();
        await repo.InitializeVerificationRepositoryAsync();
        var outDir = repo.CreateArtifactDir("local-verify");
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "verify", "--out", outDir], repo.RepoDir);
        Assert.Equal(1, result.ExitCode);
        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json")))!;
        Assert.Equal("failed", summary["status"]!.GetValue<string>());
        Assert.Contains("ActionsContext", summary.ToJsonString());
    }

    internal static Dictionary<string, byte[]> BuildPrArtifactZips(
        (string Base, string Head, string Merge, string Download, Dictionary<string, string?> Environment, Dictionary<string, string> Outputs, string Receipt) prSetup,
        long runId,
        int attempt)
    {
        var preBytes = File.ReadAllBytes(prSetup.Receipt);
        var preSummary = JsonNode.Parse(preBytes)!;
        var tested = preSummary["verification"]!["testedCommit"]!.GetValue<string>();

        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"ci-preflight-{runId}-{attempt}"] = ZipFiles(("run-summary.json", preBytes)),
        };
        AddSyntheticJobArtifacts(result, preSummary, tested, runId, attempt);
        return result;
    }

    internal static async Task<Dictionary<string, byte[]>> BuildMainArtifactZipsAsync(
        FakeRepoFixture repo, string repository, string mainHead, long runId, int attempt)
    {
        var env = repo.CreateMainJobEnv("preflight", mainHead);
        env["GITHUB_RUN_ID"] = runId.ToString();
        env["GITHUB_RUN_ATTEMPT"] = attempt.ToString();
        env["GITHUB_REPOSITORY"] = repository;
        env["GITHUB_WORKFLOW_REF"] = $"{repository}/.github/workflows/ci.yml@refs/heads/main";
        var payload = JsonNode.Parse(File.ReadAllText(env["GITHUB_EVENT_PATH"]!))!;
        payload["repository"]!["full_name"] = repository;
        File.WriteAllText(env["GITHUB_EVENT_PATH"]!, payload.ToJsonString());

        var preOut = repo.CreateArtifactDir($"main-pre-{Guid.NewGuid():N}");
        var preRes = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", preOut], repo.RepoDir, env);
        Assert.True(preRes.ExitCode == 0, preRes.StdErr);
        var preSummaryBytes = File.ReadAllBytes(Path.Combine(preOut, "public", "run-summary.json"));
        var preSummary = JsonNode.Parse(preSummaryBytes)!;

        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"ci-preflight-{runId}-{attempt}"] = ZipFiles(("run-summary.json", preSummaryBytes)),
        };
        AddSyntheticJobArtifacts(result, preSummary, mainHead, runId, attempt);
        return result;
    }

    private static void AddSyntheticJobArtifacts(
        Dictionary<string, byte[]> target, JsonNode preflightSummary, string tested, long runId, int attempt)
    {
        const string factClass = "Pal.Fixture.Tests.UnitTests";
        const string suite = "Pal.Game.Tests.WorldMenuAndConfirmTests";
        (string Check, string Assembly)[] projects =
        [
            ("core-unit", "Pal.Core.UnitTests"), ("gas-unit", "Pal.Gameplay.GAS.UnitTests"), ("inventory-unit", "Pal.Gameplay.Inventory.UnitTests"), ("interaction-unit", "Pal.Gameplay.Interaction.UnitTests"), ("narrative-unit", "Pal.Gameplay.Narrative.UnitTests"), ("tabledata-unit", "Pal.Gameplay.TableData.UnitTests"), ("rpg-unit", "Pal.Rpg.Tests"), ("analyzers-unit", "Pal.Analyzers.Tests"), ("build-unit", "Pal.Build.Tests"),
            ("extract-unit", "Pal.Extract.UnitTests"), ("solver-unit", "Pal.BattleSolver.UnitTests"),
            ("extract-integration", "Pal.Extract.IntegrationTests"), ("solver-integration", "Pal.BattleSolver.IntegrationTests"),
            ("prepare", "Pal.Prepare.Tests"), ("game:*", "Pal.Game.Tests"),
        ];
        string[] otherSmoke =
        [
            "TitleDefaultLaunchAndResetTests", "WorldInputAndDialogueBoundaryTests", "WorldTouchAndMenuTests",
            "WorldDialogueHandoffTests", "WorldMenuInputOwnershipTests", "WorldCampaignHostTests",
            "WorldBattleVictoryHandoffTests", "WorldMovementSaveTests",
        ];

        var declarations = JsonSerializer.SerializeToNode(projects.Select(p => new
        {
            check = p.Check,
            assemblySha256 = HashText("asm:" + p.Assembly),
            unresolved = 0,
            rows = p.Check == "game:*"
                ? (object[])[
                    new { type = suite, method = "Plain", parameterized = false, categories = new[] { "Smoke" }, adapterId = (Guid?)null },
                    .. otherSmoke.Select(s => new { type = "Pal.Game.Tests." + s, method = "Plain", parameterized = false, categories = new[] { "Smoke" }, adapterId = (Guid?)null }),
                ]
                : [new { type = factClass, method = "Check", parameterized = false, categories = Array.Empty<string>(), adapterId = (Guid?)FactId(p.Assembly, factClass, "Check") }],
        }))!;

        foreach (var job in new[] { "dotnet", "prepare", "game" })
        {
            var jobGuid = Guid.NewGuid();
            var files = new List<(string Path, byte[] Bytes)>();
            var summary = preflightSummary.DeepClone();
            var verification = summary["verification"]!;
            verification.AsObject().Remove("shadowPlan");
            verification["runId"] = jobGuid;
            var plan = verification["plan"]!;
            plan["scope"] = "ci " + job;
            plan["options"]!["coverage"] = job == "dotnet";
            summary["command"] = "ci " + job;
            var steps = summary["steps"]!.AsArray();
            var binding = steps[0]!["ciBinding"]!;
            binding["job"] = job;
            binding["runId"] = jobGuid;
            var executed = verification["executed"]!.AsArray();
            var trxFiles = summary["trxFiles"]!.AsArray();
            var totalCases = 0;

            if (job == "dotnet")
            {
                verification["declaredRows"] = declarations.DeepClone();
                executed.Add(JsonSerializer.SerializeToNode(new
                {
                    id = "check-ledger", durationSec = 1, status = "passed", exitCode = (int?)null,
                    processes = new[] { "export-capability-ledger", "export-asset-consumption-ledger" }.Select(phase => new { phase, exitCode = 0 }),
                    trx = (string?)null, trxSha256 = (string?)null, cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
                }));
                executed.Add(JsonSerializer.SerializeToNode(new
                {
                    id = "check-tabledata", durationSec = 1, status = "passed", exitCode = (int?)null,
                    processes = new[] { "luban-check-run1", "luban-check-run2" }.Select(phase => new { phase, exitCode = 0 }),
                    trx = (string?)null, trxSha256 = (string?)null, cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
                }));
            }
            else
            {
                executed.Clear();
                steps.Add(JsonSerializer.SerializeToNode(new { name = "Build: resource lint", durationSec = 1 }));
            }

            executed.Add(JsonSerializer.SerializeToNode(new
            {
                id = job == "dotnet" ? "solution-build" : "resource-lint", durationSec = 1,
                status = "passed", exitCode = 0, processes = Array.Empty<object>(),
                trx = (string?)null, trxSha256 = (string?)null, cases = Array.Empty<object>(),
                error = (string?)null, failedPhase = (string?)null,
            }));

            foreach (var (check, asm) in projects.Where(p => (p.Check switch { "prepare" => "prepare", "game:*" => "game", _ => "dotnet" }) == job))
            {
                var isGame = check == "game:*";
                var testRunId = Guid.NewGuid();
                (string Type, string Method)[] cases = isGame
                    ? [(suite, "Plain"), .. otherSmoke.Select(s => ("Pal.Game.Tests." + s, "Plain"))]
                    : [(factClass, "Check")];

                var defs = new XElement(Trx + "TestDefinitions");
                var results = new XElement(Trx + "Results");
                var entries = new XElement(Trx + "TestEntries");
                var caseRows = new JsonArray();
                var rowEvidenceRows = new JsonArray();

                foreach (var (type, method) in cases)
                {
                    var testId = isGame ? Guid.NewGuid() : FactId(asm, type, method);
                    var execId = Guid.NewGuid();
                    defs.Add(new XElement(Trx + "UnitTest",
                        new XAttribute("name", method), new XAttribute("id", testId),
                        new XElement(Trx + "Execution", new XAttribute("id", execId)),
                        new XElement(Trx + "TestMethod", new XAttribute("codeBase", asm + ".dll"),
                            new XAttribute("className", type), new XAttribute("name", method))));
                    results.Add(new XElement(Trx + "UnitTestResult",
                        new XAttribute("executionId", execId), new XAttribute("testId", testId),
                        new XAttribute("testName", $"{type}.{method}"), new XAttribute("outcome", "Passed"),
                        new XAttribute("duration", "00:00:00.2500000")));
                    entries.Add(new XElement(Trx + "TestEntry", new XAttribute("testId", testId), new XAttribute("executionId", execId)));
                    caseRows.Add(new JsonObject
                    {
                        ["name"] = $"{type}.{method}", ["outcome"] = "Passed", ["durationSec"] = 0.25,
                        ["testId"] = testId.ToString(), ["executionId"] = execId.ToString(),
                    });
                    rowEvidenceRows.Add(new JsonObject
                    {
                        ["testId"] = testId.ToString(), ["executionId"] = execId.ToString(),
                        ["className"] = type, ["methodName"] = method, ["methodNameSha256"] = HashText(method),
                        ["assertion"] = false,
                        ["categories"] = isGame ? new JsonArray("Smoke") : null,
                    });
                }

                var trxDoc = new XDocument(new XElement(Trx + "TestRun",
                    new XAttribute("id", testRunId),
                    new XElement(Trx + "Times", new XAttribute("start", "2026-12-25T12:00:00.0000000+00:00"), new XAttribute("finish", "2026-12-25T12:00:02.0000000+00:00")),
                    defs, results, entries,
                    new XElement(Trx + "ResultSummary", new XAttribute("outcome", "Completed"),
                        new XElement(Trx + "Counters",
                            new XAttribute("total", cases.Length), new XAttribute("executed", cases.Length),
                            new XAttribute("passed", cases.Length), new XAttribute("failed", 0),
                            new XAttribute("notExecuted", 0)))));
                using var ms = new MemoryStream();
                trxDoc.Save(ms);
                var trxBytes = ms.ToArray();
                var trxDigest = Convert.ToHexString(SHA256.HashData(trxBytes));
                var trxRel = $"trx/{asm}.trx";
                files.Add((trxRel, trxBytes));
                trxFiles.Add(trxRel);
                totalCases += cases.Length;

                string[] phases = isGame || check == "prepare"
                    ? ["godot-import:src/Pal.Game", "godot-import:tests/Pal.Game.Tests"] : [];
                steps.Add(JsonSerializer.SerializeToNode(new { name = asm, durationSec = 1, total = cases.Length, passed = cases.Length, failed = 0, skipped = 0 }));
                executed.Add(JsonSerializer.SerializeToNode(new
                {
                    id = check, status = "passed", durationSec = 1, exitCode = 0,
                    trx = trxRel, trxSha256 = trxDigest, originalTrxSha256 = HashText("orig:" + check),
                    processes = phases.Select(phase => new { phase, exitCode = 0 }),
                    error = (string?)null, failedPhase = (string?)null,
                    cases = caseRows,
                    rowEvidence = new
                    {
                        runId = jobGuid, testedCommit = tested, stepId = check,
                        testRunId = testRunId.ToString(), originalTrxSha256 = HashText("orig:" + check),
                        trxSha256 = trxDigest, completedFailure = false, linkedFactFailures = false,
                        blameCompleted = false, results = rowEvidenceRows,
                    },
                }));
            }

            plan["required"] = JsonSerializer.SerializeToNode(executed.Select(step => step!["id"]!.GetValue<string>()));
            summary["counts"] = JsonSerializer.SerializeToNode(new { total = totalCases, passed = totalCases, failed = 0, skipped = 0 });
            files.Insert(0, ("run-summary.json", Encoding.UTF8.GetBytes(summary.ToJsonString())));
            target[$"ci-{job}-{runId}-{attempt}"] = ZipFiles([.. files]);
        }
    }

    private static byte[] ZipFiles(params (string Path, byte[] Bytes)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in entries)
            {
                var entry = zip.CreateEntry(path);
                using var stream = entry.Open();
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task LoopbackGitHubServer_RepeatedStartAndImmediateDispose_DoesNotThrowShutdownRace()
    {
        for (var i = 0; i < 64; i++)
        {
            await using var server = new LoopbackGitHubServer();
            server.AddJson("/health", new { ok = true });
        }

        await using var live = new LoopbackGitHubServer();
        live.AddJson("/repos/a/b?per_page=100", new { ok = true, items = new[] { 1, 2, 3 } });
        live.AddBytes("/bin", [0x50, 0x4B, 0x03, 0x04], "application/zip");

        using var client = new HttpClient { BaseAddress = new Uri(live.BaseUrl + "/") };
        var calls = Enumerable.Range(0, 32).Select(async idx =>
        {
            var path = (idx % 3) switch
            {
                0 => "repos/a/b?per_page=100",
                1 => "bin",
                _ => "missing",
            };
            using var resp = await client.GetAsync(path);
            if (idx % 3 == 2)
            {
                Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                var body = await resp.Content.ReadAsByteArrayAsync();
                Assert.NotEmpty(body);
            }
        });
        await Task.WhenAll(calls);
    }

    // Minimal loopback HTTP/1.1 server built directly on TcpListener(Loopback, 0) with Connection: close.
    // Avoids System.Net.HttpListener TOCTOU port probing and Linux managed HttpListener keep-alive/shutdown races.
    internal sealed class LoopbackGitHubServer : IAsyncDisposable
    {
        private static readonly byte[] NotFoundBody = Encoding.UTF8.GetBytes("{\"message\":\"Not Found\"}");
        private readonly TcpListener _listener;
        private readonly ConcurrentDictionary<string, (byte[] Body, string ContentType)> _routes = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        public string BaseUrl { get; }

        public LoopbackGitHubServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _loop = Task.Run(ServeAsync);
        }

        public void AddJson(string pathAndQuery, object payload) =>
            _routes[pathAndQuery] = (JsonSerializer.SerializeToUtf8Bytes(payload, WebJson), "application/json");

        public void AddBytes(string pathAndQuery, byte[] body, string contentType) =>
            _routes[pathAndQuery] = (body, contentType);

        public void AddFile(string pathAndQuery, byte[] rawContent) =>
            AddJson(pathAndQuery, new { type = "file", encoding = "base64", content = Convert.ToBase64String(rawContent) });

        private async Task ServeAsync()
        {
            var activeConnections = new List<Task>();
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
                    {
                        break;
                    }

                    activeConnections.RemoveAll(static t => t.IsCompleted);
                    activeConnections.Add(Task.Run(() => HandleClientAsync(client)));
                }
            }
            finally
            {
                if (activeConnections.Count > 0)
                {
                    try { await Task.WhenAll(activeConnections).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or IOException or TimeoutException) { }
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    using var stream = client.GetStream();
                    var requestLine = await ReadRequestLineAsync(stream, _cts.Token).ConfigureAwait(false);
                    if (requestLine == null) return;

                    var parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    var key = parts.Length >= 2 ? parts[1] : "/";

                    int statusCode;
                    string reasonPhrase;
                    string contentType;
                    byte[] body;
                    if (_routes.TryGetValue(key, out var hit))
                    {
                        statusCode = 200;
                        reasonPhrase = "OK";
                        contentType = hit.ContentType;
                        body = hit.Body;
                    }
                    else
                    {
                        statusCode = 404;
                        reasonPhrase = "Not Found";
                        contentType = "application/json";
                        body = NotFoundBody;
                    }

                    var headerBytes = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {statusCode} {reasonPhrase}\r\n" +
                        $"Content-Type: {contentType}\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        "Connection: close\r\n\r\n");

                    await stream.WriteAsync(headerBytes, _cts.Token).ConfigureAwait(false);
                    if (body.Length > 0)
                    {
                        await stream.WriteAsync(body, _cts.Token).ConfigureAwait(false);
                    }
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                    try { client.Client.Shutdown(SocketShutdown.Send); }
                    catch (SocketException) { }
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
                {
                    // Client disconnected early or server is shutting down.
                }
            }
        }

        private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken token)
        {
            var buffer = new byte[4096];
            using var ms = new MemoryStream();
            while (ms.Length < 65536)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0) break;
                ms.Write(buffer, 0, read);

                var data = ms.GetBuffer();
                var len = (int)ms.Length;
                if (len >= 4)
                {
                    for (var i = Math.Max(0, len - read - 3); i <= len - 4; i++)
                    {
                        if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                        {
                            var headerText = Encoding.ASCII.GetString(data, 0, i);
                            var crlf = headerText.IndexOf("\r\n", StringComparison.Ordinal);
                            return crlf >= 0 ? headerText[..crlf] : headerText;
                        }
                    }
                }
            }
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            try
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or IOException or InvalidOperationException)
            {
                Assert.True(_cts.IsCancellationRequested);
            }
            _cts.Dispose();
        }
    }
}

public sealed class CiTrustedVerificationRejectionTests(CiTrustedVerifyRepoFixture sharedRepo) : IClassFixture<CiTrustedVerifyRepoFixture>
{
    [Theory]
    [InlineData("pr-l0-monotone-escalated-rejects-skip")]
    [InlineData("pr-no-ledger-unknown")]
    [InlineData("pr-stale-head")]
    [InlineData("pr-superseded-run")]
    [InlineData("pr-monotone-escalated-after-run")]
    [InlineData("pr-main-incident-blocked")]
    [InlineData("pr-main-incident-non-maintainer-rejected")]
    [InlineData("pr-shared-distrust-blocked")]
    public Task CiVerify_EndToEndTrustedVerificationRejectsInvalidStates(string scenario) =>
        CiTrustedVerificationTests.RunTrustedVerifyScenarioAsync(sharedRepo, scenario);
}

public sealed class CiTrustedL1L2AdmissionTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly XNamespace Trx = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    private static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static Guid FactId(string assembly, string type, string method)
    {
        var id = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes($"{assembly}\0{type}\0{method}\0")));
        return new Guid(SHA1.HashData(Encoding.Unicode.GetBytes("executor://xunit/VsTestRunner3/netcore/" + id)).AsSpan(0, 16));
    }

    private static byte[] ZipFiles(params (string Path, byte[] Bytes)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, bytes) in entries)
            {
                var entry = zip.CreateEntry(path);
                using var stream = entry.Open();
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        return ms.ToArray();
    }

    [Theory]
    [InlineData("admitted-l1-maintainer-merge-pass", true, "")]
    [InlineData("admitted-l1-non-maintainer-merge-rejects-skip", false, "UnplannedSkip")]
    [InlineData("admitted-l1-unmerged-pr-rejects-skip", false, "UnplannedSkip")]
    [InlineData("admitted-l1-live-open-miss-escalates-to-l3", false, "UnplannedSkip")]
    [InlineData("admitted-l1-monotone-ci-full-rejects-skip", false, "UnplannedSkip")]
    [InlineData("admitted-l1-missing-required-unit-rejects", false, "InvalidEvidence")]
    public async Task CiVerify_AdmittedL1Module_EndToEndGovernanceMatrix(string scenario, bool expectPass, string expectedError)
    {
        using var repo = new FakeRepoFixture();
        await repo.InitializeVerificationRepositoryAsync();
        async Task<string> GitAsync(params string[] args)
        {
            var r = await PalCliProcessRunner.RunProcessAsync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], repo.RepoDir);
            Assert.True(r.ExitCode == 0, r.StdErr);
            return r.StdOut.Trim();
        }

        // Seed base main commit with GameplayInventory admission ledger so PR preflight plans L1.
        var admissionMergeSha = new string('7', 40);
        const long admissionRunId = 52785204898;
        const int admissionPr = 875;
        var ledgerRel = ".github/ci-governance/recovery-ledger.json";
        var ledgerFull = Path.Combine(repo.RepoDir, ledgerRel);
        Directory.CreateDirectory(Path.GetDirectoryName(ledgerFull)!);
        var ledgerBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            cases = Array.Empty<object>(),
            latestMain = (object?)null,
            admissions = new[]
            {
                new
                {
                    module = "GameplayInventory",
                    reviewId = 0L,
                    reviewPullRequest = admissionPr,
                    mergeCommit = admissionMergeSha,
                    run = new { commit = admissionMergeSha, runId = admissionRunId, attempt = 1 },
                },
            },
            candidateIndependentRuns = Array.Empty<object>(),
        }, WebJson);
        File.WriteAllBytes(ledgerFull, ledgerBytes);
        await GitAsync("add", "--", ledgerRel);
        await GitAsync("commit", "-m", "seed admission ledger");
        var mainHead = await GitAsync("rev-parse", "HEAD");

        // Create a PR touching only Pal.Gameplay.Inventory.UnitTests (pure-.NET L1 GameplayInventory).
        await GitAsync("switch", "-c", "feat/inv-l1");
        const string changedRel = "tests/Pal.Gameplay.Inventory.UnitTests/Sample.cs";
        var changedFull = Path.Combine(repo.RepoDir, changedRel);
        Directory.CreateDirectory(Path.GetDirectoryName(changedFull)!);
        File.AppendAllText(changedFull, "\n// L1 inventory change.\n");
        await GitAsync("add", "--", changedRel);
        await GitAsync("commit", "-m", "inventory unit change");
        var prHead = await GitAsync("rev-parse", "HEAD");
        await GitAsync("switch", "main");
        await GitAsync("merge", "--no-ff", "-m", "pr merge", "feat/inv-l1");
        var testedCommit = await GitAsync("rev-parse", "HEAD");

        const string repository = "fixture/project";
        const long prNumber = 42;
        const long targetRunId = 123;
        const int targetAttempt = 2;

        // Run real PR preflight on the merge commit to obtain a genuine L1 preflight receipt.
        var preEnv = repo.CreateMainJobEnv("preflight", testedCommit);
        preEnv["GITHUB_EVENT_NAME"] = "pull_request";
        preEnv["GITHUB_REF"] = $"refs/pull/{prNumber}/merge";
        preEnv["GITHUB_WORKFLOW_REF"] = $"{repository}/.github/workflows/ci.yml@refs/pull/{prNumber}/merge";
        preEnv["RUNNER_TEMP"] = repo.RootDir;
        preEnv["PAL_CI_CANCELLED"] = "false";
        File.WriteAllText(preEnv["GITHUB_EVENT_PATH"]!, JsonSerializer.Serialize(new
        {
            action = "synchronize", number = prNumber, label = new { name = "ci:full" },
            repository = new { full_name = repository },
            pull_request = new { @base = new { sha = mainHead }, head = new { sha = prHead }, labels = Array.Empty<object>() },
        }));
        var preOut = repo.CreateArtifactDir("l1-preflight");
        var preRes = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", preOut], repo.RepoDir, preEnv);
        Assert.True(preRes.ExitCode == 0, preRes.StdErr);
        var preOutputs = File.ReadAllLines(preEnv["GITHUB_OUTPUT"]!).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal("l1", preOutputs["ci_fast_path"]);
        Assert.Equal("true", preOutputs["ci_run_dotnet"]);
        Assert.Equal("false", preOutputs["ci_run_prepare"]);
        Assert.Equal("false", preOutputs["ci_run_game"]);

        var preBytes = File.ReadAllBytes(Path.Combine(preOut, "public", "run-summary.json"));
        var preSummary = JsonNode.Parse(preBytes)!;
        var omitUnit = scenario == "admitted-l1-missing-required-unit-rejects";
        var dotnetZip = BuildTargetedL1DotnetZip(preSummary, testedCommit, omitUnit);

        // Detach to clean main HEAD for default-branch ci-verify.
        await GitAsync("checkout", "--detach", mainHead);

        await using var server = new CiTrustedVerificationTests.LoopbackGitHubServer();
        var t0 = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
        server.AddJson($"/repos/{repository}/git/ref/heads/main", new { @object = new { sha = mainHead } });
        server.AddJson($"/repos/{repository}/pulls/{prNumber}", new
        {
            number = prNumber, state = "open", @base = new { @ref = "main", sha = mainHead },
            head = new { sha = prHead }, merge_commit_sha = testedCommit,
            labels = Array.Empty<object>(), created_at = t0.AddHours(-1),
            merged = false, merged_by = (object?)null,
        });
        server.AddJson($"/repos/{repository}/pulls/{admissionPr}", new
        {
            number = (long)admissionPr, state = "closed", @base = new { @ref = "main", sha = mainHead },
            head = new { sha = new string('6', 40) }, merge_commit_sha = admissionMergeSha,
            labels = Array.Empty<object>(), created_at = t0.AddDays(-1),
            merged = scenario != "admitted-l1-unmerged-pr-rejects-skip",
            merged_by = new { login = scenario == "admitted-l1-non-maintainer-merge-rejects-skip" ? "writer-only" : "fanxiao92" },
        });
        server.AddJson($"/repos/{repository}/collaborators/fanxiao92/permission", new { permission = "admin" });
        server.AddJson($"/repos/{repository}/collaborators/writer-only/permission", new { permission = "write" });
        server.AddJson($"/repos/{repository}/compare/{admissionMergeSha}...{mainHead}", new
        {
            status = "ahead", ahead_by = 1, behind_by = 0, merge_base_commit = new { sha = admissionMergeSha },
        });
        server.AddJson($"/repos/{repository}/actions/runs/{admissionRunId}/attempts/1", new
        {
            id = admissionRunId, run_attempt = 1, run_number = 90L, path = ".github/workflows/ci.yml",
            @event = "push", head_branch = "main", head_sha = admissionMergeSha, status = "completed",
            conclusion = "success", created_at = t0.AddDays(-1), updated_at = t0.AddDays(-1).AddMinutes(15),
            pull_requests = Array.Empty<object>(),
        });
        server.AddJson($"/repos/{repository}/actions/runs/{admissionRunId}/attempts/1/jobs?per_page=100", new
        {
            jobs = new[] { "preflight", "dotnet", "prepare", "game" }.Select((n, idx) => new
            {
                id = 800L + idx, name = n, status = "completed", conclusion = "success",
                started_at = t0.AddDays(-1), completed_at = t0.AddDays(-1).AddMinutes(5),
            }),
        });

        var targetRunObj = new
        {
            id = targetRunId, run_attempt = targetAttempt, run_number = 100L, path = ".github/workflows/ci.yml",
            @event = "pull_request", head_branch = "feat/inv-l1", head_sha = prHead, status = "completed",
            conclusion = "success", created_at = t0, updated_at = t0.AddMinutes(3),
            pull_requests = new[] { new { number = prNumber } },
        };
        server.AddJson($"/repos/{repository}/actions/runs/{targetRunId}/attempts/{targetAttempt}", targetRunObj);
        server.AddJson($"/repos/{repository}/actions/workflows/ci.yml/runs?event=pull_request&head_sha={prHead}&per_page=100",
            new { workflow_runs = new[] { targetRunObj } });
        server.AddJson($"/repos/{repository}/actions/runs/{targetRunId}/attempts/{targetAttempt}/jobs?per_page=100", new
        {
            jobs = new object[]
            {
                new { id = 1L, name = "preflight", status = "completed", conclusion = "success", started_at = t0, completed_at = t0.AddMinutes(1) },
                new { id = 2L, name = "dotnet", status = "completed", conclusion = "success", started_at = t0.AddMinutes(1), completed_at = t0.AddMinutes(2) },
                new { id = 3L, name = "prepare", status = "completed", conclusion = "skipped", started_at = (DateTimeOffset?)null, completed_at = (DateTimeOffset?)null },
                new { id = 4L, name = "game", status = "completed", conclusion = "skipped", started_at = (DateTimeOffset?)null, completed_at = (DateTimeOffset?)null },
            },
        });
        var preZip = ZipFiles(("run-summary.json", preBytes));
        server.AddBytes($"/repos/{repository}/actions/artifacts/501/zip", preZip, "application/zip");
        server.AddBytes($"/repos/{repository}/actions/artifacts/502/zip", dotnetZip, "application/zip");
        server.AddJson($"/repos/{repository}/actions/runs/{targetRunId}/artifacts?per_page=100", new
        {
            artifacts = new object[]
            {
                new { id = 501L, name = $"ci-preflight-{targetRunId}-{targetAttempt}", expired = false, size_in_bytes = preZip.Length },
                new { id = 502L, name = $"ci-dotnet-{targetRunId}-{targetAttempt}", expired = false, size_in_bytes = dotnetZip.Length },
            },
        });
        object[] timeline = scenario == "admitted-l1-monotone-ci-full-rejects-skip"
            ? [
                new { @event = "committed", created_at = t0.AddMinutes(-5), sha = prHead },
                new { @event = "labeled", created_at = t0.AddMinutes(-2), label = new { name = "ci:full" } },
                new { @event = "unlabeled", created_at = t0.AddMinutes(-1), label = new { name = "ci:full" } },
            ]
            : [new { @event = "committed", created_at = t0.AddMinutes(-5), sha = prHead }];
        server.AddJson($"/repos/{repository}/issues/{prNumber}/timeline?per_page=100", timeline);
        server.AddJson($"/repos/{repository}/pulls/{prNumber}/files?per_page=100", new[] { new { filename = changedRel, status = "modified" } });
        server.AddJson($"/repos/{repository}/compare/{mainHead}...{prHead}", new
        {
            status = "ahead", ahead_by = 1, behind_by = 0, merge_base_commit = new { sha = mainHead },
        });
        object[] openMiss = scenario == "admitted-l1-live-open-miss-escalates-to-l3"
            ? [new { number = 999, state = "open", labels = new[] { new { name = "ci:selection-miss" }, new { name = "ci:module:GameplayInventory" } } }]
            : [];
        server.AddJson($"/repos/{repository}/issues?state=open&labels=ci%3Aselection-miss&per_page=100", openMiss);
        server.AddFile($"/repos/{repository}/contents/{ledgerRel}?ref={mainHead}", ledgerBytes);

        var scenarioDir = Path.Combine(repo.RootDir, "verify-" + scenario);
        Directory.CreateDirectory(scenarioDir);
        var eventPath = Path.Combine(scenarioDir, "workflow_run.json");
        File.WriteAllText(eventPath, JsonSerializer.Serialize(new
        {
            action = "completed", repository = new { full_name = repository }, workflow_run = targetRunObj,
        }, WebJson));
        var outDir = Path.Combine(scenarioDir, "out");
        var env = new Dictionary<string, string?>
        {
            ["GITHUB_ACTIONS"] = "true",
            ["GITHUB_EVENT_NAME"] = "workflow_run",
            ["GITHUB_EVENT_PATH"] = eventPath,
            ["GITHUB_REPOSITORY"] = repository,
            ["GITHUB_WORKSPACE"] = repo.RepoDir,
            ["GITHUB_REF"] = "refs/heads/main",
            ["GITHUB_SHA"] = mainHead,
            ["GITHUB_WORKFLOW_REF"] = $"{repository}/.github/workflows/ci-trusted-verify.yml@refs/heads/main",
            ["GITHUB_WORKFLOW_SHA"] = mainHead,
            ["GITHUB_API_URL"] = server.BaseUrl,
            ["GITHUB_TOKEN"] = "ghs_test_l1_token",
            ["GITHUB_STEP_SUMMARY"] = Path.Combine(scenarioDir, "summary.md"),
            ["GITHUB_OUTPUT"] = Path.Combine(scenarioDir, "output.txt"),
            ["PAL_CI_CANCELLED"] = "false",
        };
        var res = await PalCliProcessRunner.RunInProcessAsync(["ci", "verify", "--out", outDir], repo.RepoDir, env);
        var summaryText = File.ReadAllText(Path.Combine(outDir, "run-summary.json"));
        if (expectPass)
        {
            Assert.True(res.ExitCode == 0, $"Expected pass for {scenario}, stderr: {res.StdErr}, summary: {summaryText}");
            Assert.Contains("prepare: exempt", summaryText);
            Assert.Contains("game: exempt", summaryText);
            var parsed = JsonNode.Parse(summaryText)!;
            var govStep = Assert.Single(parsed["steps"]!.AsArray(), s => s!["name"]!.GetValue<string>().StartsWith("Trusted recovery policy:", StringComparison.Ordinal))!;
            Assert.Equal("L1", govStep["enforcedLevel"]!.GetValue<string>());
        }
        else
        {
            Assert.Equal(1, res.ExitCode);
            Assert.Contains(expectedError, summaryText);
        }
    }

    internal static byte[] BuildTargetedL1DotnetZip(JsonNode preflightSummary, string testedCommit, bool omitInventoryUnit)
    {
        const string factClass = "Pal.Fixture.Tests.UnitTests";
        const string suite = "Pal.Game.Tests.WorldMenuAndConfirmTests";
        (string Check, string Assembly)[] allProjects =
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
            assemblySha256 = HashText("asm:" + p.Assembly),
            unresolved = 0,
            rows = p.Check == "game:*"
                ? (object[])[new { type = suite, method = "Plain", parameterized = false, categories = new[] { "Smoke" }, adapterId = (Guid?)null }]
                : [new { type = factClass, method = "Check", parameterized = false, categories = Array.Empty<string>(), adapterId = (Guid?)FactId(p.Assembly, factClass, "Check") }],
        }))!;

        var jobGuid = Guid.NewGuid();
        var summary = preflightSummary.DeepClone();
        var verification = summary["verification"]!;
        verification.AsObject().Remove("shadowPlan");
        verification["runId"] = jobGuid;
        verification["declaredRows"] = declarations;
        var plan = verification["plan"]!;
        plan["scope"] = "ci dotnet";
        plan["options"]!["coverage"] = true;
        summary["command"] = "ci dotnet";
        var steps = summary["steps"]!.AsArray();
        var binding = steps[0]!["ciBinding"]!;
        binding["job"] = "dotnet";
        binding["runId"] = jobGuid;
        var executed = verification["executed"]!.AsArray();
        executed.Add(JsonSerializer.SerializeToNode(new
        {
            id = "solution-build", durationSec = 1, status = "passed", exitCode = (int?)0,
            processes = Array.Empty<object>(), trx = (string?)null, trxSha256 = (string?)null,
            cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
        }));

        var files = new List<(string Path, byte[] Bytes)>();
        var trxFiles = summary["trxFiles"]!.AsArray();
        var totalCases = 0;

        if (!omitInventoryUnit)
        {
            const string asm = "Pal.Gameplay.Inventory.UnitTests";
            const string check = "inventory-unit";
            var testRunId = Guid.NewGuid();
            var testId = FactId(asm, factClass, "Check");
            var execId = Guid.NewGuid();
            var trxDoc = new XDocument(new XElement(Trx + "TestRun",
                new XAttribute("id", testRunId),
                new XElement(Trx + "Times", new XAttribute("start", "2026-12-31T10:00:00.0000000+00:00"), new XAttribute("finish", "2026-12-31T10:00:01.0000000+00:00")),
                new XElement(Trx + "TestDefinitions",
                    new XElement(Trx + "UnitTest",
                        new XAttribute("name", "Check"), new XAttribute("id", testId),
                        new XElement(Trx + "Execution", new XAttribute("id", execId)),
                        new XElement(Trx + "TestMethod", new XAttribute("codeBase", asm + ".dll"),
                            new XAttribute("className", factClass), new XAttribute("name", "Check")))),
                new XElement(Trx + "Results",
                    new XElement(Trx + "UnitTestResult",
                        new XAttribute("executionId", execId), new XAttribute("testId", testId),
                        new XAttribute("testName", $"{factClass}.Check"), new XAttribute("outcome", "Passed"),
                        new XAttribute("duration", "00:00:00.1000000"))),
                new XElement(Trx + "TestEntries",
                    new XElement(Trx + "TestEntry", new XAttribute("testId", testId), new XAttribute("executionId", execId))),
                new XElement(Trx + "ResultSummary", new XAttribute("outcome", "Completed"),
                    new XElement(Trx + "Counters",
                        new XAttribute("total", 1), new XAttribute("executed", 1),
                        new XAttribute("passed", 1), new XAttribute("failed", 0),
                        new XAttribute("notExecuted", 0)))));
            using var ms = new MemoryStream();
            trxDoc.Save(ms);
            var trxBytes = ms.ToArray();
            var trxDigest = Convert.ToHexString(SHA256.HashData(trxBytes));
            var trxRel = $"trx/{asm}.trx";
            files.Add((trxRel, trxBytes));
            trxFiles.Add(trxRel);
            totalCases = 1;
            steps.Add(JsonSerializer.SerializeToNode(new { name = asm, durationSec = 1, total = 1, passed = 1, failed = 0, skipped = 0 }));
            executed.Add(JsonSerializer.SerializeToNode(new
            {
                id = check, status = "passed", durationSec = 1, exitCode = 0,
                trx = trxRel, trxSha256 = trxDigest, originalTrxSha256 = HashText("orig:" + check),
                processes = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null,
                cases = new[] { new { name = $"{factClass}.Check", outcome = "Passed", durationSec = 0.1, testId = testId.ToString(), executionId = execId.ToString() } },
                rowEvidence = new
                {
                    runId = jobGuid, testedCommit, stepId = check, testRunId = testRunId.ToString(),
                    originalTrxSha256 = HashText("orig:" + check), trxSha256 = trxDigest,
                    completedFailure = false, linkedFactFailures = false, blameCompleted = false,
                    results = new[]
                    {
                        new
                        {
                            testId = testId.ToString(), executionId = execId.ToString(),
                            className = factClass, methodName = "Check", methodNameSha256 = HashText("Check"),
                            assertion = false, categories = (string[]?)null,
                        },
                    },
                },
            }));
        }

        plan["required"] = JsonSerializer.SerializeToNode(executed.Select(step => step!["id"]!.GetValue<string>()));
        summary["counts"] = JsonSerializer.SerializeToNode(new { total = totalCases, passed = totalCases, failed = 0, skipped = 0 });
        files.Insert(0, ("run-summary.json", Encoding.UTF8.GetBytes(summary.ToJsonString())));
        return ZipFiles([.. files]);
    }
}
