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
}
