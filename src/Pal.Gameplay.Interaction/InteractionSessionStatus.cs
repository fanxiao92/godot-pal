namespace Pal.Gameplay.Interaction;

/// <summary>
/// Lifecycle states for a managed interaction session. Every state other than <see cref="Active"/> is terminal.
/// </summary>
public enum InteractionSessionStatus
{
    Active = 0,
    Completed = 1,
    Cancelled = 2,
    Invalidated = 3,
}