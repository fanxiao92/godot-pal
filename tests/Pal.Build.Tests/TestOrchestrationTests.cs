using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public abstract partial class TestOrchestrationTestBase
{
    protected const string PinnedGodotVersion = "4.7.2.stable.mono.official.ed1daf0bf";

    protected const string PassingTrxXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            <UnitTestResult testName="Pal.Tests.PassingCase" outcome="Passed" duration="00:00:00.100" />
          </Results>
          <ResultSummary outcome="Completed">
            <Counters total="1" executed="1" passed="1" failed="0" error="0" timeout="0" aborted="0" />
          </ResultSummary>
        </TestRun>
        """;

    protected const string FailingTrxXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            <UnitTestResult testName="Pal.Tests.FailingCase" outcome="Failed" duration="00:00:00.200">
              <Output>
                <ErrorInfo>
                  <Message>Boom assertion failed</Message>
                </ErrorInfo>
              </Output>
            </UnitTestResult>
          </Results>
          <ResultSummary outcome="Failed">
            <Counters total="1" executed="1" passed="0" failed="1" error="0" timeout="0" aborted="0" />
          </ResultSummary>
        </TestRun>
        """;

    protected const string SampleCoberturaXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <coverage>
          <packages>
            <package name="Pal.Core" line-rate="0.854" branch-rate="0.721" />
          </packages>
        </coverage>
        """;

    protected const string E2ERunSettingsXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <RunSettings>
          <RunConfiguration>
            <MaxCpuCount>1</MaxCpuCount>
            <TestSessionTimeout>900000</TestSessionTimeout>
            <TreatNoTestsAsError>true</TreatNoTestsAsError>
          </RunConfiguration>
          <GdUnit4>
            <CompileProcessTimeout>180000</CompileProcessTimeout>
            <GodotConnectTimeout>15000</GodotConnectTimeout>
          </GdUnit4>
        </RunSettings>
        """;

    protected const string ValidConsumedAssetsJson = """
        {
          "formatVersion": 1,
          "categories": {
            "fbp": { "2": 3 },
            "uiSlice": { "0": 2, "18": 1, "40": 1, "44": 2, "66": 1, "69": 4 }
          },
          "uiSpriteSummary": {
            "litCount": 6,
            "totalTrackedFrames": 71,
            "unlitFrames": [1, 2]
          }
        }
        """;
}

public sealed class TestOrchestrationTests : TestOrchestrationTestBase
{

    [Theory]
    [InlineData("full")]
    [InlineData("affected")]
    public async Task FullVerification_StopsAtBrokenBoundaryWithoutStartingBuildOrTests(string command)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var solverProj = Path.Combine(fixture.RepoDir, "src", "Pal.BattleSolver", "Pal.BattleSolver.csproj");
        FakeRepoFixture.WriteFile(solverProj,
            File.ReadAllText(solverProj).Replace("../Pal.Core/Pal.Core.csproj", "../Pal.Game/Pal.Game.csproj", StringComparison.Ordinal));
        fixture.WriteFakeDotnet(1);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", command, "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[guardrail:project-reference]", result.StdErr);
        Assert.Empty(fixture.ReadCalls());
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var run = doc.RootElement.GetProperty("verification");
        Assert.Equal("L3", run.GetProperty("plan").GetProperty("level").GetString());
        var step = Assert.Single(run.GetProperty("executed").EnumerateArray());
        Assert.Equal("unit-boundary", step.GetProperty("id").GetString());
        Assert.Equal("failed", step.GetProperty("status").GetString());
        Assert.Contains("game:*", run.GetProperty("unverified").ToString());
    }

    [Theory]
    [InlineData("full")]
    [InlineData("affected")]
    public async Task FullVerification_RunsEachGuardAndSuiteOnceWithIndependentBuildAndLint(string command)
    {
        using var fixture = new FakeRepoFixture();
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var godot = WriteFakeGodot(fixture);
        SeedWarmGodotImportCache(fixture.RepoDir);
        var trx = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trx, PassingTrxXml);
        var output = fixture.CreateArtifactDir();
        var args = new List<string> { "test", command, "--godot-path", godot, "--out", output };
        if (command == "affected") args.Add("--all");
        var result = await PalCliProcessRunner.RunCliAsync(args, fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trx,
            ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
        }));
        Assert.True(result.ExitCode == 0, result.StdErr);
        var calls = fixture.ReadCalls();
        Assert.Single(calls, c => c.Contains("export-capability-ledger"));
        Assert.Single(calls, c => c.Contains("export-asset-consumption-ledger"));
        Assert.Single(calls, c => c.StartsWith("dotnet build") && c.Contains("GodotPal.sln"));
        Assert.Single(calls, c => c.StartsWith("dotnet build") && c.Contains("WarningsAsErrors=PAL0007") && c.Contains("Lint.targets"));
        var suites = new[] { "Pal.Analyzers.Tests", "Pal.Core.UnitTests", "Pal.Gameplay.GAS.UnitTests", "Pal.Gameplay.Inventory.UnitTests", "Pal.Gameplay.Narrative.UnitTests", "Pal.Gameplay.TableData.UnitTests", "Pal.Gameplay.GAS.GodotTests", "Pal.Extract.UnitTests", "Pal.BattleSolver.UnitTests", "Pal.Build.Tests", "Pal.Extract.IntegrationTests", "Pal.BattleSolver.IntegrationTests", "Pal.Prepare.Tests", "Pal.Game.Tests" };
        foreach (var suite in suites)
            Assert.Single(calls, c => c.StartsWith("dotnet test") && c.Contains(suite + ".csproj"));
        var game = Assert.Single(calls, c => c.StartsWith("dotnet test") && c.Contains("Pal.Game.Tests.csproj"));
        Assert.Contains("TestCategory!=RealAssets", game);
        Assert.Contains("TestCategory!=E2E", game);
        Assert.DoesNotContain("--blame-hang-timeout", game);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal("passed", summary.GetProperty("status").GetString());
        Assert.Equal(suites.Length, summary.GetProperty("trxFiles").GetArrayLength());
        var run = summary.GetProperty("verification");
        Assert.Equal(sha, run.GetProperty("testedCommit").GetString());
        Assert.Empty(run.GetProperty("unverified").EnumerateArray());
        var executed = run.GetProperty("executed").EnumerateArray().ToArray();
        Assert.Equal(21, executed.Length);
        Assert.Equal(21, executed.Select(x => x.GetProperty("id").GetString()).Distinct().Count());
        Assert.All(executed, x => Assert.Equal("passed", x.GetProperty("status").GetString()));
    }

    [Theory]
    [InlineData("test", "check-arch", 1)]
    [InlineData("ci", "dotnet", 11)]
    [InlineData("ci", "prepare", 1)]
    [InlineData("ci", "game", 2)]
    public async Task VerificationProfiles_KeepScopedResponsibilitiesAndNeverReuseOtherJobs(string group, string command, int suites)
    {
        using var fixture = new FakeRepoFixture();
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var trx = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trx, PassingTrxXml);
        var args = new List<string> { group, command };
        if (command is "prepare" or "game")
        {
            Directory.CreateDirectory(Path.Combine(fixture.RepoDir, "src/Pal.Game/.godot"));
            Directory.CreateDirectory(Path.Combine(fixture.RepoDir, "tests/Pal.Game.Tests/.godot"));
            args.AddRange(["--godot-path", WriteFakeGodot(fixture)]);
        }
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync([.. args, "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trx,
            ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
            ["GITHUB_STEP_SUMMARY"] = null,
        }));
        Assert.True(result.ExitCode == 0, result.StdErr);
        var calls = fixture.ReadCalls();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal(suites, summary.GetProperty("trxFiles").GetArrayLength());
        var run = summary.GetProperty("verification");
        Assert.Equal(sha, run.GetProperty("testedCommit").GetString());
        Assert.Equal($"{group} {command}", run.GetProperty("plan").GetProperty("scope").GetString());
        Assert.Empty(run.GetProperty("unverified").EnumerateArray());
        Assert.Equal(command == "dotnet" ? 8 : 0, calls.Count(c => c.Contains("--collect:XPlat Code Coverage")));
        Assert.DoesNotContain(calls, c => c.Contains("Pal.Build.Tests") && c.Contains("--collect:XPlat Code Coverage"));
        Assert.Equal(command is "check-arch" or "dotnet" ? 1 : 0, calls.Count(c => c.StartsWith("dotnet build") && c.Contains("GodotPal.sln")));
        if (command == "dotnet")
        {
            var dotnetTests = calls.Where(c => c.StartsWith("dotnet test")).ToArray();
            Assert.Equal(11, dotnetTests.Length);
            Assert.All(dotnetTests, c => Assert.Contains("--no-build", c, StringComparison.Ordinal));
            Assert.Equal(8, dotnetTests.Count(c => c.Contains("DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Include=[", StringComparison.Ordinal)));
        }
        Assert.Equal(command is "game" or "prepare", calls.Any(c => c.Contains("Lint.targets")));
        if (command is "game" or "prepare")
        {
            var lint = run.GetProperty("executed").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "resource-lint");
            Assert.Equal(0, lint.GetProperty("exitCode").GetInt32());
        }
        Assert.Equal(command is "check-arch" or "dotnet", calls.Any(c => c.Contains("export-capability-ledger")));
        if (command is "check-arch" or "dotnet")
        {
            var ledger = run.GetProperty("executed").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "check-ledger");
            var exports = ledger.GetProperty("processes").EnumerateArray().ToArray();
            Assert.Equal(["export-capability-ledger", "export-asset-consumption-ledger"], exports.Select(x => x.GetProperty("phase").GetString()));
            Assert.All(exports, x => Assert.Equal(0, x.GetProperty("exitCode").GetInt32()));
        }
        if (command == "game")
        {
            var gameTests = calls.Where(c => c.StartsWith("dotnet test")).ToArray();
            Assert.Equal(2, gameTests.Length);
            Assert.All(gameTests, c => Assert.Contains("--blame-hang-timeout 2m", c));
        }
        if (command == "check-arch")
        {
            for (var stage = 1; stage <= 5; stage++) Assert.Contains($"[check-arch {stage}/5]", result.StdOut);
            Assert.Contains("PASS check-arch:", result.StdOut);
        }
        if (group == "ci")
        {
            Assert.Equal(suites, Directory.GetFiles(Path.Combine(output, "junit"), "*.xml").Length);
            Assert.Contains(sha, File.ReadAllText(Path.Combine(output, "summary.md")));
        }
    }

    [Fact]
    public async Task ColdGameImport_LintsOncePerCommandIncludingStandaloneImport()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        foreach (var project in new[] { "src/Pal.Game", "tests/Pal.Game.Tests" })
            FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, project, "project.godot"), "config_version=5\n");
        WriteFakeSmartDotnet(fixture);
        var godot = WriteFakeGodot(fixture);
        var trx = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trx, PassingTrxXml);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trx,
            ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
            ["GITHUB_STEP_SUMMARY"] = null,
        });
        foreach (var (group, command) in new[] { ("ci", "game"), ("godot", "import") })
        {
            var before = fixture.ReadCalls().Count;
            var result = await PalCliProcessRunner.RunInProcessAsync([group, command, "--godot-path", godot, "--out", fixture.CreateArtifactDir(command)], fixture.RepoDir, env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            var calls = fixture.ReadCalls().Skip(before).ToArray();
            Assert.Equal(2, calls.Count(c => c.Contains("--import")));
            Assert.Single(calls, c => c.Contains("Lint.targets"));
        }
    }

    [Fact]
    public async Task CiPreflight_LocalSummaryFailureCannotAppendPassToActions()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var output = fixture.CreateArtifactDir();
        // Fail during publication, after the fresh-directory check has already succeeded.
        WriteFakeSmartDotnet(fixture);
        var actions = Path.Combine(fixture.RootDir, "actions.md");
        File.WriteAllText(actions, "earlier step\n");
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["GITHUB_STEP_SUMMARY"] = actions, ["PAL_FAKE_BLOCK_SUMMARY"] = Path.Combine(output, "summary.md"),
            }));
        Assert.False(Directory.Exists(Path.Combine(output, "public")));
        Assert.False(File.Exists(Path.Combine(output, "ci-upload.sha256")));
        Assert.Equal(1, result.ExitCode);
        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")))!;
        Assert.Equal("error", summary["status"]!.GetValue<string>());
        Assert.Equal(1, summary["exitCode"]!.GetValue<int>());
        var published = File.ReadAllText(actions);
        Assert.StartsWith("earlier step", published);
        Assert.DoesNotContain("PASS", published);
        Assert.Contains("FAIL", published);
        Assert.Contains(summary["errorMsg"]!.GetValue<string>(), published);
        Assert.DoesNotContain(fixture.RootDir, published + result.StdErr);
    }

    public enum SampleMode { First, Second }

    [Theory]
    [InlineData(1, null, SampleMode.First, 1.125f, 1.5d, new byte[] { 0, 255 }, new[] { "PrivateFilterSentinel", "" })]
    [InlineData(65535, -4, null, -0.5f, 0d, new byte[] { }, new string[] { }, true)]
    public Task CiDotnet_DeclaresTypedInlineRows(ushort word, int? number, SampleMode? mode, float single, double real,
        byte[] bytes, string[] strings, bool flag = false) =>
        AssertAdapterRowAsync(nameof(CiDotnet_DeclaresTypedInlineRows), [(int)word, number, mode, single, real, bytes, strings, flag]);

    [Theory]
    [InlineData()]
    [InlineData("PrivateFilterSentinel", "extra")]
    public Task CiDotnet_DeclaresPackedStrings(params string[] args) =>
        AssertAdapterRowAsync(nameof(CiDotnet_DeclaresPackedStrings), [args]);

    private static async Task AssertAdapterRowAsync(string name, object?[] arguments)
    {
        // Independent oracle: serialize only these fixed inputs with the pinned xUnit package, not the production codec.
        var encoded = Xunit.Sdk.SerializationHelper.Serialize(arguments);
        var type = typeof(TestOrchestrationTests);
        var fields = $"{type.Assembly.GetName().Name}\0{type.FullName}\0{name}\0{encoded}\0";
        var unique = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(fields)));
        var adapter = Encoding.Unicode.GetBytes("executor://xunit/VsTestRunner3/netcore/" + unique);
        var expected = new Guid(System.Security.Cryptography.SHA1.HashData(adapter).AsSpan(0, 16));
        var rows = (await BuildDeclarationsAsync()).GetProperty("rows").EnumerateArray().Where(row => row.GetProperty("method").GetString() == name).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Single(rows, row => row.GetProperty("adapterId").GetGuid() == expected && row.GetProperty("parameterized").GetBoolean());
    }

    private static async Task<JsonElement> BuildDeclarationsAsync()
    {
        using var fixture = new FakeRepoFixture();
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        File.AppendAllText(Path.Combine(fixture.RepoDir, ".git/info/exclude"), "\nbin/\n");
        var dll = typeof(TestOrchestrationTests).Assembly.Location;
        var compiled = Path.Combine(fixture.RepoDir, "tests/Pal.Build.Tests/bin/Debug/net10.0/Pal.Build.Tests.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(compiled)!);
        File.Copy(dll, compiled);
        var env = fixture.CreateMainJobEnv("dotnet", sha);
        env["PAL_FAKE_TEST_EXIT"] = "7";
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir, env);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Pal.Core.UnitTests", Assert.Single(fixture.ReadCalls(), line => line.StartsWith("dotnet test")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var run = doc.RootElement.GetProperty("verification");
        Assert.Contains("build-unit", run.GetProperty("unverified").ToString());
        var inventories = run.GetProperty("declaredRows").EnumerateArray().ToArray();
        Assert.Equal(14, inventories.Length);
        var inventory = Assert.Single(inventories, item => item.GetProperty("check").GetString() == "build-unit");
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dll))), inventory.GetProperty("assemblySha256").GetString());
        Assert.All(inventories.Where(item => item.GetProperty("check").GetString() != "build-unit"), item =>
        {
            Assert.Empty(item.GetProperty("rows").EnumerateArray());
            Assert.True(item.GetProperty("unresolved").GetInt32() > 0);
        });
        Assert.Equal(0, inventory.GetProperty("unresolved").GetInt32());
        Assert.DoesNotContain("PrivateFilterSentinel", inventory.ToString());
        Assert.False(File.Exists(env["GITHUB_OUTPUT"]) && File.ReadAllText(env["GITHUB_OUTPUT"]!).Contains("ci_run_id="));
        return inventory.Clone();
    }

    [Fact]
    public async Task CiDotnet_DeclaresBuildCasesBeforeExecutionUsingThePinnedAdapterIds()
    {
        var rows = (await BuildDeclarationsAsync()).GetProperty("rows").EnumerateArray().ToArray();
        Guid[] Ids(string method) => rows.Where(r => r.GetProperty("method").GetString() == method)
            .Select(r => r.GetProperty("adapterId").GetGuid()).Order().ToArray();
        // Golden IDs from the pinned runner's TRX, not executionId, a display name or this run's results.
        Assert.Equal(Guid.Parse("ac7d71ce-618d-9994-a6b3-f0fa435d49e3"), Assert.Single(Ids(nameof(CiDotnet_SummaryPublicationFailureCannotLeavePassingRunSummary))));
        Assert.Equal(new[] { Guid.Parse("2bd25fbe-5040-fe40-dba5-e008465c65e6"), Guid.Parse("d933dabb-602c-e9f5-61f0-1fe0af61ccaf") },
            Ids(nameof(CiDotnet_LedgerExportFailurePreservesPhaseAndChildExitWithoutStartingTests)));
        Assert.Equal(new[] { Guid.Parse("2e649d06-2996-3fbe-6b54-9db644d73834"), Guid.Parse("97ad0967-8b97-9c9e-d59a-891d711f726a") },
            Ids(nameof(DirectFilter_ReportsOnlyTheSelectedProjectAndNeverPublishesTheExpression)));
        Assert.Equal(new[] { Guid.Parse("07d679d6-25af-0842-1c19-85f0fcc47bc6"), Guid.Parse("c959a31c-4782-3b08-52ac-5cb4f8dd05ba") },
            Ids(nameof(CiEvidence_PreservesMalformedOrFailedTrxWithoutPublishingRawDiagnostics)));
        var invalidArgs = Ids(nameof(SolveBattleCommandTests.SolveBattle_InvalidArgs_FailBeforeDotnet_AndPersistErrorSummary));
        Assert.Equal(16, invalidArgs.Length);
        Assert.Equal(16, invalidArgs.Distinct().Count());
    }

    [Fact]
    public async Task CiDotnet_DeclaresGasUnitFixedDependencyEnumInlineRows_AndRejectsUnlistedAssemblies()
    {
        using var fixture = new FakeRepoFixture();
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        File.AppendAllText(Path.Combine(fixture.RepoDir, ".git/info/exclude"), "\nbin/\n");

        var binDir = Path.Combine(fixture.RepoDir, "tests/Pal.Gameplay.GAS.UnitTests/bin/Debug/net10.0");
        Directory.CreateDirectory(binDir);

        // Build minimal Pal.Gameplay.GAS.dll defining Pal.Gameplay.GAS.GasFailureReason (Int32-backed enum)
        var gasEnumType = SaveMinimalInt32EnumAssembly(
            Path.Combine(binDir, "Pal.Gameplay.GAS.dll"),
            "Pal.Gameplay.GAS",
            "Pal.Gameplay.GAS.GasFailureReason");
        var foreignEnumType = SaveMinimalInt32EnumAssembly(
            Path.Combine(binDir, "Untrusted.External.dll"),
            "Untrusted.External",
            "Untrusted.External.ForeignMode");

        var testDllPath = Path.Combine(binDir, "Pal.Gameplay.GAS.UnitTests.dll");
        SaveMinimalGasUnitTestsAssembly(testDllPath, gasEnumType, foreignEnumType: null);

        var env = fixture.CreateMainJobEnv("dotnet", sha);
        env["PAL_FAKE_TEST_EXIT"] = "7";
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir, env);
        Assert.Equal(1, result.ExitCode);

        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json"))))
        {
            var inventories = doc.RootElement.GetProperty("verification").GetProperty("declaredRows").EnumerateArray().ToArray();
            var gas = Assert.Single(inventories, item => item.GetProperty("check").GetString() == "gas-unit");
            Assert.Equal(0, gas.GetProperty("unresolved").GetInt32());
            var rows = gas.GetProperty("rows").EnumerateArray().ToArray();
            Assert.Equal(9, rows.Length);

            Guid[] Ids(string method) => rows.Where(r => r.GetProperty("method").GetString() == method)
                .Select(r => r.GetProperty("adapterId").GetGuid()).Order().ToArray();

            // Golden IDs from the pinned xUnit 2.9.3 / VsTestRunner3 TRX for GasResultTests.
            Assert.Equal(
                new[]
                {
                    Guid.Parse("0885f3c9-951b-34c7-a0b4-d5dc8723b03c"),
                    Guid.Parse("12006a85-a09b-f1a5-0634-a454316de87c"),
                    Guid.Parse("8be184a3-6aa4-2e8b-ffb8-3475844b8840"),
                    Guid.Parse("9d483b82-d7d5-0496-5d44-44486e9d8e9f"),
                    Guid.Parse("e95aed11-75ec-7145-0533-81ecdcd7020b"),
                },
                Ids("GasResult_Failure_PreservesReasonAndMessage"));
            Assert.Equal(
                new[]
                {
                    Guid.Parse("4f9d9f54-4150-2af9-bc38-771cc52f55c6"),
                    Guid.Parse("a0f01a2e-cc1b-a785-a78f-90a3723d7e53"),
                },
                Ids("GasResult_Failure_WithNoneOrUndefinedReason_ThrowsArgumentException"));
            Assert.Equal(
                new[]
                {
                    Guid.Parse("1920d939-136b-b84a-8be5-bf46df1fc3f7"),
                    Guid.Parse("671d44bf-ebf5-3cf0-f111-178c98136fad"),
                },
                Ids("GrantResult_Failure_WithNoneOrUndefinedReason_ThrowsArgumentException"));
        }

        // Unlisted external assembly enums must never be opened or resolved.
        SaveMinimalGasUnitTestsAssembly(testDllPath, gasEnumType, foreignEnumType);
        var output2 = fixture.CreateArtifactDir("unlisted");
        var result2 = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output2], fixture.RepoDir, env);
        Assert.Equal(1, result2.ExitCode);

        using (var doc2 = JsonDocument.Parse(File.ReadAllText(Path.Combine(output2, "run-summary.json"))))
        {
            var inventories = doc2.RootElement.GetProperty("verification").GetProperty("declaredRows").EnumerateArray().ToArray();
            var gas = Assert.Single(inventories, item => item.GetProperty("check").GetString() == "gas-unit");
            Assert.Equal(1, gas.GetProperty("unresolved").GetInt32());
            Assert.Equal(9, gas.GetProperty("rows").GetArrayLength());
        }
    }

    [Fact]
    public async Task CiDotnet_DeclaresInventoryUnitFixedDependencyEnumInlineRows()
    {
        using var fixture = new FakeRepoFixture();
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        File.AppendAllText(Path.Combine(fixture.RepoDir, ".git/info/exclude"), "\nbin/\n");

        var binDir = Path.Combine(fixture.RepoDir, "tests/Pal.Gameplay.Inventory.UnitTests/bin/Debug/net10.0");
        Directory.CreateDirectory(binDir);

        var invEnumType = SaveMinimalInt32EnumAssembly(
            Path.Combine(binDir, "Pal.Gameplay.Inventory.dll"),
            "Pal.Gameplay.Inventory",
            "Pal.Gameplay.Inventory.InventoryFailureReason");

        var testDllPath = Path.Combine(binDir, "Pal.Gameplay.Inventory.UnitTests.dll");
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Pal.Gameplay.Inventory.UnitTests"), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Pal.Gameplay.Inventory.UnitTests.dll");
        var suite = module.DefineType("Pal.Gameplay.Inventory.UnitTests.InventoryResultTests", TypeAttributes.Public | TypeAttributes.Sealed);
        var theoryCtor = typeof(TheoryAttribute).GetConstructor(Type.EmptyTypes)!;
        var inlineCtor = typeof(InlineDataAttribute).GetConstructor([typeof(object[])])!;
        var method = suite.DefineMethod("InventoryOperationResult_Failure_PreservesReasonAndMessage", MethodAttributes.Public, typeof(void), [invEnumType]);
        method.DefineParameter(1, ParameterAttributes.None, "reason");
        method.GetILGenerator().Emit(OpCodes.Ret);
        method.SetCustomAttribute(theoryCtor, [0x01, 0x00, 0x00, 0x00]);
        const string invEnumSerialized = "Pal.Gameplay.Inventory.InventoryFailureReason, Pal.Gameplay.Inventory, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
        foreach (var value in new[] { 1, 2, 3 })
            method.SetCustomAttribute(inlineCtor, BuildSingleEnumInlineDataBlob(invEnumSerialized, value));
        suite.CreateType();
        assembly.Save(testDllPath);

        var env = fixture.CreateMainJobEnv("dotnet", sha);
        env["PAL_FAKE_TEST_EXIT"] = "7";
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir, env);
        Assert.Equal(1, result.ExitCode);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var inventories = doc.RootElement.GetProperty("verification").GetProperty("declaredRows").EnumerateArray().ToArray();
        var inv = Assert.Single(inventories, item => item.GetProperty("check").GetString() == "inventory-unit");
        Assert.Equal(0, inv.GetProperty("unresolved").GetInt32());
        Assert.Equal(3, inv.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task CiDotnet_DeclaresNarrativeUnitFixedDependencyEnumInlineRows()
    {
        using var fixture = new FakeRepoFixture();
        var sha = await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        File.AppendAllText(Path.Combine(fixture.RepoDir, ".git/info/exclude"), "\nbin/\n");

        var binDir = Path.Combine(fixture.RepoDir, "tests/Pal.Gameplay.Narrative.UnitTests/bin/Debug/net10.0");
        Directory.CreateDirectory(binDir);

        var narEnumType = SaveMinimalInt32EnumAssembly(
            Path.Combine(binDir, "Pal.Gameplay.Narrative.dll"),
            "Pal.Gameplay.Narrative",
            "Pal.Gameplay.Narrative.NarrativeDiagnosticSeverity");

        var testDllPath = Path.Combine(binDir, "Pal.Gameplay.Narrative.UnitTests.dll");
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Pal.Gameplay.Narrative.UnitTests"), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Pal.Gameplay.Narrative.UnitTests.dll");
        var suite = module.DefineType("Pal.Gameplay.Narrative.UnitTests.NarrativeDiagnosticTests", TypeAttributes.Public | TypeAttributes.Sealed);
        var theoryCtor = typeof(TheoryAttribute).GetConstructor(Type.EmptyTypes)!;
        var inlineCtor = typeof(InlineDataAttribute).GetConstructor([typeof(object[])])!;
        var method = suite.DefineMethod("NarrativeDiagnostic_PreservesSeverity", MethodAttributes.Public, typeof(void), [narEnumType]);
        method.DefineParameter(1, ParameterAttributes.None, "severity");
        method.GetILGenerator().Emit(OpCodes.Ret);
        method.SetCustomAttribute(theoryCtor, [0x01, 0x00, 0x00, 0x00]);
        const string narEnumSerialized = "Pal.Gameplay.Narrative.NarrativeDiagnosticSeverity, Pal.Gameplay.Narrative, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
        foreach (var value in new[] { 0, 1, 2 })
            method.SetCustomAttribute(inlineCtor, BuildSingleEnumInlineDataBlob(narEnumSerialized, value));
        suite.CreateType();
        assembly.Save(testDllPath);

        var env = fixture.CreateMainJobEnv("dotnet", sha);
        env["PAL_FAKE_TEST_EXIT"] = "7";
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir, env);
        Assert.Equal(1, result.ExitCode);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var inventories = doc.RootElement.GetProperty("verification").GetProperty("declaredRows").EnumerateArray().ToArray();
        var nar = Assert.Single(inventories, item => item.GetProperty("check").GetString() == "narrative-unit");
        Assert.Equal(0, nar.GetProperty("unresolved").GetInt32());
        Assert.Equal(3, nar.GetProperty("rows").GetArrayLength());
    }

    private static Type SaveMinimalInt32EnumAssembly(string dllPath, string assemblyName, string fullEnumName)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule(assemblyName + ".dll");
        var enumType = module.DefineType(fullEnumName, TypeAttributes.Public | TypeAttributes.Sealed, typeof(Enum));
        enumType.DefineField("value__", typeof(int), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName);
        var created = enumType.CreateType();
        assembly.Save(dllPath);
        return created;
    }

    private static void SaveMinimalGasUnitTestsAssembly(string dllPath, Type gasEnumType, Type? foreignEnumType)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Pal.Gameplay.GAS.UnitTests"), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Pal.Gameplay.GAS.UnitTests.dll");
        var suite = module.DefineType("Pal.Gameplay.GAS.UnitTests.GasResultTests", TypeAttributes.Public | TypeAttributes.Sealed);
        var theoryCtor = typeof(TheoryAttribute).GetConstructor(Type.EmptyTypes)!;
        var inlineCtor = typeof(InlineDataAttribute).GetConstructor([typeof(object[])])!;

        void AddEnumTheory(string methodName, Type enumType, string serializedEnumType, params int[] values)
        {
            var method = suite.DefineMethod(methodName, MethodAttributes.Public, typeof(void), [enumType]);
            method.DefineParameter(1, ParameterAttributes.None, "reason");
            method.GetILGenerator().Emit(OpCodes.Ret);
            method.SetCustomAttribute(theoryCtor, [0x01, 0x00, 0x00, 0x00]);
            foreach (var value in values)
                method.SetCustomAttribute(inlineCtor, BuildSingleEnumInlineDataBlob(serializedEnumType, value));
        }

        const string gasEnumSerialized = "Pal.Gameplay.GAS.GasFailureReason, Pal.Gameplay.GAS, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
        AddEnumTheory("GasResult_Failure_PreservesReasonAndMessage", gasEnumType, gasEnumSerialized, 1, 2, 3, 4, 5);
        AddEnumTheory("GasResult_Failure_WithNoneOrUndefinedReason_ThrowsArgumentException", gasEnumType, gasEnumSerialized, 0, 999);
        AddEnumTheory("GrantResult_Failure_WithNoneOrUndefinedReason_ThrowsArgumentException", gasEnumType, gasEnumSerialized, 0, 999);

        if (foreignEnumType != null)
        {
            const string foreignEnumSerialized = "Untrusted.External.ForeignMode, Untrusted.External, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
            AddEnumTheory("Foreign_Enum_Must_Stay_Unresolved", foreignEnumType, foreignEnumSerialized, 0);
        }

        suite.CreateType();
        assembly.Save(dllPath);
    }

    private static byte[] BuildSingleEnumInlineDataBlob(string serializedEnumType, int value)
    {
        var blob = new BlobBuilder();
        blob.WriteUInt16(1); // prolog
        blob.WriteInt32(1); // params object[] length = 1
        blob.WriteByte((byte)SerializationTypeCode.Enum);
        blob.WriteSerializedString(serializedEnumType);
        blob.WriteInt32(value);
        blob.WriteUInt16(0); // named arguments count = 0
        return blob.ToArray();
    }

    [Fact]
    public async Task CiDotnet_SummaryPublicationFailureCannotLeavePassingRunSummary()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var trx = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trx, PassingTrxXml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output, "--json"], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_TRX_SRC"] = trx,
                ["GITHUB_STEP_SUMMARY"] = fixture.RootDir, // A directory cannot receive the Markdown append.
            }));
        Assert.Equal(1, result.ExitCode);
        var path = Path.Combine(output, "run-summary.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var summary = doc.RootElement;
        Assert.Equal("error", summary.GetProperty("status").GetString());
        Assert.Equal(1, summary.GetProperty("exitCode").GetInt32());
        Assert.Equal(11, summary.GetProperty("trxFiles").GetArrayLength());
        Assert.Contains("summary", summary.GetProperty("errorMsg").GetString());
        Assert.Contains($"PAL_SUMMARY_JSON={path}", result.StdOut);
        Assert.DoesNotContain(fixture.RootDir, result.StdErr + summary.GetProperty("errorMsg").GetString());
        var local = File.ReadAllText(Path.Combine(output, "summary.md"));
        Assert.DoesNotContain("PASS", local);
        Assert.Contains("FAIL", local);
        Assert.Contains(summary.GetProperty("errorMsg").GetString()!, local);
    }

    [Fact]
    public async Task ColdGameImport_ReportsFailedImportWithoutStartingTests()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "src/Pal.Game/project.godot"), "config_version=5\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests/Pal.Gameplay.GAS.GodotTests/project.godot"), "config_version=5\n");
        WriteFakeSmartDotnet(fixture);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "game", "--godot-path", WriteFakeGodot(fixture, 23), "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
            }));
        Assert.Equal(1, result.ExitCode);
        Assert.Single(fixture.ReadCalls(), c => c.Contains("--import"));
        Assert.DoesNotContain(fixture.ReadCalls(), c => c.StartsWith("dotnet test"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var step = doc.RootElement.GetProperty("verification").GetProperty("executed").EnumerateArray().Last();
        Assert.Equal("godot-import:tests/Pal.Gameplay.GAS.GodotTests", step.GetProperty("failedPhase").GetString());
        Assert.Equal(23, step.GetProperty("exitCode").GetInt32());
        Assert.Contains("exit 23", File.ReadAllText(Path.Combine(output, "summary.md")));
    }

    [Fact]
    public async Task CiPreflight_PrivatePathReportsOnlyHygieneCodeAcrossChannels()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        const string sentinel = "private-home-sentinel";
        File.AppendAllText(Path.Combine(fixture.RepoDir, "docs/README.md"), $"[note](/home/{sentinel}/note.md)\n");
        var output = fixture.CreateArtifactDir();
        var actions = Path.Combine(fixture.RootDir, "actions.md");
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["GITHUB_STEP_SUMMARY"] = actions }));
        Assert.Equal(1, result.ExitCode);
        foreach (var channel in new[] { result.StdErr, File.ReadAllText(Path.Combine(output, "run-summary.json")),
            File.ReadAllText(Path.Combine(output, "summary.md")), File.ReadAllText(actions) })
        {
            Assert.DoesNotContain(sentinel, channel);
            Assert.Contains("[hygiene:private-path]", channel);
        }
    }

    [Theory]
    [InlineData("git-grep-checkout", "grep", "-l")]
    [InlineData("git-diff-index", "diff", "--cached")]
    [InlineData("git-lfs-fsck", "-c", "lfs.fetchexclude=reference/**")]
    [InlineData("git-grep-index", "grep", "--cached")]
    public async Task CiPreflight_GitFailureReportsActualPhaseAndRawExitWithoutPublishingOutput(string phase, string first, string second)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        if (phase == "git-grep-index")
        {
            File.AppendAllText(Path.Combine(fixture.RepoDir, "docs/README.md"), "# staged\n");
            Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["add", "docs/README.md"], fixture.RepoDir)).ExitCode);
        }
        // Delegate all other Git commands, including HEAD discovery, to the original installation.
        fixture.WriteFakeExecutable("git", $"""
            @echo off
            if "%~1"=="{first}" if "%~2"=="{second}" (
              echo private-git-output
              echo private-git-error 1>&2
              exit /b 23
            )
            set "PATH=%PAL_ORIGINAL_PATH%"
            git.exe %*
            exit /b %errorlevel%
            """, $"""
            #!/usr/bin/env sh
            if [ "$1" = "{first}" ] && [ "$2" = "{second}" ]; then
              echo private-git-output
              echo private-git-error >&2
              exit 23
            fi
            PATH="$PAL_ORIGINAL_PATH" exec git "$@"
            """);
        var output = fixture.CreateArtifactDir();
        var actions = Path.Combine(fixture.RootDir, "actions.md");
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_ORIGINAL_PATH"] = Environment.GetEnvironmentVariable("PATH"),
                ["GITHUB_STEP_SUMMARY"] = actions,
            }));
        Assert.Equal(1, result.ExitCode);
        var json = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("exitCode").GetInt32());
        var step = doc.RootElement.GetProperty("verification").GetProperty("executed").EnumerateArray().Last();
        Assert.Equal("repo-hygiene", step.GetProperty("id").GetString());
        var child = step.GetProperty("processes").EnumerateArray().Last();
        Assert.Equal(phase, child.GetProperty("phase").GetString());
        Assert.Equal(23, child.GetProperty("exitCode").GetInt32());
        Assert.Equal(phase, step.GetProperty("failedPhase").GetString());
        Assert.Equal(23, step.GetProperty("exitCode").GetInt32());
        var local = File.ReadAllText(Path.Combine(output, "summary.md"));
        var published = File.ReadAllText(actions);
        foreach (var message in new[] { doc.RootElement.GetProperty("errorMsg").GetString()!, local, published })
        {
            Assert.Contains(phase, message);
            Assert.Contains("exit 23", message);
        }
        Assert.DoesNotContain("private-git-", result.StdOut + result.StdErr + json + local + published);
    }

    [Fact]
    public async Task CiPreflight_GrepMatchIsAnLfsViolationNotAProcessError()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        const string file = "tools/private-checkout-sentinel.txt";
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, file), "version https://git-lfs.github.com/spec/v1\n");
        Assert.Equal(0, (await PalCliProcessRunner.RunProcessAsync("git", ["add", file], fixture.RepoDir)).ExitCode);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        var json = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        using var doc = JsonDocument.Parse(json);
        var step = doc.RootElement.GetProperty("verification").GetProperty("executed").EnumerateArray().Last();
        var child = step.GetProperty("processes").EnumerateArray().Last();
        Assert.Equal("git-grep-checkout", child.GetProperty("phase").GetString());
        Assert.Equal(0, child.GetProperty("exitCode").GetInt32());
        Assert.Equal(JsonValueKind.Null, step.GetProperty("exitCode").ValueKind);
        var markdown = File.ReadAllText(Path.Combine(output, "summary.md"));
        Assert.DoesNotContain("private-checkout-sentinel", json + markdown + result.StdErr);
        Assert.Contains("[hygiene:lfs-checkout]", markdown);
    }

    [Fact]
    public async Task CiPreflight_MsbuildFailureKeepsChildExitAndStopsAtMap()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        fixture.WriteFakeDotnet(23);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("msbuild", Assert.Single(fixture.ReadCalls()));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal(1, summary.GetProperty("exitCode").GetInt32());
        var step = summary.GetProperty("verification").GetProperty("executed").EnumerateArray().Last();
        Assert.Equal("check-map", step.GetProperty("id").GetString());
        Assert.Equal("msbuild", step.GetProperty("failedPhase").GetString());
        Assert.Equal(23, step.GetProperty("exitCode").GetInt32());
        Assert.Contains("exit 23", File.ReadAllText(Path.Combine(output, "summary.md")));
    }

    [Theory]
    [InlineData(37)]
    [InlineData(0)]
    public async Task CiDotnet_LedgerExportFailurePreservesPhaseAndChildExitWithoutStartingTests(int childExit)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        // Evaluate the graph normally but never generate an output file, even for a zero exit.
        fixture.WriteFakeDotnet(childExit, evaluateProjects: true);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["GITHUB_STEP_SUMMARY"] = null }));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("CI guard: verifying project guardrails", result.StdErr);
        Assert.Contains("CI guard: verifying repo hygiene", result.StdErr);
        Assert.Contains("CI guard: verifying affected map self-check", result.StdErr);
        Assert.Contains("CI guard: verifying capability ledger zero-drift", result.StdErr);
        Assert.Contains("export-capability-ledger", Assert.Single(fixture.ReadCalls(), c => !c.StartsWith("dotnet msbuild")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal("failed", summary.GetProperty("status").GetString());
        Assert.Equal(1, summary.GetProperty("exitCode").GetInt32());
        Assert.Empty(summary.GetProperty("trxFiles").EnumerateArray());
        Assert.Equal(0, summary.GetProperty("counts").GetProperty("total").GetInt32());
        var run = summary.GetProperty("verification");
        Assert.Contains("core-unit", run.GetProperty("unverified").ToString());
        var step = run.GetProperty("executed").EnumerateArray().Last();
        Assert.Equal("check-ledger", step.GetProperty("id").GetString());
        var child = Assert.Single(step.GetProperty("processes").EnumerateArray());
        Assert.Equal("export-capability-ledger", child.GetProperty("phase").GetString());
        Assert.Equal(childExit, child.GetProperty("exitCode").GetInt32());
        var error = summary.GetProperty("errorMsg").GetString()!;
        if (childExit == 0)
        {
            Assert.Equal("InvalidOperationException", step.GetProperty("error").GetString());
            Assert.Equal(JsonValueKind.Null, step.GetProperty("exitCode").ValueKind);
            Assert.Contains("check-ledger", error);
            Assert.DoesNotContain("exit 37", error);
        }
        else
        {
            Assert.Equal("CheckProcessException", step.GetProperty("error").GetString());
            Assert.Equal("export-capability-ledger", step.GetProperty("failedPhase").GetString());
            Assert.Equal(37, step.GetProperty("exitCode").GetInt32());
            Assert.Contains("export-capability-ledger failed (exit 37)", result.StdErr);
            Assert.Contains("export-capability-ledger", error);
            Assert.Contains("37", error);
        }
        var markdown = File.ReadAllText(Path.Combine(output, "summary.md"));
        Assert.Contains(error, markdown);
        Assert.DoesNotContain(fixture.RootDir, error + markdown);
    }

    [Fact]
    public async Task CiPrepare_ResourceLintFailureReportsBuildExitBeforeEngineSetup()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        fixture.WriteFakeDotnet(19);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "prepare", "--out", output, "--godot-path", WriteFakeGodot(fixture)],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["GITHUB_STEP_SUMMARY"] = null }));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Lint.targets", Assert.Single(fixture.ReadCalls()));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var run = doc.RootElement.GetProperty("verification");
        var lint = Assert.Single(run.GetProperty("executed").EnumerateArray());
        Assert.Equal("resource-lint", lint.GetProperty("id").GetString());
        Assert.Equal(19, lint.GetProperty("exitCode").GetInt32());
        Assert.Contains("prepare", run.GetProperty("unverified").ToString());
        Assert.Contains("exit 19", File.ReadAllText(Path.Combine(output, "summary.md")));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("exit")]
    [InlineData("case")]
    [InlineData("count")]
    [InlineData("unverified")]
    [InlineData("build-exit")]
    public async Task VerificationReport_CannotPublishPassWhenBoundTrxIsMissingOrContradicted(string problem)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var trx = Path.Combine(fixture.RootDir, "source.trx");
        FakeRepoFixture.WriteFile(trx, PassingTrxXml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "check-arch", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_FAKE_TRX_SRC"] = trx }));
        Assert.True(result.ExitCode == 0, result.StdErr);
        var summaryPath = Path.Combine(output, "run-summary.json");
        var summary = JsonNode.Parse(File.ReadAllText(summaryPath))!;
        var run = summary["verification"]!;
        var analyzer = run["executed"]!.AsArray().Single(step => step!["id"]!.GetValue<string>() == "analyzers-unit")!;
        switch (problem)
        {
            case "missing": File.Delete(Path.Combine(output, "trx/Pal.Analyzers.Tests.trx")); break;
            case "exit": analyzer["exitCode"] = 9; break;
            case "build-exit": run["executed"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == "solution-build")!["exitCode"] = null; break;
            case "case": analyzer["cases"]![0]!["outcome"] = "Failed"; break;
            case "count": summary["counts"]!["failed"] = 1; break;
            case "unverified": run["unverified"]!.AsArray().Add("analyzers-unit"); break;
        }
        File.WriteAllText(summaryPath, summary.ToJsonString());
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("TRX", report.StdErr);
        Assert.DoesNotContain("PASS", report.StdOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CiEvidence_PreservesMalformedOrFailedTrxWithoutPublishingRawDiagnostics(bool malformed)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var trx = Path.Combine(fixture.RootDir, "source.trx");
        var xml = malformed ? "<TestRun>" : FailingTrxXml.Replace("Boom assertion failed", "private-sentinel /private/host.txt");
        FakeRepoFixture.WriteFile(trx, xml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trx,
            ["GITHUB_STEP_SUMMARY"] = null,
        }));
        Assert.Equal(1, result.ExitCode);
        Assert.Single(fixture.ReadCalls(), c => c.StartsWith("dotnet test"));
        var summary = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        var markdown = File.ReadAllText(Path.Combine(output, "summary.md"));
        Assert.DoesNotContain("private-sentinel", summary + markdown);
        Assert.Contains("FAIL", markdown);
        using var doc = JsonDocument.Parse(summary);
        var rel = Assert.Single(doc.RootElement.GetProperty("trxFiles").EnumerateArray()).GetString()!;
        Assert.Equal(xml, File.ReadAllText(Path.Combine(output, rel)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerificationReport_ReplaysBoundCiTimingsWithoutRawDiagnostics(bool passing)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var source = Path.Combine(fixture.RootDir, "case.trx");
        FakeRepoFixture.WriteFile(source, passing ? PassingTrxXml : FailingTrxXml);
        var output = fixture.CreateArtifactDir();
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = source,
            ["GITHUB_STEP_SUMMARY"] = null,
        });
        var ci = await PalCliProcessRunner.RunInProcessAsync(["ci", "dotnet", "--out", output], fixture.RepoDir, env);
        Assert.Equal(passing ? 0 : 1, ci.ExitCode);
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output, "--format", "summary"], fixture.RepoDir, env);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains(passing ? "用例累计 `1.1s`" : "用例累计 `0.2s`", report.StdOut);
        Assert.DoesNotContain("Boom assertion failed", report.StdOut);
        Assert.Equal(File.ReadAllText(Path.Combine(output, "summary.md")).ReplaceLineEndings(), report.StdOut.ReplaceLineEndings());
    }

    [Fact]
    public async Task VerificationReport_NoTestsCannotBecomePassButStandalonePreflightCanPass()
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--base", "HEAD", "--out", output], fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.Equal(0, result.ExitCode);
        var path = Path.Combine(output, "run-summary.json");
        var summary = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("no-tests", summary["status"]!.GetValue<string>());
        Assert.Contains("NO-TESTS", (await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir)).StdOut);
        summary["status"] = "passed";
        File.WriteAllText(path, summary.ToJsonString());
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(1, report.ExitCode);
        Assert.DoesNotContain("PASS", report.StdOut);

        var preflight = fixture.CreateArtifactDir("preflight");
        Assert.Equal(0, (await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--out", preflight], fixture.RepoDir, fixture.CreateIsolatedEnv())).ExitCode);
        using var preflightDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(preflight, "run-summary.json")));
        var checks = preflightDoc.RootElement.GetProperty("verification").GetProperty("executed").EnumerateArray().ToArray();
        Assert.Equal(JsonValueKind.Null, checks.Single(c => c.GetProperty("id").GetString() == "unit-boundary").GetProperty("exitCode").ValueKind);
        var hygiene = checks.Single(c => c.GetProperty("id").GetString() == "repo-hygiene");
        Assert.Contains(hygiene.GetProperty("processes").EnumerateArray(), p =>
            p.GetProperty("phase").GetString() == "git-grep-checkout" && p.GetProperty("exitCode").GetInt32() == 1);
        var valid = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", preflight], fixture.RepoDir);
        Assert.Equal(0, valid.ExitCode);
        Assert.Contains("PASS", valid.StdOut);
    }

    [Fact]
    public async Task Verification_RejectsCommitChangeDuringExecution()
    {
        using var fixture = new FakeRepoFixture();
        var initial = await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests/Pal.BattleSolver.UnitTests/New.cs"), "class Added {}\n");
        var source = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(source, PassingTrxXml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_FAKE_TRX_SRC"] = source, ["PAL_FAKE_MOVE_HEAD"] = "1" }));
        Assert.NotEqual(initial, (await PalCliProcessRunner.RunProcessAsync("git", ["rev-parse", "HEAD"], fixture.RepoDir)).StdOut.Trim());
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("HEAD changed", result.StdErr);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        Assert.Equal(initial, doc.RootElement.GetProperty("verification").GetProperty("testedCommit").GetString());
        Assert.Contains("Pal.Core.UnitTests", Assert.Single(fixture.ReadCalls(), c => c.StartsWith("dotnet test")));
    }

    [Theory]
    [InlineData("reordered")]
    [InlineData("changed-argument")]
    [InlineData("missing-row")]
    [InlineData("reused-run")]
    [InlineData("duplicate-status")]
    [InlineData("negative-duration")]
    public async Task GameComparison_RebuildsTheReferenceAndChecksEveryParameterRow(string scenario)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var fake = WriteFakeGodot(fixture);
        SeedWarmGodotImportCache(fixture.RepoDir);
        File.AppendAllText(Path.Combine(fixture.RepoDir, ".git/info/exclude"), "\n.artifacts/\n.godot/\n");
        var trx = Path.Combine(fixture.RootDir, "audio.trx");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trx, ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
        });
        var full = Path.Combine(fixture.RepoDir, ".artifacts", "full");
        var candidate = Path.Combine(fixture.RepoDir, ".artifacts", "candidate");
        FakeRepoFixture.WriteFile(trx, AudioTrx("reference"));
        var export = await PalCliProcessRunner.RunInProcessAsync(["test", "game", "--export-manifest", "--godot-path", fake, "--out", full], fixture.RepoDir, env);
        Assert.True(export.ExitCode == 0, export.StdErr);
        var summaryPath = Path.Combine(full, "run-summary.json");
        var source = JsonNode.Parse(File.ReadAllText(summaryPath))!;
        Assert.Equal(7, source["counts"]!["total"]!.GetValue<int>());
        if (scenario == "duplicate-status")
            File.WriteAllText(summaryPath, "{\"status\":\"failed\"," + source.ToJsonString()[1..]);
        if (scenario == "negative-duration")
        {
            source["steps"]![0]!["durationSec"] = -1;
            File.WriteAllText(summaryPath, source.ToJsonString());
        }
        if (scenario != "reused-run") FakeRepoFixture.WriteFile(trx, AudioTrx(scenario));
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "game", "--set", "Audio", "--compare-full", full, "--godot-path", fake,
            "--out", candidate], fixture.RepoDir, env);
        var calls = fixture.ReadCalls().Where(c => c.StartsWith("dotnet test")).ToArray();
        Assert.Equal(scenario == "reordered" ? 0 : 1, result.ExitCode);
        if (scenario is "duplicate-status" or "negative-duration")
        {
            Assert.Single(calls);
            Assert.False(File.Exists(Path.Combine(candidate, "game-manifest.json")));
            return;
        }
        Assert.Equal(2, calls.Length);
        Assert.Contains("TestCategory!=RealAssets&TestCategory!=E2E", calls[1]);
        Assert.Contains("FullyQualifiedName~Pal.Game.Tests.AudioPipelineAndHostTests.", calls[1]);
        var manifestText = File.ReadAllText(Path.Combine(candidate, "game-manifest.json"));
        Assert.DoesNotContain("private-argument", manifestText);
        var diff = Assert.Single(JsonNode.Parse(manifestText)!["differences"]!.AsArray())!;
        Assert.Equal(7, diff["expected"]!.GetValue<int>());
        Assert.Equal(scenario == "missing-row" ? 6 : 7, diff["actual"]!.GetValue<int>());
        Assert.Equal(scenario == "reordered" ? "matched" : "unverified", diff["status"]!.GetValue<string>());
        if (scenario == "reused-run") Assert.Contains("reused-run", diff["issues"]!.ToString());
        if (scenario is "missing-row" or "changed-argument") Assert.Single(diff["missing"]!.AsArray());
        if (scenario == "changed-argument") Assert.Single(diff["unexpected"]!.AsArray());
        if (scenario != "reordered") return;
        var replay = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", candidate], fixture.RepoDir);
        Assert.True(replay.ExitCode == 0, replay.StdErr);
        Assert.Contains("FILTERED", replay.StdOut);
        Assert.DoesNotContain("private-argument", replay.StdOut);
    }

    [Theory]
    [InlineData("completed", true)]
    [InlineData("suffix", false)]
    [InlineData("duplicate", false)]
    [InlineData("mixed", false)]
    [InlineData("forged-marker", false)]
    public async Task CiGame_ProjectsOnlyTheExactBlameCompletionNotice(string variant, bool expected)
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        SeedWarmGodotImportCache(fixture.RepoDir);
        const string message = "Data collector 'Blame' message: All tests finished running, Sequence file will not be generated.";
        const string marker = "PAL_GAME_BLAME_COMPLETE";
        static string Notice(string text) => $"<RunInfo outcome=\"Warning\"><Text>{text}</Text></RunInfo>";
        var notices = variant switch
        {
            "suffix" => Notice(message + " private-sentinel"),
            "duplicate" => Notice(message) + Notice(message),
            "mixed" => Notice(message) + Notice("private-sentinel"),
            "forged-marker" => Notice(marker),
            _ => Notice(message),
        };
        var trx = Path.Combine(fixture.RootDir, "original.trx");
        FakeRepoFixture.WriteFile(trx, AudioTrx("reference").Replace("</ResultSummary>", $"<RunInfos>{notices}</RunInfos></ResultSummary>"));
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "game", "--godot-path", WriteFakeGodot(fixture), "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_TRX_SRC"] = trx, ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
                ["GITHUB_STEP_SUMMARY"] = Path.Combine(fixture.RootDir, "game.md"),
            }));
        Assert.True(result.ExitCode == 0, result.StdErr);
        var published = Path.Combine(output, "public");
        var summary = File.ReadAllText(Path.Combine(published, "run-summary.json"));
        var xml = File.ReadAllText(Path.Combine(published, "trx/Pal.Game.Tests.trx"));
        var evidence = JsonNode.Parse(summary)!["verification"]!["executed"]!.AsArray().Last()!["rowEvidence"]!;
        Assert.Equal(expected, evidence["blameCompleted"]?.GetValue<bool>() == true);
        Assert.Equal(expected, xml.Contains(marker, StringComparison.Ordinal));
        Assert.Contains("outcome=\"Warning\"", xml);
        Assert.DoesNotContain(message, xml + summary);
        Assert.DoesNotContain("private-", xml + summary);
    }

    // Same display name, new execution/test GUIDs on every run, and independently ordered definitions.
    private static string AudioTrx(string scenario)
    {
        var cases = new List<(string Suite, string Method)>
        {
            ("AudioPipelineAndHostTests", "Volume:0 (private-argument A)"),
            ("AudioPipelineAndHostTests", scenario == "changed-argument" ? "Volume:1 (private-argument C)" : "Volume:1 (private-argument B)"),
            ("BoundedAudioAndCutsceneCacheTests", "Play"), ("DesktopSettingsAndAudioMenuTests", "Play"),
            ("CutsceneTitleAndEndingTests", "Play"), ("TitleDefaultLaunchAndResetTests", "Play"),
            ("Mobile.MobileSettingsPanelTests", "Play"),
        };
        if (scenario == "missing-row") cases.RemoveAt(1);
        if (scenario != "reference") cases.Reverse();
        var rows = cases.Select(c => new { c.Suite, c.Method, Id = Guid.NewGuid(), Execution = Guid.NewGuid() }).ToArray();
        var results = rows.Select(r => $"<UnitTestResult testName=\"Same\" testId=\"{r.Id}\" executionId=\"{r.Execution}\" outcome=\"Passed\" duration=\"00:00:00.100\" />");
        var definitions = rows.Reverse().Select(r => $"<UnitTest id=\"{r.Id}\"><Execution id=\"{r.Execution}\"/><TestMethod className=\"Pal.Game.Tests.{r.Suite}\" name=\"{r.Method}\"/></UnitTest>");
        return $"""
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010" id="{Guid.NewGuid()}">
              <Results>{string.Concat(results)}</Results>
              <TestDefinitions>{string.Concat(definitions)}</TestDefinitions>
              <ResultSummary outcome="Completed"><Counters total="{rows.Length}" executed="{rows.Length}" passed="{rows.Length}" failed="0" error="0" timeout="0" aborted="0" /></ResultSummary>
            </TestRun>
            """;
    }

    [Fact]
    public async Task AffectedGame_KeepsCandidateCategoriesButNeverFiltersUnadmittedFullRun()
    {
        using var fixture = new FakeRepoFixture();
        var testPath = Path.Combine(fixture.RepoDir, "tests/Pal.Game.Tests/Tests/Sample.cs");
        FakeRepoFixture.WriteFile(testPath + ".uid", "uid://sample\n");
        await fixture.InitializeVerificationRepositoryAsync();
        FakeRepoFixture.WriteFile(testPath, "namespace Pal.Game.Tests;\n[TestSuite][TestCategory(\"Map\")][TestCategory(\"Smoke\")] public class SampleTests {}\n");
        SeedWarmGodotImportCache(fixture.RepoDir);
        WriteFakeSmartDotnet(fixture);
        var trx = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trx, PassingTrxXml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--filter", "FullyQualifiedName~PassingCase", "--godot-path", WriteFakeGodot(fixture), "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_TRX_SRC"] = trx,
                ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
            }));
        Assert.True(result.ExitCode == 0, result.StdErr);
        var calls = fixture.ReadCalls().Where(c => c.StartsWith("dotnet test")).ToArray();
        Assert.Equal(14, calls.Length);
        var game = Assert.Single(calls, c => c.Contains("Pal.Game.Tests.csproj"));
        Assert.DoesNotContain("TestCategory=Map", game);
        Assert.DoesNotContain(calls, c => c.Contains("FullyQualifiedName~PassingCase"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
        var run = doc.RootElement.GetProperty("verification");
        var plan = run.GetProperty("plan");
        Assert.Equal("L3", plan.GetProperty("level").GetString());
        Assert.Equal("L2", plan.GetProperty("changes").GetProperty("candidateLevel").GetString());
        Assert.Equal(["game:Map", "game:Smoke"], plan.GetProperty("changes").GetProperty("candidateTargets").EnumerateArray().Select(x => x.GetString()));
        Assert.Empty(run.GetProperty("unverified").EnumerateArray());

        var direct = fixture.CreateArtifactDir("direct");
        var filtered = await PalCliProcessRunner.RunInProcessAsync(["test", "game", "--category", "Map", "--category", "Smoke", "--filter", "FullyQualifiedName~PassingCase",
            "--godot-path", WriteFakeGodot(fixture), "--out", direct], fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_TRX_SRC"] = trx, ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
            }));
        Assert.True(filtered.ExitCode == 0, filtered.StdErr);
        var subset = Assert.Single(fixture.ReadCalls().Where(c => c.StartsWith("dotnet test")).Skip(calls.Length));
        Assert.Contains("TestCategory=Map|TestCategory=Smoke", subset);
        Assert.Contains("FullyQualifiedName~PassingCase", subset);
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", direct], fixture.RepoDir);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains("FILTERED", report.StdOut);
        Assert.DoesNotContain("**结论**：PASS", report.StdOut);
    }

    [Theory]
    [InlineData("passedButRunAborted=\"1\"", 1)]
    [InlineData("passedButRunAborted=\"invalid\"", 1)]
    [InlineData("passedButRunAborted=\"0\"", 0)]
    public async Task VerificationCounters_CheckPlatformSkipAndStopBeforeSolutionBuild(string counter, int expected)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        var source = Path.Combine(fixture.RootDir, "skip.trx");
        var xml = PassingTrxXml.Replace("</Results>", "<UnitTestResult testName=\"PlatformCase\" outcome=\"NotExecuted\" /></Results>")
            .Replace("total=\"1\"", $"total=\"2\" notExecuted=\"0\" {counter}")
            .Replace("</ResultSummary>", "<RunInfos><RunInfo outcome=\"Warning\" /></RunInfos></ResultSummary>");
        FakeRepoFixture.WriteFile(source, xml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "check-arch", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_FAKE_TRX_SRC"] = source }));
        Assert.Equal(expected, result.ExitCode);
        Assert.Equal(expected == 0, fixture.ReadCalls().Any(c => c.Contains("GodotPal.sln")));
        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")))!;
        Assert.Equal(1, summary["counts"]!["skipped"]!.GetValue<int>());
        var step = summary["verification"]!["executed"]!.AsArray().Single(x => x!["id"]!.GetValue<string>() == "analyzers-unit")!;
        Assert.Equal(0, step["exitCode"]!.GetValue<int>());
        Assert.Equal(expected == 0 ? "passed" : "failed", step["status"]!.GetValue<string>());
        if (expected != 0) return;

        var replay = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(0, replay.ExitCode);
        Assert.Contains("PASS", replay.StdOut);
        var trx = Path.Combine(output, step["trx"]!.GetValue<string>());
        File.WriteAllText(trx, xml.Replace(counter, "passedButRunAborted=\"1\""));
        step["trxSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(trx)));
        File.WriteAllText(Path.Combine(output, "run-summary.json"), summary.ToJsonString());
        var contradicted = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(1, contradicted.ExitCode);
        Assert.DoesNotContain("PASS", contradicted.StdOut);
    }

    [Theory]
    [InlineData("pass", 0)]
    [InlineData("failed", 1)]
    [InlineData("zero", 1)]
    [InlineData("contradiction", 1)]
    [InlineData("duplicate-summary", 1)]
    [InlineData("extra-results", 1)]
    [InlineData("run-error", 1)]
    [InlineData("missing", 1)]
    [InlineData("process", 1)]
    public async Task VerificationEvidence_BindsActualCasesAndRejectsIncompleteRunsWithoutRetry(string scenario, int expected)
    {
        using var fixture = new FakeRepoFixture();
        await fixture.InitializeVerificationRepositoryAsync();
        WriteFakeSmartDotnet(fixture);
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests/Pal.BattleSolver.UnitTests/New.cs"), "class Added {}\n");
        var source = Path.Combine(fixture.RootDir, "case.trx");
        var xml = scenario switch
        {
            "failed" => FailingTrxXml,
            "zero" => PassingTrxXml.Replace("1\" executed=\"1\" passed=\"1", "0\" executed=\"0\" passed=\"0"),
            "contradiction" => PassingTrxXml.Replace("outcome=\"Passed\"", "outcome=\"Failed\""),
            "duplicate-summary" => PassingTrxXml.Replace("</TestRun>", "<ResultSummary outcome=\"Failed\"><Counters failed=\"1\" /></ResultSummary></TestRun>"),
            "extra-results" => PassingTrxXml.Replace("</TestRun>", "<Results /></TestRun>"),
            "run-error" => PassingTrxXml.Replace("</ResultSummary>", "<RunInfos><RunInfo outcome=\"Error\" /></RunInfos></ResultSummary>"),
            _ => PassingTrxXml,
        };
        FakeRepoFixture.WriteFile(source, xml.Replace("PassingCase", "PassingCase(path: /private/example.txt)"));
        var output = fixture.CreateArtifactDir();
        SeedWarmGodotImportCache(fixture.RepoDir);
        var result = expected == 0
            ? await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--godot-path", WriteFakeGodot(fixture), "--out", output], fixture.RepoDir,
                fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
                {
                    ["PAL_FAKE_TRX_SRC"] = scenario == "missing" ? null : source,
                    ["PAL_FAKE_TEST_EXIT"] = scenario == "process" ? "7" : "0",
                    ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
                }))
            : await PalCliProcessRunner.RunInProcessAsync(["test", "affected", "--godot-path", WriteFakeGodot(fixture), "--out", output], fixture.RepoDir,
                fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
                {
                    ["PAL_FAKE_TRX_SRC"] = scenario == "missing" ? null : source,
                    ["PAL_FAKE_TEST_EXIT"] = scenario == "process" ? "7" : "0",
                    ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
                }));
        Assert.Equal(expected, result.ExitCode);
        var tests = fixture.ReadCalls().Where(c => c.StartsWith("dotnet test")).ToArray();
        Assert.Equal(expected == 0 ? 14 : 1, tests.Length);
        Assert.Contains("Pal.Core.UnitTests", Assert.Single(tests, c => c.Contains("Pal.Core.UnitTests.csproj")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        var summary = doc.RootElement;
        Assert.Equal(expected, summary.GetProperty("exitCode").GetInt32());
        Assert.DoesNotContain("/private/", summary.ToString());
        var run = summary.GetProperty("verification");
        Assert.Equal("L3", run.GetProperty("plan").GetProperty("level").GetString());
        Assert.Contains("solver-unit", run.GetProperty("plan").GetProperty("changes").GetProperty("candidateTargets").ToString());
        var step = run.GetProperty("executed").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "core-unit");
        if (expected != 0) Assert.Equal("core-unit", run.GetProperty("executed").EnumerateArray().Last().GetProperty("id").GetString());
        Assert.Equal(expected == 0 ? "passed" : "failed", step.GetProperty("status").GetString());
        Assert.Equal(scenario == "process" ? 7 : 0, step.GetProperty("exitCode").GetInt32());
        Assert.Equal(expected == 0, !run.GetProperty("unverified").EnumerateArray().Any());
        if (scenario == "missing") return;
        Assert.Equal("trx/Pal.Core.UnitTests.trx", step.GetProperty("trx").GetString());
        var row = Assert.Single(step.GetProperty("cases").EnumerateArray());
        Assert.Equal(scenario is "failed" or "contradiction" ? "Failed" : "Passed", row.GetProperty("outcome").GetString());
        Assert.Equal(scenario == "failed" ? 0.2 : 0.1, row.GetProperty("durationSec").GetDouble());
        Assert.StartsWith("Pal.Tests.", row.GetProperty("name").GetString());
    }

    [Fact]
    public async Task TestUnit_WithCoverage_ConvergesTrxAndCoberturaIntoRunSummary()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var trxSource = Path.Combine(fixture.RootDir, "pass.trx");
        var covSource = Path.Combine(fixture.RootDir, "cov.xml");
        FakeRepoFixture.WriteFile(trxSource, PassingTrxXml);
        FakeRepoFixture.WriteFile(covSource, SampleCoberturaXml);

        var outDir = fixture.CreateArtifactDir("unit-cov");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trxSource,
            ["PAL_FAKE_COV_SRC"] = covSource,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "unit", "--repo-root", fixture.RepoDir, "--project", "core", "--filter", "FullyQualifiedName~Smoke", "--coverage", "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"stderr: {result.StdErr}\nstdout: {result.StdOut}");
        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(summaryPath, Encoding.UTF8));
        Assert.Equal("passed", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("counts").GetProperty("passed").GetInt32());
        Assert.Single(doc.RootElement.GetProperty("trxFiles").EnumerateArray());
        Assert.Single(doc.RootElement.GetProperty("coverage").EnumerateArray());
        Assert.Equal("Pal.Core", doc.RootElement.GetProperty("coverage")[0].GetProperty("package").GetString());
        Assert.Equal(85.4, doc.RootElement.GetProperty("coverage")[0].GetProperty("lineRate").GetDouble());

        var calls = fixture.ReadCalls();
        Assert.Single(calls);
        Assert.Contains("tests/unit.runsettings", calls[0].Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Contains("--collect:XPlat Code Coverage", calls[0], StringComparison.Ordinal);
        Assert.Contains("DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Include=[Pal.Core]*", calls[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("session-failed")]
    [InlineData("run-error")]
    [InlineData("aborted")]
    [InlineData("invalid")]
    public async Task DirectUnitReport_RejectsContradictorySessionDespitePassingCases(string problem)
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var source = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(source, PassingTrxXml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "unit", "--project", "core", "--out", output], fixture.RepoDir,
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_FAKE_TRX_SRC"] = source }));
        Assert.True(result.ExitCode == 0, result.StdErr);
        var valid = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(0, valid.ExitCode);
        Assert.Contains("PASS", valid.StdOut);
        Assert.Contains("用例累计 `0.2s`", valid.StdOut);

        var trx = Path.Combine(output, "trx/Pal.Core.UnitTests.trx");
        var xml = File.ReadAllText(trx);
        File.WriteAllText(trx, problem switch
        {
            "session-failed" => xml.Replace("Completed", "Failed"),
            "run-error" => xml.Replace("</ResultSummary>", "<RunInfos><RunInfo outcome=\"Error\" /></RunInfos></ResultSummary>"),
            "aborted" => xml.Replace("<Counters ", "<Counters passedButRunAborted=\"1\" "),
            "invalid" => xml.Replace("failed=\"0\"", "failed=\"invalid\""),
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        });
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("TRX", report.StdErr);
        Assert.DoesNotContain("PASS", report.StdOut);
    }

    [Theory]
    [InlineData("unit", "core", "FullyQualifiedName~PrivateFilterSentinel")]
    [InlineData("integration", "extract", "(DisplayName~PrivateFilterSentinel case)&(FullyQualifiedName~PrivateSecondClause)")]
    public async Task DirectFilter_ReportsOnlyTheSelectedProjectAndNeverPublishesTheExpression(string command, string project, string filter)
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var source = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(source, PassingTrxXml);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", command, "--project", project, "--filter", filter, "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_FAKE_TRX_SRC"] = source }));
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(filter, Assert.Single(fixture.ReadCalls()));
        var json = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(0, report.ExitCode);
        Assert.DoesNotContain("PASS", report.StdOut);
        Assert.Contains("FILTERED", report.StdOut);
        Assert.Contains(project, report.StdOut);
        Assert.Contains("Running dotnet test command", result.StdErr);
        Assert.Contains("--results-directory <results>", result.StdErr);
        Assert.DoesNotContain(fixture.RootDir, result.StdErr);
        Assert.Contains(output, Assert.Single(fixture.ReadCalls()));
        var published = result.StdOut + result.StdErr + json + report.StdOut + report.StdErr;
        Assert.DoesNotContain("PrivateFilterSentinel", published);
        Assert.DoesNotContain("PrivateSecondClause", published);
        var summary = JsonNode.Parse(json)!;
        Assert.Equal("passed", summary["status"]!.GetValue<string>());
        var scope = summary["testScope"]!;
        Assert.Equal(project, scope["project"]!.GetValue<string>());
        Assert.True(scope["filtered"]!.GetValue<bool>());
        Assert.Equal(64, scope["filterSha256"]!.GetValue<string>().Length);
    }
}

public sealed class TestOrchestrationDirectAndGameTests : TestOrchestrationTestBase
{
    [Fact]
    public async Task DirectFilter_NeverPublishesPrivateParametersFromFailedTrx()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var source = Path.Combine(fixture.RootDir, "fail.trx");
        FakeRepoFixture.WriteFile(source, FailingTrxXml.Replace("Boom assertion failed", "PrivateFilterSentinel"));
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "unit", "--project", "core", "--filter", "DisplayName~PrivateFilterSentinel", "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_FAKE_TRX_SRC"] = source }));
        Assert.Equal(1, result.ExitCode);
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", output], fixture.RepoDir);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains("FAIL", report.StdOut);
        Assert.DoesNotContain("PrivateFilterSentinel", report.StdOut);
    }

    [Fact]
    public async Task DirectFilter_ZeroCasesCannotProveAReproduction()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var source = Path.Combine(fixture.RootDir, "empty.trx");
        FakeRepoFixture.WriteFile(source, """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results />
              <ResultSummary outcome="Completed"><Counters total="0" executed="0" passed="0" failed="0" /></ResultSummary>
            </TestRun>
            """);
        var output = fixture.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["test", "unit", "--project", "core", "--filter", "NoCase", "--out", output],
            fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_FAKE_TRX_SRC"] = source }));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("TRX", result.StdErr);
        Assert.Single(fixture.ReadCalls());
    }

    [Fact]
    public async Task TestUnit_MissingTrxOnExitZero_FailsClosedWithNoRetry()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var outDir = fixture.CreateArtifactDir("unit-missing-trx");

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "unit", "--repo-root", fixture.RepoDir, "--project", "extract", "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("did not produce expected TRX", result.StdErr, StringComparison.Ordinal);
        Assert.Single(fixture.ReadCalls()); // zero retry
    }

    [Fact]
    public async Task TestUnit_FailingTrxOnExitZero_FailsClosedWithStatusFailed()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var trxSource = Path.Combine(fixture.RootDir, "fail.trx");
        FakeRepoFixture.WriteFile(trxSource, FailingTrxXml);

        var outDir = fixture.CreateArtifactDir("unit-fail-trx");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trxSource,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "unit", "--repo-root", fixture.RepoDir, "--project", "extract", "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, result.ExitCode);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json"), Encoding.UTF8));
        Assert.Equal("failed", doc.RootElement.GetProperty("status").GetString());
        Assert.Single(fixture.ReadCalls()); // zero retry
    }

    [Fact]
    public async Task TestGame_RunsMandatoryLintFirst_ClearsAssetsPackDirByDefault_AndRespectsEngineLock()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var godotExe = WriteFakeGodot(fixture);
        SeedWarmGodotImportCache(fixture.RepoDir);

        var trxSource = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trxSource, PassingTrxXml);
        var lockPath = Path.Combine(fixture.RootDir, "engine.lock");
        var outDir = fixture.CreateArtifactDir("game-default");

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trxSource,
            ["PAL_ENGINE_LOCK_PATH"] = lockPath,
            ["PAL_ASSETS_PACK_DIR"] = Path.Combine(fixture.RootDir, "should-be-cleared"),
            ["PAL_FAKE_DUMP_ENV"] = "PAL_ASSETS_PACK_DIR",
            ["PAL_GAME_TEST_BUILD_ASSEMBLY"] = Path.Combine(fixture.RootDir, "bin", "Debug", "Pal.Build.dll"),
            ["PAL_FAKE_EXPECT_BUILD_ASSEMBLY"] = typeof(Pal.Build.Cli.PalCliApp).Assembly.Location,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "game", "--repo-root", fixture.RepoDir, "--category", "Smoke", "--godot-path", godotExe, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"stderr: {result.StdErr}\nstdout: {result.StdOut}");
        var calls = fixture.ReadCalls();
        var buildCall = Assert.Single(calls, c => c.StartsWith("dotnet build", StringComparison.Ordinal));
        var testCall = Assert.Single(calls, c => c.StartsWith("dotnet test", StringComparison.Ordinal));
        Assert.True(calls.ToList().IndexOf(buildCall) < calls.ToList().IndexOf(testCall), "lint build must run before dotnet test");
        Assert.Contains("-p:WarningsAsErrors=PAL0007", buildCall, StringComparison.Ordinal);
        Assert.Contains("TestCategory=Smoke", testCall, StringComparison.Ordinal);
        Assert.Contains("TestCategory!=RealAssets", testCall, StringComparison.Ordinal);
        Assert.Contains("TestCategory!=E2E", testCall, StringComparison.Ordinal);
        Assert.Contains("ENV:PAL_ASSETS_PACK_DIR=", calls);
        Assert.Contains("ENV:current-build-assembly", calls);
        var report = await PalCliProcessRunner.RunInProcessAsync(["report", "--from", outDir], fixture.RepoDir);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains("FILTERED", report.StdOut);
        Assert.Contains("Smoke", report.StdOut);
        Assert.DoesNotContain("PASS", report.StdOut);

        // Engine lock contention fails closed
        await new CrossProcessLockHolder(lockPath, "other-game-run").RunAsync(async () =>
        {
            var contendedOut = fixture.CreateArtifactDir("game-contended");
            var contended = await PalCliProcessRunner.RunInProcessAsync(
                ["test", "game", "--repo-root", fixture.RepoDir, "--godot-path", godotExe, "--out", contendedOut],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: env);

            Assert.Equal(1, contended.ExitCode);
            Assert.Contains("engine serial lock", contended.StdErr, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task TestE2E_WithoutGpu_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        var outDir = fixture.CreateArtifactDir("e2e-no-gpu");

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "e2e", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--gpu", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestE2E_FilterWithScenario_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        var outDir = fixture.CreateArtifactDir("e2e-filter-scenario");

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "e2e", "--gpu", "--repo-root", fixture.RepoDir, "--scenario", "sample", "--filter", "Foo", "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: fixture.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Filtered tests do not support configured YAML budgets", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestE2E_DynamicBudget_L1Anomaly_LayerCGate_AndLockOrder()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        WriteFakeSmartDotnet(fixture);
        var godotExe = WriteFakeGodot(fixture);
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tests", "Pal.Game.Tests", "e2e-gpu.runsettings"), E2ERunSettingsXml);

        var packDir = Path.Combine(fixture.RootDir, "packs");
        SyntheticAssetPack.Write(packDir, "assets", "raw:sha256-abcdef0123456789");
        SyntheticAssetPack.Write(packDir, "audio", "raw:sha256-abcdef0123456789");

        var yamlPath = Path.Combine(fixture.RepoDir, "tests", "Pal.Game.Tests", "E2E", "Scenarios", "mini-budget.yaml");
        FakeRepoFixture.WriteFile(yamlPath, """
            name: mini-budget
            consumedAssetsProfiles: [title, menu]
            timeoutSeconds: 120
            phases:
              - name: p0
                battleCapacity: 1
            """);

        var trxSource = Path.Combine(fixture.RootDir, "pass.trx");
        var consumedValid = Path.Combine(fixture.RootDir, "consumed-valid.json");
        var consumedPrivatePath = Path.Combine(fixture.RootDir, "consumed-private.json");
        var consumedBadVersion = Path.Combine(fixture.RootDir, "consumed-badver.json");
        var consumedMissingHit = Path.Combine(fixture.RootDir, "consumed-missing.json");
        FakeRepoFixture.WriteFile(trxSource, PassingTrxXml);
        FakeRepoFixture.WriteFile(consumedValid, ValidConsumedAssetsJson);
        FakeRepoFixture.WriteFile(consumedPrivatePath, ValidConsumedAssetsJson.Replace("unlitFrames", @"C:\secret\leak"));
        FakeRepoFixture.WriteFile(consumedBadVersion, ValidConsumedAssetsJson.Replace("\"formatVersion\": 1", "\"formatVersion\": 2"));
        FakeRepoFixture.WriteFile(consumedMissingHit, """
            {
              "formatVersion": 1,
              "categories": { "fbp": { "2": 0 }, "uiSlice": { "0": 1, "44": 1, "69": 1 } },
              "uiSpriteSummary": { "litCount": 3, "totalTrackedFrames": 71, "unlitFrames": [] }
            }
            """);

        var engineLock = Path.Combine(fixture.RootDir, "locks", "engine.lock");
        var gpuLockDir = Path.Combine(fixture.RootDir, "locks", "gpu");
        var goldenLock = Path.Combine(fixture.RootDir, "locks", "golden.lock");
        var cacheDir = Path.Combine(fixture.RootDir, "cache");

        Dictionary<string, string?> BuildEnv(string? consumedSrc, string? stdoutLine = null) =>
            fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
            {
                ["PAL_FAKE_TRX_SRC"] = trxSource,
                ["PAL_FAKE_CONSUMED_SRC"] = consumedSrc,
                ["PAL_FAKE_STDOUT_LINE"] = stdoutLine,
                ["PAL_ENGINE_LOCK_PATH"] = engineLock,
                ["PAL_GPU_SLOT_LOCK_DIR"] = gpuLockDir,
                ["PAL_GPU_CONCURRENCY_LIMIT"] = "1",
                ["PAL_GOLDEN_WRITE_LOCK_PATH"] = goldenLock,
                ["PAL_CACHE_DIR"] = cacheDir,
            });

        // 1. Happy path: dynamic TestSessionTimeout = max(900000, (120000 + 3600000 + 30000) + 30000 + 180000 + 15000 + 60000) = 4035000
        var passOut = fixture.CreateArtifactDir("e2e-pass");
        var passRes = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "e2e", "--gpu", "--repo-root", fixture.RepoDir, "--scenario", "mini-budget", "--assets-pck-dir", packDir, "--godot-path", godotExe, "--out", passOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: BuildEnv(consumedValid));

        Assert.True(passRes.ExitCode == 0, $"stderr: {passRes.StdErr}\nstdout: {passRes.StdOut}");
        Assert.Contains("gpSpriteUI 6/71 lit; unlit=[1,2]", passRes.StdOut, StringComparison.Ordinal);
        var testCall = fixture.ReadCalls().Last(c => c.Contains("dotnet test", StringComparison.Ordinal));
        Assert.Contains("RunConfiguration.TestSessionTimeout=4035000", testCall, StringComparison.Ordinal);

        // 2. L1 anomaly fails closed even on exit 0
        var l1Out = fixture.CreateArtifactDir("e2e-l1");
        var l1Res = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "e2e", "--gpu", "--repo-root", fixture.RepoDir, "--scenario", "mini-budget", "--assets-pck-dir", packDir, "--godot-path", godotExe, "--out", l1Out],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: BuildEnv(consumedValid, "SCRIPT ERROR: NullReferenceException at WorldScene.cs:42"));

        Assert.Equal(1, l1Res.ExitCode);
        Assert.Contains("L1 engine/script anomaly detected", l1Res.StdErr, StringComparison.Ordinal);

        // 3. Layer C fail-closed: private path
        var privOut = fixture.CreateArtifactDir("e2e-priv");
        var privRes = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "e2e", "--gpu", "--repo-root", fixture.RepoDir, "--scenario", "mini-budget", "--assets-pck-dir", packDir, "--godot-path", godotExe, "--out", privOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: BuildEnv(consumedPrivatePath));
        Assert.Equal(1, privRes.ExitCode);
        Assert.Contains("Sanitization violation", privRes.StdErr, StringComparison.Ordinal);

        // 4. Layer C fail-closed: bad formatVersion
        var verOut = fixture.CreateArtifactDir("e2e-badver");
        var verRes = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "e2e", "--gpu", "--repo-root", fixture.RepoDir, "--scenario", "mini-budget", "--assets-pck-dir", packDir, "--godot-path", godotExe, "--out", verOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: BuildEnv(consumedBadVersion));
        Assert.Equal(1, verRes.ExitCode);
        Assert.Contains("formatVersion", verRes.StdErr, StringComparison.Ordinal);

        // 5. Layer C fail-closed: zero required hit
        var missOut = fixture.CreateArtifactDir("e2e-missing-hit");
        var missRes = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "e2e", "--gpu", "--repo-root", fixture.RepoDir, "--scenario", "mini-budget", "--assets-pck-dir", packDir, "--godot-path", godotExe, "--out", missOut],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: BuildEnv(consumedMissingHit));
        Assert.Equal(1, missRes.ExitCode);
        Assert.Contains("fbp#2", missRes.StdErr, StringComparison.Ordinal);

        // 6. Golden write lock contention when --update-golden
        await new CrossProcessLockHolder(goldenLock, "other-golden-run").RunAsync(async () =>
        {
            var goldOut = fixture.CreateArtifactDir("e2e-golden-lock");
            var goldRes = await PalCliProcessRunner.RunInProcessAsync(
                ["test", "e2e", "--gpu", "--update-golden", "--repo-root", fixture.RepoDir, "--scenario", "mini-budget", "--assets-pck-dir", packDir, "--godot-path", godotExe, "--out", goldOut],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: BuildEnv(consumedValid));
            Assert.Equal(1, goldRes.ExitCode);
            Assert.Contains("golden frame write lock", goldRes.StdErr, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task CiGame_EmitsJunitSummaryMdAndAppendsGithubStepSummary()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var godotExe = WriteFakeGodot(fixture);
        SeedWarmGodotImportCache(fixture.RepoDir);

        var trxSource = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trxSource, PassingTrxXml);

        var outDir = fixture.CreateArtifactDir("ci-game");
        var stepSummaryFile = Path.Combine(fixture.RootDir, "gh-step-summary.md");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trxSource,
            ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "ci-game.lock"),
            ["GITHUB_STEP_SUMMARY"] = stepSummaryFile,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["ci", "game", "--repo-root", fixture.RepoDir, "--godot-path", godotExe, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"stderr: {result.StdErr}\nstdout: {result.StdOut}");
        var junitPath = Path.Combine(outDir, "junit", "Pal.Game.Tests.xml");
        Assert.True(File.Exists(junitPath), $"Expected JUnit XML at {junitPath}");
        var gasGodotJunitPath = Path.Combine(outDir, "junit", "Pal.Gameplay.GAS.GodotTests.xml");
        Assert.True(File.Exists(gasGodotJunitPath), $"Expected JUnit XML at {gasGodotJunitPath}");
        var junitDoc = new XmlDocument();
        junitDoc.Load(junitPath);
        Assert.Equal("1", junitDoc.SelectSingleNode("/testsuites/testsuite")?.Attributes?["tests"]?.Value);

        var summaryMd = Path.Combine(outDir, "summary.md");
        Assert.True(File.Exists(summaryMd));
        Assert.True(File.Exists(stepSummaryFile));
        var markdown = File.ReadAllText(stepSummaryFile, Encoding.UTF8);
        Assert.Contains("ci game", markdown, StringComparison.Ordinal);
        using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json")));
        var build = Assert.Single(summary.RootElement.GetProperty("steps").EnumerateArray(),
            step => step.GetProperty("name").GetString() == "Build: resource lint");
        Assert.True(build.GetProperty("durationSec").GetDouble() >= 0);
        Assert.Contains("Build: resource lint", markdown, StringComparison.Ordinal);
        Assert.Contains("用例累计 `0.2s`", markdown, StringComparison.Ordinal);
        Assert.Contains("TRX 会话累计 `不完整`", markdown, StringComparison.Ordinal);
        Assert.Contains("| 模块 | `未归属` | 0.2 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestGasGodot_RunsStandaloneSmokeSuiteUnderEngineLockWithoutTouchingPalGame()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var godotExe = WriteFakeGodot(fixture);
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, "tests", "Pal.Gameplay.GAS.GodotTests", "project.godot"),
            "config_version=5\n");
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, "tests", "Pal.Gameplay.GAS.GodotTests", "Pal.Gameplay.GAS.GodotTests.csproj"),
            "<Project />\n");
        FakeRepoFixture.WriteFile(
            Path.Combine(fixture.RepoDir, "tests", "Pal.Gameplay.GAS.GodotTests", "gas-godot.runsettings"),
            "<RunSettings />\n");

        var trxSource = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trxSource, PassingTrxXml);

        var outDir = fixture.CreateArtifactDir("gas-godot");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trxSource,
            ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "gas-godot.lock"),
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "gas-godot", "--repo-root", fixture.RepoDir, "--godot-path", godotExe, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"stderr: {result.StdErr}\nstdout: {result.StdOut}");
        var calls = fixture.ReadCalls();
        Assert.Contains(calls, c => c.StartsWith("dotnet build") && c.Contains("Pal.Gameplay.GAS.GodotTests.csproj"));
        Assert.Contains(calls, c => c.StartsWith("godot --headless") && c.Contains("Pal.Gameplay.GAS.GodotTests") && c.Contains("--import"));
        Assert.DoesNotContain(calls, c => c.Contains("Pal.Game.Tests"));
        Assert.DoesNotContain(calls, c => c.Contains("Pal.Game.csproj"));
        var testCall = Assert.Single(calls, c => c.StartsWith("dotnet test") && c.Contains("Pal.Gameplay.GAS.GodotTests.csproj"));
        Assert.Contains("gas-godot.runsettings", testCall, StringComparison.Ordinal);

        using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json")));
        Assert.Equal("test gas-godot", summary.RootElement.GetProperty("command").GetString());
        Assert.Equal("passed", summary.RootElement.GetProperty("status").GetString());
        Assert.Equal("gas-godot", summary.RootElement.GetProperty("testScope").GetProperty("project").GetString());
        Assert.Single(summary.RootElement.GetProperty("trxFiles").EnumerateArray());
    }

    [Fact]
    public async Task C1DemoPolicy_NdjsonProtocol_EmitsExpectedActions()
    {
        const string observations = """
            {"stepIndex":0,"probe":{"dialogueActive":true}}
            {"stepIndex":0,"probe":{"dialogueActive":false}}
            {"stepIndex":1,"probe":{"dialogueActive":false}}
            {"stepIndex":2,"probe":{"dialogueActive":false}}
            """;
        var result = await PalCliProcessRunner.RunCliAsync(["c1-demo-policy"], timeout: TimeSpan.FromSeconds(15),
            standardInput: observations + Environment.NewLine);
        Assert.True(result.Timings.TotalDuration <= TimeSpan.FromSeconds(15));
        Assert.Equal(0, result.ExitCode);

        var lines = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(4, lines.Length);
        Assert.Contains("\"kind\":\"key_tap\"", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"key_hold\"", lines[1], StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"capture\"", lines[2], StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"stop\"", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestIntegration_Prepare_RunsMandatoryLintAndAcquiresEngineLock()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var godotExe = WriteFakeGodot(fixture);
        var trxSource = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trxSource, PassingTrxXml);

        var lockPath = Path.Combine(fixture.RootDir, "prepare-engine.lock");
        var outDir = fixture.CreateArtifactDir("int-prepare");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trxSource,
            ["PAL_ENGINE_LOCK_PATH"] = lockPath,
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "integration", "--repo-root", fixture.RepoDir, "--project", "prepare", "--godot-path", godotExe, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.True(result.ExitCode == 0, $"stderr: {result.StdErr}\nstdout: {result.StdOut}");
        var calls = fixture.ReadCalls();
        var buildCall = Assert.Single(calls, c => c.StartsWith("dotnet build", StringComparison.Ordinal));
        var testCall = Assert.Single(calls, c => c.StartsWith("dotnet test", StringComparison.Ordinal));
        Assert.True(calls.ToList().IndexOf(buildCall) < calls.ToList().IndexOf(testCall));
        Assert.Contains("Pal.Prepare.Tests.csproj", testCall, StringComparison.Ordinal);

        await new CrossProcessLockHolder(lockPath, "other-prepare-run").RunAsync(async () =>
        {
            var contendedOut = fixture.CreateArtifactDir("int-prepare-contended");
            var contended = await PalCliProcessRunner.RunInProcessAsync(
                ["test", "integration", "--repo-root", fixture.RepoDir, "--project", "prepare", "--godot-path", godotExe, "--out", contendedOut],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: env);

            Assert.Equal(1, contended.ExitCode);
            Assert.Contains("engine serial lock", contended.StdErr, StringComparison.OrdinalIgnoreCase);
        });
    }
}

public abstract partial class TestOrchestrationTestBase
{
    protected static string WriteFakeGodot(FakeRepoFixture fixture, int exitCode = 0)
    {
        fixture.WriteFakeExecutable(
            "godot-mono",
            $"@echo off\r\nif \"%~1\"==\"--version\" (\r\n  echo {PinnedGodotVersion}\r\n  exit /b 0\r\n)\r\n>> \"%PAL_TEST_CALLS_LOG%\" echo godot %*\r\nexit /b {exitCode}\r\n",
            $"#!/usr/bin/env sh\nif [ \"$1\" = \"--version\" ]; then\n  echo \"{PinnedGodotVersion}\"\n  exit 0\nfi\nprintf 'godot %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"\nexit {exitCode}\n");
        return Path.Combine(fixture.BinDir, OperatingSystem.IsWindows() ? "godot-mono.cmd" : "godot-mono");
    }

    internal static void WriteFakeSmartDotnet(FakeRepoFixture fixture)
    {
        var winScript = """
            @echo off
            setlocal
            >> "%PAL_TEST_CALLS_LOG%" echo dotnet %*
            if defined PAL_FAKE_DUMP_ENV (
              for %%E in (%PAL_FAKE_DUMP_ENV%) do (
                call >> "%PAL_TEST_CALLS_LOG%" echo ENV:%%E=%%%%E%%
              )
            )
            if "%~1"=="build" (
              if defined PAL_FAKE_BUILD_EXIT exit /b %PAL_FAKE_BUILD_EXIT%
              exit /b 0
            )
            if "%~1"=="msbuild" (
              if defined PAL_FAKE_BLOCK_SUMMARY if not exist "%PAL_FAKE_BLOCK_SUMMARY%" mkdir "%PAL_FAKE_BLOCK_SUMMARY%"
              type "%~dp0%~nx2.items.json"
              exit /b 0
            )
            if /i "%~nx1"=="Luban.dll" (
              set "CODE_OUT="
              set "DATA_OUT="
              :parse_luban
              if "%~1"=="" goto done_luban
              if "%~1"=="outputCodeDir" (
                set "CODE_OUT=%~2"
                shift
              ) else if "%~1"=="outputDataDir" (
                set "DATA_OUT=%~2"
                shift
              ) else (
                for /f "tokens=1,* delims==" %%A in ("%~1") do (
                  if "%%~A"=="outputCodeDir" set "CODE_OUT=%%~B"
                  if "%%~A"=="outputDataDir" set "DATA_OUT=%%~B"
                )
              )
              shift
              goto parse_luban
              :done_luban
              if not defined CODE_OUT exit /b 1
              if not defined DATA_OUT exit /b 1
              xcopy /e /i /y /q "src\Pal.Gameplay.TableData\Generated\*" "%CODE_OUT%\" >nul
              if errorlevel 1 exit /b 1
              xcopy /e /i /y /q "tabledata\output\json\*" "%DATA_OUT%\" >nul
              if errorlevel 1 exit /b 1
              exit /b 0
            )
            if "%~1"=="run" (
              set "LEDGER_SRC="
              set "LEDGER_OUT="
              :parse_run
              if "%~1"=="" goto done_run
              if "%~1"=="export-capability-ledger" set "LEDGER_SRC=docs\generated\capabilities-ledger.md"
              if "%~1"=="export-asset-consumption-ledger" set "LEDGER_SRC=docs\generated\asset-consumption-ledger.md"
              if "%~1"=="--output" (
                set "LEDGER_OUT=%~2"
                shift
              )
              shift
              goto parse_run
              :done_run
              if not defined LEDGER_SRC exit /b 1
              if not defined LEDGER_OUT exit /b 1
              copy /y "%LEDGER_SRC%" "%LEDGER_OUT%" >nul
              if errorlevel 1 exit /b 1
              exit /b 0
            )
            if defined PAL_FAKE_EXPECT_BUILD_ASSEMBLY if "%PAL_GAME_TEST_BUILD_ASSEMBLY%"=="%PAL_FAKE_EXPECT_BUILD_ASSEMBLY%" >> "%PAL_TEST_CALLS_LOG%" echo ENV:current-build-assembly
            if defined PAL_FAKE_STDOUT_LINE echo %PAL_FAKE_STDOUT_LINE%
            set "RESDIR="
            :parse
            if "%~1"=="" goto done
            if "%~1"=="--results-directory" (
              set "RESDIR=%~2"
              shift
              shift
              goto parse
            )
            shift
            goto parse
            :done
            if defined PAL_FAKE_TRX_SRC if defined RESDIR (
              if not exist "%RESDIR%" mkdir "%RESDIR%"
              for %%I in ("%RESDIR%") do copy /y "%PAL_FAKE_TRX_SRC%" "%RESDIR%\%%~nxI.trx" >nul
            )
            if defined PAL_FAKE_COV_SRC if defined RESDIR (
              if not exist "%RESDIR%\cov" mkdir "%RESDIR%\cov"
              copy /y "%PAL_FAKE_COV_SRC%" "%RESDIR%\cov\coverage.cobertura.xml" >nul
            )
            if defined PAL_FAKE_CONSUMED_SRC if defined PAL_ARTIFACTS_DIR (
              copy /y "%PAL_FAKE_CONSUMED_SRC%" "%PAL_ARTIFACTS_DIR%\consumed-assets.json" >nul
            )
            if defined PAL_FAKE_MOVE_HEAD git -c user.name=Test -c user.email=test@example.com commit --allow-empty -m moved
            if defined PAL_FAKE_TEST_EXIT exit /b %PAL_FAKE_TEST_EXIT%
            exit /b 0
            """;

        var unixScript = """
            #!/usr/bin/env sh
            printf 'dotnet %s\n' "$*" >> "$PAL_TEST_CALLS_LOG"
            if [ -n "${PAL_FAKE_DUMP_ENV:-}" ]; then
              for varname in $PAL_FAKE_DUMP_ENV; do
                eval "val=\${$varname:-}"
                printf 'ENV:%s=%s\n' "$varname" "$val" >> "$PAL_TEST_CALLS_LOG"
              done
            fi
            if [ "$1" = "build" ]; then
              exit "${PAL_FAKE_BUILD_EXIT:-0}"
            fi
            if [ "$1" = "msbuild" ]; then
              if [ -n "${PAL_FAKE_BLOCK_SUMMARY:-}" ]; then mkdir -p "$PAL_FAKE_BLOCK_SUMMARY"; fi
              cat "${0%/*}/${2##*/}.items.json"
              exit $?
            fi
            case "$1" in
              *Luban.dll)
                CODE_OUT=""
                DATA_OUT=""
                while [ $# -gt 0 ]; do
                  case "$1" in
                    outputCodeDir=*) CODE_OUT="${1#outputCodeDir=}" ;;
                    outputDataDir=*) DATA_OUT="${1#outputDataDir=}" ;;
                  esac
                  shift
                done
                [ -n "$CODE_OUT" ] && [ -n "$DATA_OUT" ] || exit 1
                cp -R "src/Pal.Gameplay.TableData/Generated/." "$CODE_OUT/" || exit 1
                cp -R "tabledata/output/json/." "$DATA_OUT/" || exit 1
                exit 0
                ;;
            esac
            if [ "$1" = "run" ]; then
              LEDGER_SRC=""
              LEDGER_OUT=""
              while [ $# -gt 0 ]; do
                case "$1" in
                  export-capability-ledger) LEDGER_SRC="docs/generated/capabilities-ledger.md" ;;
                  export-asset-consumption-ledger) LEDGER_SRC="docs/generated/asset-consumption-ledger.md" ;;
                  --output) LEDGER_OUT="$2"; shift ;;
                esac
                shift
              done
              [ -n "$LEDGER_SRC" ] && [ -n "$LEDGER_OUT" ] || exit 1
              cp "$LEDGER_SRC" "$LEDGER_OUT"
              exit $?
            fi
            if [ -n "${PAL_FAKE_EXPECT_BUILD_ASSEMBLY:-}" ] && [ "${PAL_GAME_TEST_BUILD_ASSEMBLY:-}" = "$PAL_FAKE_EXPECT_BUILD_ASSEMBLY" ]; then
              printf 'ENV:current-build-assembly\n' >> "$PAL_TEST_CALLS_LOG"
            fi
            if [ -n "${PAL_FAKE_STDOUT_LINE:-}" ]; then
              printf '%s\n' "$PAL_FAKE_STDOUT_LINE"
            fi
            RESDIR=""
            TRXNAME=""
            while [ $# -gt 0 ]; do
              case "$1" in
                --results-directory)
                  RESDIR="$2"
                  shift 2
                  ;;
                trx\;LogFileName=*)
                  TRXNAME="${1#trx;LogFileName=}"
                  shift
                  ;;
                *)
                  shift
                  ;;
              esac
            done
            if [ -n "${PAL_FAKE_TRX_SRC:-}" ] && [ -n "$RESDIR" ] && [ -n "$TRXNAME" ]; then
              mkdir -p "$RESDIR"
              cp "$PAL_FAKE_TRX_SRC" "$RESDIR/$TRXNAME"
            fi
            if [ -n "${PAL_FAKE_COV_SRC:-}" ] && [ -n "$RESDIR" ]; then
              mkdir -p "$RESDIR/cov"
              cp "$PAL_FAKE_COV_SRC" "$RESDIR/cov/coverage.cobertura.xml"
            fi
            if [ -n "${PAL_FAKE_CONSUMED_SRC:-}" ] && [ -n "${PAL_ARTIFACTS_DIR:-}" ]; then
              cp "$PAL_FAKE_CONSUMED_SRC" "$PAL_ARTIFACTS_DIR/consumed-assets.json"
            fi
            if [ -n "${PAL_FAKE_MOVE_HEAD:-}" ]; then git -c user.name=Test -c user.email=test@example.com commit --allow-empty -m moved; fi
            exit "${PAL_FAKE_TEST_EXIT:-0}"
            """;

        fixture.WriteFakeExecutable("dotnet", winScript.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n", unixScript + "\n");
    }

    protected static void SeedWarmGodotImportCache(string repoDir)
    {
        foreach (var project in new[] { Path.Combine("src", "Pal.Game"), Path.Combine("tests", "Pal.Game.Tests"), Path.Combine("tests", "Pal.Gameplay.GAS.GodotTests") })
        {
            var godotDir = Path.Combine(repoDir, project, ".godot");
            Directory.CreateDirectory(Path.Combine(godotDir, "imported"));
            FakeRepoFixture.WriteFile(Path.Combine(godotDir, "uid_cache.bin"), "warm\n");
            FakeRepoFixture.WriteFile(Path.Combine(godotDir, "global_script_class_cache.cfg"), "list=[]\n");
        }

        var excludePath = Path.Combine(repoDir, ".git", "info", "exclude");
        if (File.Exists(excludePath))
        {
            var content = File.ReadAllText(excludePath);
            if (!content.Contains(".godot/", StringComparison.Ordinal))
            {
                File.AppendAllText(excludePath, "\n.godot/\n");
            }
        }
    }
}

public sealed class TestOrchestrationColdImportTests : TestOrchestrationTestBase
{
    [Fact]
    public async Task TestGame_MonoOnlyDotGodotDirFromDotnetBuild_StillTriggersGodotImportWarmup()
    {
        using var fixture = new FakeRepoFixture();
        WriteFakeSmartDotnet(fixture);
        var godotExe = WriteFakeGodot(fixture);

        foreach (var project in new[] { Path.Combine("src", "Pal.Game"), Path.Combine("tests", "Pal.Game.Tests") })
        {
            var projDir = Path.Combine(fixture.RepoDir, project);
            FakeRepoFixture.WriteFile(Path.Combine(projDir, "project.godot"), "config_version=5\n");
            // Simulate Godot.NET.Sdk creating .godot/mono/ during solution-build without any Godot asset import.
            Directory.CreateDirectory(Path.Combine(projDir, ".godot", "mono", "temp", "bin", "Debug"));
            Assert.False(Pal.Build.Testing.TestOrchestrator.HasGodotImportCache(projDir));
        }

        var trxSource = Path.Combine(fixture.RootDir, "pass.trx");
        FakeRepoFixture.WriteFile(trxSource, PassingTrxXml);
        var outDir = fixture.CreateArtifactDir("game-cold-mono-only");
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_FAKE_TRX_SRC"] = trxSource,
            ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "engine.lock"),
        });

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "game", "--godot-path", godotExe, "--out", outDir],
            fixture.RepoDir,
            env);

        Assert.True(result.ExitCode == 0, result.StdErr);
        var calls = fixture.ReadCalls();
        Assert.Contains(calls, c => c.StartsWith("godot ", StringComparison.Ordinal) && c.Contains("--editor --import", StringComparison.Ordinal) && c.Contains("Pal.Game", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.StartsWith("godot ", StringComparison.Ordinal) && c.Contains("--editor --import", StringComparison.Ordinal) && c.Contains("Pal.Game.Tests", StringComparison.Ordinal));

        SeedWarmGodotImportCache(fixture.RepoDir);
        Assert.True(Pal.Build.Testing.TestOrchestrator.HasGodotImportCache(Path.Combine(fixture.RepoDir, "src", "Pal.Game")));
        Assert.True(Pal.Build.Testing.TestOrchestrator.HasGodotImportCache(Path.Combine(fixture.RepoDir, "tests", "Pal.Game.Tests")));
    }
}
