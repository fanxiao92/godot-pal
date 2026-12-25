using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Game.Battle;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

[TestSuite, RequireGodotRuntime]
[TestCategory("Smoke")]
public class BattleBudgetTransportTests
{
    private const string Battles = """
        [
          {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
          {"label":"L0002","op":"startBattle","battleSource":"encounter","enemyTeamId":1,"lossTarget":null,"isBoss":false,"fleeTarget":"L0003","next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
          {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
        ]
        """;

    private static Main CreateMain(WorldBattleCommandsTests.SyntheticBattleCommandsFixture fixture)
    {
        var main = new Main();
        main.Configure(GameSceneConfiguration.Create(assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        return main;
    }

    [TestCase(Timeout = 20000)]
    public async Task Battle_acceptance_is_committed_after_publication_with_its_original_timestamp()
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, Battles, startOnEnter: true);
        var main = CreateMain(fixture);
        string root = Path.Combine(Path.GetTempPath(), "pal-acceptance-" + Guid.NewGuid().ToString("N"));
        var budget = new PlaytestRunBudget(Time.GetTicksMsec(), 8000, battleCapacity: 1);
        using var binding = budget.Bind(main, root);
        using var host = new StartupSceneHost(main);
        int? chargedDuringPublication = null;
        ulong publishedAt = 0;
        void Published()
        {
            if (chargedDuringPublication.HasValue || PlaytestRunBudget.FindAcceptedBattle(main) is null) return;
            chargedDuringPublication = budget.UsedBattles;
            publishedAt = Time.GetTicksMsec();
        }
        main.UpdateCompleted += Published;
        try
        {
            await host.Wait(() => chargedDuringPublication.HasValue);
            var request = PlaytestRunBudget.FindAcceptedBattle(main)!;
            AssertThat(chargedDuringPublication == 0).OverrideFailureMessage(
                "Battle acceptance must not charge or persist inside Main.UpdateCompleted.").IsTrue();
            AssertThat(budget.UsedBattles).IsEqual(1);
            budget.ObserveMain(main, root, Time.GetTicksMsec());
            string directory = Path.Combine(root, "battles", request.Id.ToString("N"));
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "battle-budget.json")));
            var allowance = json.RootElement.GetProperty("Allowance").Deserialize<PlaytestBattleAllowance>()!;
            AssertThat(allowance.RequestId == request.Id && allowance.AcceptedAt <= publishedAt
                && allowance.Deadline == allowance.AcceptedAt + 3_600_000 && allowance.RoundLimit == 250).IsTrue();
            AssertThat(budget.ConstrainBattle(request.Id, 100, 2, Time.GetTicksMsec()).Deadline).IsEqual(allowance.AcceptedAt + 100);
            AssertThat(budget.UsedBattles).IsEqual(1);
        }
        finally
        {
            main.UpdateCompleted -= Published;
            binding.Dispose();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task Battle_acceptance_stops_before_another_update_even_during_a_policy_gap(bool blockArtifacts)
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, Battles, startOnEnter: true);
        var main = CreateMain(fixture);
        string root = Path.Combine(Path.GetTempPath(), "pal-policy-gap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        if (blockArtifacts) File.WriteAllText(Path.Combine(root, "battles"), "not a directory");
        var budget = new PlaytestRunBudget(Time.GetTicksMsec(), 8000, battleCapacity: blockArtifacts ? 1 : 0);
        using var binding = budget.Bind(main, root);
        using var host = new StartupSceneHost(main);
        var tree = main.GetTree();
        var gap = new TaskCompletionSource();
        int? published = null;
        bool processingAtPublication = false;
        ulong deadline = Time.GetTicksMsec() + 8000;
        void Observe()
        {
            if (published.HasValue || PlaytestRunBudget.FindAcceptedBattle(main) is null) return;
            published = host.UpdateCount;
            processingAtPublication = main.IsProcessing();
        }
        void EndGap()
        {
            if (published.HasValue || main.Failure is not null || Time.GetTicksMsec() > deadline) gap.TrySetResult();
        }
        main.UpdateCompleted += Observe;
        tree.ProcessFrame += EndGap;
        try
        {
            await gap.Task; // No pending host wait or budget check while production accepts the request.
            AssertThat(processingAtPublication && !main.IsProcessing() && published == host.UpdateCount).IsTrue();
            AssertThat(main.Failure is null && host.Failures.Count == 0).IsTrue();
            Exception? caught = null;
            try { await host.NextUpdate(() => budget.Check(Time.GetTicksMsec())); }
            catch (Exception error) { caught = error; }
            AssertThat(host.UpdateCount == published).IsTrue();
            if (blockArtifacts)
            {
                AssertThat(caught is IOException).IsTrue();
                AssertThat(budget.UsedBattles).IsEqual(1);
            }
            else
            {
                AssertThat(caught?.Message).IsEqual("battle_capacity_exhausted");
                var request = PlaytestRunBudget.FindAcceptedBattle(main)!;
                string directory = Path.Combine(root, "battles", request.Id.ToString("N"));
                AssertThat(File.Exists(Path.Combine(directory, "battle-setup.json"))).IsTrue();
                AssertThat(Directory.GetFiles(directory, "data-*.json").Length).IsEqual(1);
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "battle-budget.json")));
                AssertThat(json.RootElement.GetProperty("SolverAttempted").GetBoolean()).IsFalse();
                AssertThat(json.RootElement.GetProperty("Diagnostic").GetString()).IsEqual("未尝试：执行预算");
            }
        }
        finally
        {
            tree.ProcessFrame -= EndGap;
            main.UpdateCompleted -= Observe;
            binding.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Battle_binding_flushes_on_detach_and_releases_the_actual_owner_before_main_replacement()
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, Battles, startOnEnter: true);
        string root = Path.Combine(Path.GetTempPath(), "pal-battle-detach-" + Guid.NewGuid().ToString("N"));
        var budget = new PlaytestRunBudget(Time.GetTicksMsec(), 8000, battleCapacity: 1);
        try
        {
            for (int session = 0; session < 2; session++)
            {
                var main = CreateMain(fixture);
                using var host = new StartupSceneHost(main);
                await host.Wait(() => PlaytestRunBudget.FindAcceptedBattle(main) is not null);
                var owner = main.Dynamic!.Trigger!;
                var request = owner.PendingBattle!;
                var field = typeof(TriggerScriptSession).GetField(nameof(TriggerScriptSession.BattleStarted), BindingFlags.Instance | BindingFlags.NonPublic)!;
                int Subscriptions() => ((Delegate?)field.GetValue(owner))?.GetInvocationList().Length ?? 0;
                int initial = Subscriptions();
                using var binding = budget.Bind(main, root);
                AssertThat(Subscriptions()).IsEqual(initial + 1);
                if (session == 0)
                {
                    binding.Dispose();
                    budget.CompleteBattle(request.Id, Time.GetTicksMsec());
                    budget.EnsureSessionCompleted(Time.GetTicksMsec());
                }
                else
                {
                    var primary = new OperationCanceledException();
                    budget.DetachAfterFailure(primary);
                    AssertThat((primary.Data["battle.cleanup"] as Exception)?.Message).IsEqual("battle_capacity_exhausted");
                }
                AssertThat(Subscriptions()).IsEqual(initial);
                AssertThat(budget.UsedBattles).IsEqual(1);
                AssertThat(File.Exists(Path.Combine(root, "battles", request.Id.ToString("N"), "battle-budget.json"))).IsTrue();
                AssertThat(main.Failure is null).IsTrue();
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestCase(1, false, Timeout = 60000)]
    [TestCase(2, false, Timeout = 60000)]
    [TestCase(1, true, Timeout = 60000)]
    public async Task Battle_replay_preserves_adjacent_receipts_and_stops_at_the_owned_round_limit(int capacity, bool defend)
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, Battles,
            authorRole: role => { role.AttackStrength = 999; role.Magic = new int[32]; }, startOnEnter: true);
        var main = CreateMain(fixture);
        string root = Path.Combine(Path.GetTempPath(), "pal-battle-replay-" + Guid.NewGuid().ToString("N"));
        var budget = new PlaytestRunBudget(Time.GetTicksMsec(), 30000, capacity);
        using var binding = budget.Bind(main, root);
        using var host = new StartupSceneHost(main);
        void Check() => budget.Check(Time.GetTicksMsec());
        async Task Frame() => await host.NextUpdate(Check);
        int taps = 0;
        Task Tap(Key key)
        {
            taps++;
            if (!defend) return YamlE2ERunner.TapKeyAsync(host, key, Check, Frame);
            // Exercise a real non-winning input instead of the planned one-hit attack. Keep the
            // press pending through feedback so the checkpoint must unwind the first half of Tap.
            async Task ThroughFeedback()
            {
                do { await Frame(); }
                while (main.WorldBattleMode != StoryBattlePresentation.RoundBoundary && main.WorldBattle?.Result is null);
            }
            return YamlE2ERunner.TapKeyAsync(host, Key.D, Check, ThroughFeedback);
        }
        try
        {
            await host.Wait(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var first = PlaytestRunBudget.FindAcceptedBattle(main)!;
            string directory = Path.Combine(root, "battles", first.Id.ToString("N"));
            using var accepted = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "battle-budget.json")));
            ulong start = accepted.RootElement.GetProperty("Allowance").GetProperty("AcceptedAt").GetUInt64();
            int? checkpointUpdate = null;
            bool liveAtCheckpoint = false;
            void Published()
            {
                if (main.WorldBattleMode != StoryBattlePresentation.RoundBoundary || checkpointUpdate.HasValue) return;
                checkpointUpdate = host.UpdateCount;
                liveAtCheckpoint = main.IsProcessing() && Input.IsKeyPressed(Key.D);
            }
            var driver = new GameplayDriver(main, host.Runner, () => host.UpdateCount, () => 0, Check, Frame, Tap,
                (key, pressed) => host.SendRaw(key, pressed), root, root, false, "synthetic", budget);
            var policy = new ScriptedYamlPolicy("budget", [new YamlScenarioStep
            {
                Action = "world_battle_rounds", BattleTimeoutMs = 15000, MaxRounds = defend ? 1 : 250
            }]);
            const string limit = "The real battle completed its round limit (1) without a terminal result.";
            string? failure = null;
            main.UpdateCompleted += Published;
            try { await driver.RunPolicyAsync(policy, "budget", "replay", "", budget.WallclockDeadline, maxSteps: 2); }
            catch (InvalidOperationException error) when (error.Message is limit or "battle_capacity_exhausted") { failure = error.Message; }
            finally { main.UpdateCompleted -= Published; }
            AssertThat(main.Failure is null && host.Failures.Count == 0).IsTrue();
            AssertThat(budget.UsedBattles).IsEqual(capacity);
            using var solved = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "battle-budget.json")));
            AssertThat(solved.RootElement.GetProperty("Stage").GetString()).IsEqual("solver_input_processed");
            AssertThat(solved.RootElement.GetProperty("Allowance").GetProperty("Deadline").GetUInt64()).IsEqual(start + 15000);
            if (defend)
            {
                AssertThat(failure).IsEqual(limit);
                AssertThat(taps == 1 && liveAtCheckpoint && checkpointUpdate == host.UpdateCount).IsTrue();
                AssertThat(!main.IsProcessing() && !Input.IsKeyPressed(Key.D)).IsTrue();
                AssertThat(ReferenceEquals(PlaytestRunBudget.FindAcceptedBattle(main), first)
                    && ReferenceEquals(main.WorldBattle, first.Session) && first.Session.Result is null
                    && main.WorldBattleMode == StoryBattlePresentation.RoundBoundary).IsTrue();
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "replay-failure.json")));
                AssertThat(json.RootElement.GetProperty("Diagnostic").GetString()).IsEqual(limit);
                AssertThat(json.RootElement.GetProperty("PauseKind").GetString()).IsEqual("roundBoundary");
                AssertThat(json.RootElement.GetProperty("Round").GetInt32()).IsEqual(1);
                return;
            }
            AssertThat(failure == (capacity == 1 ? "battle_capacity_exhausted" : null)).IsTrue();
            AssertThat(File.ReadAllText(Path.Combine(directory, "actual-result.json")))
                .IsEqual(File.ReadAllText(Path.Combine(directory, "expected-result.json")));
            string[] budgets = Directory.GetFiles(root, "battle-budget.json", SearchOption.AllDirectories);
            AssertThat(budgets.Length).IsEqual(2);
            string adjacent = Array.Find(budgets, path => Path.GetDirectoryName(path) != directory)!;
            using var second = JsonDocument.Parse(File.ReadAllText(adjacent));
            AssertThat(second.RootElement.GetProperty("UsedBattles").GetInt32()).IsEqual(capacity);
            AssertThat(second.RootElement.GetProperty("SolverAttempted").GetBoolean()).IsEqual(capacity == 2);
            AssertThat(Directory.GetFiles(root, "battle-setup.json", SearchOption.AllDirectories).Length).IsEqual(2);
            AssertThat(Directory.GetFiles(root, "data-*.json", SearchOption.AllDirectories).Length).IsEqual(2);
            AssertThat(Directory.GetFiles(root, "solve-report.json", SearchOption.AllDirectories).Length).IsEqual(capacity);
            if (capacity == 2)
            {
                budget.EnsureSessionCompleted(Time.GetTicksMsec());
                AssertThat(Directory.GetFiles(root, "replay-verification.json", SearchOption.AllDirectories).Length).IsEqual(2);
            }
            else AssertThat(!main.IsProcessing() && second.RootElement.GetProperty("ScopeFailure").GetString() == failure).IsTrue();
        }
        finally
        {
            binding.Dispose();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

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
