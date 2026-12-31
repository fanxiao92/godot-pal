namespace Pal.Gameplay.Narrative;

/// <summary>
/// Strictly monotonically increasing receipt token attached to each dispatched narrative command.
/// Protects against duplicate, stale, or out-of-state command completion receipts.
/// </summary>
public readonly struct NarrativeCommandToken : IEquatable<NarrativeCommandToken>, IComparable<NarrativeCommandToken>
{
    public NarrativeCommandToken(long value)
    {
        if (value <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "NarrativeCommandToken must be positive (>= 1).");
        }

        Value = value;
    }

    public static NarrativeCommandToken Invalid => default;

    public long Value { get; }

    public bool IsValid => Value > 0;

    public bool Equals(NarrativeCommandToken other) => Value == other.Value;

    public override bool Equals(object? obj) => obj is NarrativeCommandToken other && Equals(other);

    public override int GetHashCode() => Value.GetHashCode();

    public int CompareTo(NarrativeCommandToken other) => Value.CompareTo(other.Value);

    public static bool operator ==(NarrativeCommandToken left, NarrativeCommandToken right) => left.Equals(right);

    public static bool operator !=(NarrativeCommandToken left, NarrativeCommandToken right) => !left.Equals(right);

    public static bool operator <(NarrativeCommandToken left, NarrativeCommandToken right) => left.Value < right.Value;

    public static bool operator <=(NarrativeCommandToken left, NarrativeCommandToken right) => left.Value <= right.Value;

    public static bool operator >(NarrativeCommandToken left, NarrativeCommandToken right) => left.Value > right.Value;

    public static bool operator >=(NarrativeCommandToken left, NarrativeCommandToken right) => left.Value >= right.Value;

    public override string ToString() => IsValid ? $"#{Value}" : "<invalid>";
}

/// <summary>
/// Explicit status returned when submitting a command completion receipt via <see cref="NarrativeStepper.CompleteCommand"/>.
/// </summary>
public enum NarrativeCommandReceiptStatus
{
    /// <summary>The token matched the currently awaiting command and was accepted.</summary>
    Accepted = 0,

    /// <summary>The stepper is not currently awaiting a command completion receipt.</summary>
    NotAwaitingCommand = 1,

    /// <summary>The token was already acknowledged for the current command and cannot be submitted twice.</summary>
    DuplicateToken = 2,

    /// <summary>The token belongs to an earlier completed or invalidated command.</summary>
    StaleToken = 3,

    /// <summary>The token is invalid (zero) or has not yet been issued by this stepper.</summary>
    InvalidToken = 4,
}

/// <summary>
/// Result of submitting a command completion receipt to <see cref="NarrativeStepper"/>.
/// </summary>
public readonly record struct NarrativeCommandReceiptResult(
    NarrativeCommandReceiptStatus Status,
    NarrativeCommandToken SubmittedToken,
    NarrativeCommandToken ExpectedToken)
{
    public bool IsAccepted => Status == NarrativeCommandReceiptStatus.Accepted;
}
