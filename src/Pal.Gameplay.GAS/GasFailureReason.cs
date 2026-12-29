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
    ApplicationRequirementNotMet = 9,
    BlockedByImmunity = 10,
    MissingParameter = 11,
    InvalidDuration = 12,
    InvalidStepCount = 13,
    AbilityNotGranted = 14,
    ActivationRequirementNotMet = 15,
    InsufficientCost = 16,
    InvalidSnapshot = 17,
    InvalidDefinition = 18,
}
