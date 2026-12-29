#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable structured activation outcome returned by <see cref="GasPlaygroundSession.ActivateAbility"/>,
/// wrapping the exact pure .NET <see cref="AbilityActivationResult"/> with playground target labels
/// and host runtime custom execution callback visibility.
/// </summary>
public sealed class GasPlaygroundActivationOutcome
{
    public GasPlaygroundActivationOutcome(
        AbilityActivationResult rawResult,
        IReadOnlyList<GasPlaygroundTargetActivationOutcome> targetOutcomes,
        bool hasCustomExecutionCallback,
        string customExecutionNote)
    {
        ArgumentNullException.ThrowIfNull(rawResult);
        ArgumentNullException.ThrowIfNull(targetOutcomes);
        ArgumentNullException.ThrowIfNull(customExecutionNote);

        RawResult = rawResult;
        TargetOutcomes = targetOutcomes.Count == 0
            ? ReadOnlyCollection<GasPlaygroundTargetActivationOutcome>.Empty
            : targetOutcomes;
        HasCustomExecutionCallback = hasCustomExecutionCallback;
        CustomExecutionNote = customExecutionNote;
    }

    public AbilityActivationResult RawResult { get; }

    public bool IsSuccess => RawResult.IsSuccess;

    public bool IsFailure => RawResult.IsFailure;

    public bool WasCommitted => RawResult.WasCommitted;

    public string AbilityId => RawResult.AbilityId;

    public GrantSource? ExecutionSource => RawResult.ExecutionSource;

    public EffectApplyResult? CooldownResult => RawResult.CooldownResult;

    public IReadOnlyList<AbilityEffectOutcome> SelfEffectResults => RawResult.SelfEffectResults;

    public IReadOnlyList<GasPlaygroundTargetActivationOutcome> TargetOutcomes { get; }

    public bool HasCustomExecutionCallback { get; }

    public string CustomExecutionNote { get; }

    public GasFailureReason FailureReason => RawResult.FailureReason;

    public string? Message => RawResult.Message;
}
