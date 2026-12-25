using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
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
    private MainBinding? binding;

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
        binding?.Flush();
        return Allocate(requestId, now);
    }

    private PlaytestBattleAllowance? Allocate(Guid requestId, ulong now)
    {
        AdvanceClock(now);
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
        // A post-draw acceptance can precede the next ProcessFrame (including synchronous ForceDraw).
        binding?.Flush();
        AdvanceClock(now);
    }

    private void AdvanceClock(ulong now)
    {
        if (now < lastTime) throw new InvalidDataException("The host budget clock must be monotonic.");
        lastTime = now;
    }

    public void ObserveMain(Main main, string artifactsDir, ulong now)
    {
        binding?.Flush();
        if (FindAcceptedBattle(main) is { } request) ObserveAcceptedRequest(request, artifactsDir, now);
        if (ScopeFailure is not null) main.SetProcess(false);
    }

    private void ObserveAcceptedRequest(TriggerBattleRequest request, string artifactsDir, ulong now)
    {
        if (!observedRequests.Add(request.Id)) return;
        var allowance = Allocate(request.Id, now);
        string directory = GameplayDriver.PreserveAcceptedBattleInputs(artifactsDir, request);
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

    public IDisposable Bind(Main main, string artifactsDir)
    {
        binding?.Dispose();
        return binding = new MainBinding(this, main, artifactsDir);
    }

    internal void RecordRoundLimit(Main source, InvalidOperationException error) => binding?.RecordRoundLimit(source, error);

    internal void FlushBattleObservations() => binding?.Flush();

    internal void DetachAfterFailure(Exception primary)
    {
        try { binding?.Dispose(); }
        catch (Exception cleanup) { primary.Data["battle.cleanup"] = cleanup; }
    }

    private sealed class MainBinding : IDisposable
    {
        private readonly PlaytestRunBudget budget;
        private readonly string artifactsDir;
        private readonly SceneTree tree;
        private readonly ConditionalWeakTable<TriggerScriptSession, Action<TriggerBattleRequest>> triggers = new();
        private readonly List<(TriggerBattleRequest Request, ulong AcceptedAt)> pending = [];
        private InvalidOperationException? roundLimit;
        private ExceptionDispatchInfo? failure;
        private bool delivered;
        private bool overflow;
        private Main? main;
        private DynamicEventSession? dynamic;
        private TriggerScriptSession? dialogue;

        public MainBinding(PlaytestRunBudget budget, Main main, string artifactsDir)
        {
            this.budget = budget;
            this.main = main;
            this.artifactsDir = artifactsDir;
            // This boundary remains live while a policy is deciding, with no host wait pending.
            tree = (SceneTree)Engine.GetMainLoop();
            tree.ProcessFrame += OnProcessFrame;
            main.Ready += Refresh;
            main.UpdateCompleted += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            if (main is null) return;
            if (!ReferenceEquals(dynamic, main.Dynamic))
            {
                DetachWorld();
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
                if (dialogue is not null) dialogue.BattleStarted += Accepted;
            }
            if (dynamic?.Trigger?.PendingBattle is { } worldRequest) Accepted(worldRequest);
            if (dialogue?.PendingBattle is { } dialogueRequest) Accepted(dialogueRequest);
        }

        private void ObserveTrigger(TriggerScriptSession trigger)
        {
            // StartTrigger can publish before assigning Dynamic.Trigger. Nested scripts can also
            // park and resume, so retain subscriptions weakly until this world is detached.
            var world = dynamic;
            void Started(TriggerBattleRequest request)
            {
                if (ReferenceEquals(world, main?.Dynamic) && ReferenceEquals(trigger.PendingBattle, request)) Accepted(request);
            }
            if (triggers.TryAdd(trigger, Started)) trigger.BattleStarted += Started;
        }

        private void DetachWorld()
        {
            if (dynamic is not null) dynamic.ScriptSessionCreated -= ObserveTrigger;
            foreach (var pair in triggers) pair.Key.BattleStarted -= pair.Value;
            triggers.Clear();
            dynamic = null;
        }

        private void Accepted(TriggerBattleRequest request)
        {
            if (main is null || budget.observedRequests.Contains(request.Id)) return;
            foreach (var entry in pending)
                if (entry.Request.Id == request.Id) return;
            // Each owner pauses at startBattle. Reserve both world and dialogue rejection
            // receipts even when the last available slot was taken in this publication.
            if (pending.Count >= (long)budget.BattleCapacity - budget.UsedBattles + 2) { overflow = true; return; }
            pending.Add((request, Time.GetTicksMsec()));
        }

        public void RecordRoundLimit(Main source, InvalidOperationException error)
        {
            if (ReferenceEquals(main, source)) roundLimit ??= error;
        }

        private void OnProcessFrame()
        {
            if (main is null || failure is not null) return;
            try
            {
                Drain();
                if (failure is null && budget.active.Count != 0) budget.Check(Time.GetTicksMsec());
            }
            catch (Exception error) { Stop(error); }
        }

        private void Stop(Exception error)
        {
            if (failure is not null)
            {
                failure.SourceException.Data[$"battle.secondary.{failure.SourceException.Data.Count}"] = error;
                return;
            }
            failure = ExceptionDispatchInfo.Capture(error);
            if (main is not null && GodotObject.IsInstanceValid(main)) main.SetProcess(false);
        }

        private void Drain()
        {
            foreach (var entry in pending)
            {
                try { budget.ObserveAcceptedRequest(entry.Request, artifactsDir, entry.AcceptedAt); }
                catch (Exception error) { Stop(error); }
            }
            pending.Clear();
            if (overflow)
            {
                overflow = false;
                Stop(new InvalidOperationException("More simultaneous battle receipts than world and dialogue owners."));
            }
            if (roundLimit is not null)
            {
                Stop(roundLimit);
                roundLimit = null;
            }
            if (failure is null && budget.ScopeFailure is { } reason) Stop(new InvalidOperationException(reason));
        }

        public void Flush()
        {
            Drain();
            if (failure is null) return;
            delivered = true;
            failure.Throw();
        }

        public void Dispose()
        {
            var current = main;
            if (current is null) return;
            try
            {
                Drain();
                if (!delivered) failure?.Throw();
            }
            finally
            {
                main = null;
                budget.binding = null;
                tree.ProcessFrame -= OnProcessFrame;
                current.UpdateCompleted -= Refresh;
                if (GodotObject.IsInstanceValid(current)) current.Ready -= Refresh;
                DetachWorld();
                if (dialogue is not null) dialogue.BattleStarted -= Accepted;
                dialogue = null;
            }
        }
    }
}
