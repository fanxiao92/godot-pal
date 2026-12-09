using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using Pal.Core.Events;

namespace Pal.Game.Tests.E2E;

public sealed record PlaytestBattleAllowance(Guid RequestId, ulong AcceptedAt, ulong Deadline, int RoundLimit);

/// <summary>One phase's finite host scope, shared by its sessions. Time is supplied by the host.</summary>
public sealed class PlaytestRunBudget
{
    public const int MaximumBattleMilliseconds = 3_600_000;
    public const int MaximumBattleRounds = 250;
    private readonly ulong startedAt;
    private readonly int explorationTimeoutMs;
    private readonly int maximumBattleMilliseconds;
    private readonly HashSet<Guid> observedRequests = new();
    private readonly Dictionary<Guid, PlaytestBattleAllowance> battles = new();
    private readonly HashSet<Guid> active = new();
    private ulong? activeSince;
    private ulong excludedBattleTime;
    private ulong lastTime;

    public PlaytestRunBudget(ulong startedAt, int explorationTimeoutMs, int battleCapacity,
        int maximumBattleMilliseconds = MaximumBattleMilliseconds)
    {
        if (explorationTimeoutMs <= 0 || battleCapacity < 0) throw new ArgumentOutOfRangeException(nameof(battleCapacity));
        this.startedAt = startedAt;
        this.explorationTimeoutMs = explorationTimeoutMs;
        lastTime = startedAt;
        BattleCapacity = battleCapacity;
        if (maximumBattleMilliseconds <= 0 || maximumBattleMilliseconds > MaximumBattleMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(maximumBattleMilliseconds));
        this.maximumBattleMilliseconds = maximumBattleMilliseconds;
    }

    public int BattleCapacity { get; }
    public int UsedBattles => battles.Count;
    public string? ScopeFailure { get; private set; }
    public long MaximumDurationMilliseconds => checked((long)explorationTimeoutMs + (long)BattleCapacity * maximumBattleMilliseconds + 30_000);
    public ulong WallclockDeadline => checked(startedAt + (ulong)MaximumDurationMilliseconds);
    public int RequiredSessionTimeoutMilliseconds => checked((int)Math.Max(900_000L, MaximumDurationMilliseconds + 285_000L));
    public ulong ExcludedBattleTime(ulong now)
    {
        ObserveTime(now);
        return checked(excludedBattleTime + (activeSince is ulong since ? now - since : 0));
    }

    public ulong ExplorationDeadline(ulong now) => checked(startedAt + (ulong)explorationTimeoutMs + ExcludedBattleTime(now));

    public PlaytestBattleAllowance? ObserveBattle(Guid requestId, ulong now)
    {
        ObserveTime(now);
        if (battles.TryGetValue(requestId, out var existing)) return existing;
        if (battles.Count >= BattleCapacity) { ScopeFailure = "battle_capacity_exhausted"; return null; }
        var allowance = new PlaytestBattleAllowance(requestId, now, checked(now + (ulong)maximumBattleMilliseconds), MaximumBattleRounds);
        battles.Add(requestId, allowance);
        if (active.Count == 0) activeSince = now;
        active.Add(requestId);
        return allowance;
    }

    public PlaytestBattleAllowance ConstrainBattle(Guid requestId, int battleTimeoutMs, int roundLimit, ulong now)
    {
        ValidateActionScope(battleTimeoutMs, roundLimit);
        ObserveTime(now);
        if (!battles.TryGetValue(requestId, out var allowance)) throw new InvalidOperationException("This request has no allocated battle scope.");
        var constrained = allowance with
        {
            Deadline = Math.Min(allowance.Deadline, checked(allowance.AcceptedAt + (ulong)battleTimeoutMs)),
            RoundLimit = Math.Min(allowance.RoundLimit, roundLimit)
        };
        battles[requestId] = constrained;
        return constrained;
    }

    public static void ValidateActionScope(int battleTimeoutMs, int roundLimit)
    {
        if (battleTimeoutMs <= 0 || battleTimeoutMs > MaximumBattleMilliseconds
            || roundLimit < 0 || roundLimit > MaximumBattleRounds)
            throw new InvalidDataException("The action battle scope must be within the host's 250 rounds and one hour.");
    }

    public void CompleteBattle(Guid requestId, ulong now)
    {
        ObserveTime(now);
        if (!battles.ContainsKey(requestId)) throw new InvalidOperationException("This request has no allocated battle scope.");
        if (!active.Remove(requestId) || active.Count != 0) return;
        excludedBattleTime = checked(excludedBattleTime + now - activeSince!.Value);
        activeSince = null;
    }

    public void Check(ulong now)
    {
        ObserveTime(now);
        if (ScopeFailure is not null) throw new InvalidOperationException(ScopeFailure);
        if (now > WallclockDeadline)
            throw new TimeoutException("The phase's declared finite wallclock envelope expired.");
        foreach (var id in active)
            if (now > battles[id].Deadline) throw new TimeoutException("An accepted battle's declared wallclock expired.");
        if (active.Count != 0) return;
        if (now > ExplorationDeadline(now)) throw new TimeoutException("The phase exploration deadline expired.");
    }

    public void EnsureSessionCompleted(ulong now)
    {
        Check(now);
        if (active.Count != 0)
            throw new InvalidOperationException("An accepted battle was not fully verified before the YAML session ended.");
    }

    private void ObserveTime(ulong now)
    {
        if (now < lastTime) throw new InvalidDataException("The host budget clock must be monotonic.");
        lastTime = now;
    }

    public void ObserveMain(Main main, string artifactsDir, ulong now)
    {
        if (FindAcceptedBattle(main) is { } request) ObserveAcceptedRequest(request, artifactsDir, now);
        if (ScopeFailure is not null) main.SetProcess(false);
    }

    private void ObserveAcceptedRequest(TriggerBattleRequest request, string artifactsDir, ulong now)
    {
        if (!observedRequests.Add(request.Id)) return;
        string directory = GameplayDriver.PreserveAcceptedBattleInputs(artifactsDir, request);
        var allowance = ObserveBattle(request.Id, now);
        File.WriteAllText(Path.Combine(directory, "battle-budget.json"), JsonSerializer.Serialize(new
        {
            Stage = "accepted", RequestId = request.Id,
            BattleCapacity, UsedBattles, ScopeFailure, Allowance = allowance,
            PhaseWallclockDeadline = WallclockDeadline, SolverAttempted = false,
            Diagnostic = allowance is null ? "未尝试：执行预算" : "已接收，尚未求解"
        }));
    }

    public static TriggerBattleRequest? FindAcceptedBattle(Main main) =>
        main.Dynamic?.Trigger?.PendingBattle ?? main.Dialogue?.Session?.PendingBattle;

    public IDisposable Bind(Main main, string artifactsDir) => new MainBinding(this, main, artifactsDir);

    private sealed class MainBinding : IDisposable
    {
        private readonly PlaytestRunBudget budget;
        private readonly string artifactsDir;
        private Main? main;
        private DynamicEventSession? dynamic;
        private TriggerScriptSession? dialogue;

        public MainBinding(PlaytestRunBudget budget, Main main, string artifactsDir)
        {
            this.budget = budget;
            this.main = main;
            this.artifactsDir = artifactsDir;
            main.Ready += Refresh;
            main.UpdateCompleted += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            if (main is null) return;
            if (!ReferenceEquals(dynamic, main.Dynamic))
            {
                if (dynamic is not null) dynamic.ScriptSessionCreated -= ObserveTrigger;
                dynamic = main.Dynamic;
                if (dynamic is not null)
                {
                    dynamic.ScriptSessionCreated += ObserveTrigger;
                    if (dynamic.Trigger is { } current) ObserveTrigger(current);
                }
            }
            if (!ReferenceEquals(dialogue, main.Dialogue?.Session))
            {
                if (dialogue is not null) dialogue.BattleStarted -= Accepted;
                dialogue = main.Dialogue?.Session;
                if (dialogue is not null) ObserveTrigger(dialogue);
            }
            budget.ObserveMain(main, artifactsDir, Time.GetTicksMsec());
        }

        private void ObserveTrigger(TriggerScriptSession trigger)
        {
            trigger.BattleStarted -= Accepted;
            trigger.BattleStarted += Accepted;
        }

        private void Accepted(TriggerBattleRequest request)
        {
            if (main is not null) budget.ObserveAcceptedRequest(request, artifactsDir, Time.GetTicksMsec());
        }

        public void Dispose()
        {
            var current = main;
            main = null;
            if (current is not null)
            {
                current.UpdateCompleted -= Refresh;
                if (GodotObject.IsInstanceValid(current)) current.Ready -= Refresh;
            }
            if (dynamic is not null) dynamic.ScriptSessionCreated -= ObserveTrigger;
            if (dialogue is not null) dialogue.BattleStarted -= Accepted;
            dynamic = null;
            dialogue = null;
            // Short-lived World triggers keep only this inert managed callback. Do not retain
            // every trigger (or a freed Main wrapper) merely to enumerate them at teardown.
        }
    }
}
