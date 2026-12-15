using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Battle;

namespace Pal.BattleSolver;

/// <summary>Monotonic milliseconds supplied by the host. A clock instance belongs to one solve.</summary>
public interface ISolverClock { long ElapsedMilliseconds { get; } }
public sealed record SearchBudget(int BeamWidth = 16, int NodeLimit = 1000, long TimeLimitMilliseconds = 5000,
    int RoundLimit = 30, int? CandidatesPerMember = null);
public sealed record SolveRequest(BattleSetup Setup, BattleDataRepository Data, BattleGoal? Goal = null,
    SearchBudget? Budget = null, IReadOnlyList<BattleEquipmentReplacement>? EquipmentPlan = null);
public sealed record SearchScope(SearchBudget Budget, IReadOnlyList<string> PruningRules, string StopCondition,
    int NodesEvaluated, long ElapsedMilliseconds)
{
    public IReadOnlyList<SearchPhaseStop> Phases { get; init; } = [];
    public string Strategy { get; init; } = "round_beam_search";
    public string NodeDefinition { get; init; } = "From-setup search prefix reconstructions, including partial round selections; excludes input validation and independent replay.";
}
public sealed record SearchPhaseStop(string Phase, string StopCondition, int NodesEvaluated);
public sealed record RoundCommands(int Round, IReadOnlyList<BattleCommand> Commands)
{
    public IReadOnlyList<bool> Choices { get; init; } = [];
}
public sealed record ReplayVerification(bool Passed, ClassicBattlePhase Outcome, int BranchAddress,
    string EventHash, int EventCount, uint RandomState)
{
    public long ElapsedMilliseconds { get; init; }
}
public sealed record SolveReport(string Conclusion, BattleGoal Goal, SearchScope Scope,
    IReadOnlyList<RoundCommands> Rounds, ReplayVerification? Replay = null, string? Diagnostic = null)
{
    public IReadOnlyList<NearMiss> NearMisses { get; init; } = [];
    public BattleEquipmentCatalog? Equipment { get; init; }
    public BattleEquipmentCatalog? OriginalEquipment { get; init; }
    public string? FailureStage { get; init; }
    public string? FailureReason { get; init; }
    public string EquipmentMeaning { get; init; } = "OriginalEquipment describes the exported actual wallet and stock. Equipment describes the effective search input after the optional hypothetical plan; it is not a claim of current real ownership or cash.";
    public IReadOnlyList<BattleEquipmentReplacement> EquipmentPlan { get; init; } = [];
    public string EquipmentPlanMeaning { get; init; } = "Ordered real-script inventory changes on a private setup; a StoreId assumes access only when a missing copy is purchased at its real quote. Story reachability is unverified. No automatic acquisition or borrowed equipment.";
    public string EquipmentExecutionScope { get; init; } = $"At most {BattleDataRepository.EquipmentPlanStepLimit} combined original instructions and virtual presentation steps per plan, shared across replacements; at most {BattleDataRepository.EquipmentPlanNestingLimit} nested script invocations. Interactive decisions, exceeded limits or a resulting setup outside the existing Core battle input domain reject the plan as invalid input; domain switches are preserved.";
    public string NearMissRanking { get; init; } = "Highest negative remaining enemy HP (Lose: negative remaining party HP); ties use ordinal command-prefix order. Distinct evaluated terminal or completed-round prefixes only, at most three; not a proof of impossibility.";
}

public sealed partial class BattleSolver
{
    private readonly ILogger<BattleSolver> _logger;

    public BattleSolver(ILoggerFactory? loggerFactory = null)
    {
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<BattleSolver>();
    }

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
                (request.Goal.HasValue && !Enum.IsDefined(request.Goal.Value)))
            {
                BattleSolverLog.SolveInputRejected(_logger, "input", "invalid_budget_or_goal");
                return InvalidInput();
            }
            // Validate the complete Core input even if a search budget is already exhausted.
            var rootSession = BattleSession.StartHeadless(request.Setup, request.Data, NullLoggerFactory.Instance);
            var plan = request.EquipmentPlan?.ToArray() ?? [];
            BattleSetup effective;
            try { effective = plan.Length == 0 ? request.Setup : request.Data.ApplyEquipmentPlan(request.Setup, plan); }
            catch (EquipmentPlanRejectedException rejected)
            {
                string reason = rejected.Reason switch
                {
                    EquipmentPlanRejection.StepLimit => "replay_step_limit",
                    EquipmentPlanRejection.NestingLimit => "replay_nesting_limit",
                    _ => "interactive_decision_outside_replay_scope"
                };
                BattleSolverLog.SolveInputRejected(_logger, "equipment_plan", reason);
                return InvalidInput() with { FailureStage = "equipment_plan", FailureReason = reason, EquipmentPlan = plan,
                    Diagnostic = "Equipment replay did not enter search: the plan exceeds the declared replay scope; no claim about battle solvability is made." };
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or KeyNotFoundException or
                InvalidOperationException or NotSupportedException or OverflowException)
            {
                BattleSolverLog.SolveInputRejected(_logger, "equipment_plan", "invalid_plan");
                return InvalidInput() with { FailureStage = "equipment_plan", FailureReason = "invalid_plan", EquipmentPlan = plan,
                    Diagnostic = "Equipment replay did not enter search: check the explicit plan, eligibility, inventory and purchase assumptions." };
            }
            if (plan.Length != 0)
            {
                try { rootSession = BattleSession.StartHeadless(effective, request.Data, NullLoggerFactory.Instance); }
                catch (Exception error) when (error is ArgumentException or InvalidDataException or KeyNotFoundException or
                    InvalidOperationException or NotSupportedException or OverflowException)
                {
                    BattleSolverLog.SolveInputRejected(_logger, "equipment_plan", "unsupported_effective_battle_setup");
                    return InvalidInput() with { FailureStage = "equipment_plan", FailureReason = "unsupported_effective_battle_setup",
                        EquipmentPlan = plan, Diagnostic = "Equipment replay did not enter search: existing Core input-domain checks reject the resulting setup. No battle rules or equipment-domain switches were expanded." };
                }
            }
            var goal = request.Goal ?? effective.Configuration.Goal;
            BattleSolverLog.SolveStarted(_logger, effective.Configuration.EnemyTeamId, goal,
                budget.BeamWidth, budget.NodeLimit, budget.RoundLimit);
            var report = new Search(request with { Setup = effective, EquipmentPlan = plan }, clock, request.Setup, rootSession).Run();
            BattleSolverLog.SolveCompleted(_logger, effective.Configuration.EnemyTeamId, report.Goal,
                report.Conclusion, report.Scope.StopCondition, report.Scope.NodesEvaluated, report.Scope.ElapsedMilliseconds);
            return report;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or
            KeyNotFoundException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            // Neither exception messages nor unvalidated setup/version strings cross the report boundary.
            BattleSolverLog.SolveInputRejected(_logger, "input", "invalid_input");
            return InvalidInput();
        }
    }

    public static SolveReport InvalidInput() => new("invalid_input", BattleGoal.Win,
        new(new(), [], "invalid_input", 0, 0), [], Diagnostic: "Input, fixed data, goal, equipment plan or budget is invalid.")
        { FailureStage = "input", FailureReason = "invalid_input" };

    private sealed class SearchStopped(string reason) : Exception { internal string Reason { get; } = reason; }

    private sealed class Search(SolveRequest request, ISolverClock clock, BattleSetup originalSetup, BattleSession rootSession)
    {
        private const long MajorBossEnemyHpThreshold = 10000L;
        private const long FinalBossEnemyHpThreshold = 18000L;
        private readonly SearchBudget budget = request.Budget ?? new();
        private readonly BattleGoal goal = request.Goal ?? request.Setup.Configuration.Goal;
        private readonly IReadOnlyDictionary<int, (int HpGain, int MpGain, bool IsPartyScope)> pureRecoveryConsumables =
            request.Data.GetPureRecoveryConsumables();
        private readonly IReadOnlySet<int> reviveConsumables =
            request.Data.GetReviveConsumables();
        private readonly IReadOnlySet<int> hidingConsumables =
            request.Data.GetHidingConsumables();
        private readonly IReadOnlyDictionary<int, int> magicRequiredBattleItems =
            request.Data.GetMagicRequiredBattleItems();
        private readonly long initialEnemyHp =
            rootSession.Current.Enemies.Where(e => !e.IsEmpty && e.Hp > 0).Sum(e => (long)e.Hp);
        private readonly IReadOnlyDictionary<int, (int BaseDamage, int HealAmount, bool IsRevive, bool IsProtectBuff, bool IsPartyScope)> magicSummaries =
            request.Data.GetMagicSummaries();
        private readonly List<SearchPhaseStop> phases = [];
        private int nodes;
        private int activeNodeLimit;
        private long activeTimeLimit;
        private int activeBeamWidth;
        private int? activeCandidatesPerMember;
        private long elapsed;
        private string stop = "frontier_exhausted";
        private BattleSession? winner;
        private IReadOnlyList<RoundCommands> winningRounds = [];
        private readonly List<(string Key, long Score, IReadOnlyList<RoundCommands> Rounds)> nearMisses = [];

        internal SolveReport Run()
        {
            if (goal == BattleGoal.WinOrEscape)
            {
                // Reserve a bounded slice of the node/time budget for the escape fallback phase so
                // an unwinnable encounter that hits the win phase cap still attempts to escape.
                int escapeNodeReserve = budget.NodeLimit > 1 ? Math.Max(1, Math.Min(budget.BeamWidth * 2, budget.NodeLimit / 4)) : 0;
                int winNodeLimit = Math.Max(1, budget.NodeLimit - escapeNodeReserve);
                long winTimeLimit = budget.TimeLimitMilliseconds > 1
                    ? Math.Max(1L, budget.TimeLimitMilliseconds * 3 / 4)
                    : budget.TimeLimitMilliseconds;
                SearchWinWithDeepProbe(winNodeLimit, winTimeLimit);
                if (winner is null && nodes < budget.NodeLimit && ReadClock() < budget.TimeLimitMilliseconds)
                    SearchFor(BattleGoal.WinOrEscape, budget.NodeLimit, budget.TimeLimitMilliseconds, budget.BeamWidth, budget.CandidatesPerMember);
            }
            else if (goal == BattleGoal.Win)
            {
                SearchWinWithDeepProbe(budget.NodeLimit, budget.TimeLimitMilliseconds);
            }
            else
            {
                SearchFor(goal, budget.NodeLimit, budget.TimeLimitMilliseconds, budget.BeamWidth, budget.CandidatesPerMember);
            }
            if (winner is null) return Report("not_found_within_scope", [], null);
            // A separate fresh execution verifies the result and event stream before publishing a solution.
            long verificationStart = ReadClock();
            var replay = Rebuild(winningRounds, [], verification: true);
            long verificationElapsed = ReadClock() - verificationStart;
            var expected = winner.Result!;
            var actual = replay.Result!;
            bool verified = actual.Outcome == expected.Outcome && actual.BranchAddress == expected.BranchAddress &&
                actual.RandomState == expected.RandomState &&
                BattleSetupJson.Serialize(request.Setup with { State = actual.State }) ==
                BattleSetupJson.Serialize(request.Setup with { State = expected.State });
            if (!verified) throw new InvalidOperationException("Independent battle replay disagreed with search.");
            stop = "goal_found";
            return Report("found", winningRounds, new(true, actual.Outcome, actual.BranchAddress,
                actual.EventHash, actual.Events.Count, actual.RandomState) { ElapsedMilliseconds = verificationElapsed });
        }

        private void SearchWinWithDeepProbe(int nodeLimit, long timeLimit)
        {
            if (budget.BeamWidth > 1 && nodeLimit >= 60)
            {
                int greedyNodeLimit = Math.Min(nodeLimit - 1, Math.Max(20, nodeLimit * 35 / 100));
                int greedyCandidates = budget.CandidatesPerMember.HasValue
                    ? Math.Min(2, budget.CandidatesPerMember.Value) : 2;
                SearchFor(BattleGoal.Win, greedyNodeLimit, timeLimit, beamWidth: 1,
                    candidatesPerMember: greedyCandidates, recordPhase: false);
            }
            if (winner is null && budget.BeamWidth > 2 && nodes < nodeLimit && ReadClock() < timeLimit && nodeLimit >= 80)
            {
                int probeNodeLimit = Math.Min(nodeLimit - 1, Math.Max(40, nodeLimit * 70 / 100));
                int probeCandidates = budget.CandidatesPerMember.HasValue
                    ? Math.Min(3, budget.CandidatesPerMember.Value) : 3;
                SearchFor(BattleGoal.Win, probeNodeLimit, timeLimit, beamWidth: 2,
                    candidatesPerMember: probeCandidates, recordPhase: false);
            }
            if (winner is null && nodes < nodeLimit && ReadClock() < timeLimit)
                SearchFor(BattleGoal.Win, nodeLimit, timeLimit, budget.BeamWidth, budget.CandidatesPerMember,
                    recordPhase: true);
            else
                phases.Add(new("Win", winner is not null ? "goal_found" : stop, nodes));
        }

        private void SearchFor(BattleGoal phaseGoal, int nodeLimit, long timeLimit, int beamWidth,
            int? candidatesPerMember, bool recordPhase = true)
        {
            activeNodeLimit = nodeLimit;
            activeTimeLimit = timeLimit;
            activeBeamWidth = beamWidth;
            activeCandidatesPerMember = candidatesPerMember;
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
                    frontier = next.OrderByDescending(node => node.Score).Take(activeBeamWidth).Select(node => node.Rounds).ToList();
                    stop = frontier.Count > 0 ? "round_limit" : "frontier_exhausted";
                }
            }
            catch (SearchStopped stopped) { stop = stopped.Reason; }
            if (recordPhase)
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
                pruning.Add("equivalent_target_dedup");
                pruning.Add("dominated_consumable_pruning");
                if (budget.CandidatesPerMember.HasValue) pruning.Add("candidates_per_member");
            }
            return new(conclusion, goal, new(budget, pruning.ToArray(), stop, nodes, elapsed)
                { Phases = phases.ToArray(), Strategy = goal == BattleGoal.ContinueGame ? "single_legal_playthrough" : "round_beam_search" }, rounds, replay)
                { NearMisses = conclusion == "not_found_within_scope"
                    ? nearMisses.Select(BuildNearMiss).ToArray() : [],
                    Equipment = request.Data.GetEquipmentCatalog(request.Setup), OriginalEquipment = request.Data.GetEquipmentCatalog(originalSetup),
                    EquipmentPlan = request.EquipmentPlan ?? [] };
        }

        private void Expand(IReadOnlyList<RoundCommands> prefix, IReadOnlyList<BattleCommand> partial,
            List<(IReadOnlyList<RoundCommands> Rounds, long Score)> next, BattleGoal phaseGoal)
        {
            CheckTime();
            if (nodes >= activeNodeLimit) throw new SearchStopped("node_limit");
            nodes++;
            var battle = Rebuild(prefix, partial);
            if (battle.Current.SelectingPlayerIndex is int selecting && battle.Result is null)
            {
                var candidates = PruneCandidates(battle, battle.QueryCommands(selecting).Options, phaseGoal);
                foreach (var option in candidates)
                {
                    Expand(prefix, partial.Append(option.Command).ToArray(), next, phaseGoal);
                    if (winner is not null) return;
                }
                return;
            }
            int round = battle.Current.Round;
            var rounds = prefix.Append(new RoundCommands(round, partial)).ToArray();
            ExpandResolution(battle, prefix, round, partial, [], next, phaseGoal);
        }

        private void ExpandResolution(BattleSession battle, IReadOnlyList<RoundCommands> prefix, int round,
            IReadOnlyList<BattleCommand> partial, IReadOnlyList<bool> roundChoices,
            List<(IReadOnlyList<RoundCommands> Rounds, long Score)> next, BattleGoal phaseGoal)
        {
            var rounds = prefix.Append(new RoundCommands(round, partial) { Choices = roundChoices }).ToArray();
            FinishRound(battle);
            if (battle.PendingPause is { Category: BattlePauseCategory.Choice })
            {
                foreach (bool choice in new[] { true, false })
                {
                    CheckTime();
                    if (nodes >= activeNodeLimit) throw new SearchStopped("node_limit");
                    nodes++;
                    var nextChoices = roundChoices.Append(choice).ToArray();
                    var branched = Rebuild(prefix, partial, roundChoices: nextChoices);
                    ExpandResolution(branched, prefix, round, partial, nextChoices, next, phaseGoal);
                    if (winner is not null) return;
                }
                return;
            }
            if (battle.Result is null) Consider(battle, rounds);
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
                    battle.Current.Players.Count(player => player.Hp > 0) * 10000L
                    + battle.Current.Players.Sum(player => (long)player.Hp) * 2L
                    - battle.Current.Enemies.Sum(enemy => (long)enemy.Hp) * 3L));
            else Consider(battle, rounds);
        }

        private void Consider(BattleSession battle, IReadOnlyList<RoundCommands> rounds)
        {
            string key = string.Join(";", rounds.Select(r => r.Round + ":" + string.Join(",", r.Commands.Select(c =>
                FormattableString.Invariant($"{(int)c.Kind}/{c.PartyIndex}/{c.TargetSlot}/{c.ObjectId}")))
                + (r.Choices.Count == 0 ? "" : "[" + string.Join(",", r.Choices.Select(b => b ? "1" : "0")) + "]")));
            long score = goal == BattleGoal.Lose ? -battle.Current.Players.Sum(p => (long)Math.Max(0, p.Hp)) :
                -battle.Current.Enemies.Sum(e => (long)Math.Max(0, e.Hp));
            nearMisses.RemoveAll(n => n.Key == key);
            nearMisses.Add((key, score, rounds));
            var ranked = nearMisses.OrderByDescending(n => n.Score).ThenBy(n => n.Key, StringComparer.Ordinal).Take(3).ToArray();
            nearMisses.Clear();
            nearMisses.AddRange(ranked);
        }

        private NearMiss BuildNearMiss((string Key, long Score, IReadOnlyList<RoundCommands> Rounds) entry)
        {
            var battle = BattleSession.StartHeadless(request.Setup, request.Data, NullLoggerFactory.Instance);
            for (int i = 0; i < entry.Rounds.Count; i++)
            {
                foreach (var command in entry.Rounds[i].Commands)
                    battle.Select(command);
                bool stopAtBoundary = i == entry.Rounds.Count - 1;
                FinishRound(battle, verification: true, stopAtRoundBoundary: stopAtBoundary, choices: entry.Rounds[i].Choices);
            }
            return new(entry.Score, battle.Result?.Outcome ?? battle.Current.Phase, entry.Rounds,
                battle.EventHash, battle.RandomState, NearMissDiagnosis.Observe(battle.Events, battle.Current))
                { Endpoint = battle.Result is null ? "completed_round_prefix" : "terminal", EventCount = battle.Events.Count };
        }

        private BattleSession Rebuild(IReadOnlyList<RoundCommands> rounds, IReadOnlyList<BattleCommand> partial,
            bool verification = false, IReadOnlyList<bool>? roundChoices = null, Action<BattleSession>? completedBoundary = null)
        {
            var battle = verification ? BattleSession.StartHeadless(request.Setup, request.Data, NullLoggerFactory.Instance)
                : rootSession.Restart(captureEventStates: false, autoContinueUntilRound: budget.RoundLimit, loggerFactory: NullLoggerFactory.Instance);
            foreach (var round in rounds)
            {
                foreach (var command in round.Commands)
                {
                    if (!verification) CheckTime();
                    battle.Select(command);
                }
                FinishRound(battle, verification, choices: round.Choices);
            }
            foreach (var command in partial)
            {
                if (!verification) CheckTime();
                battle.Select(command);
            }
            if (roundChoices is { Count: > 0 })
                FinishRound(battle, verification, completedBoundary: completedBoundary, choices: roundChoices);
            return battle;
        }

        private void FinishRound(BattleSession battle, bool verification = false, Action<BattleSession>? completedBoundary = null,
            bool stopAtRoundBoundary = false, IReadOnlyList<bool>? choices = null)
        {
            int round = battle.Current.Round;
            int choiceIndex = 0;
            while (battle.Result is null && battle.Current.SelectingPlayerIndex is null && battle.Current.Round <= round)
            {
                if (!verification) CheckTime();
                if (battle.PendingPause is { Category: BattlePauseCategory.RoundBoundary }) completedBoundary?.Invoke(battle);
                if (battle.PendingPause is { Category: BattlePauseCategory.RoundBoundary }
                    && (stopAtRoundBoundary || battle.Current.Round >= budget.RoundLimit)) return;
                if (battle.PendingPause is { Category: BattlePauseCategory.Choice } choicePause)
                {
                    if (choices is not null && choiceIndex < choices.Count)
                        battle.SelectChoice(choicePause.Sequence, choices[choiceIndex++]);
                    else return;
                }
                else if (battle.PendingPause is { } pause) battle.Acknowledge(pause.Sequence);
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

        private IEnumerable<BattleCommandOption> PruneCandidates(BattleSession battle,
            IReadOnlyList<BattleCommandOption> options, BattleGoal phaseGoal)
        {
            var filtered = options.Where(option =>
                phaseGoal == BattleGoal.WinOrEscape ? option.Command.Kind == BattleCommandKind.Flee :
                    option.Command.Kind != BattleCommandKind.Flee).ToList();
            if (phaseGoal == BattleGoal.ContinueGame) return filtered.Take(1);
            if (phaseGoal == BattleGoal.Lose)
            {
                int loseCap = budget.CandidatesPerMember is int memberCap && memberCap > 0 ? Math.Min(memberCap, 2) : 2;
                var loseCandidates = filtered
                    .Where(o => o.Command.Kind is BattleCommandKind.Attack or BattleCommandKind.Defend)
                    .OrderBy(o => o.Command.Kind == BattleCommandKind.Attack ? 0 : 1)
                    .Take(loseCap)
                    .ToList();
                return loseCandidates.Count > 0 ? loseCandidates : filtered.Take(1);
            }

            // 1. Equivalent target deduplication: among single-target options with the same command kind and object ID,
            // keep only the first slot for each identical live target signature.
            var deduped = new List<BattleCommandOption>(filtered.Count);
            var seenTargets = new HashSet<(BattleCommandKind, int, BattleCommandTarget, string)>();
            foreach (var option in filtered)
            {
                if (option.Target is BattleCommandTarget.Enemy or BattleCommandTarget.Ally && option.Command.TargetSlot >= 0)
                {
                    string sig = TargetSignature(battle.Current, option.Target, option.Command.TargetSlot);
                    if (!seenTargets.Add((option.Command.Kind, option.Command.ObjectId, option.Target, sig)))
                        continue;
                }
                deduped.Add(option);
            }

            // 2. Zero-value recovery pruning & missing-reagent magic pruning (Win goal only).
            if (phaseGoal == BattleGoal.Win)
            {
                var combat = battle.Current;
                bool anyDead = combat.Players.Any(p => p.Hp <= 0);
                var availableBattleItems = new HashSet<int>();
                foreach (var opt in filtered)
                    if (opt.Command.Kind is BattleCommandKind.UseItem or BattleCommandKind.ThrowItem)
                        availableBattleItems.Add(opt.Command.ObjectId);
                var useful = new List<BattleCommandOption>(deduped.Count);
                foreach (var option in deduped)
                {
                    if (IsZeroBenefitRecovery(combat, option, anyDead)) continue;
                    if (option.Command.Kind == BattleCommandKind.Magic
                        && magicRequiredBattleItems.TryGetValue(option.Command.ObjectId, out int reqItem)
                        && !availableBattleItems.Contains(reqItem))
                        continue;
                    useful.Add(option);
                }
                if (useful.Count > 0) deduped = useful;
            }

            if (pureRecoveryConsumables.Count > 1)
            {
                var kept = new List<BattleCommandOption>(deduped.Count);
                foreach (var option in deduped)
                {
                    if (option.Command.Kind == BattleCommandKind.UseItem
                        && pureRecoveryConsumables.TryGetValue(option.Command.ObjectId, out var profile))
                    {
                        bool dominated = deduped.Any(other =>
                            other.Command.Kind == BattleCommandKind.UseItem
                            && other.Command.ObjectId != option.Command.ObjectId
                            && other.Target == option.Target
                            && other.Command.TargetSlot == option.Command.TargetSlot
                            && pureRecoveryConsumables.TryGetValue(other.Command.ObjectId, out var otherProfile)
                            && otherProfile.IsPartyScope == profile.IsPartyScope
                            && otherProfile.HpGain >= profile.HpGain
                            && otherProfile.MpGain >= profile.MpGain
                            && (otherProfile.HpGain > profile.HpGain || otherProfile.MpGain > profile.MpGain
                                || other.Command.ObjectId < option.Command.ObjectId));
                        if (dominated) continue;
                    }
                    kept.Add(option);
                }
                deduped = kept;
            }

            // Dominated pure-heal magic pruning (Win goal): if a caster can cast a strictly stronger pure-heal
            // magic with the same target and scope, drop the weaker redundant heal so it doesn't crowd out top-K slots.
            if (phaseGoal == BattleGoal.Win && deduped.Count > 1)
            {
                var keptMagics = new List<BattleCommandOption>(deduped.Count);
                foreach (var option in deduped)
                {
                    if (option.Command.Kind == BattleCommandKind.Magic
                        && magicSummaries.TryGetValue(option.Command.ObjectId, out var mag)
                        && mag.BaseDamage <= 0 && !mag.IsRevive && !mag.IsProtectBuff && mag.HealAmount > 0)
                    {
                        bool dominated = deduped.Any(other =>
                            other.Command.Kind == BattleCommandKind.Magic
                            && other.Command.ObjectId != option.Command.ObjectId
                            && other.Target == option.Target
                            && other.Command.TargetSlot == option.Command.TargetSlot
                            && magicSummaries.TryGetValue(other.Command.ObjectId, out var otherMag)
                            && otherMag.BaseDamage <= 0 && !otherMag.IsRevive && !otherMag.IsProtectBuff
                            && otherMag.IsPartyScope == mag.IsPartyScope
                            && otherMag.HealAmount > mag.HealAmount);
                        if (dominated) continue;
                    }
                    keptMagics.Add(option);
                }
                deduped = keptMagics;
            }

            if (phaseGoal == BattleGoal.Win && deduped.Count > 1)
            {
                var combat = battle.Current;
                deduped = deduped
                    .Select((option, index) => (option, index, priority: ScoreWinCandidate(combat, option)))
                    .OrderByDescending(x => x.priority)
                    .ThenBy(x => x.index)
                    .Select(x => x.option)
                    .ToList();
            }

            if (activeCandidatesPerMember is int cap)
            {
                if (phaseGoal == BattleGoal.Win && deduped.Count > cap && cap >= 2)
                {
                    var combat = battle.Current;
                    bool needsRecovery = combat.Players.Any(p => p.Hp <= 0 || (p.MaxHp > 0 && p.Hp * 100 < p.MaxHp * 75));
                    if (needsRecovery)
                    {
                        var top = deduped.Take(cap).ToList();
                        if (!top.Any(opt => IsRecoveryOption(opt)))
                        {
                            var bestRecovery = deduped.Skip(cap).FirstOrDefault(opt => IsRecoveryOption(opt));
                            if (bestRecovery is not null)
                            {
                                top[cap - 1] = bestRecovery;
                                return top;
                            }
                        }
                    }
                }
                return deduped.Take(cap);
            }
            return deduped;
        }

        private bool IsRecoveryOption(BattleCommandOption option)
        {
            if (option.Command.Kind == BattleCommandKind.UseItem)
            {
                if (reviveConsumables.Contains(option.Command.ObjectId)) return true;
                if (pureRecoveryConsumables.TryGetValue(option.Command.ObjectId, out var item))
                    return item.HpGain > 0;
            }
            if (option.Command.Kind == BattleCommandKind.Magic
                && magicSummaries.TryGetValue(option.Command.ObjectId, out var magic))
                return magic.IsRevive || (magic.BaseDamage <= 0 && magic.HealAmount > 0);
            return false;
        }

        private bool IsZeroBenefitRecovery(ClassicBattleView combat, BattleCommandOption option, bool anyDead)
        {
            if (option.Command.Kind == BattleCommandKind.UseItem)
            {
                if (reviveConsumables.Contains(option.Command.ObjectId))
                {
                    if (!anyDead) return true;
                    var targets = ResolveAllyTargets(combat, option.Command.TargetSlot, isPartyScope: false);
                    return targets.Count > 0 && !targets.Any(p => p.Hp <= 0);
                }
                if (pureRecoveryConsumables.TryGetValue(option.Command.ObjectId, out var item))
                {
                    var targets = ResolveAllyTargets(combat, option.Command.TargetSlot, item.IsPartyScope);
                    if (targets.Count == 0) return false;
                    bool needsHp = item.HpGain > 0 && targets.Any(p => p.Hp > 0 && p.Hp < p.MaxHp);
                    bool needsMp = item.MpGain > 0 && targets.Any(p => p.Hp > 0 && p.Mp < p.MaxMp);
                    return !needsHp && !needsMp;
                }
            }
            if (option.Command.Kind == BattleCommandKind.Magic
                && magicSummaries.TryGetValue(option.Command.ObjectId, out var magic)
                && magic.BaseDamage <= 0)
            {
                if (magic.IsRevive)
                {
                    if (!anyDead) return true;
                    var targets = ResolveAllyTargets(combat, option.Command.TargetSlot, magic.IsPartyScope);
                    return targets.Count > 0 && !targets.Any(p => p.Hp <= 0);
                }
                if (magic.HealAmount > 0 && !magic.IsProtectBuff)
                {
                    var targets = ResolveAllyTargets(combat, option.Command.TargetSlot, magic.IsPartyScope);
                    if (targets.Count > 0 && !targets.Any(p => p.Hp > 0 && p.Hp < p.MaxHp)) return true;
                }
            }
            return false;
        }

        private int ScoreWinCandidate(ClassicBattleView combat, BattleCommandOption option)
        {
            var cmd = option.Command;
            bool anyDead = combat.Players.Any(p => p.Hp <= 0);
            int livingEnemies = combat.Enemies.Count(e => !e.IsEmpty && e.Hp > 0);
            var actor = combat.Players.FirstOrDefault(p => p.PartyIndex == cmd.PartyIndex);
            bool anyCritical = combat.Players.Any(p => p.Hp > 0 && p.MaxHp > 0 && p.Hp * 100 < p.MaxHp * 55);
            bool anyLow = combat.Players.Any(p => p.Hp > 0 && p.MaxHp > 0 && p.Hp * 100 < p.MaxHp * 75);

            switch (cmd.Kind)
            {
                case BattleCommandKind.CooperativeMagic:
                    return 4200;
                case BattleCommandKind.AttackAll:
                    return livingEnemies > 1 ? 3100 : 2400;
                case BattleCommandKind.Attack:
                {
                    var enemy = combat.Enemies.FirstOrDefault(e => e.Slot == cmd.TargetSlot);
                    // Focus fire on lower-HP enemies to eliminate incoming damage sooner.
                    int focusBonus = enemy is { Hp: > 0 } ? Math.Max(0, 400 - Math.Min(400, enemy.Hp / 10)) : 0;
                    return 2500 + focusBonus;
                }
                case BattleCommandKind.ThrowItem:
                    return 2700;
                case BattleCommandKind.Magic:
                {
                    if (!magicSummaries.TryGetValue(cmd.ObjectId, out var magic)) return 2600;
                    if (magic.IsRevive) return anyDead ? 10000 : 50;
                    if (magic.BaseDamage > 0)
                    {
                        // Multiplier-based ultimate summons (e.g. Jiu Shen, baseDamage 1..10) scale with MP/stats;
                        // reserve high priority for major boss encounters so finite wine/MP aren't burned on trash mobs.
                        if (magic.BaseDamage <= 10)
                            return initialEnemyHp >= FinalBossEnemyHpThreshold ? 4800 : 900;
                        int mult = magic.IsPartyScope && livingEnemies > 1 ? 2 : 1;
                        int baseOff = magic.BaseDamage >= 300 ? 4000 : 3400;
                        return baseOff + Math.Min(1200, magic.BaseDamage * mult);
                    }
                    if (option.Target is BattleCommandTarget.Enemy or BattleCommandTarget.AllEnemies)
                        return initialEnemyHp >= FinalBossEnemyHpThreshold ? 4700 : 900;
                    if (magic.HealAmount > 0)
                    {
                        var targets = ResolveAllyTargets(combat, cmd.TargetSlot, magic.IsPartyScope);
                        int maxDeficitPct = targets.Where(p => p.Hp > 0 && p.MaxHp > 0)
                            .Select(p => (p.MaxHp - p.Hp) * 100 / p.MaxHp).DefaultIfEmpty(0).Max();
                        if (!magic.IsPartyScope)
                        {
                            int globalMaxDeficitPct = combat.Players.Where(p => p.Hp > 0 && p.MaxHp > 0)
                                .Select(p => (p.MaxHp - p.Hp) * 100 / p.MaxHp).DefaultIfEmpty(0).Max();
                            if (maxDeficitPct < globalMaxDeficitPct) return 1000 + maxDeficitPct;
                        }
                        if (anyCritical && maxDeficitPct >= 40) return 6000 + Math.Min(900, magic.HealAmount);
                        if (initialEnemyHp >= MajorBossEnemyHpThreshold && magic.IsPartyScope && maxDeficitPct >= 15) return 4600 + Math.Min(500, magic.HealAmount);
                        if (anyLow && maxDeficitPct >= 30) return 3800 + Math.Min(500, magic.HealAmount);
                        return 600;
                    }
                    if (magic.IsProtectBuff)
                    {
                        int selfBonus = cmd.TargetSlot == cmd.PartyIndex ? 50 : 0;
                        return (initialEnemyHp >= MajorBossEnemyHpThreshold ? (combat.Round <= 2 ? 4550 : 3900) : 1200) + selfBonus;
                    }
                    return 900;
                }
                case BattleCommandKind.UseItem:
                {
                    if (reviveConsumables.Contains(cmd.ObjectId)) return anyDead ? 8500 : 50;
                    if (hidingConsumables.Contains(cmd.ObjectId))
                        return combat.HidingTime == 0 && initialEnemyHp >= FinalBossEnemyHpThreshold ? 5200 : 50;
                    if (!pureRecoveryConsumables.TryGetValue(cmd.ObjectId, out var item)) return 300;
                    var targets = ResolveAllyTargets(combat, cmd.TargetSlot, item.IsPartyScope);
                    int maxHpDeficitPct = targets.Where(p => p.Hp > 0 && p.MaxHp > 0)
                        .Select(p => (p.MaxHp - p.Hp) * 100 / p.MaxHp).DefaultIfEmpty(0).Max();
                    if (item.HpGain > 0 && anyCritical && maxHpDeficitPct >= 55)
                        return 5500 + Math.Min(900, item.HpGain);
                    if (item.HpGain > 0 && anyLow && maxHpDeficitPct >= 30)
                        return 2600 + Math.Min(500, item.HpGain);
                    bool targetLowMp = targets.Any(p => p.Hp > 0 && p.MaxMp > 0 && p.Mp * 100 < p.MaxMp * 25);
                    if (item.MpGain > 0 && targetLowMp)
                    {
                        int mpBase = item.MpGain >= 200 ? (initialEnemyHp >= FinalBossEnemyHpThreshold ? 4650 : 2300) : (item.MpGain >= 100 ? 3500 : 2300);
                        return mpBase + Math.Min(400, item.MpGain);
                    }
                    if (item.MpGain > 0 && actor is { MaxMp: > 0 } && actor.Mp * 100 < actor.MaxMp * 25)
                        return 2300 + Math.Min(400, item.MpGain);
                    return 400;
                }
                case BattleCommandKind.Defend:
                    return 100;
                default:
                    return 200;
            }
        }

        private static IReadOnlyList<ClassicBattlePlayerView> ResolveAllyTargets(ClassicBattleView combat, int targetSlot, bool isPartyScope)
        {
            if (isPartyScope || targetSlot < 0) return combat.Players;
            var one = combat.Players.FirstOrDefault(p => p.PartyIndex == targetSlot);
            return one is null ? Array.Empty<ClassicBattlePlayerView>() : [one];
        }

        private static string TargetSignature(ClassicBattleView combat, BattleCommandTarget target, int slot)
        {
            if (target == BattleCommandTarget.Enemy)
            {
                var enemy = combat.Enemies.FirstOrDefault(e => e.Slot == slot);
                if (enemy is null) return $"missing-enemy:{slot}";
                return string.Join("|", enemy.Id, enemy.ObjectId, enemy.Hp, enemy.MagicId, enemy.MagicRate,
                    enemy.StealItem, enemy.StealItemCount, string.Join(",", enemy.Statuses), string.Join(",", enemy.PoisonIds));
            }
            var player = combat.Players.FirstOrDefault(p => p.PartyIndex == slot);
            if (player is null) return $"missing-ally:{slot}";
            return string.Join("|", player.RoleId, player.Hp, player.MaxHp, player.Mp, player.MaxMp,
                player.Attack, player.Defense, player.Dexterity, player.IsDefending,
                string.Join(",", player.Statuses), string.Join(",", player.PoisonIds));
        }

        private void CheckTime()
        {
            elapsed = ReadClock();
            if (elapsed >= activeTimeLimit) throw new SearchStopped("time_limit");
        }
    }
}
