using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

[TestSuite, RequireGodotRuntime]
[TestCategory("Smoke")]
public class BattleBudgetTransportTests
{
    [TestCase("battleCapacity: 1\nphases:\n  - name: empty-override\n    battleCapacity:\n")]
    [TestCase("battleCapacity: 0\ntimeoutSeconds: 0\n")]
    public void Runtime_yaml_budget_scalars_reject_empty_overrides_and_nonpositive_exploration_scope(string yaml)
    {
        bool rejected = false;
        try { YamlScenarioDocument.Parse(yaml).CreateRunBudget(0, 0); }
        catch (InvalidDataException) { rejected = true; }
        AssertThat(rejected).OverrideFailureMessage(
            "Runtime YAML must reject an explicitly empty budget override or nonpositive timeout, rather than inherit or clamp it silently.").IsTrue();
    }

    [TestCase]
    public void Phase_budget_gives_each_accepted_request_its_original_hour_without_recharging_duplicates()
    {
        var budget = new PlaytestRunBudget(0, explorationTimeoutMs: 200, battleCapacity: 2);
        var firstId = Guid.NewGuid();
        var first = budget.ObserveBattle(firstId, 50)!;
        var duplicate = budget.ObserveBattle(firstId, 150)!;
        AssertThat(first.Deadline == 3_600_050 && ReferenceEquals(first, duplicate) && budget.UsedBattles == 1)
            .OverrideFailureMessage("An accepted request needs its own full hour, and repeated observations must retain the original allowance.").IsTrue();
        Exception? failure = null;
        try { budget.Check(201); } catch (Exception error) { failure = error; }
        AssertThat(failure).OverrideFailureMessage("The exploration deadline must not cut an active battle short.").IsNull();
    }

    [TestCase]
    public void Phase_budget_shares_capacity_and_excludes_the_union_of_adjacent_battle_times_from_exploration()
    {
        var budget = new PlaytestRunBudget(0, explorationTimeoutMs: 100, battleCapacity: 2);
        var first = Guid.NewGuid();
        var adjacent = Guid.NewGuid();
        budget.ObserveBattle(first, 80);
        budget.ObserveBattle(adjacent, 80);
        budget.CompleteBattle(first, 300);
        budget.CompleteBattle(adjacent, 400);
        AssertThat(budget.ExplorationDeadline(400) == 420 && budget.UsedBattles == 2)
            .OverrideFailureMessage("Sessions must share one pool and exploration must exclude the active-time union, without double-counting adjacent requests.").IsTrue();
        AssertThat(budget.ObserveBattle(Guid.NewGuid(), 400) is null && budget.ScopeFailure == "battle_capacity_exhausted")
            .OverrideFailureMessage("Exhausting the declared phase scope must reject the next distinct request.").IsTrue();
    }

    [TestCase]
    public void Phase_budget_action_scope_cannot_extend_the_original_allowance_or_the_host_limits()
    {
        var budget = new PlaytestRunBudget(0, explorationTimeoutMs: 200, battleCapacity: 1);
        var id = Guid.NewGuid();
        budget.ObserveBattle(id, 50);
        var smaller = budget.ConstrainBattle(id, battleTimeoutMs: 100, roundLimit: 2, now: 75);
        AssertThat(smaller.Deadline == 150 && smaller.RoundLimit == 2)
            .OverrideFailureMessage("An action's smaller battle scope starts at acceptance, rather than restarting the battle clock.").IsTrue();
        bool rejected = false;
        try { budget.ConstrainBattle(id, 3_600_001, 251, 75); }
        catch (InvalidDataException) { rejected = true; }
        AssertThat(rejected).OverrideFailureMessage("External actions must not expand the host's one-hour or 250-round bounds.").IsTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Battle_scope_survives_yaml_policy_saved_trace_and_external_action_json(bool defaults)
    {
        var doc = YamlScenarioDocument.Parse($"""
            name: budget-transport
            battleCapacity: 2
            phases:
              - name: nested
                sessions:
                  - name: first
                    steps:
                      - action: walk_to
                        timeoutMs: 200
                        {(defaults ? "" : "maxRounds: 2")}
                        {(defaults ? "" : "battleTimeoutMs: 15000")}
            """);
        var session = doc.ResolveSessionsForPhase(0)[0];
        var action = await new ScriptedYamlPolicy(doc.Name, session.Steps).DecideNextAsync(new());
        AssertThat(action is not null).IsTrue();
        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(action));
        AssertThat(serialized.RootElement.TryGetProperty("BattleTimeoutMs", out var time)).OverrideFailureMessage(
            "The per-battle wallclock must survive YAML to policy action, separately from the exploration step timeout.").IsTrue();
        AssertThat(time.GetInt32()).IsEqual(defaults ? 3_600_000 : 15_000);
        AssertThat(action!.MaxRounds).IsEqual(defaults ? 250 : 2);
        AssertThat(action.TimeoutMs).IsEqual(200);
        string repository = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../.."));
        string tracePath = Path.Combine(repository, ".artifacts", "429", "budget-transport-" + Guid.NewGuid().ToString("N"), "trace.json");
        new ReplayTraceDocument { Entries = [new() { Action = action }] }.Save(tracePath);
        var replayed = await new ReplayTracePolicy(ReplayTraceDocument.Load(tracePath)).DecideNextAsync(new());
        var external = JsonSerializer.Deserialize<PlaytestAction>(serialized.RootElement.GetRawText());
        AssertThat(JsonSerializer.Serialize(replayed)).IsEqual(JsonSerializer.Serialize(action));
        AssertThat(JsonSerializer.Serialize(external)).IsEqual(JsonSerializer.Serialize(action));
    }
}
