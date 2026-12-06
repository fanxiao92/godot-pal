using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Pal.Game.Tests.E2E;

/// <summary>Structured Observation delivered to an IPlaytestPolicy (ADR-0013 / M12-3 #377).</summary>
public sealed class PlaytestObservation
{
    public int SchemaVersion { get; init; } = 1;
    public int StepIndex { get; init; }
    public string Scenario { get; init; } = "";
    public string SegmentName { get; init; } = "";
    public string SubGoal { get; init; } = "";
    /// <summary>Relative path to the latest 320x200 frame inside .artifacts/, if captured.</summary>
    public string? FramePath { get; init; }
    public ProbeSnapshot Probe { get; init; } = new();
    public List<string> RecentActions { get; init; } = new();
}

/// <summary>Standard Action returned by an IPlaytestPolicy and executed by GameplayDriver (ADR-0013 / M12-3 #377).</summary>
public sealed class PlaytestAction
{
    /// <summary>
    /// Supported kinds: key_tap, key_hold, wait, advance_dialogue, world_battle_rounds,
    /// world_confirm, shop_interact, walk_to, skip_cutscene, capture, assert, stop.
    /// </summary>
    public string Kind { get; init; } = "wait";
    public string? Key { get; init; }
    public int Repeat { get; init; } = 1;
    public int HoldMs { get; init; } = 150;
    public int TargetX { get; init; }
    public int TargetY { get; init; }
    public bool InteractOnArrival { get; init; }
    public bool AutoBattleOnEncounter { get; init; }
    public bool ConfirmYes { get; init; } = true;
    public string? ShopAction { get; init; }
    public int ItemIndex { get; init; }
    public int TargetSlot { get; init; }
    public int? SourceStepIndex { get; init; }
    public string? Condition { get; init; }
    public List<string>? Assertions { get; init; }
    public string? FrameName { get; init; }
    public bool AllowBlackFrame { get; init; }
    public int HoldUpdates { get; init; }
    public int SettleFrames { get; init; } = 2;
    public double? TolerancePercent { get; init; }
    public bool? RequireGolden { get; init; }
    public string? SegmentName { get; init; }
    public string? CheckpointName { get; init; }
    public string? CheckpointDir { get; init; }
    public int Slot { get; init; } = 1;
    public string? SaveNamespace { get; init; }
    public int? ObjectId { get; init; }
    public int TimeoutMs { get; init; } = 15000;
    public int MaxRounds { get; init; } = 250;
    public int BattleTimeoutMs { get; init; } = 3_600_000;
    public string? BattleGoal { get; init; }
    public string? Note { get; init; }
}

/// <summary>Decoupled decision source for GameplayDriver (zero cloud LLM SDK or credential coupling).</summary>
public interface IPlaytestPolicy
{
    string Name { get; }
    Task<PlaytestAction?> DecideNextAsync(PlaytestObservation observation, CancellationToken ct = default);
}

/// <summary>Single recorded action entry in an offline ReplayTrace (M12-3 #377 / M12-4 #378).</summary>
public sealed class ReplayTraceEntry
{
    public int StepIndex { get; init; }
    public string TimestampUtc { get; init; } = "";
    public int? SceneId { get; init; }
    public int? LeaderX { get; init; }
    public int? LeaderY { get; init; }
    public PlaytestAction Action { get; init; } = new();
}

/// <summary>Deterministic offline replay trace persisted under local .artifacts/.</summary>
public sealed class ReplayTraceDocument
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public int SchemaVersion { get; set; } = 1;
    public string PolicyName { get; set; } = "";
    public string Scenario { get; set; } = "";
    public string SegmentName { get; set; } = "";
    public string RecordedAtUtc { get; set; } = "";
    public List<ReplayTraceEntry> Entries { get; set; } = new();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions) + "\n", new UTF8Encoding(false));
    }

    public static ReplayTraceDocument Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"ReplayTrace file not found: {path}", path);
        return JsonSerializer.Deserialize<ReplayTraceDocument>(File.ReadAllText(path, Encoding.UTF8))
            ?? throw new InvalidDataException("ReplayTrace deserialized to null.");
    }
}

/// <summary>Replays a recorded ReplayTraceDocument completely offline without any external policy process.</summary>
public sealed class ReplayTracePolicy : IPlaytestPolicy
{
    private readonly ReplayTraceDocument trace;
    private int cursor;

    public ReplayTracePolicy(ReplayTraceDocument trace)
    {
        this.trace = trace ?? throw new ArgumentNullException(nameof(trace));
    }

    public string Name => $"replay:{trace.PolicyName}";
    public int RemainingCount => Math.Max(0, trace.Entries.Count - cursor);

    public Task<PlaytestAction?> DecideNextAsync(PlaytestObservation observation, CancellationToken ct = default)
    {
        if (cursor >= trace.Entries.Count)
            return Task.FromResult<PlaytestAction?>(null);
        var next = trace.Entries[cursor++].Action;
        return Task.FromResult<PlaytestAction?>(next);
    }
}

/// <summary>Deterministic YAML-backed policy implementing IPlaytestPolicy for scripted regression scenarios.</summary>
public sealed class ScriptedYamlPolicy : IPlaytestPolicy
{
    private readonly IReadOnlyList<YamlScenarioStep> steps;
    private int cursor;

    public ScriptedYamlPolicy(string scenarioName, IReadOnlyList<YamlScenarioStep> steps)
    {
        Name = $"yaml:{scenarioName}";
        this.steps = steps ?? throw new ArgumentNullException(nameof(steps));
    }

    public string Name { get; }
    public int RemainingCount => Math.Max(0, steps.Count - cursor);

    public Task<PlaytestAction?> DecideNextAsync(PlaytestObservation observation, CancellationToken ct = default)
    {
        if (cursor >= steps.Count)
            return Task.FromResult<PlaytestAction?>(null);

        var step = steps[cursor++];
        var action = new PlaytestAction
        {
            Kind = (step.Action ?? "wait").Trim().ToLowerInvariant(),
            Key = step.Key,
            Repeat = step.Repeat,
            HoldMs = step.HoldMs > 0 ? step.HoldMs : 150,
            TargetX = step.TargetX,
            TargetY = step.TargetY,
            InteractOnArrival = step.InteractOnArrival,
            AutoBattleOnEncounter = step.AutoBattleOnEncounter,
            ConfirmYes = step.ConfirmYes,
            ShopAction = step.ShopAction,
            ItemIndex = step.ItemIndex,
            TargetSlot = step.TargetSlot,
            SourceStepIndex = step.SourceStepIndex,
            Condition = step.Condition,
            Assertions = step.Assertions.Count > 0 ? new List<string>(step.Assertions) : null,
            FrameName = step.Name,
            AllowBlackFrame = step.AllowBlackFrame,
            HoldUpdates = step.HoldUpdates,
            SettleFrames = step.SettleFrames,
            TolerancePercent = step.TolerancePercent,
            RequireGolden = step.RequireGolden,
            SegmentName = step.SegmentName,
            CheckpointName = step.CheckpointName,
            CheckpointDir = step.CheckpointDir,
            Slot = step.Slot,
            SaveNamespace = step.SaveNamespace,
            ObjectId = step.ObjectId,
            TimeoutMs = step.TimeoutMs,
            MaxRounds = step.MaxRounds,
            BattleTimeoutMs = step.BattleTimeoutMs,
            BattleGoal = step.BattleGoal,
            Note = step.ExpectedGoal
        };
        return Task.FromResult<PlaytestAction?>(action);
    }
}
