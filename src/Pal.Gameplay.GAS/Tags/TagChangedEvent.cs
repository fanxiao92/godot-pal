namespace Pal.Gameplay.GAS;

/// <summary>
/// Change notification emitted by <see cref="GameplayTagSet"/> when a tag's effective reference count changes.
/// </summary>
public readonly record struct TagChangedEvent(
    GameplayTag Tag,
    int OldCount,
    int NewCount,
    GrantSource? TriggerSource)
{
    public bool WasAdded => OldCount == 0 && NewCount > 0;

    public bool WasRemoved => OldCount > 0 && NewCount == 0;

    public bool CrossedPresenceBoundary => WasAdded || WasRemoved;
}