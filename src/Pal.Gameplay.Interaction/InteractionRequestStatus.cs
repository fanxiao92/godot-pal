namespace Pal.Gameplay.Interaction;

/// <summary>
/// Lifecycle states for a two-step interaction request. Every state other than <see cref="Pending"/> is terminal.
/// </summary>
public enum InteractionRequestStatus
{
    Pending = 0,
    Approved = 1,
    Denied = 2,
    Cancelled = 3,
    Rejected = 4,
    Invalidated = 5,
}