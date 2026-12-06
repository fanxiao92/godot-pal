namespace Pal.Core.Events;

/// <summary>Host cadence for script updates. It does not enter battle inputs or advance rules.</summary>
public sealed class ScriptUpdateClock(uint? firstDeadline = null)
{
    private uint? deadline = firstDeadline;

    public bool TakeDue(uint ticksMilliseconds)
    {
        // SDL_TICKS_PASSED: callers deliver differences smaller than 2^31 milliseconds.
        if (deadline is uint next && unchecked((int)(next - ticksMilliseconds)) > 0) return false;
        deadline = unchecked(ticksMilliseconds + 100);
        return true;
    }

    public void Reset(uint? firstDeadline = null) => deadline = firstDeadline;
}
