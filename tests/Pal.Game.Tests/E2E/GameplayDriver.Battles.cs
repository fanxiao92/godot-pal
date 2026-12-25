using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;
using Pal.BattleSolver;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Game.Battle;

namespace Pal.Game.Tests.E2E;

public sealed partial class GameplayDriver
{
    private readonly HashSet<Guid> verifiedBattles = new();
    private (Guid CallId, Guid RequestId)? completedBattleOwner;

    private TriggerBattleRequest? AcceptedBattle => PlaytestRunBudget.FindAcceptedBattle(main);
    private BattleSession? PresentedBattle => main.WorldBattle;
    private StoryBattlePresentation? BattleMenu => main.WorldBattleMode;
    private IReadOnlyList<int> MagicChoices => main.WorldBattleMagicChoices;
    private IReadOnlyList<int> ItemChoices => main.WorldBattleItemChoices;
    private int MagicIndex => main.WorldBattleSelectedMagicIndex;
    private int ItemIndex => main.WorldBattleSelectedItemIndex;
    private int EnemyTarget => main.WorldBattleSelectedTargetSlot;
    private int AllyTarget => main.WorldBattleSelectedAllySlot;

    private static readonly Regex ExpectedLastOutcomeRegex = new(
        @"\b(?:worldBattle|battle)\.lastOutcome\s*==\s*(?<outcome>[A-Za-z]+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private async Task RunSolvedBattlesAsync(PlaytestAction action, ulong deadline, string condition, bool failFastOnUnexpectedLoss = false)
    {
        while (true)
        {
            CheckBattleDeadline(deadline);
            if (AcceptedBattle is { } request && !verifiedBattles.Contains(request.Id))
            {
                if (!ReferenceEquals(PresentedBattle, request.Session)) { await awaitFrame(); continue; }
                ClassicBattlePhase actualOutcome = await SolveAndReplayBattleAsync(request, action, deadline);
                verifiedBattles.Add(request.Id);
                if (AcceptedBattle is null
                    && !string.IsNullOrWhiteSpace(condition)
                    && ExpectedLastOutcomeRegex.Match(condition) is { Success: true } match)
                {
                    string expectedOutcome = match.Groups["outcome"].Value;
                    if (!string.Equals(actualOutcome.ToString(), expectedOutcome, StringComparison.OrdinalIgnoreCase))
                    {
                        string effectiveGoal = action.BattleGoal ?? request.Setup.Configuration.Goal.ToString();
                        throw new InvalidOperationException(
                            $"Battle outcome mismatch: team={request.Setup.Configuration.EnemyTeamId}, " +
                            $"battleGoal={effectiveGoal}, expectedOutcome={expectedOutcome}, actualOutcome={actualOutcome}, " +
                            $"condition=\"{condition}\". Hint: set 'battleGoal: win' explicitly when requiring lastOutcome == Won.");
                    }
                }
                else if (failFastOnUnexpectedLoss
                    && AcceptedBattle is null
                    && actualOutcome == ClassicBattlePhase.Lost
                    && !string.Equals(action.BattleGoal, "lose", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(action.BattleGoal, "loss", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(action.BattleGoal, "continue", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(action.BattleGoal, "continue-game", StringComparison.OrdinalIgnoreCase))
                {
                    string effectiveGoal = action.BattleGoal ?? request.Setup.Configuration.Goal.ToString();
                    throw new InvalidOperationException(
                        $"Unexpected battle loss during walk_to({action.TargetX},{action.TargetY}): " +
                        $"team={request.Setup.Configuration.EnemyTeamId}, battleGoal={effectiveGoal}, actualOutcome={actualOutcome}. " +
                        "Hint: set 'battleGoal: win-or-escape' or 'battleGoal: win' on walk_to if this patrol battle must not lose (or 'battleGoal: continue' if loss is intentional).");
                }
            }
            var snapshot = ProbeSnapshot.Capture(main, getUpdates(), getEndingSignals());
            if (AcceptedBattle is null && snapshot.Evaluate(condition, out var diagnostic))
            {
                scenarioResult?.Assertions.Add($"[solver_battle] {diagnostic}");
                return;
            }
            await AdvanceBattlePresentationAsync(deadline);
        }
    }

    private async Task<ClassicBattlePhase> SolveAndReplayBattleAsync(TriggerBattleRequest request, PlaytestAction action, ulong deadline)
    {
        var owner = ReferenceEquals(main.Dynamic?.Trigger?.PendingBattle, request) ? main.Dynamic!.Trigger!
            : ReferenceEquals(main.Dialogue?.Session?.PendingBattle, request) ? main.Dialogue!.Session!
            : throw new InvalidOperationException("The accepted battle no longer belongs to its actual trigger.");
        string directory = PreserveAcceptedBattleInputs(artifactsDir, request);
        SaveBattleArtifact(directory, "driver-action.json", JsonSerializer.Serialize(action));
        runBudget.ObserveMain(main, artifactsDir, Time.GetTicksMsec());
        PlaytestBattleAllowance allowance;
        try
        {
            allowance = runBudget.ConstrainBattle(request.Id, action.BattleTimeoutMs, action.MaxRounds, Time.GetTicksMsec());
        }
        catch (InvalidDataException error)
        {
            SaveBattleArtifact(directory, "execution-budget-rejection.json", JsonSerializer.Serialize(new
            {
                SolverAttempted = false, Diagnostic = "未尝试：执行预算", Reason = error.Message,
                RequestedRounds = action.MaxRounds, RequestedBattleMilliseconds = action.BattleTimeoutMs,
                HostMaximumRounds = PlaytestRunBudget.MaximumBattleRounds,
                HostMaximumBattleMilliseconds = PlaytestRunBudget.MaximumBattleMilliseconds
            }));
            throw;
        }
        deadline = Math.Min(deadline, allowance.Deadline);
        SolveReport report;
        SearchBudget? searchBudget = null;
        try
        {
            CheckBattleDeadline(deadline);
            BattleGoal? goal = ParseBattleGoal(action.BattleGoal);
            var solver = new Pal.BattleSolver.BattleSolver();
            var clock = new BattleSolverClock();
            (int BeamWidth, int NodeLimit, long TimeLimitMs, int CandidatesPerMember)[] winTiers =
            [
                (12, 4000, 5000L, 6),
                (8, 15000, 60000L, 5),
                (14, 50000, 150000L, 5)
            ];
            report = Pal.BattleSolver.BattleSolver.InvalidInput();
            for (int tier = 0; tier < winTiers.Length; tier++)
            {
                ulong tierStartedAt = Time.GetTicksMsec();
                if (tierStartedAt >= deadline)
                {
                    if (tier == 0) throw new TimeoutException("The accepted battle has no wallclock remaining for solving.");
                    break;
                }
                var t = winTiers[tier];
                searchBudget = new SearchBudget(BeamWidth: t.BeamWidth, NodeLimit: t.NodeLimit,
                    TimeLimitMilliseconds: Math.Min(t.TimeLimitMs, checked((long)(deadline - tierStartedAt))),
                    RoundLimit: allowance.RoundLimit, CandidatesPerMember: t.CandidatesPerMember);
                report = solver.Solve(new(request.Setup, request.Data, goal, searchBudget), clock);
                if (report.Conclusion != "not_found_within_scope" || goal != BattleGoal.Win) break;
            }
        }
        catch (InvalidDataException) { report = Pal.BattleSolver.BattleSolver.InvalidInput(); }
        SaveBattleArtifact(directory, "battle-budget.json", JsonSerializer.Serialize(new
        {
            Stage = "solver_input_processed", SolverAttempted = searchBudget is not null, Allowance = allowance,
            RequestId = request.Id, runBudget.BattleCapacity, runBudget.UsedBattles,
            CallerConstrainedDeadline = deadline, SearchBudget = searchBudget, report.Conclusion
        }));
        SaveBattleArtifact(directory, "solve-report.json", JsonSerializer.Serialize(report));
        if (report.Conclusion != "found" || report.Replay is not { Passed: true })
            throw new InvalidOperationException($"Battle solver did not produce a verified plan: {report.Conclusion}.");
        var roundFailure = new InvalidOperationException($"The real battle completed its round limit ({allowance.RoundLimit}) without a terminal result.");
        bool reached = false;
        void ObserveRoundControl()
        {
            if (reached || !ReferenceEquals(owner.PendingBattle, request)
                || !ReferenceEquals(PresentedBattle, request.Session)
                || BattleMenu != StoryBattlePresentation.RoundBoundary
                || request.Session.Result is not null
                || request.Session.PendingPause is not { Kind: "roundBoundary" }
                || request.Session.Current.Round < allowance.RoundLimit) return;
            // Only this owned post-feedback publication counts. The next update would acknowledge it.
            reached = true;
            runBudget.RecordRoundLimit(main, roundFailure);
        }
        void CheckRoundControl()
        {
            if (!reached) return;
            runBudget.FlushBattleObservations();
            // A standalone driver need not have a bound scene host.
            main.SetProcess(false);
            throw roundFailure;
        }
        async Task AdvanceReplayAsync()
        {
            await AdvanceBattlePresentationAsync(deadline);
            CheckRoundControl();
        }
        main.UpdateCompleted += ObserveRoundControl;
        try
        {
            ObserveRoundControl();
            CheckRoundControl();
            var expected = ReplayBattlePlan(request, report, deadline);
            SaveBattleArtifact(directory, "expected-result.json", JsonSerializer.Serialize(expected));
            foreach (var round in report.Rounds)
                foreach (var command in round.Commands)
                {
                    while (BattleMenu != StoryBattlePresentation.AttackMenu
                        || request.Session.Current.SelectingPlayerIndex != command.PartyIndex)
                    {
                        if (request.Session.Result is not null)
                            throw new InvalidOperationException("Real battle completed before all planned commands were delivered.");
                        await AdvanceReplayAsync();
                    }
                    if (request.Session.Current.Round >= round.Round)
                        throw new InvalidOperationException("Real battle reached a different round before the planned command.");
                    await ReplayBattleCommandAsync(request.Session, command, deadline);
                    CheckRoundControl();
                }
            while (request.Session.Result is null) await AdvanceReplayAsync();
            // The private result may be ready while the final feedback still owns the view.
            // Keep this original trigger across its synchronous continuation into a new battle.
            while (ReferenceEquals(owner.PendingBattle, request) || ReferenceEquals(PresentedBattle, request.Session))
                await AdvanceReplayAsync();
            CheckBattleDeadline(deadline);
            var actual = request.Session.Result;
            SaveBattleArtifact(directory, "actual-result.json", JsonSerializer.Serialize(actual));
            bool matches = request.Session.OwnsResult(actual) && actual.EventHash == expected.EventHash
                && JsonSerializer.Serialize(actual) == JsonSerializer.Serialize(expected);
            SaveBattleArtifact(directory, "replay-verification.json", JsonSerializer.Serialize(new
            {
                Passed = matches, ExpectedEventHash = expected.EventHash, ActualEventHash = actual.EventHash
            }));
            if (!matches) throw new InvalidOperationException("Real menu replay disagreed with the complete independent battle result.");
            runBudget.CompleteBattle(request.Id, Time.GetTicksMsec());
            completedBattleOwner = (owner.CallId, request.Id);
            scenarioResult?.Assertions.Add($"[solver_battle] outcome={actual.Outcome} eventHash={actual.EventHash}");
            return actual.Outcome;
        }
        catch (Exception error)
        {
            try
            {
                if (request.Session.Result is { } actual)
                    SaveBattleArtifact(directory, "actual-result.json", JsonSerializer.Serialize(actual));
                SaveBattleArtifact(directory, "replay-failure.json", JsonSerializer.Serialize(new
                {
                    Diagnostic = error.Message,
                    Round = request.Session.Current.Round, Outcome = request.Session.Result?.Outcome,
                    EventHash = request.Session.Result?.EventHash, RoundLimit = allowance.RoundLimit,
                    PauseKind = request.Session.PendingPause?.Kind, PauseSequence = request.Session.PendingPause?.Sequence
                }));
            }
            catch (Exception diagnostic) { error.Data["replay.diagnostics"] = diagnostic; }
            throw;
        }
        finally { main.UpdateCompleted -= ObserveRoundControl; }
    }

    private BattleResult ReplayBattlePlan(TriggerBattleRequest request, SolveReport report, ulong deadline)
    {
        var replay = BattleSession.FromJsonPresented(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
        void DrainPendingPauses(int maxRound)
        {
            while (replay.Result is null && (replay.PendingPause is not null || (replay.Current.SelectingPlayerIndex is null && replay.Current.Round <= maxRound)))
            {
                CheckBattleDeadline(deadline);
                if (replay.PendingPause is { } pause)
                {
                    if (pause.Kind == "roundBoundary" && replay.Current.Round >= report.Scope.Budget.RoundLimit)
                        throw new InvalidOperationException("Independent replay reached its declared round limit before a terminal result.");
                    if (!replay.Acknowledge(pause.Sequence)) throw new InvalidOperationException("Independent replay rejected its own presentation receipt.");
                }
                else if (!replay.Advance()) throw new InvalidOperationException("Independent replay did not make progress.");
            }
        }
        foreach (var round in report.Rounds)
        {
            DrainPendingPauses(round.Round);
            foreach (var command in round.Commands)
            {
                CheckBattleDeadline(deadline);
                replay.Select(command);
                DrainPendingPauses(round.Round);
            }
            DrainPendingPauses(round.Round);
        }
        var result = replay.Result ?? throw new InvalidOperationException("Solver plan did not produce a complete independent result.");
        if (result.EventHash != report.Replay!.EventHash || result.Outcome != report.Replay.Outcome
            || result.RandomState != report.Replay.RandomState || result.BranchAddress != report.Replay.BranchAddress)
            throw new InvalidOperationException("Independent result disagreed with the solver verification.");
        return result;
    }

    private async Task ReplayBattleCommandAsync(BattleSession session, BattleCommand command, ulong deadline)
    {
        var option = session.QueryCommands(command.PartyIndex).Options.SingleOrDefault(option => option.Command == command)
            ?? throw new InvalidOperationException("A planned command is not in the real battle's legal catalog.");
        CheckBattleDeadline(deadline);
        Key key = command.Kind switch
        {
            BattleCommandKind.Magic => Key.M,
            BattleCommandKind.CooperativeMagic => Key.C,
            BattleCommandKind.UseItem => Key.I,
            BattleCommandKind.ThrowItem => Key.T,
            BattleCommandKind.Defend => Key.D,
            BattleCommandKind.Flee => Key.Q,
            _ => Key.Enter
        };
        await tapKey(key);
        if (command.Kind is BattleCommandKind.Magic or BattleCommandKind.UseItem or BattleCommandKind.ThrowItem)
        {
            bool magic = command.Kind == BattleCommandKind.Magic;
            if (BattleMenu != (magic ? StoryBattlePresentation.MagicMenu : StoryBattlePresentation.ItemMenu))
                throw new InvalidOperationException("Real battle did not open the planned command menu.");
            var choices = magic ? MagicChoices : ItemChoices;
            if (!choices.Contains(command.ObjectId)) throw new InvalidOperationException("The planned object is missing from the real menu.");
            for (int move = 0; (magic ? MagicChoices[MagicIndex] : ItemChoices[ItemIndex]) != command.ObjectId; move++)
            {
                if (move >= choices.Count) throw new InvalidOperationException("Real menu did not reach the planned object.");
                CheckBattleDeadline(deadline);
                await tapKey(Key.Down);
            }
            await tapKey(Key.Enter);
        }
        if (option.Target is BattleCommandTarget.Enemy or BattleCommandTarget.Ally)
        {
            bool ally = option.Target == BattleCommandTarget.Ally;
            if (BattleMenu != (ally ? StoryBattlePresentation.AllyTargetMenu : StoryBattlePresentation.TargetMenu))
                throw new InvalidOperationException("Real battle did not open the planned target menu.");
            int slots = session.Current.Players.Count + session.Current.Enemies.Count;
            for (int move = 0; (ally ? AllyTarget : EnemyTarget) != command.TargetSlot; move++)
            {
                if (move >= slots) throw new InvalidOperationException("Real menu did not reach the planned target.");
                CheckBattleDeadline(deadline);
                await tapKey(Key.Down);
            }
            await tapKey(Key.Enter);
        }
    }

    private async Task AdvanceBattlePresentationAsync(ulong deadline)
    {
        CheckBattleDeadline(deadline);
        if (BattleMenu is StoryBattlePresentation.Settlement or StoryBattlePresentation.HookDialogue
            || CompletedBattleDisplayNeedsAdvance())
            await tapKey(Key.Enter);
        else await awaitFrame();
    }

    private bool CompletedBattleDisplayNeedsAdvance()
    {
        var owner = main.Dialogue?.Session;
        if (owner?.PendingDisplay is null) owner = main.Dynamic?.Trigger;
        if (PresentedBattle is not null || completedBattleOwner is not { } receipt || owner is null
            || owner.CallId != receipt.CallId || !verifiedBattles.Contains(receipt.RequestId)
            || owner.PendingBattle is not null || owner.Phase != TriggerScriptPhase.WaitingForDisplay
            || owner.PendingDisplay is not { } display) return false;
        var currentDisplay = main.Dialogue?.Session?.PendingDisplay ?? main.Dynamic?.Trigger?.PendingDisplay;
        return ReferenceEquals(currentDisplay, display)
            && display.Display.Current.Phase == DialogueDisplayPhase.WaitingForAdvance;
    }

    private void CheckBattleDeadline(ulong deadline)
    {
        assertHealthy();
        runBudget.Check(Time.GetTicksMsec());
        if (Time.GetTicksMsec() > deadline) throw new TimeoutException("The battle solve and real menu replay exceeded its declared deadline.");
    }

    private static BattleGoal? ParseBattleGoal(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "win" => BattleGoal.Win,
        "lose" => BattleGoal.Lose,
        "win-or-escape" => BattleGoal.WinOrEscape,
        "continue-game" => BattleGoal.ContinueGame,
        _ => throw new InvalidDataException("The battle goal override is invalid.")
    };

    private static void SaveBattleArtifact(string directory, string file, string text) =>
        File.WriteAllText(Path.Combine(directory, file), text + "\n", new UTF8Encoding(false));

    public static string PreserveAcceptedBattleInputs(string artifactsDir, TriggerBattleRequest request)
    {
        string directory = Path.Combine(artifactsDir, "battles", request.Id.ToString("N"));
        Directory.CreateDirectory(directory);
        SaveBattleArtifact(directory, "battle-setup.json", BattleSetupJson.Serialize(request.Setup));
        SaveBattleArtifact(directory, "data-" + request.Data.DataVersion[7..] + ".json", request.Data.ExportJson());
        return directory;
    }

    private sealed class BattleSolverClock : ISolverClock
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        public long ElapsedMilliseconds => clock.ElapsedMilliseconds;
    }
}
