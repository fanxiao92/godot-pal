using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable outcome of revoking all active effect instances associated with a <see cref="GrantSource"/>,
/// returning revoked instance snapshots in deterministic ascending <see cref="GrantHandle"/> order.
/// </summary>
public sealed class EffectRevokeBySourceResult
{
    private EffectRevokeBySourceResult(
        bool isSuccess,
        GrantSource source,
        IReadOnlyList<ActiveEffectInstance> revokedEffects,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Source = source;
        RevokedEffects = revokedEffects;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GrantSource Source { get; }

    public IReadOnlyList<ActiveEffectInstance> RevokedEffects { get; }

    public int RevokedCount => RevokedEffects.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static EffectRevokeBySourceResult Success(
        GrantSource source,
        IEnumerable<ActiveEffectInstance> revokedEffects)
    {
        if (!source.IsValid)
        {
            throw new ArgumentException("Successful revoke-by-source result requires a valid GrantSource.", nameof(source));
        }

        ArgumentNullException.ThrowIfNull(revokedEffects);

        var copy = revokedEffects.ToArray();
        var snapshot = copy.Length == 0
            ? ReadOnlyCollection<ActiveEffectInstance>.Empty
            : Array.AsReadOnly(copy);
        return new EffectRevokeBySourceResult(
            isSuccess: true,
            source,
            snapshot,
            GasFailureReason.None,
            message: null);
    }

    public static EffectRevokeBySourceResult Failure(GasFailureReason reason, string? message = null)
    {
        GasFailureReasonGuard.ThrowIfInvalidFailure(reason);
        return new EffectRevokeBySourceResult(
            isSuccess: false,
            source: default,
            ReadOnlyCollection<ActiveEffectInstance>.Empty,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}
