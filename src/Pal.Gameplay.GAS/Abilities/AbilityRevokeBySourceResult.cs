using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable outcome of revoking all active ability grants associated with a
/// <see cref="GrantSource"/>, returning revoked grant records in deterministic ascending
/// <see cref="GrantHandle"/> order.
/// </summary>
public sealed class AbilityRevokeBySourceResult
{
    private AbilityRevokeBySourceResult(
        bool isSuccess,
        GrantSource source,
        IReadOnlyList<AbilityGrantRecord> revokedGrants,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Source = source;
        RevokedGrants = revokedGrants;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GrantSource Source { get; }

    public IReadOnlyList<AbilityGrantRecord> RevokedGrants { get; }

    public int RevokedCount => RevokedGrants.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static AbilityRevokeBySourceResult Success(
        GrantSource source,
        IEnumerable<AbilityGrantRecord> revokedGrants)
    {
        if (!source.IsValid)
        {
            throw new ArgumentException("Successful revoke-by-source result requires a valid GrantSource.", nameof(source));
        }

        ArgumentNullException.ThrowIfNull(revokedGrants);

        var copy = revokedGrants.ToArray();
        if (copy.Length > 1)
        {
            Array.Sort(copy, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        var snapshot = copy.Length == 0
            ? ReadOnlyCollection<AbilityGrantRecord>.Empty
            : Array.AsReadOnly(copy);
        return new AbilityRevokeBySourceResult(
            isSuccess: true,
            source,
            snapshot,
            GasFailureReason.None,
            message: null);
    }

    public static AbilityRevokeBySourceResult Failure(GasFailureReason reason, string? message = null)
    {
        GasFailureReasonGuard.ThrowIfInvalidFailure(reason);
        return new AbilityRevokeBySourceResult(
            isSuccess: false,
            source: default,
            ReadOnlyCollection<AbilityGrantRecord>.Empty,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}
