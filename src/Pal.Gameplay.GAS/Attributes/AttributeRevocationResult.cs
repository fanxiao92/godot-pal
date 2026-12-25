using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable outcome for batch revocation of attribute modifiers by <see cref="GrantSource"/>,
/// returning all revoked handles in deterministic ascending <see cref="GrantHandle"/> order.
/// </summary>
public sealed class AttributeRevocationResult
{
    private AttributeRevocationResult(
        bool isSuccess,
        IReadOnlyList<GrantHandle> revokedHandles,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        RevokedHandles = revokedHandles;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public IReadOnlyList<GrantHandle> RevokedHandles { get; }

    public int RevokedCount => RevokedHandles.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static AttributeRevocationResult Success(IEnumerable<GrantHandle> revokedHandles)
    {
        ArgumentNullException.ThrowIfNull(revokedHandles);

        var copy = revokedHandles.ToArray();
        var snapshot = copy.Length == 0
            ? ReadOnlyCollection<GrantHandle>.Empty
            : Array.AsReadOnly(copy);
        return new AttributeRevocationResult(isSuccess: true, snapshot, GasFailureReason.None, message: null);
    }

    public static AttributeRevocationResult Failure(GasFailureReason reason, string? message = null)
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", nameof(reason));
        }

        return new AttributeRevocationResult(isSuccess: false, ReadOnlyCollection<GrantHandle>.Empty, reason, message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}