using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable aggregated outcome of atomically revoking all active tag grants and attribute modifiers
/// associated with a <see cref="GrantSource"/> across an <see cref="AbilitySystem"/>.
/// </summary>
public sealed class AbilitySystemRevocationResult
{
    private AbilitySystemRevocationResult(
        bool isSuccess,
        GrantSource source,
        IReadOnlyList<TagGrantRecord> revokedTagGrants,
        IReadOnlyList<ActiveAttributeModifier> revokedAttributeModifiers,
        IReadOnlyList<GrantHandle> revokedHandles,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Source = source;
        RevokedTagGrants = revokedTagGrants;
        RevokedAttributeModifiers = revokedAttributeModifiers;
        RevokedHandles = revokedHandles;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GrantSource Source { get; }

    public IReadOnlyList<TagGrantRecord> RevokedTagGrants { get; }

    public IReadOnlyList<ActiveAttributeModifier> RevokedAttributeModifiers { get; }

    public IReadOnlyList<GrantHandle> RevokedHandles { get; }

    public int RevokedTagCount => RevokedTagGrants.Count;

    public int RevokedAttributeModifierCount => RevokedAttributeModifiers.Count;

    public int TotalRevokedCount => RevokedTagGrants.Count + RevokedAttributeModifiers.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static AbilitySystemRevocationResult Success(
        GrantSource source,
        IReadOnlyList<TagGrantRecord> revokedTagGrants,
        IReadOnlyList<ActiveAttributeModifier> revokedAttributeModifiers)
    {
        if (!source.IsValid)
        {
            throw new ArgumentException("Successful revocation result requires a valid GrantSource.", nameof(source));
        }

        ArgumentNullException.ThrowIfNull(revokedTagGrants);
        ArgumentNullException.ThrowIfNull(revokedAttributeModifiers);

        var tagCopy = revokedTagGrants.Count == 0 ? [] : revokedTagGrants.ToArray();
        if (tagCopy.Length > 1)
        {
            Array.Sort(tagCopy, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        var modifierCopy = revokedAttributeModifiers.Count == 0 ? [] : revokedAttributeModifiers.ToArray();
        if (modifierCopy.Length > 1)
        {
            Array.Sort(modifierCopy, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        var totalCount = tagCopy.Length + modifierCopy.Length;
        IReadOnlyList<GrantHandle> handleSnapshot;
        if (totalCount == 0)
        {
            handleSnapshot = ReadOnlyCollection<GrantHandle>.Empty;
        }
        else
        {
            var handles = new GrantHandle[totalCount];
            var writeIndex = 0;
            for (var i = 0; i < tagCopy.Length; i++)
            {
                handles[writeIndex++] = tagCopy[i].Handle;
            }

            for (var i = 0; i < modifierCopy.Length; i++)
            {
                handles[writeIndex++] = modifierCopy[i].Handle;
            }

            Array.Sort(handles);
            handleSnapshot = Array.AsReadOnly(handles);
        }

        return new AbilitySystemRevocationResult(
            isSuccess: true,
            source,
            tagCopy.Length == 0 ? ReadOnlyCollection<TagGrantRecord>.Empty : Array.AsReadOnly(tagCopy),
            modifierCopy.Length == 0 ? ReadOnlyCollection<ActiveAttributeModifier>.Empty : Array.AsReadOnly(modifierCopy),
            handleSnapshot,
            GasFailureReason.None,
            message: null);
    }

    public static AbilitySystemRevocationResult Failure(GasFailureReason reason, string? message = null)
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", nameof(reason));
        }

        return new AbilitySystemRevocationResult(
            isSuccess: false,
            source: default,
            ReadOnlyCollection<TagGrantRecord>.Empty,
            ReadOnlyCollection<ActiveAttributeModifier>.Empty,
            ReadOnlyCollection<GrantHandle>.Empty,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}