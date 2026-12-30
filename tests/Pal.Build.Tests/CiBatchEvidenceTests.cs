using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

// Only the clean synthetic checkout and preflight bytes are shared. Each case has its own downloads and outputs.
public sealed class CiBatchFixture : IAsyncLifetime
{
    internal FakeRepoFixture Repo { get; } = new();
    internal Dictionary<string, string?> Environment { get; private set; } = [];
    internal Dictionary<string, string> Outputs { get; private set; } = [];
    internal string Receipt { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var outside = Path.Combine(Repo.RepoDir, "tests/Pal.Game.Tests/Tests/OutsideSmokeTests.cs");
        FakeRepoFixture.WriteFile(outside, "namespace Pal.Game.Tests;\n[TestSuite][TestCategory(\"Battle\")] public class OutsideSmokeTests {}\n");
        FakeRepoFixture.WriteFile(outside + ".uid", "uid://outside\n");
        var initial = await CiPolicyContractTests.PrCheckoutAsync(Repo, "reopened", "src/Pal.BattleSolver/BattleSolver.cs");
        Environment = initial.Environment;
        Outputs = initial.Outputs;
        Receipt = initial.Receipt;
    }

    public Task DisposeAsync()
    {
        Repo.Dispose();
        return Task.CompletedTask;
    }
}

// Synthetic download only. No test host, engine or network is used to manufacture a real job receipt.
public sealed class CiBatchEvidenceTests(CiBatchFixture batch) : IClassFixture<CiBatchFixture>
{
    private static readonly (string Check, string Assembly)[] Projects =
    [
        ("core-unit", "Pal.Core.UnitTests"), ("gas-unit", "Pal.Gameplay.GAS.UnitTests"), ("inventory-unit", "Pal.Gameplay.Inventory.UnitTests"), ("narrative-unit", "Pal.Gameplay.Narrative.UnitTests"), ("tabledata-unit", "Pal.Gameplay.TableData.UnitTests"), ("analyzers-unit", "Pal.Analyzers.Tests"), ("build-unit", "Pal.Build.Tests"),
        ("extract-unit", "Pal.Extract.UnitTests"), ("solver-unit", "Pal.BattleSolver.UnitTests"),
        ("extract-integration", "Pal.Extract.IntegrationTests"), ("solver-integration", "Pal.BattleSolver.IntegrationTests"),
        ("prepare", "Pal.Prepare.Tests"), ("gas-godot", "Pal.Gameplay.GAS.GodotTests"), ("game:*", "Pal.Game.Tests"),
    ];
    private const string Suite = "Pal.Game.Tests.WorldMenuAndConfirmTests";
    private const string Outside = "Pal.Game.Tests.OutsideSmokeTests";
    private const string ExtractClass = "Pal.Extract.Tests.InspectCliTests";
    private const string ExtractCase = "Inspect_rejects_ambiguous_case_insensitive_names";
    private const string ExportClass = "Pal.Extract.Tests.ExportMapCliTests";
    private const string ExportCase = "Export_map_rejects_case_ambiguous_archives";
    private const string Collision = "extract-temp-case-collision-v1";
    private static readonly string[] OtherSmokeSuites =
    [
        "TitleDefaultLaunchAndResetTests", "WorldInputAndDialogueBoundaryTests", "WorldTouchAndMenuTests",
        "WorldDialogueHandoffTests", "WorldMenuInputOwnershipTests", "WorldCampaignHostTests",
        "WorldBattleVictoryHandoffTests", "WorldMovementSaveTests",
    ];
    private const string FactClass = "Pal.Fixture.Tests.UnitTests";
    private static readonly XNamespace Trx = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Digest(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
    private static Guid FactId(string assembly, string type, string method)
    {
        var id = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes($"{assembly}\0{type}\0{method}\0")));
        return new Guid(SHA1.HashData(Encoding.Unicode.GetBytes("executor://xunit/VsTestRunner3/netcore/" + id)).AsSpan(0, 16));
    }

    // This deliberately does not inspect the TRX. A single parameterized attribute has no :0 suffix.
    private static JsonNode Declarations(string problem) => JsonSerializer.SerializeToNode(Projects.Select(p => new
    {
        check = p.Check, assemblySha256 = Hash("assembly:" + p.Assembly),
        unresolved = problem == "shadow-unit-gap" && p.Check == "core-unit" || problem == "shadow-game-gap" && p.Check == "game:*" ? 1 : 0,
        rows = p.Check == "game:*" ? GameDeclarations(problem) :
            p.Check == "gas-godot" ? [new { type = "Pal.Gameplay.GAS.GodotTests.GasEditorPluginLifecycleTests", method = "Check", parameterized = false, categories = Array.Empty<string>(), adapterId = (Guid?)null }] :
            p.Check == "extract-integration" ? ExtractDeclarations(p.Assembly, problem) :
            new[] { Fact(p.Assembly, FactClass, "Check") },
    }))!;

    private static object Fact(string assembly, string type, string method) =>
        new { type, method, parameterized = false, categories = Array.Empty<string>(), adapterId = FactId(assembly, type, method) };

    private static object[] ExtractDeclarations(string assembly, string problem)
    {
        var regular = Fact(assembly, FactClass, "Check");
        var inspect = Fact(assembly, ExtractClass, ExtractCase);
        if (!problem.StartsWith("collision-", StringComparison.Ordinal)) return [regular, inspect];
        var rows = new[] { regular, inspect, Fact(assembly, ExportClass, ExportCase) }.Select(r => JsonSerializer.SerializeToNode(r)!).ToArray();
        if (problem != "collision-no-probe")
        {
            rows[problem == "collision-wrong-fact" ? 0 : 1]["platformException"] = Collision;
            rows[2]["platformException"] = Collision;
        }
        return rows;
    }

    private static object[] GameDeclarations(string problem)
    {
        object Declare(string type, string method, bool parameterized) => new
        {
            type, method, parameterized, categories = new[] { type == Outside || problem == "joint-category" && type == Suite ? "Battle" : "Smoke" },
            adapterId = (Guid?)null,
        };
        return [Declare(Suite, "Single", problem != "blame-valid"), Declare(Suite, "Plain", false), Declare(Suite, "Move:0", true),
            Declare(Suite, problem == "joint-gap" ? "Move:2" : "Move:1", true),
            .. OtherSmokeSuites.Select(name => Declare("Pal.Game.Tests." + name, "Plain", false)),
            .. Enumerable.Range(0, problem.StartsWith("shadow-", StringComparison.Ordinal) ? 28 : 0).Select(i => Declare(Outside, $"Move:{i}", true))];
    }

    private static JsonNode Project(string directory, string check, string assembly, Guid runId, string tested, string problem)
    {
        var game = check == "game:*";
        var gdunit = game || check == "gas-godot";
        var run = problem == "reused-test-run" && check is "core-unit" or "game:*"
            ? Guid.Parse("ee110444-f621-4e38-bcb1-f2e7779648e0") : Guid.NewGuid();
        (string Type, string Method)[] methods = game ?
            [(Suite, problem is "wrong-slot" or "joint-gap" ? "Move:2" : "Move:1"), (Suite, "Single"), (Suite, "Move:0"), (Suite, "Plain"),
                .. OtherSmokeSuites.Reverse().Select(name => ("Pal.Game.Tests." + name, "Plain"))] :
            check == "gas-godot" ? [("Pal.Gameplay.GAS.GodotTests.GasEditorPluginLifecycleTests", "Check")] :
            check == "extract-integration" ? [(ExtractClass, ExtractCase), (FactClass, "Check")] : [(FactClass, "Check")];
        var failedGame = game && problem.StartsWith("shadow-", StringComparison.Ordinal);
        if (failedGame) methods = [.. methods, .. Enumerable.Range(0, 28).Reverse().Select(i => (Outside, $"Move:{i}"))];
        var failedSolver = check == "solver-integration" && problem == "solver-only-failure";
        var noTiming = game && problem == "missing-duration";
        bool Fails(string type, string method) => failedSolver || failedGame &&
            (type == Suite && method == "Move:0" || type == Outside && method == "Move:1");
        var skip = check == "extract-integration" && problem == "self-authorized-skip";
        var collision = check == "extract-integration" && problem.StartsWith("collision-", StringComparison.Ordinal);
        if (collision) methods = [.. methods, (ExportClass, ExportCase)];
        var rows = methods.Select(m => new
        {
            testId = gdunit ? Guid.NewGuid() : FactId(assembly, m.Type, m.Method), executionId = Guid.NewGuid(),
            className = game && m.Method.Contains(':') ? m.Type + "." + m.Method.Split(':')[0] : m.Type, methodName = m.Method,
            // GdUnit 3.2.0 emits the same bare form for one argument and none. Keep the explicit-form
            // synthetic case too: only an independently proved argument form can fill a parameter slot.
            methodNameSha256 = Hash(game && (m.Method switch
            {
                "Plain" => problem == "extra-arguments" && m.Type == Suite,
                "Single" => problem is not ("bare-single" or "blame-valid"),
                _ => true,
            }) ? m.Method + " (sample)" : m.Method),
            assertion = Fails(m.Type, m.Method) && !(m.Type == Outside && problem == "shadow-nonassertion"),
            categories = !game || m.Type != Suite ? null :
                new[] { problem is "wrong-category" or "joint-category" ? "Battle" : "Smoke" },
        }).ToArray();
        string Outcome(string method) => skip && method == ExtractCase || collision && method != "Check" ? "NotExecuted" : "Passed";
        var outcomes = methods.Select(m => Fails(m.Type, m.Method) ? "Failed" : Outcome(m.Method)).ToArray();
        var passed = outcomes.Count(outcome => outcome == "Passed");
        var failures = outcomes.Count(outcome => outcome == "Failed");
        var definitions = new XElement(Trx + "TestDefinitions", rows.Reverse().Select(row =>
            new XElement(Trx + "UnitTest", new XAttribute("id", row.testId),
                new XElement(Trx + "Execution", new XAttribute("id", row.executionId)),
                new XElement(Trx + "TestMethod", new XAttribute("className", row.className), new XAttribute("name", row.methodName)))));
        var entries = new XElement(Trx + "TestEntries", rows.Select(row =>
            new XElement(Trx + "TestEntry", new XAttribute("testId", row.testId), new XAttribute("executionId", row.executionId))));
        if (game && problem == "extra-definition" || check == "core-unit" && problem == "extra-fact")
            definitions.Add(new XElement(Trx + "UnitTest", new XAttribute("id", Guid.NewGuid()),
                new XElement(Trx + "Execution", new XAttribute("id", Guid.NewGuid())),
                new XElement(Trx + "TestMethod", new XAttribute("className", game ? Suite : FactClass), new XAttribute("name", "Undeclared"))));
        if (game && problem == "extra-entry")
            entries.Add(new XElement(Trx + "TestEntry", new XAttribute("testId", Guid.NewGuid()), new XAttribute("executionId", Guid.NewGuid())));
        if (game && problem == "wrong-execution") definitions.Elements().First().Element(Trx + "Execution")!.SetAttributeValue("id", Guid.NewGuid());
        var xml = new XElement(Trx + "TestRun", new XAttribute("id", run),
            new XElement(Trx + "Results", rows.Select((row, index) => new XElement(Trx + "UnitTestResult",
                new XAttribute("testName", "Decoy"), new XAttribute("testId", row.testId), new XAttribute("executionId", row.executionId),
                new XAttribute("outcome", outcomes[index]), noTiming && index == 0 ? null : new XAttribute("duration", "00:00:00.001")))), definitions, entries,
            new XElement(Trx + "ResultSummary", new XAttribute("outcome", failures > 0 ? "Failed" : "Completed"),
                new XElement(Trx + "Counters", new XAttribute("total", rows.Length), new XAttribute("executed", passed + failures),
                    new XAttribute("passed", passed), new XAttribute("failed", failures), new XAttribute("notExecuted", 0))));
        if (collision)
        {
            var notices = new XElement(Trx + "RunInfos", rows.Reverse().Where(r => r.methodName != "Check").Select(r =>
                new XElement(Trx + "RunInfo", new XAttribute("outcome", "Warning"), new XAttribute("testId", r.testId),
                    new XAttribute("executionId", problem == "collision-swapped" ? rows[1].executionId : r.executionId))));
            if (problem == "collision-extra") notices.Add(new XElement(Trx + "RunInfo", new XAttribute("outcome", "Warning")));
            if (problem == "collision-missing") notices.Elements().First().Remove();
            xml.Element(Trx + "ResultSummary")!.Add(notices);
        }
        var blame = problem == "blame-wrong-project" ? check == "prepare" : game && problem.StartsWith("blame-", StringComparison.Ordinal);
        if (blame && problem != "blame-missing")
        {
            var notice = new XElement(Trx + "RunInfo", new XAttribute("outcome", "Warning"),
                new XElement(Trx + "Text", problem == "blame-other" ? "other" : "PAL_GAME_BLAME_COMPLETE"));
            xml.Element(Trx + "ResultSummary")!.Add(new XElement(Trx + "RunInfos", notice, problem == "blame-duplicate" ? notice : null));
            if (problem == "blame-counter") xml.Element(Trx + "ResultSummary")!.Element(Trx + "Counters")!.SetAttributeValue("warning", 1);
        }
        if (game && problem == "notice") xml.Element(Trx + "ResultSummary")!.Add(new XElement(Trx + "RunInfos",
            new XElement(Trx + "RunInfo", new XAttribute("outcome", "Unknown"))));
        if (game && problem == "public-arguments") definitions.Elements().First().Element(Trx + "TestMethod")!.SetAttributeValue("name", "Plain (hidden)");
        var trx = $"trx/{assembly}.trx";
        var path = Path.Combine(directory, trx);
        xml.Save(path);
        var digest = Digest(path);
        var original = Hash("original:" + check);
        var phases = check == "prepare" && problem == "partial-import" ? ["godot-import:src/Pal.Game"] :
            check == "gas-godot" ? ["godot-import:tests/Pal.Gameplay.GAS.GodotTests"] :
            game || check == "prepare" ? new[] { "godot-import:src/Pal.Game", "godot-import:tests/Pal.Game.Tests" } : Array.Empty<string>();
        var project = JsonSerializer.SerializeToNode(new
        {
            id = check, status = "passed", durationSec = 1, exitCode = 0, trx, trxSha256 = digest, originalTrxSha256 = original,
            processes = phases.Select(phase => new { phase, exitCode = 0 }), error = (string?)null, failedPhase = (string?)null,
            cases = rows.Select((row, index) => new { name = "Decoy", outcome = outcomes[index], durationSec = noTiming && index == 0 ? (double?)null : 0.001, row.testId, row.executionId }),
            rowEvidence = new { runId, testedCommit = tested, stepId = check, testRunId = run, originalTrxSha256 = original,
                trxSha256 = digest, completedFailure = false, linkedFactFailures = !game && problem == "linked-failure", results = rows },
        })!;
        if (failures > 0)
        {
            project["status"] = "failed";
            project["exitCode"] = 1;
            project["error"] = "InvalidOperationException";
            project["rowEvidence"]!["completedFailure"] = true;
        }
        if (blame && problem != "blame-unbound") project["rowEvidence"]!["blameCompleted"] = true;
        if (skip) project["rowEvidence"]!["results"]![0]!["platformException"] = "case-insensitive";
        if (collision)
        {
            project["rowEvidence"]!["results"]![0]!["platformException"] = Collision;
            if (problem != "collision-no-marker") project["rowEvidence"]!["results"]![2]!["platformException"] = Collision;
            if (problem == "collision-on-pass") project["rowEvidence"]!["results"]![1]!["platformException"] = Collision;
        }
        return project;
    }

    private static JsonNode Job(string job, string download, JsonNode first, string problem)
    {
        var directory = Path.Combine(download, $"ci-{job}-123-2");
        Directory.CreateDirectory(Path.Combine(directory, "trx"));
        var summary = first.DeepClone();
        var verification = summary["verification"]!;
        verification.AsObject().Remove("shadowPlan");
        var runId = Guid.NewGuid();
        verification["runId"] = runId;
        var tested = verification["testedCommit"]!.GetValue<string>();
        var plan = verification["plan"]!;
        plan["scope"] = "ci " + job;
        summary["command"] = "ci " + job;
        plan["options"]!["coverage"] = job == "dotnet";
        var steps = summary["steps"]!.AsArray();
        var binding = steps[0]!["ciBinding"]!;
        binding["job"] = job;
        binding["runId"] = runId;
        var executed = verification["executed"]!.AsArray();
        var files = summary["trxFiles"]!.AsArray();
        var total = 0;
        var skipped = 0;
        var failed = 0;
        if (job == "dotnet")
        {
            verification["declaredRows"] = Declarations(problem);
            var inventory = verification["declaredRows"]!.AsArray();
            if (problem is "shadow-unit-absent" or "missing-root") inventory.RemoveAt(0);
            if (problem == "shadow-duplicate-root") inventory.Insert(0, inventory[0]!.DeepClone());
            if (problem == "shadow-swapped-root")
            {
                var firstRoot = inventory[0]!;
                inventory.RemoveAt(0);
                inventory.Insert(1, firstRoot);
            }
            if (problem == "native-exit") summary["nativeExitCode"] = 1;
            executed.Add(JsonSerializer.SerializeToNode(new { id = "check-ledger", durationSec = 1, status = "passed", exitCode = (int?)null,
                processes = new[] { "export-capability-ledger", "export-asset-consumption-ledger" }.Select(phase => new { phase, exitCode = 0 }),
                trx = (string?)null, trxSha256 = (string?)null, cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null }));
            executed.Add(JsonSerializer.SerializeToNode(new { id = "check-tabledata", durationSec = 1, status = "passed", exitCode = (int?)null,
                processes = new[] { "luban-check-run1", "luban-check-run2" }.Select(phase => new { phase, exitCode = 0 }),
                trx = (string?)null, trxSha256 = (string?)null, cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null }));
        }
        else
        {
            executed.Clear();
            steps.Add(JsonSerializer.SerializeToNode(new { name = "Build: resource lint", durationSec = 1 }));
        }
        executed.Add(JsonSerializer.SerializeToNode(new { id = job == "dotnet" ? "solution-build" : "resource-lint", durationSec = 1,
            status = "passed", exitCode = 0, processes = Array.Empty<object>(), trx = (string?)null, trxSha256 = (string?)null,
            cases = Array.Empty<object>(), error = (string?)null, failedPhase = (string?)null }));
        foreach (var (check, assembly) in Projects.Where(p => (p.Check switch { "prepare" => "prepare", "gas-godot" or "game:*" => "game", _ => "dotnet" }) == job))
        {
            var project = Project(directory, check, assembly, runId, tested, problem);
            var count = project["cases"]!.AsArray().Count;
            var notRun = project["cases"]!.AsArray().Count(c => c!["outcome"]!.GetValue<string>() == "NotExecuted");
            total += count;
            skipped += notRun;
            executed.Add(project);
            files.Add(project["trx"]!.GetValue<string>());
            var failures = project["cases"]!.AsArray().Count(c => c!["outcome"]!.GetValue<string>() == "Failed");
            failed += failures;
            steps.Add(JsonSerializer.SerializeToNode(new { name = assembly, durationSec = 1, total = count, passed = count - notRun - failures, failed = failures, skipped = notRun }));
        }
        if (job == "dotnet" && problem == "joint-ledger") executed.Remove(executed.Single(s => s!["id"]!.GetValue<string>() == "check-ledger"));
        plan["required"] = JsonSerializer.SerializeToNode(executed.Select(step => step!["id"]!.GetValue<string>()));
        summary["counts"] = JsonSerializer.SerializeToNode(new { total, passed = total - skipped - failed, failed, skipped });
        if (failed > 0)
        {
            summary["status"] = "failed";
            summary["exitCode"] = 1;
            summary["errorMsg"] = "private-sentinel";
            verification["unverified"] = new JsonArray(executed.Last()!["id"]!.GetValue<string>());
        }
        var file = Path.Combine(directory, "run-summary.json");
        File.WriteAllText(file, summary.ToJsonString());
        if (failed > 0) return JsonSerializer.SerializeToNode(new { result = "failure", outputs = new { ci_failure_sha256 = Digest(file) } })!;
        return JsonSerializer.SerializeToNode(new { result = "success", outputs = new { ci_run_id = runId, ci_summary_sha256 = Digest(file) } })!;
    }

    [Fact]
    public async Task Shadow_TwoModules_UnionHitDoesNotClearStandaloneMissOrSupplyTiming()
    {
        using var repo = new FakeRepoFixture();
        var pr = await CiPolicyContractTests.PrCheckoutAsync(repo, "synchronize", "src/Pal.BattleSolver/BattleSolver.cs", "tests/Pal.Extract.UnitTests/Sample.cs");
        var first = JsonNode.Parse(File.ReadAllText(pr.Receipt))!;
        foreach (var problem in new[] { "solver-only-failure", "missing-duration" })
        {
            var download = Path.Combine(repo.RootDir, problem);
            var preflight = Directory.CreateDirectory(Path.Combine(download, "ci-preflight-123-2"));
            File.Copy(pr.Receipt, Path.Combine(preflight.FullName, "run-summary.json"));
            var needs = new JsonObject { ["preflight"] = JsonSerializer.SerializeToNode(new { result = "success", outputs = pr.Outputs }) };
            foreach (var job in new[] { "dotnet", "prepare", "game" }) needs[job] = Job(job, download, first, problem);
            var env = new Dictionary<string, string?>(pr.Environment)
            {
                ["GITHUB_JOB"] = "ci-shadow", ["PAL_CI_NEEDS"] = needs.ToJsonString(),
                ["GITHUB_STEP_SUMMARY"] = Path.Combine(repo.RootDir, problem + ".md"),
                ["GITHUB_OUTPUT"] = Path.Combine(repo.RootDir, problem + ".outputs"),
            };
            var output = repo.CreateArtifactDir(problem);
            var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "shadow", "--from", download, "--out", output], repo.RepoDir, env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "ci-shadow.json")))!;
            Assert.Equal("L2", report["candidate"]!["level"]!.GetValue<string>());
            var modules = report["modules"]!.AsArray().ToDictionary(m => m!["module"]!.GetValue<string>(), m => m!);
            Assert.Equal(["BattleSolver", "Extract"], modules.Keys.Order(StringComparer.Ordinal));
            foreach (var module in modules.Values)
            {
                Assert.Equal("retain-full", module["review"]!.GetValue<string>());
                Assert.Contains("independent-sources-unavailable", module["gaps"]!.ToString());
                Assert.Contains("Category_Smoke", module["sets"]!.ToString());
            }
            var cases = report["cases"]!;
            if (problem == "missing-duration")
            {
                Assert.Equal("compared", report["status"]!.GetValue<string>());
                Assert.Null(cases["observedCaseSec"]);
                Assert.Null(report["cost"]!["unionProjection"]!["estimatedOmittedCaseSec"]);
                Assert.All(modules.Values, module => Assert.Null(module["benefit"]!["matchedCaseSec"]));
                continue;
            }
            Assert.Equal("unverified", report["status"]!.GetValue<string>());
            Assert.True(cases["failedInside"]!.GetValue<int>() == 1, report["actual"]!["diagnostics"]!.ToString());
            Assert.Equal(0, cases["possibleMisses"]!.GetValue<int>());
            var failedId = FactId("Pal.BattleSolver.IntegrationTests", FactClass, "Check");
            var key = Hash($"solver-integration/{FactClass}/Check/{failedId:N}");
            Assert.Equal(key, Assert.Single(modules["Extract"]["misses"]!["counterexamples"]!["keySha256"]!.AsArray())!.GetValue<string>());
            Assert.Empty(modules["BattleSolver"]["misses"]!["counterexamples"]!["keySha256"]!.AsArray());
        }
    }

    [Theory]
    [InlineData("shadow-complete", 1, 1, 0)]
    [InlineData("shadow-unit-gap", 1, 1, 0)]
    [InlineData("shadow-unit-absent", 1, 1, 0)]
    [InlineData("shadow-duplicate-root", 0, 0, 2)]
    [InlineData("shadow-swapped-root", 0, 0, 2)]
    [InlineData("shadow-cancelled-prepare", 1, 1, 0)]
    [InlineData("shadow-game-gap", 0, 0, 2)]
    [InlineData("shadow-nonassertion", 1, 0, 1)]
    [InlineData("shadow-fingerprint", 0, 0, 0)]
    [InlineData("shadow-plan-failed", 0, 0, 0)]
    public async Task Shadow_PreservesOnlyIndependentlyVerifiableFailures(string problem, int hits, int misses, int uncertain)
    {
        var fixture = batch.Repo;
        var download = Path.Combine(fixture.RootDir, problem);
        var preflight = Path.Combine(download, "ci-preflight-123-2");
        Directory.CreateDirectory(preflight);
        var receipt = Path.Combine(preflight, "run-summary.json");
        var first = JsonNode.Parse(File.ReadAllText(batch.Receipt))!;
        var outputs = new Dictionary<string, string>(batch.Outputs);
        if (problem is "shadow-fingerprint" or "shadow-plan-failed")
        {
            if (problem == "shadow-plan-failed") first["verification"]!["shadowPlan"] = JsonSerializer.SerializeToNode(new
                { level = (string?)null, candidateSha256 = (string?)null, failedStage = "SetExpansion" });
            else first["verification"]!["shadowPlan"]!["candidateSha256"] = Hash("other plan");
            File.WriteAllText(receipt, first.ToJsonString());
            outputs["ci_summary_sha256"] = Digest(receipt);
        }
        else File.Copy(batch.Receipt, receipt);
        var needs = new JsonObject { ["preflight"] = JsonSerializer.SerializeToNode(new { result = "success", outputs }) };
        foreach (var job in new[] { "dotnet", "prepare", "game" }) needs[job] = Job(job, download, first, problem);
        if (problem == "shadow-cancelled-prepare") needs["prepare"] = new JsonObject { ["result"] = "cancelled" };
        var env = new Dictionary<string, string?>(batch.Environment)
        {
            ["GITHUB_JOB"] = "ci-shadow", ["PAL_CI_NEEDS"] = needs.ToJsonString(),
            ["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, problem + ".md"),
            ["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, problem + ".outputs"),
        };
        var output = fixture.CreateArtifactDir(problem);
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "shadow", "--from", download, "--out", output], fixture.RepoDir, env);
        Assert.True(result.ExitCode == 0, result.StdErr);
        var path = Path.Combine(output, "ci-shadow.json");
        var text = File.ReadAllText(path);
        var markdown = File.ReadAllText(env["GITHUB_STEP_SUMMARY"]!);
        Assert.DoesNotContain("private-sentinel", text + markdown);
        Assert.DoesNotContain(Outside, text + markdown);
        Assert.Contains(Digest(path), markdown);
        Assert.Equal("shadow_sha256=" + Digest(path), File.ReadAllText(env["GITHUB_OUTPUT"]!).Trim());
        var report = JsonNode.Parse(text)!;
        if (problem is "shadow-fingerprint" or "shadow-plan-failed")
        {
            Assert.Equal("plan-generation-failed", report["status"]!.GetValue<string>());
            Assert.Equal(problem == "shadow-fingerprint" ? "Fingerprint" : "SetExpansion", report["stage"]!.GetValue<string>());
            Assert.Null(report["cases"]);
            return;
        }
        Assert.Equal("unverified", report["status"]!.GetValue<string>());
        var cases = report["cases"]!;
        Assert.True(hits == cases["failedInside"]!.GetValue<int>(), $"{problem}: {report["actual"]!["diagnostics"]} {report["unverifiedRoots"]}");
        Assert.Equal(misses, cases["possibleMisses"]!.GetValue<int>());
        Assert.Equal(uncertain, cases["uncertainFailures"]!.GetValue<int>());
        Assert.Null(cases["proposedOmissions"]);
        Assert.Equal("retain-full", Assert.Single(report["modules"]!.AsArray())!["review"]!.GetValue<string>());
        if (problem is "shadow-unit-gap" or "shadow-unit-absent") Assert.Contains("core-unit", report["unverifiedRoots"]!.ToString());
        if (misses == 0) return;
        // Definitions and execution are in opposite order. The omitted row is past both preview limits.
        var key = Hash($"game:*/{Outside}/Move:1");
        var index = cases["index"]!.AsArray();
        Assert.Contains(index.Skip(24), row => row!["keySha256"]?.GetValue<string>() == key);
        var miss = Assert.Single(cases["failures"]!.AsArray(), row => row!["classification"]!.GetValue<string>() == "possible-miss");
        Assert.Equal(key, miss!["keySha256"]!.GetValue<string>());
        Assert.Contains(key, report["modules"]![0]!["misses"]!["counterexamples"]!.ToString());
    }

    internal static async Task RunExtractSkipScenarioAsync(FakeRepoFixture fixture, string variant, bool expected)
    {
        var directory = Path.Combine(fixture.RootDir, "extract-skip-" + variant);
        Directory.CreateDirectory(Path.Combine(directory, "trx"));
        var project = Project(directory, "extract-integration", "Pal.Extract.IntegrationTests", Guid.NewGuid(), new string('a', 40), "collision-valid");
        var source = Path.GetFullPath(Path.Combine(directory, project["trx"]!.GetValue<string>()));
        var xml = XElement.Load(source);
        const string reason = "Case-colliding files cannot coexist on this filesystem.";
        foreach (var row in xml.Descendants(Trx + "UnitTestResult").Where(r => (string?)r.Attribute("outcome") == "NotExecuted"))
            row.Add(new XElement(Trx + "Output", new XElement(Trx + "ErrorInfo", new XElement(Trx + "Message", reason))));
        if (variant == "wrong-reason") xml.Descendants(Trx + "Message").First().Value += " private-sentinel";
        var notices = xml.Descendants(Trx + "RunInfos").Single();
        foreach (var info in notices.Elements())
        {
            var unit = xml.Descendants(Trx + "UnitTest").Single(u => (string?)u.Attribute("id") == (string?)info.Attribute("testId"));
            var method = unit.Element(Trx + "TestMethod")!;
            if (variant != "prelinked")
            {
                info.Attribute("testId")!.Remove();
                info.Attribute("executionId")!.Remove();
            }
            info.Add(new XElement(Trx + "Text", $"[xUnit.net 00:00:03.30]     {method.Attribute("className")!.Value}.{method.Attribute("name")!.Value} [SKIP]"));
        }
        if (variant == "mixed") notices.Add(new XElement(Trx + "RunInfo", new XAttribute("outcome", "Warning")));
        if (variant == "wrong-method") notices.Descendants(Trx + "Text").First().Value = $"[xUnit.net 00:00:03.30]     {ExtractClass}.{ExtractCase} [SKIP]";
        xml.Save(source);
        var output = fixture.CreateArtifactDir("extract-skip-" + variant);
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_TRX_SRC"] = source, ["GITHUB_STEP_SUMMARY"] = Path.Combine(directory, "dotnet.md"),
            }));
        Assert.True(result.ExitCode == 0, result.StdErr);
        var published = Path.Combine(output, "public");
        var json = File.ReadAllText(Path.Combine(published, "run-summary.json"));
        var text = File.ReadAllText(Path.Combine(published, "trx/Pal.Extract.IntegrationTests.trx"));
        Assert.DoesNotContain(reason, text + json);
        Assert.DoesNotContain("private-sentinel", text + json);
        Assert.DoesNotContain("[SKIP]", text + json);
        var steps = JsonNode.Parse(json)!["verification"]!["executed"]!.AsArray();
        var marked = steps.Where(s => s!["rowEvidence"] != null).SelectMany(s => s!["rowEvidence"]!["results"]!.AsArray()
            .Where(r => r!["platformException"]?.GetValue<string>() == Collision).Select(r => s["id"]!.GetValue<string>())).ToArray();
        Assert.Equal(expected ? new[] { "extract-integration", "extract-integration" } : [], marked);
        var bound = XElement.Parse(text).Descendants(Trx + "RunInfo").Where(i => i.Attribute("testId") != null).ToArray();
        Assert.Equal(expected ? 2 : 0, bound.Length);
        Assert.All(bound, i => Assert.NotNull(i.Attribute("executionId")));
    }

    [Theory]
    [InlineData("valid", "passed")]
    [InlineData("wrong-workflow", "failed")]
    [InlineData("wrong-workflow-sha", "failed")]
    [InlineData("cancelled", "failed")]
    [InlineData("partial-import", "failed")]
    [InlineData("swapped", "failed")]
    [InlineData("bare-single", "failed")]
    [InlineData("extra-arguments", "failed")]
    [InlineData("wrong-slot", "failed")]
    [InlineData("joint-gap", "failed")]
    [InlineData("joint-ledger", "failed")]
    [InlineData("missing-root", "failed")]
    [InlineData("reused-test-run", "failed")]
    [InlineData("notice", "failed")]
    [InlineData("blame-valid", "passed")]
    [InlineData("blame-duplicate", "failed")]
    [InlineData("blame-other", "failed")]
    [InlineData("blame-missing", "failed")]
    [InlineData("blame-unbound", "failed")]
    [InlineData("blame-wrong-project", "failed")]
    public Task Gate_RequiresFourMatchingJobsAndExactDefinitionLinks(string problem, string expected) =>
        RunGateScenarioAsync(batch, problem, expected);

    internal static async Task RunGateScenarioAsync(CiBatchFixture batch, string problem, string expected)
    {
        var fixture = batch.Repo;
        var download = Path.Combine(fixture.RootDir, "download-" + problem);
        var preflight = Path.Combine(download, "ci-preflight-123-2");
        Directory.CreateDirectory(preflight);
        File.Copy(batch.Receipt, Path.Combine(preflight, "run-summary.json"));
        var env = new Dictionary<string, string?>(batch.Environment);
        var first = JsonNode.Parse(File.ReadAllText(batch.Receipt))!;
        var needs = new JsonObject { ["preflight"] = JsonSerializer.SerializeToNode(new { result = "success", outputs = batch.Outputs }) };
        foreach (var job in new[] { "dotnet", "prepare", "game" }) needs[job] = Job(job, download, first, problem);
        if (problem == "wrong-workflow") env["GITHUB_WORKFLOW_REF"] = "fixture/project/.github/workflows/other.yml@refs/pull/42/merge";
        if (problem == "wrong-workflow-sha") env["GITHUB_WORKFLOW_SHA"] = new string('e', 40);
        if (problem == "cancelled") env["PAL_CI_CANCELLED"] = "true";
        if (problem == "swapped") needs["game"] = needs["prepare"]!.DeepClone();
        env["PAL_CI_NEEDS"] = needs.ToJsonString();
        env["GITHUB_JOB"] = "ci-gate";
        env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, problem + ".md");
        env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, problem + ".outputs");
        var output = fixture.CreateArtifactDir("gate-" + problem);
        // Keep the primary valid path exercising the full CLI subprocess boundary; run remaining matrix branches in-process.
        var result = problem == "valid"
            ? await PalCliProcessRunner.RunCliAsync(["ci", "gate", "--from", download, "--out", output], fixture.RepoDir, env)
            : await PalCliProcessRunner.RunInProcessAsync(["ci", "gate", "--from", download, "--out", output], fixture.RepoDir, env);
        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")))!;
        Assert.True(result.ExitCode == (expected == "passed" ? 0 : 1), $"{problem}: {result.StdErr} {summary["steps"]}");
        Assert.Equal(expected, summary["status"]!.GetValue<string>());
        var published = Path.Combine(output, "public", "run-summary.json");
        Assert.Equal([published], Directory.GetFiles(Path.Combine(output, "public"), "*", SearchOption.AllDirectories));
        Assert.Equal([$"{expected} 1", $"{Digest(published)}  run-summary.json"], File.ReadAllLines(Path.Combine(output, "ci-upload.sha256")));
        Assert.False(File.Exists(env["GITHUB_OUTPUT"]));
        var markdown = File.ReadAllText(env["GITHUB_STEP_SUMMARY"]!);
        if (expected == "passed")
        {
            if (problem == "collision-valid")
            {
                Assert.Equal(25, summary["counts"]!["passed"]!.GetValue<int>());
                Assert.Equal(2, summary["counts"]!["skipped"]!.GetValue<int>());
                Assert.Contains("平台例外 2", markdown);
                var partial = await PreviewAsync();
                Assert.Equal("unverified", partial["status"]!.GetValue<string>());
                Assert.Equal(2, partial["cases"]!["outcomes"]!["Skipped"]!.GetValue<int>());
                Assert.Null(partial["cases"]!["proposedOmissions"]);
                return;
            }
            Assert.Equal(26, summary["counts"]!["passed"]!.GetValue<int>());
            Assert.Contains("上游证据核验通过", markdown);
            Assert.Null(summary["verification"]);
            Assert.Empty(summary["trxFiles"]!.AsArray());

            var report = await PreviewAsync();
            Assert.Equal("compared", report["status"]!.GetValue<string>());
            Assert.Equal("L2", report["candidate"]!["level"]!.GetValue<string>());
            Assert.Equal(26, report["cases"]!["matchedKeys"]!.GetValue<int>());
            // BattleSolver (with prepare reverse closure) plus Smoke's core, analyzer and build checks. Twelve Game rows overlap both sets.
            var selection = report["candidate"]!["selections"]!.AsArray();
            Assert.Equal(["Category_Smoke", "Smoke", "analyzers-unit", "build-unit", "core-unit", "prepare", "solver-integration", "solver-unit"],
                selection.Select(s => s!["set"]!.GetValue<string>()).Order(StringComparer.Ordinal));
            Assert.Equal(18, report["cases"]!["candidateKeys"]!.GetValue<int>());
            foreach (var set in new[] { "Smoke", "Category_Smoke" })
            {
                var entry = report["sets"]!.AsArray().Single(s => s!["set"]!.GetValue<string>() == set)!;
                Assert.Equal(12, entry["expected"]!.GetValue<int>());
                Assert.Equal(12, entry["observed"]!.GetValue<int>());
                Assert.Equal("game:Category_Smoke|Smoke", entry["declaredCheck"]!.GetValue<string>());
            }
        }
        else
        {
            Assert.DoesNotContain("上游证据核验通过", markdown);
            Assert.Contains("未通过", markdown);
            Assert.Contains(problem switch
            {
                "wrong-workflow" or "wrong-workflow-sha" => "ActionsContext",
                "cancelled" => "Cancelled", "swapped" or "native-exit" => "artifact-receipt", "partial-import" => "bound-replay",
                "joint-ledger" => "artifact-receipt",
                "reused-test-run" => "bound-replay",
                "wrong-category" or "joint-category" => "CollectionMismatch",
                "collision-wrong-fact" or "missing-root" => "MissingCollectionProof",
                "self-authorized-skip" => "UnsupportedSkip", "joint-gap" or "bare-single" => "MissingCollectionProof", _ => "collection-match",
            }, summary["steps"]!.ToString());
            if (problem is "joint-category" or "wrong-category" or "wrong-slot" or "bare-single" or "self-authorized-skip")
            {
                var report = await PreviewAsync();
                Assert.Equal("unverified", report["status"]!.GetValue<string>());
                Assert.Null(report["cases"]!["proposedOmissions"]);
                if (problem == "self-authorized-skip") Assert.Equal(1, report["cases"]!["outcomes"]!["Skipped"]!.GetValue<int>());
                else Assert.Equal(problem is "wrong-slot" or "bare-single" ? 1 : 4, report["cases"]!["unresolvedRows"]!.GetValue<int>());
            }
        }

        // The very same four artifacts may be compared but must not give the shadow job a gate receipt.
        async Task<JsonNode> PreviewAsync()
        {
            env["GITHUB_JOB"] = "ci-shadow";
            env["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, problem + "-shadow.md");
            env["GITHUB_OUTPUT"] = Path.Combine(fixture.RootDir, problem + "-shadow.outputs");
            var shadow = fixture.CreateArtifactDir("shadow-" + problem);
            var preview = problem == "valid"
                ? await PalCliProcessRunner.RunCliAsync(["ci", "shadow", "--from", download, "--out", shadow], fixture.RepoDir, env)
                : await PalCliProcessRunner.RunInProcessAsync(["ci", "shadow", "--from", download, "--out", shadow], fixture.RepoDir, env);
            Assert.True(preview.ExitCode == 0, preview.StdErr);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(shadow, "ci-shadow.json")))!;
            Assert.Equal("retain-full", Assert.Single(report["modules"]!.AsArray())!["review"]!.GetValue<string>());
            Assert.Equal("observe-only-retain-full", report["policy"]!.GetValue<string>());
            Assert.Equal("preview", JsonNode.Parse(File.ReadAllText(Path.Combine(shadow, "run-summary.json")))!["status"]!.GetValue<string>());
            Assert.False(File.Exists(Path.Combine(shadow, "ci-upload.sha256")));
            return report;
        }
    }
}

public sealed class CiBatchEvidenceGateTailTests(CiBatchFixture batch) : IClassFixture<CiBatchFixture>
{
    [Theory]
    [InlineData("blame-counter", "failed")]
    [InlineData("public-arguments", "failed")]
    [InlineData("wrong-category", "failed")]
    [InlineData("joint-category", "failed")]
    [InlineData("native-exit", "failed")]
    [InlineData("linked-failure", "failed")]
    [InlineData("self-authorized-skip", "failed")]
    [InlineData("collision-valid", "passed")]
    [InlineData("collision-no-probe", "failed")]
    [InlineData("collision-wrong-fact", "failed")]
    [InlineData("collision-extra", "failed")]
    [InlineData("collision-missing", "failed")]
    [InlineData("collision-swapped", "failed")]
    [InlineData("collision-no-marker", "failed")]
    [InlineData("collision-on-pass", "failed")]
    [InlineData("wrong-execution", "failed")]
    [InlineData("extra-definition", "failed")]
    [InlineData("extra-entry", "failed")]
    [InlineData("extra-fact", "failed")]
    public Task Gate_RequiresFourMatchingJobsAndExactDefinitionLinks_Tail(string problem, string expected) =>
        CiBatchEvidenceTests.RunGateScenarioAsync(batch, problem, expected);
}

public sealed class CiExtractSkipRepoFixture : IAsyncLifetime
{
    internal FakeRepoFixture Repo { get; } = new();

    public async Task InitializeAsync()
    {
        await Repo.InitializeVerificationRepositoryAsync();
        TestOrchestrationTests.WriteFakeSmartDotnet(Repo);
    }

    public Task DisposeAsync()
    {
        Repo.Dispose();
        return Task.CompletedTask;
    }
}

public sealed class CiExtractSkipTests(CiExtractSkipRepoFixture shared) : IClassFixture<CiExtractSkipRepoFixture>
{
    [Theory]
    [InlineData("exact", true)]
    [InlineData("wrong-reason", false)]
    [InlineData("mixed", false)]
    [InlineData("wrong-method", false)]
    [InlineData("prelinked", false)]
    public Task ExtractSkip_ProjectOnlyLinkedFactWarnings(string variant, bool expected) =>
        CiBatchEvidenceTests.RunExtractSkipScenarioAsync(shared.Repo, variant, expected);
}
