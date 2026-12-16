using System.Diagnostics;
using System.Text.Json;
using Pal.Core.Battle;
using Xunit;

namespace Pal.BattleSolver.Tests;

public sealed class SolverCliTests
{
    [Theory]
    [InlineData("roleId")]
    [InlineData("slot")]
    [InlineData("itemId")]
    public async Task Missing_required_equipment_fields_are_input_errors_in_single_and_batch(string missing)
    {
        using var fixture = new InputFiles(equipment: true);
        var fields = new Dictionary<string, int> { ["roleId"] = 0, ["slot"] = 3, ["itemId"] = 100 };
        fields.Remove(missing);
        string planJson = JsonSerializer.Serialize(new[] { fields });
        string plan = Path.Combine(fixture.Root, "incomplete-plan.json");
        File.WriteAllText(plan, planJson);
        var single = await Run(fixture.Root, "--input", fixture.SetupPath, "--equipment-plan", plan, "--round-limit", "0");
        using var singleJson = JsonDocument.Parse(single.Stdout);
        Assert.True(singleJson.RootElement.GetProperty("conclusion").GetString() == "invalid_input" &&
            singleJson.RootElement.GetProperty("failureStage").GetString() == "input",
            "Equipment plan transport must reject every missing required coordinate before executing it.");
        Assert.Equal(1, single.ExitCode);
        string manifest = Path.Combine(fixture.Root, "incomplete-batch.json");
        File.WriteAllText(manifest, "{\"formatVersion\":1,\"items\":[{\"input\":\"战斗 setup.json\",\"equipmentPlan\":" + planJson + "}," +
            "{\"input\":\"战斗 setup.json\",\"budget\":{\"roundLimit\":0},\"equipmentPlan\":[{\"roleId\":0,\"slot\":3,\"itemId\":0}]}]}");
        var batch = await Run(fixture.Root, "--batch", manifest, "--out", Path.Combine(fixture.Root, "incomplete-batch-out"));
        using var batchJson = JsonDocument.Parse(batch.Stdout);
        Assert.Equal(1, batch.ExitCode);
        Assert.Equal(1, batchJson.RootElement.GetProperty("summary").GetProperty("invalidInput").GetInt32());
        Assert.Equal(1, batchJson.RootElement.GetProperty("summary").GetProperty("notFound").GetInt32());
        Assert.Equal("input", batchJson.RootElement.GetProperty("items")[0].GetProperty("report").GetProperty("failureStage").GetString());
    }

    [Fact]
    public async Task Explicit_zero_equipment_item_is_a_legal_unload_in_the_single_cli()
    {
        using var fixture = new InputFiles(equipment: true);
        string plan = Path.Combine(fixture.Root, "unload.json");
        File.WriteAllText(plan, "[{\"roleId\":0,\"slot\":3,\"itemId\":0}]");
        var process = await Run(fixture.Root, "--input", fixture.SetupPath, "--equipment-plan", plan, "--round-limit", "0");
        using var json = JsonDocument.Parse(process.Stdout);
        Assert.Equal(0, process.ExitCode);
        var oldItem = json.RootElement.GetProperty("equipment").GetProperty("candidates").EnumerateArray()
            .Single(candidate => candidate.GetProperty("objectId").GetInt32() == 99);
        Assert.Equal(0, oldItem.GetProperty("equippedCount").GetInt32());
        Assert.Equal(1, oldItem.GetProperty("bagCount").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Batch_manifest_writes_every_report_and_one_summary_with_manifest_relative_inputs(bool frontDoor)
    {
        using var fixture = new InputFiles();
        string manifests = Path.Combine(fixture.Root, "manifests");
        Directory.CreateDirectory(manifests);
        string manifest = Path.Combine(manifests, "batch.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new { formatVersion = 1, items = new[]
        {
            new { input = "../战斗 setup.json", budget = new { roundLimit = 1 } },
            new { input = "../战斗 setup.json", budget = new { roundLimit = 0 } },
            new { input = "missing.json", budget = new { roundLimit = 1 } }
        } }));
        string output = Path.Combine(fixture.Root, "批量 reports");
        var process = await RunProcess(frontDoor, fixture.Root, "--batch", manifest, "--out", output);
        Assert.True(process.Stdout.TrimStart().StartsWith('{'),
            "Batch CLI must write per-item reports and a combined summary.");
        using var json = JsonDocument.Parse(process.Stdout);
        Assert.True(json.RootElement.TryGetProperty("summary", out var summary),
            "Batch CLI must write per-item reports and a combined summary.");
        Assert.Equal(1, process.ExitCode);
        Assert.Equal(1, summary.GetProperty("found").GetInt32());
        Assert.Equal(1, summary.GetProperty("notFound").GetInt32());
        Assert.Equal(1, summary.GetProperty("invalidInput").GetInt32());
        Assert.Equal(process.Stdout.Trim(), File.ReadAllText(Path.Combine(output, "summary.json")).Trim());
        for (int index = 1; index <= 3; index++)
        {
            using var item = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, $"battle-{index:D4}.json")));
            Assert.Equal(new[] { "found", "not_found_within_scope", "invalid_input" }[index - 1], item.RootElement.GetProperty("conclusion").GetString());
        }
        Assert.DoesNotContain(fixture.Root, process.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fixture.Root, process.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Single_cli_accepts_an_explicit_equipment_plan_file()
    {
        using var fixture = new InputFiles(equipment: true);
        string plan = Path.Combine(fixture.Root, "plan.json");
        File.WriteAllText(plan, "[{\"roleId\":0,\"slot\":3,\"itemId\":100}]");
        var process = await Run(fixture.Root, "--input", fixture.SetupPath, "--equipment-plan", plan, "--round-limit", "0");
        using var json = JsonDocument.Parse(process.Stdout);
        Assert.True(json.RootElement.GetProperty("conclusion").GetString() == "not_found_within_scope",
            "Single CLI must accept and execute the explicit equipment plan file.");
        Assert.Equal(0, process.ExitCode);
        Assert.Equal(130u, json.RootElement.GetProperty("equipment").GetProperty("cash").GetUInt32());
        Assert.Equal(100, json.RootElement.GetProperty("equipmentPlan")[0].GetProperty("itemId").GetInt32());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("missing-value")]
    [InlineData("next-flag")]
    [InlineData("goal")]
    [InlineData("node")]
    [InlineData("round")]
    [InlineData("overflow")]
    [InlineData("unknown")]
    [InlineData("json")]
    [InlineData("version")]
    [InlineData("data")]
    [InlineData("read")]
    [InlineData("write")]
    public async Task Invalid_cli_arguments_and_files_return_a_sanitized_invalid_input_report(string invalid)
    {
        using var fixture = new InputFiles();
        string[] arguments = invalid switch
        {
            "missing" => [], "missing-value" => ["--input"], "next-flag" => ["--input", "--goal", "win"],
            "goal" => ["--input", fixture.SetupPath, "--goal", "unknown"],
            "node" => ["--input", fixture.SetupPath, "--node-limit", "0"],
            "round" => ["--input", fixture.SetupPath, "--round-limit", "-1"],
            "overflow" => ["--input", fixture.SetupPath, "--beam-width", "99999999999999999999999"],
            "unknown" => ["--input", fixture.SetupPath, "--unrecognized", "1"],
            "read" => ["--input", Path.Combine(fixture.Root, "不存在 setup.json")],
            "write" => ["--input", fixture.SetupPath, "--out", fixture.Root],
            "data" => ["--input", fixture.SetupPath, "--data", fixture.SetupPath],
            _ => ["--input", fixture.SetupPath]
        };
        if (invalid == "json") File.WriteAllText(fixture.SetupPath, "{bad JSON");
        if (invalid == "version")
        {
            var setup = BattleSetupJson.Deserialize(File.ReadAllText(fixture.SetupPath));
            File.WriteAllText(fixture.SetupPath, BattleSetupJson.Serialize(setup with { DataVersion = fixture.Root }));
        }
        var process = await Run(fixture.Root, arguments);
        Assert.Equal(1, process.ExitCode);
        using var document = JsonDocument.Parse(process.Stdout);
        Assert.Equal("invalid_input", document.RootElement.GetProperty("conclusion").GetString());
        Assert.Contains("--", process.Stderr);
        Assert.DoesNotContain(fixture.Root, process.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fixture.Root, process.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(2, "found")]
    [InlineData(0, "not_found_within_scope")]
    public async Task Public_cli_solves_a_setup_and_writes_the_same_path_free_report(int rounds, string conclusion)
    {
        using var fixture = new InputFiles();
        string output = Path.Combine(fixture.Root, "报告 result.json");
        var process = await Run(fixture.Root, "--input", fixture.SetupPath, "--round-limit", rounds.ToString(), "--out", output);
        Assert.True(process.ExitCode == 0, "The public solver CLI must successfully solve a synthetic exported input.");
        Assert.Equal(process.Stdout.Trim(), File.ReadAllText(output).Trim());
        using var document = JsonDocument.Parse(process.Stdout);
        Assert.Equal(conclusion, document.RootElement.GetProperty("conclusion").GetString());
        Assert.DoesNotContain(fixture.Root, process.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\", process.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("无解", process.Stdout);
        if (conclusion == "found") Assert.True(document.RootElement.GetProperty("replay").GetProperty("passed").GetBoolean());
    }

    [Fact]
    public async Task Public_front_door_builds_the_solver_and_emits_the_same_json_report()
    {
        using var fixture = new InputFiles();
        string output = Path.Combine(fixture.Root, "前门 report.json");
        var process = await RunProcess(true, fixture.Root, "--input", fixture.SetupPath, "--out", output);
        Assert.Equal(0, process.ExitCode);
        using var document = JsonDocument.Parse(process.Stdout);
        Assert.Equal("found", document.RootElement.GetProperty("conclusion").GetString());
        Assert.True(document.RootElement.GetProperty("replay").GetProperty("passed").GetBoolean());
        Assert.Equal(process.Stdout.Trim(), File.ReadAllText(output).Trim());
        Assert.DoesNotContain(fixture.Root, process.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Summary_and_quiet_writes_report_file_and_suppresses_stdout_json()
    {
        using var fixture = new InputFiles();
        string output = Path.Combine(fixture.Root, "quiet-report.json");
        var process = await Run(fixture.Root, "--input", fixture.SetupPath, "--summary", "--quiet", "--out", output);
        Assert.Equal(0, process.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(process.Stdout), $"Expected empty stdout under --quiet, got: {process.Stdout}");
        Assert.Contains("[solve-summary] conclusion=found", process.Stderr, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(File.ReadAllText(output));
        Assert.Equal("found", document.RootElement.GetProperty("conclusion").GetString());
    }

    private static Task<(int ExitCode, string Stdout, string Stderr)> Run(string cwd, params string[] arguments) =>
        RunProcess(false, cwd, arguments);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcess(bool frontDoor, string cwd, params string[] arguments)
    {
        string evidence = CliProcessCapture.CreateEvidenceDirectory();
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (frontDoor)
        {
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "pal-cli", "Pal.Build.dll"));
            start.ArgumentList.Add("solve-battle");
            start.ArgumentList.Add("--repo-root");
            start.ArgumentList.Add(RepositoryDirectory());
        }
        else start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "cli", "Pal.BattleSolver.Cli.dll"));
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return await CliProcessCapture.Run(start, evidence, TimeSpan.FromSeconds(30));
    }

    private static string ArtifactsDirectory()
    {
        return CliProcessCapture.ArtifactsDirectory();
    }

    private static string RepositoryDirectory()
    {
        return CliProcessCapture.RepositoryDirectory();
    }

    private sealed class InputFiles : IDisposable
    {
        private readonly string fixturesRoot = Path.GetFullPath(Path.Combine(ArtifactsDirectory(), "solver-cli-fixtures"));
        internal string Root { get; }
        internal string SetupPath => Path.Combine(Root, "战斗 setup.json");
        internal InputFiles(bool equipment = false)
        {
            Root = Path.Combine(fixturesRoot, "求解器 process test " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            var (setup, data) = equipment ? SolverBattleFixture.Equipment() : SolverBattleFixture.Create();
            File.WriteAllText(SetupPath, BattleSetupJson.Serialize(setup));
            File.WriteAllText(Path.Combine(Root, "data-" + data.DataVersion[7..] + ".json"), data.ExportJson());
        }
        public void Dispose()
        {
            string full = Path.GetFullPath(Root);
            if (!full.StartsWith(fixturesRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fixture cleanup must remain inside its own artifacts directory.");
            Directory.Delete(full, recursive: true);
        }
    }
}
