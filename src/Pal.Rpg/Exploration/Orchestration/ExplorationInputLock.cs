using Pal.Gameplay.GAS;

namespace Pal.Rpg.Exploration.Orchestration;

/// <summary>
/// Session-scoped wrapper around an exclusive <see cref="GameplayTagSet"/> managing
/// <see cref="ExplorationGameplayTags.InputBlockExploration"/> across multiple grant sources.
/// </summary>
internal sealed class ExplorationInputLock
{
    private readonly GameplayTagSet _tagSet = new();

    public bool IsLocked => _tagSet.HasTag(ExplorationGameplayTags.InputBlockExploration);

    public int LockCount => _tagSet.GetTagCount(ExplorationGameplayTags.InputBlockExploration);

    public bool HasTag(GameplayTag tag) => _tagSet.HasTag(tag);

    public IReadOnlyList<TagGrantRecord> GetActiveGrants() => _tagSet.GetActiveGrants();

    public IReadOnlyList<GameplayTag> GetActiveTags() => _tagSet.GetActiveTags();

    public IDisposable Subscribe(Action<TagChangedEvent> handler) => _tagSet.Subscribe(handler);

    public bool HasGrantForSource(GrantSource source)
        => source.IsValid && _tagSet.GetGrantsBySource(source).Count > 0;

    public bool TryGrantUnique(GrantSource source)
    {
        if (!source.IsValid)
        {
            throw new ArgumentException("Grant source must be valid.", nameof(source));
        }

        if (HasGrantForSource(source))
        {
            return false;
        }

        GrantResult result = _tagSet.Grant(ExplorationGameplayTags.InputBlockExploration, source);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Failed to grant exploration input lock for source '{source}': {result.FailureReason} ({result.Message}).");
        }

        return true;
    }

    public void Grant(GrantSource source)
    {
        TryGrantUnique(source);
    }

    public bool Revoke(GrantSource source, out bool releasedToZero)
    {
        if (!source.IsValid)
        {
            releasedToZero = false;
            return false;
        }

        bool wasLocked = IsLocked;
        TagRevokeBySourceResult result = _tagSet.RevokeBySource(source);
        if (result.IsFailure || result.RevokedCount == 0)
        {
            releasedToZero = false;
            return false;
        }

        releasedToZero = wasLocked && !IsLocked;
        return true;
    }
}