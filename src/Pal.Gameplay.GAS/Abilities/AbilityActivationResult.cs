using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable outcome of a synchronous <see cref="AbilityContainer.ActivateAbility"/> call,
/// clearly reporting whether the commit boundary was crossed, any pre-commit failure reason,
/// optional cooldown application result, per-self-effect outcomes, per-target effect outcomes,
/// and whether a custom C# execution callback was invoked.
/// </summary>
public sealed class AbilityActivationResult
{
    private AbilityActivationResult(
        bool isSuccess,
        bool wasCommitted,
        string abilityId,
        GrantSource? executionSource,
        EffectApplyResult? cooldownResult,
        IReadOnlyList<AbilityEffectOutcome> selfEffectResults,
        IReadOnlyList<AbilityTargetExecutionResult> targetResults,
        bool customExecutionInvoked,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        WasCommitted = wasCommitted;
        AbilityId = abilityId;
        ExecutionSource = executionSource;
        CooldownResult = cooldownResult;
        SelfEffectResults = selfEffectResults;
        TargetResults = targetResults;
        CustomExecutionInvoked = customExecutionInvoked;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public bool WasCommitted { get; }

    public string AbilityId { get; }

    public GrantSource? ExecutionSource { get; }

    public EffectApplyResult? CooldownResult { get; }

    public IReadOnlyList<AbilityEffectOutcome> SelfEffectResults { get; }

    public IReadOnlyList<AbilityTargetExecutionResult> TargetResults { get; }

    public bool CustomExecutionInvoked { get; }

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static AbilityActivationResult Committed(
        string abilityId,
        GrantSource executionSource,
        EffectApplyResult? cooldownResult,
        IEnumerable<AbilityEffectOutcome>? selfEffectResults,
        IEnumerable<AbilityTargetExecutionResult>? targetResults,
        bool customExecutionInvoked)
    {
        if (!AttributeDefinition.IsValidIdentifier(abilityId))
        {
            throw new ArgumentException("Committed activation result requires a valid AbilityId.", nameof(abilityId));
        }

        if (!executionSource.IsValid)
        {
            throw new ArgumentException("Committed activation result requires a valid ExecutionSource.", nameof(executionSource));
        }

        var selfCopy = selfEffectResults is null ? [] : selfEffectResults.ToArray();
        var targetCopy = targetResults is null ? [] : targetResults.ToArray();

        return new AbilityActivationResult(
            isSuccess: true,
            wasCommitted: true,
            abilityId,
            executionSource,
            cooldownResult,
            selfCopy.Length == 0
                ? ReadOnlyCollection<AbilityEffectOutcome>.Empty
                : Array.AsReadOnly(selfCopy),
            targetCopy.Length == 0
                ? ReadOnlyCollection<AbilityTargetExecutionResult>.Empty
                : Array.AsReadOnly(targetCopy),
            customExecutionInvoked,
            GasFailureReason.None,
            message: null);
    }

    public static AbilityActivationResult Failure(
        string? abilityId,
        GasFailureReason reason,
        string? message = null)
    {
        GasFailureReasonGuard.ThrowIfInvalidFailure(reason);
        return new AbilityActivationResult(
            isSuccess: false,
            wasCommitted: false,
            abilityId ?? string.Empty,
            executionSource: null,
            cooldownResult: null,
            ReadOnlyCollection<AbilityEffectOutcome>.Empty,
            ReadOnlyCollection<AbilityTargetExecutionResult>.Empty,
            customExecutionInvoked: false,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}
