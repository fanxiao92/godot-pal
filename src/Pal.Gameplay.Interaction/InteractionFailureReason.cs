namespace Pal.Gameplay.Interaction;

/// <summary>
/// Explicit rejection reasons for expected business failures in interaction operations.
/// </summary>
public enum InteractionFailureReason
{
    None = 0,
    InvalidArgument = 1,
    InvalidSpec = 2,
    DuplicateInteractable = 3,
    TargetNotRegistered = 4,
    NoFocus = 5,
    OptionUnavailable = 6,
    RequestNotFound = 7,
    RequestAlreadyResolved = 8,
    InteractorBusy = 9,
    VerificationFailed = 10,
    SessionNotFound = 11,
    SessionAlreadyEnded = 12,
}