namespace Pal.Gameplay.Interaction;

/// <summary>
/// Deterministic instance-scoped monotonic identifier for an interaction request.
/// Value <c>0</c> is reserved for the <see cref="Invalid"/> sentinel.
/// </summary>
public readonly record struct InteractionRequestId(ulong Value) : IComparable<InteractionRequestId>
{
    public static InteractionRequestId Invalid => default;

    public bool IsValid => Value != 0UL;

    public int CompareTo(InteractionRequestId other) => Value.CompareTo(other.Value);

    public static bool operator <(InteractionRequestId left, InteractionRequestId right) => left.Value < right.Value;

    public static bool operator <=(InteractionRequestId left, InteractionRequestId right) => left.Value <= right.Value;

    public static bool operator >(InteractionRequestId left, InteractionRequestId right) => left.Value > right.Value;

    public static bool operator >=(InteractionRequestId left, InteractionRequestId right) => left.Value >= right.Value;

    public override string ToString() => IsValid ? $"InteractionRequestId({Value})" : "InteractionRequestId(Invalid)";
}