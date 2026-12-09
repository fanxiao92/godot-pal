using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.BattleSolver;
using Pal.Core.Battle;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

[TestSuite, RequireGodotRuntime]
[TestCategory("E2E"), TestCategory("RealAssets")]
public class SolverYamlEntryTests
{
    [TestCase(true, "world_battle_rounds", Timeout = 60000)]
    [TestCase(false, "world_battle_rounds", Timeout = 60000)]
    [TestCase(true, "walk_to", Timeout = 60000)]
    [TestCase(false, "walk_to", Timeout = 60000)]
    [TestCase(true, "battle_attack_rounds", Timeout = 60000)]
    [TestCase(false, "battle_attack_rounds", Timeout = 60000)]
    public async Task Real_yaml_policy_and_legacy_battle_entries_publish_verified_solver_reports(bool policy, string action)
    {
        using var fixture = CreateFixture(action, out string[] arguments);
        string battleCondition = action == "battle_attack_rounds"
            ? "battle.active == true && battle.mode == AttackMenu" : "worldBattle.active == true && worldBattle.mode == AttackMenu";
        string beforeBattle = action == "battle_attack_rounds" ? "advance_dialogue" : "wait";
        var document = YamlScenarioDocument.Parse($$"""
            name: synthetic-solver-yaml
            timeoutSeconds: 30
            battleCapacity: 1
            usePolicyDriver: {{policy.ToString().ToLowerInvariant()}}
            args: {{JsonSerializer.Serialize(arguments)}}
            steps:
              - action: wait
                condition: "updates >= 1"
                timeoutMs: 15000
              - action: key_tap
                key: Enter
              - action: {{beforeBattle}}
                condition: "{{battleCondition}}"
                timeoutMs: 15000
              - action: {{action}}
                targetX: 160
                targetY: 112
                autoBattleOnEncounter: false
                maxRounds: 250
                timeoutMs: 15000
                battleTimeoutMs: 15000
            """);
        string artifactRoot = OS.GetEnvironment("PAL_E2E_ARTIFACTS_DIR");
        if (string.IsNullOrWhiteSpace(artifactRoot)) artifactRoot = Path.Combine(
            Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../..")), ".artifacts", "429");
        string artifacts = Path.Combine(artifactRoot, "synthetic-yaml-" + Guid.NewGuid().ToString("N"));
        var result = await YamlE2ERunner.RunAsync(document, 0, artifacts, artifacts, false, "synthetic");
        AssertThat(result.Status).IsEqual("passed");
        string[] reports = Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories);
        AssertThat(reports.Length).OverrideFailureMessage(
            "Every runnable YAML battle entry must publish its verified solver report through the shared real menu driver.")
            .IsEqual(1);
        var report = JsonSerializer.Deserialize<SolveReport>(File.ReadAllText(reports.Single()))!;
        AssertThat(report.Replay is { Passed: true }).IsTrue();
        string battleDirectory = Path.GetDirectoryName(reports.Single())!;
        AssertThat(File.ReadAllText(Path.Combine(battleDirectory, "expected-result.json")))
            .IsEqual(File.ReadAllText(Path.Combine(battleDirectory, "actual-result.json")));
        AssertThat(File.Exists(Path.Combine(battleDirectory, "replay-verification.json"))).IsTrue();
    }

    [TestCase(true, Timeout = 60000)]
    [TestCase(false, Timeout = 60000)]
    public async Task Real_yaml_session_cannot_pass_with_an_accepted_battle_that_was_not_fully_verified(bool policy)
    {
        using var fixture = CreateFixture("world_battle_rounds", out string[] arguments);
        var document = YamlScenarioDocument.Parse($$"""
            name: synthetic-unverified-battle
            timeoutSeconds: 30
            battleCapacity: 1
            usePolicyDriver: {{policy.ToString().ToLowerInvariant()}}
            args: {{JsonSerializer.Serialize(arguments)}}
            steps:
              - action: wait
                condition: "updates >= 1"
                timeoutMs: 15000
              - action: key_tap
                key: Enter
              - action: wait
                condition: "worldBattle.active == true && worldBattle.mode == AttackMenu"
                timeoutMs: 15000
            """);
        string artifactRoot = OS.GetEnvironment("PAL_E2E_ARTIFACTS_DIR");
        if (string.IsNullOrWhiteSpace(artifactRoot)) artifactRoot = Path.Combine(
            Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../..")), ".artifacts", "429");
        string artifacts = Path.Combine(artifactRoot, "synthetic-unverified-" + Guid.NewGuid().ToString("N"));
        InvalidOperationException? failure = null;
        try { await YamlE2ERunner.RunAsync(document, 0, artifacts, artifacts, false, "synthetic"); }
        catch (InvalidOperationException error) { failure = error; }
        AssertThat(failure is not null && failure.Message.Contains("accepted battle was not fully verified", StringComparison.Ordinal))
            .OverrideFailureMessage("A YAML session must reject an accepted battle before releasing Main unless its complete owned result was verified.")
            .IsTrue();
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(artifacts, "e2e-results", document.Name + ".phase0.json")));
        AssertThat(result.RootElement.GetProperty("Status").GetString()).IsEqual("failed");
        AssertThat(result.RootElement.GetProperty("L1Passed").GetBoolean()).IsTrue();
        AssertThat(Directory.GetFiles(artifacts, "battle-setup.json", SearchOption.AllDirectories).Length).IsEqual(1);
        AssertThat(Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories).Length).IsEqual(0);
    }

    [TestCase(false, 1, Timeout = 60000)]
    [TestCase(false, 2, Timeout = 60000)]
    [TestCase(true, 1, Timeout = 60000)]
    [TestCase(true, 2, Timeout = 60000)]
    public async Task Native_battle_source_and_shared_phase_pool_cover_adjacent_requests_and_recreated_main_sessions(bool adjacent, int capacity)
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        var firstCommands = JsonNode.Parse(commands)!.AsArray();
        var encounterCommands = JsonNode.Parse(commands)!.AsArray();
        encounterCommands[1]!["battleSource"] = "encounter";
        encounterCommands[1]!["isBoss"] = false;
        encounterCommands[1]!["fleeTarget"] = "L0002";
        if (adjacent)
        {
            firstCommands[2] = JsonNode.Parse("""{"label":"L0002","op":"startBattle","battleSource":"encounter","enemyTeamId":1,"lossTarget":null,"isBoss":false,"fleeTarget":"L0003","next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}}""");
            firstCommands.Add(JsonNode.Parse("""{"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}"""));
        }
        static void Author(Pal.Game.Resources.PalWorldRoleBaseline role) { role.AttackStrength = 999; role.Magic = new int[32]; }
        using var first = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, firstCommands.ToJsonString(), authorRole: Author);
        using var second = adjacent ? null : new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, encounterCommands.ToJsonString(), authorRole: Author);
        string[] Args(WorldBattleCommandsTests.SyntheticBattleCommandsFixture fixture) =>
            ["--world-manifest", fixture.ManifestUri, "--campaign-data", fixture.CampaignDataUri, "--battle-seed", "1"];
        string steps = JsonSerializer.Serialize(new YamlScenarioStep[]
        {
            new() { Action = "wait", Condition = "updates >= 1" },
            new() { Action = "key_tap", Key = "Enter" },
            new() { Action = "wait", Condition = "worldBattle.active == true && worldBattle.mode == AttackMenu" },
            new() { Action = "world_battle_rounds", BattleTimeoutMs = 15000 }
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        string secondSession = adjacent ? "" : $"  - name: recreated-main\n    args: {JsonSerializer.Serialize(Args(second!))}\n    steps: {steps}";
        var document = YamlScenarioDocument.Parse($$"""
            name: synthetic-native-source-pool
            timeoutSeconds: 30
            battleCapacity: {{capacity}}
            sessions:
              - name: first-main
                args: {{JsonSerializer.Serialize(Args(first))}}
                steps: {{steps}}
            {{secondSession}}
            """);
        string root = OS.GetEnvironment("PAL_E2E_ARTIFACTS_DIR");
        if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(
            Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../..")), ".artifacts", "429");
        string artifacts = Path.Combine(root, "synthetic-source-pool-" + Guid.NewGuid().ToString("N"));
        InvalidOperationException? failure = null;
        try { await YamlE2ERunner.RunAsync(document, 0, artifacts, artifacts, false, "synthetic"); }
        catch (InvalidOperationException error) { failure = error; }
        AssertThat(capacity == 1 ? failure?.Message == "battle_capacity_exhausted" : failure is null)
            .OverrideFailureMessage("The phase pool must survive Main replacement and charge each adjacent accepted request exactly once, failing scope exhaustion immediately.").IsTrue();
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(artifacts, "e2e-results", document.Name + ".phase0.json")));
        AssertThat(result.RootElement.GetProperty("Status").GetString()).IsEqual(capacity == 1 ? "failed" : "passed");
        AssertThat(result.RootElement.GetProperty("L1Passed").GetBoolean()).IsTrue();
        string[] setups = Directory.GetFiles(artifacts, "battle-setup.json", SearchOption.AllDirectories);
        AssertThat(setups.Length).IsEqual(2);
        string storyDirectory = Path.GetDirectoryName(setups.Single(path => BattleSetupJson.Deserialize(File.ReadAllText(path)).Configuration.Source == BattleSource.Story))!;
        string encounterDirectory = Path.GetDirectoryName(setups.Single(path => BattleSetupJson.Deserialize(File.ReadAllText(path)).Configuration.Source == BattleSource.Encounter))!;
        AssertThat(storyDirectory != encounterDirectory).IsTrue();
        var storySetup = BattleSetupJson.Deserialize(File.ReadAllText(Path.Combine(storyDirectory, "battle-setup.json")));
        var encounterSetup = BattleSetupJson.Deserialize(File.ReadAllText(Path.Combine(encounterDirectory, "battle-setup.json")));
        AssertThat(storySetup.Configuration.Goal).IsEqual(BattleGoal.Win);
        AssertThat(encounterSetup.Configuration.Goal).IsEqual(BattleGoal.WinOrEscape);
        AssertThat(File.ReadAllText(Path.Combine(storyDirectory, "actual-result.json")))
            .IsEqual(File.ReadAllText(Path.Combine(storyDirectory, "expected-result.json")));
        var firstResult = JsonSerializer.Deserialize<BattleResult>(File.ReadAllText(Path.Combine(storyDirectory, "actual-result.json")))!;
        if (adjacent) AssertThat(encounterSetup.RandomState).IsEqual(firstResult.RandomState);
        string[] reports = Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories);
        AssertThat(reports.Length).IsEqual(capacity);
        foreach (string path in reports)
        {
            var report = JsonSerializer.Deserialize<SolveReport>(File.ReadAllText(path))!;
            string directory = Path.GetDirectoryName(path)!;
            var setup = BattleSetupJson.Deserialize(File.ReadAllText(Path.Combine(directory, "battle-setup.json")));
            AssertThat(report.Goal).IsEqual(setup.Configuration.Goal);
            AssertThat(report.Conclusion).IsEqual("found");
            AssertThat(report.Replay is { Passed: true, Outcome: ClassicBattlePhase.Won }).IsTrue();
            AssertThat(File.ReadAllText(Path.Combine(directory, "actual-result.json")))
                .IsEqual(File.ReadAllText(Path.Combine(directory, "expected-result.json")));
        }
        using var encounterBudget = JsonDocument.Parse(File.ReadAllText(Path.Combine(encounterDirectory, "battle-budget.json")));
        AssertThat(encounterBudget.RootElement.GetProperty("UsedBattles").GetInt32()).IsEqual(capacity);
        AssertThat(encounterBudget.RootElement.GetProperty("SolverAttempted").GetBoolean()).IsEqual(capacity == 2);
        if (capacity == 1)
            AssertThat(encounterBudget.RootElement.GetProperty("Diagnostic").GetString()).IsEqual("未尝试：执行预算");
        else
            AssertThat(Directory.GetFiles(artifacts, "replay-verification.json", SearchOption.AllDirectories).Length).IsEqual(2);
    }

    private static IDisposable CreateFixture(string action, out string[] arguments)
    {
        if (action == "battle_attack_rounds")
        {
            var story = new AuthoredStoryFixture("Win");
            arguments = ["--story-profile", story.StoryUri, "--battle-visual-profile", story.VisualUri, "--battle-seed", "1"];
            return story;
        }
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        var world = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, commands,
            authorRole: role => { role.AttackStrength = 999; role.Magic = new int[32]; });
        arguments = ["--world-manifest", world.ManifestUri, "--campaign-data", world.CampaignDataUri, "--battle-seed", "1"];
        return world;
    }
}
