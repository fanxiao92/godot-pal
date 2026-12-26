namespace Pal.Gameplay.GAS;

/// <summary>
/// Explicit rejection reasons for expected runtime failures in GAS operations.
/// </summary>
public enum GasFailureReason
{
    None = 0,
    UnknownAttribute = 1,
    InvalidHandle = 2,
    AlreadyRevoked = 3,
    InvalidValue = 4,
    InvalidSource = 5,
    UnknownEffect = 6,
    UnknownAbility = 7,
    DuplicateDefinition = 8,
    MissingRegistry = 9,
    ApplicationRequirementNotMet = 10,
    BlockedByImmunity = 11,
    MissingParameter = 12,
    InvalidDuration = 13,
    InvalidStepCount = 14,
    AbilityNotGranted = 15,
    ActivationRequirementNotMet = 16,
    InsufficientCost = 17,
    InvalidSnapshot = 18,
    InvalidDefinition = 19,
}
