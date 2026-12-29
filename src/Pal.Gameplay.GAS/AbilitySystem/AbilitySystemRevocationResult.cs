using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable aggregated outcome of atomically revoking all direct tag grants, direct attribute
/// modifiers, active effect instances, and ability grants associated with a
/// <see cref="GrantSource"/> across an <see cref="AbilitySystem"/>.
/// </summary>
public sealed class AbilitySystemRevocationResult
{
    private AbilitySystemRevocationResult(
        bool isSuccess,
        GrantSource source,
        IReadOnlyList<TagGrantRecord> revokedTagGrants,
        IReadOnlyList<ActiveAttributeModifier> revokedAttributeModifiers,
        IReadOnlyList<ActiveEffectInstance> revokedEffects,
        IReadOnlyList<AbilityGrantRecord> revokedAbilityGrants,
        IReadOnlyList<GrantHandle> revokedHandles,
        GasFailureReason failureReason,
        string? message)
    {
        IsSuccess = isSuccess;
        Source = source;
        RevokedTagGrants = revokedTagGrants;
        RevokedAttributeModifiers = revokedAttributeModifiers;
        RevokedEffects = revokedEffects;
        RevokedAbilityGrants = revokedAbilityGrants;
        RevokedHandles = revokedHandles;
        FailureReason = failureReason;
        Message = message;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public GrantSource Source { get; }

    public IReadOnlyList<TagGrantRecord> RevokedTagGrants { get; }

    public IReadOnlyList<ActiveAttributeModifier> RevokedAttributeModifiers { get; }

    public IReadOnlyList<ActiveEffectInstance> RevokedEffects { get; }

    public IReadOnlyList<AbilityGrantRecord> RevokedAbilityGrants { get; }

    public IReadOnlyList<GrantHandle> RevokedHandles { get; }

    public int RevokedTagCount => RevokedTagGrants.Count;

    public int RevokedAttributeModifierCount => RevokedAttributeModifiers.Count;

    public int RevokedEffectCount => RevokedEffects.Count;

    public int RevokedAbilityCount => RevokedAbilityGrants.Count;

    public int TotalRevokedCount
        => RevokedTagGrants.Count
            + RevokedAttributeModifiers.Count
            + RevokedEffects.Count
            + RevokedAbilityGrants.Count;

    public GasFailureReason FailureReason { get; }

    public string? Message { get; }

    public static AbilitySystemRevocationResult Success(
        GrantSource source,
        IReadOnlyList<TagGrantRecord> revokedTagGrants,
        IReadOnlyList<ActiveAttributeModifier> revokedAttributeModifiers,
        IReadOnlyList<ActiveEffectInstance>? revokedEffects = null,
        IReadOnlyList<AbilityGrantRecord>? revokedAbilityGrants = null)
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

        var effectCopy = revokedEffects is null || revokedEffects.Count == 0 ? [] : revokedEffects.ToArray();
        if (effectCopy.Length > 1)
        {
            Array.Sort(effectCopy, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        var abilityCopy = revokedAbilityGrants is null || revokedAbilityGrants.Count == 0
            ? []
            : revokedAbilityGrants.ToArray();
        if (abilityCopy.Length > 1)
        {
            Array.Sort(abilityCopy, static (left, right) => left.Handle.CompareTo(right.Handle));
        }

        var totalCount = tagCopy.Length + modifierCopy.Length + effectCopy.Length + abilityCopy.Length;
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

            for (var i = 0; i < effectCopy.Length; i++)
            {
                handles[writeIndex++] = effectCopy[i].Handle;
            }

            for (var i = 0; i < abilityCopy.Length; i++)
            {
                handles[writeIndex++] = abilityCopy[i].Handle;
            }

            Array.Sort(handles);
            handleSnapshot = Array.AsReadOnly(handles);
        }

        return new AbilitySystemRevocationResult(
            isSuccess: true,
            source,
            tagCopy.Length == 0 ? ReadOnlyCollection<TagGrantRecord>.Empty : Array.AsReadOnly(tagCopy),
            modifierCopy.Length == 0 ? ReadOnlyCollection<ActiveAttributeModifier>.Empty : Array.AsReadOnly(modifierCopy),
            effectCopy.Length == 0 ? ReadOnlyCollection<ActiveEffectInstance>.Empty : Array.AsReadOnly(effectCopy),
            abilityCopy.Length == 0 ? ReadOnlyCollection<AbilityGrantRecord>.Empty : Array.AsReadOnly(abilityCopy),
            handleSnapshot,
            GasFailureReason.None,
            message: null);
    }

    public static AbilitySystemRevocationResult Failure(GasFailureReason reason, string? message = null)
    {
        GasFailureReasonGuard.ThrowIfInvalidFailure(reason);
        return new AbilitySystemRevocationResult(
            isSuccess: false,
            source: default,
            ReadOnlyCollection<TagGrantRecord>.Empty,
            ReadOnlyCollection<ActiveAttributeModifier>.Empty,
            ReadOnlyCollection<ActiveEffectInstance>.Empty,
            ReadOnlyCollection<AbilityGrantRecord>.Empty,
            ReadOnlyCollection<GrantHandle>.Empty,
            reason,
            message);
    }

    public GasResult ToResult()
        => IsSuccess ? GasResult.Success() : GasResult.Failure(FailureReason, Message);
}