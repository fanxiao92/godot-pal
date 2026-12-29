namespace Pal.Gameplay.GAS;

/// <summary>
/// Instance-scoped deterministic monotonic sequence generator for <see cref="GrantHandle"/>.
/// Never uses global static counters or ambient randomness.
/// </summary>
public sealed class GrantHandleGenerator
{
    private ulong _lastValue;

    public GrantHandleGenerator(ulong initialLastValue = 0UL)
    {
        _lastValue = initialLastValue;
    }

    public GrantHandle LastIssuedHandle => new(_lastValue);

    public GrantHandle Next()
    {
        if (_lastValue == ulong.MaxValue)
        {
            throw new OverflowException("GrantHandle sequence has reached ulong.MaxValue and cannot allocate more handles.");
        }

        _lastValue++;
        return new GrantHandle(_lastValue);
    }
}
