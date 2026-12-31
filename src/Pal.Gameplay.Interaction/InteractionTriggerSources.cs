namespace Pal.Gameplay.Interaction;

/// <summary>
/// Bitmask of <see cref="InteractionSource"/> values allowed for an interaction option specification.
/// </summary>
[Flags]
public enum InteractionTriggerSources
{
    None = 0,
    Manual = 1 << 0,
    Contact = 1 << 1,
    Both = Manual | Contact,
}