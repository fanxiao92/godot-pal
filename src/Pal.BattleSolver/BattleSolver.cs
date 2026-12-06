using Pal.Core.Battle;

namespace Pal.BattleSolver;

/// <summary>Monotonic milliseconds supplied by the host. A clock instance belongs to one solve.</summary>
public interface ISolverClock { long ElapsedMilliseconds { get; } }
public sealed record SearchBudget(int BeamWidth = 16, int NodeLimit = 1000, long TimeLimitMilliseconds = 5000,
    int RoundLimit = 30, int? CandidatesPerMember = null);
public sealed record SolveRequest(BattleSetup Setup, BattleDataRepository Data, BattleGoal? Goal = null,
    SearchBudget? Budget = null);
public sealed record SearchScope(SearchBudget Budget, IReadOnlyList<string> PruningRules, string StopCondition,
    int NodesEvaluated, long ElapsedMilliseconds)
{
    public IReadOnlyList<SearchPhaseStop> Phases { get; init; } = [];
    public string Strategy { get; init; } = "round_beam_search";
    public string NodeDefinition { get; init; } = "From-setup search prefix reconstructions, including partial round selections; excludes input validation and independent replay.";
}
public sealed record SearchPhaseStop(string Phase, string StopCondition, int NodesEvaluated);
public sealed record RoundCommands(int Round, IReadOnlyList<BattleCommand> Commands);
public sealed record ReplayVerification(bool Passed, ClassicBattlePhase Outcome, int BranchAddress,
    string EventHash, int EventCount, uint RandomState)
{
    public long ElapsedMilliseconds { get; init; }
}
public sealed record SolveReport(string Conclusion, BattleGoal Goal, SearchScope Scope,
    IReadOnlyList<RoundCommands> Rounds, ReplayVerification? Replay = null, string? Diagnostic = null);

public sealed class BattleSolver
{
    public SolveReport Solve(SolveRequest request, ISolverClock clock)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(request.Setup);
            ArgumentNullException.ThrowIfNull(request.Data);
            var budget = request.Budget ?? new();
            if (budget.BeamWidth < 1 || budget.NodeLimit < 1 || budget.TimeLimitMilliseconds < 0 ||
                budget.RoundLimit < 0 || budget.CandidatesPerMember is < 1 ||
                (request.Goal.HasValue && !Enum.IsDefined(request.Goal.Value))) return InvalidInput();
            // Validate the complete Core input even if a search budget is already exhausted.
            _ = BattleSession.Start(request.Setup, request.Data);
            return new Search(request, clock).Run();
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or
            KeyNotFoundException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            // Neither exception messages nor unvalidated setup/version strings cross the report boundary.
            return InvalidInput();
        }
    }

    public static SolveReport InvalidInput() => new("invalid_input", BattleGoal.Win,
        new(new(), [], "invalid_input", 0, 0), [], Diagnostic: "Input, fixed data, goal or budget is invalid.");

    private sealed class SearchStopped(string reason) : Exception { internal string Reason { get; } = reason; }

    private sealed class Search(SolveRequest request, ISolverClock clock)
    {
        private readonly SearchBudget budget = request.Budget ?? new();
        private readonly BattleGoal goal = request.Goal ?? request.Setup.Configuration.Goal;
        private readonly List<SearchPhaseStop> phases = [];
        private int nodes;
        private long elapsed;
        private string stop = "frontier_exhausted";
        private BattleSession? winner;
        private IReadOnlyList<RoundCommands> winningRounds = [];

        internal SolveReport Run()
        {
            SearchFor(goal == BattleGoal.WinOrEscape ? BattleGoal.Win : goal);
            if (winner is null && goal == BattleGoal.WinOrEscape && stop is not ("node_limit" or "time_limit")) SearchFor(BattleGoal.WinOrEscape);
            if (winner is null) return Report("not_found_within_scope", [], null);
            // A separate fresh execution verifies the result and event stream before publishing a solution.
            long verificationStart = ReadClock();
            var replay = Rebuild(winningRounds, [], verification: true);
            long verificationElapsed = ReadClock() - verificationStart;
            var expected = winner.Result!;
            var actual = replay.Result!;
            bool verified = actual.Outcome == expected.Outcome && actual.BranchAddress == expected.BranchAddress &&
                actual.RandomState == expected.RandomState && actual.EventHash == expected.EventHash &&
                BattleSetupJson.Serialize(request.Setup with { State = actual.State }) ==
                BattleSetupJson.Serialize(request.Setup with { State = expected.State });
            if (!verified) throw new InvalidOperationException("Independent battle replay disagreed with search.");
            stop = "goal_found";
            return Report("found", winningRounds, new(true, actual.Outcome, actual.BranchAddress,
                actual.EventHash, actual.Events.Count, actual.RandomState) { ElapsedMilliseconds = verificationElapsed });
        }

        private void SearchFor(BattleGoal phaseGoal)
        {
            stop = "frontier_exhausted";
            var frontier = new List<IReadOnlyList<RoundCommands>> { Array.Empty<RoundCommands>() };
            try
            {
                CheckTime();
                if (budget.RoundLimit == 0) stop = "round_limit";
                for (int depth = 0; depth < budget.RoundLimit && frontier.Count > 0 && winner is null; depth++)
                {
                    var next = new List<(IReadOnlyList<RoundCommands> Rounds, long Score)>();
                    foreach (var prefix in frontier)
                    {
                        Expand(prefix, [], next, phaseGoal);
                        if (winner is not null) break;
                    }
                    if (winner is not null) break;
                    frontier = next.OrderByDescending(node => node.Score).Take(budget.BeamWidth).Select(node => node.Rounds).ToList();
                    stop = frontier.Count > 0 ? "round_limit" : "frontier_exhausted";
                }
            }
            catch (SearchStopped stopped) { stop = stopped.Reason; }
            phases.Add(new(phaseGoal == BattleGoal.WinOrEscape ? "escape" : phaseGoal.ToString(),
                winner is not null ? "goal_found" : stop, nodes));
        }

        private SolveReport Report(string conclusion, IReadOnlyList<RoundCommands> rounds, ReplayVerification? replay)
        {
            var pruning = new List<string>();
            if (goal != BattleGoal.ContinueGame)
            {
                pruning.Add("beam_width");
                pruning.Add("non_flee_only_in_win_or_lose_phase");
                if (goal == BattleGoal.WinOrEscape) pruning.Add("flee_only_in_escape_phase");
                if (budget.CandidatesPerMember.HasValue) pruning.Add("candidates_per_member");
            }
            return new(conclusion, goal, new(budget, pruning.ToArray(), stop, nodes, elapsed)
                { Phases = phases.ToArray(), Strategy = goal == BattleGoal.ContinueGame ? "single_legal_playthrough" : "round_beam_search" }, rounds, replay);
        }

        private void Expand(IReadOnlyList<RoundCommands> prefix, IReadOnlyList<BattleCommand> partial,
            List<(IReadOnlyList<RoundCommands> Rounds, long Score)> next, BattleGoal phaseGoal)
        {
            CheckTime();
            if (nodes >= budget.NodeLimit) throw new SearchStopped("node_limit");
            nodes++;
            var battle = Rebuild(prefix, partial);
            if (battle.Current.SelectingPlayerIndex is int selecting && battle.Result is null)
            {
                var candidates = battle.QueryCommands(selecting).Options.Where(option =>
                    phaseGoal == BattleGoal.WinOrEscape ? option.Command.Kind == BattleCommandKind.Flee :
                        option.Command.Kind != BattleCommandKind.Flee);
                if (phaseGoal == BattleGoal.ContinueGame) candidates = candidates.Take(1);
                else if (budget.CandidatesPerMember is int cap) candidates = candidates.Take(cap);
                foreach (var option in candidates)
                {
                    Expand(prefix, partial.Append(option.Command).ToArray(), next, phaseGoal);
                    if (winner is not null) return;
                }
                return;
            }
            int round = battle.Current.Round;
            FinishRound(battle);
            var rounds = prefix.Append(new RoundCommands(round, partial)).ToArray();
            bool met = battle.Result is { } result && (phaseGoal switch
            {
                BattleGoal.Lose => result.Outcome == ClassicBattlePhase.Lost,
                BattleGoal.WinOrEscape => result.Outcome is ClassicBattlePhase.Won or ClassicBattlePhase.Escaped,
                BattleGoal.ContinueGame => result.Outcome is ClassicBattlePhase.Won or ClassicBattlePhase.Escaped ||
                    (result.Outcome == ClassicBattlePhase.Lost && request.Setup.Configuration.LossAddress is not null),
                _ => result.Outcome == ClassicBattlePhase.Won
            });
            if (met)
            {
                winner = battle;
                winningRounds = rounds;
            }
            else if (battle.Result is null)
                next.Add((rounds, phaseGoal == BattleGoal.Lose ? -battle.Current.Players.Sum(player => (long)player.Hp) :
                    battle.Current.Players.Sum(player => (long)player.Hp) - battle.Current.Enemies.Sum(enemy => (long)enemy.Hp)));
        }

        private BattleSession Rebuild(IReadOnlyList<RoundCommands> rounds, IReadOnlyList<BattleCommand> partial, bool verification = false)
        {
            var battle = BattleSession.Start(request.Setup, request.Data);
            foreach (var round in rounds)
            {
                foreach (var command in round.Commands)
                {
                    if (!verification) CheckTime();
                    battle.Select(command);
                }
                FinishRound(battle, verification);
            }
            foreach (var command in partial)
            {
                if (!verification) CheckTime();
                battle.Select(command);
            }
            return battle;
        }

        private void FinishRound(BattleSession battle, bool verification = false)
        {
            int round = battle.Current.Round;
            while (battle.Result is null && battle.Current.SelectingPlayerIndex is null && battle.Current.Round <= round)
            {
                if (!verification) CheckTime();
                if (battle.PendingPause is { Kind: "roundBoundary" } && battle.Current.Round >= budget.RoundLimit) return;
                if (battle.PendingPause is { } pause) battle.Acknowledge(pause.Sequence);
                else if (!battle.Advance()) throw new InvalidOperationException("Battle made no progress at a round boundary.");
                if (!verification) CheckTime();
            }
        }

        private long ReadClock()
        {
            long value = clock.ElapsedMilliseconds;
            if (value < elapsed) throw new ArgumentException("Host clock must be nonnegative and monotonic.");
            return value;
        }

        private void CheckTime()
        {
            elapsed = ReadClock();
            if (elapsed >= budget.TimeLimitMilliseconds) throw new SearchStopped("time_limit");
        }
    }
}
