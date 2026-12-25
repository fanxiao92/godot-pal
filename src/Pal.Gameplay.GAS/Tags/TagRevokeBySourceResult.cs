using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Outcome of revoking all active tag grants associated with a <see cref="GrantSource"/>.
/// </summary>
public readonly record struct TagRevokeBySourceResult
{
    private readonly IReadOnlyList<TagGrantRecord>? _revokedGrants;

    private TagRevokeBySourceResult(
        bool isSuccess,
        GrantSource source,
        IReadOnlyList<TagGrantRecord> revokedGrants,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Source = source;
        _revokedGrants = revokedGrants;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GrantSource Source { get; }

    public IReadOnlyList<TagGrantRecord> RevokedGrants => _revokedGrants ?? ReadOnlyCollection<TagGrantRecord>.Empty;

    public int RevokedCount => RevokedGrants.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static TagRevokeBySourceResult Success(GrantSource source, IReadOnlyList<TagGrantRecord> revokedGrants)
    {
        if (!source.IsValid)
        {
            throw new ArgumentException("Successful revoke-by-source result requires a valid GrantSource.", nameof(source));
        }

        ArgumentNullException.ThrowIfNull(revokedGrants);

        var snapshot = revokedGrants.Count == 0
            ? ReadOnlyCollection<TagGrantRecord>.Empty
            : Array.AsReadOnly(revokedGrants.ToArray());

        return new TagRevokeBySourceResult(
            isSuccess: true,
            source,
            snapshot,
            GasFailureReason.None,
            message: null);
    }

    public static TagRevokeBySourceResult Failure(GasFailureReason reason, string? message = null)
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", nameof(reason));
        }

        return new TagRevokeBySourceResult(
            isSuccess: false,
            source: default,
            ReadOnlyCollection<TagGrantRecord>.Empty,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}