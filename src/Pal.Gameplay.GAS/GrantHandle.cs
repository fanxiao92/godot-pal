namespace Pal.Gameplay.GAS;

/// <summary>
/// Deterministic instance-scoped revocation token for a single tag or attribute modifier grant.
/// Value <c>0</c> is reserved for the <see cref="Invalid"/> sentinel.
/// </summary>
public readonly record struct GrantHandle(ulong Value) : IComparable<GrantHandle>
{
    public static GrantHandle Invalid => default;

    public bool IsValid => Value != 0UL;

    public int CompareTo(GrantHandle other) => Value.CompareTo(other.Value);

    public static bool operator <(GrantHandle left, GrantHandle right) => left.Value < right.Value;

    public static bool operator <=(GrantHandle left, GrantHandle right) => left.Value <= right.Value;

    public static bool operator >(GrantHandle left, GrantHandle right) => left.Value > right.Value;

    public static bool operator >=(GrantHandle left, GrantHandle right) => left.Value >= right.Value;

    public override string ToString() => IsValid ? $"GrantHandle({Value})" : "GrantHandle(Invalid)";
}
