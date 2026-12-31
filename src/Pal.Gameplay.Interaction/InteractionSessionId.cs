namespace Pal.Gameplay.Interaction;

/// <summary>
/// Deterministic instance-scoped monotonic identifier for an interaction session.
/// Value <c>0</c> is reserved for the <see cref="Invalid"/> sentinel.
/// </summary>
public readonly record struct InteractionSessionId(ulong Value) : IComparable<InteractionSessionId>
{
    public static InteractionSessionId Invalid => default;

    public bool IsValid => Value != 0UL;

    public int CompareTo(InteractionSessionId other) => Value.CompareTo(other.Value);

    public static bool operator <(InteractionSessionId left, InteractionSessionId right) => left.Value < right.Value;

    public static bool operator <=(InteractionSessionId left, InteractionSessionId right) => left.Value <= right.Value;

    public static bool operator >(InteractionSessionId left, InteractionSessionId right) => left.Value > right.Value;

    public static bool operator >=(InteractionSessionId left, InteractionSessionId right) => left.Value >= right.Value;

    public override string ToString() => IsValid ? $"InteractionSessionId({Value})" : "InteractionSessionId(Invalid)";
}