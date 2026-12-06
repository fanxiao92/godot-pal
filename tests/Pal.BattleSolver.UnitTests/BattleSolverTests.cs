using Pal.Core.Battle;
using Xunit;

namespace Pal.BattleSolver.Tests;

public sealed class BattleSolverTests
{
    [Theory]
    [InlineData(1, "not_found_within_scope")]
    [InlineData(2, "found")]
    public void Round_limit_does_not_acknowledge_a_checkpoint_into_the_next_turn_start(int roundLimit, string conclusion)
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x89, "setBattleResult", new() { ["result"] = 3 }),
            SolverBattleFixture.Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, playerAttack: 1,
            scripts: scripts, turnStartScript: 1);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.Win, new(RoundLimit: roundLimit)), new FixedClock());
        Assert.True(report.Conclusion == conclusion,
            "The solver must not acknowledge a completed-round checkpoint past its declared round limit.");
        Assert.Equal(roundLimit, report.Scope.Budget.RoundLimit);
        if (roundLimit == 1)
        {
            Assert.Equal("round_limit", report.Scope.StopCondition);
            Assert.Empty(report.Rounds);
            Assert.Null(report.Replay);
        }
        else
        {
            Assert.True(report.Replay!.Passed);
            Assert.Equal(ClassicBattlePhase.Won, report.Replay.Outcome);
            Assert.Single(report.Rounds);
        }
    }

    [Theory]
    [InlineData("showMagicCastAnimation")]
    [InlineData("roleHook")]
    [InlineData("battleEnd")]
    public void Solver_acknowledges_real_script_presentations_and_independent_replay_preserves_effects(string presentation)
    {
        var scripts = SolverBattleFixture.Scripts(
            presentation == "showMagicCastAnimation"
                ? SolverBattleFixture.Command(1, 0x92, "showMagicCastAnimation", new() { ["playerOperand"] = 1 })
                : SolverBattleFixture.Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            presentation == "showMagicCastAnimation"
                ? SolverBattleFixture.Command(2, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0003" })
                : presentation == "roleHook"
                    ? SolverBattleFixture.Command(2, 0x89, "setBattleResult", new() { ["result"] = 3 })
                    : SolverBattleFixture.Command(2, 0, "end", new() { ["mode"] = "keep" }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(presentation == "roleHook" ? 30000 : presentation == "battleEnd" ? 1 : 100,
            enemyAttack: presentation == "roleHook" ? 1000 : 0, playerAttack: presentation == "battleEnd" ? 1000 : 1,
            scripts: scripts, roleHookScript: presentation == "roleHook" ? 1 : 0,
            magicScript: presentation == "showMagicCastAnimation" ? 1 : 0, battleEndScript: presentation == "battleEnd" ? 1 : 0);
        string original = BattleSetupJson.Serialize(setup);
        if (presentation == "showMagicCastAnimation")
        {
            var casting = BattleSession.Start(setup, data);
            casting.SelectMagic(0, 40, 0);
            Assert.True(casting.Advance());
            Assert.Equal(presentation, casting.PendingPause?.Kind);
        }
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 1)), new FixedClock());
        Assert.True(report.Conclusion == "found", "Solver must consume real presentation receipts and verify the scripted result.");
        var battle = BattleSession.FromJson(original, data.ExportJson());
        var commands = new Queue<BattleCommand>(report.Rounds.SelectMany(round => round.Commands));
        for (int transitions = 0; transitions < 100 && battle.Result is null; transitions++)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else if (battle.Current.SelectingPlayerIndex is int selecting)
            {
                var command = commands.Dequeue();
                Assert.Equal(selecting, command.PartyIndex);
                Assert.Contains(battle.QueryCommands(selecting).Options, option => option.Command == command);
                battle.Select(command);
            }
            else Assert.True(battle.Advance());
        }
        Assert.Empty(commands);
        Assert.NotNull(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, battle.Result.Outcome);
        Assert.Equal(20, battle.Result.BranchAddress);
        Assert.Equal(130u, battle.Result.State.Cash);
        Assert.Contains(battle.Result.Events, e => e.Pause?.Kind == presentation);
        Assert.Equal(battle.Result.EventHash, report.Replay!.EventHash);
        Assert.Equal(battle.Result.RandomState, report.Replay.RandomState);
        Assert.Equal(battle.Result.Events.Count, report.Replay.EventCount);
        Assert.True(report.Replay.Passed);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void Win_or_escape_accepts_a_scripted_win_reached_during_the_escape_phase()
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x64, "enemyHpAboveJump", new() { ["percent"] = 99, ["to"] = "L0004" }),
            SolverBattleFixture.Command(2, 0x89, "setBattleResult", new() { ["result"] = 1 }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }),
            SolverBattleFixture.Command(4, 0x89, "setBattleResult", new() { ["result"] = 3 }),
            SolverBattleFixture.Command(5, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, boss: true, scripts: scripts, readyScript: 1);
        BattleResult Play(BattleCommand command)
        {
            var battle = BattleSession.Start(setup, data);
            Assert.Contains(battle.QueryCommands(0).Options, option => option.Command == command);
            battle.Select(command);
            while (battle.Result is null)
            {
                if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
                else Assert.True(battle.Advance());
            }
            return battle.Result;
        }
        Assert.Equal(ClassicBattlePhase.Lost, Play(new(BattleCommandKind.Attack, 0, 0)).Outcome);
        var escapedPhaseWin = Play(new(BattleCommandKind.Flee, 0));
        Assert.Equal(ClassicBattlePhase.Won, escapedPhaseWin.Outcome);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.WinOrEscape,
            new(RoundLimit: 1, CandidatesPerMember: 1)), new FixedClock());
        Assert.True(report.Conclusion == "found", "A real scripted win in the escape phase must satisfy WinOrEscape.");
        Assert.Equal(ClassicBattlePhase.Won, report.Replay!.Outcome);
        Assert.True(report.Replay.Passed);
        Assert.Equal(20, report.Replay.BranchAddress);
        Assert.Equal(escapedPhaseWin.EventHash, report.Replay.EventHash);
        Assert.Equal(escapedPhaseWin.RandomState, report.Replay.RandomState);
        Assert.Equal(BattleCommandKind.Flee, Assert.Single(Assert.Single(report.Rounds).Commands).Kind);
        Assert.Equal(new[] { "Win", "escape" }, report.Scope.Phases.Select(phase => phase.Phase));
        Assert.Equal("frontier_exhausted", report.Scope.Phases[0].StopCondition);
        Assert.Equal("goal_found", report.Scope.Phases[1].StopCondition);
        Assert.True(report.Scope.Phases[1].NodesEvaluated > report.Scope.Phases[0].NodesEvaluated);
        Assert.Equal(report.Scope.NodesEvaluated, report.Scope.Phases[1].NodesEvaluated);
    }

    [Theory]
    [InlineData(22, 22)]
    [InlineData(null, 20)]
    public void Continue_game_accepts_script_forced_escape_and_replays_its_continuation(int? fleeAddress, int branch)
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x89, "setBattleResult", new() { ["result"] = 65535 }),
            SolverBattleFixture.Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, scripts: scripts, readyScript: 1);
        setup = setup with { Configuration = setup.Configuration with { FleeAddress = fleeAddress } };
        string original = BattleSetupJson.Serialize(setup);
        var battle = BattleSession.Start(setup, data);
        battle.SelectAttack(0, 0);
        while (battle.Result is null)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        Assert.Equal(ClassicBattlePhase.Escaped, battle.Result.Outcome);
        Assert.Equal(65535, battle.Result.ScriptResultWord);
        Assert.Equal(branch, battle.Result.BranchAddress);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.ContinueGame, new(RoundLimit: 1)), new FixedClock());
        Assert.True(report.Conclusion == "found", "A script-forced escape must satisfy ContinueGame and preserve its continuation branch.");
        Assert.Equal(BattleGoal.ContinueGame, report.Goal);
        Assert.Equal("single_legal_playthrough", report.Scope.Strategy);
        Assert.All(report.Rounds.SelectMany(r => r.Commands), command => Assert.Equal(BattleCommandKind.Attack, command.Kind));
        Assert.True(report.Replay!.Passed);
        Assert.Equal(ClassicBattlePhase.Escaped, report.Replay.Outcome);
        Assert.Equal(branch, report.Replay.BranchAddress);
        Assert.Equal(battle.Result.EventHash, report.Replay.EventHash);
        Assert.Equal(battle.Result.RandomState, report.Replay.RandomState);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void One_hit_win_is_replayed_from_setup_with_catalog_commands_and_matching_event_hash()
    {
        var (setup, data) = SolverBattleFixture.Create();
        string original = BattleSetupJson.Serialize(setup);
        var report = new BattleSolver().Solve(new(setup, data), new FixedClock());
        Assert.True(report.Conclusion == "found", "A one-hit legal attack must produce a replay-verified win.");
        Assert.Equal(BattleGoal.Win, report.Goal);
        Assert.Equal("goal_found", report.Scope.StopCondition);
        var round = Assert.Single(report.Rounds);
        Assert.Equal(1, round.Round);
        var command = Assert.Single(round.Commands);
        Assert.Equal(new BattleCommand(BattleCommandKind.Attack, 0, 0), command);
        var battle = BattleSession.Start(setup, data);
        Assert.Contains(battle.QueryCommands(command.PartyIndex).Options, option => option.Command == command);
        battle.Select(command);
        while (battle.Result is null)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        Assert.Equal(ClassicBattlePhase.Won, battle.Result.Outcome);
        Assert.True(report.Replay!.Passed);
        Assert.Equal(battle.Result.EventHash, report.Replay.EventHash);
        Assert.Equal(battle.Result.RandomState, report.Replay.RandomState);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
        var again = new BattleSolver().Solve(new(setup, data), new FixedClock());
        Assert.Equal(report.Replay, again.Replay);
    }

    [Theory]
    [InlineData(BattleGoal.Lose, BattleSource.Story, true, 30000, 1000, ClassicBattlePhase.Lost)]
    [InlineData(BattleGoal.ContinueGame, BattleSource.Story, true, 30000, 1000, ClassicBattlePhase.Lost)]
    [InlineData(BattleGoal.WinOrEscape, BattleSource.Encounter, false, 30000, 0, ClassicBattlePhase.Escaped)]
    [InlineData(BattleGoal.WinOrEscape, BattleSource.Encounter, false, 1, 0, ClassicBattlePhase.Won)]
    public void Requested_goals_use_the_real_outcome_and_continuation_branch(BattleGoal goal,
        BattleSource source, bool lossBranch, int enemyHp, int enemyAttack, ClassicBattlePhase outcome)
    {
        var (setup, data) = SolverBattleFixture.Create(enemyHp, enemyAttack, playerAttack: 1000);
        setup = setup with { Configuration = setup.Configuration with { Source = source, LossAddress = lossBranch ? 21 : null } };
        var report = new BattleSolver().Solve(new(setup, data, goal, new(RoundLimit: 1)), new FixedClock());
        Assert.True(report.Goal == goal && report.Conclusion == "found", "Requested goal must be met by a verified real terminal outcome.");
        Assert.Equal(outcome, report.Replay!.Outcome);
        Assert.Equal(outcome == ClassicBattlePhase.Lost ? 21 : outcome == ClassicBattlePhase.Escaped ? 22 : 20, report.Replay.BranchAddress);
        Assert.True(report.Replay.Passed);
        if (goal == BattleGoal.WinOrEscape && outcome == ClassicBattlePhase.Won)
            Assert.DoesNotContain(report.Rounds.SelectMany(round => round.Commands), command => command.Kind == BattleCommandKind.Flee);
        if (goal == BattleGoal.ContinueGame)
            Assert.All(report.Rounds.SelectMany(round => round.Commands), command => Assert.Equal(BattleCommandKind.Attack, command.Kind));
    }

    [Theory]
    [InlineData(BattleSource.Story, false, BattleGoal.Win)]
    [InlineData(BattleSource.Story, true, BattleGoal.ContinueGame)]
    [InlineData(BattleSource.Encounter, false, BattleGoal.WinOrEscape)]
    public void Defaults_follow_source_and_loss_branch_and_request_can_override(BattleSource source, bool lossBranch, BattleGoal expected)
    {
        var (setup, data) = SolverBattleFixture.Create();
        setup = setup with { Configuration = new(18, false, 0, 20, lossBranch ? 21 : null, 22, source) };
        var report = new BattleSolver().Solve(new(setup, data), new FixedClock());
        Assert.True(report.Goal == expected, "Default goal must follow the declared source and loss branch.");
        Assert.Equal("found", report.Conclusion);
        var forced = new BattleSolver().Solve(new(setup, data, BattleGoal.Lose, new(RoundLimit: 1)), new FixedClock());
        Assert.Equal(BattleGoal.Lose, forced.Goal);
        Assert.Equal("not_found_within_scope", forced.Conclusion);
        Assert.Null(forced.Replay);
        var storedLose = BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup with
            { Configuration = setup.Configuration with { Goal = BattleGoal.Lose } }));
        var saved = new BattleSolver().Solve(new(storedLose, data, Budget: new(RoundLimit: 1)), new FixedClock());
        Assert.Equal(BattleGoal.Lose, saved.Goal);
        Assert.Equal("not_found_within_scope", saved.Conclusion);
        Assert.Equal("found", new BattleSolver().Solve(new(storedLose, data, BattleGoal.Win), new FixedClock()).Conclusion);
    }

    [Theory]
    [InlineData(0, 1, 30, "node_limit", 1)]
    [InlineData(0, 100, 0, "round_limit", 0)]
    [InlineData(10, 100, 30, "time_limit", 0)]
    [InlineData(11, 100, 30, "time_limit", 0)]
    public void First_reached_budget_is_reported_with_the_declared_search_scope(long elapsed, int nodes,
        int rounds, string stop, int evaluated)
    {
        var (setup, data) = SolverBattleFixture.Create(30000);
        var budget = new SearchBudget(BeamWidth: 3, NodeLimit: nodes, TimeLimitMilliseconds: 10, RoundLimit: rounds);
        var report = new BattleSolver().Solve(new(setup, data, Budget: budget), new ConstantClock(elapsed));
        Assert.True(report.Scope.StopCondition == stop, "The first reached search budget must determine the stop condition.");
        Assert.Equal("not_found_within_scope", report.Conclusion);
        Assert.Equal(budget, report.Scope.Budget);
        Assert.Equal(evaluated, report.Scope.NodesEvaluated);
        Assert.Equal(elapsed, report.Scope.ElapsedMilliseconds);
        Assert.Contains("beam_width", report.Scope.PruningRules);
        Assert.Null(report.Replay);
        Assert.Empty(report.Rounds);
    }

    [Fact]
    public void Deadline_is_checked_during_rule_advancement_and_cap_is_explicit_and_real()
    {
        var (setup, data) = SolverBattleFixture.Create();
        var cap = new SearchBudget(CandidatesPerMember: 1, TimeLimitMilliseconds: 10);
        var found = new BattleSolver().Solve(new(setup, data, Budget: cap), new ConstantClock(9));
        Assert.True(found.Scope.PruningRules.Contains("candidates_per_member"), "Enabled member candidate pruning must be declared.");
        Assert.Equal("found", found.Conclusion);
        Assert.Equal(2, found.Scope.NodesEvaluated);
        var stopped = new BattleSolver().Solve(new(setup, data, Budget: cap), new DeadlineClock());
        Assert.Equal("time_limit", stopped.Scope.StopCondition);
        Assert.Equal("not_found_within_scope", stopped.Conclusion);
        Assert.Null(stopped.Replay);
        var noEscapeBudget = new BattleSolver().Solve(new(setup, data, BattleGoal.WinOrEscape,
            new(NodeLimit: 1)), new FixedClock());
        Assert.Equal("node_limit", noEscapeBudget.Scope.StopCondition);
        Assert.Single(noEscapeBudget.Scope.Phases);
        Assert.Equal("not_found_within_scope", noEscapeBudget.Conclusion);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("budget")]
    [InlineData("goal")]
    public void Invalid_input_is_a_safe_report_including_untrusted_version_text(string invalid)
    {
        var (setup, data) = SolverBattleFixture.Create();
        const string privatePath = "C:\\秘密目录\\战斗 input.json";
        if (invalid == "version") setup = setup with { DataVersion = privatePath };
        SolveReport? report = null;
        var error = Record.Exception(() => report = new BattleSolver().Solve(new(setup, data,
            invalid == "goal" ? (BattleGoal)99 : null, invalid == "budget" ? new(BeamWidth: 0) : null), new FixedClock()));
        Assert.True(error is null && report?.Conclusion == "invalid_input", "Invalid public input must return a sanitized invalid_input report.");
        Assert.NotNull(report!.Diagnostic);
        Assert.Null(report.Replay);
        Assert.Empty(report.Rounds);
        Assert.DoesNotContain(privatePath, System.Text.Json.JsonSerializer.Serialize(report));
    }

    private sealed class DeadlineClock : ISolverClock
    {
        private int reads;
        public long ElapsedMilliseconds => ++reads < 3 ? 0 : 10;
    }
    private sealed class ConstantClock(long elapsed) : ISolverClock { public long ElapsedMilliseconds => elapsed; }
    private sealed class FixedClock : ISolverClock { public long ElapsedMilliseconds => 0; }
}
